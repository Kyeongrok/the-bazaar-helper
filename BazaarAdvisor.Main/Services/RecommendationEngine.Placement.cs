using BazaarAdvisor.Main.Models;

namespace BazaarAdvisor.Main.Services;

/// <summary>
/// 배치 추천: 보드+보관함 아이템 중 보드 10칸에 무엇을 어떤 순서로 둘지.
///
/// 1) 고르기: 아이템 가치(빌드 가능성으로 가중한 역할 점수 × 티어 배수) + 보드에 함께 놓인 시너지 쌍 점수를
///    최대로 하는 조합을 칸 수(소형 1, 중형 2, 대형 3) 안에서 찾는다. 가이드에 없는 아이템도 빈칸보단 낫게 작은 값을 준다.
///    점수가 같으면 지금 보드에 있는 아이템을 남긴다(쓸데없이 옮기지 않도록).
/// 2) 순서: 가이드의 "붙여 둘 쌍"(adjacent)이 있으면 그 쌍이 맞닿도록 왼쪽부터 붙여 놓는다.
///    붙일 쌍이 없으면 남는 아이템은 제자리에 두고 새 아이템만 빈칸에 넣는다.
/// </summary>
public sealed partial class RecommendationEngine
{
    /// <summary>이번 분석에서 쓸 수 있는 보드 칸 수(레벨에 따라 다름). Analyze가 스레드마다 정한다.</summary>
    [ThreadStatic] private static int t_boardSlots;

    internal static int BoardSlots => t_boardSlots > 0 ? t_boardSlots : 10;

    /// <summary>가이드에 없는 아이템의 가치. 빈칸(0)보다는 낫고 가이드 아이템(필러 2)보다는 낮다.</summary>
    private const double UnknownItemValue = 0.5;

    /// <summary>지금 보드에 있는 아이템에 주는 아주 작은 가산점(동점일 때 옮기지 않게).</summary>
    private const double StayBonus = 0.01;

    /// <summary>모든 조합을 다 보는 최대 후보 수. 넘으면 가치 밀도 순으로 탐욕적으로 고른다.</summary>
    private const int ExhaustiveLimit = 20;

    private static PlacementPlan PlanPlacement(
        GameSnapshot snapshot, BuildCatalog catalog, CatalogIndex index,
        Dictionary<string, double> probability, BuildScore? target, Func<string, string> cardName,
        BattleSimulator? simulator = null, Func<List<CardInfo>, List<CardInfo>, (List<CardInfo> Board, double Now, double Then)?>? byOdds = null)
    {
        var candidates = new List<Candidate>();
        // 솥(서로 다른 종류 수만큼 세짐)이 있으면, 스스로 하는 일이 없는 아이템도 보드에 없는 종류를 가져오면 쓸모가 있다.
        HashSet<string>? boardTypes = simulator is not null && snapshot.Board.Concat(snapshot.Stash).Any(c => c.IsItem && CountsTypes(c, simulator.Database))
            ? snapshot.Board.Where(c => c.IsItem && !CountsTypes(c, simulator.Database)).SelectMany(c => TypesOf(c, simulator.Database)).ToHashSet() : null;
        foreach (var (card, inStash) in snapshot.Board.Select(c => (c, false)).Concat(snapshot.Stash.Select(c => (c, true))))
        {
            if (!card.IsItem || IsTicket(card))
                continue;
            // 전투에 아무 일도 안 하는 보관함 아이템(비밀의 책 · 거름 장치 · 촉매: 대기 없음, 하루 시작 · 팔 때만 발동)은
            // 보드에 올릴 일이 없다: 후보에서 빼서 자리 시뮬레이션 경우의 수를 줄인다(사용자 지적).
            if (inStash && simulator is not null && NoCombatRole(card, simulator.Database) &&
                (boardTypes is null || TypesOf(card, simulator.Database).All(boardTypes.Contains)))
                continue;
            double value = 0;
            foreach (var build in catalog.Builds)
                value += probability[build.Id] * index.RoleWeight(build, card);
            value = value > 0 ? value * TierMultiplier(card.Tier) : UnknownItemValue;
            if (!inStash)
                value += StayBonus;
            candidates.Add(new Candidate(card, index.Key(card.DisplayName), Width(card.Size), inStash, value));
        }

        if (candidates.Count == 0)
            return PlacementPlan.Empty;

        // 함께 보드에 있으면 점수를 주는 쌍(키 순서 무관). 같은 쌍이 여러 빌드에 있으면 가능성만큼 더한다.
        var pairBonus = new Dictionary<(string, string), double>();
        foreach (var build in catalog.Builds)
        {
            foreach (var pair in build.Synergies.Concat(build.Adjacent).Where(p => p.Count == 2).Select(p => PairKey(index, p)).Distinct())
                pairBonus[pair] = pairBonus.GetValueOrDefault(pair) + probability[build.Id] * catalog.Weights.Synergy;
        }

        var guideChosen = candidates.Count <= ExhaustiveLimit
            ? ChooseExhaustive(candidates, pairBonus)
            : ChooseGreedy(candidates);

        // 붙여 둘 쌍: 가능성이 어느 정도 되는 빌드 것만.
        var adjacency = new Dictionary<(string, string), double>();
        foreach (var build in catalog.Builds.Where(b => probability[b.Id] >= 0.15))
        {
            foreach (var pair in build.Adjacent.Where(p => p.Count == 2).Select(p => PairKey(index, p)).Distinct())
                adjacency[pair] = adjacency.GetValueOrDefault(pair) + probability[build.Id];
        }

        // 구성 하나를 칸에 놓고(가이드 인접 쌍 → 시뮬레이션 순서) 그 배치와 전투력을 낸다.
        (List<Candidate> Chosen, List<Slot> Slots, string? OrderNote, Dictionary<(string, string), double> Active, double Power) Lay(List<Candidate> chosen)
        {
            var chosenKeys = chosen.Select(c => c.Key).ToHashSet();
            var active = adjacency
                .Where(a => a.Key.Item1 != a.Key.Item2 && chosenKeys.Contains(a.Key.Item1) && chosenKeys.Contains(a.Key.Item2))
                .ToDictionary(a => a.Key, a => a.Value);
            var laid = active.Count > 0
                ? LayoutAdjacent(chosen, active)
                : LayoutInPlace(chosen) ?? Pack(OrderByCurrent(chosen));
            // 인접 효과(옆 아이템 사용 시 치유, 왼쪽 아이템 가속 등)는 순서에 따라 전투력이 달라진다:
            // 시뮬레이션으로 자리를 바꿔 보며 가장 센 순서를 찾는다.
            string? note = null;
            if (simulator is not null && laid.Count >= 2)
            {
                var (ordered, before, after) = AnalysisTimer.Measure(Lang.T("배치 · 자리 순서 찾기"), () => OrderWithSimulation(laid, simulator, snapshot.Skills));
                if (ordered is not null)
                {
                    var why = NeighborChanges(laid, ordered, simulator.Database, cardName);
                    laid = ordered;
                    note = Lang.F($"자리 순서 최적화(인접 효과): 전투력 {before:0} → {after:0} (+{after - before:0})") +
                           (why.Count > 0 ? " — " + string.Join(" · ", why) : "");
                }
            }
            var power = simulator?.Run(laid.OrderBy(x => x.Socket).Select(x => x.Item.Card), snapshot.Skills).Power ?? 0;
            return (chosen, laid, note, active, power);
        }

        var guideSet = simulator is not null
            ? AnalysisTimer.Measure(Lang.T("배치 · 구성 고르기(가이드에서)"), () => ImproveWithSimulation(candidates, guideChosen, pairBonus, simulator, snapshot.Skills))
            : guideChosen;
        var layout = Lay(guideSet);
        // 이기는 게 목표: 가이드에서 출발한 구성이 지금 보드에서 출발해 다듬은 구성보다 약하면 지금 보드 쪽을 쓴다.
        if (simulator is not null)
        {
            var current = candidates.Where(c => !c.InStash).ToList();
            if (current.Count > 0)
            {
                var nowSet = AnalysisTimer.Measure(Lang.T("배치 · 구성 고르기(지금 보드에서)"), () => ImproveWithSimulation(candidates, current, pairBonus, simulator, snapshot.Skills));
                if (!nowSet.ToHashSet().SetEquals(guideSet))
                {
                    var fromNow = Lay(nowSet);
                    if (fromNow.Power > layout.Power + 0.5)
                        layout = fromNow;
                }
            }
        }
        // 바꾼 배치가 지금 보드(지금 자리 그대로)보다 세지 않으면 바꾸라고 하지 않는다: 순서 최적화가 지역 최적이라 다른 자리에서
        // 출발하면 지금보다 약한 배치(전투력 −154)를 내놓고, 그대로 바꾸면 또 다른 걸 추천하는 왕복이 생겼다(사용자 지적 "바꾸면 또 바꾸라고").
        if (simulator is not null)
        {
            var current = candidates.Where(c => !c.InStash).ToList();
            if (current.Count > 0 && LayoutInPlace(current) is { } inPlace)
            {
                var nowPower = simulator.Run(inPlace.OrderBy(x => x.Socket).Select(x => x.Item.Card), snapshot.Skills).Power;
                if (nowPower >= layout.Power - 0.5)
                {
                    var keys = current.Select(c => c.Key).ToHashSet();
                    var nowActive = adjacency.Where(a => a.Key.Item1 != a.Key.Item2 && keys.Contains(a.Key.Item1) && keys.Contains(a.Key.Item2))
                        .ToDictionary(a => a.Key, a => a.Value);
                    layout = (current, inPlace, null, nowActive, nowPower);
                }
            }
        }
        // 아이템을 넣고 빼는 추천은 과거 비슷한 날짜 상대들과 실제로 붙여 확인한다: 지금 아이템 그대로(순서만 다듬은 것)보다
        // 더 많이 이기지 않으면 아이템은 바꾸지 않는다(전투력 점수만 보고 버티기 −870 · 피해 +738 교체를 "+57"로 권하던 것 —
        // 실제 상대 90명과 붙이면 지금 보드 70승, 추천 68승).
        string? gauntletNote = null;
        double? winGain = null;
        if (simulator is not null)
        {
            var current = candidates.Where(c => !c.InStash).ToList();
            // 빼는 것 없이 빈칸에 넣기만 하는 배치는 묻지 않는다: 1일차엔 이길 확률이 바닥(20%대)에 붙어 거의 안 움직여, 보드 한 장 · 골드 11 에
            // 2골드 단검 · 송곳니를 "넣지 않음"이라며 0점으로 두고 나갔다(12-24 13판, 1일차 무기 113번 중 26번이 0점).
            if (current.Count > 0 && !current.All(layout.Chosen.Contains))
            {
                var keep = Lay(current);
                List<CardInfo> Order(IEnumerable<Slot> x) => x.OrderBy(y => y.Socket).Select(y => y.Item.Card).ToList();
                var versus = AnalysisTimer.Measure(Lang.T("배치 · 과거 상대와 붙여 보기"), () => GauntletCompare(simulator, snapshot, Order(layout.Slots), Order(keep.Slots)));
                if (versus is { } v)
                {
                    if (!WorthSwapping(v.Plan - v.Keep, layout.Power / Math.Max(1, keep.Power)))
                    {
                        // 교체는 안 해도 빈칸은 채운다.
                        var filled = FillFree(candidates, current, simulator, snapshot.Skills);
                        layout = filled.Count > current.Count && Lay(filled) is var full && full.Power > keep.Power + 0.5 ? full : keep;
                        // 순서만 바꾸는 것도 지금 자리보다 세지 않으면 그대로 둔다.
                        if (layout.Chosen.Count == current.Count && LayoutInPlace(current) is { } inPlace2)
                        {
                            var nowPower2 = simulator.Run(inPlace2.OrderBy(x => x.Socket).Select(x => x.Item.Card), snapshot.Skills).Power;
                            if (nowPower2 >= layout.Power - 0.5)
                                layout = (current, inPlace2, null, layout.Active, nowPower2);
                        }
                        gauntletNote = Lang.F($"아이템 교체는 권하지 않음: 비슷한 날짜 상대 {v.Count}명과 붙이면 이길 확률이 지금 {v.Keep:P0}, 바꾸면 {v.Plan:P0}");
                    }
                    else
                    {
                        winGain = v.Plan - v.Keep;
                        gauntletNote = Lang.F($"비슷한 날짜 상대 {v.Count}명과 붙이면 이길 확률 {v.Keep:P0} → 바꾸면 {v.Plan:P0}");
                    }
                }
            }
        }
        // 전투력으로는 안 뽑힌 보관함 카드 중 이길 확률을 뚜렷이 올리는 것이 있으면 그 카드를 넣는다.
        if (byOdds?.Invoke(layout.Slots.OrderBy(x => x.Socket).Select(x => x.Item.Card).ToList(),
                candidates.Where(c => c.InStash && !layout.Chosen.Contains(c)).Select(c => c.Card).ToList()) is { } odds)
        {
            var order = odds.Board.Select(c => candidates.First(x => ReferenceEquals(x.Card, c))).ToList();
            var keys = order.Select(c => c.Key).ToHashSet();
            layout = (order, Pack(order), null, layout.Active.Where(a => keys.Contains(a.Key.Item1) && keys.Contains(a.Key.Item2)).ToDictionary(a => a.Key, a => a.Value),
                simulator!.Run(odds.Board, snapshot.Skills).Power);
            winGain = (winGain ?? 0) + odds.Then - odds.Now;
            gauntletNote = Lang.F($"전투력은 비슷하거나 낮아도 비슷한 날짜 상대와 붙이면 이길 확률 {odds.Now:P0} → {odds.Then:P0}");
        }
        var chosen = layout.Chosen;
        var slots = layout.Slots;
        var orderNote = layout.OrderNote;
        var activeAdjacency = layout.Active;

        var placed = slots
            .OrderBy(s => s.Socket)
            .Select(s => new PlacedCard
            {
                Card = s.Item.Card,
                Socket = s.Socket,
                Width = s.Item.Width,
                FromStash = s.Item.InStash,
                Moved = s.Item.InStash || s.Item.Card.Socket != s.Socket,
                Role = target is null ? null : RoleOf(index, target.Guide, s.Item.Card),
            })
            .ToList();

        var chosenSet = chosen.Select(c => c.Card).ToHashSet();
        var toStash = candidates.Where(c => !c.InStash && !chosenSet.Contains(c.Card)).Select(c => c.Card).ToList();
        var fromStash = placed.Where(p => p.FromStash).Select(p => p.Card).ToList();

        var notes = new List<string>();
        if (orderNote is not null)
            notes.Add(orderNote);
        if (gauntletNote is not null)
            notes.Add(gauntletNote);
        foreach (var (pair, _) in activeAdjacency.OrderByDescending(a => a.Value))
        {
            var a = placed.First(p => index.Key(p.Card.DisplayName) == pair.Item1);
            var b = placed.First(p => index.Key(p.Card.DisplayName) == pair.Item2);
            var na = cardName(a.Card.DisplayName);
            var nb = cardName(b.Card.DisplayName);
            notes.Add(Touching(index, placed, pair)
                ? Lang.F($"{na} ↔ {nb} 붙여 둡니다 (가이드)")
                : Lang.F($"{na} ↔ {nb} 붙이지 못했습니다"));
        }
        foreach (var (pair, _) in pairBonus.Where(p => p.Value > 0 && !activeAdjacency.ContainsKey(p.Key)).OrderByDescending(p => p.Value))
        {
            var a = placed.FirstOrDefault(p => index.Key(p.Card.DisplayName) == pair.Item1);
            var b = placed.FirstOrDefault(p => index.Key(p.Card.DisplayName) == pair.Item2);
            if (a is null || b is null || ReferenceEquals(a, b))
                continue;
            // 둘 다 이미 보드에 있던 쌍은 이 배치가 새로 켜는 게 아니다(자리 바꾸기 이유로 오해하게 됨).
            if (!a.FromStash && !b.FromStash)
                continue;
            var na = cardName(a.Card.DisplayName);
            var nb = cardName(b.Card.DisplayName);
            notes.Add(Lang.F($"{na} + {nb} 시너지를 보드에서 켭니다"));
        }
        var free = BoardSlots - placed.Sum(p => p.Width);
        if (free > 0)
            notes.Add(Lang.F($"빈칸 {free}칸 — 아이템을 더 사도 됩니다"));

        var reasons = new Dictionary<CardInfo, string>();
        foreach (var card in fromStash)
            reasons[card] = MoveReason(card, catalog, index, probability, target, up: true);
        foreach (var card in toStash)
            reasons[card] = MoveReason(card, catalog, index, probability, target, up: false);

        var currentResult = simulator?.Run(snapshot.Board.Where(c => c.IsItem).OrderBy(c => c.Socket ?? 99), snapshot.Skills);
        var plannedResult = simulator?.Run(placed.Select(p => p.Card), snapshot.Skills);

        // 아이템마다 빼면 줄어드는 전투력(기여): 추 "내 아이템 피해 +20"처럼 남을 강화하는 아이템은 자기 피해가 0 이라
        // "카드별 30초 피해"에 안 나와 쓸모없어 보였다(사용자 지적 — 실제로는 빼면 피해 −940).
        var contribution = new Dictionary<string, double>();
        if (simulator is not null && currentResult is not null)
        {
            var nowBoard = snapshot.Board.Where(c => c.IsItem).OrderBy(c => c.Socket ?? 99).ToList();
            var without = AnalysisTimer.Measure(Lang.T("배치 · 카드별 기여"), () => BattleSimulator.Map(nowBoard, c =>
            {
                AnalysisTimer.Note(Lang.F($"{c.DisplayName ?? "?"} 빼 보기"));
                return simulator.Run(nowBoard.Where(x => !ReferenceEquals(x, c)), snapshot.Skills).Power;
            }));
            for (var i = 0; i < nowBoard.Count; i++)
            {
                var name = nowBoard[i].DisplayName ?? "?";
                contribution[name] = contribution.GetValueOrDefault(name) + currentResult.Power - without[i];
            }
        }

        return new PlacementPlan
        {
            WinGain = winGain,
            Slots = BoardSlots,
            Current = currentResult,
            Planned = plannedResult,
            Contribution = contribution,
            Board = placed,
            Reasons = reasons,
            ToStash = toStash,
            FromStash = fromStash,
            Notes = notes,
            Unchanged = fromStash.Count == 0 && toStash.Count == 0 && placed.All(p => !p.Moved),
        };
    }

    /// <summary>올리거나 내리는 카드의 가이드 기준 이유(목표 빌드 역할, 다른 빌드 역할, 가이드에 없음).</summary>
    private static string MoveReason(
        CardInfo card, BuildCatalog catalog, CatalogIndex index,
        Dictionary<string, double> probability, BuildScore? target, bool up)
    {
        var targetRole = target is null ? null : index.GetRole(target.Guide, card);
        if (targetRole is not null)
            return Lang.F($"목표 빌드({target!.Guide.DisplayName}) {RoleLabel(targetRole.Value)}") + (up ? "" : Lang.T("지만 칸이 부족함"));

        var other = catalog.Builds
            .Select(b => (Build: b, Role: index.GetRole(b, card)))
            .Where(x => x.Role is not null)
            .OrderByDescending(x => probability[x.Build.Id])
            .FirstOrDefault();
        if (other.Role is not null)
        {
            var p = probability[other.Build.Id];
            return up
                ? Lang.F($"{other.Build.DisplayName} {RoleLabel(other.Role.Value)} (가능성 {p:P0})")
                : Lang.F($"{other.Build.DisplayName}용인데 그 빌드 가능성이 {p:P0}로 낮음");
        }
        return up ? Lang.T("가이드에 없지만 빈칸보다 나음") : Lang.T("유력 빌드 어디에도 안 쓰임");
    }

    // ───────────────────────── 고르기 ─────────────────────────

    private static List<Candidate> ChooseExhaustive(List<Candidate> candidates, Dictionary<(string, string), double> pairBonus)
    {
        var n = candidates.Count;
        var bestMask = 0L;
        var bestScore = double.NegativeInfinity;
        for (long mask = 0; mask < 1L << n; mask++)
        {
            var width = 0;
            double score = 0;
            for (var i = 0; i < n && width <= BoardSlots; i++)
            {
                if ((mask & (1L << i)) == 0)
                    continue;
                width += candidates[i].Width;
                score += candidates[i].Value;
            }
            if (width > BoardSlots)
                continue;
            score += PairScore(candidates, mask, pairBonus);
            if (score > bestScore + 1e-9)
            {
                bestScore = score;
                bestMask = mask;
            }
        }
        return candidates.Where((_, i) => (bestMask & (1L << i)) != 0).ToList();
    }

    private static double PairScore(List<Candidate> candidates, long mask, Dictionary<(string, string), double> pairBonus)
    {
        if (pairBonus.Count == 0)
            return 0;
        var keys = new HashSet<string>();
        for (var i = 0; i < candidates.Count; i++)
        {
            if ((mask & (1L << i)) != 0)
                keys.Add(candidates[i].Key);
        }
        double score = 0;
        foreach (var (pair, bonus) in pairBonus)
        {
            if (pair.Item1 != pair.Item2 && keys.Contains(pair.Item1) && keys.Contains(pair.Item2))
                score += bonus;
        }
        return score;
    }

    private static List<Candidate> ChooseGreedy(List<Candidate> candidates)
    {
        var chosen = new List<Candidate>();
        var width = 0;
        foreach (var c in candidates.OrderByDescending(c => c.Value / c.Width))
        {
            if (width + c.Width > BoardSlots)
                continue;
            chosen.Add(c);
            width += c.Width;
        }
        return chosen;
    }

    // ───────────────────────── 순서 ─────────────────────────

    /// <summary>붙일 쌍이 없을 때: 남는 보드 아이템은 제자리, 새 아이템은 빈칸에. 안 들어가면 null.</summary>
    private static List<Slot>? LayoutInPlace(List<Candidate> chosen)
    {
        var used = new bool[BoardSlots];
        var slots = new List<Slot>();
        foreach (var c in chosen.Where(c => !c.InStash && c.Card.Socket is not null))
        {
            var start = c.Card.Socket!.Value;
            if (start < 0 || start + c.Width > BoardSlots || Enumerable.Range(start, c.Width).Any(i => used[i]))
                return null;
            for (var i = start; i < start + c.Width; i++)
                used[i] = true;
            slots.Add(new Slot(c, start));
        }
        // 큰 것부터 빈칸을 찾아야 덜 막힌다.
        foreach (var c in chosen.Where(c => c.InStash || c.Card.Socket is null).OrderByDescending(c => c.Width).ThenByDescending(c => c.Value))
        {
            var start = Enumerable.Range(0, BoardSlots - c.Width + 1)
                .Where(s => Enumerable.Range(s, c.Width).All(i => !used[i]))
                .DefaultIfEmpty(-1)
                .First();
            if (start < 0)
                return null;
            for (var i = start; i < start + c.Width; i++)
                used[i] = true;
            slots.Add(new Slot(c, start));
        }
        return slots;
    }

    /// <summary>붙일 쌍이 있을 때: 쌍으로 이어진 묶음마다 가장 많이 맞닿는 순서를 찾아 왼쪽부터 붙여 놓는다.</summary>
    private static List<Slot> LayoutAdjacent(List<Candidate> chosen, Dictionary<(string, string), double> adjacency)
    {
        // 쌍으로 이어진 아이템끼리 묶는다(같은 이름 여러 장은 첫 장만 묶음에 넣는다).
        var linkedKeys = adjacency.Keys.SelectMany(k => new[] { k.Item1, k.Item2 }).ToHashSet();
        var groupOf = new Dictionary<string, int>();
        var groups = new List<List<Candidate>>();
        var rest = new List<Candidate>();
        foreach (var c in chosen)
        {
            if (!linkedKeys.Contains(c.Key) || groups.Any(g => g.Any(x => x.Key == c.Key)))
            {
                rest.Add(c);
                continue;
            }
            groups.Add(new List<Candidate> { c });
        }
        // 이어진 묶음끼리 합친다.
        var merged = true;
        while (merged)
        {
            merged = false;
            for (var i = 0; i < groups.Count && !merged; i++)
            {
                for (var j = i + 1; j < groups.Count && !merged; j++)
                {
                    if (groups[i].Any(a => groups[j].Any(b => adjacency.ContainsKey(Ordered(a.Key, b.Key)))))
                    {
                        groups[i].AddRange(groups[j]);
                        groups.RemoveAt(j);
                        merged = true;
                    }
                }
            }
        }

        var units = groups
            .Select(g => BestOrder(g, adjacency))
            .Concat(rest.Select(c => new List<Candidate> { c }))
            .OrderBy(u => u.All(c => c.InStash) ? 1 : 0)
            .ThenBy(u => u.Where(c => !c.InStash).Select(c => c.Card.Socket ?? BoardSlots).DefaultIfEmpty(BoardSlots).Min())
            .ThenByDescending(u => u.Sum(c => c.Value))
            .SelectMany(u => u)
            .ToList();
        return Pack(units);
    }

    private static List<Candidate> BestOrder(List<Candidate> group, Dictionary<(string, string), double> adjacency)
    {
        if (group.Count > 7)
            return group;
        List<Candidate> best = group;
        var bestScore = double.NegativeInfinity;
        foreach (var perm in Permutations(group))
        {
            double score = 0;
            for (var i = 0; i + 1 < perm.Count; i++)
                score += adjacency.GetValueOrDefault(Ordered(perm[i].Key, perm[i + 1].Key));
            if (score > bestScore + 1e-9)
            {
                bestScore = score;
                best = perm;
            }
        }
        return best;
    }

    private static IEnumerable<List<Candidate>> Permutations(List<Candidate> items)
    {
        if (items.Count <= 1)
        {
            yield return new List<Candidate>(items);
            yield break;
        }
        for (var i = 0; i < items.Count; i++)
        {
            var others = items.Where((_, j) => j != i).ToList();
            foreach (var tail in Permutations(others))
            {
                tail.Insert(0, items[i]);
                yield return tail;
            }
        }
    }

    private static List<Candidate> OrderByCurrent(List<Candidate> chosen) => chosen
        .OrderBy(c => c.InStash ? 1 : 0)
        .ThenBy(c => c.Card.Socket ?? BoardSlots)
        .ThenByDescending(c => c.Value)
        .ToList();

    /// <summary>
    /// 아이템 순서를 바꿔(두 개 맞바꾸기, 하나를 다른 자리로 옮기기) 전투 시뮬레이션 힘이 가장 큰 순서를 찾는다.
    /// 지금 배치보다 조금이라도 세면 바꾼다(자리 바꾸기는 쉽다).
    /// </summary>
    private static (List<Slot>? Slots, double Before, double After) OrderWithSimulation(
        List<Slot> slots, BattleSimulator simulator, IReadOnlyList<CardInfo> skills)
    {
        var order = slots.OrderBy(s => s.Socket).Select(s => s.Item).ToList();
        double Power(List<Candidate> o) => simulator.Run(o.Select(c => c.Card), skills).Power;

        var before = Power(order);
        var best = before;
        // 자리에 따라 대상이 바뀌는 효과(이웃 · 왼쪽/오른쪽 · 맨 왼쪽/오른쪽)가 보는 카드가 그대로인 순서는 결과가 같다:
        // 그런 맞바꾸기는 시뮬레이션하지 않는다(사용자 "자리 바꿔도 별 차이 없는 건 넘기고").
        var positional = PositionalEffects.Of(order.Select(c => c.Card).Concat(skills), simulator.Database);
        if (positional.IsEmpty)
            return (null, before, before);
        for (var round = 0; round < 4; round++)
        {
            List<Candidate>? bestOrder = null;
            var roundBest = best;
            // 바꿔 볼 순서를 다 모아 CPU 코어 여러 개로 돌리고, 고르기는 예전 순서 그대로.
            var tries = new List<List<Candidate>>();
            var seen = new HashSet<string> { positional.Signature(order.Select(c => c.Card).ToList()) };
            void Try(List<Candidate> o)
            {
                if (seen.Add(positional.Signature(o.Select(c => c.Card).ToList())))
                    tries.Add(o);
            }
            for (var i = 0; i < order.Count; i++)
            {
                for (var j = i + 1; j < order.Count; j++)
                {
                    var swapped = order.ToList();
                    (swapped[i], swapped[j]) = (swapped[j], swapped[i]);
                    Try(swapped);
                }
                for (var k = 0; k < order.Count; k++)
                {
                    if (Math.Abs(k - i) <= 1)
                        continue; // 이웃과 자리 바꾸기는 위 맞바꾸기와 같다.
                    var moved = order.ToList();
                    var item = moved[i];
                    moved.RemoveAt(i);
                    moved.Insert(k > i ? k - 1 : k, item);
                    Try(moved);
                }
            }
            var powers = BattleSimulator.Map(tries, Power);
            for (var t = 0; t < tries.Count; t++)
            {
                if (powers[t] > roundBest + 0.5)
                {
                    roundBest = powers[t];
                    bestOrder = tries[t];
                }
            }
            if (bestOrder is null)
                break;
            order = bestOrder;
            best = roundBest;
        }

        // 자리 바꾸기는 쉬우니 조금이라도 세면 바꾼다(시뮬레이션 반올림 오차만 무시).
        if (best - before < 1)
            return (null, before, before);
        return (Pack(order), before, best);
    }

    /// <summary>보드 순서에서 자리 효과가 실제로 보는 것만 뽑은 요약: 같으면 시뮬 결과도 같다.</summary>
    private sealed class PositionalEffects
    {
        private readonly HashSet<string> _neighborOwners = new();      // 이웃 · 왼쪽/오른쪽 한 칸
        private readonly HashSet<string> _sideOwners = new();          // 왼쪽 전부 · 오른쪽 전부
        private readonly List<HashSet<string>?> _mostFilters = new();  // 맨 왼쪽/오른쪽(태그 조건, null 이면 아무 카드)
        private readonly ICardDatabase _db;

        private PositionalEffects(ICardDatabase db) => _db = db;

        public bool IsEmpty => _neighborOwners.Count == 0 && _sideOwners.Count == 0 && _mostFilters.Count == 0;

        private static string Ident(CardInfo c) => $"{c.TemplateId ?? c.DisplayName}|{c.Tier}|{c.Enchantment}";

        public static PositionalEffects Of(IEnumerable<CardInfo> cards, ICardDatabase db)
        {
            var fx = new PositionalEffects(db);
            foreach (var card in cards)
            {
                var entry = db.FindById(card.TemplateId) ?? db.Find(card.DisplayName);
                if (entry is null)
                    continue;
                var parts = new List<System.Text.Json.JsonElement>();
                if (entry.Abilities is { } ab) parts.Add(ab);
                if (entry.Auras is { } au) parts.Add(au);
                if (card.Enchantment is not null && entry.EnchantmentData is { ValueKind: System.Text.Json.JsonValueKind.Object } en &&
                    en.TryGetProperty(card.Enchantment, out var e))
                    parts.Add(e);
                foreach (var part in parts)
                    fx.Walk(part, Ident(card));
            }
            return fx;
        }

        private void Walk(System.Text.Json.JsonElement e, string owner)
        {
            if (e.ValueKind == System.Text.Json.JsonValueKind.Array)
            {
                foreach (var x in e.EnumerateArray())
                    Walk(x, owner);
                return;
            }
            if (e.ValueKind != System.Text.Json.JsonValueKind.Object)
                return;
            var type = e.TryGetProperty("$type", out var t) && t.ValueKind == System.Text.Json.JsonValueKind.String ? t.GetString() : null;
            var mode = e.TryGetProperty("TargetMode", out var m) && m.ValueKind == System.Text.Json.JsonValueKind.String ? m.GetString() : null;
            if (type == "TTargetCardPositional")
            {
                if (mode is "AllLeftCards" or "AllRightCards")
                    _sideOwners.Add(owner);
                else
                    _neighborOwners.Add(owner);
            }
            else if (type == "TTargetCardXMost")
            {
                HashSet<string>? tags = null;
                if (e.TryGetProperty("Conditions", out var cond) && cond.ValueKind == System.Text.Json.JsonValueKind.Object)
                {
                    var raw = cond.GetRawText();
                    // 태그 조건만 있으면 그 태그 카드끼리의 순서만 본다. 다른 조건이 섞이면 전체 순서를 본다.
                    if (!System.Text.RegularExpressions.Regex.Matches(raw, "\"\\$type\"\\s*:\\s*\"(\\w+)\"").Select(x => x.Groups[1].Value)
                            .Any(x => x is not ("TCardConditionalAnd" or "TCardConditionalTag" or "TCardConditionalHiddenTag")) &&
                        !raw.Contains("\"IsNot\":true") && !raw.Contains("\"Operator\":\"All\""))
                        tags = System.Text.RegularExpressions.Regex.Matches(raw, "\"Tags\"\\s*:\\s*\\[([^\\]]*)\\]")
                            .SelectMany(x => System.Text.RegularExpressions.Regex.Matches(x.Groups[1].Value, "\"(\\w+)\"").Select(y => y.Groups[1].Value))
                            .ToHashSet();
                    else
                        tags = new HashSet<string> { "*all-order*" };
                }
                _mostFilters.Add(tags);
            }
            foreach (var p in e.EnumerateObject())
                Walk(p.Value, owner);
        }

        private HashSet<string> TagsOf(CardInfo c)
        {
            var set = new HashSet<string>(c.Tags);
            if ((_db.FindById(c.TemplateId) ?? _db.Find(c.DisplayName)) is { } entry)
            {
                set.UnionWith(entry.AllTags);
                set.UnionWith(entry.Tags);
            }
            return set;
        }

        public string Signature(List<CardInfo> order)
        {
            var ids = order.Select(Ident).ToList();
            var sb = new System.Text.StringBuilder();
            for (var i = 0; i < ids.Count; i++)
            {
                if (_neighborOwners.Contains(ids[i]))
                    sb.Append($"N{ids[i]}<{(i > 0 ? ids[i - 1] : "")}>{(i + 1 < ids.Count ? ids[i + 1] : "")};");
                if (_sideOwners.Contains(ids[i]))
                    sb.Append($"S{ids[i]}<{string.Join(",", ids.Take(i).OrderBy(x => x, StringComparer.Ordinal))}>{string.Join(",", ids.Skip(i + 1).OrderBy(x => x, StringComparer.Ordinal))};");
            }
            foreach (var filter in _mostFilters)
            {
                if (filter is not null && filter.Contains("*all-order*"))
                {
                    sb.Append("A").Append(string.Join(",", ids)).Append(';');
                    continue;
                }
                var match = Enumerable.Range(0, ids.Count).Where(i => filter is null || filter.Count == 0 || TagsOf(order[i]).Overlaps(filter)).ToList();
                if (match.Count > 0)
                    sb.Append($"M{ids[match[0]]}|{(match.Count > 1 ? ids[match[1]] : "")}|{(match.Count > 1 ? ids[match[^2]] : "")}|{ids[match[^1]]};");
            }
            return sb.ToString();
        }
    }

    private static List<Slot> Pack(List<Candidate> ordered)
    {
        var slots = new List<Slot>();
        var socket = 0;
        foreach (var c in ordered)
        {
            slots.Add(new Slot(c, socket));
            socket += c.Width;
        }
        return slots;
    }

    private static bool Touching(CatalogIndex index, List<PlacedCard> placed, (string, string) pair)
    {
        for (var i = 0; i + 1 < placed.Count; i++)
        {
            var a = index.Key(placed[i].Card.DisplayName);
            var b = index.Key(placed[i + 1].Card.DisplayName);
            if (placed[i].Socket + placed[i].Width != placed[i + 1].Socket)
                continue;
            if (Ordered(a, b) == pair)
                return true;
        }
        return false;
    }

    // ───────────────────────── 공통 ─────────────────────────

    private static (string, string) PairKey(CatalogIndex index, List<string> pair) => Ordered(index.Key(pair[0]), index.Key(pair[1]));

    private static (string, string) Ordered(string a, string b) => string.CompareOrdinal(a, b) <= 0 ? (a, b) : (b, a);

    internal static int Width(string? size) => size switch
    {
        "Medium" => 2,
        "Large" => 3,
        _ => 1,
    };

    /// <summary>원정 티켓처럼 전투에 쓰이지 않는 아이템(내부 이름이 "[...]"로 시작).</summary>
    private static readonly HashSet<string> s_outOfCombatTriggers = new()
    {
        "TTriggerOnDayStarted", "TTriggerOnCardSold", "TTriggerOnCardSelected", "TTriggerOnEncounterSelected",
        "TTriggerOnCardPurchased", "TTriggerOnCardUpgraded", "TTriggerOnHourStarted", "TTriggerOnCardAddedToStash",
    };

    /// <summary>보드 아이템의 종류를 베껴 그 수만큼 세지는 카드인지(솥 …).</summary>
    internal static bool CountsTypes(CardInfo card, ICardDatabase db) =>
        (db.FindById(card.TemplateId) ?? db.Find(card.DisplayName))?.Auras is { ValueKind: System.Text.Json.JsonValueKind.Object } auras &&
        auras.GetRawText() is var raw && raw.Contains("TReferenceValueCardTagCount") && raw.Contains("TAuraActionCardAddTagsBySource");

    /// <summary>카드의 종류(원래 종류 + 런 중에 붙은 것). 전리품 표시(Loot)는 종류가 아니다.</summary>
    internal static IEnumerable<string> TypesOf(CardInfo card, ICardDatabase db) =>
        card.Tags.Concat((db.FindById(card.TemplateId) ?? db.Find(card.DisplayName))?.Tags ?? Enumerable.Empty<string>()).Where(t => t != "Loot").Distinct();

    /// <summary>대기 없고, 반응은 모두 전투 밖(하루 시작 · 팔기 · 고르기)이고, 오라는 가격만 바꾸는 아이템.</summary>
    public static bool NoCombatRole(CardInfo card, ICardDatabase db)
    {
        if (card.Attributes is { } attrs && attrs.TryGetValue("CooldownMax", out var cd) && cd > 0)
            return false;
        var entry = db.FindById(card.TemplateId) ?? db.Find(card.DisplayName);
        if (entry is null)
            return false;
        var abilities = entry.Abilities?.GetRawText() ?? "";
        foreach (System.Text.RegularExpressions.Match m in System.Text.RegularExpressions.Regex.Matches(abilities, "\"(TTrigger\\w+)\""))
            if (!s_outOfCombatTriggers.Contains(m.Groups[1].Value))
                return false;
        // 오라는 바꾸는 속성(Action.AttributeType)만 본다: 값 계산 안의 Custom_0 같은 참조는 상관없다.
        if (entry.Auras is { ValueKind: System.Text.Json.JsonValueKind.Object } auras)
            foreach (var aura in auras.EnumerateObject())
                if (aura.Value.ValueKind != System.Text.Json.JsonValueKind.Object ||
                    !aura.Value.TryGetProperty("Action", out var action) || action.ValueKind != System.Text.Json.JsonValueKind.Object ||
                    !action.TryGetProperty("AttributeType", out var attr) || attr.GetString() is not ("SellPrice" or "BuyPrice"))
                    return false;
        return true;
    }

    private static bool IsTicket(CardInfo card) => card.InternalName?.StartsWith('[') == true;

    private static string? RoleOf(CatalogIndex index, BuildGuide guide, CardInfo card)
    {
        var role = index.GetRole(guide, card);
        return role is null ? null : RoleLabel(role.Value);
    }

    /// <summary>
    /// 자리를 바꾸면 달라지는 인접 효과: 위치로 대상을 고르는 카드(왼쪽 · 오른쪽 · 양옆)마다 그 이웃이 어떻게 바뀌는지.
    /// 예: "절구 오른쪽: 마법 융단 → 타지디안 단검".
    /// </summary>
    private static List<string> NeighborChanges(List<Slot> before, List<Slot> after, ICardDatabase db, Func<string, string> cardName)
    {
        static List<CardInfo> Order(List<Slot> s) => s.OrderBy(x => x.Socket).Select(x => x.Item.Card).ToList();
        var b = Order(before);
        var a = Order(after);
        string Name(CardInfo? c) => c is null ? Lang.T("없음") : cardName(c.DisplayName);
        var result = new List<string>();
        foreach (var card in a)
        {
            var entry = db.FindById(card.TemplateId) ?? db.Find(card.DisplayName);
            var raw = (entry?.Abilities?.GetRawText() ?? "") + (entry?.Auras?.GetRawText() ?? "");
            if (!raw.Contains("TTargetCardPositional"))
                continue;
            var left = raw.Contains("\"LeftCard\"") || raw.Contains("\"Neighbor\"");
            var right = raw.Contains("\"RightCard\"") || raw.Contains("\"Neighbor\"");
            int ib = b.IndexOf(card), ia = a.IndexOf(card);
            if (ib < 0)
                continue;
            CardInfo? At(List<CardInfo> list, int i) => i >= 0 && i < list.Count ? list[i] : null;
            if (left && At(b, ib - 1) != At(a, ia - 1))
                result.Add(Lang.F($"{Name(card)} 왼쪽: {Name(At(b, ib - 1))} → {Name(At(a, ia - 1))}"));
            if (right && At(b, ib + 1) != At(a, ia + 1))
                result.Add(Lang.F($"{Name(card)} 오른쪽: {Name(At(b, ib + 1))} → {Name(At(a, ia + 1))}"));
        }
        return result.Take(4).ToList();
    }

    private sealed record Candidate(CardInfo Card, string Key, int Width, bool InStash, double Value);

    private sealed record Slot(Candidate Item, int Socket);
}
