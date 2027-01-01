using System.Text.RegularExpressions;
using BazaarAdvisor.Main.Models;

namespace BazaarAdvisor.Main.Services;

/// <summary>
/// 카드 설명 문장을 실제 수치로 채워 보여 주고, 내 보드와 어떻게 맞물리는지 어림한다.
/// 예) 굴절기: "피해를 20 줍니다." / "When you Slow, Freeze, Burn or Poison, this gains 20 Damage for the fight."
///     → 내 보드: 30초 동안 독·빙결 발동 약 24회 → 피해 최대 +480
/// </summary>
public static partial class CardText
{
    /// <summary>설명 문장들(화면 언어, 자리표시자는 그 티어의 수치로 채움). 카드를 모르면 빈 목록.</summary>
    public static IReadOnlyList<string> Lines(CardInfo card, ICardDatabase db, Func<string, string> translate)
    {
        var entry = Find(card, db);
        if (entry is null)
            return Array.Empty<string>();
        var attrs = entry.Attributes(card.Tier, card.Enchantment);
        return entry.Tooltips
            .Select(t => Fill(NameGains(t, Translate(t, translate), entry), entry, attrs))
            .Where(t => t.Length > 0)
            .Distinct()
            .ToList();
    }

    /// <summary>
    /// "내가 독/빙결/화상/감속/… 할 때마다 이 카드의 피해가 오른다" 같은 능력이 있으면,
    /// 보드의 다른 카드들이 30초 동안 그 행동을 몇 번 하는지 세어 얼마나 커지는지 한 줄로. 해당 없으면 null.
    /// </summary>
    public static string? BoardInteraction(CardInfo card, IEnumerable<CardInfo> board, ICardDatabase db)
    {
        var entry = Find(card, db);
        if (entry is null)
            return null;
        var attrs = entry.Attributes(card.Tier, card.Enchantment);
        var growing = entry.Effects.Values
            .Where(e => e.PerformedTrigger is not null && e.ModifiesAttribute is not null)
            .ToList();
        if (growing.Count == 0)
            return null;

        var boardList = board.ToList();
        var lines = new List<string>();
        foreach (var group in growing.GroupBy(e => e.ModifiesAttribute!))
        {
            var kinds = group.Select(e => e.PerformedTrigger!).Distinct().ToList();
            var perTrigger = group.Select(e => Value(e, attrs)).FirstOrDefault(v => v is not null) ?? 0;
            if (perTrigger <= 0)
                continue;

            var events = 0.0;
            foreach (var other in boardList)
                events += kinds.Sum(k => CombatEstimate.Fires(other, db, KindAttribute(k)));

            var label = AttributeLabel(group.Key);
            var kindText = string.Join("·", kinds.Select(KindLabel));
            if (events < 0.5)
            {
                lines.Add(Lang.F($"내 보드엔 {kindText} 카드가 없어 {label}{Josa.IGa(label)} 오르지 않음"));
                continue;
            }
            lines.Add(Lang.F($"내 보드: 30초 동안 {kindText} 약 {events:0}회 → 이 카드 {label}{Josa.IGa(label)} 한 번에 최대 +{perTrigger * events:0}까지 커짐"));
        }
        return lines.Count == 0 ? null : string.Join("\n", lines);
    }

    private static CardEntry? Find(CardInfo card, ICardDatabase db)
    {
        var entry = db.Find(card.DisplayName) ?? db.Find(card.InternalName);
        return entry is null || entry.Tiers.Count == 0 ? null : entry;
    }

    /// <summary>게임 번역 DB는 영어 원문 그대로를 키로 쓴다. 끝의 마침표 차이만 한 번 더 맞춰 본다.</summary>
    private static string Translate(string english, Func<string, string> translate)
    {
        var shown = translate(english);
        if (shown != english)
            return shown;
        var other = english.EndsWith('.') ? english[..^1] : english + ".";
        var alt = translate(other);
        return alt != other ? alt : english;
    }

    /// <summary>
    /// 원문이 "this gains {ability.1}"처럼 무엇이 오르는지 말하지 않는 문장(게임은 화면에서 따로 붙인다)에 이름을 채운다:
    /// "25 획득합니다" → "피해 25 획득합니다". 이름이 이미 문장에 있거나 번역이 없으면 그대로.
    /// </summary>
    private static string NameGains(string english, string shown, CardEntry entry)
    {
        if (shown == english)
            return shown;
        foreach (Match m in BareGain().Matches(english))
        {
            var key = m.Groups[1].Value;
            if (!entry.Effects.TryGetValue(key, out var effect) || effect.ModifiesAttribute is not { } attribute)
                continue;
            var label = AttributeLabel(attribute);
            var at = shown.IndexOf("{" + key + "}", StringComparison.Ordinal);
            if (label == attribute || at < 0)
                continue;
            var near = shown[Math.Max(0, at - label.Length - 3)..Math.Min(shown.Length, at + key.Length + 5 + label.Length)];
            if (!near.Contains(label, StringComparison.Ordinal))
                shown = shown.Insert(at > 0 && shown[at - 1] == '+' ? at - 1 : at, label + " ");
        }
        return shown;
    }

    private static string Fill(string text, CardEntry entry, Dictionary<string, double> attrs) =>
        Placeholder().Replace(text, m =>
        {
            var key = m.Groups[1].Value;          // ability.0 / aura.2
            var suffix = m.Groups[2].Value;       // "" / targets / mod
            if (!entry.Effects.TryGetValue(key, out var effect))
                return "?";
            // 재사용 대기시간을 바꾸는 오라는 밀리초인데 시간 표시가 없다: "3000초" 대신 3초.
            bool Seconds(double v)
            {
                var after = text.AsSpan(m.Index + m.Length).TrimStart();
                return v >= 100 && (after.StartsWith("초") || after.StartsWith("second"));
            }
            if (suffix == "targets")
                return effect.TargetsAttribute is not null && attrs.TryGetValue(effect.TargetsAttribute, out var t) ? $"{t:0}" : "1";
            var mod = effect.ModFixed ?? (effect.ModAttribute is not null && attrs.TryGetValue(effect.ModAttribute, out var mv) ? mv : null);
            if (suffix == "mod")
                return mod is { } m1 ? $"{(Seconds(m1) ? m1 / 1000 : m1):0.##}" : "?";
            var value = Value(effect, attrs);
            if (value is null)
                return effect.PerCount && mod is { } m2 ? Lang.F($"{m2:0.##}×개수") : "?";
            return effect.IsTime || Seconds(value.Value) ? $"{value / 1000.0:0.#}" : $"{value:0.##}";
        });

    private static double? Value(CardEffect effect, Dictionary<string, double> attrs)
    {
        if (effect.Fixed is not null)
            return effect.Fixed;
        if (effect.Attribute is not null && attrs.TryGetValue(effect.Attribute, out var v))
            return v;
        return null;
    }

    private static string KindAttribute(string kind) => kind switch
    {
        "Poison" => "PoisonApplyAmount",
        "Burn" => "BurnApplyAmount",
        "Freeze" => "FreezeAmount",
        "Slow" => "SlowAmount",
        "Haste" => "HasteAmount",
        "Charge" => "ChargeAmount",
        "Shield" => "ShieldApplyAmount",
        "Heal" => "HealAmount",
        "Regen" => "RegenApplyAmount",
        _ => kind + "Amount",
    };

    private static string KindLabel(string kind) => kind switch
    {
        "Poison" => Lang.T("독"),
        "Burn" => Lang.T("화상"),
        "Freeze" => Lang.T("빙결"),
        "Slow" => Lang.T("감속"),
        "Haste" => Lang.T("가속"),
        "Charge" => Lang.T("충전"),
        "Shield" => Lang.T("보호막"),
        "Heal" => Lang.T("회복"),
        "Regen" => Lang.T("재생"),
        _ => kind,
    };

    private static string AttributeLabel(string attribute) => attribute switch
    {
        "DamageAmount" => Lang.T("피해"),
        "PoisonApplyAmount" => Lang.T("독"),
        "BurnApplyAmount" => Lang.T("화상"),
        "ShieldApplyAmount" => Lang.T("보호막"),
        "HealAmount" => Lang.T("회복"),
        "RegenApplyAmount" => Lang.T("재생"),
        "CritChance" => Lang.T("치명타 확률"),
        _ => attribute,
    };

    /// <summary>뒤에 이름이 붙지 않은 값: 문장 끝, 구두점, "and {…}", "for …" 앞.</summary>
    [GeneratedRegex(@"\{((?:ability|aura)\.[A-Za-z0-9]+)\}(?=\s*(?:$|[.,;]|and \{|for ))")]
    private static partial Regex BareGain();

    [GeneratedRegex(@"\{((?:ability|aura)\.[A-Za-z0-9]+)(?:\.(targets|mod))?\}")]
    private static partial Regex Placeholder();
}
