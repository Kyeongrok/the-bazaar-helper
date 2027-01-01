using System.Text.Json;
using System.Text.Json.Serialization;
using BazaarAdvisor.Main.Models;

namespace BazaarAdvisor.Main.Services;

/// <summary>
/// 진 판에서 배우는 추천 가중치(사용자 "졌는데 … 그 전에 등장했던 것들 중에 추천할 때 가중치를 조정").
/// 진 전투마다 패배 회고(<see cref="LossReview"/>)로 "그때까지 선택지에 나온 카드로 그 상대를 이기는 보드"를 찾고,
/// 그 보드가 실제 보드보다 전투력이 높게 나오도록 버티기 · 묶기 가중치(<see cref="PowerWeights"/>)를 고른다.
/// 회고는 무거워 한 번 한 것은 power-cases.jsonl 에 남기고, 결과 가중치는 power-weights.json 에 둔다.
/// </summary>
public sealed class PowerTuner
{
    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNameCaseInsensitive = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    private readonly BattleSimulator _simulator;
    private readonly string _dir;

    public PowerTuner(BattleSimulator simulator, string? dir = null)
    {
        _simulator = simulator;
        _dir = dir ?? GamePaths.AdvisorData;
    }

    public static string WeightsPath => Path.Combine(GamePaths.AdvisorData, "power-weights.json");
    private string OwnWeightsPath => Path.Combine(_dir, "power-weights.json");

    /// <summary>이보다 적은 회고로는 가중치를 바꾸지 않는다.</summary>
    private const int MinCases = 6;
    private string CasesPath => Path.Combine(_dir, "power-cases.jsonl");

    public sealed class Case
    {
        public DateTime Time { get; set; }
        public int Day { get; set; }
        public bool Found { get; set; }
        public Dictionary<string, int> Attributes { get; set; } = new();
        public List<CardInfo> Skills { get; set; } = new();
        public List<CardInfo> Board { get; set; } = new();
        public List<CardInfo> Better { get; set; } = new();
    }

    public sealed class Result
    {
        public double Sustain { get; set; } = PowerWeights.DefaultSustain;
        public double Control { get; set; } = PowerWeights.DefaultControl;
        /// <summary>찾은 보드를 더 높게 친 회고 수(기본 가중치 → 맞춘 가중치) / 쓸 수 있던 회고 수.</summary>
        public int AgreeBefore { get; set; }
        public int AgreeAfter { get; set; }
        public int Cases { get; set; }
        /// <summary>실제 승패로 맞춘 전투 수와, 전투력 비로 승패를 맞힌 수(기본 가중치 → 맞춘 가중치).</summary>
        public int Battles { get; set; }
        public int BattlesCorrectBefore { get; set; }
        public int BattlesCorrectAfter { get; set; }
        public DateTimeOffset Time { get; set; }
    }

    /// <summary>저장된 가중치를 적용한다.</summary>
    public static Result? LoadSaved()
    {
        try
        {
            if (!File.Exists(WeightsPath))
                return null;
            var r = JsonSerializer.Deserialize<Result>(File.ReadAllText(WeightsPath), Json);
            if (r is null)
                return null;
            PowerWeights.Sustain = r.Sustain;
            PowerWeights.Control = r.Control;
            return r;
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>진 판 회고를 (아직 안 했으면) 하고 가중치를 맞춘다. 회고는 한 번에 최대 maxNew 판.</summary>
    public Result? Tune(int maxNew = 20, CancellationToken cancel = default)
    {
        var cases = LoadCases();
        var done = cases.Select(c => c.Time).ToHashSet();
        foreach (var loss in Losses().Where(l => !done.Contains(l.Time)).OrderByDescending(l => l.Time).Take(maxNew))
        {
            cancel.ThrowIfCancellationRequested();
            var c = ReviewCase(loss);
            if (c is null)
                continue;
            cases.Add(c);
            try
            {
                File.AppendAllText(CasesPath, JsonSerializer.Serialize(c, Json) + Environment.NewLine);
            }
            catch (IOException)
            {
            }
        }
        // 모든 전투(이긴 것 · 진 것)의 실제 승패도 같이(사용자 "이런 것도 피드백하고 모델을 점점 정교하게").
        var battles = BattleParts(maxNew: 60, cancel);
        PowerCurve.Update(battles);
        return Fit(cases.Where(c => c.Found && c.Better.Count > 0 && c.Board.Count > 0).ToList(), battles);
    }

    /// <summary>전투 하나의 양쪽 전투력 조각(할인 피해 · 버티기 · 묶기, 가중치 곱하기 전)과 실제 승패.</summary>
    public sealed class Parts
    {
        public DateTime Time { get; set; }
        public int Day { get; set; }
        public bool Win { get; set; }
        public double[] Mine { get; set; } = new double[3];
        public double[] Theirs { get; set; } = new double[3];
    }

    private string PartsPath => Path.Combine(_dir, "power-parts.jsonl");

    /// <summary>
    /// 모든 전투(이긴 것 · 진 것)의 양쪽 조각을 계산해 둔다(한 번 한 것은 power-parts.jsonl 에서 읽음). 최대 maxNew 판 새로.
    /// </summary>
    public List<Parts> BattleParts(int maxNew = int.MaxValue, CancellationToken cancel = default)
    {
        var list = new List<Parts>();
        try
        {
            if (File.Exists(PartsPath))
                foreach (var line in File.ReadLines(PartsPath))
                    try
                    {
                        if (JsonSerializer.Deserialize<Parts>(line, Json) is { } p)
                            list.Add(p);
                    }
                    catch (JsonException)
                    {
                    }
        }
        catch (IOException)
        {
        }
        var done = list.Select(p => p.Time).ToHashSet();
        var previousDay = BattleSimulator.AmbientDay;
        var previousPlayer = BattleSimulator.AmbientPlayer;
        try
        {
            foreach (var b in Battles(lossesOnly: false).Where(b => !done.Contains(b.Time)).OrderByDescending(b => b.Time).Take(maxNew))
            {
                cancel.ThrowIfCancellationRequested();
                try
                {
                    BattleSimulator.AmbientDay = b.Day;
                    var myBoard = b.Start.Board.OrderBy(c => c.Socket ?? 99).ToList();
                    var theirBoard = b.Opponent.Board.Where(c => c.IsItem || c.Type is null).OrderBy(c => c.Socket ?? 99).ToList();
                    BattleSimulator.AmbientPlayer = b.Start.Attributes;
                    _simulator.Calibrate(myBoard, b.Start.Skills, b.Start.Attributes);
                    var m = _simulator.Run(myBoard, b.Start.Skills);
                    BattleSimulator.AmbientPlayer = b.Opponent.Attributes;
                    _simulator.Calibrate(theirBoard, b.Opponent.Skills, b.Opponent.Attributes);
                    var t = _simulator.Run(theirBoard, b.Opponent.Skills);
                    if (m.DamageBySecond.Count < 2 || t.DamageBySecond.Count < 2)
                        continue;
                    var p = new Parts
                    {
                        Time = b.Time, Day = b.Day, Win = b.Win,
                        Mine = new[] { m.WeightedDamage, m.SustainPart, m.ControlPart },
                        Theirs = new[] { t.WeightedDamage, t.SustainPart, t.ControlPart },
                    };
                    list.Add(p);
                    try
                    {
                        File.AppendAllText(PartsPath, JsonSerializer.Serialize(p, Json) + Environment.NewLine);
                    }
                    catch (IOException)
                    {
                    }
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception)
                {
                }
            }
        }
        finally
        {
            BattleSimulator.AmbientDay = previousDay;
            BattleSimulator.AmbientPlayer = previousPlayer;
        }
        return list;
    }

    /// <summary>
    /// 가중치 (버티기, 묶기)로 낸 양쪽 전투력 비(log)가 실제 승패를 얼마나 잘 맞히는지: 로지스틱 로그우도(기울기도 맞춤)와 적중 수.
    /// 승패 = 시뮬 예측이 아니라 실제 결과라 "모델을 점점 정교하게"의 바탕이 된다.
    /// </summary>
    public static (double LogLik, int Correct) OutcomeFit(IReadOnlyList<Parts> parts, double s, double k)
    {
        double Power(double[] x) => Math.Max(1, x[0] + x[1] * s + x[2] * k);
        var z = parts.Select(p => Math.Log(Power(p.Mine) / Power(p.Theirs))).ToArray();
        var best = double.NegativeInfinity;
        foreach (var a in new[] { 1.0, 2, 3, 4, 6, 8, 12 })
        {
            double ll = 0;
            for (var i = 0; i < parts.Count; i++)
            {
                var q = 1 / (1 + Math.Exp(-a * z[i]));
                ll += Math.Log(Math.Clamp(parts[i].Win ? q : 1 - q, 1e-6, 1));
            }
            best = Math.Max(best, ll);
        }
        var correct = parts.Where((p, i) => (z[i] > 0) == p.Win).Count();
        return (best, correct);
    }

    private Result? Fit(List<Case> cases, List<Parts> battles)
    {
        var useBattles = battles.Count >= 30;
        if (cases.Count < MinCases && !useBattles)
            return null;
        // 보드마다 한 번만 돌리고(가중치는 결과에서 곱하기만), 가중치 후보를 모두 따져 본다.
        var parts = new List<((double D, double S, double C) Actual, (double D, double S, double C) Better)>();
        var previousDay = BattleSimulator.AmbientDay;
        var previousPlayer = BattleSimulator.AmbientPlayer;
        try
        {
            foreach (var c in cases)
            {
                BattleSimulator.AmbientDay = c.Day;
                BattleSimulator.AmbientPlayer = c.Attributes;
                var a = _simulator.Run(c.Board, c.Skills);
                var b = _simulator.Run(c.Better, c.Skills);
                if (a.DamageBySecond.Count < 2 || b.DamageBySecond.Count < 2)
                    continue;
                parts.Add(((a.WeightedDamage, a.SustainPart, a.ControlPart), (b.WeightedDamage, b.SustainPart, b.ControlPart)));
            }
        }
        finally
        {
            BattleSimulator.AmbientDay = previousDay;
            BattleSimulator.AmbientPlayer = previousPlayer;
        }
        if (parts.Count < MinCases && !useBattles)
            return null;
        // 점수: 찾은 보드가 더 높으면 1, 아니면 차이만큼 덜(부드럽게). 같으면 기본값에 가까운 쪽.
        double Score(double s, double k) => parts.Sum(p =>
        {
            var pa = p.Actual.D + p.Actual.S * s + p.Actual.C * k;
            var pb = p.Better.D + p.Better.S * s + p.Better.C * k;
            var scale = Math.Max(100, 0.1 * Math.Abs(pa));
            return 1 / (1 + Math.Exp(-(pb - pa) / scale));
        });
        int Agree(double s, double k) => parts.Count(p =>
            p.Better.D + p.Better.S * s + p.Better.C * k > p.Actual.D + p.Actual.S * s + p.Actual.C * k);
        // 목표: 실제 전투 승패를 양쪽 전투력 비로 얼마나 잘 맞히나(로그우도, 판이 많아 주된 근거)
        //      + 진 판 회고에서 "이길 수 있던 보드"를 더 높게 친 수(한 판 = 0.5)
        //      − 기본값에서 먼 정도(적은 기록에 끌려가지 않게).
        static double Distance(double s, double k) => Math.Abs(Math.Log((s + 0.25) / 0.75)) + Math.Abs(Math.Log((k + 5) / 30.0));
        double Objective(double s, double k) =>
            (useBattles ? OutcomeFit(battles, s, k).LogLik : 0) + (parts.Count >= MinCases ? 0.5 * Agree(s, k) : 0) - 0.5 * Distance(s, k);
        var bestS = PowerWeights.DefaultSustain;
        var bestK = PowerWeights.DefaultControl;
        var bestScore = Objective(bestS, bestK);
        foreach (var s in new[] { 0.0, 0.25, 0.5, 0.75, 1.0, 1.5, 2.0 })
            foreach (var k in new[] { 0.0, 10, 25, 40, 60, 100 })
            {
                var score = Objective(s, k);
                if (score > bestScore + 1e-6)
                {
                    bestScore = score;
                    bestS = s;
                    bestK = k;
                }
            }
        var result = new Result
        {
            Sustain = bestS,
            Control = bestK,
            AgreeBefore = Agree(PowerWeights.DefaultSustain, PowerWeights.DefaultControl),
            AgreeAfter = Agree(bestS, bestK),
            Cases = parts.Count,
            Battles = battles.Count,
            BattlesCorrectBefore = useBattles ? OutcomeFit(battles, PowerWeights.DefaultSustain, PowerWeights.DefaultControl).Correct : 0,
            BattlesCorrectAfter = useBattles ? OutcomeFit(battles, bestS, bestK).Correct : 0,
            Time = DateTimeOffset.Now,
        };
        PowerWeights.Sustain = bestS;
        PowerWeights.Control = bestK;
        try
        {
            File.WriteAllText(OwnWeightsPath, JsonSerializer.Serialize(result, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch (IOException)
        {
        }
        return result;
    }

    private List<Case> LoadCases()
    {
        var list = new List<Case>();
        try
        {
            if (!File.Exists(CasesPath))
                return list;
            foreach (var line in File.ReadLines(CasesPath))
            {
                try
                {
                    if (JsonSerializer.Deserialize<Case>(line, Json) is { } c)
                        list.Add(c);
                }
                catch (JsonException)
                {
                }
            }
        }
        catch (IOException)
        {
        }
        return list;
    }

    private sealed record Loss(DateTime Time, string? Hero, int Day, GameSnapshot Start, OpponentInfo Opponent, bool Win = false);

    /// <summary>battles.jsonl 의 진 전투(상대 보드가 있는 것).</summary>
    private List<Loss> Losses() => Battles(lossesOnly: true);

    /// <summary>battles.jsonl 의 전투(상대 보드가 있는 것). lossesOnly 면 진 것만.</summary>
    private List<Loss> Battles(bool lossesOnly)
    {
        var list = new List<Loss>();
        var path = Path.Combine(_dir, "battles.jsonl");
        if (!File.Exists(path))
            return list;
        string[] lines;
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            using var reader = new StreamReader(stream);
            lines = reader.ReadToEnd().Split('\n', StringSplitOptions.RemoveEmptyEntries);
        }
        catch (IOException)
        {
            return list;
        }
        foreach (var line in lines)
        {
            try
            {
                using var doc = JsonDocument.Parse(line);
                var j = doc.RootElement;
                if (!j.TryGetProperty("win", out var w) || (lossesOnly ? w.ValueKind != JsonValueKind.False : w.ValueKind is not (JsonValueKind.True or JsonValueKind.False)) ||
                    !j.TryGetProperty("opponent", out var o) || o.ValueKind != JsonValueKind.Object || RecommendationEngine.WrongOpponent(j))
                    continue;
                List<CardInfo> Cards(JsonElement e, string p, string type) =>
                    e.TryGetProperty(p, out var a) && a.ValueKind == JsonValueKind.Array
                        ? JsonSerializer.Deserialize<List<CardInfo>>(a.GetRawText(), Json)!.Select(x => { x.Type ??= type; return x; }).ToList()
                        : new List<CardInfo>();
                Dictionary<string, int> Attrs(JsonElement e) =>
                    e.TryGetProperty("attributes", out var a) && a.ValueKind == JsonValueKind.Object
                        ? JsonSerializer.Deserialize<Dictionary<string, int>>(a.GetRawText())! : new Dictionary<string, int>();
                var attrs = Attrs(j);
                if (j.TryGetProperty("healthMax", out var hm) && hm.ValueKind == JsonValueKind.Number)
                    attrs["HealthMax"] = attrs["Health"] = hm.GetInt32();
                var day = j.GetProperty("day").GetInt32();
                var start = new GameSnapshot
                {
                    Day = day,
                    Hero = j.TryGetProperty("hero", out var h) ? h.GetString() : null,
                    State = "PVPCombat",
                    Board = Cards(j, "board", "Item"),
                    Skills = Cards(j, "skills", "Skill"),
                    Attributes = attrs,
                };
                var opp = new OpponentInfo
                {
                    Name = o.TryGetProperty("name", out var n) ? n.GetString() : null,
                    Board = Cards(o, "board", "Item"),
                    Skills = Cards(o, "skills", "Skill"),
                    Attributes = Attrs(o),
                };
                if (o.TryGetProperty("healthMax", out var oh) && oh.ValueKind == JsonValueKind.Number)
                    opp.Attributes["HealthMax"] = oh.GetInt32();
                if (start.Board.Count == 0 || opp.Board.Count == 0)
                    continue;
                list.Add(new Loss(j.GetProperty("time").GetDateTime(), start.Hero, day, start, opp, w.ValueKind == JsonValueKind.True));
            }
            catch (Exception)
            {
            }
        }
        return list;
    }

    /// <summary>그 전투 전까지 이번 런 선택지에 나온 카드(choices.jsonl, 같은 영웅, 시각 · 날짜를 거슬러 런 시작까지).</summary>
    private List<SeenCard> SeenBefore(Loss loss)
    {
        var path = Path.Combine(_dir, "choices.jsonl");
        if (!File.Exists(path))
            return new List<SeenCard>();
        var all = File.ReadLines(path).Select(l =>
        {
            try { return JsonSerializer.Deserialize<SeenCard>(l, Json); }
            catch (JsonException) { return null; }
        }).Where(s => s is not null && s.Hero == loss.Hero && s.Time <= loss.Time).Select(s => s!).ToList();
        var result = new List<SeenCard>();
        var limit = loss.Day;
        DateTime? later = null;
        for (var i = all.Count - 1; i >= 0; i--)
        {
            var s = all[i];
            if (s.Day > limit || (later is { } t && t - s.Time > TimeSpan.FromHours(12)))
                break;
            limit = s.Day;
            later = s.Time;
            result.Add(s);
        }
        return result;
    }

    private Case? ReviewCase(Loss loss)
    {
        try
        {
            var seen = SeenBefore(loss);
            var review = LossReview.Review(_simulator, loss.Start, loss.Opponent, seen);
            return new Case
            {
                Time = loss.Time,
                Day = loss.Day,
                Found = review is { Found: true },
                Attributes = loss.Start.Attributes,
                Skills = loss.Start.Skills,
                Board = review?.Board ?? new List<CardInfo>(),
                Better = review?.Better ?? new List<CardInfo>(),
            };
        }
        catch (Exception)
        {
            return null;
        }
    }
}

/// <summary>
/// 날짜별 전투력 곡선: 지난 전투 기록에서 그날 내 보드 · 상대 보드 전투력의 중앙값(혼자 돌린 시뮬, 지금 가중치).
/// 지금 보드가 같은 날의 지난 런보다 뒤처졌는지 알려 준다(사용자 "5일차까지는 좋았는데 7일차에 너무 약한데 … 이런 것도 피드백").
/// </summary>
public static class PowerCurve
{
    private static Dictionary<int, (double Mine, double Theirs, int Count)> s_days = new();

    public static void Update(IReadOnlyList<PowerTuner.Parts> parts)
    {
        double P(double[] x) => x[0] + x[1] * PowerWeights.Sustain + x[2] * PowerWeights.Control;
        static double Median(List<double> v) { v.Sort(); return v.Count == 0 ? 0 : v[v.Count / 2]; }
        s_days = parts.GroupBy(p => p.Day).Where(g => g.Count() >= 5)
            .ToDictionary(g => g.Key, g => (Median(g.Select(p => P(p.Mine)).ToList()), Median(g.Select(p => P(p.Theirs)).ToList()), g.Count()));
    }

    /// <summary>그날 지난 기록의 (내 중앙값, 상대 중앙값, 판 수). 없으면 null.</summary>
    public static (double Mine, double Theirs, int Count)? Day(int day) => s_days.TryGetValue(day, out var v) ? v : null;
}
