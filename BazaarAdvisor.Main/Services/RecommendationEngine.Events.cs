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
            var budget = paid && depth == 0 ? _snapshot.Gold : (int?)null;
            if (budget is { } g && rerollCost > 0)
                rerolls = Math.Min(rerolls, Math.Max(0, g - 1) / rerollCost);
            var result = EvaluateSpawn(spawn, tier, depth, multi, rerolls, budget);
            if (depth == 0)
                LastRules = (multi, rerolls); // 안쪽 평가가 덮어쓰지 않게 끝난 뒤에 둔다.
            return result;
        }

        /// <summary>마지막으로 평가한 상인의 규칙(문장용).</summary>
        public (bool Multi, int Rerolls) LastRules { get; private set; }

        public void ResetRules() => LastRules = (false, 0);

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
            JsonElement spawn, string? tier, int depth, bool multi = false, int rerolls = 0, int? budget = null)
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
            var weighted = new List<(CardEntry Entry, double Value, double P, int Price)>();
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
                    weighted.Add((e, Value(e, allowedTier, depth), weight / pool.Count,
                        budget is null ? 0 : BuyPrice(e, TierFor(e, allowedTier) ?? e.StartingTier ?? "Bronze")));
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
            if (multi || rerolls > 0 || budget is not null)
                expected = MerchantExpected(weighted, k, multi, rerolls, budget);
            var best = weighted
                .GroupBy(x => x.Entry.Id)
                .Select(g => (g.First().Entry, g.First().Value))
                .OrderByDescending(x => x.Value)
                .Take(3)
                .ToList();
            return (expected, best, poolSize, k);
        }
        /// <summary>
        /// 상인 기대값(몬테카를로, 고정 시드): k개를 보여 주고 리롤이 있으면 더 나은 묶음을 고른다.
        /// 여러 개를 살 수 있으면 골드로 살 수 있는 만큼(대략 5골드에 1개, 최대 3개) 좋은 것부터 사되
        /// 보드 칸을 나눠 쓰므로 두 번째는 0.6, 세 번째는 0.35 만 친다.
        /// </summary>
        private double MerchantExpected(List<(CardEntry Entry, double Value, double P, int Price)> weighted, int k, bool multi, int rerolls, int? budget)
        {
            var buys = multi ? 3 : 1;
            double[] share = { 1.0, 0.6, 0.35 };
            var total = weighted.Sum(x => x.P);
            var cdf = new double[weighted.Count];
            double acc = 0;
            for (var i = 0; i < weighted.Count; i++)
                cdf[i] = acc += weighted[i].P / total;
            var rng = new Random(12345);
            (double Value, int Price) Draw()
            {
                var r = rng.NextDouble();
                var i = Array.BinarySearch(cdf, r);
                var x = weighted[Math.Min(weighted.Count - 1, i < 0 ? ~i : i)];
                return (x.Value, x.Price);
            }
            double Batch()
            {
                // 좋은 것부터, 남은 골드로 살 수 있으면 산다(골드가 없으면 아무것도 못 산다).
                var money = budget ?? int.MaxValue;
                var got = new List<double>();
                foreach (var (value, price) in Enumerable.Range(0, k).Select(_ => Draw()).Where(x => x.Value > 0).OrderByDescending(x => x.Value))
                {
                    if (got.Count >= buys)
                        break;
                    if (price > money)
                        continue;
                    money -= price;
                    got.Add(value);
                }
                return got.Select((v, i) => v * share[i]).Sum();
            }
            const int samples = 600;
            double sum = 0;
            for (var s = 0; s < samples; s++)
            {
                var value = Batch();
                // 리롤: 지금 묶음이 별로면(기대 이하) 새로 본다. 단순화해 "더 나은 쪽"을 취한다.
                for (var r = 0; r < rerolls; r++)
                    value = Math.Max(value, Batch());
                sum += value;
            }
            return sum / samples;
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
                else if (StatChange(entry) is { } stat)
                    value = stat.Gain;
                else if (Pedestal(entry, n => n) is { } pedestal)
                    value = pedestal.Gain;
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

        // 전투 밖 능력치의 전투력 환산(어림): 골드 1 ≈ 30, 수입 +1 ≈ 남은 날 × 30, 경험치 1 ≈ 40, 최대 체력 1 ≈ 0.5(버티기와 같게).
        private const double GoldPower = 30;
        private const double ExperiencePower = 40;
        private const double HealthMaxPower = 0.5;

        /// <summary>
        /// 고르면 내 능력치가 바뀌는 선택지(재생 팅크: 레벨×3 재생, 개인 트레이너: 최대 체력, 대출: 골드 …).
        /// 바뀐 능력치로 전투를 다시 돌려(재생 회복, "내 재생만큼" 같은 참조까지) 전투력 차이를 보고, 골드·경험치는 어림값을 더한다.
        /// </summary>
        public (double Gain, string Text)? StatChange(CardEntry entry)
        {
            if (entry.Abilities is not { ValueKind: JsonValueKind.Object } abilities)
                return null;
            var stats = new Dictionary<string, int>(_snapshot.Attributes);
            var deltas = new List<(string Attr, int Delta)>();
            foreach (var ability in abilities.EnumerateObject().Select(p => p.Value))
            {
                if (ability.ValueKind != JsonValueKind.Object ||
                    !ability.TryGetProperty("Trigger", out var trigger) || trigger.ValueKind != JsonValueKind.Object ||
                    Str(trigger, "$type") != "TTriggerOnCardSelected" ||
                    !ability.TryGetProperty("Action", out var action) || action.ValueKind != JsonValueKind.Object ||
                    Str(action, "$type") != "TActionPlayerModifyAttribute")
                    continue;
                var attr = Str(action, "AttributeType");
                if (attr is null || !action.TryGetProperty("Value", out var value) || PlayerValue(value) is not double amount)
                    continue;
                var delta = (int)Math.Round(Str(action, "Operation") == "Subtract" ? -amount : amount);
                if (delta == 0)
                    continue;
                stats[attr] = stats.GetValueOrDefault(attr) + delta;
                deltas.Add((attr, delta));
            }
            if (deltas.Count == 0)
                return null;

            var gain = _sim.Run(_board, _skills, player: stats).Power - _baseline.Power;
            var remainingDays = Math.Max(1, 10 - _snapshot.Day);
            var parts = new List<string>();
            foreach (var (attr, delta) in deltas)
            {
                var (label, extra) = attr switch
                {
                    "HealthRegen" => ("재생", 0.0),
                    "HealthMax" => ("최대 체력", delta * HealthMaxPower),
                    "Gold" => ("골드", delta * GoldPower),
                    "Income" => ("수입", delta * GoldPower * remainingDays),
                    "Experience" => ("경험치", delta * ExperiencePower),
                    "Prestige" => ("명성", 0.0),
                    _ => ("", 0.0),
                };
                gain += extra;
                if (label.Length > 0)
                    parts.Add($"{label} {(delta > 0 ? "+" : "−")}{Math.Abs(delta)}");
            }
            return (gain, string.Join(", ", parts));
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
                return (0, "해당하는 내 아이템이 없음");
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
                    what = $"{cardName(item.DisplayName)} {TierLabel(next)}로 업그레이드";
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
                        what = $"{cardName(item.DisplayName)}에 {cardName(usable[0].Enchantment)} 인챈트";
                    else
                    {
                        var top = each.MaxBy(x => x.Gain);
                        var low = each.MinBy(x => x.Gain);
                        what = $"{cardName(item.DisplayName)}에 무작위 인챈트 {usable.Count}종 평균 " +
                               $"(최고 {cardName(top.Enchantment)} {top.Gain:+0;-0}, 최저 {cardName(low.Enchantment)} {low.Gain:+0;-0})";
                    }
                }
                result.Add((item, gain, what));
            }
            return result;
        }

        private static string TierLabel(string tier) => tier switch
        {
            "Silver" => "실버", "Gold" => "골드", "Diamond" => "다이아", "Legendary" => "전설", _ => tier,
        };

        private static bool HasEnchantment(CardEntry item, string enchantment) =>
            item.EnchantmentData is { ValueKind: JsonValueKind.Object } data && data.TryGetProperty(enchantment, out _);

        /// <summary>아이템 하나를 바꿨을 때 전투력 변화(보드 아이템은 그 자리에서, 보관함 아이템은 보드에 넣어서).</summary>
        private double Changed(CardInfo item, Action<CardInfo> change)
        {
            var copy = System.Text.Json.JsonSerializer.Deserialize<CardInfo>(System.Text.Json.JsonSerializer.Serialize(item))!;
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
                    result = Str(c, "Enchantment") is { } wanted ? item.Enchantment == wanted : item.Enchantment is not null;
                    break;
                case "TCardConditionalEnchantmentEligible":
                    result = Str(c, "Enchantment") is not { } e || HasEnchantment(entry, e);
                    break;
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
        private static int BuyPrice(CardEntry entry, string tier)
        {
            var listed = TierAttribute(entry, tier, "BuyPrice");
            if (listed > 0 || entry.Type != "Item")
                return listed;
            var size = entry.Size switch { "Small" => 2, "Medium" => 4, "Large" => 6, _ => 4 };
            var mult = tier switch { "Silver" => 2, "Gold" => 4, "Diamond" => 8, "Legendary" => 16, _ => 1 };
            return size * mult;
        }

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
            var best = _db.FindById(item.TemplateId) is { } entry ? SellPrice(entry, item.Tier ?? "Bronze") * GoldPower : 0.0;
            foreach (var c in _board.Where(c => c.IsItem && c.Size == item.Size))
                best = Math.Max(best, _sim.Run(_board.Select(b => b == c ? item : b), _skills).Power - _baseline.Power);
            return best;
        }

        public (CardInfo Target, double Expected, double Upside, double Chance, CardEntry? BestEntry, int PoolSize, string? Bonus)? SellTransform(CardInfo seller)
        {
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
                foreach (var target in _board.Where(c => c.IsItem && c.Tier != "Legendary").Concat(stash))
                {
                    var fromStash = !_board.Contains(target);
                    var bonus = TransformBonus(target);
                    var bonusPower = (bonus?.Gold ?? 0) * GoldPower;
                    var oldWorth = fromStash ? StashWorth(target) : 0;
                    var same = pool.Where(e => e.Size == target.Size && e.Id != target.TemplateId).ToList();
                    if (same.Count == 0)
                        continue;
                    if (same.Count > 40)
                    {
                        var step = same.Count / 40.0;
                        same = Enumerable.Range(0, 40).Select(i => same[(int)(i * step)]).ToList();
                    }
                    var gains = same.Select(e =>
                    {
                        var replaced = new CardInfo
                        {
                            TemplateId = e.Id, Name = e.Name, InternalName = e.Name, Type = "Item",
                            Tier = TierFor(e, target.Tier), Size = e.Size,
                        };
                        // 시뮬레이션이 폭주하는 카드(자기 증폭)가 평균을 망치지 않게 지금 힘의 2배로 자른다.
                        var raw = fromStash
                            ? StashWorth(replaced) - oldWorth
                            : _sim.Run(_board.Select(c => c == target ? replaced : c), _skills).Power - _baseline.Power;
                        var cap = Math.Max(500, _baseline.Power * 2);
                        return (Entry: e, Gain: Math.Clamp(raw, -cap, cap) + bonusPower);
                    }).ToList();
                    var expected = gains.Average(g => g.Gain);
                    if (best is null || expected > best.Value.Expected)
                    {
                        var top = gains.MaxBy(g => g.Gain);
                        best = (target, expected, top.Gain, gains.Count(g => g.Gain > 0) / (double)gains.Count, top.Entry, same.Count,
                            bonus is { } b ? $"{b.Name} 획득(팔면 {b.Gold}골드 ≈ 전투력 {bonusPower:0})" : null);
                    }
                }
                return best;
            }
            return null;
        }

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
