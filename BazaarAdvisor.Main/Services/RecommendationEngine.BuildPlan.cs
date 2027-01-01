using BazaarAdvisor.Main.Models;

namespace BazaarAdvisor.Main.Services;

/// <summary>
/// 10승까지의 계획을 화면이 바뀔 때마다 다시 평가한다(사용자 "10승까지 하려면 추천 빌드에서 핵심이 되는 카드를 모아야 하는데
/// 나오는 스킬에 맞게 계획을 재 조정도 해야 하고", "이런것도 매번 평가가 이루어져야 하는데").
/// · 스킬 성향: 가이드에 이름이 없는 스킬도 독 · 화상 · 감속 같은 성향이 맞는 빌드의 가능성을 올린다.
/// · 핵심 모으기: 근거(가진 핵심 2장 이상)가 있으면 2일차부터 핵심 카드를 모은다.
/// · 골드 남기기: 목표 빌드에 안 쓰는 카드가 핵심 카드 살 돈을 축내면 그만큼 점수를 깎는다.
/// </summary>
public sealed partial class RecommendationEngine
{
    /// <summary>
    /// 스킬 성향 세기. 지난 런 26판을 되돌려 고름(그 판의 최종 보드를 뺀 빌드들로 3~6일차에 예측): 1순위 빌드와 최종 덱의 성향 일치도
    /// 3일 0.24→0.26 · 4일 0.27→0.33 · 5일 0.25→0.35 · 6일 0.32→0.38, 최종 아이템이 겹치는 정도는 거의 그대로.
    /// </summary>
    private const double SkillAffinityWeight = 6;

    /// <summary>핵심 카드 값에 모자라게 되는 골드 1G 의 점수. 기록으로 맞춘 값이 아니라 어림(4G 카드가 4G 를 다 쓰면 −0.6).</summary>
    private const double ReservePerGold = 0.15;

    private static readonly string[] s_mechanics =
    {
        "Poison", "Burn", "Freeze", "Slow", "Haste", "Shield", "Heal", "Regen", "Crit", "Ammo", "Weapon", "Potion", "Flying", "Damage",
        "Charge", "Lifesteal", "Reagent", "Rage", "Enrage", "Relic", "Aquatic", "Tool", "Friend", "Property", "Cooldown", "Joy", "Tempo",
    };

    /// <summary>빌드마다 성향이 다른 빌드 평균보다 얼마나 센지(핵심 아이템 중 그 성향인 비율의 차).</summary>
    private sealed class BuildLeanings
    {
        private readonly ICardDatabase? _cards;
        private readonly Dictionary<string, Dictionary<string, double>> _byBuild = new();

        public BuildLeanings(BuildCatalog catalog, ICardDatabase? cards)
        {
            _cards = cards;
            if (cards is null)
                return;
            foreach (var build in catalog.Builds)
            {
                var share = s_mechanics.ToDictionary(m => m, _ => 0.0);
                foreach (var name in build.Core)
                    foreach (var m in Of(cards.Find(name)))
                        share[m] += 1.0 / build.Core.Count;
                _byBuild[build.Id] = share;
            }
            foreach (var m in s_mechanics)
            {
                var mean = _byBuild.Values.Average(v => v[m]);
                foreach (var v in _byBuild.Values)
                    v[m] -= mean;
            }
        }

        private static IEnumerable<string> Of(CardEntry? entry) =>
            entry is null ? Array.Empty<string>()
                : entry.AllTags.Select(t => t.Replace("Reference", "")).Distinct().Where(t => s_mechanics.Contains(t));

        /// <summary>이 스킬의 성향이 그 빌드에 얼마나 맞는지(점수)와 가장 맞는 성향. 모르면 0.</summary>
        public (double Value, string? Mechanic) Skill(BuildGuide build, CardInfo skill)
        {
            if (_cards is null || !skill.IsSkill || !_byBuild.TryGetValue(build.Id, out var share))
                return (0, null);
            var best = Of(_cards.FindById(skill.TemplateId) ?? _cards.Find(skill.DisplayName))
                .Select(m => (Value: share[m], Mechanic: m)).OrderByDescending(x => x.Value).FirstOrDefault();
            return best.Mechanic is null ? (0, null) : (best.Value * SkillAffinityWeight, best.Mechanic);
        }
    }

    /// <summary>
    /// 핵심 모으기 세기(0~1). 4일차부터 커져 6일차 0.8 · 8일차에 다 찬다(골드 등급이 6일차부터 나온다: 6일 6% · 7일 24% · 8일 53%, 12-23 사용자 "핵심아이템이 6일차부터 나오거든"). 핵심을 2장 이상 가졌으면 2일차부터 모은 비율만큼 먼저 켠다.
    /// </summary>
    internal static double CollectRamp(int day, int coreOwned, int coreTotal)
    {
        var byDay = day >= CoreDay ? Math.Min(1, 0.8 + 0.1 * (day - CoreDay)) : Math.Clamp((day - 3) / 6.0, 0, 1);
        return day < 2 || coreOwned < 2 || coreTotal <= 0 ? byDay : Math.Max(byDay, Math.Min(0.6, (double)coreOwned / coreTotal));
    }

    /// <summary>
    /// 지금 보드에 못 쓰는 목표 빌드 재료를 돈 주고 모아도 되나. 7일차부터는 사고도 큰 아이템 하나 값이 남을 때만:
    /// 지난 자동 진행에서 이렇게 모은 것 중 나중에 보드에 오른 것이 4~6일차 36장 중 14장, 7일차부터는 58장(478골드) 중 8장(52골드)뿐이었다(12-25).
    /// </summary>
    internal static bool CollectNow(int day, int gold, int price) => day < CollectLateDay || gold - price >= CollectSpare;
    internal const int CollectLateDay = 7;
    private const int CollectSpare = 24;

    /// <summary>날마다 상점 아이템 등급 몫 · 골드가 남을 때 쓰는 값(EventValuer 안의 것, 테스트용으로 연다).</summary>
    internal static (string Tier, double Share)[] ShopTiersOn(int day) => EventValuer.ShopTiers(day);
    internal static double XpPowerAt(int level) => EventValuer.XpPower(level);
    internal static double ShopCostShare(int gold) => EventValuer.CostShare(gold);
    internal static double ReceivedGoldShare(int gold, int day) => EventValuer.GainShare(gold, day);

    /// <summary>핵심이 본격적으로 나오는 날(상점에 골드 등급이 섞이기 시작).</summary>
    internal const int CoreDay = 6;

    /// <summary>
    /// 상인 · 이벤트의 빌드 맞춤 점수(하나라도 나올 확률 × 나오면 평균 가치). 5일차까지는 많아야 3, 핵심이 나오는 6일차부터는 두 배로 치고 8까지.
    /// 핵심 살 돈이 모자라면 그만큼 덜 친다. 예전엔 늘 3까지라 7~20점짜리 전투력 기대값에 묻혀 핵심 파는 상인을 지나쳤다.
    /// </summary>
    internal static double MerchantFit(int day, double anyChance, double average, int gold, int reserve) =>
        day < CoreDay ? Math.Min(3, anyChance * average)
            : Math.Min(8, 2 * anyChance * average) * (reserve <= 0 ? 1 : Math.Clamp((double)gold / reserve, 0, 1));

    /// <summary>카드 값 어림: 작은 것 2 · 중간 4 · 큰 것 6, 등급마다 두 배.</summary>
    internal static int TypicalPrice(string? size, string? tier) =>
        (size switch { "Large" => 6, "Medium" => 4, _ => 2 }) * (tier switch { "Silver" => 2, "Gold" => 4, "Diamond" or "Legendary" => 8, _ => 1 });

    /// <summary>핵심을 이미 모으고 있는 가장 유력한 빌드(가능성 10% 이상). 없으면 null.</summary>
    private static BuildScore? Collecting(IEnumerable<BuildScore> builds) =>
        builds.FirstOrDefault(b => b.CoreOwned > 0 && b.Probability >= 0.1);

    /// <summary>그날 상점에 나오는 등급: 시작 등급이 낮아도 5일차부터는 실버로, 8일차부터는 골드로 나와 값이 오른다(5일차에 미리 아껴 6일차에 산다).</summary>
    internal static string? ShopTier(string? starting, int day)
    {
        var least = day >= 8 ? "Gold" : day >= 5 ? "Silver" : "Bronze";
        return Array.IndexOf(CardEntry.TierOrder, starting ?? "Bronze") >= Array.IndexOf(CardEntry.TierOrder, least) ? starting : least;
    }

    /// <summary>핵심 카드 살 돈(목표 빌드에서 아직 없는 핵심의 평균 값). 목표에 근거(가진 핵심)가 없으면 0.</summary>
    private int CoreReserve(BuildScore? target, HashSet<string> ownedKeys, CatalogIndex index, int day)
    {
        if (target is not { CoreOwned: > 0 } || _simulator is null)
            return 0;
        var prices = target.Guide.Core.Where(n => !ownedKeys.Contains(index.Key(n)))
            .Select(n => _simulator.Database.Find(n)).Where(e => e is { Type: "Item" })
            .Select(e => TypicalPrice(e!.Size, ShopTier(e.StartingTier, day))).ToList();
        return prices.Count == 0 ? 0 : (int)Math.Round(prices.Average());
    }

    /// <summary>골드 1G 까지 따져, 사고 나면 핵심 카드 값에 얼마나 더 모자라게 되는지(점수로).</summary>
    internal static double ReservePenalty(int gold, int price, int reserve) =>
        price <= 0 ? 0 : (Math.Max(0, reserve - Math.Max(0, gold - price)) - Math.Max(0, reserve - gold)) * ReservePerGold;

    private void KeepGoldForCore(GameSnapshot snapshot, BuildScore? collecting, BuildScore? target, HashSet<string> ownedKeys, CatalogIndex index, List<OptionAdvice> options)
    {
        if (snapshot.SelectionIsFree || snapshot.State == "Loot")
            return;
        var reserve = CoreReserve(collecting, ownedKeys, index, snapshot.Day);
        if (reserve <= 0)
            return;
        var changed = false;
        foreach (var o in options.Where(o => o.Affordable && (o.Card.IsItem || o.Card.IsSkill) && o.Fight is null && o.Card.BuyPrice is > 0))
        {
            if (new[] { collecting, target }.Any(b => b is not null && index.GetRole(b.Guide, o.Card) is { } role && role != Role.Filler))
                continue;
            var penalty = ReservePenalty(snapshot.Gold, o.Card.BuyPrice!.Value, reserve);
            if (penalty < 0.05)
                continue;
            o.Score = Math.Round(o.Score - penalty, 2);
            o.Reasons = o.Reasons.Append(Lang.F($"핵심 카드 살 돈(약 {reserve}G)을 축냄 −{penalty:0.0}") + (o.Score <= 0 ? Lang.T(" — 사지 말고 돈 아끼기") : "")).ToList();
            changed = true;
        }
        if (changed)
            Rerank(options);
    }

    /// <summary>점수가 바뀐 뒤 다시 줄 세우기: 돈이 모자라 못 사는 것은 늘 맨 뒤.</summary>
    private static void Rerank(List<OptionAdvice> options)
    {
        var ranked = options.OrderByDescending(o => o.Affordable).ThenByDescending(o => o.Score).ToList();
        options.Clear();
        options.AddRange(ranked);
        for (var i = 0; i < options.Count; i++)
        {
            var o = options[i];
            o.Rank = i + 1;
            if (o.Card.IsItem && o.Fight is null && o.PowerGain is not null)
                o.Verdict = !o.Affordable || o.Score <= 0.5 ? OptionVerdict.Low : i == 0 ? OptionVerdict.Best : OptionVerdict.Good;
        }
    }

    /// <summary>스킬 때문에 목표 빌드가 바뀌었거나 힘을 받으면 그 까닭을 한 줄로.</summary>
    private static IEnumerable<string> PlanNote(BuildScore? target, BuildLeanings leanings, GameSnapshot snapshot, Func<string, string> cardName)
    {
        if (target is null)
            yield break;
        var fits = snapshot.Skills.Select(s => (Skill: s, Fit: leanings.Skill(target.Guide, s))).Where(x => x.Fit.Value >= 0.5)
            .OrderByDescending(x => x.Fit.Value).Take(3).ToList();
        if (fits.Count > 0)
            yield return Lang.F($"계획: {target.Guide.DisplayName} {target.Probability:P0} · 핵심 {target.CoreOwned}/{target.CoreTotal} — 맞는 스킬: ") +
                         string.Join(", ", fits.Select(x => $"{cardName(x.Skill.DisplayName)}({KindName(x.Fit.Mechanic!)})"));
    }
}
