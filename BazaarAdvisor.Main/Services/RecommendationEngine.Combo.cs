using BazaarAdvisor.Main.Models;

namespace BazaarAdvisor.Main.Services;

/// <summary>고를 수 있는 조합 하나: 배치와 짧은 설명 줄들(딜 · 승수 · 넣고 빼는 것).</summary>
/// <remarks>Risky: 딜은 세지만 과거 상대에게 지금보다 덜 이긴다 — 보여만 주고 저절로 고르지 않는다.</remarks>
public sealed record ComboChoice(PlacementPlan Plan, IReadOnlyList<string> Lines, bool Risky = false);

/// <summary>"조합 계산" 결과. Choices 는 지금보다 센 조합을 센 순서로 최대 2개(없으면 비고, Message 에 이유).</summary>
public sealed record ComboResult(IReadOnlyList<ComboChoice> Choices, string Message, int Sets, bool Complete)
{
    public static ComboResult None(string message, int sets, bool complete) => new(Array.Empty<ComboChoice>(), message, sets, complete);
}

/// <summary>
/// 오버레이 "조합 계산" 버튼(사용자 "현재 있는 조합으로 더 강한 딜이 나올 조합이 있는지 찾게"): 보드 + 보관함 아이템의 조합을 통째로 훑는다.
/// 평소 배치 추천은 지금 보드 · 가이드에서 출발해 조금씩 바꿔 보는 것이라, 여러 개를 한꺼번에 바꿔야 세지는 조합을 놓치고
/// 사용자가 직접 옮긴 뒤에야 찾았다(사용자 "더 강한 조합이 있는 것 같은데 추천을 안 돌리고 옮기고 나면 연산을 해서").
/// 피해가 가장 큰 것을 고르되 전투력(버티기 · 묶기 포함)이 지금보다 약해지거나 과거 상대에게 덜 이기는 것은 권하지 않는다.
/// </summary>
public sealed partial class RecommendationEngine
{
    /// <summary>순서까지 맞춰 볼 상위 조합 수.</summary>
    private const int ComboFinalists = 24;

    /// <summary>고르라고 내놓을 조합 수(사용자 "추천1,2 나오고 내가 고를 수 있게").</summary>
    private const int ComboChoices = 2;

    public ComboResult FindStrongest(GameSnapshot snapshot, Func<string, string>? cardName = null, double budgetSeconds = 20)
    {
        if (_simulator is null)
            return ComboResult.None(Lang.T("카드 데이터가 없어 계산할 수 없음"), 0, false);
        var previous = (t_boardSlots, BattleSimulator.AmbientPlayer, BattleSimulator.AmbientDay, BattleSimulator.AmbientStove, BattleSimulator.PositionFreeRandom);
        AnalysisTimer.Begin();
        try
        {
            t_boardSlots = snapshot.BoardSlots;
            BattleSimulator.AmbientDay = snapshot.Day;
            BattleSimulator.AmbientPlayer = WithExpectedIncoming(snapshot);
            var offset = snapshot.EffectiveSockets.Min();
            // 언제나 복사본으로: 평소 추천 계산과 같은 때 돌아도 카드의 보정값(LiveBonus)을 서로 건드리지 않는다.
            var shifted = Shifted(snapshot, offset);
            BattleSimulator.AmbientStove = BattleSimulator.StoveSocket(shifted);
            BattleSimulator.PositionFreeRandom = true;
            return AnalysisTimer.Measure(Lang.T("조합 계산"), () => FindStrongestCore(shifted, _simulator, cardName ?? (n => n), budgetSeconds));
        }
        finally
        {
            AnalysisTimer.End();
            (t_boardSlots, BattleSimulator.AmbientPlayer, BattleSimulator.AmbientDay, BattleSimulator.AmbientStove, BattleSimulator.PositionFreeRandom) = previous;
        }
    }

    private static ComboResult FindStrongestCore(GameSnapshot snapshot, BattleSimulator simulator, Func<string, string> cardName, double budgetSeconds)
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        simulator.Calibrate(snapshot.Board, snapshot.Skills, snapshot.Attributes);
        foreach (var card in snapshot.Stash.Where(c => c.IsItem))
            simulator.Calibrate(new[] { card }, snapshot.Skills, snapshot.Attributes);

        var now = snapshot.Board.Where(c => c.IsItem).OrderBy(c => c.Socket ?? 99)
            .Select(c => new Candidate(c, c.Id ?? c.DisplayName, Width(c.Size), false, 0)).ToList();
        var all = now.Where(c => !IsTicket(c.Card))
            .Concat(snapshot.Stash.Where(c => c.IsItem && !IsTicket(c) && !NoCombatRole(c, simulator.Database))
                .Select(c => new Candidate(c, c.Id ?? c.DisplayName, Width(c.Size), true, 0)))
            .ToList();
        if (all.Count == 0)
            return ComboResult.None(Lang.T("보드와 보관함에 아이템이 없음"), 0, true);

        BattleResult Run(List<Candidate> order) => simulator.Run(order.Select(c => c.Card), snapshot.Skills);
        var current = Run(now);
        // 피해가 기준. 전투력이 지금보다 떨어지는 만큼은 크게 깎아, 버티기를 버리고 피해만 올린 조합이 위로 오지 않게.
        double Score(BattleResult r) => r.WeightedDamage - 3 * Math.Max(0, current.Power + 1 - r.Power);

        // 1) 칸에 들어가는 조합을 모두(더 넣을 수 있는데 안 넣은 것은 빼고). 너무 많으면 혼자서도 센 것 · 지금과 가까운 것부터 시간 안에서.
        var (sets, complete) = ComboSets(all, BoardSlots);
        if (sets.Count > 500)
        {
            var solo = BattleSimulator.Map(all, c => Math.Max(0, Score(Run(new List<Candidate> { c })) - Score(Run(new List<Candidate>()))));
            var value = all.Select((c, i) => (c, v: solo[i])).ToDictionary(x => x.c, x => x.v);
            var byValue = sets.OrderByDescending(s => s.Sum(c => value[c])).ToList();
            var byNear = sets.OrderBy(s => s.Count(c => c.InStash)).ToList();
            sets = byValue.Zip(byNear, (a, b) => new[] { a, b }).SelectMany(x => x).Distinct().ToList();
        }
        var scored = new List<(List<Candidate> Order, double Score)>();
        for (var i = 0; i < sets.Count; i += 200)
        {
            if (i > 0 && clock.Elapsed.TotalSeconds > budgetSeconds * 0.5)
            {
                complete = false;
                break;
            }
            AnalysisTimer.Note(Lang.F($"조합 {i:N0}/{sets.Count:N0}개"));
            var chunk = sets.Skip(i).Take(200).ToList();
            var points = BattleSimulator.Map(chunk, s => Score(Run(s)));
            scored.AddRange(chunk.Select((s, k) => (s, points[k])));
        }
        var tried = scored.Count;

        // 2) 상위 조합은 순서까지: 자리 효과가 달라지는 맞바꾸기 · 옮기기를 더 안 나아질 때까지.
        var finalists = scored.OrderByDescending(x => x.Score).Take(ComboFinalists).Select(x => x.Order).ToList();
        if (now.Count > 0)
            finalists.Add(now);
        var ordered = new List<(List<Candidate> Order, double Score)>();
        for (var i = 0; i < finalists.Count; i++)
        {
            if (i > 0 && clock.Elapsed.TotalSeconds > budgetSeconds * 0.8)
            {
                complete = false;
                break;
            }
            AnalysisTimer.Note(Lang.F($"순서 맞추기 {i + 1}/{finalists.Count}"));
            ordered.Add(ComboOrder(finalists[i], Run, Score, simulator, snapshot.Skills));
        }

        // 3) 가장 센 것부터 과거 비슷한 날짜 상대와 붙여, 지금 보드보다 덜 이기는 것은 거른다.
        var better = ordered.Select(x => (x.Order, Result: Run(x.Order), x.Score))
            .Where(x => x.Result.WeightedDamage > current.WeightedDamage + 1 && x.Result.TotalDamage > current.TotalDamage + 1 && x.Result.Power > current.Power + 0.5)
            .OrderByDescending(x => x.Score).ToList();
        var scope = complete ? Lang.F($"조합 {tried:N0}개 전부 확인") : Lang.F($"조합 {tried:N0}개 확인(시간 제한)");
        if (better.Count == 0)
            return ComboResult.None(Lang.F($"더 센 조합 없음 · {scope}"), tried, complete);
        static double Percent(double a, double b) => a <= 0 ? 100 : (b / a - 1) * 100;
        AnalysisTimer.Note(Lang.T("과거 상대와 붙여 보기"));
        var nowWins = GauntletWins(simulator, snapshot, now.Select(c => c.Card).ToList(), Lang.T("지금 보드"));
        // 덜 이기는 조합은 숨기지 않고 ⚠ 로 뒤에 둔다: 고르는 것은 사용자(사용자 "내가 고를 수 있게").
        var riskyChoices = new List<ComboChoice>();
        var choices = new List<ComboChoice>();
        var shown = new HashSet<string>();
        var fights = 0;
        foreach (var pick in better)
        {
            if (choices.Count >= ComboChoices || fights >= 6)
                break;
            // 순서만 다른 같은 조합은 고를 거리가 아니다: 아이템이 다른 것만.
            var set = string.Join(",", pick.Order.Select(c => c.Key).OrderBy(x => x, StringComparer.Ordinal));
            if (shown.Contains(set))
                continue;
            fights++;
            var wins = nowWins is null ? null : GauntletWins(simulator, snapshot, pick.Order.Select(c => c.Card).ToList(), Lang.T("찾은 조합"));
            var risky = wins is { } w && nowWins is { } n && w.Wins < n.Wins;
            var gain = Lang.F($"{current.Seconds}초 총 피해 {current.TotalDamage:N0} → {pick.Result.TotalDamage:N0} (+{Percent(current.TotalDamage, pick.Result.TotalDamage):0}%)");
            var fought = wins is { } w2 && nowWins is { } n2 ? Lang.F($"과거 상대 {n2.Count}명에게 {n2.Wins}승 → {w2.Wins}승") : null;
            var notes = new List<string> { Lang.F($"조합 계산: {gain} · {scope}") };
            if (fought is not null)
                notes.Add(Lang.T("조합 계산: ") + fought);
            var slots = Pack(pick.Order);
            var used = pick.Order.Select(c => c.Card).ToHashSet();
            var up = pick.Order.Where(c => c.InStash).Select(c => c.Card).ToList();
            var down = now.Where(c => !used.Contains(c.Card)).Select(c => c.Card).ToList();
            shown.Add(set);
            var lines = new List<string> { Lang.F($"딜 {current.TotalDamage:N0} → {pick.Result.TotalDamage:N0} (+{Percent(current.TotalDamage, pick.Result.TotalDamage):0}%)") };
            if (fought is not null)
                lines.Add((risky ? Lang.T("⚠ 덜 이김: ") : "") + fought);
            if (up.Count > 0)
                lines.Add("+ " + string.Join(", ", up.Select(c => cardName(c.DisplayName))));
            if (down.Count > 0)
                lines.Add("− " + string.Join(", ", down.Select(c => cardName(c.DisplayName))));
            if (up.Count + down.Count == 0)
                lines.Add(Lang.T("자리만 바꿈"));
            (risky ? riskyChoices : choices).Add(new ComboChoice(new PlacementPlan
            {
                Slots = BoardSlots,
                Current = current,
                Planned = pick.Result,
                Board = slots.OrderBy(s => s.Socket).Select(s => new PlacedCard
                {
                    Card = s.Item.Card, Socket = s.Socket, Width = s.Item.Width, FromStash = s.Item.InStash,
                    Moved = s.Item.InStash || s.Item.Card.Socket != s.Socket,
                }).ToList(),
                FromStash = up,
                ToStash = down,
                Reasons = up.ToDictionary(c => c, _ => Lang.T("조합 계산에서 찾음")).Concat(down.ToDictionary(c => c, _ => Lang.T("더 센 조합에 안 들어감")))
                    .ToDictionary(x => x.Key, x => x.Value),
                Notes = notes,
            }, lines, risky));
        }
        choices.AddRange(riskyChoices.Take(ComboChoices - choices.Count));
        if (choices.Count > 0)
            return new ComboResult(choices, Lang.F($"더 센 조합 {choices.Count}개 · {scope}"), tried, complete);
        return ComboResult.None(Lang.F($"더 센 조합 없음 · {scope}"), tried, complete);
    }

    /// <summary>칸 안에 들어가고 더 넣을 아이템이 없는 조합들(순서는 지금 보드 순서 → 보관함). 20만 개를 넘으면 거기까지만.</summary>
    private static (List<List<Candidate>> Sets, bool Complete) ComboSets(List<Candidate> all, int slots)
    {
        const int max = 200_000;
        var sets = new List<List<Candidate>>();
        var picked = new List<Candidate>();
        var skipped = new List<int>(); // 건너뛴 아이템의 칸 수: 남은 칸에 들어가면 꽉 찬 조합이 아니다.
        var complete = true;
        void Go(int i, int free)
        {
            if (sets.Count >= max)
            {
                complete = false;
                return;
            }
            if (i == all.Count)
            {
                if (picked.Count > 0 && skipped.All(w => w > free))
                    sets.Add(picked.ToList());
                return;
            }
            if (all[i].Width <= free)
            {
                picked.Add(all[i]);
                Go(i + 1, free - all[i].Width);
                picked.RemoveAt(picked.Count - 1);
            }
            skipped.Add(all[i].Width);
            Go(i + 1, free);
            skipped.RemoveAt(skipped.Count - 1);
        }
        Go(0, slots);
        return (sets, complete);
    }

    /// <summary>한 조합의 가장 센 순서. 5개 이하면 모든 순서, 많으면 맞바꾸기 · 옮기기로 나아지는 동안(두 출발점).</summary>
    private static (List<Candidate> Order, double Score) ComboOrder(List<Candidate> set, Func<List<Candidate>, BattleResult> run,
        Func<BattleResult, double> score, BattleSimulator simulator, IReadOnlyList<CardInfo> skills)
    {
        var best = (Order: set, Score: score(run(set)));
        var positional = PositionalEffects.Of(set.Select(c => c.Card).Concat(skills), simulator.Database);
        if (positional.IsEmpty || set.Count < 2)
            return best;
        var seen = new HashSet<string> { positional.Signature(set.Select(c => c.Card).ToList()) };
        List<List<Candidate>> Fresh(IEnumerable<List<Candidate>> orders) =>
            orders.Where(o => seen.Add(positional.Signature(o.Select(c => c.Card).ToList()))).ToList();
        (List<Candidate> Order, double Score) Top(List<List<Candidate>> orders, (List<Candidate> Order, double Score) from)
        {
            var points = BattleSimulator.Map(orders, o => score(run(o)));
            for (var i = 0; i < orders.Count; i++)
                if (points[i] > from.Score + 0.5)
                    from = (orders[i], points[i]);
            return from;
        }
        if (set.Count <= 5)
            return Top(Fresh(Permutations(set)), best);
        foreach (var start in new[] { set, Enumerable.Reverse(set).ToList() })
        {
            var at = (Order: start, Score: score(run(start)));
            for (var round = 0; round < 6; round++)
            {
                var next = Top(Fresh(ComboNeighbors(at.Order)), at);
                if (ReferenceEquals(next.Order, at.Order))
                    break;
                at = next;
            }
            if (at.Score > best.Score + 0.5)
                best = at;
        }
        return best;
    }

    private static IEnumerable<List<Candidate>> ComboNeighbors(List<Candidate> order)
    {
        for (var i = 0; i < order.Count; i++)
        {
            for (var j = i + 1; j < order.Count; j++)
            {
                var swapped = order.ToList();
                (swapped[i], swapped[j]) = (swapped[j], swapped[i]);
                yield return swapped;
            }
            for (var k = 0; k < order.Count; k++)
            {
                if (Math.Abs(k - i) <= 1)
                    continue;
                var moved = order.ToList();
                moved.RemoveAt(i);
                moved.Insert(k, order[i]);
                yield return moved;
            }
        }
    }
}
