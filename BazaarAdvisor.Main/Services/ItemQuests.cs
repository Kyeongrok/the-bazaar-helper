using System.Text.Json;
using BazaarAdvisor.Main.Models;

namespace BazaarAdvisor.Main.Services;

/// <summary>
/// 아이템 퀘스트(예: 영혼석 "독 아이템 6개 사기 → 독 6"). 게임 데이터의 Quests 는 그룹 목록이고,
/// 그룹마다 고를 수 있는 항목(둘 중 하나를 채우면 됨)이 있다. 항목 진행은 카드 속성 Quest_N 에 쌓이고 Target 에 닿으면 보상이 붙는다.
/// </summary>
public sealed record QuestEntry(int Group, string Attribute, int Target, string Text, JsonElement Trigger, JsonElement Reward)
{
    public int Progress(CardInfo card) => card.Attributes.TryGetValue(Attribute, out var v) ? v : 0;

    public bool Done(CardInfo card) => Progress(card) >= Target;
}

public static class ItemQuests
{
    public static IReadOnlyList<QuestEntry> Of(CardEntry? entry)
    {
        var result = new List<QuestEntry>();
        if (entry?.Quests is not { ValueKind: JsonValueKind.Array } groups)
            return result;
        var g = 0;
        foreach (var group in groups.EnumerateArray())
        {
            if (group.TryGetProperty("Entries", out var entries) && entries.ValueKind == JsonValueKind.Array)
            {
                foreach (var e in entries.EnumerateArray())
                {
                    var attr = e.TryGetProperty("AttributeType", out var a) ? a.GetString() : null;
                    if (attr is null || !e.TryGetProperty("Target", out var t) || t.ValueKind != JsonValueKind.Number)
                        continue;
                    var text = "";
                    if (e.TryGetProperty("Localization", out var loc) && loc.ValueKind == JsonValueKind.Object &&
                        loc.TryGetProperty("Tooltips", out var tips) && tips.ValueKind == JsonValueKind.Array)
                        text = tips.EnumerateArray()
                            .Select(x => x.TryGetProperty("Content", out var c) && c.TryGetProperty("Text", out var tx) ? tx.GetString() : null)
                            .FirstOrDefault(x => x is not null) ?? "";
                    result.Add(new QuestEntry(g, attr, t.GetInt32(), text,
                        e.TryGetProperty("Trigger", out var trig) ? trig : default,
                        e.TryGetProperty("Reward", out var reward) ? reward : default));
                }
            }
            g++;
        }
        return result;
    }

    /// <summary>퀘스트를 끝낸 것으로 친 카드 사본(완료 시 전투력 계산용).</summary>
    public static CardInfo Completed(CardInfo card, QuestEntry quest)
    {
        var copy = JsonSerializer.Deserialize<CardInfo>(JsonSerializer.Serialize(card))!;
        copy.Attributes[quest.Attribute] = quest.Target;
        return copy;
    }
}
