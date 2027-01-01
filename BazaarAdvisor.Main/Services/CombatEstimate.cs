using BazaarAdvisor.Main.Models;

namespace BazaarAdvisor.Main.Services;

/// <summary>
/// 보드의 카드 기본 수치(게임 카드 DB)로 30초 전투에서 내는 양을 어림한다.
/// 배치 추천에서 "독 +8, 피해 −120"처럼 무엇이 늘고 줄어드는지 보여 주는 용도다.
///
/// 계산: 쿨다운마다 한 번(멀티캐스트만큼) 발동, 탄약이 있으면 탄약 수까지만.
/// 시너지·패시브·조건부 효과·가속/감속에 따른 쿨다운 변화는 넣지 않는다(카드 문장을 해석해야 하므로).
/// </summary>
public static class CombatEstimate
{
    public const double FightSeconds = 30;

    /// <summary>보여 줄 수치: 게임 속성 이름, 대상 수 속성, 한글 이름, 단위가 시간(ms)인지.</summary>
    private static readonly Stat[] Stats =
    {
        new("DamageAmount", null, Lang.T("피해"), false),
        new("PoisonApplyAmount", null, Lang.T("독"), false),
        new("BurnApplyAmount", null, Lang.T("화상"), false),
        new("ShieldApplyAmount", null, Lang.T("보호막"), false),
        new("HealAmount", null, Lang.T("회복"), false),
        new("RegenApplyAmount", null, Lang.T("재생"), false),
        new("FreezeAmount", "FreezeTargets", Lang.T("빙결"), true),
        new("SlowAmount", "SlowTargets", Lang.T("감속"), true),
        new("HasteAmount", "HasteTargets", Lang.T("가속"), true),
        new("ChargeAmount", "ChargeTargets", Lang.T("충전"), true),
    };

    /// <summary>카드 여러 장의 30초 합계(한글 이름 → 양). 시간 효과는 초 단위.</summary>
    public static Dictionary<string, double> Total(IEnumerable<CardInfo> cards, ICardDatabase db)
    {
        var total = new Dictionary<string, double>();
        foreach (var card in cards)
        {
            foreach (var (name, value) in OfCard(card, db))
                total[name] = total.GetValueOrDefault(name) + value;
        }
        return total;
    }

    /// <summary>카드 한 장의 30초 합계. 쿨다운이 없는(패시브) 카드는 빈 결과.</summary>
    public static Dictionary<string, double> OfCard(CardInfo card, ICardDatabase db)
    {
        var result = new Dictionary<string, double>();
        var attrs = Attributes(card, db);
        if (attrs is null || !attrs.TryGetValue("CooldownMax", out var cooldown) || cooldown <= 0)
            return result;

        var uses = Uses(attrs, cooldown);
        var fired = FiredAttributes(card, db);
        foreach (var stat in Stats)
        {
            if (!attrs.TryGetValue(stat.Key, out var amount) || amount <= 0)
                continue;
            // 발동할 때 쓰는 수치만 센다(예: "무기를 쓸 때 충전" 같은 조건부 수치는 뺀다).
            if (fired is not null && !fired.Contains(stat.Key))
                continue;
            var targets = stat.Targets is not null && attrs.TryGetValue(stat.Targets, out var t) && t > 0 ? t : 1;
            var perUse = stat.IsTime ? amount / 1000.0 * targets : amount;
            result[stat.Label] = perUse * uses;
        }
        return result;
    }

    /// <summary>카드가 30초 동안 그 속성(예: PoisonApplyAmount)을 쓰는 행동을 몇 번 하는지. 안 하면 0.</summary>
    public static double Fires(CardInfo card, ICardDatabase db, string attribute)
    {
        var attrs = Attributes(card, db);
        if (attrs is null || !attrs.TryGetValue("CooldownMax", out var cooldown) || cooldown <= 0)
            return 0;
        var fired = FiredAttributes(card, db);
        if (fired is not null && !fired.Contains(attribute))
            return 0;
        return attrs.TryGetValue(attribute, out var amount) && amount > 0 ? Uses(attrs, cooldown) : 0;
    }

    /// <summary>"독 4 · 5초마다" 같은 카드 한 줄 요약. 수치를 모르면 빈 문자열.</summary>
    public static string Describe(CardInfo card, ICardDatabase db)
    {
        var attrs = Attributes(card, db);
        if (attrs is null)
            return "";
        if (!attrs.TryGetValue("CooldownMax", out var cooldown) || cooldown <= 0)
            return Lang.T("패시브");

        var parts = new List<string>();
        foreach (var stat in Stats)
        {
            if (!attrs.TryGetValue(stat.Key, out var amount) || amount <= 0)
                continue;
            var targets = stat.Targets is not null && attrs.TryGetValue(stat.Targets, out var t) && t > 1 ? $" ×{t:0}" : "";
            parts.Add(stat.IsTime ? Lang.F($"{stat.Label} {amount / 1000.0:0.#}초{targets}") : $"{stat.Label} {amount:0}");
        }
        var multicast = attrs.TryGetValue("Multicast", out var m) && m > 1 ? Lang.F($" ×{m:0}회") : "";
        var ammo = attrs.TryGetValue("AmmoMax", out var a) && a > 0 ? Lang.F($" (탄약 {a:0})") : "";
        var head = parts.Count == 0 ? Lang.T("효과") : string.Join(" · ", parts);
        return Lang.F($"{head}{multicast} / {cooldown / 1000.0:0.#}초{ammo}");
    }

    /// <summary>두 합계의 차이를 "독 +8 · 피해 −120" 식으로. 변화가 없으면 빈 문자열.</summary>
    public static string Difference(IReadOnlyDictionary<string, double> before, IReadOnlyDictionary<string, double> after)
    {
        var parts = new List<string>();
        foreach (var stat in Stats)
        {
            var delta = after.GetValueOrDefault(stat.Label) - before.GetValueOrDefault(stat.Label);
            if (Math.Abs(delta) < (stat.IsTime ? 0.05 : 0.5))
                continue;
            var sign = delta > 0 ? "+" : "−";
            var size = Math.Abs(delta);
            parts.Add(stat.IsTime ? Lang.F($"{stat.Label} {sign}{size:0.#}초") : $"{stat.Label} {sign}{size:0}");
        }
        return string.Join(" · ", parts);
    }

    /// <summary>합계를 "피해 240 · 독 36 · 빙결 4초" 식으로(0인 것은 뺀다).</summary>
    public static string Format(IReadOnlyDictionary<string, double> totals)
    {
        var parts = new List<string>();
        foreach (var stat in Stats)
        {
            var value = totals.GetValueOrDefault(stat.Label);
            if (value < (stat.IsTime ? 0.05 : 0.5))
                continue;
            parts.Add(stat.IsTime ? Lang.F($"{stat.Label} {value:0.#}초") : $"{stat.Label} {value:0}");
        }
        return string.Join(" · ", parts);
    }

    /// <summary>카드가 발동(쿨다운)할 때 쓰는 속성들. 능력 정보가 없으면 null(모든 수치를 센다).</summary>
    private static HashSet<string>? FiredAttributes(CardInfo card, ICardDatabase db)
    {
        var entry = db.Find(card.DisplayName) ?? db.Find(card.InternalName);
        if (entry is null || entry.Effects.Count == 0)
            return null;
        var fired = entry.Effects.Values.Where(e => e.OnFire && e.Attribute is not null).Select(e => e.Attribute!).ToHashSet();
        // 인챈트가 붙이는 효과(Heavy → 감속, Icy → 빙결 …)도 발동할 때 쓴다.
        if (card.Enchantment is not null && entry.Enchantments.TryGetValue(card.Enchantment, out var extra))
            fired.UnionWith(extra.Keys);
        return fired;
    }

    private static Dictionary<string, double>? Attributes(CardInfo card, ICardDatabase db)
    {
        var entry = db.Find(card.DisplayName) ?? db.Find(card.InternalName);
        if (entry is null || entry.Tiers.Count == 0)
            return null;
        return entry.Attributes(card.Tier, card.Enchantment);
    }

    /// <summary>30초 동안 발동 횟수: 쿨다운마다(첫 발동도 쿨다운 뒤) × 멀티캐스트, 탄약이 있으면 그 수까지.</summary>
    private static double Uses(Dictionary<string, double> attrs, double cooldownMs)
    {
        var fires = Math.Floor(FightSeconds * 1000 / cooldownMs);
        if (attrs.TryGetValue("AmmoMax", out var ammo) && ammo > 0)
            fires = Math.Min(fires, ammo);
        var multicast = attrs.TryGetValue("Multicast", out var m) && m > 1 ? m : 1;
        return fires * multicast;
    }

    private sealed record Stat(string Key, string? Targets, string Label, bool IsTime);
}
