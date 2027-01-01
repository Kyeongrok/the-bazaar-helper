using System.Text.Json;
using BazaarAdvisor.Main.Models;

namespace BazaarAdvisor.Main.Services;

public sealed partial class RecommendationEngine
{
    /// <summary>오늘 나올 만한 등급(지금까지 본 선택지 기록, 없으면 날짜 규칙)별 확률.</summary>
    internal static Dictionary<string, double> TierChances(int day)
    {
        var counts = new Dictionary<string, double>();
        try
        {
            var path = Path.Combine(GamePaths.AdvisorData, "choices.jsonl");
            if (File.Exists(path))
            {
                foreach (var line in File.ReadLines(path).Reverse().Take(5000))
                {
                    using var doc = JsonDocument.Parse(line);
                    var root = doc.RootElement;
                    if (!root.TryGetProperty("day", out var d) || Math.Abs(d.GetInt32() - day) > 1 ||
                        !root.TryGetProperty("card", out var c) || c.TryGetProperty("type", out var t) && t.GetString() != "Item" ||
                        !c.TryGetProperty("tier", out var tier) || tier.GetString() is not { } tierName)
                        continue;
                    counts[tierName] = counts.GetValueOrDefault(tierName) + 1;
                }
            }
        }
        catch
        {
            counts.Clear();
        }
        // 날짜 어림(초반 브론즈, 중반 실버 · 골드, 후반 다이아)에 본 기록을 더한다: 기록 10개가 어림과 같은 무게.
        var rule = RuleTierChances(day);
        var total = counts.Values.Sum();
        const double prior = 10;
        return rule.Keys.Union(counts.Keys).ToDictionary(t => t,
            t => (rule.GetValueOrDefault(t) * prior + counts.GetValueOrDefault(t)) / (prior + total));
    }

    private static Dictionary<string, double> RuleTierChances(int day)
    {
        return day switch
        {
            <= 2 => new() { ["Bronze"] = 0.8, ["Silver"] = 0.2 },
            <= 4 => new() { ["Bronze"] = 0.4, ["Silver"] = 0.5, ["Gold"] = 0.1 },
            <= 7 => new() { ["Bronze"] = 0.15, ["Silver"] = 0.45, ["Gold"] = 0.35, ["Diamond"] = 0.05 },
            _ => new() { ["Silver"] = 0.3, ["Gold"] = 0.5, ["Diamond"] = 0.2 },
        };
    }

    /// <summary>
    /// 오늘 나오면 좋은 것: 내 영웅 · 공용 아이템 중 오늘 나올 만한 등급으로, 지금 보드에 넣으면(빈칸 또는 가장 덜 쓰이는 것과 바꿔)
    /// 전투력이 가장 많이 오르는 것. 선택지 몇 개만 보면 나에게 쓸모없는 후보가 많아, 상점에서 무엇을 찾을지 보여 준다.
    /// </summary>
    private (string Key, IReadOnlyList<LikelyItem> Items)? _likelyCache;

    /// <summary>상점 한 번에 보이는 카드 수(어림).</summary>
    private const int ShopCards = 4;

    private IReadOnlyList<LikelyItem> LikelyGoodItems(GameSnapshot snapshot, int take = 8)
    {
        if (_simulator is null || snapshot.InCombat || !snapshot.InRun)
            return Array.Empty<LikelyItem>();
        try
        {
            var chances = TierChances(snapshot.Day);
            var hero = snapshot.Hero ?? "";
            var board = snapshot.Board.Where(c => c.IsItem).OrderBy(c => c.Socket ?? 99).ToList();
            var skills = snapshot.Skills.ToList();
            // 같은 날 · 같은 보드 · 같은 스킬이면 다시 안 센다(후보 수백 개라 한 번에 수 초).
            var key = $"{snapshot.Day}|{hero}|{BoardSlots}|" + string.Join(",", board.Select(c => c.TemplateId + c.Tier + c.Enchantment)) + "|" +
                      string.Join(",", skills.Select(c => c.TemplateId + c.Tier));
            if (_likelyCache is { } cached && cached.Key == key)
                return cached.Items;
            var owned = board.Concat(snapshot.Stash).Select(c => c.TemplateId).ToHashSet();
            var basePower = _simulator.Run(board, skills).Power;
            var used = board.Sum(c => Width(c.Size));
            var slots = BoardSlots;
            var weakest = board.OrderBy(c => basePower - _simulator.Run(board.Where(x => x != c), skills).Power).ToList();
            var candidates = new List<(CardEntry Entry, string Tier, double Chance)>();
            var heroPool = _simulator.Database.All.Where(e => e.Type == "Item" && (e.Heroes.Contains(hero) || e.Heroes.Contains("Common"))).ToList();
            int TierIndex(string? t) => Array.IndexOf(CardEntry.TierOrder, t ?? "Bronze");
            // 등급마다 나올 수 있는 아이템 수(그 등급 이하에서 시작하는 것): 한 장이 그 아이템일 확률 = 등급 확률 / 그 수.
            var perTier = chances.Keys.ToDictionary(t => t, t => Math.Max(1, heroPool.Count(e => TierIndex(e.StartingTier) <= TierIndex(t))));
            foreach (var e in heroPool.Where(e => !owned.Contains(e.Id)))
            {
                // 이 아이템이 오늘 나올 수 있는 등급 중 가장 흔한 것(시작 등급보다 낮게는 안 나온다).
                var start = Array.IndexOf(CardEntry.TierOrder, e.StartingTier ?? "Bronze");
                var pick = chances.Where(kv => Array.IndexOf(CardEntry.TierOrder, kv.Key) >= start && kv.Value >= 0.05)
                    .OrderByDescending(kv => kv.Value).Select(kv => (Tier: kv.Key, Chance: kv.Value)).FirstOrDefault();
                // 상점 한 번(카드 4장 어림)에 이 아이템이 한 장이라도 나올 확률.
                var perCard = chances.Where(kv => TierIndex(kv.Key) >= start).Sum(kv => kv.Value / perTier[kv.Key]);
                if (pick.Tier is not null)
                    candidates.Add((e, pick.Tier, 1 - Math.Pow(1 - perCard, ShopCards)));
            }
            // 후보가 많아 스레드마다 시뮬레이터를 따로 두고 나눠 센다(시뮬레이터는 스레드에 안전하지 않음).
            var player = BattleSimulator.AmbientPlayer;
            var day = BattleSimulator.AmbientDay;
            var stove = BattleSimulator.AmbientStove;
            var db = _simulator.Database;
            var result = new System.Collections.Concurrent.ConcurrentBag<LikelyItem>();
            Parallel.ForEach(candidates, new ParallelOptions { MaxDegreeOfParallelism = Math.Max(1, Environment.ProcessorCount - 1) },
                () => new BattleSimulator(db),
                (x, _, sim) =>
                {
                    BattleSimulator.AmbientPlayer = player;
                    BattleSimulator.AmbientDay = day;
                    BattleSimulator.AmbientStove = stove;
                    var card = new CardInfo { TemplateId = x.Entry.Id, Name = x.Entry.Name, InternalName = x.Entry.Name, Type = "Item", Tier = x.Tier, Size = x.Entry.Size };
                    var width = Width(x.Entry.Size);
                    double? gain = null;
                    if (used + width <= slots)
                        gain = sim.Run(board.Append(card), skills).Power - basePower;
                    else if (weakest.FirstOrDefault(c => used - Width(c.Size) + width <= slots) is { } victim)
                        gain = sim.Run(board.Select(c => c == victim ? card : c), skills).Power - basePower;
                    if (gain is >= 1)
                        result.Add(new LikelyItem(x.Entry.Name, x.Entry.ArtKey, x.Entry.Size ?? "Small", x.Tier, gain.Value, x.Chance));
                    return sim;
                },
                _ => { });
            // 나올 확률이 낮은 것에 너무 무게가 가지 않게 "이득 × 나올 확률"(기대 이득) 순.
            // 보여 줄 때는 나올 확률이 높은 것부터(같으면 이득 큰 것).
            var top = result.OrderByDescending(x => x.Gain * x.Chance).Take(take)
                .OrderByDescending(x => Math.Round(x.Chance, 3)).ThenByDescending(x => x.Gain).ToList();
            _likelyCache = (key, top);
            return top;
        }
        catch when (!BattleSimulator.Stopped)
        {
            return Array.Empty<LikelyItem>();
        }
    }
}
