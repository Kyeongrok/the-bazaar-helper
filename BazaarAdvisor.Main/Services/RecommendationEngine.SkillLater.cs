using System.Text.Json;
using BazaarAdvisor.Main.Models;

namespace BazaarAdvisor.Main.Services;

/// <summary>
/// 스킬은 런 끝까지 남는데 지금 보드로만 채점해, 물약이 한 장뿐인 4일차의 포수("최대 탄약 +")가 0.3점이었다
/// (사용자 "탄약수 늘려주는거 잡지 … 뒤에 물약빌드 가려면 저거 집어야돼").
/// 지난 판에서 며칠 뒤에 실제로 갖고 있던 보드에 그 스킬을 더해 보고 얼마나 세지는지로 나중 몫을 매긴다.
/// 지금 가진 카드 · 목표 빌드 카드가 많이 들어 있는 보드를 먼저, 크게 친다.
/// </summary>
public sealed partial class RecommendationEngine
{
    private const int LaterFrom = 2, LaterTo = 5, LaterBoards = 24, LaterMin = 8;

    private sealed record PastBoard(DateTime Time, int Day, List<CardInfo> Board, List<CardInfo> Skills, Dictionary<string, int> Attributes)
    {
        public double? Power { get; set; }
    }

    private static readonly object s_pastLock = new();
    private static (string Path, string? Hero, long Length, List<PastBoard> List)? s_pastBoards;

    private HashSet<string>? _planNames;

    /// <summary>목표 빌드가 될 가능성(0~1). 낮으면 닮지 않은 보드도 절반은 친다.</summary>
    private double _planChance;

    /// <summary>
    /// 닮은 정도에 빌드가 정해진 만큼만 기댄다: 19판 3일차, 30%짜리 자가 독만 보고 사격수가 0.7점이었다
    /// (사용자 "사격수 들어오면 웬만하면 집는게 좋은데"). 5~9일차 보드 64개에 넣어 보면 스킬 45개 중 10위(+2.8%)다.
    /// </summary>
    internal static double LaterWeight(double fit, double planChance) =>
        Math.Clamp(planChance, 0, 1) * fit + (1 - Math.Clamp(planChance, 0, 1)) * Math.Max(fit, 0.5);

    /// <summary>사용자가 웬만하면 집으라고 한 스킬의 덧점(사격수). 남은 날이 적거나 이미 있으면 없음.</summary>
    internal static double WantedSkillBonus(CardInfo skill, int day, IEnumerable<CardInfo> owned) =>
        day <= 8 && (skill.InternalName ?? skill.Name) == "Gunner" && !owned.Any(k => k.TemplateId is not null && k.TemplateId == skill.TemplateId) ? 1.5 : 0;
    private Func<string, string>? _planKey;

    /// <summary>빌드가 거의 정해졌을 때(가능성 60% 이상, 6일차부터) 그 빌드의 카드인지. 아직이면 null.</summary>
    private Func<CardInfo, bool>? _planCard;

    /// <summary>스킬을 얻은 뒤의 스킬 목록: 같은 스킬 · 같은 등급이면 합쳐져 한 등급 오른다(발화점 독소 실버 + 실버 → 골드). 예전엔 두 장으로 쳤다.</summary>
    internal static List<CardInfo> WithSkill(IEnumerable<CardInfo> skills, CardInfo card)
    {
        var list = skills.ToList();
        var at = card.TemplateId is null ? -1 : list.FindIndex(k => k.TemplateId == card.TemplateId && k.Tier == card.Tier);
        var tier = Array.IndexOf(CardEntry.TierOrder, card.Tier ?? "");
        if (at < 0 || tier < 0 || tier + 1 >= CardEntry.TierOrder.Length || CardEntry.TierOrder[tier + 1] == "Legendary")
            return list.Append(card).ToList();
        list[at] = new CardInfo
        {
            Id = card.Id, TemplateId = card.TemplateId, Name = card.Name, InternalName = card.InternalName, Type = card.Type,
            Size = card.Size, Tags = card.Tags, Tier = CardEntry.TierOrder[tier + 1],
        };
        return list;
    }

    /// <summary>며칠 뒤 보드에서 이 스킬이 올려 주는 전투력 비율(가중 평균)과 쓰인 보드의 몫. 기록이 적으면 null.</summary>
    private (double Share, double Used, int Count, int From, int To)? SkillLater(GameSnapshot snapshot, CardInfo skill)
    {
        if (_simulator is null || snapshot.Skills.Any(k => k.TemplateId is not null && k.TemplateId == skill.TemplateId))
            return null;
        var (from, to) = (snapshot.Day + LaterFrom, snapshot.Day + LaterTo);
        // 내 보드와 얼마나 닮았는지(0~1). 안 닮은 보드에서 좋았던 스킬은 그만큼 덜 친다(무기를 쓰던 판에서 좋던 "아이템 피해 +"를 물약 빌드에 추천하지 않게).
        double Fit(PastBoard b)
        {
            if (_planNames is null || _planKey is null)
                return 0;
            var names = b.Board.Select(c => _planKey(c.DisplayName)).Distinct().ToList();
            return (double)names.Count(_planNames.Contains) / names.Count;
        }
        var picked = MyPastBoards(_simulator, snapshot.Hero).Where(b => b.Day >= from && b.Day <= to)
            .Select(b => (Board: b, Weight: LaterWeight(Fit(b), _planChance))).OrderByDescending(x => x.Weight).ThenByDescending(x => x.Board.Time).Take(LaterBoards).Where(x => x.Weight > 0).ToList();
        if (picked.Count < LaterMin)
            return null;
        var (day, player) = (BattleSimulator.AmbientDay, BattleSimulator.AmbientPlayer);
        try
        {
            double sum = 0, used = 0, total = 0;
            foreach (var (b, weight) in picked)
            {
                BattleSimulator.AmbientDay = b.Day;
                BattleSimulator.AmbientPlayer = b.Attributes;
                var power = b.Power ??= _simulator.Run(b.Board, b.Skills).Power;
                total += weight;
                if (power <= 0 || b.Skills.Any(k => k.TemplateId == skill.TemplateId))
                    continue;
                // 자기 증폭 하나가 평균을 끌고 가지 않게 50% 까지만.
                var share = Math.Clamp(_simulator.Run(b.Board, b.Skills.Append(skill)).Power / power - 1, 0, 0.5);
                sum += weight * weight * share;
                used += share > 0.005 ? weight : 0;
            }
            return (sum / total, used / total, picked.Count, from, to);
        }
        finally
        {
            BattleSimulator.AmbientDay = day;
            BattleSimulator.AmbientPlayer = player;
        }
    }

    /// <summary>같은 영웅으로 플레이어와 싸운 내 보드들(앱이 켜져 있는 동안 기록이 2MB 넘게 늘 때만 다시 읽는다 — 13MB 를 싸울 때마다 읽지 않게).</summary>
    private static List<PastBoard> MyPastBoards(BattleSimulator simulator, string? hero)
    {
        var path = GauntletPath ?? Path.Combine(GamePaths.AdvisorData, "battles.jsonl");
        lock (s_pastLock)
        {
            var list = new List<PastBoard>();
            try
            {
                var length = File.Exists(path) ? new FileInfo(path).Length : 0;
                if (s_pastBoards is { } c && c.Path == path && c.Hero == hero && Math.Abs(length - c.Length) < 2_000_000)
                    return c.List;
                if (length > 0)
                {
                    using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                    using var reader = new StreamReader(stream);
                    while (reader.ReadLine() is { } line)
                        try
                        {
                            using var doc = JsonDocument.Parse(line);
                            var j = doc.RootElement;
                            if (!j.TryGetProperty("kind", out var kind) || kind.GetString() != "pvp" || !j.TryGetProperty("hero", out var h) || h.GetString() != hero ||
                                !j.TryGetProperty("board", out var bd) || bd.ValueKind != JsonValueKind.Array)
                                continue;
                            List<CardInfo> Cards(JsonElement e, string type) => JsonSerializer.Deserialize<List<CardInfo>>(e.GetRawText(), s_gauntletJson)!
                                .Select(x => { x.Type ??= type; return x; }).OrderBy(x => x.Socket ?? 99).ToList();
                            var board = Cards(bd, "Item").Where(x => x.IsItem).ToList();
                            var skills = j.TryGetProperty("skills", out var sk) && sk.ValueKind == JsonValueKind.Array ? Cards(sk, "Skill") : new();
                            var attributes = j.TryGetProperty("attributes", out var at) && at.ValueKind == JsonValueKind.Object
                                ? JsonSerializer.Deserialize<Dictionary<string, int>>(at.GetRawText())! : new();
                            if (board.Count == 0)
                                continue;
                            simulator.Calibrate(board, skills, attributes);
                            list.Add(new PastBoard(j.GetProperty("time").GetDateTimeOffset().UtcDateTime, j.GetProperty("day").GetInt32(), board, skills, attributes));
                        }
                        catch (Exception e) when (e is JsonException or FormatException or KeyNotFoundException or InvalidOperationException)
                        {
                        }
                }
                s_pastBoards = (path, hero, length, list);
            }
            catch (IOException)
            {
            }
            return list;
        }
    }
}
