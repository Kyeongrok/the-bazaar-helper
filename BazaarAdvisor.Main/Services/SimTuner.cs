using System.Text.Json;
using BazaarAdvisor.Main.Models;

namespace BazaarAdvisor.Main.Services;

/// <summary>
/// 실제 전투 기록(battles.jsonl)으로 시뮬 배율(<see cref="SimTuning"/>)을 스스로 맞춘다.
/// 기록마다 양쪽 보드를 실제 전투 시간만큼 돌려 카드별 사용 횟수를 실제와 비교하고(오차 합),
/// 배율을 하나씩 바꿔 가며 오차가 가장 작은 값을 고른다. 결과는 tuning.json 에 남겨 다음 실행에도 쓴다.
/// </summary>
public sealed class SimTuner
{
    private static readonly JsonSerializerOptions Options = new() { PropertyNameCaseInsensitive = true };

    private readonly ICardDatabase _db;
    private readonly string _battlesPath;

    public SimTuner(ICardDatabase db, string? battlesPath = null)
    {
        _db = db;
        _battlesPath = battlesPath ?? Path.Combine(GamePaths.AdvisorData, "battles.jsonl");
    }

    public static string TuningPath => Path.Combine(GamePaths.AdvisorData, "tuning.json");

    /// <summary>저장된 배율을 읽어 적용한다(없거나 깨졌으면 기본값 그대로).</summary>
    public static void LoadSaved()
    {
        try
        {
            if (!File.Exists(TuningPath))
                return;
            var saved = JsonSerializer.Deserialize<TuningResult>(File.ReadAllText(TuningPath), Options);
            if (saved?.Values is { } v)
                SimTuning.Apply(v);
        }
        catch (Exception)
        {
            // 망가진 파일은 무시하고 기본값으로.
        }
    }

    /// <summary>배율 후보를 차례로 바꿔 보며(좌표 하강 두 바퀴) 오차가 가장 작은 값을 고르고 저장 · 적용한다.</summary>
    public TuningResult? Tune(CancellationToken cancel = default)
    {
        var fights = LoadFights();
        if (fights.Count == 0)
            return null;
        var best = SimTuning.Snapshot();
        var before = Score(fights, best);
        var bestScore = before;
        var space = new (string Name, double[] Candidates)[]
        {
            (nameof(SimTuningValues.IncomingSlow), new[] { 0.25, 0.375, 0.5, 0.625, 0.75, 1.0 }),
            (nameof(SimTuningValues.IncomingFreeze), new[] { 0.25, 0.375, 0.5, 0.625, 0.75, 1.0 }),
            (nameof(SimTuningValues.OpponentItems), new[] { 4.0, 5, 6, 7, 8 }),
        };
        for (var round = 0; round < 2; round++)
        {
            var improved = false;
            foreach (var (name, candidates) in space)
            {
                foreach (var value in candidates)
                {
                    cancel.ThrowIfCancellationRequested();
                    var trial = best.With(name, value);
                    if (trial == best)
                        continue;
                    var score = Score(fights, trial);
                    if (score < bestScore)
                    {
                        bestScore = score;
                        best = trial;
                        improved = true;
                    }
                }
            }
            if (!improved)
                break;
        }
        var result = new TuningResult
        {
            Values = best,
            ErrorBefore = before,
            ErrorAfter = bestScore,
            Fights = fights.Count,
            Time = DateTimeOffset.Now,
        };
        SimTuning.Apply(best);
        try
        {
            Directory.CreateDirectory(GamePaths.AdvisorData);
            File.WriteAllText(TuningPath, JsonSerializer.Serialize(result, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch (IOException)
        {
        }
        return result;
    }

    /// <summary>주어진 배율로 기록 전체의 카드별 사용 횟수 오차 합(내 쪽 + 상대 쪽).</summary>
    public int Score(IReadOnlyList<Fight> fights, SimTuningValues values)
    {
        using var scope = SimTuning.Override(values);
        var simulator = new BattleSimulator(_db);
        var error = 0;
        foreach (var f in fights)
        {
            var previousDay = BattleSimulator.AmbientDay;
            BattleSimulator.AmbientDay = f.Day;
            try
            {
                simulator.Calibrate(f.MyBoard, f.MySkills, f.Me);
                simulator.Calibrate(f.TheirBoard, f.TheirSkills, f.Them);
                var theirCards = f.TheirBoard.Concat(f.TheirSkills).ToList();
                var myCards = f.MyBoard.Concat(f.MySkills).ToList();
                var m0 = simulator.Run(f.MyBoard, f.MySkills, f.Seconds, player: f.Me, opponent: f.Them, enemyCards: theirCards);
                var t0 = simulator.Run(f.TheirBoard, f.TheirSkills, f.Seconds, player: f.Them, opponent: f.Me, enemyCards: myCards);
                var m = simulator.Run(f.MyBoard, f.MySkills, f.Seconds, player: f.Me, opponent: f.Them,
                    incoming: t0.ControlEvents, enemyUses: t0.UseTimes, enemyFastest: t0.UseFastest, enemyUseTags: t0.UseTags, enemyHastes: t0.HasteTimes, enemyCards: theirCards);
                var t = simulator.Run(f.TheirBoard, f.TheirSkills, f.Seconds, player: f.Them, opponent: f.Me,
                    incoming: m0.ControlEvents, enemyUses: m0.UseTimes, enemyFastest: m0.UseFastest, enemyUseTags: m0.UseTags, enemyHastes: m0.HasteTimes, enemyCards: myCards);
                foreach (var (result, actual) in new[] { (m, f.MyUses), (t, f.TheirUses) })
                    foreach (var (name, casts) in result.CastsByCard)
                        if (actual.TryGetValue(name, out var uses))
                            error += Math.Abs(uses - casts);
            }
            finally
            {
                BattleSimulator.AmbientDay = previousDay;
            }
        }
        return error;
    }

    public sealed record Fight(int Day, double Seconds,
        List<CardInfo> MyBoard, List<CardInfo> MySkills, Dictionary<string, int> Me, Dictionary<string, int> MyUses,
        List<CardInfo> TheirBoard, List<CardInfo> TheirSkills, Dictionary<string, int> Them, Dictionary<string, int> TheirUses);

    public List<Fight> LoadFights()
    {
        var fights = new List<Fight>();
        if (!File.Exists(_battlesPath))
            return fights;
        string[] lines;
        try
        {
            using var stream = new FileStream(_battlesPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            using var reader = new StreamReader(stream);
            lines = reader.ReadToEnd().Split('\n', StringSplitOptions.RemoveEmptyEntries);
        }
        catch (IOException)
        {
            return fights;
        }
        foreach (var line in lines)
        {
            try
            {
                using var doc = JsonDocument.Parse(line);
                var j = doc.RootElement;
                if (RecommendationEngine.WrongOpponent(j) || !j.TryGetProperty("opponent", out var o) || o.ValueKind != JsonValueKind.Object ||
                    !j.TryGetProperty("actual", out var a) || a.ValueKind != JsonValueKind.Object ||
                    !j.TryGetProperty("day", out var d) || d.ValueKind != JsonValueKind.Number ||
                    !a.TryGetProperty("seconds", out var s) || s.ValueKind != JsonValueKind.Number ||
                    !a.TryGetProperty("cards", out var cards) || cards.ValueKind != JsonValueKind.Array)
                    continue;
                var theirBoard = Cards(o, "board", "Item");
                if (theirBoard.Count == 0)
                    continue;
                var npc = j.TryGetProperty("kind", out var k) && k.ValueKind == JsonValueKind.String && k.GetString() == "npc";
                var me = new Dictionary<string, int> { ["HealthMax"] = Int(j, "healthMax") };
                var them = new Dictionary<string, int> { ["HealthMax"] = Int(o, "healthMax"), ["RageMax"] = npc ? 50 : 75 };
                // 기록에 상대 속성(분노 최대치 …)이 있으면 그것을 쓴다(몬스터마다 다름).
                if (o.TryGetProperty("attributes", out var oa) && oa.ValueKind == JsonValueKind.Object)
                    foreach (var p in oa.EnumerateObject())
                        if (p.Name is "RageMax" or "EnragedDurationMax" or "HealthRegen" && p.Value.ValueKind == JsonValueKind.Number && p.Value.GetInt32() > 0)
                            them[p.Name] = p.Value.GetInt32();
                var myUses = new Dictionary<string, int>();
                var theirUses = new Dictionary<string, int>();
                foreach (var c in cards.EnumerateArray())
                {
                    if (c.TryGetProperty("name", out var n) && n.GetString() is { } name &&
                        c.TryGetProperty("mine", out var mine) && c.TryGetProperty("uses", out var u) && u.ValueKind == JsonValueKind.Number)
                    {
                        var map = mine.ValueKind == JsonValueKind.True ? myUses : theirUses;
                        map[name] = map.GetValueOrDefault(name) + u.GetInt32();
                    }
                }
                fights.Add(new Fight(d.GetInt32(), s.GetDouble(),
                    Cards(j, "board", "Item"), Cards(j, "skills", "Skill"), me, myUses,
                    theirBoard, Cards(o, "skills", "Skill"), them, theirUses));
            }
            catch (JsonException)
            {
            }
        }
        return fights;
    }

    private static int Int(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetInt32() : 0;

    private static List<CardInfo> Cards(JsonElement parent, string name, string type) =>
        parent.TryGetProperty(name, out var e) && e.ValueKind == JsonValueKind.Array
            ? (JsonSerializer.Deserialize<List<CardInfo>>(e.GetRawText(), Options) ?? new())
                .Select(c => { c.Type ??= type; return c; }).OrderBy(c => c.Socket ?? 99).ToList()
            : new();
}

/// <summary>한 번의 맞춤 결과(tuning.json).</summary>
public sealed class TuningResult
{
    public SimTuningValues? Values { get; set; }
    public int ErrorBefore { get; set; }
    public int ErrorAfter { get; set; }
    public int Fights { get; set; }
    public DateTimeOffset Time { get; set; }
}
