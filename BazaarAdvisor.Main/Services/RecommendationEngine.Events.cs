using System.Text.Json;
using BazaarAdvisor.Main.Models;

namespace BazaarAdvisor.Main.Services;

/// <summary>
/// 이벤트·상인 선택지: 게임 데이터의 SelectionContext(무엇이 얼마의 확률로 나오는지)를 읽어 기대 전투력을 낸다.
///  - 그룹마다 RandomWeight(나올 비중)와 전제 조건(날짜, 가진 스킬)이 있다. 조건이 안 맞는 그룹은 뺀다.
///  - 그룹의 후보(Id 목록 또는 종류·영웅·태그·크기 조건)를 하나하나 시뮬레이션해 값을 매긴다.
///  - 여러 개가 보이고 그중 하나를 고르므로, 그룹 값 = 상위 3개 평균. 전체 = 비중 가중 평균.
/// 아이템은 빈칸에 넣거나(없으면) 보드에서 가장 덜 쓰이는 아이템과 바꿔 본다. 스킬은 더해 보고, 전투는 승패를 본다.
/// </summary>
public sealed partial class RecommendationEngine
{
    private const int PoolSampleLimit = 120;

    /// <summary>스킬은 공짜 영구 효과라 지금 보드에서 당장 안 쓰여도 기본 가치를 준다(전투력 단위).</summary>
    internal const double SkillFloor = 150;

    private sealed class EventValuer
    {
        private readonly BattleSimulator _sim;
        private readonly ICardDatabase _db;
        private readonly GameSnapshot _snapshot;
        private readonly List<CardInfo> _board;
        private readonly List<CardInfo> _skills;
        private readonly BattleResult _baseline;
        private readonly Dictionary<string, double> _cache = new();
        private List<(CardInfo Card, double Contribution)>? _contributions;

        public EventValuer(BattleSimulator sim, GameSnapshot snapshot, List<CardInfo> board, List<CardInfo> skills, BattleResult baseline)
        {
            _sim = sim;
            _db = sim.Database;
            _snapshot = snapshot;
            _board = board;
            _skills = skills;
            _baseline = baseline;
        }

        /// <summary>이벤트·상인의 기대 전투력과, 나오면 좋은 것 상위 몇 개.</summary>
        public (double Expected, List<(CardEntry Entry, double Value)> Best, int PoolSize)? Evaluate(CardEntry entry, string? tier, int depth = 0)
        {
            if (entry.SelectionContext is not { } context || !context.TryGetProperty("SpawnContext", out var spawn))
                return null;
            return EvaluateSpawn(spawn, tier, depth);
        }

        /// <summary>고르면 카드를 나눠 주는 단계(예: "무료 스킬 고르기", "무작위 스킬"). 능력의 SpawnContext로 평가한다.</summary>
        public (double Expected, List<(CardEntry Entry, double Value)> Best, int PoolSize)? EvaluateDeal(CardEntry entry, string? tier, int depth)
        {
            if (entry.Abilities is not { ValueKind: JsonValueKind.Object } abilities)
                return null;
            foreach (var ability in abilities.EnumerateObject().Select(p => p.Value))
            {
                if (ability.TryGetProperty("Action", out var action) && Str(action, "$type") == "TActionGameDealCards" &&
                    action.TryGetProperty("SpawnContext", out var spawn) && spawn.ValueKind == JsonValueKind.Object)
                    return EvaluateSpawn(spawn, tier, depth);
            }
            return null;
        }

        private (double Expected, List<(CardEntry Entry, double Value)> Best, int PoolSize)? EvaluateSpawn(JsonElement spawn, string? tier, int depth)
        {
            if (!spawn.TryGetProperty("Groups", out var groups) || groups.ValueKind != JsonValueKind.Array)
                return null;

            // 이벤트 자체 규칙: 나오는 등급(예: 브론즈만), 몇 개를 보여 주는지/주는지(Limit).
            var allowedTier = tier;
            if (spawn.TryGetProperty("Behaviors", out var behaviors) && behaviors.ValueKind == JsonValueKind.Array)
                foreach (var b in behaviors.EnumerateArray())
                    if (Str(b, "$type") == "TSpawnBehaviorTier" && !(b.TryGetProperty("IsNot", out var bn) && bn.ValueKind == JsonValueKind.True))
                        allowedTier = Items(b, "Tiers").Select(x => x.GetString()).LastOrDefault() ?? allowedTier;
            var limit = spawn.TryGetProperty("Limit", out var lim) && lim.ValueKind == JsonValueKind.Object ? (int)Num(lim, "Value") : 0;

            // 후보마다 (값, 나올 확률). 그룹 비중을 그룹 안 후보 수로 나눈다.
            var weighted = new List<(CardEntry Entry, double Value, double P)>();
            var poolSize = 0;
            foreach (var group in groups.EnumerateArray())
            {
                if (!GroupAllowed(group))
                    continue;
                var weight = group.TryGetProperty("RandomWeight", out var w) && w.ValueKind == JsonValueKind.Number ? w.GetDouble() : 1;
                if (weight <= 0)
                    weight = 1;
                var pool = Pool(group, allowedTier).ToList();
                if (pool.Count == 0)
                    continue;
                poolSize += pool.Count;
                foreach (var e in pool)
                    weighted.Add((e, Value(e, allowedTier, depth), weight / pool.Count));
            }
            if (weighted.Count == 0)
                return null;

            // 보이는 k개 중 가장 좋은 것을 고른다고 보고 기대값을 낸다(한 개만 주면 그냥 평균).
            var k = limit > 0 ? limit : Math.Min(3, weighted.Count);
            var total = weighted.Sum(x => x.P);
            var sorted = weighted.OrderBy(x => x.Value).ToList();
            double cdf = 0, expected = 0;
            foreach (var x in sorted)
            {
                var before = Math.Pow(cdf, k);
                cdf += x.P / total;
                expected += x.Value * (Math.Pow(Math.Min(1, cdf), k) - before);
            }
            var best = weighted
                .GroupBy(x => x.Entry.Id)
                .Select(g => (g.First().Entry, g.First().Value))
                .OrderByDescending(x => x.Value)
                .Take(3)
                .ToList();
            return (expected, best, poolSize);
        }
        /// <summary>전리품(이긴 상대의 아이템·스킬) 각각의 값, 좋은 순.</summary>
        public List<(CardInfo Card, double Value)> Loot(IEnumerable<CardInfo> cards) =>
            cards
                .Select(c => (Card: c, Entry: _db.FindById(c.TemplateId) ?? _db.Find(c.DisplayName)))
                .Where(x => x.Entry is not null)
                .Select(x => (x.Card, Value: Value(x.Entry!, x.Card.Tier, 1)))
                .OrderByDescending(x => x.Value)
                .ToList();

        private double Value(CardEntry entry, string? tier, int depth)
        {
            var key = $"{entry.Id}|{tier}";
            if (_cache.TryGetValue(key, out var cached))
                return cached;
            _cache[key] = 0; // 순환 방지
            var card = new CardInfo
            {
                TemplateId = entry.Id, Name = entry.Name, InternalName = entry.Name, Type = entry.Type,
                Tier = TierFor(entry, tier), Size = entry.Size,
            };
            double value = 0;
            try
            {
                if (entry.Type == "Item")
                    value = ItemGain(card);
                else if (entry.Type == "Skill")
                    value = SkillFloor + Math.Max(0, _sim.Run(_board, _skills.Append(card)).Power - _baseline.Power);
                else if (entry.Type == "CombatEncounter" &&
                         FightForecast.Predict(_sim, _db, _snapshot, card) is { } fight)
                    value = fight.Win switch { true => 600, false => -600, _ => 0 };
                else if (_sim.IsUpgrade(card))
                    value = _sim.Run(_board, _skills, upgrade: card).Power - _baseline.Power;
                else if (depth < 2 && Evaluate(entry, tier, depth + 1) is { } inner)
                    value = inner.Expected;
                else if (depth < 2 && EvaluateDeal(entry, tier, depth + 1) is { } dealt)
                    value = dealt.Expected;
            }
            catch
            {
                value = 0;
            }
            _cache[key] = value;
            return value;
        }

        /// <summary>아이템을 넣었을 때 전투력 변화: 빈칸이 있으면 그냥, 없으면 가장 덜 쓰이는 (크기가 맞는) 아이템과 바꾼다.</summary>
        private double ItemGain(CardInfo item)
        {
            var width = Width(item.Size);
            var used = _board.Sum(c => Width(c.Size));
            if (used + width <= BoardSlots)
                return _sim.Run(_board.Append(item), _skills).Power - _baseline.Power;

            _contributions ??= _board
                .Select(c => (c, _baseline.Power - _sim.Run(_board.Where(x => x != c), _skills).Power))
                .OrderBy(x => x.Item2)
                .ToList();
            foreach (var (weakest, _) in _contributions)
            {
                if (used - Width(weakest.Size) + width > BoardSlots)
                    continue;
                var next = _board.Select(c => c == weakest ? item : c);
                return Math.Max(0, _sim.Run(next, _skills).Power - _baseline.Power);
            }
            return 0;
        }

        private static string? TierFor(CardEntry entry, string? tier)
        {
            if (tier is null || entry.Tiers.Count == 0)
                return entry.StartingTier ?? tier;
            var wanted = Array.IndexOf(CardEntry.TierOrder, tier);
            var start = Array.IndexOf(CardEntry.TierOrder, entry.StartingTier ?? "Bronze");
            // 카드에 그 티어가 없으면 가진 것 중 가장 가까운 아래 티어.
            return CardEntry.TierOrder
                .Select((name, i) => (name, i))
                .Where(x => x.i >= start && x.i <= Math.Max(wanted, start) && entry.Tiers.ContainsKey(x.name))
                .Select(x => x.name)
                .LastOrDefault() ?? entry.StartingTier;
        }

        // ───────────── 그룹 조건 · 후보 ─────────────

        private bool GroupAllowed(JsonElement group)
        {
            if (!group.TryGetProperty("Prerequisites", out var pres) || pres.ValueKind != JsonValueKind.Array)
                return true;
            foreach (var pre in pres.EnumerateArray())
            {
                switch (Str(pre, "$type"))
                {
                    case "TPrerequisiteRun" when pre.TryGetProperty("Conditions", out var c) &&
                                                 Str(c, "$type") == "TRunConditionalCurrentDay":
                        if (!Compare(_snapshot.Day, Str(c, "ComparisonOperator"), Num(c, "CurrentDay")))
                            return false;
                        break;
                    case "TPrerequisiteCardCount":
                    {
                        // 대개 "이 스킬/아이템을 가졌으면" 조건. Id 조건만 센다.
                        if (!pre.TryGetProperty("Subject", out var subject) ||
                            !subject.TryGetProperty("Conditions", out var cond) || Str(cond, "$type") != "TCardConditionalId")
                            break;
                        var id = Str(cond, "Id");
                        var section = Str(subject, "TargetSection") ?? "";
                        var cards = section.Contains("Skill") ? _snapshot.Skills : _snapshot.Board.Concat(_snapshot.Stash);
                        var count = cards.Count(x => string.Equals(x.TemplateId, id, StringComparison.OrdinalIgnoreCase));
                        if (!Compare(count, Str(pre, "Comparison"), Num(pre, "Amount")))
                            return false;
                        break;
                    }
                }
            }
            return true;
        }

        private IEnumerable<CardEntry> Pool(JsonElement group, string? maxTier)
        {
            if (!group.TryGetProperty("Filters", out var filters) || filters.ValueKind != JsonValueKind.Array)
                return Enumerable.Empty<CardEntry>();
            var result = new List<CardEntry>();
            foreach (var filter in filters.EnumerateArray())
            {
                switch (Str(filter, "$type"))
                {
                    case "TSpawnFilterIdList" when filter.TryGetProperty("Ids", out var ids) && ids.ValueKind == JsonValueKind.Array:
                        result.AddRange(ids.EnumerateArray().Select(i => _db.FindById(i.GetString())).OfType<CardEntry>());
                        break;
                    case "TSpawnFilterQuery" when filter.TryGetProperty("Constraints", out var constraints):
                    {
                        var hero = _snapshot.Hero ?? "";
                        var matches = _db.All
                            .Where(e => e.Type is "Item" or "Skill")
                            .Where(e => e.Heroes.Count == 0 || e.Heroes.Contains("Common") || e.Heroes.Contains(hero))
                            .Where(e => Constraint(constraints, e, hero))
                            .Where(e => TierAllowed(e, maxTier))
                            .ToList();
                        // 후보가 많으면 고르게 일부만(계산 시간).
                        if (matches.Count > PoolSampleLimit)
                        {
                            var step = matches.Count / (double)PoolSampleLimit;
                            matches = Enumerable.Range(0, PoolSampleLimit).Select(i => matches[(int)(i * step)]).ToList();
                        }
                        result.AddRange(matches);
                        break;
                    }
                }
            }
            return result;
        }

        /// <summary>그 등급에 나올 수 있는 카드인지: 시작 등급이 더 높으면(예: 다이아 전용) 못 나온다.</summary>
        private static bool TierAllowed(CardEntry e, string? maxTier)
        {
            if (maxTier is null)
                return true;
            var max = Array.IndexOf(CardEntry.TierOrder, maxTier);
            var start = Array.IndexOf(CardEntry.TierOrder, e.StartingTier ?? "Bronze");
            return max < 0 || start <= max;
        }

        private static bool Constraint(JsonElement c, CardEntry e, string hero)
        {
            var isNot = c.TryGetProperty("IsNot", out var n) && n.ValueKind == JsonValueKind.True;
            bool result;
            switch (Str(c, "$type"))
            {
                case "ConstraintAnd":
                    return Items(c, "Constraints").All(x => Constraint(x, e, hero));
                case "ConstraintOr":
                    return Items(c, "Constraints").Any(x => Constraint(x, e, hero));
                case "ConstraintCardType":
                    result = Items(c, "Types").Any(x => x.GetString() == e.Type);
                    break;
                case "ConstraintHero":
                    result = Items(c, "Heroes").Any(x => e.Heroes.Contains(x.GetString() ?? ""));
                    break;
                case "ConstraintIsOnlyHero":
                    result = e.Heroes.Count == 1 && Items(c, "Heroes").Any(x => x.GetString() == e.Heroes[0]);
                    break;
                case "ConstraintTag":
                    result = Items(c, "Tags").Any(x => e.AllTags.Contains(x.GetString() ?? ""));
                    break;
                case "ConstraintHiddenTag":
                    result = Items(c, "HiddenTags").Any(x => e.AllTags.Contains(x.GetString() ?? ""));
                    break;
                case "ConstraintSize":
                    result = Items(c, "Sizes").Any(x => x.GetString() == e.Size);
                    break;
                case "ConstraintTier":
                    result = Items(c, "Tiers").Any(x => x.GetString() == e.StartingTier);
                    break;
                default:
                    result = true;
                    break;
            }
            return isNot ? !result : result;
        }

        private static bool Compare(double a, string? op, double b) => op switch
        {
            "Equal" => Math.Abs(a - b) < 1e-9,
            "NotEqual" => Math.Abs(a - b) >= 1e-9,
            "GreaterThan" => a > b,
            "GreaterThanOrEqual" => a >= b,
            "LessThan" => a < b,
            "LessThanOrEqual" => a <= b,
            _ => true,
        };

        private static string? Str(JsonElement e, string p) =>
            e.ValueKind == JsonValueKind.Object && e.TryGetProperty(p, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

        private static double Num(JsonElement e, string p) =>
            e.ValueKind == JsonValueKind.Object && e.TryGetProperty(p, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDouble() : 0;

        private static IEnumerable<JsonElement> Items(JsonElement e, string p) =>
            e.ValueKind == JsonValueKind.Object && e.TryGetProperty(p, out var v) && v.ValueKind == JsonValueKind.Array
                ? v.EnumerateArray()
                : Enumerable.Empty<JsonElement>();
    }
}
