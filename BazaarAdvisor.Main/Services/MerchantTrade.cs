using System.Text.Json;
using BazaarAdvisor.Main.Models;

namespace BazaarAdvisor.Main.Services;

/// <summary>
/// 상인마다 다른 거래 조건을 게임 데이터에서 읽는다: 비싸게 사 주는 크기(미즈워스 중형 +2G · 바쿤 소형 · 퀵셀 대형 +3G)와
/// 늘 할인하는 상인(발파크: 3G 넘으면 ×0.75, 아니면 −1G). 사용자 "어떤 npc는 매입을 비싸게 해주거나 이런거 다 고려 되어 있나".
/// </summary>
internal static class MerchantTrade
{
    /// <summary>이 상인에게 팔면 더 받는 골드(없으면 0).</summary>
    public static int SellBonus(CardEntry? merchant, CardInfo card)
    {
        if (merchant?.Auras is not { ValueKind: JsonValueKind.Object } auras)
            return 0;
        var sum = 0.0;
        foreach (var aura in auras.EnumerateObject().Select(p => p.Value))
            if (aura.TryGetProperty("Action", out var action) && Text(action, "AttributeType") == "SellPrice" && Text(action, "Operation") == "Add" &&
                Fixed(action) is { } value && action.TryGetProperty("Target", out var target) && SizeMatches(target, card.Size))
                sum += value;
        return (int)sum;
    }

    /// <summary>이 상인이 파는 값. 무작위로 한 장만 깎는 할인(조건이 붙은 것)은 넣지 않는다.</summary>
    public static int Price(CardEntry? merchant, int price)
    {
        if (price <= 0 || merchant?.Abilities is not { ValueKind: JsonValueKind.Object } abilities)
            return price;
        foreach (var ability in abilities.EnumerateObject().Select(p => p.Value))
        {
            if (!ability.TryGetProperty("Action", out var action) || Text(action, "AttributeType") != "BuyPrice" || Fixed(action) is not { } value ||
                (ability.TryGetProperty("Prerequisites", out var pre) && pre.ValueKind == JsonValueKind.Array && pre.GetArrayLength() > 0) ||
                !action.TryGetProperty("Target", out var target) || Text(target, "$type") != "TTargetCardSection" || Text(target, "TargetSection") != "SelectionSet" ||
                !PriceMatches(target, price))
                continue;
            return Text(action, "Operation") switch
            {
                "Multiply" => Math.Max(0, (int)Math.Round(price * value, MidpointRounding.AwayFromZero)),
                "Subtract" => Math.Max(0, price - (int)value),
                _ => price,
            };
        }
        return price;
    }

    private static double? Fixed(JsonElement action) =>
        action.TryGetProperty("Value", out var v) && Text(v, "$type") == "TFixedValue" && v.TryGetProperty("Value", out var n) && n.ValueKind == JsonValueKind.Number
            ? n.GetDouble() : null;

    private static bool SizeMatches(JsonElement target, string? size)
    {
        if (!target.TryGetProperty("Conditions", out var c) || c.ValueKind != JsonValueKind.Object)
            return true;
        if (Text(c, "$type") != "TCardConditionalSize" || !c.TryGetProperty("Sizes", out var sizes) || sizes.ValueKind != JsonValueKind.Array)
            return false;
        var not = c.TryGetProperty("IsNot", out var n) && n.ValueKind == JsonValueKind.True;
        return sizes.EnumerateArray().Any(s => s.GetString() == size) != not;
    }

    private static bool PriceMatches(JsonElement target, int price)
    {
        if (!target.TryGetProperty("Conditions", out var c) || c.ValueKind != JsonValueKind.Object)
            return true;
        if (Text(c, "$type") != "TCardConditionalAttribute" || Text(c, "Attribute") != "BuyPrice" ||
            !c.TryGetProperty("ComparisonValue", out var cv) || !cv.TryGetProperty("Value", out var n) || n.ValueKind != JsonValueKind.Number)
            return false;
        var limit = n.GetDouble();
        return Text(c, "ComparisonOperator") switch
        {
            "LessThanOrEqual" => price <= limit, "LessThan" => price < limit,
            "GreaterThan" => price > limit, "GreaterThanOrEqual" => price >= limit, "Equal" => price == limit, _ => false,
        };
    }

    private static string? Text(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
}
