using BazaarAdvisor.Main.Models;

namespace BazaarAdvisor.Main.Services;

/// <summary>
/// 전투 시뮬레이션(BattleSimulator)으로 "이기는 힘"을 점수에 더한다.
/// 목표는 빌드 완성이 아니라 이기는 것이므로, 선택지마다 "이걸 가지면 30초 전투에서 얼마나 세지는지"를 직접 돌려 본다.
///  - 스킬: 지금 보드 + 스킬 목록에 더해서.
///  - 아이템: 빈칸이 있으면 보드 끝에, 없으면 보드에서 1~2개를 빼 보고 가장 세지는 쪽으로.
/// 전투력 100 ≈ 점수 1(가이드 핵심 아이템 하나가 점수 10 안팎).
/// </summary>
public sealed partial class RecommendationEngine
{
    internal const double PowerPerPoint = 100;

    private readonly BattleSimulator? _simulator;

    public RecommendationEngine()
    {
    }

    public RecommendationEngine(BattleSimulator simulator)
    {
        _simulator = simulator;
    }

    private List<OptionAdvice> AddCombat(GameSnapshot snapshot, List<OptionAdvice> options, Func<string, string> cardName)
    {
        if (_simulator is null || options.Count == 0)
            return options;

        var board = snapshot.Board.Where(c => c.IsItem).OrderBy(c => c.Socket ?? 99).ToList();
        var skills = snapshot.Skills.ToList();
        var baseline = _simulator.Run(board, skills);

        EventValuer? valuer = null;
        var rescored = new List<(OptionAdvice Advice, double Score, double? Gain, string Text, List<CardInfo> Replaces)>();
        var details = new Dictionary<CardInfo, string>();
        foreach (var option in options)
        {
            var card = option.Card;
            if (card.Type == "CombatEncounter" &&
                FightForecast.Predict(_simulator, _simulator.Database, snapshot, card) is { } fight)
            {
                var myHp = snapshot.HealthMax > 0 ? snapshot.HealthMax : snapshot.Health;
                // 이길 수 있는 싸움이 좋은 선택(보상), 질 싸움은 피한다. 빨리 이길수록 여유가 크다.
                // 이기면 상대 보드에서 전리품을 고른다: 지금 내게 가장 도움 되는 것의 전투력을 더한다.
                valuer ??= new EventValuer(_simulator, snapshot, board, skills, baseline);
                var loot = valuer.Loot(fight.Monster.Items.Concat(fight.Monster.Skills));
                var bestLoot = loot.Count > 0 ? loot[0] : default;
                var fightScore = fight.Win switch
                {
                    true => 3 + Math.Max(0, ((fight.TheirKill ?? FightForecast.Horizon) - (fight.MyKill ?? 0)) / 10) +
                            Math.Max(0, bestLoot.Value) / PowerPerPoint,
                    false => -6,
                    _ => 0,
                };
                var lines = new List<string>
                {
                    fight.Headline(),
                    fight.EnemyLine(),
                    fight.MineLine(myHp),
                    "상대 보드: " + string.Join(", ", fight.Monster.Items.Select(i => cardName(i.DisplayName))) +
                    (fight.Monster.Skills.Count > 0 ? " · 스킬: " + string.Join(", ", fight.Monster.Skills.Select(s => cardName(s.DisplayName))) : ""),
                };
                rescored.Add((new OptionAdvice
                {
                    Card = option.Card,
                    Score = option.Score,
                    BestBuild = option.BestBuild,
                    IsGuess = false,
                    Affordable = option.Affordable,
                    Reasons = Array.Empty<string>(),
                }, option.Score + fightScore, null,
                    fight.Short() + (fight.Win == true && bestLoot.Card is not null && bestLoot.Value > 0
                        ? $" · 전리품: {cardName(bestLoot.Card.DisplayName)} +{bestLoot.Value:0}"
                        : ""),
                    new List<CardInfo>()));
                if (loot.Count > 0)
                    lines.Add("전리품 가치(전투력): " + string.Join(", ", loot.Take(5).Select(l =>
                        $"{cardName(l.Card.DisplayName)} {(l.Value >= 0 ? "+" : "−")}{Math.Abs(l.Value):0}")));
                details[option.Card] = string.Join("\n", lines);
                continue;
            }
            if (!card.IsItem && !card.IsSkill && _simulator.IsUpgrade(card))
            {
                var upgraded = _simulator.Run(board, skills, upgrade: card);
                var upGain = upgraded.Power - baseline.Power;
                var upText = Math.Abs(upGain) < 0.5
                    ? "지금 보드에는 강화 받을 아이템이 없음"
                    : PowerText(baseline, upgraded, new List<CardInfo>(), cardName);
                rescored.Add((option, option.Score + Math.Max(-5, upGain / PowerPerPoint), upGain, upText, new List<CardInfo>()));
                continue;
            }
            if (!card.IsItem && !card.IsSkill &&
                (_simulator.Database.FindById(card.TemplateId) ?? _simulator.Database.Find(card.DisplayName)) is { } eventEntry &&
                (eventEntry.SelectionContext is not null || eventEntry.Abilities is not null))
            {
                valuer ??= new EventValuer(_simulator, snapshot, board, skills, baseline);
                if ((valuer.Evaluate(eventEntry, card.Tier) ?? valuer.EvaluateDeal(eventEntry, card.Tier, 0)) is { } ev)
                {
                    var evText = $"기대 전투력 {(ev.Expected >= 0 ? "+" : "−")}{Math.Abs(ev.Expected):0} (나올 수 있는 {ev.PoolSize}개를 시뮬레이션)";
                    if (ev.Best.Count > 0)
                        evText += "\n좋은 것: " + string.Join(", ", ev.Best.Select(b =>
                            $"{cardName(b.Entry.Name)} {(b.Value >= 0 ? "+" : "−")}{Math.Abs(b.Value):0}"));
                    rescored.Add((option, option.Score + Math.Max(-5, ev.Expected / PowerPerPoint), ev.Expected, evText, new List<CardInfo>()));
                    continue;
                }
            }
            if (!card.IsItem && !card.IsSkill)
            {
                rescored.Add((option, option.Score, null, "", new List<CardInfo>()));
                continue;
            }

            BattleResult best;
            var replaces = new List<CardInfo>();
            if (card.IsSkill)
            {
                best = _simulator.Run(board, skills.Append(card));
            }
            else
            {
                (best, replaces) = BestWithItem(board, skills, card);
            }

            var gain = best.Power - baseline.Power;
            if (card.IsSkill)
                gain = SkillFloor + Math.Max(0, gain);
            var text = PowerText(baseline, best, replaces, cardName);
            if (card.IsSkill)
                text = (best.Power - baseline.Power >= 0.5 ? text : "지금 보드에서는 바로 쓰이지 않음") +
                       $" · 스킬 기본 가치 +{SkillFloor:0}";
            rescored.Add((option, option.Score + Math.Max(-5, gain / PowerPerPoint), gain, text, replaces));
        }

        var ordered = rescored.OrderByDescending(r => r.Score).ToList();
        var top = ordered.Count > 0 ? ordered[0].Score : 0;
        return ordered
            .Select((r, i) => new OptionAdvice
            {
                Card = r.Advice.Card,
                Score = Math.Round(r.Score, 2),
                Rank = i + 1,
                Verdict = Verdict(r.Score, i == 0 && top > 0),
                BestBuild = r.Advice.BestBuild,
                Affordable = r.Advice.Affordable,
                // 전투 이유를 맨 앞에. "가이드에 없는 카드"는 전투력이 있으면 뺀다(헷갈림).
                IsGuess = r.Gain is not null ? false : r.Advice.IsGuess,
                Reasons = (r.Text.Length > 0 ? new[] { r.Text } : Array.Empty<string>())
                    .Concat(r.Text.Length > 0
                        ? r.Advice.Reasons.Where(x => x is not ("가이드에 없는 카드" or "이름으로는 판단할 근거가 없음"))
                        : r.Advice.Reasons)
                    .ToList(),
                PowerGain = r.Gain,
                Details = details.TryGetValue(r.Advice.Card, out var d) ? d : "",
                Replaces = r.Replaces,
            })
            .ToList();
    }

    /// <summary>아이템을 보드에 넣었을 때 가장 센 경우: 빈칸이 있으면 그냥 넣고, 없으면 1~2개를 빼 본다.</summary>
    private (BattleResult Result, List<CardInfo> Replaces) BestWithItem(List<CardInfo> board, List<CardInfo> skills, CardInfo item)
    {
        var width = Width(item.Size);
        var used = board.Sum(c => Width(c.Size));
        if (used + width <= BoardSlots)
            return (_simulator!.Run(board.Append(item), skills), new List<CardInfo>());

        BattleResult? best = null;
        var bestOut = new List<CardInfo>();
        for (var i = 0; i < board.Count; i++)
        {
            for (var j = i; j < board.Count; j++)
            {
                var removed = i == j ? new[] { board[i] } : new[] { board[i], board[j] };
                if (used - removed.Sum(c => Width(c.Size)) + width > BoardSlots)
                    continue;
                // 뺀 자리에 넣는다(위치 효과를 덜 흔들도록).
                var next = new List<CardInfo>();
                var inserted = false;
                foreach (var c in board)
                {
                    if (removed.Contains(c))
                    {
                        if (!inserted)
                        {
                            next.Add(item);
                            inserted = true;
                        }
                        continue;
                    }
                    next.Add(c);
                }
                var result = _simulator!.Run(next, skills);
                if (best is null || result.Power > best.Power)
                {
                    best = result;
                    bestOut = removed.ToList();
                }
            }
        }
        return (best ?? _simulator!.Run(board, skills), bestOut);
    }

    private static string PowerText(BattleResult before, BattleResult after, List<CardInfo> replaces, Func<string, string> cardName)
    {
        var gain = after.Power - before.Power;
        var parts = new List<string>();
        void Part(string label, double delta)
        {
            if (Math.Abs(delta) >= 0.5)
                parts.Add($"{label} {(delta > 0 ? "+" : "−")}{Math.Abs(delta):0}");
        }
        Part("총 피해", after.TotalDamage - before.TotalDamage);
        Part("버티기", after.Sustain - before.Sustain);
        if (Math.Abs(after.Control - before.Control) >= 0.05)
            parts.Add($"묶기 {(after.Control > before.Control ? "+" : "−")}{Math.Abs(after.Control - before.Control):0.#}초");

        var head = Math.Abs(gain) < 0.5
            ? "전투력 변화 없음 (30초 시뮬레이션)"
            : $"전투력 {(gain > 0 ? "+" : "−")}{Math.Abs(gain):0}" + (parts.Count > 0 ? $" ({string.Join(", ", parts)})" : "");
        if (replaces.Count > 0)
            head += $" · {string.Join(", ", replaces.Select(c => cardName(c.DisplayName)))} 대신";
        return head;
    }

    // ───────────────────────── 배치: 시뮬레이션으로 다듬기 ─────────────────────────

    /// <summary>
    /// 가이드 점수로 고른 조합에서 출발해, 보관함 아이템 하나를 넣고 1~2개를 빼는 교환을 시뮬레이션으로 평가한다.
    /// (가이드 가치 + 시너지 쌍 + 전투력/100)이 오르면 바꾸고, 더 오르지 않을 때까지 몇 번 반복한다.
    /// </summary>
    private static List<Candidate> ImproveWithSimulation(
        List<Candidate> candidates, List<Candidate> chosen, Dictionary<(string, string), double> pairBonus,
        BattleSimulator simulator, IReadOnlyList<CardInfo> skills)
    {
        double Score(List<Candidate> set)
        {
            var mask = 0L;
            foreach (var c in set)
                mask |= 1L << candidates.IndexOf(c);
            var board = OrderByCurrent(set).Select(c => c.Card);
            return set.Sum(c => c.Value) + PairScore(candidates, mask, pairBonus) +
                   simulator.Run(board, skills).Power / PowerPerPoint;
        }

        var current = chosen.ToList();
        var currentScore = Score(current);
        for (var round = 0; round < 4; round++)
        {
            List<Candidate>? bestSet = null;
            var bestScore = currentScore;
            var width = current.Sum(c => c.Width);
            foreach (var incoming in candidates.Where(c => !current.Contains(c)))
            {
                // 빈칸에 그냥 넣기.
                if (width + incoming.Width <= BoardSlots)
                    Try(current.Append(incoming).ToList());
                // 하나 또는 두 개를 빼고 넣기.
                for (var i = 0; i < current.Count; i++)
                {
                    for (var j = i; j < current.Count; j++)
                    {
                        var removed = i == j ? new[] { current[i] } : new[] { current[i], current[j] };
                        if (width - removed.Sum(c => c.Width) + incoming.Width > BoardSlots)
                            continue;
                        Try(current.Except(removed).Append(incoming).ToList());
                    }
                }
            }
            if (bestSet is null)
                break;
            current = bestSet;
            currentScore = bestScore;

            void Try(List<Candidate> set)
            {
                var s = Score(set);
                if (s > bestScore + 0.05)
                {
                    bestScore = s;
                    bestSet = set;
                }
            }
        }
        return current;
    }
}
