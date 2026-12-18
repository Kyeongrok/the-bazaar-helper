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
            .Select(t => Fill(Translate(t, translate), entry, attrs))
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
                lines.Add($"내 보드엔 {kindText} 카드가 없어 {label}{Josa.IGa(label)} 오르지 않음");
                continue;
            }
            lines.Add($"내 보드: 30초 동안 {kindText} 약 {events:0}회 → 이 카드 {label}{Josa.IGa(label)} 한 번에 최대 +{perTrigger * events:0}까지 커짐");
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

    private static string Fill(string text, CardEntry entry, Dictionary<string, double> attrs) =>
        Placeholder().Replace(text, m =>
        {
            var key = m.Groups[1].Value;          // ability.0 / aura.2
            var suffix = m.Groups[2].Value;       // "" / targets / mod
            if (!entry.Effects.TryGetValue(key, out var effect))
                return "?";
            if (suffix == "targets")
                return effect.TargetsAttribute is not null && attrs.TryGetValue(effect.TargetsAttribute, out var t) ? $"{t:0}" : "1";
            var mod = effect.ModFixed ?? (effect.ModAttribute is not null && attrs.TryGetValue(effect.ModAttribute, out var mv) ? mv : null);
            if (suffix == "mod")
                return mod is { } m1 ? $"{m1:0.##}" : "?";
            var value = Value(effect, attrs);
            if (value is null)
                return effect.PerCount && mod is { } m2 ? $"{m2:0.##}×개수" : "?";
            return effect.IsTime ? $"{value / 1000.0:0.#}" : $"{value:0.##}";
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
        "Poison" => "독",
        "Burn" => "화상",
        "Freeze" => "빙결",
        "Slow" => "감속",
        "Haste" => "가속",
        "Charge" => "충전",
        "Shield" => "보호막",
        "Heal" => "회복",
        "Regen" => "재생",
        _ => kind,
    };

    private static string AttributeLabel(string attribute) => attribute switch
    {
        "DamageAmount" => "피해",
        "PoisonApplyAmount" => "독",
        "BurnApplyAmount" => "화상",
        "ShieldApplyAmount" => "보호막",
        "HealAmount" => "회복",
        "RegenApplyAmount" => "재생",
        "CritChance" => "치명타 확률",
        _ => attribute,
    };

    [GeneratedRegex(@"\{((?:ability|aura)\.[A-Za-z0-9]+)(?:\.(targets|mod))?\}")]
    private static partial Regex Placeholder();
}
