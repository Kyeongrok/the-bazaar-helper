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

        /// <summary>후보에서 뺄 카드 id(템플릿): 리롤 때 이번 상점에서 이미 본 것(게임은 같은 방문에서 본 건 다시 안 보여 준다).</summary>
        public HashSet<string>? Exclude { get; set; }

        /// <summary>이 아이템을 사면 내 아이템 퀘스트가 오르는 몫(전투력).</summary>
        public Func<CardInfo, double>? QuestShare { get; init; }

        private bool _captureOffers;
        private bool _freeShop;
        private CardEntry? _merchant;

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
        public (double Expected, List<(CardEntry Entry, double Value)> Best, int PoolSize, int Pick)? Evaluate(CardEntry entry, string? tier, int depth = 0)
        {
            if (entry.SelectionContext is not { } context || !context.TryGetProperty("SpawnContext", out var spawn))
                return null;
            // 상인 규칙: 여러 개 구매 가능(CanSelectMultiple), 리롤 횟수(RerollRules).
            var multi = false;
            var rerolls = 0;
            var rerollCost = 0;
            var paid = false;
            if (context.TryGetProperty("Rules", out var rules) && rules.ValueKind == JsonValueKind.Object)
            {
                multi = rules.TryGetProperty("CanSelectMultiple", out var m) && m.ValueKind == JsonValueKind.True;
                paid = rules.TryGetProperty("SelectionIsFree", out var free) && free.ValueKind == JsonValueKind.False;
                if (rules.TryGetProperty("RerollRules", out var rr) && rr.ValueKind == JsonValueKind.Object)
                {
                    rerolls = (int)Math.Clamp(Num(rr, "TotalAllowedRerolls"), 0, 3);
                    rerollCost = (int)Num(rr, "StartingCost");
                }
            }
            // 사야 하는 곳(상인)이면 지금 가진 골드로 살 수 있는 것만 친다. 리롤도 골드가 든다.
            // 안쪽 단계(공예의 모래언덕 → "더 나은 장인 찾기")도 돈이 들면 가격을 친다.
            var budget = paid ? _snapshot.Gold : (int?)null;
            if (budget is { } g && rerollCost > 0)
                rerolls = Math.Min(rerolls, Math.Max(0, g - 1) / rerollCost);
            // 이 상인의 할인을 값에 넣는다(안쪽 상인 평가가 끝나면 되돌린다).
            var outer = _merchant;
            _merchant = entry;
            (double Expected, List<(CardEntry Entry, double Value)> Best, int PoolSize, int Pick)? result;
            try
            {
                result = EvaluateSpawn(spawn, tier, depth, multi, rerolls, budget, rerollCost);
            }
            finally
            {
                _merchant = outer;
            }
            if (depth == 0)
                LastRules = (multi, rerolls); // 안쪽 평가가 덮어쓰지 않게 끝난 뒤에 둔다.
            return result;
        }

        /// <summary>마지막으로 평가한 선택지(바깥쪽)가 보여 줄 수 있는 카드: 등급, 값, 그 선택지에서 한 장이라도 볼 확률.</summary>
        public List<(CardEntry Entry, string? Tier, double Value, double Chance)> LastOffers { get; private set; } = new();

        /// <summary>
        /// 지금 상인에서 리롤하면 새로 보일 묶음의 기대 전투력(남은 골드 · 남은 리롤 반영). 상인이 아니면 null.
        /// LastOffers · LastRules 는 바꾸지 않는다(선택지 그림이 리롤 계산에 덮이지 않게).
        /// </summary>
        public double? RerollExpected(CardEntry merchant, string? tier, int budget, int rerollsAfter, int rerollCost = 0, bool free = false)
        {
            if (merchant.SelectionContext is not { } context || !context.TryGetProperty("SpawnContext", out var spawn))
                return null;
            var multi = context.TryGetProperty("Rules", out var rules) && rules.ValueKind == JsonValueKind.Object &&
                        rules.TryGetProperty("CanSelectMultiple", out var m) && m.ValueKind == JsonValueKind.True;
            var offers = LastOffers;
            var rulesBefore = LastRules;
            // 리롤 뒤 묶음은 depth 1 로 평가하지만(안쪽 이벤트 값 재귀 방지) 그 후보 목록은 받아 둔다:
            // 예전엔 depth 0 일 때만 LastOffers 를 채워서 리롤 후보 그림 줄이 늘 비어 있었다.
            _captureOffers = true;
            _freeShop = free;
            _merchant = merchant;
            LastOffers = new();
            (double Expected, List<(CardEntry Entry, double Value)> Best, int PoolSize, int Pick)? result;
            try
            {
                result = EvaluateSpawn(spawn, tier, 1, multi, Math.Clamp(rerollsAfter, 0, 2), Math.Max(0, budget), Math.Max(0, rerollCost));
            }
            finally
            {
                _captureOffers = false;
                _freeShop = false;
                _merchant = null;
            }
            RerollOffers = LastOffers;
            LastOffers = offers;
            LastRules = rulesBefore;
            return result?.Expected;
        }

        /// <summary>RerollExpected 가 센 리롤 뒤 묶음 후보(리롤 버튼 옆 그림 줄).</summary>
        public List<(CardEntry Entry, string? Tier, double Value, double Chance)> RerollOffers { get; private set; } = new();

        /// <summary>마지막으로 평가한 상인의 규칙(문장용).</summary>
        public (bool Multi, int Rerolls) LastRules { get; private set; }

        public void ResetRules()
        {
            LastRules = (false, 0);
            LastOffers = new();
        }

        /// <summary>카드를 보여 주거나 나눠 주는 선택지인가.</summary>
        public bool Deals(CardEntry entry, string? tier)
        {
            var deals = (Evaluate(entry, tier) ?? EvaluateDeal(entry, tier, 0)) is not null;
            ResetRules();
            return deals;
        }

        /// <summary>고르면 카드를 나눠 주는 단계(예: "무료 스킬 고르기", "무작위 스킬"). 능력의 SpawnContext로 평가한다.</summary>
        public (double Expected, List<(CardEntry Entry, double Value)> Best, int PoolSize, int Pick)? EvaluateDeal(CardEntry entry, string? tier, int depth)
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

        private (double Expected, List<(CardEntry Entry, double Value)> Best, int PoolSize, int Pick)? EvaluateSpawn(
            JsonElement spawn, string? tier, int depth, bool multi = false, int rerolls = 0, int? budget = null, int rerollCost = 0)
        {
            if (!spawn.TryGetProperty("Groups", out var groups) || groups.ValueKind != JsonValueKind.Array)
                return null;

            // 이벤트 자체 규칙: 나오는 등급(예: 브론즈만), 몇 개를 보여 주는지/주는지(Limit).
            var allowedTier = tier;
            var fixedTier = false;
            if (spawn.TryGetProperty("Behaviors", out var behaviors) && behaviors.ValueKind == JsonValueKind.Array)
                foreach (var b in behaviors.EnumerateArray())
                    if (Str(b, "$type") == "TSpawnBehaviorTier" && !(b.TryGetProperty("IsNot", out var bn) && bn.ValueKind == JsonValueKind.True))
                    {
                        allowedTier = Items(b, "Tiers").Select(x => x.GetString()).LastOrDefault() ?? allowedTier;
                        fixedTier = true;
                    }
            // 돈 내는 상점의 아이템 등급은 상인 카드의 등급이 아니라 날짜를 따른다.
            var shopTiers = budget is not null && !fixedTier && _snapshot.Day > 0 ? ShopTiers(_snapshot.Day) : null;
            var skillTier = allowedTier;
            if (shopTiers is not null)
                allowedTier = shopTiers.MaxBy(x => x.Share).Tier;
            var poolTier = shopTiers is null ? allowedTier : shopTiers[^1].Tier;
            var limit = spawn.TryGetProperty("Limit", out var lim) && lim.ValueKind == JsonValueKind.Object ? (int)Num(lim, "Value") : 0;

            // 후보마다 (값, 나올 확률). 그룹 비중을 그룹 안 후보 수로 나눈다.
            var weighted = new List<(CardEntry Entry, double Value, double P, int Price)>();
            var poolSize = 0;
            foreach (var group in groups.EnumerateArray())
            {
                if (!GroupAllowed(group))
                    continue;
                var weight = group.TryGetProperty("RandomWeight", out var w) && w.ValueKind == JsonValueKind.Number ? w.GetDouble() : 1;
                if (weight <= 0)
                    weight = 1;
                var pool = PoolWeighted(group, poolTier);
                if (shopTiers is not null)
                    pool = pool.Where(x => x.Entry.Type != "Skill" || TierAllowed(x.Entry, skillTier)).ToList();
                if (pool.Count == 0)
                    continue;
                var reps = pool.Sum(x => x.Rep);
                poolSize += (int)Math.Round(reps);
                if (Exclude is { Count: > 0 } exclude)
                {
                    pool = pool.Where(x => x.Entry.Id is null || !exclude.Contains(x.Entry.Id)).ToList();
                    if (pool.Count == 0)
                        continue;
                    reps = pool.Sum(x => x.Rep);
                }
                Prewarm(pool.Select(x => x.Entry).ToList(), shopTiers?.Select(x => x.Tier).ToArray(), shopTiers is null ? allowedTier : skillTier);
                foreach (var (e, rep) in pool)
                {
                    // 이미 가진 아이템이 나오면 내 아이템 등급으로 나오고(게임 TierDuplicateCardHandling), 사서 합치면 한 단계 업그레이드된다.
                    if (DuplicateUpgrade(e) is { } dup)
                    {
                        weighted.Add((e, dup.Gain, weight * rep / reps, budget is null || _freeShop ? 0 : MerchantTrade.Price(_merchant, BuyPrice(e, dup.Tier))));
                        continue;
                    }
                    if (shopTiers is not null && e.Type == "Item")
                    {
                        foreach (var g in shopTiers.GroupBy(x => TierFor(e, x.Tier)))
                            weighted.Add((e, Value(e, g.First().Tier, depth), weight * rep / reps * g.Sum(x => x.Share),
                                _freeShop ? 0 : MerchantTrade.Price(_merchant, BuyPrice(e, g.Key ?? e.StartingTier ?? "Bronze"))));
                        continue;
                    }
                    if (shopTiers is not null)
                    {
                        weighted.Add((e, Value(e, skillTier, depth), weight * rep / reps, _freeShop ? 0 : MerchantTrade.Price(_merchant, BuyPrice(e, TierFor(e, skillTier) ?? e.StartingTier ?? "Bronze"))));
                        continue;
                    }
                    weighted.Add((e, budget is null ? FreeWorth(e, allowedTier, depth).Value : Value(e, allowedTier, depth), weight * rep / reps,
                        budget is null || _freeShop ? 0 : MerchantTrade.Price(_merchant, BuyPrice(e, TierFor(e, allowedTier) ?? e.StartingTier ?? "Bronze"))));
                }
            }
            if (weighted.Count == 0)
                return null;
            // 돈을 내는 곳: 값에서 낸 골드의 전투력을 뺀다(못 사는 건 MerchantExpected 가 거른다).
            // 상인(여러 개 · 리롤)에서는 골드를 쓰는 게 본래 용도라 반만, 돈 내고 한 번 고르는 곳은 다 친다.
            if (budget is not null)
            {
                var costShare = multi || rerolls > 0 ? CostShare(budget.Value) : 1.0;
                // 스킬은 가격을 값에서 빼지 않는다(살 수 있는지만 가격으로 본다): 스킬의 셈값은 낮게 잡혀 있어, 빼면 30골드에도 스킬 상인이 0점이 된다.
                weighted = weighted.Select(x => (x.Entry, x.Entry.Type == "Skill" ? x.Value : x.Value - x.Price * GoldPower * costShare, x.P, x.Price)).ToList();
            }

            // 고정 선택지(Sequential, 정글 폐허 …): 무작위가 아니라 순서대로 최대 Limit 개를 다 보여 준다 → 그중 가장 좋은 것.
            if (Str(spawn, "SelectionMethod") == "Sequential" && groups.EnumerateArray().All(g => Str(g, "SelectionMethod") == "Sequential"))
            {
                var shown = weighted.Take(limit > 0 ? limit : weighted.Count).ToList();
                // 돈이 드는 단계는 살 수 있는 것만: 1골드로 소원의 분수의 4골드짜리 소원 값을 쳤다(사용자 "돈없는데 소원의 분수 추천하면 뭐해").
                if (budget is { } purseNow)
                    shown = shown.Where(x => CanPay(x.Price, purseNow)).ToList();
                if (depth == 0 || _captureOffers)
                    LastOffers = shown.GroupBy(x => x.Entry.Id).Select(g => (g.First().Entry, TierFor(g.First().Entry, allowedTier), g.First().Value, 1.0)).ToList();
                var top = shown.GroupBy(x => x.Entry.Id).Select(g => (g.First().Entry, g.First().Value)).OrderByDescending(x => x.Value).ToList();
                return (top.Count > 0 ? Math.Max(0, top[0].Value) : 0, top.Take(3).ToList(), shown.Count, shown.Count);
            }
            // 보이는 k개 중 가장 좋은 것을 고른다고 보고 기대값을 낸다(한 개만 주면 그냥 평균).
            var k = limit > 0 ? limit : Math.Min(3, weighted.Count);
            var total = weighted.Sum(x => x.P);
            if (depth == 0 || _captureOffers)
                LastOffers = weighted.GroupBy(x => x.Entry.Id)
                    .Select(g => (g.First().Entry, TierFor(g.First().Entry, allowedTier), g.First().Value,
                        Chance: 1 - Math.Pow(1 - Math.Min(1, g.Sum(x => x.P) / Math.Max(1e-9, total)), k)))
                    .ToList();
            // 드문 대박에 끌려가지 않게(사용자 "나올 확률 1%인 걸 너무 높게"): 기대값은 확률 질량 상위 15%를 그 경계값으로 눌러 계산한다.
            // 후보가 많은 무작위 한 개 뽑기(보물 궤짝)에서만 — 보이는 것 중 고르는 상인은 그대로. 그림 · "나오면 좋은 것"은 원래 값.
            // 공짜로 받는 아이템은 보드에 안 맞아도 보관 · 팔기가 되니 0 아래로 치지 않는다.
            var capped = weighted;
            if (weighted.Count >= 10 && k == 1)
            {
                var byValue = weighted.OrderBy(x => x.Value).ToList();
                var mass = byValue.Sum(x => x.P);
                double run = 0;
                var cap = byValue[^1].Value;
                foreach (var x in byValue)
                {
                    run += x.P / mass;
                    if (run >= 0.85)
                    {
                        cap = x.Value;
                        break;
                    }
                }
                capped = weighted.Select(x => (x.Entry, Math.Min(x.Value, cap), x.P, x.Price)).ToList();
                if (budget is null)
                    capped = capped.Select(x => (x.Entry, x.Entry.Type == "Item" ? Math.Max(0, x.Value) : x.Value, x.P, x.Price)).ToList();
            }
            var sorted = capped.OrderBy(x => x.Value).ToList();
            double cdf = 0, expected = 0;
            foreach (var x in sorted)
            {
                var before = Math.Pow(cdf, k);
                cdf += x.P / total;
                expected += x.Value * (Math.Pow(Math.Min(1, cdf), k) - before);
            }
            if (multi || rerolls > 0 || budget is not null)
                expected = MerchantExpected(capped, k, multi, rerolls, budget, rerollCost);
            var best = weighted
                .GroupBy(x => x.Entry.Id)
                .Select(g => (g.First().Entry, g.First().Value))
                .OrderByDescending(x => x.Value)
                .Take(3)
                .ToList();
            return (expected, best, poolSize, k);
        }
        /// <summary>
        /// 상인 기대값(몬테카를로, 고정 시드): k개를 보여 주고, 리롤이 있으면 돌리는 게 나을 때만 돌린다(ShopMath.Expected).
        /// 여러 개를 살 수 있으면 골드로 살 수 있는 만큼(대략 5골드에 1개, 최대 3개) 좋은 것부터 사되
        /// 보드 칸을 나눠 쓰므로 두 번째는 0.6, 세 번째는 0.35 만 친다.
        /// </summary>
        private double MerchantExpected(List<(CardEntry Entry, double Value, double P, int Price)> weighted, int k, bool multi, int rerolls, int? budget, int rerollCost = 0)
        {
            var buys = multi ? 3 : 1;
            // 보드에 빈칸이 있으면 산 아이템이 칸을 나눠 쓰지 않는다: 런 처음(빈 보드)엔 여러 개 사는 값을 다 친다.
            // 예전엔 둘째 0.6 · 셋째 0.35 로 깎아 1일차 상인(15골드로 여럿)이 무료 아이템 하나 주는 이벤트보다 낮게 나왔다.
            var freeSlots = FreeSlots;
            var widthOf = weighted.Select(x => Width(x.Entry.Size)).ToArray();
            var total = weighted.Sum(x => x.P);
            var cdf = new double[weighted.Count];
            double acc = 0;
            for (var i = 0; i < weighted.Count; i++)
                cdf[i] = acc += weighted[i].P / total;
            var rng = new Random(12345);
            (double Value, int Price, int Width) Draw()
            {
                var r = rng.NextDouble();
                var i = Math.Min(weighted.Count - 1, Array.BinarySearch(cdf, r) is var b && b < 0 ? ~b : b);
                var x = weighted[i];
                return (x.Value, x.Price, widthOf[i]);
            }
            (double Value, int Count, bool Missed) Batch(int money) =>
                ShopMath.Buy(Enumerable.Range(0, k).Select(_ => Draw()).ToList(), money, buys, freeSlots);
            const int samples = 600;
            // 리롤할 때마다 리롤 비용만큼 살 돈이 준다: 돈이 얼마 안 남으면 리롤해도 못 사는 것을 친다(사용자 지적). 리롤에 쓴 골드의 값도 뺀다.
            var expected = ShopMath.Expected(m => Batch(m).Value, budget, rerolls, rerollCost, budget is null ? 0 : rerollCost * GoldPower * CostShare(_snapshot.Gold), samples);
            if (_captureOffers && budget is { } purse)
            {
                int bought = 0, missed = 0;
                for (var i = 0; i < samples; i++)
                {
                    var one = Batch(purse);
                    bought += one.Count > 0 ? 1 : 0;
                    missed += one.Missed ? 1 : 0;
                }
                RerollOdds = (bought / (double)samples, missed / (double)samples);
            }
            return expected;
        }

        private int FreeSlots => Math.Max(0, BoardSlots - _board.Sum(c => Width(c.Size)));

        /// <summary>상인에서 쓰는 골드는 값의 반만 친다(골드를 쓰는 게 본래 용도).</summary>
        private const double MerchantCostShare = 0.5;

        /// <summary>골드가 남아돌면(15골드 넘게) 쓰는 골드를 덜 아깝게 친다: 45골드면 0. 12-23 에 53골드를 쥐고 7일차까지 물건 상인을 안 골랐다.</summary>
        internal static double CostShare(int gold) => MerchantCostShare * Math.Clamp(1 - (gold - 15) / 30.0, 0, 1);

        /// <summary>
        /// 날마다 상점 아이템이 나오는 등급(낮은 것부터)과 몫: 실제 기록 2,900여 개(12-19~23). 시작 등급이 더 높은 것은 그 등급으로 나온다.
        /// 예전엔 상인 카드의 등급(아일라 · 키나 … 브론즈)으로 쳐서, 7일차에도 브론즈 물건만 판다고 보고 기대값이 0에 가까웠다.
        /// </summary>
        internal static (string Tier, double Share)[] ShopTiers(int day) => day switch
        {
            <= 2 => new[] { ("Bronze", 1.0) },
            3 => new[] { ("Bronze", 0.78), ("Silver", 0.22) },
            4 => new[] { ("Bronze", 0.63), ("Silver", 0.37) },
            5 => new[] { ("Bronze", 0.4), ("Silver", 0.6) },
            6 => new[] { ("Silver", 1.0) },
            7 => new[] { ("Silver", 0.82), ("Gold", 0.18) },
            8 => new[] { ("Silver", 0.62), ("Gold", 0.38) },
            9 => new[] { ("Silver", 0.4), ("Gold", 0.6) },
            _ => new[] { ("Silver", 0.27), ("Gold", 0.73) },
        };

        /// <summary>RerollExpected 가 센 확률: 리롤 뒤 쓸 만한 것을 하나라도 살 확률, 가장 좋은 것이 떠도 골드가 모자랄 확률.</summary>
        public (double Buy, double Missed) RerollOdds { get; private set; }

        /// <summary>지금 보이는 것을 리롤 뒤 묶음과 같은 셈으로(가격의 값을 빼고, 골드가 되는 만큼 여러 개): 하나만 세면 리롤이 늘 좋아 보인다.</summary>
        public double ShownValue(IEnumerable<(CardInfo Card, double Gain)> shown, int gold, bool multi, bool free) =>
            ShopMath.Buy(shown.Select(x =>
            {
                var price = free ? 0 : x.Card.BuyPrice ?? 0;
                return (x.Gain - (x.Card.IsSkill ? 0 : price * GoldPower * CostShare(_snapshot.Gold)), price, Width(x.Card.Size));
            }).ToList(), gold, multi ? 3 : 1, FreeSlots).Value;

        /// <summary>리롤에 쓰는 골드의 전투력. 골드가 남아돌면 덜 친다(12-23: 110골드를 쥐고도 살 것 없는 상점에서 리롤 없이 나갔다).</summary>
        public double RerollPrice(int cost) => cost * GoldPower * CostShare(_snapshot.Gold);

        /// <summary>상점에서 이 카드를 사는 값(가진 카드면 내 등급으로 나온다).</summary>
        public int ShopPrice(CardEntry merchant, CardEntry entry, string? tier) =>
            MerchantTrade.Price(merchant, BuyPrice(entry, DuplicateUpgrade(entry)?.Tier ?? tier ?? entry.StartingTier ?? "Bronze"));

        /// <summary>골드의 전투력 값.</summary>
        public double GoldValue(int gold) => gold * GainedGoldPower;

        /// <summary>전리품(이긴 상대의 아이템·스킬) 각각의 값, 좋은 순.</summary>
        public List<(CardInfo Card, double Value)> Loot(IEnumerable<CardInfo> cards) =>
            cards
                .Select(c => (Card: c, Entry: _db.FindById(c.TemplateId) ?? _db.Find(c.DisplayName)))
                .Where(x => x.Entry is not null)
                .Select(x => (x.Card, Value: Value(x.Entry!, x.Card.Tier, 1)))
                .OrderByDescending(x => x.Value)
                .ToList();

        /// <summary>
        /// 능력 · 오라가 하나도 없는 표시용 카드(레벨업 "쥴스에게서 영감: 아이스박스"가 같이 주는 스킬 등).
        /// 예전엔 스킬이면 기본 가치 +150 을 줘서 아이템(+0)보다 그 빈 스킬 덕에 추천됐다(사용자 지적).
        /// </summary>
        internal static bool Inert(CardEntry entry) =>
            entry.Abilities is not { ValueKind: JsonValueKind.Object } ab || !ab.EnumerateObject().Any()
                ? entry.Auras is not { ValueKind: JsonValueKind.Object } au || !au.EnumerateObject().Any()
                : false;

        /// <summary>
        /// 풀의 아이템 · 스킬 시뮬을 여러 코어로 미리 돌려 시뮬 캐시에 담는다. 값은 아래 <see cref="Value"/> 가 전처럼 차례로 매기므로 결과는 그대로다.
        /// 풀을 하나씩 돌리던 때 10일차 이벤트 고르기 6.9초 중 4.6초가 여기였다(12-26).
        /// </summary>
        private void Prewarm(IReadOnlyList<CardEntry> pool, string[]? itemTiers, string? tier)
        {
            var cards = pool.Where(e => e.Type is "Item" or "Skill" && e.Id is not null)
                .SelectMany(e => (e.Type == "Item" && itemTiers is not null ? itemTiers : new[] { tier }).Select(x => TierFor(e, x)).Distinct()
                    .Where(x => !_cache.ContainsKey($"{e.Id}|{x}"))
                    .Select(x => new CardInfo { TemplateId = e.Id, Name = e.Name, InternalName = e.Name, Type = e.Type, Tier = x, Size = e.Size }))
                .ToList();
            if (cards.Count < 4)
                return;
            double Try(CardInfo card)
            {
                try
                {
                    return card.Type == "Item" ? ItemGain(card) : _sim.Run(_board, WithSkill(_skills, card)).Power;
                }
                catch when (!BattleSimulator.Stopped)
                {
                    return 0;
                }
            }
            if (cards.FirstOrDefault(x => x.Type == "Item") is { } first)
                Try(first); // 카드별 기여(_contributions)를 이 스레드에서 먼저 만들어 둔다.
            BattleSimulator.Map(cards, Try);
        }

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
                    value = Math.Max(Math.Max(ItemGain(card), SellBuff(entry, card.Tier)?.Gain ?? double.MinValue), Math.Max(SellEffect(entry, card.Tier) ?? double.MinValue, Math.Max(TransformWorth(card), DailySkillWorth(card))))
                            + (QuestShare?.Invoke(card) ?? 0) + GiverWorth(card);
                else if (entry.Type == "Skill")
                    value = (Inert(entry) ? 0 : SkillFloor) + Math.Max(0, _sim.Run(_board, WithSkill(_skills, card)).Power - _baseline.Power);
                else if (entry.Type == "CombatEncounter" &&
                         FightForecast.Predict(_sim, _db, _snapshot, card) is { } fight)
                    value = fight.Win is null ? 0 : MonsterFightScore(fight.WinChance, 400, 200, LossShare(fight.MyKill, fight.TheirKill)); // 져도 보상의 일부는 받는다.
                else
                {
                    // 한 선택지가 여러 가지를 같이 줄 수 있다(골드 + 전리품, 경험치 + 아이템 …): 하나만 세지 않고 다 더한다.
                    var now = depth < 2 ? Immediate(entry, tier, n => n, depth) : StatChange(entry);
                    var known = now is not null;
                    value = now?.Gain ?? 0;
                    if (Math.Abs(value) < 0.5 && _sim.IsUpgrade(card))
                    {
                        value = _sim.Run(_board, _skills, upgrade: card).Power - _baseline.Power;
                        known = true;
                    }
                    if (depth < 2 && (Evaluate(entry, tier, depth + 1) ?? EvaluateDeal(entry, tier, depth + 1)) is { } inner)
                    {
                        value += inner.Expected;
                        known = true;
                    }
                    if (!known && Pedestal(entry, n => n) is { } pedestal)
                        value = pedestal.Gain;
                }
            }
            catch when (!BattleSimulator.Stopped)
            {
                value = 0;
            }
            _cache[key] = value;
            return value;
        }

        /// <summary>고르는 즉시 일어나는 일 전부(아이템 받기 · 강화 · 인챈트 … + 골드 · 경험치 · 체력 …). 없으면 null.</summary>
        public (double Gain, string Text)? Immediate(CardEntry entry, string? tier, Func<string, string> cardName, int depth = 0)
        {
            var step = StepEffects(entry, tier, cardName, depth);
            var stat = StatChange(entry);
            if (entry.ExtraSelectXp > 0)
                stat = ((stat?.Gain ?? 0) + entry.ExtraSelectXp * ExperiencePower, string.Join(" · ", new[] { stat?.Text ?? "", Lang.F($"경험치 +{entry.ExtraSelectXp}") }.Where(t => t.Length > 0)));
            // 강화 대상을 단계 계산이 못 읽었으면 전투 계산으로 본다(고대 로켓 바치기: 강화 + 경험치).
            if (step is null && stat is not null)
            {
                var card = new CardInfo { TemplateId = entry.Id, Name = entry.Name, InternalName = entry.Name, Type = entry.Type, Tier = TierFor(entry, tier), Size = entry.Size };
                if (_sim.IsUpgrade(card) && _sim.Run(_board, _skills, upgrade: card).Power - _baseline.Power is var up && Math.Abs(up) >= 0.5)
                    step = (up, Lang.F($"아이템 강화 {(up >= 0 ? "+" : "−")}{Math.Abs(up):0}"));
            }
            if (step is null || stat is null)
                return step ?? stat;
            return (step.Value.Gain + stat.Value.Gain, string.Join(" · ", new[] { step.Value.Text, stat.Value.Text }.Where(t => t.Length > 0)));
        }

        /// <summary>평가 중인 카드 자신의 수치("팔면 이 카드의 Custom_0 만큼 …" 참조에 쓴다).</summary>
        private IReadOnlyDictionary<string, double>? _self;

        /// <summary>
        /// "팔면 …" 효과의 전투력(초콜릿 바: 최대 체력, 껌볼 · 잿불: 내 아이템 강화 …) + 판매 골드. 효과가 없거나 조건이 붙었으면 null.
        /// </summary>
        private double? SellEffect(CardEntry entry, string? tier)
        {
            var t = TierFor(entry, tier) ?? "Bronze";
            var outer = _self;
            _self = entry.Attributes(t, null).ToDictionary(a => a.Key, a => (double)a.Value);
            try
            {
                var step = StepEffects(entry, t, n => n, 2, Sold);
                var stat = StatChange(entry, Sold);
                return step is null && stat is null ? null
                    : (step?.Gain ?? 0) + (stat?.Gain ?? 0) + SellGold(entry, t) * GainedGoldPower;
            }
            finally
            {
                _self = outer;
            }
        }

        private const string Selected = "TTriggerOnCardSelected", Sold = "TTriggerOnCardSold";

        /// <summary>판매가: 데이터에 적힌 값(0 이면 0), 안 적혔으면 구매가의 절반.</summary>
        private static int SellGold(CardEntry entry, string tier)
        {
            var listed = CardEntry.TierOrder.TakeWhile(t => t != tier).Append(tier)
                .Any(t => entry.Tiers.TryGetValue(t, out var a) && a.ContainsKey("SellPrice"));
            return listed ? SellPrice(entry, tier) : Math.Max(1, BuyPrice(entry, tier) / 2);
        }

        /// <summary>공짜 전리품을 받아서 팔기만 해도 얻는 값(판 골드 · 팔 때 효과).</summary>
        public double SellWorth(CardInfo card)
        {
            if ((_db.FindById(card.TemplateId) ?? _db.Find(card.DisplayName)) is not { Type: "Item" } entry)
                return 0;
            var tier = TierFor(entry, card.Tier) ?? "Bronze";
            var gold = card.Attributes.TryGetValue("SellPrice", out var listed) ? listed : SellGold(entry, tier);
            return Math.Max(gold * GainedGoldPower, SellEffect(entry, tier) ?? 0);
        }

        /// <summary>공짜로 받는 카드의 값: 보드에 못 써도 팔면 골드(그때는 여러 장이 그대로 더해진다).</summary>
        private (double Value, bool Adds) FreeWorth(CardEntry entry, string? tier, int depth)
        {
            var value = Value(entry, tier, depth);
            if (entry.Type != "Item")
                return (value, false);
            var t = TierFor(entry, tier) ?? "Bronze";
            var sell = Math.Max(SellGold(entry, t) * GainedGoldPower, SellEffect(entry, t) ?? 0);
            return sell >= value ? (sell, true) : (value, false);
        }

        // 전투 밖 능력치의 전투력 환산(어림): 골드 1 ≈ 30, 수입 +1 ≈ 남은 날 × 30, 경험치 1 ≈ 40, 최대 체력 1 ≈ 0.5(버티기와 같게).
        // 골드 1의 전투력 값: 지금 보드가 들인 골드에 비해 내는 전투력의 ¼(쓴 돈 대비 얼마나 버는지, 날마다 커진다).
        // 예전엔 고정 30이라 후반엔 골드를 거의 공짜로 봤다(사용자 "쓰는 돈에 비해서 가중치를 너무 많이").
        private double GoldPower => _goldPower ??= ComputeGoldPower();
        private double? _goldPower;

        /// <summary>받는 골드 1의 전투력. 쓰는 골드(<see cref="CostShare"/>)처럼 이미 남아돌면 덜 친다.</summary>
        private double GainedGoldPower => GoldPower * GainShare(_snapshot.Gold, _snapshot.Day);

        /// <summary>
        /// 받는 골드를 얼마나 칠지. 판 99개 기록(12-26)에서 9일차 이후 골드가 25+ · 35+ · 45+ · 60+ 일 때 그 뒤 한 번이라도 10골드 밑으로
        /// 내려간 화면은 19 · 14 · 6 · 0% 뿐이라, 더 받아도 못 쓴다. 등급전에서 84골드를 쥐고 10골드 상자를 골랐다. 5일차까지는 대개 다 써서 그대로.
        /// </summary>
        internal static double GainShare(int gold, int day) => day <= 5 ? 1 : Math.Clamp(1 - (gold - 15) / 30.0, 0.1, 1);

        private double ComputeGoldPower()
        {
            var spent = _board.Sum(c => c.BuyPrice ?? (c.Attributes.TryGetValue("BuyPrice", out var b) ? b : 0));
            return Math.Clamp(0.25 * _baseline.Power / Math.Max(8, spent), 15, 300);
        }
        private double ExperiencePower => XpPower(_snapshot.Attributes.TryGetValue("Level", out var level) ? level : 1);

        /// <summary>경험치 1의 전투력. 레벨업 보상 1순위가 레벨 9까지는 평균 3점(÷8 ≈ 40)인데 10부터는 평균 19점이다(12-23 기록 19번:
        /// 포르자 · 수호자의 협곡 …). 표본이 적어 ÷8 한 값(약 230)보다 낮춰 잡는다.</summary>
        internal static double XpPower(int level) => level >= 9 ? 150 : 40;
        private const double HealthMaxPower = 0.5;
        private const double PrestigePower = 300;

        /// <summary>오늘 · 다음 전투에만 듣는 효과는 이만큼만 친다(어림).</summary>
        private const double OneDayShare = 0.35;

        private static bool Conditional(JsonElement ability) =>
            ability.TryGetProperty("Prerequisites", out var pre) && pre.ValueKind == JsonValueKind.Array && pre.GetArrayLength() > 0;

        /// <summary>NPC 전투를 이기면 받는 골드 · 경험치의 전투력(사용자 "경험치 4 주는 걸 고려 안 하는 것 같아 npc 말야").
        /// 이 경험치로 바로 레벨업하면(최대 체력 · 레벨업 보상을 지금 받음) 조금 더 얹는다.</summary>
        internal double CombatRewardPower(int gold, int xp, int currentXp) =>
            gold * GainedGoldPower + xp * ExperiencePower +
            (xp > 0 && currentXp % ExperiencePerLevel + xp >= ExperiencePerLevel ? LevelUpNowPower : 0);

        private const double LevelUpNowPower = 150;

        /// <summary>
        /// 고르면 내 능력치가 바뀌는 선택지(재생 팅크: 레벨×3 재생, 개인 트레이너: 최대 체력, 대출: 골드 …).
        /// 바뀐 능력치로 전투를 다시 돌려(재생 회복, "내 재생만큼" 같은 참조까지) 전투력 차이를 보고, 골드·경험치는 어림값을 더한다.
        /// </summary>
        public (double Gain, string Text)? StatChange(CardEntry entry, string when = Selected)
        {
            if (entry.Abilities is not { ValueKind: JsonValueKind.Object } abilities)
                return null;
            // 기준 전투력과 같은 플레이어 정보에서 바뀐 만큼만 달라야 한다(예상 받는 피해 등이 빠지면 모든 이벤트가 같은 만큼 깎인다).
            var same = BattleSimulator.AmbientPlayer ?? _snapshot.Attributes;
            var stats = new Dictionary<string, int>(same);
            var deltas = new List<(string Attr, int Delta)>();
            // 하루짜리("오늘 동안 최대 체력 10%")뿐이면 아이템 강화처럼 그만큼만 친다: 영구로 쳐서 쥘의 카페가 11일차 9.8점 1순위였다(12-24 28판).
            var today = true;
            foreach (var ability in abilities.EnumerateObject().Select(p => p.Value))
            {
                if (ability.ValueKind != JsonValueKind.Object ||
                    !ability.TryGetProperty("Trigger", out var trigger) || trigger.ValueKind != JsonValueKind.Object ||
                    Str(trigger, "$type") != when || (when == Sold && Conditional(ability)) ||
                    !ability.TryGetProperty("Action", out var root) || root.ValueKind != JsonValueKind.Object)
                    continue;
                foreach (var action in Flatten(root))
                {
                // "재생 2 얻기"(명상 기법, TActionPlayerRegenApply · 기간 없음 = 영구 재생): 양은 카드의 RegenApplyAmount.
                if (Str(action, "$type") == "TActionPlayerRegenApply" &&
                    !(action.TryGetProperty("Duration", out var rd) && rd.ValueKind == JsonValueKind.Object))
                {
                    var regen = entry.Attributes(entry.StartingTier, null).GetValueOrDefault("RegenApplyAmount");
                    if (regen > 0)
                    {
                        today = false;
                        stats["HealthRegen"] = stats.GetValueOrDefault("HealthRegen") + (int)Math.Round(regen);
                        deltas.Add(("HealthRegen", (int)Math.Round(regen)));
                    }
                    continue;
                }
                if (Str(action, "$type") != "TActionPlayerModifyAttribute")
                    continue;
                var attr = Str(action, "AttributeType");
                // Custom_N 은 이벤트가 진행 상황을 세는 값이라 전투력과 무관.
                if (attr is null || attr.StartsWith("Custom", StringComparison.Ordinal) || !action.TryGetProperty("Value", out var value) || PlayerValue(value) is not double amount)
                    continue;
                var delta = (int)Math.Round(Str(action, "Operation") == "Subtract" ? -amount : amount);
                if (delta == 0)
                    continue;
                today &= action.TryGetProperty("Duration", out var lasts) && lasts.ValueKind == JsonValueKind.Object;
                stats[attr] = stats.GetValueOrDefault(attr) + delta;
                deltas.Add((attr, delta));
                }
            }
            if (deltas.Count == 0)
                return null;

            var gain = _sim.Run(_board, _skills, player: stats).Power - _sim.Run(_board, _skills, player: same).Power;
            var remainingDays = Math.Max(1, 10 - _snapshot.Day);
            var parts = new List<string>();
            foreach (var (attr, delta) in deltas)
            {
                var (label, extra) = attr switch
                {
                    "HealthRegen" => (Lang.T("재생"), 0.0),
                    "HealthMax" => (Lang.T("최대 체력"), delta * HealthMaxPower),
                    "Gold" => (Lang.T("골드"), delta * GainedGoldPower),
                    "Income" => (Lang.T("수입"), delta * GainedGoldPower * remainingDays),
                    "Experience" => (Lang.T("경험치"), delta * ExperiencePower),
                    // 명성은 앞으로 버틸 패배 수: 지면 일차만큼 깎이므로 오늘 한 번 질 만큼이면 300 (어림).
                    "Prestige" => (Lang.T("명성"), delta * PrestigePower / Math.Max(1, _snapshot.Day)),
                    "Shield" => (Lang.T("다음 전투 보호막"), delta * PowerWeights.Sustain * OneDayShare),
                    _ => ("", 0.0),
                };
                gain += extra;
                if (label.Length > 0)
                    parts.Add($"{label} {(delta > 0 ? "+" : "−")}{Math.Abs(delta)}");
            }
            return today ? (gain * OneDayShare, string.Join(", ", parts) + Lang.T("(잠깐)")) : (gain, string.Join(", ", parts));
        }

        /// <summary>
        /// 받침대 조우(스털링·포르자: 아이템 업그레이드, 지역 제단: 인챈트, 화가: 무작위 인챈트).
        /// 조건에 맞는 내 아이템(보드·보관함)을 하나씩 업그레이드/인챈트해 전투를 돌려 보고 가장 좋은 것을 고른다.
        /// 보관함 아이템은 보드에 넣었을 때 기준(빈칸 또는 가장 약한 것과 교체).
        /// </summary>
        public (double Gain, string Text)? Pedestal(CardEntry entry, Func<string, string> cardName)
        {
            var all = PedestalAll(entry, cardName);
            if (all is null)
                return null;
            if (all.Count == 0)
                return (0, Lang.T("해당하는 내 아이템이 없음"));
            var best = all.MaxBy(x => x.Gain);
            return (best.Gain, best.Text);
        }

        /// <summary>받침대에 올릴 수 있는 내 아이템 전부와 각각의 전투력 변화. 받침대가 아니면 null.</summary>
        public List<(CardInfo Item, double Gain, string Text)>? PedestalAll(CardEntry entry, Func<string, string> cardName)
        {
            if (entry.Behavior is not { ValueKind: JsonValueKind.Object } behavior)
                return null;
            var kind = Str(behavior, "$type");
            var choices = new List<(string Enchantment, double Weight)>();
            switch (kind)
            {
                case "TPedestalBehaviorUpgrade":
                    break;
                case "TPedestalBehaviorEnchant" when Str(behavior, "Enchantment") is { } fixedEnchant:
                    choices.Add((fixedEnchant, 1));
                    break;
                case "TPedestalBehaviorEnchantRandom" when behavior.TryGetProperty("Enchantments", out var list) &&
                                                         list.ValueKind == JsonValueKind.Array:
                    foreach (var e in list.EnumerateArray())
                        if (Str(e, "Enchantment") is { } name && e.TryGetProperty("Weight", out var w) && w.ValueKind == JsonValueKind.Number)
                            choices.Add((name, w.GetDouble()));
                    if (choices.Count == 0)
                        return null;
                    break;
                default:
                    return null;
            }

            var result = new List<(CardInfo Item, double Gain, string Text)>();
            foreach (var item in _board.Concat(_snapshot.Stash).Where(c => c.IsItem))
            {
                var itemEntry = _db.FindById(item.TemplateId) ?? _db.Find(item.DisplayName);
                if (itemEntry is null || !CriteriaAllows(entry.SelectionCriteria, item, itemEntry))
                    continue;
                double gain;
                string what;
                if (kind == "TPedestalBehaviorUpgrade")
                {
                    var at = Array.IndexOf(CardEntry.TierOrder, item.Tier ?? "Bronze");
                    if (at < 0 || at + 1 >= CardEntry.TierOrder.Length || !itemEntry.Tiers.ContainsKey(CardEntry.TierOrder[at + 1]))
                        continue;
                    var next = CardEntry.TierOrder[at + 1];
                    gain = Changed(item, c => c.Tier = next);
                    what = Lang.F($"{cardName(item.DisplayName)} {TierLabel(next)}로 업그레이드");
                }
                else
                {
                    // 이미 인챈트된 아이템은 못 바꾼다. 무작위면 가중 평균.
                    if (item.Enchantment is not null)
                        continue;
                    var usable = choices.Where(c => HasEnchantment(itemEntry, c.Enchantment)).ToList();
                    if (usable.Count == 0)
                        continue;
                    var total = usable.Sum(c => c.Weight);
                    var each = usable.Select(c => (c.Enchantment, Gain: Changed(item, x => x.Enchantment = c.Enchantment))).ToList();
                    gain = usable.Zip(each, (c, g) => c.Weight / total * g.Gain).Sum();
                    if (usable.Count == 1)
                        what = Lang.F($"{cardName(item.DisplayName)}에 {cardName(usable[0].Enchantment)} 인챈트");
                    else
                    {
                        var top = each.MaxBy(x => x.Gain);
                        var low = each.MinBy(x => x.Gain);
                        what = Lang.F($"{cardName(item.DisplayName)}에 무작위 인챈트 {usable.Count}종 평균 ") +
                               Lang.F($"(최고 {cardName(top.Enchantment)} {top.Gain:+0;-0}, 최저 {cardName(low.Enchantment)} {low.Gain:+0;-0})");
                    }
                }
                result.Add((item, gain, what));
            }
            return result;
        }

        /// <summary>
        /// 이벤트 선택지가 고르는 즉시 하는 일(게임 데이터의 TTriggerOnCardSelected 능력, TActionAnd 는 풀어서 합산):
        /// 아이템을 그냥 준다(TActionGameSpawnCards), 아이템 업그레이드(TActionCardUpgrade), 인챈트(TActionCardEnchant/Random),
        /// 아이템 수치 영구 변경(TActionCardModifyAttribute: 극대화 +25%, 판매가 +10 …). 바뀐 보드로 전투를 다시 돌린다.
        /// 대상: 맨 왼쪽(TTargetCardXMost)이면 그 아이템, 무작위면 후보 평균, 구역 전체(개수 없음)면 해당 아이템 모두.
        /// </summary>
        public (double Gain, string Text)? StepEffects(CardEntry entry, string? tier, Func<string, string> cardName, int depth = 0, string when = Selected)
        {
            if (entry.Abilities is not { ValueKind: JsonValueKind.Object } abilities)
                return null;
            double gain = 0;
            var parts = new List<string>();
            var any = false;
            var destroyed = false;
            // "모두 바꾸고 모두 업그레이드"(윙크의 통행료): 업그레이드는 바뀐 카드가 받는다. 바꾸기 계산에 넣고 따로 더하지 않는다.
            var actions = abilities.EnumerateObject().Select(p => p.Value)
                .Where(a => a.ValueKind == JsonValueKind.Object && a.TryGetProperty("Trigger", out var t) && t.ValueKind == JsonValueKind.Object && Str(t, "$type") == when &&
                            a.TryGetProperty("Action", out var r) && r.ValueKind == JsonValueKind.Object)
                .SelectMany(a => Flatten(a.GetProperty("Action"))).ToList();
            var remade = actions.Any(a => Str(a, "$type") == "TActionCardTransform" && TakesAll(a));
            _raiseRemade = remade && actions.Any(a => Str(a, "$type") == "TActionCardUpgrade" && TakesAll(a));
            foreach (var ability in abilities.EnumerateObject().Select(p => p.Value))
            {
                if (ability.ValueKind != JsonValueKind.Object ||
                    !ability.TryGetProperty("Trigger", out var trigger) || trigger.ValueKind != JsonValueKind.Object ||
                    Str(trigger, "$type") != when || (when == Sold && Conditional(ability)) ||
                    !ability.TryGetProperty("Action", out var root) || root.ValueKind != JsonValueKind.Object)
                    continue;
                foreach (var action in Flatten(root))
                {
                    // 컬트 가입은 같은 파괴가 조건별로 두 벌 들어 있다: 잃는 것은 한 번뿐이다.
                    var destroys = Str(action, "$type") == "TActionCardDestroy";
                    if (remade && Str(action, "$type") == "TActionCardUpgrade" && TakesAll(action))
                        continue;
                    if (destroys && destroyed || StepAction(action, tier, cardName, depth) is not { } one)
                        continue;
                    destroyed |= destroys;
                    any = true;
                    var today = action.TryGetProperty("Duration", out var lasts) && lasts.ValueKind == JsonValueKind.Object;
                    gain += today ? one.Gain * OneDayShare : one.Gain;
                    if (today)
                        one.Text += Lang.T("(잠깐)");
                    if (one.Text.Length > 0)
                        parts.Add(one.Text);
                }
            }
            return any ? (gain, string.Join(" · ", parts)) : null;
        }

        private bool _raiseRemade;

        /// <summary>보드 전체에 걸리는 행동인가(개수 없이 구역 전체).</summary>
        private bool TakesAll(JsonElement action)
        {
            var targets = StepTargets(action, out var mode);
            return mode == "all" && targets.Count(_board.Contains) > 1;
        }

        /// <summary>
        /// 보드를 한꺼번에 무작위 카드로 바꾼 전투력(여러 번 뽑아 평균) − 지금. 한 장씩 바꾼 이득을 더하면 나머지 보드가 그대로 돕는 줄 알아
        /// 윙크의 통행료에 +37점을 주고 8승 2패 보드를 날렸다(이길 확률 16% → 6%, 12-25 01:05).
        /// </summary>
        private (double Gain, string Text) RemakeBoard(List<CardInfo> targets, List<CardEntry> pool)
        {
            const int draws = 24;
            var changed = targets.Where(_board.Contains).ToHashSet();
            double total = 0;
            for (var draw = 0; draw < draws; draw++)
            {
                var random = new Random(draw);
                var board = _board.Select(item =>
                {
                    if (!changed.Contains(item) || pool.Where(e => e.Size == item.Size && e.Id != item.TemplateId).ToList() is not { Count: > 0 } same)
                        return item;
                    var e = same[random.Next(same.Count)];
                    var tier = TierFor(e, item.Tier);
                    var at = Array.IndexOf(CardEntry.TierOrder, tier);
                    if (_raiseRemade && at >= 0 && at + 1 < CardEntry.TierOrder.Length && e.Tiers.ContainsKey(CardEntry.TierOrder[at + 1]))
                        tier = CardEntry.TierOrder[at + 1];
                    return new CardInfo
                    {
                        Id = item.Id, TemplateId = e.Id, Name = e.Name, InternalName = e.Name, Type = "Item", Tier = tier, Size = item.Size,
                        Socket = item.Socket, Section = item.Section, Tags = e.Tags.ToList(), Heroes = e.Heroes.ToList(),
                    };
                }).ToList();
                total += _sim.Run(board, _skills).Power;
            }
            var gain = total / draws - _baseline.Power;
            return (gain, Lang.F($"보드 {changed.Count}개를 모두 무작위 아이템으로 바꿈 {Signed(gain)}"));
        }

        private static IEnumerable<JsonElement> Flatten(JsonElement action)
        {
            if (Str(action, "$type") == "TActionAnd" && action.TryGetProperty("Actions", out var list) && list.ValueKind == JsonValueKind.Array)
            {
                foreach (var a in list.EnumerateArray())
                    foreach (var x in Flatten(a))
                        yield return x;
            }
            else
                yield return action;
        }

        private (double Gain, string Text)? StepAction(JsonElement action, string? tier, Func<string, string> cardName, int depth)
        {
            switch (Str(action, "$type"))
            {
                case "TActionGameSpawnCards":
                {
                    if (action.TryGetProperty("TargetPlayer", out var who) && who.ValueKind == JsonValueKind.Object && Str(who, "TargetMode") == "Opponent")
                        return null;
                    if (!action.TryGetProperty("SpawnContext", out var spawn) || spawn.ValueKind != JsonValueKind.Object ||
                        Gift(spawn, tier, depth) is not { } gift)
                        return null;
                    var names = gift.Best.Count == 1 ? cardName(gift.Best[0].Name) : Lang.F($"후보 {gift.Pool}개 중 무작위");
                    return (gift.Value, Lang.F($"{names} {gift.Count}개 받음 {Signed(gift.Value)}"));
                }
                case "TActionCardDestroy":
                {
                    // 내 아이템을 없앤다: 컬트 가입 "전설이 아닌 아이템을 모두 파괴하고 그 값만큼 골드"의 골드와 새 아이템만 세어 +15.1점으로 권했고,
                    // 받아들이자 이길 확률이 60% → 21% 가 됐다(36판 8일차).
                    var gone = StepTargets(action, out var how).Where(_board.Contains).ToList();
                    if (gone.Count == 0)
                        return null;
                    double Without(ICollection<CardInfo> lost) => _sim.Run(_board.Where(c => !lost.Contains(c)), _skills).Power - _baseline.Power;
                    var loss = how == "random" ? gone.Average(c => Without(new[] { c })) : Without(gone);
                    return (loss, Lang.F($"보드 아이템 {(how == "random" ? 1 : gone.Count)}개 잃음 {Signed(loss)}"));
                }
                case "TActionCardAddTagsList":
                case "TActionCardAddTagsRandom":
                {
                    // 아이템에 종류(태그) 붙이기: 덫 훈련 "맨 왼쪽 아이템이 덫이 됨", 사진 부스 "아이템 하나에 무작위 종류".
                    // 태그 시너지(“덫을 쓰면 …”)가 바뀌므로 붙인 보드로 전투를 다시 돌린다. 무작위면 종류마다 평균.
                    var tagList = Items(action, "Tags").Select(x => x.GetString() ?? "").Where(x => x.Length > 0).ToList();
                    if (tagList.Count == 0)
                        return null;
                    var random = Str(action, "$type") == "TActionCardAddTagsRandom";
                    var tagTargets = StepTargets(action, out var tagMode).Where(c => _board.Contains(c)).ToList();
                    if (tagTargets.Count == 0)
                        return (0, Lang.T("종류를 붙일 보드 아이템 없음"));
                    if (random)
                    {
                        // 몇 개를 붙이는지(셀카 3개 · 연출 사진 모두에 2개)와 여럿에 함께 붙는 것을 그대로 돌린다. 예전엔 늘 1개씩 따로 더해
                        // "모두에 1개"와 "모두에 2개"가 같은 점수였고, 솥처럼 서로 다른 종류를 세는 카드에서 겹치는 종류도 두 번 셌다.
                        var perItem = Math.Max(1, (int)Math.Round(action.TryGetProperty("Value", out var tagCount) ? PlayerValue(tagCount) ?? 1 : 1));
                        var gainOf = (List<CardInfo> hit) => Enumerable.Range(0, TagDraws).Average(seed => TagDraw(hit, tagList, perItem, seed));
                        var tagGain = tagMode == "random" ? tagTargets.Average(c => gainOf(new() { c })) : gainOf(tagTargets);
                        var where = tagMode == "random" ? Lang.T("무작위 아이템") : tagTargets.Count == 1 ? cardName(tagTargets[0].DisplayName) : Lang.F($"아이템 {tagTargets.Count}개 모두");
                        return (tagGain, Lang.F($"{where}에 무작위 종류 {perItem}개씩 {Signed(tagGain)}"));
                    }
                    var each = new List<(CardInfo Item, double Gain, string Text)>();
                    foreach (var item in tagTargets)
                        each.Add((item, Changed(item, c => { c.Tags = c.Tags.Union(tagList).ToList(); c.AddedTypes = tagList; }),
                            Lang.F($"{cardName(item.DisplayName)}이(가) {string.Join("·", tagList.Select(t => QuestWords.TryGetValue(t, out var w) ? w : t))} 종류가 됨")));
                    return Pick(each, tagMode);
                }
                case "TActionCardUpgrade":
                {
                    var targets = StepTargets(action, out var upMode);
                    var each = new List<(CardInfo Item, double Gain, string Next)>();
                    foreach (var item in targets)
                    {
                        var itemEntry = _db.FindById(item.TemplateId) ?? _db.Find(item.DisplayName);
                        var at = Array.IndexOf(CardEntry.TierOrder, item.Tier ?? "Bronze");
                        var next = Str(action, "UpgradeToTier") ?? (at >= 0 && at + 1 < CardEntry.TierOrder.Length ? CardEntry.TierOrder[at + 1] : null);
                        if (itemEntry is null || next is null || !itemEntry.Tiers.ContainsKey(next))
                            continue;
                        each.Add((item, Changed(item, c => c.Tier = next), next));
                    }
                    if (each.Count == 0)
                        return (0, Lang.T("업그레이드할 아이템 없음"));
                    return Pick(each.Select(e => (e.Item, e.Gain, Lang.F($"{cardName(e.Item.DisplayName)} {TierLabel(e.Next)} 업그레이드"))).ToList(), upMode);
                }
                case "TActionCardEnchant":
                case "TActionCardEnchantRandom":
                {
                    var choices = new List<(string Name, double Weight)>();
                    if (Str(action, "Enchantment") is { } fixedOne)
                        choices.Add((fixedOne, 1));
                    foreach (var e in Items(action, "Enchantments"))
                        if (Str(e, "Enchantment") is { } name)
                            choices.Add((name, e.TryGetProperty("Weight", out var w) && w.ValueKind == JsonValueKind.Number ? w.GetDouble() : 1));
                    var keep = action.TryGetProperty("PreventOverride", out var po) && po.ValueKind == JsonValueKind.True;
                    var each = new List<(CardInfo Item, double Gain, string Text)>();
                    var enchantTargets = StepTargets(action, out var mode);
                    foreach (var item in enchantTargets)
                    {
                        if (keep && item.Enchantment is not null)
                            continue;
                        var itemEntry = _db.FindById(item.TemplateId) ?? _db.Find(item.DisplayName);
                        var usable = itemEntry is null ? new() : choices.Where(c => HasEnchantment(itemEntry, c.Name) && c.Name != item.Enchantment).ToList();
                        if (usable.Count == 0)
                            continue;
                        var total = usable.Sum(c => c.Weight);
                        var g = usable.Sum(c => c.Weight / total * Changed(item, x => x.Enchantment = c.Name));
                        each.Add((item, g, usable.Count == 1
                            ? Lang.F($"{cardName(item.DisplayName)}에 {cardName(usable[0].Name)} 인챈트")
                            : Lang.F($"{cardName(item.DisplayName)}에 무작위 인챈트({usable.Count}종 평균)")));
                    }
                    if (each.Count == 0)
                        return (0, Lang.T("인챈트할 아이템 없음"));
                    return Pick(each, mode);
                }
                case "TActionCardTransform":
                {
                    if (!action.TryGetProperty("SpawnContext", out var spawn) || spawn.ValueKind != JsonValueKind.Object ||
                        !spawn.TryGetProperty("Groups", out var groups) || groups.ValueKind != JsonValueKind.Array)
                        return null;
                    var pool = groups.EnumerateArray().Where(GroupAllowed).SelectMany(g => Pool(g, null))
                        .Where(e => e.Type == "Item" && e.StartingTier != "Legendary").DistinctBy(e => e.Id).ToList();
                    var each = new List<(CardInfo Item, double Gain, string Text)>();
                    var transformTargets = StepTargets(action, out var tmode);
                    if (TakesAll(action))
                        return RemakeBoard(transformTargets.Where(c => c.Tier != "Legendary").ToList(), pool);
                    foreach (var item in transformTargets.Where(c => c.Tier != "Legendary"))
                    {
                        var same = pool.Where(e => e.Size == item.Size && e.Id != item.TemplateId).ToList();
                        if (same.Count == 0)
                            continue;
                        if (same.Count > 12)
                        {
                            var stride = same.Count / 12.0;
                            same = Enumerable.Range(0, 12).Select(i => same[(int)(i * stride)]).ToList();
                        }
                        var cap = Math.Max(500, _baseline.Power * 2);
                        var avg = same.Average(e => Math.Clamp(Changed(item, c =>
                        {
                            c.TemplateId = e.Id; c.Name = e.Name; c.InternalName = e.Name; c.Tier = TierFor(e, item.Tier);
                            c.Attributes = new Dictionary<string, int>(); c.LiveBonus = null; c.Enchantment = null;
                        }), -cap, cap));
                        each.Add((item, avg, Lang.F($"{cardName(item.DisplayName)} 무작위 변환")));
                    }
                    if (each.Count == 0)
                        return (0, Lang.T("변환할 아이템 없음"));
                    return Pick(each, tmode);
                }
                case "TActionCardModifyAttribute":
                {
                    if (Str(action, "AttributeType") is not { } attr || !action.TryGetProperty("Value", out var v) ||
                        PlayerValue(v) is not double amount || amount == 0)
                        return null;
                    if (Str(action, "Operation") == "Subtract")
                        amount = -amount;
                    var targets = StepTargets(action, out var mode);
                    if (targets.Count == 0)
                        return (0, Lang.T("해당 아이템 없음"));
                    var label = $"{AttrLabel(attr)} {(amount > 0 ? "+" : "−")}{Math.Abs(amount):0.##}";
                    // 판매가는 나중에 팔 때 골드(절반만 친다: 팔지 않을 수도 있다).
                    if (attr == "SellPrice")
                    {
                        var count = mode == "all" ? targets.Count : 1;
                        var money = amount * count * GainedGoldPower * 0.5;
                        return (money, Lang.F($"{count}개 {label} {Signed(money)}"));
                    }
                    if (mode == "all")
                    {
                        var changed = targets.ToHashSet();
                        var board = _board.Select(c => changed.Contains(c) ? WithBonus(c, attr, amount) : c).ToList();
                        var g = _sim.Run(board, _skills).Power - _baseline.Power;
                        var who = targets.Count == 1 ? cardName(targets[0].DisplayName) : Lang.F($"아이템 {targets.Count}개");
                        return (g, $"{who} {label} {Signed(g)}");
                    }
                    var each = targets.Select(t => (t, Changed(t, c => c.LiveBonus = WithBonus(t, attr, amount).LiveBonus),
                        $"{cardName(t.DisplayName)} {label}")).ToList();
                    return Pick(each, mode);
                }
                default:
                    return null;
            }
        }

        private static string Signed(double v) => $"{(v >= 0 ? "+" : "−")}{Math.Abs(v):0}";

        private static string AttrLabel(string attr) => attr switch
        {
            "CritChance" => Lang.T("극대화 확률"), "DamageAmount" => Lang.T("피해"), "ShieldApplyAmount" => Lang.T("보호막"), "HealAmount" => Lang.T("회복"),
            "PoisonApplyAmount" => Lang.T("독"), "BurnApplyAmount" => Lang.T("화상"), "CooldownMax" => Lang.T("재사용 대기"), "SellPrice" => Lang.T("판매가"),
            "Multicast" => Lang.T("다중 시전"), "AmmoMax" => Lang.T("탄약"), "Value" => Lang.T("가치"), _ => attr,
        };

        /// <summary>LiveBonus 에 수치를 더한 복사본(영구 강화로 취급).</summary>
        private static CardInfo WithBonus(CardInfo item, string attr, double amount)
        {
            var copy = System.Text.Json.JsonSerializer.Deserialize<CardInfo>(System.Text.Json.JsonSerializer.Serialize(item))!;
            var bonus = item.LiveBonus is null ? new Dictionary<string, double>() : new Dictionary<string, double>(item.LiveBonus);
            bonus[attr] = bonus.GetValueOrDefault(attr) + amount;
            copy.LiveBonus = bonus;
            return copy;
        }

        /// <summary>대상 방식에 따라 하나로 모은다: 맨 왼쪽/정해진 하나 → 그것, 무작위 → 평균, 고를 수 있으면 → 최고.</summary>
        private static (double Gain, string Text) Pick(List<(CardInfo Item, double Gain, string Text)> each, string mode)
        {
            if (mode == "all" && each.Count > 1)
            {
                // 구역 전체: 아이템마다 따로 계산해 더한다(서로 주고받는 효과는 무시한 어림).
                var sum = each.Sum(e => e.Gain);
                return (sum, Lang.F($"아이템 {each.Count}개 모두 {Signed(sum)} (가장 큰 것 {each.MaxBy(e => e.Gain).Text})"));
            }
            if (mode == "random" && each.Count > 1)
            {
                var avg = each.Average(e => e.Gain);
                var top = each.MaxBy(e => e.Gain);
                return (avg, Lang.F($"무작위 {each.Count}개 중 하나 평균 {Signed(avg)} (최고 {top.Text} {Signed(top.Gain)})"));
            }
            var pick = mode == "first" ? each[0] : each.MaxBy(e => e.Gain);
            return (pick.Gain, $"{pick.Text} {Signed(pick.Gain)}");
        }

        /// <summary>
        /// 선택지 효과의 대상 아이템. mode: first(맨 왼쪽/오른쪽), random(무작위 하나), all(구역 전체).
        /// 구역: AbsolutePlayerHand(보드) · AbsolutePlayerHandAndStash(보드+보관함) · AbsolutePlayerStash.
        /// </summary>
        private List<CardInfo> StepTargets(JsonElement action, out string mode)
        {
            mode = "all";
            if (!action.TryGetProperty("Target", out var target) || target.ValueKind != JsonValueKind.Object)
                return new List<CardInfo>();
            var section = Str(target, "TargetSection") ?? "AbsolutePlayerHand";
            IEnumerable<CardInfo> pool = section switch
            {
                "AbsolutePlayerHandAndStash" or "SelfHandAndStash" => _board.OrderBy(c => c.Socket ?? 99).Concat(_snapshot.Stash),
                "AbsolutePlayerStash" or "SelfStash" => _snapshot.Stash,
                _ => _board.OrderBy(c => c.Socket ?? 99),
            };
            JsonElement? conditions = target.TryGetProperty("Conditions", out var cond) && cond.ValueKind == JsonValueKind.Object ? cond : null;
            var list = pool.Where(c => c.IsItem).Where(c =>
                (_db.FindById(c.TemplateId) ?? _db.Find(c.DisplayName)) is { } e && CriteriaAllows(conditions, c, e)).ToList();
            switch (Str(target, "$type"))
            {
                case "TTargetCardXMost":
                    mode = "first";
                    if (Str(target, "TargetMode") == "RightMostCard")
                        list.Reverse();
                    return list.Take(1).ToList();
                case "TTargetCardRandom":
                    mode = "random";
                    return list;
                default:
                    // 개수가 정해져 있으면 그중 무작위.
                    if (action.TryGetProperty("TargetCount", out var tc) && tc.ValueKind == JsonValueKind.Object)
                        mode = "random";
                    return list;
            }
        }

        /// <summary>그냥 받는 아이템(TActionGameSpawnCards): 후보 평균 × 개수(두 번째부터는 보드 칸을 나눠 쓰므로 0.6, 0.35).</summary>
        private (double Value, int Count, int Pool, List<CardEntry> Best)? Gift(JsonElement spawn, string? tier, int depth)
        {
            if (!spawn.TryGetProperty("Groups", out var groups) || groups.ValueKind != JsonValueKind.Array)
                return null;
            var count = spawn.TryGetProperty("Limit", out var lim) && lim.ValueKind == JsonValueKind.Object ? Math.Max(1, (int)Num(lim, "Value")) : 1;
            if (spawn.TryGetProperty("Behaviors", out var behaviors) && behaviors.ValueKind == JsonValueKind.Array)
                foreach (var b in behaviors.EnumerateArray())
                    if (Str(b, "$type") == "TSpawnBehaviorTier" && !(b.TryGetProperty("IsNot", out var bn) && bn.ValueKind == JsonValueKind.True))
                        tier = Items(b, "Tiers").Select(x => x.GetString()).LastOrDefault() ?? tier;
            var weighted = new List<(CardEntry Entry, double Value, double P, bool Adds)>();
            foreach (var group in groups.EnumerateArray())
            {
                if (!GroupAllowed(group))
                    continue;
                var weight = group.TryGetProperty("RandomWeight", out var w) && w.ValueKind == JsonValueKind.Number && w.GetDouble() > 0 ? w.GetDouble() : 1;
                var pool = Pool(group, tier).ToList();
                foreach (var e in pool)
                {
                    var (v, adds) = FreeWorth(e, tier, depth + 1);
                    weighted.Add((e, v, weight / pool.Count, adds));
                }
            }
            if (weighted.Count == 0)
                return null;
            var total = weighted.Sum(x => x.P);
            double[] share = { 1, 0.6, 0.35 };
            var used = Enumerable.Range(0, count).Sum(i => i < share.Length ? share[i] : 0.2);
            // 팔아서 쓰는 것(초콜릿 바 · 잔돈)은 칸을 나눠 쓰지 않으니 받은 만큼 다 친다.
            var value = weighted.Sum(x => x.Value * x.P * (x.Adds ? count : used)) / total;
            var best = weighted.GroupBy(x => x.Entry.Id).Select(g => g.First().Entry).ToList();
            return (value, count, best.Count, best);
        }

        /// <summary>
        /// 가진 아이템(보드 · 보관함)과 같은 아이템이면: 그 등급으로 사서 합쳐 한 단계 올렸을 때의 전투력 변화.
        /// 다이아 이상이거나 다음 등급이 없으면 null(새 아이템으로 본다).
        /// </summary>
        private (double Gain, string Tier)? DuplicateUpgrade(CardEntry entry)
        {
            var owned = _board.Concat(_snapshot.Stash)
                .Where(c => c.IsItem && string.Equals(c.TemplateId, entry.Id, StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(c => Array.IndexOf(CardEntry.TierOrder, c.Tier ?? "Bronze"))
                .FirstOrDefault();
            if (owned is null)
                return null;
            var key = $"dup|{owned.Id ?? owned.TemplateId}|{owned.Tier}";
            var tier = owned.Tier ?? "Bronze";
            var at = Array.IndexOf(CardEntry.TierOrder, tier);
            if (at < 0 || at + 1 >= CardEntry.TierOrder.Length || tier is "Diamond" or "Legendary" ||
                !entry.Tiers.ContainsKey(CardEntry.TierOrder[at + 1]))
                return null;
            if (!_cache.TryGetValue(key, out var gain))
            {
                var next = CardEntry.TierOrder[at + 1];
                gain = Changed(owned, c => c.Tier = next);
                _cache[key] = gain;
            }
            return (gain, tier);
        }

        private static string TierLabel(string tier) => tier switch
        {
            "Silver" => Lang.T("실버"), "Gold" => Lang.T("골드"), "Diamond" => Lang.T("다이아"), "Legendary" => Lang.T("전설"), _ => tier,
        };

        private static bool HasEnchantment(CardEntry item, string enchantment) =>
            item.EnchantmentData is { ValueKind: JsonValueKind.Object } data && data.TryGetProperty(enchantment, out _);

        /// <summary>무작위 종류 붙이기를 몇 번 뽑아 평균 내는지.</summary>
        private const int TagDraws = 16;

        /// <summary>보드 아이템들에 아직 없는 종류를 무작위로 perItem 개씩 붙인 보드의 전투력 변화(뽑기는 seed 로 고정).
        /// 이미 있는 종류는 다시 안 뽑는다(기록에서 붙은 종류는 모두 새것이었다).</summary>
        private double TagDraw(List<CardInfo> targets, List<string> tags, int perItem, int seed)
        {
            var random = new Random(seed * 7919 + 17);
            var board = _board.Select(c =>
            {
                if (!targets.Contains(c))
                    return c;
                var copy = System.Text.Json.JsonSerializer.Deserialize<CardInfo>(System.Text.Json.JsonSerializer.Serialize(c))!;
                copy.LiveBonus = c.LiveBonus is null ? null : new Dictionary<string, double>(c.LiveBonus);
                var own = c.Tags.Concat(_db.FindById(c.TemplateId)?.Tags ?? Enumerable.Empty<string>()).ToHashSet();
                copy.AddedTypes = tags.Where(t => !own.Contains(t)).OrderBy(_ => random.Next()).Take(perItem).ToList();
                copy.Tags = c.Tags.Concat(copy.AddedTypes).ToList();
                return copy;
            }).ToList();
            return _sim.Run(board, _skills).Power - _baseline.Power;
        }

        /// <summary>아이템 하나를 바꿨을 때 전투력 변화(보드 아이템은 그 자리에서, 보관함 아이템은 보드에 넣어서).</summary>
        private double Changed(CardInfo item, Action<CardInfo> change)
        {
            var copy = System.Text.Json.JsonSerializer.Deserialize<CardInfo>(System.Text.Json.JsonSerializer.Serialize(item))!;
            // 런 중 얻은 영구 강화(LiveBonus)는 직렬화되지 않으므로 따로 옮긴다(안 옮기면 강화를 잃은 것처럼 손해로 나온다).
            copy.LiveBonus = item.LiveBonus is null ? null : new Dictionary<string, double>(item.LiveBonus);
            change(copy);
            if (_board.Contains(item))
                return _sim.Run(_board.Select(c => c == item ? copy : c), _skills).Power - _baseline.Power;
            return Math.Max(0, ItemGain(copy));
        }

        /// <summary>받침대 조건(티어 · 영웅 · 인챈트 가능 · 아직 인챈트 없음 …)을 내 아이템에 맞춰 본다. 모르는 조건은 통과.</summary>
        private bool CriteriaAllows(JsonElement? criteria, CardInfo item, CardEntry entry)
        {
            if (criteria is not { ValueKind: JsonValueKind.Object } c)
                return true;
            var isNot = c.TryGetProperty("IsNot", out var n) && n.ValueKind == JsonValueKind.True;
            bool result;
            switch (Str(c, "$type"))
            {
                case "TCardConditionalAnd":
                    result = !c.TryGetProperty("Conditions", out var all) || all.ValueKind != JsonValueKind.Array ||
                             all.EnumerateArray().All(x => CriteriaAllows(x, item, entry));
                    break;
                case "TCardConditionalOr":
                    result = !c.TryGetProperty("Conditions", out var any) || any.ValueKind != JsonValueKind.Array ||
                             any.EnumerateArray().Any(x => CriteriaAllows(x, item, entry));
                    break;
                case "TCardConditionalTier":
                    result = c.TryGetProperty("Tiers", out var tiers) && tiers.ValueKind == JsonValueKind.Array &&
                             tiers.EnumerateArray().Any(t => t.GetString() == (item.Tier ?? "Bronze"));
                    break;
                case "TCardConditionalHero":
                    result = c.TryGetProperty("Heroes", out var heroes) && heroes.ValueKind == JsonValueKind.Array &&
                             heroes.EnumerateArray().Any(h => entry.Heroes.Contains(h.GetString() ?? ""));
                    break;
                case "TCardConditionalType":
                    result = Str(c, "CardType") is not { } type || type == item.Type;
                    break;
                case "TCardConditionalHasEnchantment":
                    // 게임(TCardConditionalHasEnchantment): 인챈트 == 지정값(지정 없으면 "인챈트 없음"), IsNot 이면 반대.
                    result = item.Enchantment == Str(c, "Enchantment");
                    break;
                case "TCardConditionalEnchantmentEligible":
                    result = Str(c, "Enchantment") is not { } e || HasEnchantment(entry, e);
                    break;
                case "TCardConditionalTag":
                case "TCardConditionalHiddenTag":
                {
                    var tags = Items(c, "Tags").Select(t => t.GetString() ?? "").ToList();
                    var has = tags.Where(t => entry.AllTags.Contains(t, StringComparer.OrdinalIgnoreCase) ||
                                                item.Tags.Contains(t, StringComparer.OrdinalIgnoreCase)).Count();
                    result = Str(c, "Operator") == "All" ? has == tags.Count : has > 0;
                    break;
                }
                case "TCardConditionalId":
                    result = Str(c, "Id") is not { } id || string.Equals(id, entry.Id, StringComparison.OrdinalIgnoreCase);
                    break;
                case "TCardConditionalSize":
                    result = !c.TryGetProperty("Sizes", out var sizes) || sizes.ValueKind != JsonValueKind.Array ||
                             sizes.EnumerateArray().Any(x => x.GetString() == (item.Size ?? entry.Size));
                    break;
                case "TCardConditionalAttribute" when Str(c, "Attribute") is { } attr &&
                                                      c.TryGetProperty("ComparisonValue", out var cmp) && cmp.ValueKind == JsonValueKind.Object:
                {
                    var have = item.Attributes.TryGetValue(attr, out var live)
                        ? live
                        : entry.Attributes(item.Tier, item.Enchantment).GetValueOrDefault(attr);
                    var want = Num(cmp, "Value");
                    result = Str(c, "ComparisonOperator") switch
                    {
                        "GreaterThan" => have > want,
                        "GreaterThanOrEqual" => have >= want,
                        "LessThan" => have < want,
                        "LessThanOrEqual" => have <= want,
                        "NotEqual" => Math.Abs(have - want) > 1e-9,
                        _ => Math.Abs(have - want) < 1e-9,
                    };
                    break;
                }
                default:
                    result = true;
                    break;
            }
            return isNot ? !result : result;
        }

        /// <summary>
        /// "팔면 내 맨 왼쪽 아이템을 무작위 아이템으로 바꾼다"(촉매 등) 같은 판매 변환 아이템.
        /// 보드 아이템마다 그것이 맨 왼쪽에 있을 때 바뀌는 경우를 시뮬레이션해 기대 전투력이 가장 큰 대상을 찾는다.
        /// 변환 결과는 같은 크기(InheritSize)·같은 등급으로 본다.
        /// </summary>
        /// <summary>
        /// 전투 밖에서 변화될 때 덤을 주는 아이템. 게임 데이터에 능력이 비어 있고 설명 글에만 있다
        /// (납 덩어리: "이 아이템이 전투 외에 변화될 때, 금 덩어리를 획득합니다" — 금 덩어리는 팔면 2/4/6/8 골드).
        /// </summary>
        private static readonly Dictionary<string, string> TransformBonusItem = new(StringComparer.OrdinalIgnoreCase)
        {
            ["Chunk of Lead"] = "Chunk of Gold",
        };

        /// <summary>변화될 때 받는 덤 아이템과 그 판매가(골드). 판매가는 원래 아이템 등급 기준.</summary>
        private (string Name, int Gold)? TransformBonus(CardInfo target)
        {
            var name = target.InternalName ?? target.Name ?? "";
            if (!TransformBonusItem.TryGetValue(name, out var bonus) || _db.Find(bonus) is not { } entry)
                return null;
            var gold = SellPrice(entry, target.Tier ?? entry.StartingTier ?? "Bronze");
            return (entry.Name, gold);
        }

        /// <summary>
        /// 구매가. 데이터에 있으면 그 값, 없으면 게임 규칙: 크기(작은 2 · 중간 4 · 큰 6골드) × 등급(브론즈 1 · 실버 2 · 골드 4 · 다이아 8).
        /// </summary>
        /// <summary>상점의 스킬 가격(기록에서 가장 흔한 값).</summary>
        internal static int SkillPrice(string tier) => tier switch { "Silver" => 10, "Gold" => 20, "Diamond" => 40, "Legendary" => 80, _ => 5 };

        private static int BuyPrice(CardEntry entry, string tier)
        {
            var listed = TierAttribute(entry, tier, "BuyPrice");
            // 스킬은 602개 중 601개가 카드 자료에 가격이 없다. 0골드로 쳐서 2골드 남는 리롤도 "살 확률 100%"라고 권했다
            // (사용자 "돈 없는데 스킬 리롤하면 스킬 사지도 못해 누프에서").
            if (listed <= 0 && entry.Type == "Skill")
                return SkillPrice(tier);
            if (listed > 0 || entry.Type != "Item")
                return listed;
            var size = entry.Size switch { "Small" => 2, "Medium" => 4, "Large" => 6, _ => 4 };
            var mult = tier switch { "Silver" => 2, "Gold" => 4, "Diamond" => 8, "Legendary" => 16, _ => 1 };
            return size * mult;
        }

        internal static bool CanPay(int price, int gold) => price <= gold;

        private static int SellPrice(CardEntry entry, string tier) => TierAttribute(entry, tier, "SellPrice");

        private static int TierAttribute(CardEntry entry, string tier, string attribute)
        {
            var price = 0.0;
            // 등급 속성은 낮은 등급부터 이어진다(실버에 없으면 브론즈 값).
            foreach (var t in new[] { "Bronze", "Silver", "Gold", "Diamond", "Legendary" })
            {
                if (entry.Tiers.TryGetValue(t, out var attrs) && attrs.TryGetValue(attribute, out var sp))
                    price = sp;
                if (t == tier)
                    break;
            }
            return (int)price;
        }

        /// <summary>보관함 아이템이 낼 수 있는 몫: 같은 크기 보드 아이템 하나와 바꿔 가장 센 경우, 못 쓰면 팔아서 받는 골드.</summary>
        private double StashWorth(CardInfo item)
        {
            // 보드에 못 쓰면 팔아서 골드로(판매가 × 골드 가치).
            var best = _db.FindById(item.TemplateId) is { } entry ? SellPrice(entry, item.Tier ?? "Bronze") * GainedGoldPower : 0.0;
            foreach (var c in _board.Where(c => c.IsItem && c.Size == item.Size))
                best = Math.Max(best, _sim.Run(_board.Select(b => b == c ? item : b), _skills).Power - _baseline.Power);
            return best;
        }

        /// <summary>팔아서 바꾸기의 대상으로 쓰지 않을 아이템 이름.</summary>
        public HashSet<string> Keep { get; init; } = new();

        public (CardInfo Target, double Expected, double Upside, double Chance, CardEntry? BestEntry, int PoolSize, string? Bonus)? SellTransform(CardInfo seller, CardInfo? only = null, int sample = 40, CardInfo? without = null)
        {
            LastOutcomes = new();
            var entry = _db.FindById(seller.TemplateId) ?? _db.Find(seller.DisplayName);
            if (entry?.Abilities is not { ValueKind: JsonValueKind.Object } abilities)
                return null;
            foreach (var ability in abilities.EnumerateObject().Select(p => p.Value))
            {
                if (ability.ValueKind != JsonValueKind.Object ||
                    !ability.TryGetProperty("Trigger", out var trigger) || Str(trigger, "$type") != "TTriggerOnCardSold" ||
                    !ability.TryGetProperty("Action", out var action) || Str(action, "$type") != "TActionCardTransform" ||
                    !action.TryGetProperty("SpawnContext", out var spawn) || spawn.ValueKind != JsonValueKind.Object ||
                    !spawn.TryGetProperty("Groups", out var groups) || groups.ValueKind != JsonValueKind.Array)
                    continue;

                var pool = groups.EnumerateArray().Where(GroupAllowed).SelectMany(g => Pool(g, null))
                    .Where(e => e.Type == "Item" && e.StartingTier != "Legendary")
                    .DistinctBy(e => e.Id)
                    .ToList();
                (CardInfo Target, double Expected, double Upside, double Chance, CardEntry? BestEntry, int PoolSize, string? Bonus)? best = null;
                // 보드 아이템뿐 아니라 보관함 아이템도 잠깐 보드 맨 왼쪽에 올려 바꿀 수 있다(납 덩어리처럼 보관함에서 노는 것).
                var stash = _snapshot.Stash.Where(c => c.IsItem && c.Tier != "Legendary" && c != seller && c.TemplateId != seller.TemplateId);
                foreach (var target in only is not null ? new[] { only } : _board.Where(c => c.IsItem && c.Tier != "Legendary").Concat(stash).Where(c => c != without && !Keep.Contains(c.DisplayName)))
                {
                    var fromStash = !_board.Contains(target);
                    var bonus = TransformBonus(target);
                    var bonusPower = (bonus?.Gold ?? 0) * GainedGoldPower;
                    var (enchants, growth, extra) = ReagentBonus(target);
                    bonusPower += growth;
                    // 상점 물건(only)은 새로 생기는 것이라 바꾸기 전 값을 빼지 않는다(그 값은 부르는 쪽이 따로 견준다).
                    var oldWorth = fromStash && only is null ? StashWorth(target) : 0;
                    var same = pool.Where(e => e.Size == target.Size && e.Id != target.TemplateId).ToList();
                    if (same.Count == 0)
                        continue;
                    if (same.Count > sample)
                    {
                        var step = same.Count / (double)sample;
                        same = Enumerable.Range(0, sample).Select(i => same[(int)(i * step)]).ToList();
                    }
                    var gains = same.Select((e, i) =>
                    {
                        var enchant = enchants.Count > 0 ? enchants[i % enchants.Count] : null;
                        var replaced = new CardInfo
                        {
                            TemplateId = e.Id, Name = e.Name, InternalName = e.Name, Type = "Item",
                            Tier = TierFor(e, target.Tier), Size = e.Size,
                            Enchantment = enchant is not null && HasEnchantment(e, enchant) ? enchant : null,
                        };
                        // 시뮬레이션이 폭주하는 카드(자기 증폭)가 평균을 망치지 않게 지금 힘의 2배로 자른다.
                        var raw = fromStash
                            ? StashWorth(replaced) - oldWorth
                            : _sim.Run(_board.Select(c => c == target ? replaced : c), _skills).Power - _baseline.Power;
                        var cap = Math.Max(500, _baseline.Power * 2);
                        return (Entry: e, Card: replaced, Gain: Math.Clamp(raw, -cap, cap) + bonusPower);
                    }).ToList();
                    var expected = gains.Average(g => g.Gain);
                    if (best is null || expected > best.Value.Expected)
                    {
                        var top = gains.MaxBy(g => g.Gain);
                        var notes = new[]
                        {
                            bonus is { } b ? Lang.F($"{b.Name} 획득(팔면 {b.Gold}골드 ≈ 전투력 {b.Gold * GainedGoldPower:0})") : null, extra,
                        }.Where(x => x is not null).ToList();
                        best = (target, expected, top.Gain, gains.Count(g => g.Gain > 0) / (double)gains.Count, top.Entry, same.Count,
                            notes.Count > 0 ? string.Join(" · ", notes) : null);
                        // 승률로 다시 볼 대표 결과 다섯(나쁜 쪽부터 좋은 쪽까지 고르게).
                        var sorted = gains.OrderBy(g => g.Gain).ToList();
                        LastOutcomes = new[] { 0.1, 0.3, 0.5, 0.7, 0.9 }
                            .Select(q => OutcomeBoard(target, sorted[(int)(q * sorted.Count)].Card, fromStash)).ToList();
                    }
                }
                return best;
            }
            return null;
        }

        /// <summary>마지막 <see cref="SellTransform"/> 이 고른 대상의 대표 결과 보드 다섯.</summary>
        public List<List<CardInfo>> LastOutcomes { get; private set; } = new();

        private List<CardInfo> OutcomeBoard(CardInfo target, CardInfo result, bool fromStash)
        {
            if (!fromStash)
                return _board.Select(c => c == target ? result : c).ToList();
            // 보관함에서 나온 것은 지금보다 셀 때만 보드에 쓴다.
            var best = (Board: _board.ToList(), _baseline.Power);
            foreach (var c in _board.Where(c => c.IsItem && c.Size == result.Size))
            {
                var next = _board.Select(b => b == c ? result : b).ToList();
                var power = _sim.Run(next, _skills).Power;
                if (power > best.Power)
                    best = (next, power);
            }
            return best.Board;
        }

        private static readonly System.Text.RegularExpressions.Regex s_transformEnchant =
            new(@"When this is transformed, Enchant it(?: with (\w+))?", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        private static readonly string[] s_anyEnchant = { "Heavy", "Turbo", "Shielded", "Restorative", "Toxic", "Mossy", "Fiery" };

        /// <summary>
        /// 시약은 변화될 때 결과물에 마법부여가 붙는다(구름 조각 → 터보, 독미나리 → 맹독 …). 게임 데이터의 능력에는 없고 설명 글에만 있다.
        /// 또 "이번 런에 변화시킨 시약마다" 크는 아이템(레토르트 · 하소로 · 현자의 돌: 플레이어 값 Custom_9)과
        /// "시약을 변화시키면 영구히 재생"(야안의 서)이 있으면 그만큼도 센다.
        /// </summary>
        private (List<string> Enchants, double Growth, string? Text) ReagentBonus(CardInfo target)
        {
            if ((_db.FindById(target.TemplateId) ?? _db.Find(target.DisplayName)) is not { } entry)
                return (new(), 0, null);
            var enchants = new List<string>();
            var match = entry.Tooltips.Select(t => s_transformEnchant.Match(t)).FirstOrDefault(m => m.Success);
            if (match is not null)
                enchants.AddRange(match.Groups[1].Success ? new[] { match.Groups[1].Value } : s_anyEnchant);
            double growth = 0;
            if (entry.AllTags.Contains("Reagent", StringComparer.OrdinalIgnoreCase))
            {
                var same = BattleSimulator.AmbientPlayer ?? _snapshot.Attributes;
                var next = new Dictionary<string, int>(same);
                next["Custom_9"] = next.GetValueOrDefault("Custom_9") + 1;
                foreach (var tome in _board.Concat(_snapshot.Stash).Where(c => c.IsItem))
                    if ((_db.FindById(tome.TemplateId) ?? _db.Find(tome.DisplayName)) is { Name: "The Tome of Yyahan" } book)
                        next["HealthRegen"] = next.GetValueOrDefault("HealthRegen") + (int)book.Attributes(tome.Tier, null).GetValueOrDefault("Custom_0");
                growth = _growth ??= Math.Max(0, _sim.Run(_board, _skills, player: next).Power - _sim.Run(_board, _skills, player: same).Power);
            }
            var text = string.Join(" · ", new[]
            {
                enchants.Count == 1 ? Lang.F($"결과물에 {enchants[0]} 마법부여") : enchants.Count > 1 ? Lang.T("결과물에 무작위 마법부여") : null,
                growth >= 1 ? Lang.F($"시약 변화로 크는 아이템 +{growth:0}") : null,
            }.Where(x => x is not null));
            return (enchants, growth, text.Length > 0 ? text : null);
        }

        private double? _growth;
        private readonly Dictionary<string, double> _transformWorth = new();

        /// <summary>
        /// 변화로 얻을 수 있는 몫: 촉매처럼 팔면 바꿔 주는 것은 가장 좋은 대상의 기대값, 시약은 가진 촉매를 여기에 쓸 때 지금보다 나아지는 만큼.
        /// 촉매를 이미 가졌으면 하나 더의 값은 0.6배씩 줄여 본다(좋은 대상부터 쓰니까, 어림). 해당 없으면 0.
        /// </summary>
        public double TransformWorth(CardInfo card)
        {
            var key = $"{card.TemplateId}|{card.Tier}";
            if (_transformWorth.TryGetValue(key, out var known))
                return known;
            const int Sample = 10;
            double worth = 0;
            var held = _snapshot.Stash.Concat(_board).Where(c => c.IsItem && c != card).ToList();
            if (SellTransform(card, sample: Sample) is { } mine)
                worth = Math.Max(0, mine.Expected) * Math.Pow(0.6, held.Count(c => c.TemplateId == card.TemplateId));
            else if ((_db.FindById(card.TemplateId) ?? _db.Find(card.DisplayName)) is { } entry && entry.AllTags.Contains("Reagent", StringComparer.OrdinalIgnoreCase))
                foreach (var seller in held.DistinctBy(c => c.TemplateId))
                    if (SellTransform(seller, card, Sample) is { } here)
                        worth = Math.Max(worth, here.Expected - Math.Max(0, SellTransform(seller, sample: Sample, without: card)?.Expected ?? 0));
            // 납: 촉매가 아직 없어도, 촉매가 생길 가망만큼 미리 집어 둘 값이 있다(사용자 "나는 납주는걸 집어서 가지고 있는 편").
            if (worth <= 0 && TransformBonus(card) is not null && Hypothetical("Catalyst", card.Tier) is { } catalyst && !held.Any(c => c.TemplateId == catalyst.TemplateId) &&
                SellTransform(catalyst, card, Sample) is { } later)
                worth = Math.Max(0, later.Expected) * CatalystChance(_snapshot.Day, held.Concat(_skills).Any(c => Gives(c, "Catalyst") == true)) * Math.Pow(0.6, held.Count(c => c.TemplateId == card.TemplateId));
            return _transformWorth[key] = worth;
        }

        private CardInfo? Hypothetical(string name, string? tier) => _db.Find(name) is { } e
            ? new CardInfo { TemplateId = e.Id, Name = e.Name, InternalName = e.Name, Type = e.Type, Tier = TierFor(e, tier), Size = e.Size } : null;

        /// <summary>이 카드가 주는 것: 매일 주면 true, 사거나 강화할 때 한 번이면 false, 안 주면 null.</summary>
        private bool? Gives(CardInfo card, string gift)
        {
            var id = _db.Find(gift)?.Id;
            if (id is null || (_db.FindById(card.TemplateId) ?? _db.Find(card.DisplayName)) is not { Type: "Item" or "Skill", Abilities: { ValueKind: JsonValueKind.Object } abilities })
                return null;
            bool? result = null;
            foreach (var a in abilities.EnumerateObject().Select(p => p.Value))
                if (a.ValueKind == JsonValueKind.Object && a.TryGetProperty("Action", out var act) && act.GetRawText().Contains(id, StringComparison.OrdinalIgnoreCase) &&
                    a.TryGetProperty("Trigger", out var trigger))
                    result = result == true || trigger.GetRawText().Contains("TTriggerOnDayStarted");
            return result;
        }

        private readonly Dictionary<string, double> _giverWorth = new();

        /// <summary>촉매 · 납을 주는 아이템의 덤: 매일이면 앞으로 많아야 사흘 치의 절반, 살 때 한 번이면 그대로. 매일 주는 것을 이미 가졌으면(합치기) 늘지 않는다.</summary>
        /// <param name="owned">이미 가진 것을 남길지 볼 때: 가진 것 때문에 0이 되지 않게, 매일 주는 몫만.</param>
        public double GiverWorth(CardInfo card, bool owned = false)
        {
            var key = $"{card.TemplateId}|{card.Tier}|{owned}";
            if (_giverWorth.TryGetValue(key, out var known))
                return known;
            _giverWorth[key] = 0;
            double worth = 0;
            foreach (var gift in new[] { "Catalyst", "Chunk of Lead" })
                if (Gives(card, gift) is { } daily && (!owned || daily) && !(!owned && daily && _snapshot.Stash.Concat(_board).Concat(_skills).Any(c => c.TemplateId == card.TemplateId)) &&
                    Hypothetical(gift, card.Tier) is { } given)
                    worth += TransformWorth(given) * (daily ? 0.5 * Math.Clamp(10 - _snapshot.Day, 0, 3) : 1);
            return _giverWorth[key] = worth;
        }

        private bool _anyHero;
        private readonly Dictionary<string, double> _dailySkill = new();

        /// <summary>
        /// 하루 시작마다 스킬을 주는 아이템(비밀의 책)을 보관함에 둘 때의 값(사용자 "비밀의 책은 공간이 있으면 사는게 좋은데 스킬주는거라"):
        /// 그 등급의 아무 영웅 스킬 하나가 지금 보드에 주는 평균 전투력 × 남은 날의 절반(늦게 받은 스킬일수록 쓰는 날이 짧다).
        /// </summary>
        public double DailySkillWorth(CardInfo card)
        {
            var key = $"{card.TemplateId ?? card.DisplayName}|{card.Tier}";
            if (_dailySkill.TryGetValue(key, out var known))
                return known;
            _dailySkill[key] = 0;
            if (!card.IsItem || (_db.FindById(card.TemplateId) ?? _db.Find(card.DisplayName)) is not { Abilities: { ValueKind: JsonValueKind.Object } abilities })
                return 0;
            double worth = 0;
            foreach (var a in abilities.EnumerateObject().Select(p => p.Value))
            {
                if (a.ValueKind != JsonValueKind.Object || !a.TryGetProperty("Trigger", out var trigger) || Str(trigger, "$type") != "TTriggerOnDayStarted" ||
                    Str(a, "ActiveIn") != "HandAndStash" || !a.TryGetProperty("Action", out var act) || Str(act, "$type") != "TActionGameSpawnCards" ||
                    !act.TryGetProperty("SpawnContext", out var spawn) || !spawn.TryGetProperty("Groups", out var groups) ||
                    !System.Text.RegularExpressions.Regex.IsMatch(groups.GetRawText(), "\"Types\"\\s*:\\s*\\[\\s*\"Skill\"\\s*\\]"))
                    continue;
                _anyHero = spawn.GetRawText().Contains("TSpawnBehaviorIgnoreHero", StringComparison.Ordinal);
                try
                {
                    worth += Math.Max(0, EvaluateSpawn(spawn, card.Tier, 1)?.Expected ?? 0);
                }
                finally
                {
                    _anyHero = false;
                }
            }
            return _dailySkill[key] = worth * 0.5 * MorningsLeft(_snapshot.Day, _snapshot.Victories, _snapshot.Losses);
        }

        /// <summary>
        /// 하루 시작마다 아이템을 주는 스킬(쓰레기통 다이빙: 아무 영웅 물약 하나)의 값: 하나는 보드에서 쓰고(평균 값) 나머지 날은 작은 아이템 하나씩 판 골드.
        /// 예전엔 전투에서 하는 일이 없다고 0.5점이었다(사용자 "차라리 쓰레기통 다이빙이 낫지 이거는 물약 팔아서 돈으로 벌어도 되는데").
        /// </summary>
        public double DailyItemWorth(CardInfo skill)
        {
            if (!skill.IsSkill || (_db.FindById(skill.TemplateId) ?? _db.Find(skill.DisplayName)) is not { Abilities: { ValueKind: JsonValueKind.Object } abilities })
                return 0;
            double worth = 0;
            foreach (var a in abilities.EnumerateObject().Select(p => p.Value))
            {
                if (a.ValueKind != JsonValueKind.Object || !a.TryGetProperty("Trigger", out var trigger) || Str(trigger, "$type") != "TTriggerOnDayStarted" ||
                    !a.TryGetProperty("Action", out var act) || Str(act, "$type") != "TActionGameSpawnCards" || !act.TryGetProperty("SpawnContext", out var spawn))
                    continue;
                _anyHero = spawn.GetRawText().Contains("TSpawnBehaviorIgnoreHero", StringComparison.Ordinal);
                try
                {
                    worth += Math.Max(0, EvaluateSpawn(spawn, skill.Tier, 1)?.Expected ?? 0);
                }
                finally
                {
                    _anyHero = false;
                }
            }
            var days = MorningsLeft(_snapshot.Day, _snapshot.Victories, _snapshot.Losses);
            var sell = skill.Tier switch { "Silver" => 2, "Gold" => 4, "Diamond" => 8, _ => 1 };
            return worth <= 0 || days == 0 ? 0 : worth + (days - 1) * sell * GainedGoldPower;
        }

        /// <summary>기록의 판은 대개 12일차 앞뒤로 끝난다.</summary>

        /// <summary>촉매가 앞으로 생길 가망: 매일 주는 아이템이 있으면 90%. 없으면 7일차 전 50%, 그 뒤 30%(기록 6판: 주는 아이템 없이 얻은 판 2/3, 모두 8일차).</summary>
        internal static double CatalystChance(int day, bool giver) => giver ? 0.9 : day < 7 ? 0.5 : 0.3;

        /// <summary>능력치 변화량: 고정값, 또는 내 능력치 참조(예: 레벨 × 3).</summary>
        private double? PlayerValue(JsonElement value)
        {
            if (value.ValueKind != JsonValueKind.Object)
                return null;
            double result;
            switch (Str(value, "$type"))
            {
                case "TFixedValue":
                    result = value.TryGetProperty("Value", out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDouble() : 0;
                    break;
                case "TReferenceValuePlayerAttribute":
                case "TReferenceValuePlayerAttributeUnscaled":
                    result = _snapshot.Attributes.GetValueOrDefault(Str(value, "AttributeType") ?? "");
                    break;
                case "TReferenceValueCardAttribute" when _self is not null && value.TryGetProperty("Target", out var st) && Str(st, "$type") == "TTargetCardSelf":
                    result = _self.GetValueOrDefault(Str(value, "AttributeType") ?? "");
                    break;
                case "TRangeValue":
                    result = (Num(value, "MinValue") + Num(value, "MaxValue")) / 2;
                    break;
                // "가진 무기마다", "가진 종류마다", "가진 아이템의 … 합".
                case "TReferenceValueCardCount":
                    result = StepTargets(value, out _).Count;
                    break;
                case "TReferenceValueCardTagCount":
                    result = StepTargets(value, out _).SelectMany(c => (_db.FindById(c.TemplateId)?.Tags ?? c.Tags)).Distinct().Count();
                    break;
                case "TReferenceValueCardAttributeAggregate":
                    result = StepTargets(value, out _).Sum(c => c.Attributes.GetValueOrDefault(Str(value, "AttributeType") ?? ""));
                    break;
                default:
                    return null;
            }
            if (value.TryGetProperty("Modifier", out var mod) && mod.ValueKind == JsonValueKind.Object &&
                mod.TryGetProperty("Value", out var mv) && PlayerValue(mv) is double m)
            {
                result = Str(mod, "ModifyMode") switch
                {
                    "Multiply" => result * m,
                    "Add" => result + m,
                    "Divide" when m != 0 => result / m,
                    _ => result,
                };
                if (mod.TryGetProperty("ShouldRound", out var round) && round.ValueKind == JsonValueKind.True)
                    result = Math.Round(result);
            }
            return result;
        }

        /// <summary>
        /// "팔면 내 (맨 왼쪽 · 오른쪽 …) 아이템이 영구히 +N"(화약 "맨 왼쪽 탄약 아이템 최대 탄약 +2", 치명적인 쿠폰 …):
        /// 보드에서 그 대상을 찾아 그만큼 올린 보드의 전투력 변화 + 판매 골드. 대상이 없으면 null.
        /// </summary>
        /// <param name="moveFirst">대상을 맨 왼쪽(오른쪽)으로 옮긴 뒤 판다고 보고, 조건에 맞는 것 중 가장 좋은 것을 고른다.</param>
        public (double Gain, CardInfo Target, string Attribute, double Amount)? SellBuff(CardEntry entry, string? tier, bool moveFirst = false)
        {
            if (entry.Abilities is not { ValueKind: JsonValueKind.Object } abilities)
                return null;
            var t = TierFor(entry, tier) ?? "Bronze";
            var attrs = entry.Attributes(t, null);
            (double Gain, CardInfo Target, string Attribute, double Amount)? best = null;
            foreach (var ability in abilities.EnumerateObject().Select(p => p.Value))
            {
                if (ability.ValueKind != JsonValueKind.Object ||
                    !ability.TryGetProperty("Trigger", out var trigger) || Str(trigger, "$type") != "TTriggerOnCardSold" ||
                    !ability.TryGetProperty("Action", out var action) || Str(action, "$type") != "TActionCardModifyAttribute" ||
                    (action.TryGetProperty("Duration", out var dur) && dur.ValueKind == JsonValueKind.Object) ||
                    Str(action, "AttributeType") is not { } attribute || Str(action, "Operation") != "Add" ||
                    !action.TryGetProperty("Target", out var target) || target.ValueKind != JsonValueKind.Object)
                    continue;
                double amount;
                var value = action.TryGetProperty("Value", out var vv) ? vv : default;
                switch (Str(value, "$type"))
                {
                    case "TFixedValue":
                        amount = value.TryGetProperty("Value", out var fv) && fv.ValueKind == JsonValueKind.Number ? fv.GetDouble() : 0;
                        break;
                    case "TReferenceValueCardAttribute":
                        amount = attrs.GetValueOrDefault(Str(value, "AttributeType") ?? "");
                        if (value.TryGetProperty("Modifier", out var mod) && mod.ValueKind == JsonValueKind.Object &&
                            Str(mod, "ModifyMode") == "Multiply" && mod.TryGetProperty("Value", out var mv) &&
                            mv.TryGetProperty("Value", out var mvv) && mvv.ValueKind == JsonValueKind.Number)
                            amount *= mvv.GetDouble();
                        break;
                    default:
                        continue;
                }
                if (amount == 0)
                    continue;
                var ordered = _board.Where(c => c.IsItem).OrderBy(c => c.Socket ?? 0).ToList();
                var cond = target.TryGetProperty("Conditions", out var cc) && cc.ValueKind == JsonValueKind.Object ? cc : (JsonElement?)null;
                bool Fits(CardInfo c)
                {
                    if ((_db.FindById(c.TemplateId) ?? _db.Find(c.DisplayName)) is { } own && !CriteriaAllows(cond, c, own))
                        return false;
                    if (cond is not { } k)
                        return true;
                    // 흔한 조건만: 속성 > 0(탄약 · 대기 있는 아이템), 극대화 가능. 모르는 조건은 통과.
                    if (Str(k, "$type") == "TCardConditionalAttribute" && Str(k, "ComparisonOperator") == "GreaterThan")
                        return (_db.FindById(c.TemplateId)?.Attributes(c.Tier, c.Enchantment).GetValueOrDefault(Str(k, "Attribute") ?? "") ?? 0) > 0;
                    if (Str(k, "$type") == "TCardConditionalAnd" && k.TryGetProperty("Conditions", out var list) && list.ValueKind == JsonValueKind.Array)
                        return list.EnumerateArray().All(x => Str(x, "$type") != "TCardConditionalAttribute" || Str(x, "ComparisonOperator") != "GreaterThan" ||
                            (_db.FindById(c.TemplateId)?.Attributes(c.Tier, c.Enchantment).GetValueOrDefault(Str(x, "Attribute") ?? "") ?? 0) > 0);
                    return true;
                }
                var fits = ordered.Where(Fits).ToList();
                CardInfo? victim = (Str(target, "$type"), Str(target, "TargetMode")) switch
                {
                    ("TTargetCardXMost", "LeftMostCard") => fits.FirstOrDefault(),
                    ("TTargetCardXMost", "RightMostCard") => fits.LastOrDefault(),
                    _ => null,
                };
                if (victim is null)
                    continue;
                if (moveFirst && Str(target, "TargetMode") != "LeftMostCard")
                    continue;
                foreach (var pick in moveFirst ? fits : new List<CardInfo> { victim })
                {
                victim = pick;
                var copy = System.Text.Json.JsonSerializer.Deserialize<CardInfo>(System.Text.Json.JsonSerializer.Serialize(victim))!;
                copy.LiveBonus = new Dictionary<string, double>(victim.LiveBonus ?? new Dictionary<string, double>());
                copy.LiveBonus[attribute] = copy.LiveBonus.GetValueOrDefault(attribute) + amount;
                if (attribute == "AmmoMax")
                    copy.LiveBonus["Ammo"] = copy.LiveBonus.GetValueOrDefault("Ammo") + amount;
                var gain = _sim.Run(_board.Select(c => c == victim ? copy : c), _skills).Power - _baseline.Power
                           + (moveFirst ? 0 : SellPrice(entry, t) * GainedGoldPower); // 가진 것을 언제 팔지는 골드가 같으니 오르는 몫만.
                if (best is null || gain > best.Value.Gain)
                    best = (gain, victim, attribute, amount);
                }
            }
            return best;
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
                        if (!pre.TryGetProperty("Subject", out var subject) ||
                            !subject.TryGetProperty("Conditions", out var cond) || cond.ValueKind != JsonValueKind.Object)
                            break;
                        // "친구 · 덫 · 음식 … 아이템이 있으면"(작은 털복숭이 몬스터: 친구가 있어야 그 스킬이 나온다).
                        // 예전엔 Id 조건만 봐서 없는 태그 그룹까지 후보에 넣었다(사용자 지적).
                        if (Str(cond, "$type") is "TCardConditionalTag" or "TCardConditionalHiddenTag")
                        {
                            var tags = Items(cond, "Tags").Select(x => x.GetString() ?? "").ToHashSet();
                            var all = Str(cond, "Operator") == "All";
                            var tagSection = Str(subject, "TargetSection") ?? "";
                            var pool = tagSection.Contains("Skill") ? _snapshot.Skills
                                : tagSection.Contains("Stash") ? _snapshot.Board.Concat(_snapshot.Stash) : _snapshot.Board;
                            var tagCount = pool.Count(x =>
                            {
                                var have = new HashSet<string>(x.Tags);
                                if ((_db.FindById(x.TemplateId) ?? _db.Find(x.DisplayName)) is { } e)
                                {
                                    have.UnionWith(e.Tags);
                                    if (Str(cond, "$type") == "TCardConditionalHiddenTag")
                                        have.UnionWith(e.AllTags);
                                }
                                return all ? tags.All(have.Contains) : tags.Overlaps(have);
                            });
                            if (!Compare(tagCount, Str(pre, "Comparison"), Num(pre, "Amount")))
                                return false;
                            break;
                        }
                        // 대개 "이 스킬/아이템을 가졌으면" 조건.
                        if (Str(cond, "$type") != "TCardConditionalId")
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

        private IEnumerable<CardEntry> Pool(JsonElement group, string? maxTier) =>
            PoolWeighted(group, maxTier).Select(x => x.Entry);

        /// <summary>
        /// 후보와 각 후보가 대표하는 카드 수(Rep). 후보가 많으면 고르게 일부만 뽑아 각자 여러 장을 대표하게 하되,
        /// 이미 가진 아이템은 늘 넣는다(나오면 업그레이드라 값이 크다) — 그것은 자기 한 장만 대표한다.
        /// </summary>
        private List<(CardEntry Entry, double Rep)> PoolWeighted(JsonElement group, string? maxTier)
        {
            if (!group.TryGetProperty("Filters", out var filters) || filters.ValueKind != JsonValueKind.Array)
                return new List<(CardEntry, double)>();
            var result = new List<(CardEntry Entry, double Rep)>();
            var owned = _board.Concat(_snapshot.Stash).Select(c => c.TemplateId).OfType<string>()
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (var filter in filters.EnumerateArray())
            {
                switch (Str(filter, "$type"))
                {
                    case "TSpawnFilterIdList" when filter.TryGetProperty("Ids", out var ids) && ids.ValueKind == JsonValueKind.Array:
                    {
                        // 영웅 전용 선택지(정글 폐허 "막이면 시약 받기" …)는 내 영웅 것만 나온다.
                        var me = _snapshot.Hero ?? "";
                        result.AddRange(ids.EnumerateArray().Select(i => _db.FindById(i.GetString())).OfType<CardEntry>()
                            .Where(e => e.Heroes.Count == 0 || e.Heroes.Contains("Common") || e.Heroes.Contains(me) || me.Length == 0)
                            .Select(e => (e, 1.0)));
                    }
                        break;
                    case "TSpawnFilterQuery" when filter.TryGetProperty("Constraints", out var constraints):
                    {
                        var hero = _snapshot.Hero ?? "";
                        var matches = _db.All
                            .Where(e => e.Type is "Item" or "Skill")
                            .Where(e => !e.Name.StartsWith("[DEBUG]", StringComparison.OrdinalIgnoreCase)) // 게임 데이터의 시험용 카드(상점에 안 나옴)
                            .Where(e => _anyHero || e.Heroes.Count == 0 || e.Heroes.Contains("Common") || e.Heroes.Contains(hero))
                            .Where(e => Constraint(constraints, e, hero))
                            .Where(e => TierAllowed(e, maxTier))
                            .ToList();
                        // 후보가 많으면 고르게 일부만(계산 시간). 가진 아이템은 따로 빼서 늘 넣는다.
                        var mine = matches.Where(e => e.Id is not null && owned.Contains(e.Id)).ToList();
                        var rest = matches.Where(e => e.Id is null || !owned.Contains(e.Id)).ToList();
                        var rep = 1.0;
                        if (rest.Count > PoolSampleLimit)
                        {
                            rep = rest.Count / (double)PoolSampleLimit;
                            rest = Enumerable.Range(0, PoolSampleLimit).Select(i => rest[(int)(i * rep)]).ToList();
                        }
                        var segment = rest.Select(e => (e, rep)).Concat(mine.Select(e => (e, 1.0))).ToList();
                        // 게임은 내 영웅 아이템을 공용보다 훨씬 자주 보여 준다: choices.jsonl 실제 선택지 아이템 163개 중 내 영웅 133 · 공용 15
                        // (나머지는 다른 영웅 전용 이벤트). 같은 비중으로 두면 공용이 풀 대부분이라 발파크 후보 294개가 다 2% 로 나왔다.
                        if (hero.Length > 0 && !_anyHero)
                        {
                            var h = segment.Where(x => x.e.Heroes.Contains(hero)).Sum(x => x.Item2);
                            var c = segment.Where(x => !x.e.Heroes.Contains(hero)).Sum(x => x.Item2);
                            if (h > 0 && c > 0)
                            {
                                var fh = HeroOfferShare * (h + c) / h;
                                var fc = (1 - HeroOfferShare) * (h + c) / c;
                                segment = segment.Select(x => (x.e, x.Item2 * (x.e.Heroes.Contains(hero) ? fh : fc))).ToList();
                            }
                        }
                        result.AddRange(segment);
                        break;
                    }
                }
            }
            return result;
        }

        /// <summary>선택지(상점 · 이벤트 풀)에서 내 영웅 아이템이 차지하는 몫(실제 기록: 133 / (133 + 15) ≈ 0.9).</summary>
        private const double HeroOfferShare = 0.9;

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
