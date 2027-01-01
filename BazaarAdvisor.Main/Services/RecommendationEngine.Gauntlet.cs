using System.Text.Json;
using BazaarAdvisor.Main.Models;

namespace BazaarAdvisor.Main.Services;

/// <summary>
/// 아이템을 바꾸는 배치 추천의 확인: 과거 전투 기록(battles.jsonl)의 비슷한 날짜 상대 보드와 실제로 붙여 본다(양쪽 시뮬, 승패 예측 299/326).
/// 전투력 점수(피해 + 버티기 × 0.5 …)만 보면 버티기를 크게 깎고 피해를 늘리는 교체가 "+57"로 나오는데, 실제 상대들과 붙이면
/// 지금 아이템 그대로(70승)가 추천(68승)보다 나았다(사용자 "뭐 어쩌라는겨 자꾸 바꾸래").
/// </summary>
public sealed partial class RecommendationEngine
{
    private const int GauntletDayWindow = 1;
    private const int GauntletMax = 40;
    private const int GauntletMin = 8;

    /// <summary>승률: 같은 날 상대가 이만큼 있으면 그날 상대만, 모자라면 앞뒤 하루까지.</summary>
    private const int SameDayMin = 20;

    private static readonly object s_gauntletLock = new();
    private static (string Path, DateTime Stamp, List<(int Day, OpponentInfo Opponent, bool Player)> List)? s_gauntletCache;

    /// <summary>테스트 · 다른 기록 파일용. null 이면 %LocalAppData%\BazaarAdvisor\battles.jsonl.</summary>
    internal static string? GauntletPath { get; set; }

    private static readonly JsonSerializerOptions s_gauntletJson = new() { PropertyNameCaseInsensitive = true };

    /// <summary>
    /// 대인전인데 상대 영웅이 "Common"(몬스터)인 기록: 12-19 에 직전 몬스터 보드가 상대로 잘못 붙은 11판(그 뒤로는 없음).
    /// 보드와 승패가 서로 다른 전투의 것이라 과거 상대 · 자동 맞춤에 쓰면 안 된다(예측 적중 11판 중 2판).
    /// </summary>
    internal static bool WrongOpponent(JsonElement battle) =>
        battle.TryGetProperty("kind", out var kind) && kind.ValueKind == JsonValueKind.String && kind.GetString() == "pvp" &&
        battle.TryGetProperty("opponent", out var o) && o.ValueKind == JsonValueKind.Object &&
        o.TryGetProperty("hero", out var hero) && hero.ValueKind == JsonValueKind.String && hero.GetString() == "Common";

    /// <summary>몬스터 이름 → 가장 최근 전투에서 본 최대 체력.</summary>
    internal static Dictionary<string, int> RealMonsterHealth(IEnumerable<(int Day, OpponentInfo Opponent, bool Player)> fights)
    {
        var known = new Dictionary<string, int>();
        foreach (var (_, o, player) in fights)
            if (!player && o.Name is { Length: > 0 } name && o.HealthMax > 0)
                known[name] = o.HealthMax;
        return known;
    }

    internal static List<(int Day, OpponentInfo Opponent, bool Player)> GauntletOpponents(BattleSimulator simulator)
    {
        var path = GauntletPath ?? Path.Combine(GamePaths.AdvisorData, "battles.jsonl");
        try
        {
            if (!File.Exists(path))
                return new();
            var stamp = File.GetLastWriteTimeUtc(path);
            lock (s_gauntletLock)
            {
                if (s_gauntletCache is { } c && c.Path == path && c.Stamp == stamp)
                    return c.List;
                var list = new List<(int, OpponentInfo, bool)>();
                using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                using var reader = new StreamReader(stream);
                while (reader.ReadLine() is { } line)
                {
                    if (string.IsNullOrWhiteSpace(line))
                        continue;
                    try
                    {
                        using var doc = JsonDocument.Parse(line);
                        var j = doc.RootElement;
                        if (!j.TryGetProperty("opponent", out var o) || o.ValueKind != JsonValueKind.Object
                            || !o.TryGetProperty("board", out var ob) || ob.ValueKind != JsonValueKind.Array || WrongOpponent(j))
                            continue;
                        var day = j.TryGetProperty("day", out var dy) && dy.ValueKind == JsonValueKind.Number ? dy.GetInt32() : 0;
                        var hp = o.TryGetProperty("healthMax", out var oh) && oh.ValueKind == JsonValueKind.Number ? oh.GetInt32() : 0;
                        if (day <= 0 || hp <= 0)
                            continue;
                        List<CardInfo> Cards(JsonElement e, string type) => e.ValueKind == JsonValueKind.Array
                            ? JsonSerializer.Deserialize<List<CardInfo>>(e.GetRawText(), s_gauntletJson)!.Select(x => { x.Type ??= type; return x; }).OrderBy(x => x.Socket ?? 99).ToList()
                            : new();
                        // 체력만 넣던 때 상대의 체력 재생(9일차 뒤 평균 초당 25~48) · 골드가 빠져 과거 상대가 실제보다 약했다.
                        var stats = o.TryGetProperty("attributes", out var oa) && oa.ValueKind == JsonValueKind.Object
                            ? JsonSerializer.Deserialize<Dictionary<string, int>>(oa.GetRawText(), s_gauntletJson)! : new();
                        stats["HealthMax"] = hp;
                        stats["Health"] = hp;
                        var opp = new OpponentInfo
                        {
                            Name = o.TryGetProperty("name", out var on) ? on.GetString() : "?",
                            Board = Cards(ob, "Item"),
                            Skills = o.TryGetProperty("skills", out var osk) ? Cards(osk, "Skill") : new(),
                            Attributes = stats,
                        };
                        if (opp.Board.Count(x => x.IsItem) == 0)
                            continue;
                        // 상대 카드의 런 중 강화를 한 번만 맞춰 둔다(나중엔 calibrate 없이 여러 보드와 붙인다).
                        simulator.Calibrate(opp.Board.Where(x => x.IsItem).ToList(), opp.Skills, opp.Attributes);
                        list.Add((day, opp, j.TryGetProperty("kind", out var kd) && kd.GetString() == "pvp"));
                    }
                    catch (JsonException)
                    {
                    }
                }
                s_gauntletCache = (path, stamp, list);
                FightForecast.MonsterHealth = RealMonsterHealth(list);
                return list;
            }
        }
        catch (IOException)
        {
            return new();
        }
    }

    /// <summary>
    /// 이 보드(자리 순서대로)로 비슷한 날짜의 과거 상대들과 붙여 이긴 수. 상대가 너무 적으면 null(판단하지 않음).
    /// </summary>
    internal static (int Wins, int Count)? GauntletWins(BattleSimulator simulator, GameSnapshot snapshot, IReadOnlyList<CardInfo> board, string? label = null) =>
        Gauntlet(simulator, snapshot, board, snapshot.Skills, label) is { } fights ? (fights.Count(f => f?.Win == true), fights.Length) : null;

    /// <summary>
    /// 아이템을 넣고 빼는 배치를 받아들일지: 비슷한 날 과거 상대들과 붙인 이길 확률 평균이 2%p 넘게 오르거나, 1%p 넘게 오르면서 전투력도 5% 넘게 오를 때.
    /// 예전엔 이긴 판 수를 셌다(차이 ≥ 1.5 × √갈린 판). 상대를 반으로 나눠 반으로 정하고 나머지 반으로 채점하면(상점 291장면 · 748장, 12-24)
    /// 받아들이는 수는 비슷한데 승수 이득이 610 → 923, 손해 보는 비율이 9% → 5%.
    /// </summary>
    internal static bool WorthSwapping(double chanceGain, double powerRatio) => chanceGain >= 0.02 || chanceGain >= 0.01 && powerRatio > 1.05;

    /// <summary>같은 상대들에게 plan · keep 이 이길 확률의 평균. 상대가 너무 적으면 null.</summary>
    internal static (double Plan, double Keep, int Count)? GauntletCompare(BattleSimulator simulator, GameSnapshot snapshot, IReadOnlyList<CardInfo> plan, IReadOnlyList<CardInfo> keep)
    {
        if (Gauntlet(simulator, snapshot, plan, snapshot.Skills, Lang.T("바꾼 아이템"), playersOnly: true) is not { } a || Gauntlet(simulator, snapshot, keep, snapshot.Skills, Lang.T("지금 아이템"), playersOnly: true) is not { } b)
            return null;
        return (a.Average(f => f?.WinChance ?? 0.5), b.Average(f => f?.WinChance ?? 0.5), a.Length);
    }

    /// <summary>
    /// 붙여 볼 과거 상대(최근 40명까지). 승률(플레이어만)은 같은 날 상대를 우선한다(사용자가 고름). 과거 PvP 188판으로 견주면
    /// 앞뒤 하루를 늘 섞는 것과 맞는 정도가 같다(오차 0.202 대 0.200) — 10승 식(TenWinOdds)은 그대로 써도 된다.
    /// </summary>
    internal static List<OpponentInfo> PickOpponents(IReadOnlyList<(int Day, OpponentInfo Opponent, bool Player)> all, int day, bool playersOnly)
    {
        var near = all.Where(o => Math.Abs(o.Day - day) <= GauntletDayWindow && (o.Player || !playersOnly)).ToList();
        if (playersOnly && near.Count(o => o.Day == day) >= SameDayMin)
            near.RemoveAll(o => o.Day != day);
        return near.Select(o => o.Opponent).Reverse().Take(GauntletMax).ToList();
    }

    /// <summary>비슷한 날짜의 과거 상대마다 붙여 본 예측. 상대가 너무 적으면 null.</summary>
    private static BattleSimulator.Fought?[]? Gauntlet(BattleSimulator simulator, GameSnapshot snapshot, IReadOnlyList<CardInfo> board, IReadOnlyList<CardInfo> skills, string? label, bool playersOnly = false, int most = GauntletMax)
    {
        if (snapshot.Day <= 0 || board.Count == 0)
            return null;
        var opponents = PickOpponents(GauntletOpponents(simulator), snapshot.Day, playersOnly);
        if (opponents.Count < GauntletMin)
            return null;
        if (opponents.Count > most)
            opponents = opponents.Take(most).ToList();
        var cards = board.Select((c, i) => AtSocket(c, i)).ToList();
        var probe = new GameSnapshot
        {
            Day = snapshot.Day,
            State = "PVPCombat",
            Board = cards,
            Skills = skills.ToList(),
            Attributes = new Dictionary<string, int>(snapshot.Attributes),
        };
        if (probe.HealthMax > 0)
            probe.Attributes["Health"] = probe.HealthMax;
        // "계산 중" 상세: 몇 번째 상대까지 붙였는지(사용자 "뭐 계산중인지 · 어떤 항목인지").
        var fought = 0;
        var setup = simulator.SetupKey(probe);
        var names = string.Join(" · ", board.Select(c => c.DisplayName ?? "?"));
        AnalysisTimer.Note(Lang.F($"{label ?? Lang.T("보드")} ({names}) · 상대 0/{opponents.Count}명"));
        return BattleSimulator.Map(opponents.Select((o, i) => (Opponent: o, Luck: i % BattleSimulator.LuckCount)).ToList(), x =>
        {
            // 상대마다 다른 운: 40명을 평균하면 네 운이 고르게 섞이고, 보드끼리 비교할 땐 같은 상대에 같은 운이라 공평하다.
            var luck = BattleSimulator.Luck;
            BattleSimulator.Fought? win;
            try
            {
                BattleSimulator.Luck = x.Luck;
                // 같은 보드를 12명 · 40명 · "지금 승률"로 거듭 붙이던 것: 한 번 붙인 상대는 다시 돌리지 않는다.
                win = simulator.FoughtOr(setup, probe, x.Opponent, x.Luck,
                    () => FightForecast.Predict(simulator, probe, x.Opponent, calibrate: false, winOnly: true, oddsOnly: true));
            }
            finally
            {
                BattleSimulator.Luck = luck;
            }
            AnalysisTimer.Note(Lang.F($"{label ?? Lang.T("보드")} ({names}) · 상대 {Interlocked.Increment(ref fought)}/{opponents.Count}명"));
            return win;
        });
    }

    /// <summary>자리 i 의 복사본(런 중 강화 LiveBonus 는 그대로). 보관함 카드의 socket 은 보관함 칸이라 다시 매긴다.</summary>
    private static CardInfo AtSocket(CardInfo card, int index)
    {
        var copy = JsonSerializer.Deserialize<CardInfo>(JsonSerializer.Serialize(card), s_gauntletJson)!;
        copy.Type ??= card.Type;
        copy.LiveBonus = card.LiveBonus;
        copy.Socket = index;
        return copy;
    }
}
