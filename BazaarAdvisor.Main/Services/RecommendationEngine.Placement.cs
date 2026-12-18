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
        BattleSimulator? simulator = null)
    {
        var candidates = new List<Candidate>();
        foreach (var (card, inStash) in snapshot.Board.Select(c => (c, false)).Concat(snapshot.Stash.Select(c => (c, true))))
        {
            if (!card.IsItem || IsTicket(card))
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

        var chosen = candidates.Count <= ExhaustiveLimit
            ? ChooseExhaustive(candidates, pairBonus)
            : ChooseGreedy(candidates);
        // 이기는 힘(전투 시뮬레이션)으로 한 번 더 다듬는다.
        if (simulator is not null)
            chosen = ImproveWithSimulation(candidates, chosen, pairBonus, simulator, snapshot.Skills);

        // 붙여 둘 쌍: 가능성이 어느 정도 되는 빌드 것만.
        var adjacency = new Dictionary<(string, string), double>();
        foreach (var build in catalog.Builds.Where(b => probability[b.Id] >= 0.15))
        {
            foreach (var pair in build.Adjacent.Where(p => p.Count == 2).Select(p => PairKey(index, p)).Distinct())
                adjacency[pair] = adjacency.GetValueOrDefault(pair) + probability[build.Id];
        }
        var chosenKeys = chosen.Select(c => c.Key).ToHashSet();
        var activeAdjacency = adjacency
            .Where(a => a.Key.Item1 != a.Key.Item2 && chosenKeys.Contains(a.Key.Item1) && chosenKeys.Contains(a.Key.Item2))
            .ToDictionary(a => a.Key, a => a.Value);

        var slots = activeAdjacency.Count > 0
            ? LayoutAdjacent(chosen, activeAdjacency)
            : LayoutInPlace(chosen) ?? Pack(OrderByCurrent(chosen));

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
        foreach (var (pair, _) in activeAdjacency.OrderByDescending(a => a.Value))
        {
            var a = placed.First(p => index.Key(p.Card.DisplayName) == pair.Item1);
            var b = placed.First(p => index.Key(p.Card.DisplayName) == pair.Item2);
            var na = cardName(a.Card.DisplayName);
            var nb = cardName(b.Card.DisplayName);
            notes.Add(Touching(index, placed, pair)
                ? $"{na} ↔ {nb} 붙여 둡니다 (가이드)"
                : $"{na} ↔ {nb} 붙이지 못했습니다");
        }
        foreach (var (pair, _) in pairBonus.Where(p => p.Value > 0 && !activeAdjacency.ContainsKey(p.Key)).OrderByDescending(p => p.Value))
        {
            var a = placed.FirstOrDefault(p => index.Key(p.Card.DisplayName) == pair.Item1);
            var b = placed.FirstOrDefault(p => index.Key(p.Card.DisplayName) == pair.Item2);
            if (a is null || b is null || ReferenceEquals(a, b))
                continue;
            var na = cardName(a.Card.DisplayName);
            var nb = cardName(b.Card.DisplayName);
            notes.Add($"{na} + {nb} 시너지를 보드에서 켭니다");
        }
        var free = BoardSlots - placed.Sum(p => p.Width);
        if (free > 0)
            notes.Add($"빈칸 {free}칸 — 아이템을 더 사도 됩니다");

        var reasons = new Dictionary<CardInfo, string>();
        foreach (var card in fromStash)
            reasons[card] = MoveReason(card, catalog, index, probability, target, up: true);
        foreach (var card in toStash)
            reasons[card] = MoveReason(card, catalog, index, probability, target, up: false);

        var currentResult = simulator?.Run(snapshot.Board.Where(c => c.IsItem).OrderBy(c => c.Socket ?? 99), snapshot.Skills);
        var plannedResult = simulator?.Run(placed.Select(p => p.Card), snapshot.Skills);

        return new PlacementPlan
        {
            Slots = BoardSlots,
            Current = currentResult,
            Planned = plannedResult,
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
            return $"목표 빌드({target!.Guide.DisplayName}) {RoleLabel(targetRole.Value)}" + (up ? "" : "지만 칸이 부족함");

        var other = catalog.Builds
            .Select(b => (Build: b, Role: index.GetRole(b, card)))
            .Where(x => x.Role is not null)
            .OrderByDescending(x => probability[x.Build.Id])
            .FirstOrDefault();
        if (other.Role is not null)
        {
            var p = probability[other.Build.Id];
            return up
                ? $"{other.Build.DisplayName} {RoleLabel(other.Role.Value)} (가능성 {p:P0})"
                : $"{other.Build.DisplayName}용인데 그 빌드 가능성이 {p:P0}로 낮음";
        }
        return up ? "가이드에 없지만 빈칸보다 나음" : "유력 빌드 어디에도 안 쓰임";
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
    private static bool IsTicket(CardInfo card) => card.InternalName?.StartsWith('[') == true;

    private static string? RoleOf(CatalogIndex index, BuildGuide guide, CardInfo card)
    {
        var role = index.GetRole(guide, card);
        return role is null ? null : RoleLabel(role.Value);
    }

    private sealed record Candidate(CardInfo Card, string Key, int Width, bool InStash, double Value);

    private sealed record Slot(Candidate Item, int Socket);
}
