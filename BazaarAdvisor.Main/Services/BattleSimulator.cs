using System.Text.Json;
using BazaarAdvisor.Main.Models;
// 시뮬은 카드 JSON 을 한 번만 해석해 둔 FastJson 으로 읽는다(쓰는 법은 JsonElement 와 같음).
using JsonElement = BazaarAdvisor.Main.Services.FastJson;

namespace BazaarAdvisor.Main.Services;

/// <summary>상대 아이템에 건 빙결/감속 하나: 시각(초), 빙결이면 true, 지속(초), 대상 수.</summary>
public readonly record struct ControlEvent(double Time, bool Freeze, double Seconds, int Count, bool Destroy = false, string? Sizes = null, double CooldownAdd = 0);

/// <summary>상대에게 피해가 들어간 순간 하나: 직접 피해 · 화상은 한 타씩, 독은 초마다 한 번(Poison).</summary>
public readonly record struct HitTime(double Time, bool Poison);

/// <summary>한 번의 시뮬레이션 결과(30초 동안 내 보드가 낸 양).</summary>
public sealed class BattleResult
{
    public static readonly BattleResult Empty = new();

    /// <summary>한글 이름 → 양. 시간 효과(빙결·감속·가속)는 초.</summary>
    public IReadOnlyDictionary<string, double> Totals { get; init; } = new Dictionary<string, double>();

    /// <summary>상대에게 들어간 피해 합계(직접 피해 + 독 피해 + 화상 피해).</summary>
    public double TotalDamage { get; init; }

    /// <summary>내가 버틴 양(보호막 + 회복 + 재생 회복 − 자해 독).</summary>
    public double Sustain { get; init; }

    /// <summary>상대를 묶은 시간(빙결 + 감속/2), 초.</summary>
    public double Control { get; init; }

    /// <summary>
    /// 이기는 힘을 한 숫자로: 피해 + 버틴 양 × 0.5 + 묶은 시간 × 25.
    /// 가중치는 어림이다(1초 묶으면 상대 아이템 한 개가 피해 25쯤 못 낸다고 본다).
    /// </summary>
    public double Power => WeightedDamage + SustainPart * PowerWeights.Sustain + ControlPart * PowerWeights.Control;

    /// <summary>전투력의 버티기 몫(일찍 쌓인 만큼 할인, 가중치 곱하기 전).</summary>
    public double SustainPart => CappedEarly(SustainBySecond, Sustain);

    /// <summary>
    /// 버티기는 최대 체력 상한(SustainCap)이 있다. 곡선이 상한을 넘으면 상한까지 쌓이는 부분만 시각별로 할인해 센다.
    /// 예전엔 상한 걸린 합계 × (상한 없는 곡선의 이른 비율)이라, 뒤로 갈수록 재생이 커지는 아이템(퀘스트 끝낸 생명력의 도관)을 넣으면
    /// 합계는 그대로인데 비율만 줄어 전투력이 오히려 깎였다(사용자 "퀘스트가 성공한 생명의 도관을 모르는 것 같다").
    /// </summary>
    private static double CappedEarly(IReadOnlyList<double> curve, double total)
    {
        if (curve.Count < 2 || curve[^1] <= 0)
            return total;
        if (curve[^1] <= total + 1e-9)
            return total * EarlyShare(curve);
        double sum = 0;
        for (var s = 1; s < curve.Count; s++)
            sum += Math.Max(0, Math.Min(curve[s], total) - Math.Min(curve[s - 1], total)) * StillFighting(s - 0.5);
        return sum;
    }

    /// <summary>전투력의 묶기 몫(초, 일찍 건 만큼 할인, 가중치 곱하기 전).</summary>
    public double ControlPart => Control * EarlyShare(ControlBySecond);

    /// <summary>
    /// 누적 곡선에서 일찍 쌓인 몫(피해와 같은 할인, 0~1): 버티기 · 묶기도 전투가 이미 끝났을 늦은 시각의 것은 덜 친다.
    /// 예전엔 30초 합계 그대로라 "30초쯤 조금 더 세지는" 배치가 초반에 센 배치와 같은 값으로 나왔다(사용자 지적).
    /// </summary>
    private static double EarlyShare(IReadOnlyList<double> curve)
    {
        if (curve.Count < 2 || curve[^1] <= 0)
            return 1;
        double sum = 0;
        for (var s = 1; s < curve.Count; s++)
            sum += Math.Max(0, curve[s] - curve[s - 1]) * StillFighting(s - 0.5);
        var total = 0.0;
        for (var s = 1; s < curve.Count; s++)
            total += Math.Max(0, curve[s] - curve[s - 1]);
        return total > 0 ? sum / total : 1;
    }

    /// <summary>
    /// 시각별로 할인한 피해: 늦게 들어가는 피해는 그때까지 전투가 이어질 때만 쓸모 있다.
    /// 실제 전투 32건 길이(7.5~20초, 10초에 88% · 14초에 47% · 18초에 9% 진행 중)에 맞춰
    /// 8초까지 1, 20초까지 0.1 로 줄고 그 뒤 0.1. 룬 칼날처럼 10초에 한 번 크게 치는 아이템의 두 번째 · 세 번째 타격을 덜 친다.
    /// </summary>
    public double WeightedDamage
    {
        get
        {
            if (DamageBySecond.Count < 2)
                return TotalDamage;
            double sum = 0;
            for (var s = 1; s < DamageBySecond.Count; s++)
                sum += (DamageBySecond[s] - DamageBySecond[s - 1]) * StillFighting(s - 0.5);
            // 곡선이 초 단위라 끝의 남은 몫(30초 이후 조금)은 마지막 가중치로.
            var rest = TotalDamage - DamageBySecond[^1];
            return sum + Math.Max(0, rest) * StillFighting(DamageBySecond.Count - 1);
        }
    }

    /// <summary>t초에 전투가 아직 이어지고 있을 확률(어림).</summary>
    public static double StillFighting(double t) =>
        t <= 8 ? 1 : t >= 20 ? 0.1 : 1 - 0.9 * (t - 8) / 12;

    /// <summary>초마다 누적 피해(인덱스 = 경과 초, 0초 = 0).</summary>
    public IReadOnlyList<double> DamageBySecond { get; init; } = Array.Empty<double>();

    /// <summary>초마다 누적 버티기(보호막 + 회복 + 재생 − 자해 독).</summary>
    public IReadOnlyList<double> SustainBySecond { get; init; } = Array.Empty<double>();

    /// <summary>초마다 누적 보호막(버티기 안의 보호막만). 보호막은 최대 체력과 따로 쌓인다.</summary>
    public IReadOnlyList<double> ShieldBySecond { get; init; } = Array.Empty<double>();

    /// <summary>카드별 직접 피해(30초).</summary>
    public IReadOnlyDictionary<string, double> DamageByCard { get; init; } = new Dictionary<string, double>();

    /// <summary>
    /// 카드별 30초 피해(직접 피해 + 화상 · 독 피해 몫). 화상 · 독 피해는 전체 합을 카드마다 건 양의 비율로 나눈다.
    /// 예전 "카드별 피해"는 직접 피해만이라 화상 빌드(피해의 90%가 화상)에서 향로 · 용의 숨결이 0으로 보였다(사용자 지적).
    /// </summary>
    public IReadOnlyDictionary<string, double> AllDamageByCard { get; init; } = new Dictionary<string, double>();

    /// <summary>
    /// 처음 쓰러질 때 되살리는 회복량(불사조의 재탄생 "체력 전부", 메멘토 모리 …). 카드마다 한 번. 0이면 최대 체력까지.
    /// </summary>
    public IReadOnlyList<double> Revives { get; init; } = Array.Empty<double>();

    /// <summary>
    /// 체력이 기준 아래로 떨어질 때 발동하는 보호막·회복(딱딱한 껍질 "체력이 절반 아래가 되면 보호막" …).
    /// Fraction: 최대 체력 대비 기준(0.5 = 절반), Amount: 보호막+회복량, Once: 전투에 한 번만.
    /// </summary>
    public IReadOnlyList<(double Fraction, double Amount, bool Once)> LowHealth { get; init; } =
        Array.Empty<(double, double, bool)>();

    /// <summary>피해 감소 구간(무적 물약 "1초 동안 피해 100% 감소" …): 시작 초, 길이(초), 비율(0~1).</summary>
    public IReadOnlyList<(double Start, double Seconds, double Percent)> Guards { get; init; } =
        Array.Empty<(double, double, double)>();

    /// <summary>카드별 피해 횟수(30초).</summary>
    public IReadOnlyDictionary<string, int> HitsByCard { get; init; } = new Dictionary<string, int>();

    /// <summary>카드별 사용 횟수(게임 CombatSim 의 UseCount 와 비교용).</summary>
    public IReadOnlyDictionary<string, int> UsesByCard { get; init; } = new Dictionary<string, int>();

    /// <summary>카드별 시전 횟수(다중 시전을 하나씩 센 것 — 게임 CombatSim 의 UseCount 와 같은 기준).</summary>
    public IReadOnlyDictionary<string, int> CastsByCard { get; init; } = new Dictionary<string, int>();

    /// <summary>초마다 누적 묶은 시간(빙결 + 감속/2).</summary>
    public IReadOnlyList<double> ControlBySecond { get; init; } = Array.Empty<double>();

    /// <summary>이 결과를 낸 시뮬 길이(초): 9일차부터는 20초, 설정에 따라 30초.</summary>
    public int Seconds => Math.Max(0, DamageBySecond.Count - 1);

    public double DamageAt(double seconds) => At(DamageBySecond, seconds);

    /// <summary>초마다 누적 (화상 피해, 독 피해, 건 화상, 건 독, 회복량). 승패 예측에서 상대 회복 · 보호막과 맞물리는 규칙을 따로 센다.</summary>
    public IReadOnlyList<(double BurnDamage, double PoisonDamage, double Burn, double Poison, double Heal)> StatusBySecond { get; init; } =
        Array.Empty<(double, double, double, double, double)>();

    /// <summary>s초째 1초 동안의 몫.</summary>
    public (double BurnDamage, double PoisonDamage, double Burn, double Poison, double Heal) StatusDuring(int s)
    {
        if (s < 1 || s >= StatusBySecond.Count)
            return default;
        var (a, b) = (StatusBySecond[s - 1], StatusBySecond[s]);
        return (b.BurnDamage - a.BurnDamage, b.PoisonDamage - a.PoisonDamage, b.Burn - a.Burn, b.Poison - a.Poison, b.Heal - a.Heal);
    }
    public double SustainAt(double seconds) => At(SustainBySecond, seconds);
    public double ShieldAt(double seconds) => At(ShieldBySecond, seconds);
    public double ControlAt(double seconds) => At(ControlBySecond, seconds);

    /// <summary>
    /// 상대 아이템에 건 빙결 · 감속(언제, 빙결인지, 몇 초, 몇 개). 승패 예측에서 상대 시뮬에 그대로 걸어
    /// "묶인 비율로 피해를 깎는" 어림 대신 실제로 그 아이템들의 대기를 멈추거나 늦춘다.
    /// </summary>
    public IReadOnlyList<ControlEvent> ControlEvents { get; init; } = Array.Empty<ControlEvent>();

    /// <summary>"적이 아이템을 쓸 때" 반응이 있다(승패 예측이 상대 사용 시각을 넘겨 다시 돌릴 필요).</summary>
    public bool ReactsToEnemy { get; init; }

    /// <summary>"피해를 받을 때" 반응이 있는지(플랑베르주): 상대의 <see cref="HitTimes"/> 를 넘겨 다시 돌려야 맞다.</summary>
    public bool ReactsToHits { get; init; }

    /// <summary>상대에게 피해를 넣은 순간들(시각순).</summary>
    public IReadOnlyList<HitTime> HitTimes { get; init; } = Array.Empty<HitTime>();

    /// <summary>체력에 반응하는 효과("체력을 잃을 때", "체력이 최대의 k 아래일 때")가 있다.</summary>
    public bool ReactsToHealth { get; init; }

    /// <summary>아이템을 쓴 시각들(초). 승패 예측에서 상대의 "적이 아이템을 쓸 때"(세이렌 · 덫 덩굴 …) 반응에 넘긴다.</summary>
    public IReadOnlyList<double> UseTimes { get; init; } = Array.Empty<double>();

    /// <summary>UseTimes 와 같은 순서로: 그때 쓴 아이템이 내 보드에서 가장 빠른(최대 대기가 가장 짧은) 아이템이었나(빌지 웜 "적이 가장 빠른 아이템을 쓸 때").</summary>
    public IReadOnlyList<bool> UseFastest { get; init; } = Array.Empty<bool>();

    /// <summary>UseTimes 와 같은 순서로: 그때 쓴 아이템의 종류(무기 · 도구 …). 상대의 "아무 플레이어가 무기를 쓰면"(바닥 가시)에 쓴다.</summary>
    public IReadOnlyList<IReadOnlyCollection<string>> UseTags { get; init; } = Array.Empty<IReadOnlyCollection<string>>();

    /// <summary>내 아이템이 가속을 받은 시각들(가속된 아이템 하나마다). 상대의 "적 아이템이 가속되면 감속"(문 오브) 반응에 넘긴다.</summary>
    public IReadOnlyList<double> HasteTimes { get; init; } = Array.Empty<double>();

    private static double At(IReadOnlyList<double> list, double seconds) =>
        list.Count == 0 ? 0 : list[Math.Clamp((int)Math.Floor(seconds), 0, list.Count - 1)];

    /// <summary>계산하지 못한 효과 이름(시뮬레이션에서 빠진 것).</summary>
    public IReadOnlyList<string> Unsupported { get; init; } = Array.Empty<string>();

    /// <summary>
    /// 무작위로 갈리는 전투 몇 개의 평균(기대값). 합계 · 초별 곡선 · 카드별 값은 평균, 사건 목록(사용 시각 · 제어 …)은
    /// 평균 전투력에 가장 가까운 한 판 것을 쓴다.
    /// </summary>
    /// <summary>이 보드가 모래폭풍을 여는 시각(초). 여는 카드가 없으면 30.</summary>
    public double StormAt { get; init; } = BattleSimulator.SandstormStart;

    public static BattleResult Average(IReadOnlyList<BattleResult> runs)
    {
        if (runs.Count == 1)
            return runs[0];
        var mean = runs.Average(r => r.Power);
        var rep = runs.OrderBy(r => Math.Abs(r.Power - mean)).First();
        static IReadOnlyList<double> Curve(IEnumerable<IReadOnlyList<double>> lists)
        {
            var all = lists.ToList();
            var n = all.Max(l => l.Count);
            var result = new double[n];
            foreach (var l in all)
                for (var i = 0; i < n; i++)
                    result[i] += l.Count == 0 ? 0 : l[Math.Min(i, l.Count - 1)];
            for (var i = 0; i < n; i++)
                result[i] /= all.Count;
            return result;
        }
        static Dictionary<string, double> Map(IEnumerable<IReadOnlyDictionary<string, double>> maps, int count)
        {
            var result = new Dictionary<string, double>();
            foreach (var m in maps)
                foreach (var (k, v) in m)
                    result[k] = result.GetValueOrDefault(k) + v / count;
            return result;
        }
        static Dictionary<string, int> Counts(IEnumerable<IReadOnlyDictionary<string, int>> maps, int count) =>
            Map(maps.Select(m => (IReadOnlyDictionary<string, double>)m.ToDictionary(kv => kv.Key, kv => (double)kv.Value)), count)
                .ToDictionary(kv => kv.Key, kv => (int)Math.Round(kv.Value));
        var c = runs.Count;
        return new BattleResult
        {
            Totals = Map(runs.Select(r => r.Totals), c),
            TotalDamage = runs.Average(r => r.TotalDamage),
            Sustain = runs.Average(r => r.Sustain),
            Control = runs.Average(r => r.Control),
            DamageBySecond = Curve(runs.Select(r => r.DamageBySecond)),
            SustainBySecond = Curve(runs.Select(r => r.SustainBySecond)),
            ShieldBySecond = Curve(runs.Select(r => r.ShieldBySecond)),
            ControlBySecond = Curve(runs.Select(r => r.ControlBySecond)),
            DamageByCard = Map(runs.Select(r => r.DamageByCard), c),
            AllDamageByCard = Map(runs.Select(r => r.AllDamageByCard), c),
            HitsByCard = Counts(runs.Select(r => r.HitsByCard), c),
            UsesByCard = Counts(runs.Select(r => r.UsesByCard), c),
            CastsByCard = Counts(runs.Select(r => r.CastsByCard), c),
            Revives = rep.Revives,
            LowHealth = rep.LowHealth,
            Guards = rep.Guards,
            ControlEvents = rep.ControlEvents,
            ReactsToEnemy = runs.Any(r => r.ReactsToEnemy),
            ReactsToHits = runs.Any(r => r.ReactsToHits),
            HitTimes = rep.HitTimes,
            StormAt = runs.Average(r => r.StormAt),
            ReactsToHealth = runs.Any(r => r.ReactsToHealth),
            UseTimes = rep.UseTimes,
            UseFastest = rep.UseFastest,
            UseTags = rep.UseTags,
            HasteTimes = rep.HasteTimes,
            Unsupported = runs.SelectMany(r => r.Unsupported).Distinct().ToList(),
        };
    }
}

/// <summary>
/// 게임 카드 데이터(능력·지속 효과·조건)를 그대로 따라 30초 전투를 돌려 본다. 상대 보드는 없다고 보고
/// 내 보드가 무엇을 얼마나 하는지만 센다: 쿨다운·멀티캐스트·탄약, 발동 시 효과, "~할 때마다" 효과(시너지),
/// 지속 효과(패시브·스킬: +피해, +독, 쿨다운 감소, 치명타 …), 가속·충전·재장전, 독/화상/재생 틱.
/// 상대 행동, 치명타 운, 무작위 대상은 기대값이나 고정 순서로 대신한다.
/// </summary>
/// <summary>기록으로 맞추는 시뮬 배율 값 묶음(게임 코드에서 못 찾은 값).</summary>
public sealed record SimTuningValues
{
    /// <summary>상대에게서 받는 무작위 감속 기대값 배율(한 아이템에 겹쳐 낭비되는 몫).</summary>
    public double IncomingSlow { get; init; } = 0.5;

    /// <summary>상대에게서 받는 무작위 빙결 기대값 배율.</summary>
    public double IncomingFreeze { get; init; } = 0.5;

    /// <summary>상대 보드 아이템 수 어림("모두" · "양쪽 중 무작위"를 나눌 때).</summary>
    public double OpponentItems { get; init; } = 6;

    public SimTuningValues With(string name, double value) => name switch
    {
        nameof(IncomingSlow) => this with { IncomingSlow = value },
        nameof(IncomingFreeze) => this with { IncomingFreeze = value },
        nameof(OpponentItems) => this with { OpponentItems = value },
        _ => this,
    };
}

/// <summary>
/// 시뮬이 쓰는 배율. <see cref="SimTuner"/>가 실제 전투 기록에 맞춰 고르고(tuning.json), 맞추는 동안은
/// 그 스레드에서만 후보 값을 쓴다(앱의 다른 계산은 그대로).
/// </summary>
/// <summary>
/// 전투력 = 할인한 피해 + 버티기 × Sustain + 묶은 시간 × Control. 기본 0.5 · 25(어림)이고,
/// 진 판 회고(<see cref="PowerTuner"/>)가 "그때 나온 카드로 이길 수 있던 보드"를 더 높게 치는 값으로 맞춘다.
/// </summary>
public static class PowerWeights
{
    public const double DefaultSustain = 0.5;
    public const double DefaultControl = 25;
    public static double Sustain { get; set; } = DefaultSustain;
    public static double Control { get; set; } = DefaultControl;
}

public static class SimTuning
{
    private static SimTuningValues s_current = new();

    [ThreadStatic]
    private static SimTuningValues? t_override;

    private static SimTuningValues Values => t_override ?? s_current;

    public static double IncomingSlow => Values.IncomingSlow;
    public static double IncomingFreeze => Values.IncomingFreeze;
    public static double OpponentItems => Values.OpponentItems;

    public static SimTuningValues Snapshot() => s_current;

    /// <summary>이 스레드에 걸린 잠깐 값(없으면 null). 병렬 계산이 작업 스레드로 넘길 때 쓴다.</summary>
    internal static SimTuningValues? CurrentOverride => t_override;

    public static void Apply(SimTuningValues values) => s_current = values;

    /// <summary>이 스레드에서만 잠깐 다른 값을 쓴다(using 이 끝나면 되돌림).</summary>
    public static IDisposable Override(SimTuningValues values)
    {
        var previous = t_override;
        t_override = values;
        return new Restore(previous);
    }

    private sealed class Restore(SimTuningValues? previous) : IDisposable
    {
        public void Dispose() => t_override = previous;
    }
}

public sealed class BattleSimulator
{
    public const double Seconds = 30;

    /// <summary>독 · 화상 극대화를 얼마나 칠지(0 안 침, 1 게임 그대로 2배).</summary>
    internal static double StatusCrit = 0;

    /// <summary>플레이어 능력치에 넣는 가상 키: 이번 전투에서 받을 것으로 보는 피해(버티기 상한 계산용). 게임 속성이 아니다.</summary>
    public const string ExpectedIncomingKey = "ExpectedIncomingDamage";

    /// <summary>배치 추천 계산 중(이 스레드): 무작위 대상 순서를 자리와 무관하게 해 자리만 바꾼 가짜 이득을 없앤다.</summary>
    [ThreadStatic] public static bool PositionFreeRandom;

        /// <summary>가속 반응 단계: 1 = 아이템마다(대상 조건 없는 반응만), 2 = 행동마다 한 번(대상 조건 붙은 반응만), 0 = 평소.</summary>
        [ThreadStatic] private static int _hastePhase;
    private const double Step = 0.05;
    private const int MaxDepth = 4;

    private readonly ICardDatabase _db;

    public BattleSimulator(ICardDatabase db)
    {
        _db = db;
    }

    public ICardDatabase Database => _db;

    private static long s_runs, s_hits;
    private System.Collections.Concurrent.ConcurrentDictionary<string, BattleResult> _cache = new();
    private System.Collections.Concurrent.ConcurrentDictionary<string, BattleResult> _older = new();
    private const int CacheHalf = 8000;

    /// <summary>캐시로 건너뛴 시뮬 수(진단용).</summary>
    public static long CacheHits => Interlocked.Read(ref s_hits);

    private static string HashKey(string raw)
    {
        var bytes = System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(raw));
        return Convert.ToHexString(bytes, 0, 16);
    }

    /// <summary>화면마다 바뀌지만 전투에는 거의 안 쓰이는 플레이어 수치. 이걸 읽는 카드가 있을 때만 저장된 결과를 나눈다.</summary>
    private static readonly string[] s_idleStats = { "Gold", "Income", "Experience", "Prestige" };

    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, string[]> _readsStats = new();

    /// <summary>이 카드들이 읽는 골드 · 수입 · 경험치 · 명성. 예전엔 늘 이름표에 넣어, 골드가 1만 바뀌어도
    /// 같은 보드의 시뮬 1,600번을 처음부터 다시 돌았다(사용자 "연산을 왜이리 매번 많이하지", 12-24).</summary>
    private HashSet<string> StatsRead(IEnumerable<CardInfo> cards)
    {
        var read = new HashSet<string>();
        foreach (var c in cards)
            read.UnionWith(_readsStats.GetOrAdd((c.TemplateId ?? c.DisplayName ?? "") + "/" + c.Enchantment, _ =>
            {
                if ((_db.FindById(c.TemplateId) ?? _db.Find(c.DisplayName) ?? _db.Find(c.InternalName)) is not { } entry)
                    return s_idleStats;
                var data = FastJson.Of(entry);
                var raw = string.Concat(new[] { data.Abilities, data.Auras, data.Enchantments }
                    .Select(x => x is { ValueKind: not JsonValueKind.Undefined } e ? e.GetRawText() : ""));
                // 등급 이름 "Gold" 와 섞이지 않게 능력치 자리만 본다.
                return s_idleStats.Where(s => System.Text.RegularExpressions.Regex.IsMatch(raw, $"\"AttributeType\"\\s*:\\s*\"{s}\"")).ToArray();
            }));
        return read;
    }

    private string CacheKey(List<CardInfo> board, List<CardInfo> skills, double seconds, CardInfo? upgrade,
        IReadOnlyDictionary<string, int>? player, IReadOnlyDictionary<string, int>? opponent, IReadOnlyList<CardInfo>? enemyCards = null)
    {
        var read = StatsRead(board.Concat(skills).Concat(upgrade is null ? Enumerable.Empty<CardInfo>() : new[] { upgrade }).Concat(enemyCards ?? Enumerable.Empty<CardInfo>()));
        var sb = new System.Text.StringBuilder();
        // 배율이 바뀌면(기록으로 다시 맞춤) 예전 결과를 쓰지 않는다.
        sb.Append(SimTuning.IncomingSlow).Append(',').Append(SimTuning.IncomingFreeze).Append(',').Append(SimTuning.OpponentItems).Append('|');
        void Card(CardInfo c)
        {
            sb.Append(c.TemplateId).Append('/').Append(c.Name).Append('/').Append(c.Tier).Append('/').Append(c.Enchantment)
              .Append('/').Append(c.Socket).Append('/').Append(c.Size).Append('/').Append(c.Type).Append('/').Append(c.InternalName)
              .Append('/').Append(c.SellPrice).Append('/').Append(string.Join(",", c.Tags)).Append('+').Append(string.Join(",", c.AddedTypes ?? new()));
            if (c.Attributes is { } a)
                foreach (var (k, v) in a.OrderBy(x => x.Key, StringComparer.Ordinal))
                    sb.Append(k).Append('=').Append(v).Append(',');
            if (c.LiveBonus is { } lb)
                foreach (var (k, v) in lb.OrderBy(x => x.Key, StringComparer.Ordinal))
                    sb.Append('+').Append(k).Append('=').Append(v).Append(',');
            sb.Append(';');
        }
        foreach (var c in board) Card(c);
        sb.Append('|');
        foreach (var c in skills) Card(c);
        sb.Append('|').Append(seconds).Append('|').Append(t_day).Append('|');
        if (upgrade is not null) Card(upgrade);
        foreach (var d in new[] { player, opponent })
        {
            sb.Append('|');
            if (d is not null)
                foreach (var (k, v) in d.OrderBy(x => x.Key, StringComparer.Ordinal))
                    if (!s_idleStats.Contains(k) || read.Contains(k))
                        sb.Append(k).Append('=').Append(v).Append(',');
        }
        return sb.ToString();
    }

    /// <summary>지금까지 돌린 시뮬 수(계산 시간 진단용).</summary>
    public static long RunCount => Interlocked.Read(ref s_runs);

    /// <summary>
    /// items 마다 f 를 CPU 코어 여러 개로 나눠 돌린다(결과 순서는 items 순서 그대로). 이 스레드의 내 능력치 · 날짜 · 맞춤 값을
    /// 작업 스레드에도 그대로 건다. 시뮬은 입력만 읽고(캐시는 동시 접근 가능) 공유 상태를 바꾸지 않는다.
    /// GPU 는 분기 많은 효과 처리라 맞지 않아 CPU 코어를 쓴다.
    /// </summary>
    public static TOut[] Map<TIn, TOut>(IReadOnlyList<TIn> items, Func<TIn, TOut> f)
    {
        var result = new TOut[items.Count];
        if (items.Count < 4 || Environment.ProcessorCount < 2)
        {
            for (var i = 0; i < items.Count; i++)
                result[i] = f(items[i]);
            return result;
        }
        var player = t_player;
        var day = t_day;
        var stove = t_stove;
        // 배치 비교 중의 "자리와 무관한 무작위 대상"도 일꾼 스레드에 넘긴다: 안 넘기면 처음 배치(이 스레드)와
        // 바꿔 본 배치(일꾼 스레드)가 다른 방식으로 계산돼, 인접 효과가 같은 순서에도 "자리 바꾸면 +115" 같은 가짜 이득이 났다.
        var positionFree = PositionFreeRandom;
        var tuning = SimTuning.CurrentOverride;
        var options = new ParallelOptions { MaxDegreeOfParallelism = Math.Max(1, Environment.ProcessorCount - 1) };
        Parallel.For(0, items.Count, options, () =>
        {
            var saved = (t_player, t_day, PositionFreeRandom, t_stove);
            t_player = player;
            t_day = day;
            t_stove = stove;
            PositionFreeRandom = positionFree;
            return (saved, tuning is null ? null : SimTuning.Override(tuning));
        }, (i, _, state) =>
        {
            result[i] = f(items[i]);
            return state;
        }, state =>
        {
            state.Item2?.Dispose();
            (t_player, t_day, PositionFreeRandom, t_stove) = state.saved;
        });
        return result;
    }

    [ThreadStatic] private static IReadOnlyDictionary<string, int>? t_player;
    [ThreadStatic] private static int t_day;

    /// <summary>
    /// 이 스레드에서 Run 이 쓸 런의 날짜(1부터). "N일째 이후"(산호 갑옷 "날마다 보호막 +20" — 날마다 오라 하나씩) 조건에 쓴다.
    /// 0 이면 모름: 그런 조건은 꺼진 것으로 보고, 게임이 보낸 카드 수치(보정)로 채운다.
    /// </summary>
    public static int AmbientDay
    {
        get => t_day;
        set => t_day = value;
    }

    /// <summary>앱 설정 "9일차부터도 30초까지 계산". 끄면(기본) 9일차부터 20초까지만 돈다.</summary>
    public static bool FullLength { get; set; }

    /// <summary>뒤 날짜의 짧은 전투 길이(초).</summary>
    public const double ShortSeconds = 20;

    /// <summary>
    /// 길이를 안 주면 돌릴 전투 길이: 8일차까지 30초, 9일차부터 20초(사용자 "8일 넘으면 20초 넘는 전투가 거의 없어 —
    /// 필요하면 30초까지 옵션"). 날짜는 이 스레드의 <see cref="AmbientDay"/>(모르면 0 → 30초).
    /// </summary>
    public static double DefaultSeconds => FullLength || t_day <= 8 ? Seconds : ShortSeconds;

    /// <summary>
    /// 이 스레드에서 Run 이 쓸 화로 칸(줄스에게 자극받음: 화로 "칸 하나가 화로 — 여기 놓인 아이템은 가열"). null 이면 모름:
    /// 카드가 게임에서 받은 가열을 그대로 쓴다. 알면 가열은 카드가 아니라 칸을 따른다 — 예전엔 가열(극대화 +100%) 꼬치를
    /// 화로 밖으로 옮겨도 계속 100% 극대화로 봐서 "꼬치 ↔ 바실리스크 송곳니"를 권했다(사용자 지적).
    /// </summary>
    public static int? AmbientStove
    {
        get => t_stove;
        set => t_stove = value;
    }

    [ThreadStatic] private static int? t_stove;

    /// <summary>모래폭풍 시작(게임 모드 Base: 20초 + 카운트다운 10초).</summary>
    internal const double SandstormStart = 30;

    /// <summary>화로 스킬이 있으면 지금 가열된 보드 아이템의 칸(왼쪽 칸). 화로가 비어 있거나 스킬이 없으면 null.</summary>
    public static int? StoveSocket(GameSnapshot snapshot)
    {
        if (!snapshot.Skills.Any(s => (s.Name ?? s.InternalName ?? "").Contains("Stove", StringComparison.OrdinalIgnoreCase)))
            return null;
        var heated = snapshot.Board.Where(c => c.IsItem && c.Socket is not null && c.Attributes is { } a && a.TryGetValue("Heated", out var h) && h > 0).ToList();
        return heated.Count == 1 ? heated[0].Socket : null;
    }

    /// <summary>
    /// 이 스레드에서 Run 이 기본으로 쓸 내 플레이어 능력치(재생·최대 체력·레벨 …). 추천 계산 동안 지금 상태로 맞춰 둔다.
    /// 플레이어 재생은 1초마다 회복으로 세고, "내 재생만큼" 같은 참조 값도 이것으로 푼다.
    /// </summary>
    public static IReadOnlyDictionary<string, int>? AmbientPlayer
    {
        get => t_player;
        set => t_player = value;
    }

    /// <param name="board">보드 아이템(왼쪽부터 순서대로).</param>
    /// <param name="skills">보유 스킬.</param>
    /// <param name="player">플레이어 능력치. null 이면 <see cref="AmbientPlayer"/>.</param>
    public BattleResult Run(IEnumerable<CardInfo> board, IEnumerable<CardInfo> skills, double seconds = 0, CardInfo? upgrade = null,
        IReadOnlyDictionary<string, int>? player = null, IReadOnlyDictionary<string, int>? opponent = null,
        IReadOnlyList<ControlEvent>? incoming = null, IReadOnlyList<double>? enemyUses = null,
        IReadOnlyList<double>? selfHealth = null, IReadOnlyList<double>? enemyHealth = null,
        IReadOnlyList<bool>? enemyFastest = null, IReadOnlyList<CardInfo>? enemyCards = null, IReadOnlyList<double>? enemyHastes = null,
        IReadOnlyList<IReadOnlyCollection<string>>? enemyUseTags = null, IReadOnlyList<HitTime>? enemyHits = null)
    {
        Interlocked.Increment(ref s_runs);
        if (seconds <= 0)
            seconds = DefaultSeconds;
        // 같은 입력이면 같은 결과(시뮬은 결정적): 추천은 같은 보드를 여러 번 돌리므로 기억해 둔다.
        // 상대와 주고받는 입력(받는 빙결 · 상대 사용 시각 · 체력 곡선 …)도 키에 넣어, 과거 상대와 붙여 보기의
        // 두 번째 · 세 번째 시뮬도 다시 계산하지 않는다(사용자 "한번 계산해 놓은 건 다시 계산하지 않게 해시로").
        // 키는 길어서(카드 수치 · 곡선) SHA-256 앞 16바이트로 줄여 둔다.
        string key;
        {
            var boardList = board.ToList();
            var skillList = skills.ToList();
            var raw = new System.Text.StringBuilder(CacheKey(boardList, skillList, seconds, upgrade, player ?? t_player, opponent, enemyCards));
            // 배치 비교 중엔 무작위 대상을 다르게(자리 무관 · 기대값) 계산한다: 같은 보드라도 다른 결과라 키를 나눈다.
            // 예전엔 이게 빠져, 선택지 예측(보통 방식)에서 저장한 "지금 보드"를 배치 비교가 그대로 써서
            // 지금 배치만 다른 방식으로 계산 → 자리만 바꿔도 "+353" 같은 가짜 이득(수술칼 ↔ 바실리스크 송곳니).
            raw.Append("|R:").Append(PositionFreeRandom ? 1 : 0).Append("|K:").Append(t_stove?.ToString() ?? "-");
            if (enemyCards is { Count: > 0 })
                raw.Append("|E:").Append(string.Join(",", enemyCards.Select(c => c.TemplateId + c.Tier)));
            void List<T>(string tag, IEnumerable<T>? values)
            {
                if (values is null)
                    return;
                raw.Append('|').Append(tag).Append(':');
                foreach (var v in values)
                    raw.Append(v is double d ? d.ToString("R", System.Globalization.CultureInfo.InvariantCulture) : v?.ToString()).Append(',');
            }
            List("I", incoming);
            List("U", enemyUses);
            List("S", selfHealth);
            List("H", enemyHealth);
            List("F", enemyFastest);
            List("A", enemyHastes);
            List("D", enemyHits?.Select(h => h.Time.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture) + (h.Poison ? "p" : "")));
            List("T", enemyUseTags?.Select(t => string.Join("+", t.OrderBy(x => x, StringComparer.Ordinal))));
            key = HashKey(raw.ToString());
            if (_cache.TryGetValue(key, out var hit) || _older.TryGetValue(key, out hit))
            {
                _cache[key] = hit;
                Interlocked.Increment(ref s_hits);
                return hit;
            }
            board = boardList;
            skills = skillList;
        }
        try
        {
            var items = board.Where(c => c.IsItem || c.Type is null).ToList();
            var skillCards = skills.ToList();
            Simulation Make(int variant, int spawn) => new(_db, items, skillCards, upgrade, player ?? t_player, opponent)
            {
                Incoming = incoming, EnemyUses = enemyUses, EnemyFastest = enemyFastest, EnemyUseTags = enemyUseTags,
                SelfHealth = selfHealth, EnemyHealth = enemyHealth, EnemyCards = enemyCards, EnemyHastes = enemyHastes, EnemyHits = enemyHits,
                EnchantVariant = variant,
                SpawnVariant = spawn,
            };
            // 상대와 붙여 볼 때는 상대마다 다른 순서 하나만: 상대 40명을 평균하면 고르게 섞이고, 네 번씩 돌리면 분석이 네 배로 느려진다.
            var fight = enemyCards is { Count: > 0 };
            var first = Make(0, fight ? (enemyCards!.Count + (opponent?.GetValueOrDefault("HealthMax") ?? 0) / 10) % 4 : 0);
            // 전투 시작 무작위 인챈트(네온사인): 붙을 수 있는 인챈트를 차례로 돌려 본 결과의 평균(기대값).
            // 예전엔 "인챈트가 붙었다"만 세고 효과(흑요석 피해 · 가열 화상 …)는 빼서 네온사인이 낮게 나왔다(사용자 요청).
            var (enchants, spawns) = (first.RandomEnchantVariants, fight ? 1 : first.SpawnVariants);
            var variants = Math.Max(enchants, spawns);
            BattleResult result;
            if (variants <= 1)
                result = first.Execute(seconds);
            else
            {
                var runs = new List<BattleResult> { first.Execute(seconds) };
                for (var v = 1; v < variants; v++)
                    runs.Add(Make(enchants > 1 ? v % enchants : 0, spawns > 1 ? v % spawns : first.SpawnVariant).Execute(seconds));
                result = BattleResult.Average(runs);
            }
            {
                // 결과 하나가 12KB 안팎이라 예전처럼 5만 개를 들고 있으면 600MB 였다. 화면 하나 분석은 많아야 수천 개라
                // 최근 두 묶음(8천 개씩)만 둔다: 꽉 차면 지금 묶음을 옛 묶음으로 내리고, 옛 묶음에서 다시 쓴 것은 새 묶음으로 올라온다.
                if (_cache.Count > CacheHalf)
                    (_older, _cache) = (_cache, new());
                _cache[key] = result;
            }
            return result;
        }
        catch (Exception exDbg)
        {
            if (Environment.GetEnvironmentVariable("SIMDBG") is not null) Console.Error.WriteLine(exDbg);
            // 데이터 형식이 예상과 다른 카드가 있어도 추천 전체가 멈추지 않게 한다.
            return BattleResult.Empty;
        }
    }

    /// <summary>
    /// 게임에 놓인 그대로의 보드(소켓 순)로 오라까지 계산한 뒤, 게임이 보낸 카드 수치와의 차이를 LiveBonus 로 붙인다.
    /// 이렇게 하면 "지금 자리 덕분에 받는 효과"는 빼고 런 중 영구 강화만 남는다.
    /// </summary>
    public void Calibrate(IEnumerable<CardInfo> gameBoard, IEnumerable<CardInfo> skills, IReadOnlyDictionary<string, int>? player = null)
    {
        try
        {
            var board = gameBoard.Where(c => c.IsItem || c.Type is null).OrderBy(c => c.Socket ?? 99).ToList();
            if (board.All(c => c.Attributes.Count == 0))
                return;
            // 화로: 보드 그대로를 맞출 때만 칸으로 가열을 정한다(보관함 카드 하나씩 맞출 땐 소켓이 보관함 칸이라 쓰지 않는다).
            // 이렇게 해야 화로 위 꼬치의 극대화 100% 가 "런 중 강화"로 카드에 붙지 않는다.
            new Simulation(_db, board, skills.ToList(), null, player ?? t_player) { UseStove = board.All(c => c.Section != "Stash") }.CalibrateLive();
        }
        catch
        {
            // 보정은 덤이다.
        }
    }

    /// <summary>무기가 아닌데 하는 일이 모두 무기(흡혈 무기 포함)에만 듣는 카드인지.</summary>
    public bool OnlyForWeapons(CardInfo card) =>
        (_db.FindById(card.TemplateId) ?? _db.Find(card.DisplayName)) is { } entry && !entry.AllTags.Contains("Weapon") &&
        FastJson.Of(entry).Abilities is { ValueKind: JsonValueKind.Object } abilities && abilities.EnumerateObject().Any() &&
        abilities.EnumerateObject().All(p => p.Value.GetRawText() is var raw && (raw.Contains("\"Weapon\"") || raw.Contains("\"Lifesteal\"")));

    /// <summary>테스트용: 변신 후보 순서.</summary>
    internal static int SpawnIndex(int turn, int count, int variant) => Simulation.SpawnIndex(turn, count, variant);

    /// <summary>전투 중 아이템을 무작위로 바꾸는 카드인지(물약 물약 · 재활용 쓰레기통).</summary>
    public bool TransformsInCombat(string name) =>
        _db.Find(name) is { } entry && FastJson.Of(entry).Abilities is { ValueKind: JsonValueKind.Object } abilities &&
        abilities.EnumerateObject().Any(p => Simulation.IsCombatTransform(p.Value));

    /// <summary>고르면 아이템을 영구 강화하는 이벤트 선택지인지(예: "방어막 아이템 +20 방어막").</summary>
    public bool IsUpgrade(CardInfo card)
    {
        var entry = _db.FindById(card.TemplateId) ?? _db.Find(card.DisplayName);
        if (entry is null || FastJson.Of(entry).Abilities is not { ValueKind: JsonValueKind.Object } abilities)
            return false;
        return abilities.EnumerateObject().Any(p => Simulation.IsUpgradeAbility(p.Value));
    }

    /// <summary>카드 한 장(보드 아이템 또는 스킬)의 전투 중 상태.</summary>
    private sealed class Unit
    {
        public required CardInfo Info { get; init; }
        public required CardEntry Entry { get; init; }

        /// <summary>이 카드를 가진 플레이어의 영웅(보드 · 스킬에서 가장 많은 영웅). "다른 영웅의 아이템" 조건에 쓴다.</summary>
        public string? PlayerHero { get; set; }
        public required bool IsSkill { get; init; }
        public int Index { get; set; }

        /// <summary>전투 중 인챈트가 붙었다(네온사인 "전투 시작 때 이것과 N개 인챈트") — 무슨 인챈트인지는 무작위라 붙었다는 것만.</summary>
        public bool EnchantedInCombat { get; set; }
        /// <summary>전투 중 붙은 인챈트 이름(기대값 계산에서 고른 것). 모르면 null.</summary>
        public string? CombatEnchantment { get; set; }
        public required Dictionary<string, double> Attrs { get; init; }
        public List<JsonElement> Abilities { get; } = new();
        public List<JsonElement> Auras { get; } = new();
        public HashSet<string> Tags { get; } = new(StringComparer.OrdinalIgnoreCase);
        /// <summary>전투에 보이는 종류(무기 · 기술 · 음식 …): 데이터 + 게임이 보낸 카드 태그(런 중 얻은 종류) + 오라로 얻은 종류.</summary>
        public HashSet<string> ExtraTypes { get; } = new();
        public IEnumerable<string> Types => (CopiesBoardTypes ? Entry.Tags : Entry.Tags.Concat(Info.Tags)).Concat(Info.AddedTypes ?? Enumerable.Empty<string>()).Concat(ExtraTypes).Distinct();

        /// <summary>
        /// 보드 아이템의 종류를 얻는 카드(사냥꾼의 썰매 "내 아이템들의 종류를 가짐"): 게임이 보낸 태그엔 지금 보드에서 복사한 종류가 이미 들어 있어
        /// 그대로 쓰면 카라칼(종류 8개)을 빼도 썰매의 종류 · 다중 시전이 안 줄어든다. 이런 카드는 데이터 종류 + 시뮬이 보드에서 붙인 종류만 쓴다.
        /// </summary>
        public bool CopiesBoardTypes { get; set; }
        /// <summary>
        /// 남은 대기시간(ms). 게임처럼 남은 값을 깎아 0 이 되면 쓰고 최대치로 되돌린다(BazaarCardDealer 전투 프레임).
        /// 최대 대기가 줄면 남은 값도 같은 만큼 줄고, 늘면 남은 값은 그대로(실제 기록과 비교해 정함 — 디컴파일한 전투 코드는 구버전이라 대기 감소 속성이 없다).
        /// NaN 이면 아직 시작 전(첫 프레임에 최대치로).
        /// </summary>
        public double Remaining = double.NaN;
        public double LastUse = double.NegativeInfinity;
        public double LastCooldown = double.NaN;
        public double HasteLeft;
        public double SlowLeft;
        public double FreezeLeft;
        public double Ammo;

        /// <summary>쌓인 극대화 확률. 1(100%)이 찰 때마다 "극대화에 성공할 때" 효과를 한 번 발동한다.</summary>
        // 0.3 에서 시작: 70% 이상은 첫 번째에 바로 극대화, 15% 는 다섯 번째에. 0 이면 높은 확률도 한 번 늦게 터지고,
        // 0.5 면 낮은 확률이 너무 일찍 터진다(12-19 13:24 바실리스크 송곳니 15% 가 첫 사용에 극대화 → 메스 "극대화마다 확률 +" 첫 피해 실제 35 vs 시뮬 109).
        // 전체 기록(12-10 이후): 0.5 → 0.3 에 사용 ±1 2602 → 2607 / 2764, 카드별 피해 오차(로그) 0.255 → 0.246, 승패 예측 그대로(0 은 2585).
        public double CritAccumulated = s_critStart;
        internal static readonly double s_critStart = double.TryParse(Environment.GetEnvironmentVariable("CRITSTART"), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var cs) ? cs : 0.3;

        /// <summary>무력화됨(반물질 상자처럼 한 번 쓰고 꺼짐 …): 더는 쓰이지도, 반응하지도 않는다.</summary>
        public bool Disabled;

        /// <summary>속성 값. 끝없이 불어나는 효과(룬 칼날 "극대화마다 피해 2배" …)는 10만에서 멈춘다(게임도 속성 최댓값이 있다).</summary>
        public double Attr(string name) => Attrs.TryGetValue(name, out var v) ? Math.Min(v, MaxAttribute) : 0;

        public const double MaxAttribute = 100_000;
        private const double s_minCooldown = 1000;

        public double Cooldown
        {
            get
            {
                var cd = Attr("CooldownMax");
                if (cd <= 0)
                    return 0;
                cd -= Attr("FlatCooldownReduction");
                cd *= 1 - Math.Clamp(Attr("PercentCooldownReduction"), 0, 90) / 100.0;
                // 0 이하로 줄어도 아이템은 계속 쓰인다(한 프레임에 CooldownMax/20 까지만 차므로 최소 1초에 한 번).
                // 게임 대기 최소는 1초: 마법 융단 "극대화마다 대기 −1초"가 기록상 최소 1000 에서 멈춘다(13:24 · 13:28).
                // 0.05초까지 줄이던 때 13:28 융단 실제 7회 vs 시뮬 11.
                return Math.Max(s_minCooldown, cd);
            }
        }
    }

    private sealed class Simulation
    {
        private readonly List<Unit> _board = new();
        private readonly List<Unit> _all = new();
        private readonly HashSet<string> _unsupported = new();
        private readonly Dictionary<string, double> _totals = new();
        private double _oppPoison, _oppBurn, _selfRegen, _selfPoison, _playerRegen;
        private bool _running; // 전투 시작 뒤(오라 초기 계산 · 보정 중엔 false)
        private int _random;

        private readonly Unit? _upgrade;

        public static bool IsUpgradeAbility(JsonElement ability) =>
            ability.ValueKind == JsonValueKind.Object && TriggerType(ability) == "TTriggerOnCardSelected" &&
            ability.TryProp("Action", out var a) && Str(a, "$type") == "TActionCardModifyAttribute";

        private readonly IReadOnlyDictionary<string, int> _player;

        /// <summary>상대가 내 아이템에 거는 빙결 · 감속(시각순). 대상은 무작위라 덜 묶인 아이템부터 돌아가며 고른다.</summary>
        public IReadOnlyList<ControlEvent>? Incoming { get; init; }
        private int _nextIncoming, _incomingTurn, _nextEnemyUse;
        private readonly List<double> _useTimes = new();
        private readonly List<bool> _useFastest = new();
        private double _ownHitCarry;
        private double _lastDealt;
        private readonly List<IReadOnlyCollection<string>> _useTags = new();
        private bool _enemyTrigger;

        /// <summary>
        /// 초마다 체력 비율(0~1, 승패 예측이 따라간 값). 있으면 "체력을 잃을 때"(트롤로사우루스 "처음 절반 아래로 떨어지면 파괴" …)
        /// 반응을 그 시각에 걸고, "체력이 최대의 k 아래일 때" 조건을 이 값으로 본다.
        /// </summary>
        public IReadOnlyList<double>? SelfHealth { get; init; }
        public IReadOnlyList<double>? EnemyHealth { get; init; }

        private static double HealthAt(IReadOnlyList<double>? curve, double time) =>
            curve is null || curve.Count == 0 ? 1 : curve[Math.Clamp((int)Math.Floor(time), 0, curve.Count - 1)];

        /// <summary>이 프레임에 체력이 줄었으면 "체력을 잃을 때" 반응(보호막 · 회복은 승패 예측이 따로 쓴다).</summary>
        private void ApplyHealthLoss(double time)
        {
            // 상대 체력 곡선이 없으면(보드 평가) 내가 지난 프레임에 피해 · 독 · 화상을 넣었으면 상대가 체력을 잃은 것으로 본다:
            // 악어의 눈물 "적이 피해를 입을 때마다 피해 +20"이 한 번도 안 걸려 30초 피해 15로 나왔다(사용자 지적).
            var dealt = Get("피해") + Get("독 피해") + Get("화상 피해");
            var enemyLost = dealt > _lastDealt + 1e-9;
            _lastDealt = dealt;
            foreach (var (curve, mode) in new[] { (SelfHealth, "Self"), (EnemyHealth, "Opponent") })
            {
                if (curve is null && !(mode == "Opponent" && enemyLost))
                    continue;
                if (curve is not null && HealthAt(curve, time) >= HealthAt(curve, time - Step) - 1e-9)
                    continue;
                // 반응할 효과 목록은 한 번만 만든다: 프레임마다 모든 카드의 모든 효과를 훑으면 10일차 보드(스킬 19개)에서
                // 시뮬 한 번이 두 배로 느려졌다(분석 13초 → 27초, 사용자 "10일차에 왜 이리 느리냐").
                var candidates = mode == "Self" ? (_selfLoss ??= HealthLossCandidates("Self")) : (_enemyLoss ??= HealthLossCandidates("Opponent"));
                if (candidates.Count == 0)
                    continue;
                var ready = new List<(JsonElement Ability, Unit Unit)>();
                foreach (var (ability, unit) in candidates)
                    if (!unit.Disabled && Prerequisites(ability, unit))
                        ready.Add((ability, unit));
                foreach (var (ability, unit) in ready)
                    Execute(ability, unit, unit, 1);
            }
        }

        private List<(JsonElement Ability, Unit Unit)>? _selfLoss, _enemyLoss;

        /// <summary>상대가 나에게 피해를 넣은 순간들(시각순).</summary>
        public IReadOnlyList<HitTime>? EnemyHits { get; init; }
        private readonly List<HitTime> _hitTimes = new();
        private int _nextEnemyHit;
        private double _enemyPoisonTick = -1;
        private List<(JsonElement Ability, Unit Unit)>? _damagedReactions;

        /// <summary>
        /// "피해를 받을 때" 반응(플랑베르주 "피해를 받으면 극대화 +7%", 피해 = 극대화 × 7). 보호막이 막은 타격과 초마다 들어오는 독도 센다:
        /// Lost Hero 전 기록 3판의 극대화 변화 23 · 31 · 33번 = 지난 초 수(제 스킬의 자해 독) + 직접 타격 수. 이 반응이 없던 때는
        /// 실제 피해 7,060 을 587 로 봐서 진 싸움을 두 번이나 이긴다고 했다.
        /// </summary>
        private void OnDamaged()
        {
            _damagedReactions ??= _all.SelectMany(u => u.Abilities.Where(IsDamagedReaction).Select(a => (a, u))).ToList();
            foreach (var (ability, unit) in _damagedReactions)
                if (!unit.Disabled && Prerequisites(ability, unit))
                    Execute(ability, unit, unit, 1);
        }

        private static bool IsDamagedReaction(JsonElement ability) =>
            TriggerType(ability) == "TTriggerOnPlayerDamaged" && ability.TryProp("Trigger", out var trig) &&
            trig.TryProp("Subject", out var who) && who.ValueKind == JsonValueKind.Object && Str(who, "TargetMode") != "Opponent";

        private void ApplyEnemyHits(double time)
        {
            if (EnemyHits is null)
                return;
            while (_nextEnemyHit < EnemyHits.Count && EnemyHits[_nextEnemyHit].Time <= time + 1e-9)
            {
                if (EnemyHits[_nextEnemyHit++].Poison)
                    _enemyPoisonTick = time;
                OnDamaged();
            }
        }

        private List<(JsonElement Ability, Unit Unit)> HealthLossCandidates(string mode)
        {
            var list = new List<(JsonElement Ability, Unit Unit)>();
            foreach (var unit in _all)
            {
                foreach (var ability in unit.Abilities)
                {
                    if (TriggerType(ability) != "TTriggerOnPlayerAttributeChanged" || !ability.TryProp("Trigger", out var trig) ||
                        Str(trig, "AttributeType") != "Health" || Str(trig, "ChangeType") != "Loss" ||
                        !trig.TryProp("Subject", out var subject) || subject.ValueKind != JsonValueKind.Object ||
                        (Str(subject, "TargetMode") ?? "Self") != mode)
                        continue;
                    if (ability.TryProp("Action", out var act) && act.ValueKind == JsonValueKind.Object &&
                        Str(act, "$type") is "TActionPlayerShieldApply" or "TActionPlayerHeal" && HealthThreshold(ability) is not null)
                        continue;
                    list.Add((ability, unit));
                }
            }
            return list;
        }

        /// <summary>상대가 아이템을 쓰는 시각(시각순).</summary>
        public IReadOnlyList<double>? EnemyUses { get; init; }

        /// <summary>상대 아이템이 가속을 받은 시각들(하나마다).</summary>
        public IReadOnlyList<double>? EnemyHastes { get; init; }
        private int _nextEnemyHaste;
        private readonly List<double> _hasteTimes = new();
        public IReadOnlyList<bool>? EnemyFastest { get; init; }

        /// <summary>EnemyUses 와 같은 순서로: 상대가 쓴 아이템의 종류. 있으면 "아무 플레이어가 무기를 쓰면" 같은 조건 붙은 AllHands 반응도 센다.</summary>
        public IReadOnlyList<IReadOnlyCollection<string>>? EnemyUseTags { get; init; }

        /// <summary>상대 보드 · 스킬(알 때만). 상대 오라 중 내 쪽에도 걸리는 것(AllBoards · Opponent…: 애넥시안 사보타주 "모든 충전 · 가속 · 감속 · 빙결 절반",
        /// 무기력 "상대 아이템 대기 +1초" …)을 내 아이템에 건다.</summary>
        public IReadOnlyList<CardInfo>? EnemyCards { get; init; }

        /// <summary>상대 카드의 오라 중 내 보드에 걸리는 것을 덧셈 · 곱셈 목록에 넣는다.</summary>
        private void CollectEnemyAuras(List<(Unit Target, string Attr, double Value)> adds, List<(Unit Target, string Attr, double Value)> multiplies)
        {
            if (EnemyCards is null)
                return;
            foreach (var card in EnemyCards)
            {
                if (Make(_sdb, card, card.IsSkill, -1) is not { } enemy)
                    continue;
                foreach (var aura in enemy.Auras)
                {
                    if (!aura.TryProp("Action", out var action) || Str(action, "$type") != "TAuraActionCardModifyAttribute" ||
                        !action.TryProp("Target", out var target) || target.ValueKind != JsonValueKind.Object ||
                        Str(target, "TargetSection") is not ("AllBoards" or "OpponentHand" or "OpponentBoard") ||
                        Str(action, "AttributeType") is not { } attr || attr.StartsWith("Custom_", StringComparison.Ordinal))
                        continue;
                    // 조건은 상대 쪽 기준이라 여기서 못 본다. "이 카드가 1장/2장 이상"(애넥시안 사보타주 단계)만 1장으로 본다.
                    if (aura.TryProp("Prerequisites", out var pre) && pre.ValueKind == JsonValueKind.Array && pre.GetArrayLength() > 0)
                    {
                        var raw = pre.GetRawText();
                        if (raw.Contains("TCardConditionalId") && raw.Contains("\"GreaterThanOrEqual\"") && !raw.Contains("\"Amount\": 1") && !raw.Contains("\"Amount\":1"))
                            continue;
                    }
                    var value = Value(action, enemy, enemy);
                    var op = Str(action, "Operation");
                    if (op == "Subtract")
                        value = -value;
                    foreach (var u in _board.Where(u => Matches(target, u, enemy)))
                        (op == "Multiply" ? multiplies : adds).Add((u, attr, value));
                }
            }
        }

        /// <summary>대상 조건 안의 크기 조건(TCardConditionalSize, And/Or 안까지).</summary>
        private static IEnumerable<string> SizeFilter(JsonElement target)
        {
            if (!target.TryProp("Conditions", out var c) || c.ValueKind != JsonValueKind.Object)
                yield break;
            var stack = new Stack<JsonElement>();
            stack.Push(c);
            while (stack.Count > 0)
            {
                var x = stack.Pop();
                if (Str(x, "$type") == "TCardConditionalSize" && x.TryProp("Sizes", out var sz) && sz.ValueKind == JsonValueKind.Array &&
                    !(x.TryProp("IsNot", out var not) && not.ValueKind == JsonValueKind.True))
                    foreach (var v in sz.EnumerateArray())
                        yield return v.GetString() ?? "";
                if (x.TryProp("Conditions", out var inner) && inner.ValueKind == JsonValueKind.Array)
                    foreach (var y in inner.EnumerateArray())
                        stack.Push(y);
            }
        }

        /// <summary>
        /// 상대 아이템 사용에 반응하는 주어: 상대 쪽(OpponentHand …), 또는 조건 없는 AllHands(요정 "다른 아이템이 쓰일 때마다 충전" —
        /// PSoeiro 전 실제 14회 vs 상대 사용을 안 세서 7).
        /// </summary>
        private static bool EnemySubject(JsonElement subject)
        {
            var section = Str(subject, "TargetSection") ?? "";
            if (section.Contains("Opponent"))
                return true;
            return section == "AllHands" &&
                   (!subject.TryProp("Conditions", out var c) || c.ValueKind != JsonValueKind.Object);
        }

        /// <summary>
        /// 종류 조건이 붙은 AllHands 주어(바닥 가시 "아무 플레이어가 무기를 쓰면 충전"): 상대가 쓴 아이템의 종류를 알면 그것으로 판정.
        /// 예전엔 상대 사용을 아예 안 세서 상대 바닥 가시 실제 3회 vs 시뮬 1(09:36 · 12:51), 5 vs 3(00:14).
        /// </summary>
        private static bool TaggedAllHands(JsonElement subject, IReadOnlyCollection<string>? tags) =>
            tags is not null && Str(subject, "TargetSection") == "AllHands" &&
            subject.TryProp("Conditions", out var c) && c.ValueKind == JsonValueKind.Object && TagCondition(c, tags) == true;

        /// <summary>종류 조건만으로 된 조건을 주어진 종류로 판정. 종류 말고 다른 조건이 섞이면 null(모름).</summary>
        private static bool? TagCondition(JsonElement c, IReadOnlyCollection<string> tags)
        {
            bool? result;
            switch (Str(c, "$type"))
            {
                case "TCardConditionalAnd":
                {
                    var parts = Items(c, "Conditions").Select(x => TagCondition(x, tags)).ToList();
                    result = parts.Any(x => x is null) ? null : parts.All(x => x == true);
                    break;
                }
                case "TCardConditionalOr":
                {
                    var parts = Items(c, "Conditions").Select(x => TagCondition(x, tags)).ToList();
                    result = parts.Any(x => x is null) ? null : parts.Any(x => x == true);
                    break;
                }
                case "TCardConditionalTag":
                case "TCardConditionalHiddenTag":
                {
                    var want = Items(c, "Tags").Select(x => x.GetString() ?? "").ToList();
                    bool Has(string t) => tags.Contains(t, StringComparer.OrdinalIgnoreCase);
                    // Operator: Any · All · None("무기가 아닌" — 거북 등딱지 "무기 아닌 아이템을 쓰면 충전"). None 을 Any 로 보던 때
                    // 18:15 상대 거북 등딱지 실제 9 vs 시뮬 3(무기를 쓸 때만 충전).
                    result = Str(c, "Operator") switch { "All" => want.All(Has), "None" => !want.Any(Has), _ => want.Any(Has) };
                    break;
                }
                default:
                    return null;
            }
            return c.TryProp("IsNot", out var n) && n.ValueKind == JsonValueKind.True ? !result : result;
        }

        /// <summary>상대가 아이템을 쓸 때: 트리거 주어가 상대 쪽(OpponentHand …)인 "아이템을 쓸 때" 반응.</summary>
        private void ApplyEnemyUses(double time)
        {
            ApplyEnemyHastes(time);
            if (EnemyUses is null)
                return;
            while (_nextEnemyUse < EnemyUses.Count && EnemyUses[_nextEnemyUse] <= time + 1e-9)
            {
                var fastest = EnemyFastest is { } ef && _nextEnemyUse < ef.Count ? ef[_nextEnemyUse] : (bool?)null;
                var usedTags = EnemyUseTags is { } et && _nextEnemyUse < et.Count ? et[_nextEnemyUse] : null;
                _nextEnemyUse++;
                var ready = new List<(JsonElement Ability, Unit Unit)>();
                foreach (var unit in _all.Where(u => !u.Disabled))
                {
                    foreach (var ability in unit.Abilities)
                    {
                        if (TriggerType(ability) != "TTriggerOnItemUsed" || !ability.TryProp("Trigger", out var trig) ||
                            !trig.TryProp("Subject", out var subject) || subject.ValueKind != JsonValueKind.Object ||
                            !(EnemySubject(subject) || TaggedAllHands(subject, usedTags)) || !Prerequisites(ability, unit))
                            continue;
                        // "적이 가장 빠른 아이템을 쓸 때"(빌지 웜): 그 사용이 가장 빠른 아이템이었을 때만. 모르면(옛 호출) 다 센다.
                        if (fastest == false && subject.GetRawText().Contains("\"TCardConditionalAttributeLowest\"") &&
                            subject.GetRawText().Contains("\"CooldownMax\""))
                            continue;
                        ready.Add((ability, unit));
                    }
                }
                foreach (var (ability, unit) in ready)
                {
                    // "그 아이템을 감속"처럼 쓴 상대 아이템을 겨누는 행동은 상대 아이템 묶기로 센다.
                    _enemyTrigger = true;
                    try
                    {
                        Execute(ability, unit, unit, 1);
                    }
                    finally
                    {
                        _enemyTrigger = false;
                    }
                }
            }
        }
        /// <summary>
        /// 상대 아이템이 가속을 받을 때: 주어가 상대 쪽인 "가속을 얻으면" 반응(문 오브 "적 아이템이 가속되면 그것을 감속").
        /// 예전엔 상대 가속을 몰라 Gibbus 전 귀걸이("가속 · 감속할 때 충전") 실제 21회 vs 시뮬 6.
        /// </summary>
        private void ApplyEnemyHastes(double time)
        {
            if (EnemyHastes is null)
                return;
            while (_nextEnemyHaste < EnemyHastes.Count && EnemyHastes[_nextEnemyHaste] <= time + 1e-9)
            {
                _nextEnemyHaste++;
                foreach (var unit in _all.Where(u => !u.Disabled).ToList())
                {
                    foreach (var ability in unit.Abilities)
                    {
                        if (TriggerType(ability) != "TTriggerOnCardAttributeChanged" || !ability.TryProp("Trigger", out var trig) ||
                            Str(trig, "AttributeChanged") != "Haste" || Str(trig, "ChangeType") is { } ct && ct != "Gain" ||
                            !trig.TryProp("Subject", out var subject) || subject.ValueKind != JsonValueKind.Object ||
                            !(Str(subject, "TargetSection") ?? "").Contains("Opponent") || !Prerequisites(ability, unit))
                            continue;
                        _enemyTrigger = true;
                        try
                        {
                            Execute(ability, unit, unit, 1);
                        }
                        finally
                        {
                            _enemyTrigger = false;
                        }
                    }
                }
            }
        }

        private readonly List<ControlEvent> _controlEvents = new();

        private void ApplyIncoming(double time)
        {
            if (Incoming is null)
                return;
            while (_nextIncoming < Incoming.Count && Incoming[_nextIncoming].Time <= time + 1e-9)
            {
                var e = Incoming[_nextIncoming++];
                var pool = _board.Where(u => u.Cooldown > 0 && !u.Disabled).ToList();
                if (pool.Count == 0)
                    continue;
                // 무작위 대상의 기대값 대신: 덜 묶인 것부터, 같으면 차례를 돌려 가며.
                var turn = _incomingTurn++;
                var picked = pool
                    .Select((u, i) => (u, i))
                    .OrderBy(x => e.Freeze ? x.u.FreezeLeft : x.u.SlowLeft)
                    .ThenBy(x => (x.i - turn + pool.Count * 16) % pool.Count)
                    .Take(Math.Max(1, e.Count))
                    .Select(x => x.u);
                if (e.CooldownAdd > 0)
                {
                    // 대기 늘리기: 무작위 아이템 하나 대신 기대값으로 켜진 아이템 모두에 나눠 더한다.
                    var each = e.CooldownAdd * Math.Min(Math.Max(1, e.Count), pool.Count) / pool.Count;
                    foreach (var u in pool)
                        u.Attrs["CooldownMax"] = u.Attr("CooldownMax") + each;
                    continue;
                }
                if (e.Destroy)
                {
                    // 파괴: 크기 조건에 맞는 켜진 아이템 중 차례대로(무작위 대신 돌아가며).
                    var sizes = string.IsNullOrEmpty(e.Sizes) ? null : e.Sizes.Split(',');
                    // 파괴 면역(빛나는 인챈트 "빙결 · 감속 · 파괴에 면역")은 대상이 아니다: 예전엔 면역 아이템도 부숴 빛나는 인챈트를 낮게 봄(사용자 "천상의 도관 과소평가").
                    var alive = _board.Where(u => !u.Disabled && u.Attr("DestroyImmunity") <= 0 && (sizes is null || sizes.Contains(u.Info.Size ?? u.Entry.Size))).ToList();
                    foreach (var u in alive.Skip(turn % Math.Max(1, alive.Count)).Concat(alive).Distinct().Take(Math.Max(1, e.Count)).ToList())
                    {
                        FireTrigger("TTriggerOnBeforeCardDestroyed", u, 0);
                        u.Disabled = true;
                        FireTrigger("TTriggerOnCardDestroyed", u, 0);
                    }
                    continue;
                }
                // 상대의 "무작위 아이템 N개 빙결 · 감속"은 기대값으로: 시간을 켜진 아이템 모두에 나눠 건다(차례대로 고르면
                // 하필 큰 아이템이 맞거나 빠져 한 판 결과가 크게 흔들림 — Weapons Platform 키네틱 대포 실제 2회 vs 1회). 전체 오차 155 → 153.
                if (!e.Destroy)
                {
                    var share = e.Seconds * Math.Min(Math.Max(1, e.Count), pool.Count) / pool.Count;
                    foreach (var u in pool)
                    {
                        // 기대값을 고르게 나누면 너무 세다: 실제로는 한 아이템에 겹쳐 걸려 낭비되는 몫이 있음(PSoeiro 전 상대가 묶기 없는
                        // 시뮬과 거의 같은 횟수를 씀 — 하마딜로 실제 10 · 묶기 없이 9 · 다 걸면 6). 전체 기록에서 배율 1 → 272,
                        // 0.5 → 256(빙결만 0.5 264 · 감속만 0.5 258 · 0 은 280).
                        if (e.Freeze) u.FreezeLeft += share * SimTuning.IncomingFreeze * Resist(u, true); else u.SlowLeft += share * SimTuning.IncomingSlow * Resist(u, false);
                    }
                    // 감속 · 빙결을 받은 아이템의 반응(달 구슬 "내 아이템이 감속되면 가속")도 상대가 건 것에 건다: 시간은 고르게 나눠도
                    // 반응은 실제로 맞은 아이템마다. 예전엔 내 쪽이 건 것에만 반응해 01:44 Gibbus 귀걸이 실제 15 vs 4(→ 6).
                    foreach (var u in picked.ToList())
                            AttributeChanged(u, e.Freeze ? "Freeze" : "Slow", gain: true, 0);
                    continue;
                }
                foreach (var u in picked)
                {
                    if (e.Freeze)
                        u.FreezeLeft += e.Seconds * Resist(u, true);
                    else
                        u.SlowLeft += e.Seconds * Resist(u, false);
                }
            }
        }

        private readonly ICardDatabase _sdb;

        /// <summary>
        /// 전투 시작 무작위 인챈트(네온사인 "이것과 인챈트 없는 아이템 N개 인챈트"): 오라("인챈트된 아이템마다 보호막")가 세도록
        /// 오라 계산 전에 붙여 둔다. 인챈트 종류의 효과는 무작위라 넣지 않는다.
        /// </summary>
        private void EnchantAtStart()
        {
            foreach (var owner in _board.ToList())
            {
                foreach (var ability in owner.Abilities.ToList())
                {
                    if (TriggerType(ability) != "TTriggerOnFightStarted" || !ability.TryProp("Action", out var action) ||
                        Str(action, "$type") != "TActionCardEnchantRandom" || !action.TryProp("Target", out var target))
                        continue;
                    if (Str(target, "$type") == "TTargetCardSelf")
                    {
                        if (owner.Info.Enchantment is null && !owner.EnchantedInCombat)
                            EnchantInCombat(owner);
                        continue;
                    }
                    var count = (int)Math.Max(1, owner.Attr("EnchantTargets"));
                    foreach (var u in _board.Where(u => u != owner && u.Info.Enchantment is null && !u.EnchantedInCombat).Take(count).ToList())
                        EnchantInCombat(u);
                }
            }
        }

        /// <summary>몇 번째 인챈트 조합으로 돌릴지(Run 이 0 … RandomEnchantVariants-1 을 돌려 평균). 음수면 종류 없이 "붙었다"만.</summary>
        public int EnchantVariant { get; init; } = -1;

        /// <summary>이 보드에서 전투 시작 무작위 인챈트를 받는 아이템이 고를 수 있는 인챈트 가짓수의 최댓값(1 이하면 무작위 없음).</summary>
        public int RandomEnchantVariants
        {
            get
            {
                if (!_board.Any(u => u.Abilities.Any(a => TriggerType(a) == "TTriggerOnFightStarted" && a.TryProp("Action", out var act) &&
                                                         Str(act, "$type") == "TActionCardEnchantRandom")))
                    return 0;
                return Math.Min(6, _board.Where(u => u.Info.Enchantment is null).Select(u => EnchantChoices(u).Count).DefaultIfEmpty(0).Max());
            }
        }

        private static List<string> EnchantChoices(Unit unit) =>
            FastJson.Of(unit.Entry).Enchantments is { ValueKind: JsonValueKind.Object } data
                ? data.EnumerateObject().Where(p => p.Value.ValueKind == JsonValueKind.Object).Select(p => p.Name).ToList()
                : new List<string>();

        /// <summary>
        /// 전투 중 인챈트를 붙인다. EnchantVariant 번째 조합의 인챈트(아이템마다 자리만큼 어긋나게 돌려, 여러 판을 평균하면
        /// 아이템마다 모든 인챈트를 고르게 본다)의 수치 · 능력 · 지속 효과 · 종류를 더한다.
        /// </summary>
        private void EnchantInCombat(Unit unit)
        {
            unit.EnchantedInCombat = true;
            if (EnchantVariant < 0)
                return;
            var choices = EnchantChoices(unit);
            if (choices.Count == 0)
                return;
            var name = choices[(EnchantVariant + Math.Max(0, unit.Index) * 5) % choices.Count];
            unit.CombatEnchantment = name;
            var tier = unit.Info.Tier ?? unit.Entry.StartingTier;
            var plain = unit.Entry.Attributes(tier, null);
            foreach (var (k, v) in unit.Entry.Attributes(tier, name))
            {
                var diff = v - plain.GetValueOrDefault(k);
                if (diff != 0)
                    unit.Attrs[k] = unit.Attr(k) + diff;
            }
            if (FastJson.Of(unit.Entry).Enchantments is { } enchants && enchants.TryGetProperty(name, out var ench))
            {
                if (ench.TryProp("Abilities", out var a)) AddObjects(unit.Abilities, a);
                if (ench.TryProp("Auras", out var u)) AddObjects(unit.Auras, u);
                if (ench.TryProp("Tags", out var t) && t.ValueKind == JsonValueKind.Array)
                    unit.Tags.UnionWith(t.EnumerateArray().Select(x => x.GetString() ?? ""));
                if (ench.TryProp("HiddenTags", out var h) && h.ValueKind == JsonValueKind.Array)
                    unit.Tags.UnionWith(h.EnumerateArray().Select(x => x.GetString() ?? ""));
            }
        }
        private int _spawnTurn;

        /// <summary>몇 번째 변신 순서로 돌릴지(Run 이 0 … SpawnVariants-1 을 돌려 평균).</summary>
        public int SpawnVariant { get; init; }

        private static readonly int SpawnVariantCount = int.TryParse(Environment.GetEnvironmentVariable("SPAWNV"), out var sv) ? sv : 4;

        /// <summary>전투 중 무작위 아이템으로 바뀌는 카드(물약 물약 · 재활용 쓰레기통)가 있으면 여러 순서를 평균한다.</summary>
        public int SpawnVariants => _all.Any(u => u.Abilities.Any(IsCombatTransform)) ? SpawnVariantCount : 1;

        internal static bool IsCombatTransform(JsonElement ability) =>
            ability.TryProp("Action", out var act) && act.ValueKind == JsonValueKind.Object && Str(act, "$type") == "TActionCardTransform" &&
            TriggerType(ability) is "TTriggerOnCardFired" or "TTriggerOnItemUsed" or "TTriggerOnFightStarted";

        /// <summary>
        /// turn 번째로 나올 후보. 간격은 후보 수와 서로소라 한 바퀴에 모든 후보가 한 번씩 나온다. 예전엔 늘 7칸씩 건너
        /// 물약 21개 가운데 3개만 되풀이했다(재활용 쓰레기통 보드가 약한 물약만 돌려 써 전투력이 낮게 나옴, 12-23).
        /// </summary>
        internal static int SpawnIndex(int turn, int count, int variant)
        {
            static int Gcd(int a, int b) => b == 0 ? a : Gcd(b, a % b);
            var step = 7;
            while (Gcd(step, count) != 1)
                step++;
            return (int)(((long)turn * step + (long)variant * count / SpawnVariantCount) % count);
        }

        private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<ICardDatabase, System.Collections.Concurrent.ConcurrentDictionary<string, List<CardEntry>>> s_spawnPools = new();

        /// <summary>변신으로 나올 수 있는 카드들. 물약이 바뀔 때마다 카드 전체를 훑으면 물약 보드 분석이 20초를 넘어(12-23) 조건마다 한 번만 찾는다.</summary>
        private static List<CardEntry> SpawnPool(ICardDatabase db, JsonElement groups) =>
            s_spawnPools.GetOrCreateValue(db).GetOrAdd(groups.GetRawText(), _ => FindSpawnPool(db, groups));

        private static List<CardEntry> FindSpawnPool(ICardDatabase db, JsonElement groups)
        {
            var constraints = groups.EnumerateArray().FirstOrDefault().GetRawText();
            var sizes = new[] { "Small", "Medium", "Large" }.Where(z => constraints.Contains($"\"{z}\"")).ToList();
            var tags = new List<string>();
            var notTags = new List<string>();
            var doc = JsonDocument.Parse(constraints).RootElement;
            var stack = new Stack<JsonElement>();
            stack.Push(doc);
            while (stack.Count > 0)
            {
                var x = stack.Pop();
                if (x.ValueKind == JsonValueKind.Object)
                {
                    if (Str(x, "$type") == "ConstraintTag" && x.TryProp("Tags", out var tl) && tl.ValueKind == JsonValueKind.Array)
                        (x.TryProp("IsNot", out var isn) && isn.ValueKind == JsonValueKind.True ? notTags : tags)
                            .AddRange(tl.EnumerateArray().Select(t => t.GetString() ?? ""));
                    foreach (var p in x.EnumerateObject()) stack.Push(p.Value);
                }
                else if (x.ValueKind == JsonValueKind.Array)
                    foreach (var y in x.EnumerateArray()) stack.Push(y);
            }
            // 정해진 카드로 바뀌는 것(블렌더 "옆 작은 아이템을 슬러시로"): 그 카드만. 예전엔 무시하고 아무 작은 아이템으로 바꿔
            // 21:12 Artzy 전 상대 보호막 실제 37,434 를 20,637 로 보고 이긴다고 했다.
            var ids = groups.EnumerateArray().Where(g => g.ValueKind == JsonValueKind.Object).SelectMany(g => Items(g, "Filters"))
                .Where(f => f.ValueKind == JsonValueKind.Object).SelectMany(f => Items(f, "Ids")).Select(x => x.GetString()).ToHashSet();
            var pool = ids.Count > 0
                ? db.All.Where(e => e.Type == "Item" && ids.Contains(e.Id)).ToList()
                : db.All
                .Where(e => e.Type == "Item" && e.StartingTier != "Legendary" && (sizes.Count == 0 || sizes.Contains(e.Size ?? "")) &&
                            tags.All(t => e.AllTags.Contains(t)) && !notTags.Any(t => e.AllTags.Contains(t)))
                .OrderBy(e => e.Id)
                .ToList();
            return pool;
        }

        /// <summary>
        /// 전투 중 변신(포션 포션 "물약 N개로 바뀐다"): 이 아이템을 끄고 그 자리에 조건에 맞는 아이템 N개를 넣는다.
        /// 무엇이 나올지는 무작위라 후보를 차례로 돌려 고른다(같은 입력엔 같은 결과).
        /// </summary>
        private void TransformInCombat(JsonElement action, Unit owner, Unit source)
        {
            if (owner.IsSkill || owner.Index < 0 || owner.Disabled ||
                !action.TryProp("SpawnContext", out var spawn) || spawn.ValueKind != JsonValueKind.Object ||
                !spawn.TryProp("Groups", out var groups) || groups.ValueKind != JsonValueKind.Array)
                return;
            var count = spawn.TryProp("Limit", out var lim) && lim.ValueKind == JsonValueKind.Object
                ? (int)Math.Round(Resolve(lim, owner, source)) : 1;
            if (count <= 0)
                return;
            var pool = SpawnPool(_sdb, groups);
            if (pool.Count == 0 || pool.Count == 1 && pool[0].Id == owner.Entry.Id)
                return;
            owner.Disabled = true;
            var at = _board.IndexOf(owner);
            // 옆 아이템이 바뀐 것이면 그 자리에 그대로 들어간다(꺼진 카드가 사이에 남으면 "인접" 효과가 끊긴다).
            var inPlace = !ReferenceEquals(owner, source) && count == 1;
            var arrived = new List<Unit>();
            for (var i = 0; i < count; i++)
            {
                // 자기 자신은 안 나온다: 후보에서 미리 빼면 처음 물약이 무엇이냐에 따라 뒤의 순서가 통째로 달라져,
                // 효과가 없는 룬 물약(무기 없음)이 수면 물약보다 전투력 +967 로 나왔다(12-23). 걸리면 그 한 번만 다른 것으로 바꾸고 뒤 순서는 그대로 둔다.
                var turn = _spawnTurn++;
                var e = pool[SpawnIndex(turn, pool.Count, SpawnVariant)];
                if (e.Id == owner.Entry.Id)
                    e = pool[SpawnIndex(turn + pool.Count / 2, pool.Count, SpawnVariant)];
                // 바뀐 것은 원래 등급을 따르되 그 카드에 없는 등급이면 가장 가까운 아래 등급(물약은 실버부터인 것도 있다).
                var tier = owner.Info.Tier ?? "Bronze";
                var ti = Array.IndexOf(CardEntry.TierOrder, tier);
                while (ti > 0 && !e.Tiers.ContainsKey(CardEntry.TierOrder[ti]))
                    ti--;
                if (ti >= 0 && !e.Tiers.ContainsKey(CardEntry.TierOrder[ti]))
                    ti = Array.FindIndex(CardEntry.TierOrder, t => e.Tiers.ContainsKey(t));
                var info = new CardInfo { TemplateId = e.Id, Name = e.Name, InternalName = e.Name, Type = "Item", Tier = ti >= 0 ? CardEntry.TierOrder[ti] : tier, Size = e.Size };
                if (Make(_sdb, info, false, at + 1 + i) is not { } unit)
                    continue;
                unit.Ammo = unit.Attr("AmmoMax");
                if (inPlace)
                    _board[at] = unit;
                else
                    _board.Insert(Math.Min(_board.Count, at + 1 + i), unit);
                _all.Add(unit);
                arrived.Add(unit);
            }
            for (var k = 0; k < _board.Count; k++)
                _board[k].Index = k;
            _damagedReactions = _selfLoss = _enemyLoss = null; // 새 카드의 반응도 보게.
            foreach (var unit in arrived)
            {
                ApplyAurasOnArrival(unit);
                // 최대 탄약을 늘리는 스킬(포수 · 비축)까지 붙인 뒤 채운다. 예전엔 붙이기 전 값으로 채워 "물약 물약"에서 나온 물약은 늘 한 번만 썼다.
                SetAmmo(unit, unit.Attr("AmmoMax"));
            }
            RefreshDynamicAuras();
            RefreshFlyingAuras();
        }

        /// <summary>
        /// 전투 중 들어온 아이템에 지금 켜진 지속 효과를 붙인다(스킬 "보호막 아이템 극대화 +", 블렌더 "슬러시는 냉각", 제 오라 "냉각이면 다중 +1").
        /// 앞의 효과가 다음 효과의 조건을 켤 수 있어(냉각 → 다중) 새로 걸리는 것이 없을 때까지 돈다. 배수 오라는 드물어 뺀다.
        /// </summary>
        private void ApplyAurasOnArrival(Unit unit)
        {
            var applied = new HashSet<(Unit Owner, int Aura, Unit Target)>();
            for (var pass = 0; pass < 3; pass++)
            {
                var before = applied.Count;
                foreach (var owner in _all)
                {
                    if (owner.Disabled)
                        continue;
                    for (var i = 0; i < owner.Auras.Count; i++)
                    {
                        var aura = owner.Auras[i];
                        if (!aura.TryProp("Action", out var action) || action.ValueKind != JsonValueKind.Object ||
                            Str(action, "$type") != "TAuraActionCardModifyAttribute" || Str(action, "Operation") == "Multiply" ||
                            Str(action, "AttributeType") is not { } attr || attr is "SellPrice" or "BuyPrice" ||
                            HasEnragedCondition(aura) || StatusNeeds(aura) is not null ||
                            action.TryProp("Target", out var where) && where.GetRawText().Contains("\"Flying\"") ||
                            // 바뀌는 오라는 RefreshDynamicAuras 가 새 카드까지 다시 계산한다(새 카드 자신의 것만 여기서 한 번 붙인다).
                            !ReferenceEquals(owner, unit) && DependsOnChanging(action) || !Prerequisites(aura, owner))
                            continue;
                        var value = Value(action, owner, owner) * (Str(action, "Operation") == "Subtract" ? -1 : 1);
                        foreach (var target in Targets(action, owner, owner))
                            if ((ReferenceEquals(owner, unit) || ReferenceEquals(target, unit)) && applied.Add((owner, i, target)))
                                target.Attrs[attr] = target.Attr(attr) + value;
                    }
                }
                if (applied.Count == before)
                    break;
            }
        }

        /// <summary>상대 능력치(알 때만, 예: 승패 예측에서 내 최대 체력). 낫 "상대 최대 체력의 k% 피해" 같은 값에 쓴다.</summary>
        private readonly IReadOnlyDictionary<string, int>? _opponent;

        public Simulation(ICardDatabase db, List<CardInfo> board, List<CardInfo> skills, CardInfo? upgrade = null,
            IReadOnlyDictionary<string, int>? player = null, IReadOnlyDictionary<string, int>? opponent = null)
        {
            _player = player ?? new Dictionary<string, int>();
            _opponent = opponent;
            _sdb = db;
            _playerRegen = _player.TryGetValue("HealthRegen", out var regen) ? regen : 0;
            if (upgrade is not null)
                _upgrade = Make(db, upgrade, false, -1);
            foreach (var card in board)
            {
                var unit = Make(db, card, false, _board.Count);
                if (unit is not null)
                    _board.Add(unit);
            }
            _all.AddRange(_board);
            foreach (var skill in skills)
            {
                var unit = Make(db, skill, true, -1);
                if (unit is not null)
                    _all.Add(unit);
            }
            // 플레이어 영웅: 한 영웅 전용 카드 중 가장 많은 영웅(공용 빼고). 검의 검 "다른 영웅 아이템마다 다중 +1"이
            // 영웅 조건을 몰라 다른 아이템 전부를 세던 것(12-20 18:44 · 18:59 실제 9회 vs 시뮬 22 · 49회 — 진 두 판을 이긴다고 봄).
            var hero = _all.Where(u => u.Entry.Heroes.Count == 1 && u.Entry.Heroes[0] != "Common")
                .GroupBy(u => u.Entry.Heroes[0]).OrderByDescending(g => g.Count()).FirstOrDefault()?.Key;
            foreach (var u in _all)
                u.PlayerHero = hero;
        }

        private static Unit? Make(ICardDatabase db, CardInfo card, bool isSkill, int index)
        {
            var entry = db.FindById(card.TemplateId) ?? db.Find(card.DisplayName) ?? db.Find(card.InternalName);
            if (entry is null)
                return null;
            var unit = new Unit
            {
                Info = card,
                Entry = entry,
                IsSkill = isSkill,
                Index = index,
                Attrs = entry.Attributes(card.Tier, card.Enchantment),
            };
            // 등급마다 쓰는 능력 · 오라만(게임 Tiers.AbilityIds · AuraIds).
            var tierIds = entry.TierIds.TryGetValue(card.Tier ?? entry.StartingTier ?? "", out var ti) ? ti : default;
            AddObjects(unit.Abilities, FastJson.Of(entry).Abilities, tierIds.Abilities);
            AddObjects(unit.Auras, FastJson.Of(entry).Auras, tierIds.Auras);
            unit.CopiesBoardTypes = unit.Auras.Any(a => a.TryProp("Action", out var ta) && ta.ValueKind == JsonValueKind.Object &&
                Str(ta, "$type") == "TAuraActionCardAddTagsBySource" && ta.TryProp("Source", out var src) && src.ValueKind == JsonValueKind.Object &&
                !(Str(src, "TargetSection") ?? "").Contains("Stash"));
            if (!unit.CopiesBoardTypes)
                unit.Tags.UnionWith(card.Tags);
            if (card.AddedTypes is { } added)
                unit.Tags.UnionWith(added);
            unit.Tags.UnionWith(entry.AllTags);
            // 가치(판매가)는 게임 값으로 시작한다: 런 중에 쌓인 가치(주판 · 가보 · 협찬 의류 · 광고판처럼 가치만큼 보호막)를 기본값으로 두면
            // 보호막이 크게 모자람(08:51 Kwispyboi 실제 96,564 vs 시뮬 34,765). 오라 전에 넣어야 "가치 × k" 오라와 "가장 낮은 가치" 대상이
            // 맞는다(전투 뒤 LiveBonus 로 더하면 광고판 보호막이 두 번 셈). 시뮬은 가치 오라를 계산하지 않으므로 게임 값이 곧 최종값이다.
            if (card.Attributes is { } liveAttrs && liveAttrs.TryGetValue("SellPrice", out var sell) && sell > 0)
                unit.Attrs["SellPrice"] = sell;
            // "Tooltip Handling" 오라는 설명문 숫자용이라 실제로는 안 걸린다: 창 "친구마다 치명타 +30%"의 aura.9 가 자기 치명타에
            // +30 을 또 더해 100%(게임이 보낸 값 60%) → 창 극대화 가속이 매번 터져 헤비 크로스보우 피해가 크게 부풂.
            // 실제 수치(Custom_* 가 아닌 속성)를 바꾸는 것만 뺀다. 전체 오차 357 → 335.
            unit.Auras.RemoveAll(a => Str(a, "InternalName") == "Tooltip Handling" &&
                a.TryProp("Action", out var ta) && Str(ta, "AttributeType") is { } at && !at.StartsWith("Custom_", StringComparison.Ordinal));
            if (card.Enchantment is not null && FastJson.Of(entry).Enchantments is { } enchants &&
                enchants.TryGetProperty(card.Enchantment, out var ench) && ench.ValueKind == JsonValueKind.Object)
            {
                if (ench.TryProp("Abilities", out var a)) AddObjects(unit.Abilities, a);
                if (ench.TryProp("Auras", out var u)) AddObjects(unit.Auras, u);
                if (ench.TryProp("Tags", out var t) && t.ValueKind == JsonValueKind.Array)
                    unit.Tags.UnionWith(t.EnumerateArray().Select(x => x.GetString() ?? ""));
                if (ench.TryProp("HiddenTags", out var h) && h.ValueKind == JsonValueKind.Array)
                    unit.Tags.UnionWith(h.EnumerateArray().Select(x => x.GetString() ?? ""));
            }
            // 끝낸 퀘스트 보상(능력치 · 능력). 진행은 카드 속성 Quest_N 으로 온다.
            foreach (var quest in ItemQuests.Of(entry).Where(q => q.Done(card)))
            {
                JsonElement reward = quest.Reward;
                if (reward.ValueKind != JsonValueKind.Object)
                    continue;
                if (reward.TryProp("Tiers", out var rt) && rt.ValueKind == JsonValueKind.Object &&
                    rt.TryGetProperty(card.Tier ?? entry.StartingTier ?? "Bronze", out var tierReward) &&
                    tierReward.TryProp("Attributes", out var ra) && ra.ValueKind == JsonValueKind.Object)
                    foreach (var p in ra.EnumerateObject().Where(p => p.Value.ValueKind == JsonValueKind.Number))
                        unit.Attrs[p.Name] = p.Value.GetDouble();
                if (reward.TryProp("Abilities", out var qa)) AddObjects(unit.Abilities, qa);
                if (reward.TryProp("Auras", out var qu)) AddObjects(unit.Auras, qu);
                if (reward.TryProp("HiddenTags", out var qh) && qh.ValueKind == JsonValueKind.Array)
                    unit.Tags.UnionWith(qh.EnumerateArray().Select(x => x.GetString() ?? ""));
            }
            unit.Ammo = unit.Attr("AmmoMax");
            if (unit.Ammo > 0)
                unit.Attrs["Ammo"] = unit.Ammo;
            return unit;
        }

        private static void AddObjects(List<JsonElement> list, JsonElement? owner, IReadOnlySet<string>? only = null)
        {
            if (owner is { ValueKind: JsonValueKind.Object } o)
                foreach (var ability in o.EnumerateObject().Where(p => only is null || only.Contains(p.Name)).Select(p => p.Value).Where(v => v.ValueKind == JsonValueKind.Object))
                    list.AddRange(SplitOr(ability));
        }

        /// <summary>
        /// "A 또는 B 일 때"(TTriggerOr, 예: "아이템을 쓰거나 극대화가 터질 때") 능력을 조건마다 하나씩으로 나눈다.
        /// 나머지 조건 · 행동은 그대로 두고 Trigger 만 바꾼 복사본.
        /// </summary>
        private static JsonElement[] SplitOr(JsonElement ability) => ability.Split(static ability =>
        {
            if (!ability.TryProp("Trigger", out var trigger) || trigger.ValueKind != JsonValueKind.Object ||
                Str(trigger, "$type") != "TTriggerOr" ||
                !trigger.TryProp("Triggers", out var subs) || subs.ValueKind != JsonValueKind.Array)
                return new[] { ability };
            return subs.EnumerateArray().Select(sub => FastJson.Object(ability.EnumerateObject()
                .Select(p => p.Name == "Trigger" ? p with { Value = sub } : p))).ToArray();
        });

        public BattleResult Execute(double seconds)
        {
            if (_board.Count == 0 && _all.Count == 0)
                return BattleResult.Empty;

            // 고르는 순간 적용되는 영구 강화(이벤트 선택지).
            if (_upgrade is not null)
                foreach (var ability in _upgrade.Abilities.Where(IsUpgradeAbility))
                    Execute(ability, _upgrade, _upgrade, 0);

            ApplyStove();
            EnchantAtStart();
            ApplyAuras();
            ApplyLiveAttributes();
            if (s_settleLive)
                RefreshDynamicAuras();
            foreach (var unit in _board)
                SetAmmo(unit, unit.Attr("AmmoMax"));
            _running = true;

            // 전투 시작 효과. 효과가 능력을 붙이거나(홀로그램 영사기 …) 카드를 바꿀 수 있어 목록을 복사해 돈다:
            // 예전엔 "목록이 바뀜" 예외로 상대 시뮬 전체가 빈 결과가 됐다(09:12 eclipse114514 상대 피해 0 → 이긴다고 오판).
            foreach (var unit in _all.ToList())
                foreach (var ability in unit.Abilities.ToList())
                    if (TriggerType(ability) == "TTriggerOnFightStarted" && Prerequisites(ability, unit))
                        Execute(ability, unit, unit, 0);

            // 부활: "처음 쓰러질 때" 회복하는 카드(TTriggerOnPlayerDied + 부활 회복/회복). 승패 예측이 체력을 따라갈 때 쓴다.
            var revives = new List<double>();
            foreach (var unit in _all)
            {
                var heal = unit.Abilities
                    .Where(a => TriggerType(a) == "TTriggerOnPlayerDied" && a.TryProp("Action", out var act) &&
                                act.ValueKind == JsonValueKind.Object && Str(act, "$type") is "TActionPlayerReviveHeal" or "TActionPlayerHeal")
                    .Select(a => a.GetProperty("Action"))
                    .ToList();
                if (heal.Count > 0)
                    revives.Add(heal.Max(a => Math.Max(Value(a, unit, unit), unit.Attr("HealAmount"))));
            }

            // "체력이 절반 아래일 때" 보호막·회복: 승패 예측이 체력을 따라가며 쓴다.
            var lowHealth = new List<(double, double, bool)>();
            foreach (var unit in _all)
            {
                foreach (var ability in unit.Abilities)
                {
                    if (TriggerType(ability) != "TTriggerOnPlayerAttributeChanged" ||
                        Str(ability.GetProperty("Trigger"), "AttributeType") != "Health" ||
                        !ability.TryProp("Action", out var act) || act.ValueKind != JsonValueKind.Object ||
                        Str(act, "$type") is not ("TActionPlayerShieldApply" or "TActionPlayerHeal") ||
                        HealthThreshold(ability) is not { } fraction)
                        continue;
                    var once = ability.TryProp("Prerequisites", out var pre) && pre.ValueKind == JsonValueKind.Array &&
                               pre.EnumerateArray().Any(p => Str(p, "$type") == "TPrerequisiteCardCount");
                    lowHealth.Add((fraction, Value(act, unit, unit), once));
                }
            }

            var damageCurve = new List<double> { 0 };
            var sustainCurve = new List<double> { 0 };
            var shieldCurve = new List<double> { 0 };
            var controlCurve = new List<double> { 0 };
            var statusCurve = new List<(double, double, double, double, double)> { default };
            double nextPoison = 1, nextBurn = 0.5, nextSample = 1;
            _end = seconds;
            var sandstorm = false;
            // 템포 카드(템포 · 템포 참조 태그 또는 템포 비용)가 하나라도 있으면 1초마다 템포가 1씩 저절로 찬다. 게임 데이터 "Base Tempo Gain
            // Cooldown Effect": 템포 카드가 없는 플레이어만 막는다. 기록: 카드로 얻은 것보다 많이 쓴 전투가 172건 중 58건(많아야 초당 1),
            // 아케이드 기계 다중(10마다 +1)도 "카드 획득 + 초"와 13건 중 10건 일치(12-24).
            var tempoUser = _all.Any(u => u.Tags.Contains("Tempo") || u.Tags.Contains("TempoReference") || u.Attr("TempoCost") > 0);
            double nextTempo = 1;
            for (var time = Step; time <= seconds + 1e-9; time += Step)
            {
                _time = time;
                RunPendingCasts(time);
                RunDeferred(time);
                ApplyIncoming(time);
                ApplyEnemyUses(time);
                ApplyHealthLoss(time);
                ApplyEnemyHits(time);
                if (_enraged && time + 1e-9 >= _enragedUntil)
                    EndEnrage();
                if (tempoUser && time + 1e-9 >= nextTempo)
                {
                    nextTempo += 1;
                    GainTempo(1, 0);
                }
                // 지난 프레임까지 걸린 독 · 화상으로 "중독이면" 오라를 켠다(같은 프레임에 쓰는 아이템은 아직 못 받는다).
                if (_statusAuras.Count > 0)
                    ApplyStatusAuras();
                if (_versusAuras.Count > 0)
                    ApplyVersusAuras();
                // 모래폭풍이 시작될 때(30초, 버텨내기 …).
                if (!sandstorm && time + 1e-9 >= _stormAt)
                {
                    sandstorm = true;
                    if ((_board.FirstOrDefault() ?? _all.FirstOrDefault()) is { } anyone)
                        FireTrigger("TTriggerOnSandstorm", anyone, 0);
                }
                // 인덱스로 돈다: 전투 중 변신(포션 포션)이 보드에 아이템을 넣어도 안전하게, 프레임마다 목록을 복사하지 않게(속도).
                for (var ui = 0; ui < _board.Count; ui++)
                {
                    var unit = _board[ui];
                    var cooldown = unit.Cooldown;
                    if (cooldown <= 0 || unit.Attr("CooldownDisabled") > 0 || unit.Disabled)
                        continue;
                    var frozen = unit.FreezeLeft > 0;
                    if (frozen)
                    {
                        // 얼어 있으면 대기가 멈춘다(게임: Freeze 값을 프레임마다 50ms 씩 깎고 그동안 대기 진행 0).
                        unit.FreezeLeft = Math.Max(0, unit.FreezeLeft - Step);
                        // 하지만 쓰이는 검사는 그대로(BazaarCardDealer: 진행량만 0, "대기 <= 0 이면 쓴다"는 얼어도 본다):
                        // 충전으로 다 찬 아이템은 얼어 있어도 쓰인다.
                        if (double.IsNaN(unit.Remaining) || unit.Remaining > 1e-6)
                        {
                            unit.HasteLeft = Math.Max(0, unit.HasteLeft - Step);
                            unit.SlowLeft = Math.Max(0, unit.SlowLeft - Step);
                            continue;
                        }
                    }
                    var rate = frozen ? 0 : unit.SlowLeft > 0 ? 0.5 : 1.0;
                    if (unit.HasteLeft > 0)
                        rate *= 2;
                    unit.HasteLeft = Math.Max(0, unit.HasteLeft - Step);
                    unit.SlowLeft = Math.Max(0, unit.SlowLeft - Step);
                    // 게임 규칙(BazaarCardDealer.CalculateCooldownAdjustmentAmountPerCombatSimFrame):
                    // 50ms 프레임마다 50 × 가속2 × 감속0.5 만큼 차되, 한 프레임에 CooldownMax/20 을 넘지 않는다
                    // → 가속을 받아도, 대기시간을 아무리 줄여도 한 아이템은 1초에 한 번까지만 쓰인다.
                    if (double.IsNaN(unit.Remaining))
                        unit.Remaining = cooldown;
                    // 대기가 줄면(마법 융단 "극대화할 때 −1초" …) 남은 대기도 같은 만큼 준다: 기록 23건에서 이쪽이 더 맞음
                    // (양탄자 실제 80회 · 줄이기 90 · 최대치로 자르기만 64). 늘어날 때는 남은 값을 그대로 둔다.
                    if (!double.IsNaN(unit.LastCooldown) && cooldown < unit.LastCooldown)
                        // 대기가 줄면 남은 대기도 같은 만큼 뺀다. 12-19 기록이 늘어 다시 비교(극대화 시작값 0.3 · TriggerTarget 수정 뒤):
                        // 마법 융단 실제 316 — 빼기 324(판별 오차 62) · 비율 250(86) · 자르기 214(104), 전체 사용 ±1 2632 → 2643, 승패 예측 +1.
                        // 17:01 Jules 전 융단 실제 7 vs 비율 4 (편지 칼 극대화 2번에 대기 7 → 5초, 5초째에 바로 써야 함).
                        unit.Remaining = s_cdMode == "sub" ? unit.Remaining - (unit.LastCooldown - cooldown) : s_cdMode == "clip" ? unit.Remaining : unit.Remaining * cooldown / unit.LastCooldown;
                    unit.LastCooldown = cooldown;
                    unit.Remaining = Math.Min(unit.Remaining, cooldown);
                    unit.Remaining -= Math.Min(Step * 1000 * rate, cooldown / 20);
                    if (unit.Remaining > 1e-6)
                        continue;
                    if (unit.Attr("AmmoMax") > 0 && unit.Ammo < 1)
                    {
                        unit.Remaining = 0;
                        continue;
                    }
                    // 같은 아이템은 직전 사용 뒤 0.5초가 지나야 다시 쓰인다(충전이 몰려도): 용 날개 "화상할 때 충전 2초"가 0.05초 간격으로
                    // 연달아 쓰여 짧은 전투에서 실제 12 · 8 · 9 vs 시뮬 17 · 11 · 15. 전체 기록 0초 오차 731 → 0.5초 719(±1 1595 → 1599), 예측 158/170 같음.
                    if (time - unit.LastUse < MinUseGap - 1e-9)
                    {
                        unit.Remaining = 0;
                        continue;
                    }
                    unit.LastUse = time;
                    // 쓰이면 남은 대기를 최대치로 되돌린다(넘친 만큼은 버려진다).
                    unit.Remaining = cooldown;
                    // "아이템을 쓰기 전에"(개구리 골짜기 …): 쓰는 효과보다 먼저.
                    FireTrigger("TTriggerOnBeforeItemUsed", unit, 0);
                    // 다중 횟수는 탄약을 쓰기 전 값으로(잠수 추 "탄약만큼 다중": 실제 6+5+4+3 = 18).
                    var multicast = Math.Max(1, (int)Math.Round(unit.Attr("Multicast")));
                    if (unit.Attr("AmmoMax") > 0)
                    {
                        SetAmmo(unit, unit.Ammo - 1);
                        AttributeChanged(unit, "Ammo", gain: false, 0);
                    }
                    Fire(unit, multicast);
                }

                if (time + 1e-9 >= nextPoison)
                {
                    nextPoison += 1;
                    Add("독 피해", _oppPoison);
                    if (_oppPoison > 0)
                        _hitTimes.Add(new HitTime(time, true));
                    // 내가 나에게 건 독도 피해를 받은 것. 상대가 건 독과는 한 번에 들어온다(같은 초에 두 번 세지 않는다).
                    if (_selfPoison > 0 && Math.Abs(_enemyPoisonTick - time) > Step / 2)
                        OnDamaged();
                    Add("재생 회복", _selfRegen + _playerRegen);
                    Add("자해 독", _selfPoison);
                }
                if (time + 1e-9 >= nextBurn)
                {
                    nextBurn += 0.5;
                    Add("화상 피해", _oppBurn);
                    if (_oppBurn > 0)
                        _hitTimes.Add(new HitTime(time, false));
                    // 게임 모드 BurnDecrementByAsPercentage 3: 피해를 줄 때마다 연소가 3%씩 준다(옛 규칙은 1씩; 올림, 최소 1).
                    _oppBurn = Math.Max(0, _oppBurn - Math.Max(1, Math.Ceiling(_oppBurn * BurnDecay)));
                    StatusChanged(burn: true);
                }
                if (time + 1e-9 >= nextSample)
                {
                    nextSample += 1;
                    damageCurve.Add(Get("피해") + Get("독 피해") + Get("화상 피해"));
                    sustainCurve.Add(Get("보호막") + (Get("회복") - _lifestealWaste) + Get("재생 회복") - Get("자해 독"));
                    shieldCurve.Add(Get("보호막"));
                    statusCurve.Add((Get("화상 피해"), Get("독 피해"), Get("화상"), Get("독"), (Get("회복") - _lifestealWaste)));
                    controlCurve.Add(Get("빙결") + Get("감속") / 2);
                }
            }

            var damage = Get("피해") + Get("독 피해") + Get("화상 피해");
            return new BattleResult
            {
                Totals = new Dictionary<string, double>(_totals),
                DamageByCard = new Dictionary<string, double>(_byCard),
                AllDamageByCard = AllByCard(),
                HitsByCard = new Dictionary<string, int>(_hits),
                UsesByCard = new Dictionary<string, int>(_uses),
                CastsByCard = new Dictionary<string, int>(_casts),
                Revives = revives,
                Guards = _guards.ToList(),
                LowHealth = lowHealth,
                TotalDamage = damage,
                // 버티기는 최대 체력까지만 친다: 흡혈처럼 큰 회복도 받은 피해 이상은 쓸모가 없다(체력은 최대치를 못 넘는다).
                Sustain = Math.Min(Get("보호막") + (Get("회복") - _lifestealWaste) + Get("재생 회복") - Get("자해 독"), SustainCap),
                Control = Get("빙결") + Get("감속") / 2,
                Unsupported = _unsupported.OrderBy(x => x).ToList(),
                DamageBySecond = damageCurve,
                SustainBySecond = sustainCurve,
                ShieldBySecond = shieldCurve,
                StatusBySecond = statusCurve,
                ControlBySecond = controlCurve,
                ControlEvents = _controlEvents.ToList(),
                UseTimes = _useTimes.ToList(),
                HitTimes = _hitTimes,
                StormAt = _stormAt,
                ReactsToHits = _all.Any(u => u.Abilities.Any(IsDamagedReaction)),
                UseFastest = _useFastest.ToList(),
                UseTags = _useTags.ToList(),
                HasteTimes = _hasteTimes.ToList(),
                ReactsToEnemy = _all.Any(u => u.Abilities.Any(a => TriggerType(a) is "TTriggerOnItemUsed" or "TTriggerOnCardAttributeChanged" &&
                    a.TryProp("Trigger", out var tr) && tr.TryProp("Subject", out var sj) && sj.ValueKind == JsonValueKind.Object &&
                    (Str(sj, "TargetSection") ?? "").Contains("Opponent"))),
                ReactsToHealth = _all.Any(u => u.Abilities.Concat(u.Auras).Any(a =>
                    (TriggerType(a) == "TTriggerOnPlayerAttributeChanged" && a.GetProperty("Trigger").TryProp("AttributeType", out var at) && at.ValueKind == JsonValueKind.String && at.GetString() == "Health") ||
                    HealthThreshold(a) is not null || VersusCondition(a) is not null)),
            };
        }

        /// <summary>극대화 기대 배율: 극대화하면 2배(GameRules.CritPercentMultiplier 200%)이므로 1 + 확률.</summary>
        private static double StatusCritFactor(Unit owner, bool use) => 1 + (CritFactor(owner, use) - 1) * StatusCrit;

        private static double CritFactor(Unit owner, bool use) =>
            use ? 1 + Math.Clamp(owner.Attr("CritChance"), 0, 100) / 100.0 : 1;

        /// <summary>
        /// 피해 극대화 기대 배율: 게임은 (CritPercentMultiplier 200 + DamageCritBonus)% 를 곱한다(BazaarCardEffectAttribute).
        /// 커틀러스 "극대화 피해 2배"(DamageCrit +100)는 극대화하면 3배 — 12-19 14:42 커틀러스 8개 실제 한 방 80 · 극대화 240,
        /// 2배로만 세던 때 시뮬 3302 vs 실제 4640.
        /// </summary>
        private static double DamageCritFactor(Unit owner, bool use) =>
            use ? 1 + Math.Clamp(owner.Attr("CritChance"), 0, 100) / 100.0 * (s_noCritBonus ? 1 : 1 + Math.Max(0, owner.Attr("DamageCrit")) / 100.0) : 1;
        private static readonly bool s_noCritBonus = Environment.GetEnvironmentVariable("NOCRITBONUS") == "1";

        private double Get(string key) => _totals.TryGetValue(key, out var v) ? v : 0;

        /// <summary>카드별 직접 피해(설명·디버그용).</summary>
        private readonly Dictionary<string, double> _byCard = new();
        private readonly Dictionary<string, double> _burnByCard = new();
        private readonly Dictionary<string, double> _poisonByCard = new();

        /// <summary>직접 피해 + 화상 · 독 피해를 건 양의 비율로 나눈 몫.</summary>
        private Dictionary<string, double> AllByCard()
        {
            var all = new Dictionary<string, double>(_byCard);
            void Share(Dictionary<string, double> applied, double total)
            {
                var sum = applied.Values.Sum();
                if (sum <= 0 || total <= 0)
                    return;
                foreach (var (card, amount) in applied)
                    all[card] = all.GetValueOrDefault(card) + total * amount / sum;
            }
            Share(_burnByCard, Get("화상 피해"));
            Share(_poisonByCard, Get("독 피해"));
            return all;
        }
        private readonly Dictionary<string, int> _hits = new();
        private readonly Dictionary<string, int> _uses = new();
        private readonly Dictionary<string, int> _casts = new();
        private int _forcing;
        private double _time, _end;

        /// <summary>병에 담긴 토네이도가 연 모래폭풍 시각. 안 열었으면 30초.</summary>
        private double _stormAt = SandstormStart;
        private readonly List<(double, double, double)> _guards = new();

        /// <summary>버티기 상한: 내 최대 체력(모르면 500).</summary>
        /// <summary>상대 최대 체력을 모를 때(배치 비교 등)의 어림값: 내 최대 체력과 비슷하다고 본다.</summary>
        private double OpponentHealthGuess => _player.TryGetValue("HealthMax", out var hp) && hp > 0 ? hp : 0;

        // ───── 분노(Rage) ─────
        // 분노가 최대치(RageMax, 영웅 75 · 몬스터 데이터 기본 50)에 차면 격노(EnragedDurationMax, 기본 5초)가 되고 분노는 0으로.
        // 격노 동안 "격노 중" 오라가 켜지고, 시작 · 끝에 TTriggerOnPlayerEnraged · TTriggerOnPlayerEnrageEnded 가 걸린다.
        private double _rage;

        /// <summary>"수치가 바뀔 때" 반응이 볼 바뀐 양(TReferenceValueAttributeChange).</summary>
        private double _lastChange;
        private double _tempo;
        private double _enragedUntil = -1;
        private bool _enraged;
        private readonly List<(Unit Owner, JsonElement Action, string Attr, List<(Unit Target, double Value)> Applied)> _enragedAuras = new();
        /// <summary>분노 최대치: 플러그인이 보낸 값(RageMax), 없으면 영웅 75 · 몬스터 50(예측 쪽에서 넘긴다).
        /// 영웅마다 다르다(아이템으로 늘어남): 00:54 RyoNub 은 100 근처(분노 100 모아 끝에 한 번 격노),
        /// 01:04 Alreon 은 70 이하(8초 전에 격노해 전투 도끼 +120 피해 · 대기 −4초). 둘 다 맞는 75.</summary>
        private double RageMax => _player.TryGetValue("RageMax", out var m) && m > 0 ? m : 75;
        private double EnragedSeconds => (_player.TryGetValue("EnragedDurationMax", out var d) && d > 0 ? d : 5000) / 1000.0;

        private static bool IsEnragedCondition(JsonElement pre) =>
            Str(pre, "$type") == "TPrerequisitePlayer" && pre.TryProp("Subject", out var who) &&
            who.ValueKind == JsonValueKind.Object && Str(who, "TargetMode") != "Opponent" &&
            who.TryProp("Conditions", out var c) && c.ValueKind == JsonValueKind.Object && Str(c, "Attribute") == "Enraged";

        private static bool HasEnragedCondition(JsonElement aura) =>
            aura.TryProp("Prerequisites", out var pres) && pres.ValueKind == JsonValueKind.Array &&
            pres.EnumerateArray().Any(IsEnragedCondition);

        /// <summary>"내가 X를 얻을 때"(TTriggerOnPlayerAttributeChanged, Gain): 손목 칼날 "분노를 얻을 때마다 극대화 +20%".</summary>
        private void PlayerGained(string attribute, int depth)
        {
            if (depth >= MaxDepth)
                return;
            var ready = new List<(JsonElement Ability, Unit Unit)>();
            foreach (var unit in _all.Where(u => !u.Disabled))
                foreach (var ability in unit.Abilities)
                {
                    if (TriggerType(ability) != "TTriggerOnPlayerAttributeChanged" || !ability.TryProp("Trigger", out var trig) ||
                        Str(trig, "AttributeType") != attribute || (Str(trig, "ChangeType") ?? "Gain") != "Gain")
                        continue;
                    if (trig.TryProp("Subject", out var subject) && subject.ValueKind == JsonValueKind.Object &&
                        (Str(subject, "TargetMode") ?? "Self") != "Self")
                        continue;
                    if (Prerequisites(ability, unit))
                        ready.Add((ability, unit));
                }
            foreach (var (ability, unit) in ready)
                Execute(ability, unit, unit, depth + 1);
        }

        private void GainTempo(double gain, int depth)
        {
            _tempo += gain;
            Add("템포", gain);
            if (gain > 0)
            {
                _lastChange = gain;
                PlayerGained("Tempo", depth);
            }
            RefreshDynamicAuras();
        }

        private const double BurnDecay = 0.03;

        private void GainRage(double amount, int depth)
        {
            if (amount <= 0)
                return;
            var anyone = _board.FirstOrDefault() ?? _all.FirstOrDefault();
            // 격노 중에는 분노가 쌓이지 않고 "분노를 얻을 때"도 안 걸린다(따로 "격노 중 분노를 얻을 때"만):
            // 실제 기록의 카르녹의 분노 RageAdded 가 08:26 · 08:28 · 08:29 모두 정확히 100(최대치)에서 멈춤.
            // 격노 중에도 걸던 때 꿀오소리("분노를 얻으면 충전 1초")가 8 · 9 · 8회(실제 5 · 6 · 6).
            if (_enraged)
            {
                if (anyone is not null)
                    FireTrigger("TTriggerOnPlayerRagedWhileEnraged", anyone, depth);
                return;
            }
            // 넘친 분노는 버려진다(최대치까지만 얻음).
            amount = Math.Min(amount, Math.Max(0, RageMax - _rage));
            Add("분노", amount);
            _lastChange = amount;
            PlayerGained("Rage", depth);
            _rage += amount;
            if (_rage + 1e-9 < RageMax)
                return;
            _rage = 0;
            _enraged = true;
            _enragedUntil = _time + EnragedSeconds;
            Add("격노", EnragedSeconds);
            foreach (var (owner, action, attr, applied) in _enragedAuras)
            {
                var value = Value(action, owner, owner);
                foreach (var target in Targets(action, owner, owner).ToList())
                {
                    target.Attrs[attr] = target.Attr(attr) + value;
                    applied.Add((target, value));
                }
            }
            if (anyone is not null)
                FireTrigger("TTriggerOnPlayerEnraged", anyone, depth);
        }

        /// <summary>
        /// "적 · 내가 중독/화상이면" 오라(가시 발톱 "적이 중독이면 다중 +1", "내가 중독이면 다중 +1"): 처음엔 꺼 두고
        /// 실제로 그 상태가 된 다음 프레임부터 켠다. 예전엔 독을 거는 카드만 있으면 처음부터 켜서 14:32 가시 발톱 실제 2 vs 시뮬 6
        /// (실제 기록: 다중이 5초 첫 사용 뒤에 1 → 3).
        /// </summary>
        private readonly List<(Unit Owner, JsonElement Aura, JsonElement Action, string Attr, List<(bool Opponent, string Status)> Needs, bool On)> _statusAuras = new();

        private static List<(bool Opponent, string Status)>? StatusNeeds(JsonElement aura)
        {
            if (!aura.TryProp("Prerequisites", out var pres) || pres.ValueKind != JsonValueKind.Array)
                return null;
            List<(bool, string)>? needs = null;
            foreach (var pre in pres.EnumerateArray())
            {
                if (Str(pre, "$type") == "TPrerequisitePlayer" && pre.TryProp("Subject", out var who) && who.ValueKind == JsonValueKind.Object &&
                    who.TryProp("Conditions", out var c) && c.ValueKind == JsonValueKind.Object &&
                    Str(c, "Attribute") is "Poison" or "Burn" && Str(c, "ComparisonOperator") is "GreaterThan" or "GreaterThanOrEqual" &&
                    Num(c, "ComparisonValue") <= 0)
                    (needs ??= new()).Add((Str(who, "TargetMode") == "Opponent", Str(c, "Attribute")!));
            // 상대 상태는 상대 보드(자해 독 …)로도 생겨 내 시뮬만으론 모른다: 내 상태 조건이 있을 때만 미룬다
            // (상대 조건까지 미루면 옛 전투 마법 융단 오차 3 → 10 — 바실리스크 송곳니 "적 중독이면 극대화"가 5초까지 꺼짐).
            if (needs is not null && needs.All(n => n.Item1))
                return null;
            }
            return needs;
        }

        private Dictionary<string, bool>? _appliesToOpponent;

        /// <summary>내 카드 중 상대에게 독/화상을 거는 것이 있는지. 없으면 상대 상태는 상대 쪽(자해 독 …)에 달려 모르므로 예전처럼 켠다.</summary>
        private bool AppliesToOpponent(string status)
        {
            _appliesToOpponent ??= new Dictionary<string, bool>();
            if (_appliesToOpponent.TryGetValue(status, out var known))
                return known;
            var type = "TActionPlayer" + status + "Apply";
            var any = _all.Any(u => u.Abilities.Any(a => a.TryProp("Action", out var act) && act.ValueKind == JsonValueKind.Object &&
                Str(act, "$type") == type && act.TryProp("Target", out var t) && t.ValueKind == JsonValueKind.Object && Str(t, "TargetMode") == "Opponent"));
            return _appliesToOpponent[status] = any;
        }

        private bool StatusNow(bool opponent, string status) => (opponent, status) switch
        {
            (true, "Poison") => !AppliesToOpponent("Poison") || Get("독") > 0,
            (true, "Burn") => !AppliesToOpponent("Burn") || Get("화상") > 0,
            (false, "Poison") => _selfPoison > 0 || Get("자해 독") > 0,
            _ => true, // 내 화상은 따로 세지 않는다: 예전처럼 켜 둔다.
        };

        private void ApplyStatusAuras()
        {
            for (var i = 0; i < _statusAuras.Count; i++)
            {
                var (owner, aura, action, attr, needs, on) = _statusAuras[i];
                if (on || owner.Disabled || !needs.All(n => StatusNow(n.Opponent, n.Status)) || !Prerequisites(aura, owner))
                    continue;
                var value = Value(action, owner, owner);
                if (Str(action, "Operation") == "Subtract")
                    value = -value;
                foreach (var target in Targets(action, owner, owner).ToList())
                    target.Attrs[attr] = target.Attr(attr) + value;
                _statusAuras[i] = (owner, aura, action, attr, needs, true);
            }
        }

        /// <summary>
        /// "내 체력이 상대보다 적은 동안"(필사적인 타격 극대화 +20%, 버서커 무기 대기 −%, 재빈 곡궁 "많으면 다중 +1") 오라.
        /// 이 조건을 몰라 늘 켜 두던 때, 12-23 Dooltron 전 극대화가 14% 가 아니라 34% 로 시작해 올리 · 융단이 눈덩이처럼 커졌다
        /// (융단 실제 2회 vs 시뮬 7, 룬 단검 피해 711 vs 3,737).
        /// </summary>
        private readonly List<(Unit Owner, JsonElement Aura, JsonElement Action, string Attr, List<(Unit Target, double Value)> Applied)> _versusAuras = new();

        /// <summary>전제 가운데 양쪽 지금 체력을 견주는 것(없으면 null).</summary>
        private static JsonElement? VersusCondition(JsonElement ability)
        {
            if (!ability.TryProp("Prerequisites", out var pres) || pres.ValueKind != JsonValueKind.Array)
                return null;
            foreach (var pre in pres.EnumerateArray())
                if (IsVersus(pre))
                    return pre;
            return null;
        }

        private static bool IsVersus(JsonElement pre) =>
            Str(pre, "$type") == "TPrerequisitePlayer" && pre.TryProp("Subject", out var who) && who.ValueKind == JsonValueKind.Object &&
            who.TryProp("Conditions", out var c) && c.ValueKind == JsonValueKind.Object && Str(c, "Attribute") == "Health" &&
            c.TryProp("ComparisonValue", out var v) && v.ValueKind == JsonValueKind.Object && Str(v, "AttributeType") == "Health";

        /// <summary>양쪽 체력 비교. 체력 곡선이 없으면(배치 계산) 둘 다 가득으로, 상대를 모르면 나와 같다고 본다(더 적지도 많지도 않음).</summary>
        private bool VersusHolds(JsonElement pre)
        {
            pre.TryProp("Subject", out var who);
            who.TryProp("Conditions", out var c);
            c.TryProp("ComparisonValue", out var v);
            double Health(bool opponent)
            {
                var mine = _player.TryGetValue("HealthMax", out var hp) && hp > 0 ? hp : 1;
                var full = !opponent ? mine : _opponent is not null && _opponent.TryGetValue("HealthMax", out var them) && them > 0 ? them : mine;
                return full * HealthAt(opponent ? EnemyHealth : SelfHealth, _time);
            }
            var other = v.TryProp("Target", out var t) && t.ValueKind == JsonValueKind.Object && Str(t, "TargetMode") == "Opponent";
            return Compare(Health(Str(who, "TargetMode") == "Opponent"), Str(c, "ComparisonOperator"), Health(other));
        }

        /// <summary>체력이 뒤집히면 켜고 끈다.</summary>
        private void ApplyVersusAuras()
        {
            foreach (var (owner, aura, action, attr, applied) in _versusAuras)
            {
                var on = !owner.Disabled && Prerequisites(aura, owner);
                if (on == applied.Count > 0)
                    continue;
                if (on)
                {
                    var value = Value(action, owner, owner);
                    if (Str(action, "Operation") == "Subtract")
                        value = -value;
                    foreach (var target in Targets(action, owner, owner).ToList())
                    {
                        target.Attrs[attr] = target.Attr(attr) + value;
                        applied.Add((target, value));
                    }
                }
                else
                {
                    foreach (var (target, value) in applied)
                        target.Attrs[attr] = target.Attr(attr) - value;
                    applied.Clear();
                }
            }
        }

        private void EndEnrage()
        {
            _enraged = false;
            foreach (var (_, _, attr, applied) in _enragedAuras)
            {
                foreach (var (target, value) in applied)
                    target.Attrs[attr] = target.Attr(attr) - value;
                applied.Clear();
            }
            if ((_board.FirstOrDefault() ?? _all.FirstOrDefault()) is { } anyone)
                FireTrigger("TTriggerOnPlayerEnrageEnded", anyone, 0);
        }

        /// <summary>한 타 피해 상한: 상대 최대 체력(알면), 아니면 내 최대 체력 × 2(최소 2000).</summary>
        private double OverkillCap =>
            _opponent is not null && _opponent.TryGetValue("HealthMax", out var them) && them > 0 ? them
            : Math.Max(2000, (_player.TryGetValue("HealthMax", out var me) ? me : 0) * 2.0);

        /// <summary>
        /// 버티기 상한: 최대 체력 + 전투 중 받을 것으로 보는 피해. 회복은 맞은 만큼 다시 채울 수 있으므로 최대 체력에서 끊지 않는다.
        /// 받는 피해는 추천 계산이 넣어 둔 <see cref="BattleSimulator.ExpectedIncomingKey"/>(상대 보드를 알면 그 30초 피해),
        /// 모르면 최대 체력만큼 맞는다고 본다(쓰러지기 전까지 받는 양).
        /// </summary>
        private double SustainCap
        {
            get
            {
                var hp = _player.TryGetValue("HealthMax", out var h) && h > 0 ? h : 500;
                var incoming = _player.TryGetValue(ExpectedIncomingKey, out var inc) && inc > 0 ? inc : hp;
                return hp + incoming;
            }
        }

        /// <summary>
        /// 흡혈은 버티기로 절반만 친다: 첫 타들은 체력이 거의 찬 때라 헛돌고, 쓰러지기 직전 한 타는 늦는다(12-23 4일차: 시뮬 회복 523, 실제로는 상대 피해가
        /// 최대 체력만큼 들어간 10.6초에 쓰러짐). 플레이어전 366건: 예측 로그우도 −166.1 → −162.4, 전투력 점수 −184.1 → −182.7(적중 275 → 277).
        /// 화면에 보이는 "회복" 합계는 그대로 둔다.
        /// </summary>
        private const double LifestealWaste = 0.5;
        private double _lifestealWaste;

        private void Add(string key, double value)
        {
            if (value != 0)
                _totals[key] = Get(key) + value;
        }

        // ───────────────────────── 지속 효과(패시브·스킬) ─────────────────────────

        /// <summary>지속 효과를 전투 전에 한 번 적용한다. 원래 수치로 모두 계산한 뒤 더하고(Add), 그다음 곱한다(Multiply).</summary>
        private static readonly string[] LiveHigher =
        {
            "DamageAmount", "PoisonApplyAmount", "BurnApplyAmount", "ShieldApplyAmount", "HealAmount", "RegenApplyAmount",
            "CritChance", "Multicast", "AmmoMax", "HasteAmount", "SlowAmount", "FreezeAmount", "ChargeAmount", "Lifesteal",
            "PercentSlowReduction", "PercentFreezeReduction",
            // 가열 · 냉각 상태(밥솥 "가열된 아이템 가속")는 런 중에 붙는다: 게임 값을 읽지 않으면 대상이 없어 밥솥이 헛돎(Muzhou 버터 21 vs 15).
            "Heated", "Chilled",
        };

        /// <summary>
        /// 런 중 얻은 영구 강화(Calibrate 가 구한 LiveBonus)를 더한다. 자리 효과는 이 배치의 오라로 이미 계산됐다.
        /// </summary>
        private void ApplyLiveAttributes()
        {
            var stove = UseStove && t_stove is not null;
            foreach (var unit in _all)
            {
                if (unit.Info.LiveBonus is not { Count: > 0 } bonus)
                    continue;
                foreach (var (key, value) in bonus)
                {
                    // 화로 칸을 알면 가열은 ApplyStove 가 칸으로 정했다: 게임에서 받은 가열(카드에 붙은 것)은 더하지 않는다.
                    if (stove && key == "Heated")
                        continue;
                    unit.Attrs[key] = unit.Attr(key) + value;
                }
            }
        }

        /// <summary>
        /// 화로 칸(<see cref="AmbientStove"/>)에 놓인 보드 아이템만 가열. 칸은 카드의 소켓이 보드 순서대로 겹치지 않고 늘어나면 그것을,
        /// 아니면(배치 비교에서 순서만 바꾼 목록) 왼쪽부터 크기만큼 채운 자리로 본다.
        /// </summary>
        private void ApplyStove()
        {
            if (!UseStove || t_stove is not int stove || _board.Count == 0)
                return;
            static int Width(CardInfo c) => c.Size switch { "Large" => 3, "Medium" => 2, _ => 1 };
            var own = true;
            var last = -1;
            foreach (var unit in _board)
            {
                if (unit.Info.Socket is not int s || s <= last)
                {
                    own = false;
                    break;
                }
                last = s + Width(unit.Info) - 1;
            }
            var at = 0;
            foreach (var unit in _board)
            {
                var left = own ? unit.Info.Socket!.Value : at;
                var width = Width(unit.Info);
                unit.Attrs["Heated"] = stove >= left && stove < left + width ? 1 : 0;
                at = left + width;
            }
        }

        /// <summary>게임 배치 그대로 오라를 계산하고, 게임 수치와 다른 만큼을 카드의 LiveBonus 로 남긴다.</summary>
        /// <summary>화로 칸으로 가열을 정할지(보관함 카드를 따로 맞출 때만 끔).</summary>
        public bool UseStove { get; init; } = true;

        public void CalibrateLive()
        {
            ApplyStove();
            // 탄약에 기대는 오라(잠수 추 "탄약만큼 다중")는 게임의 지금 탄약으로 계산해야 한다: 기본 최대 탄약(4)으로 재면
            // 게임 다중 7(1 + 탄약 6)과의 차이 2를 강화로 오해해 전투 중 다중이 9가 된다(02:57 Langxian 잠수 추 실제 14 vs 시뮬 27).
            foreach (var unit in _all)
                if (unit.Info.Attributes is { } la && la.TryGetValue("Ammo", out var ammo) && unit.Attr("AmmoMax") > 0)
                {
                    unit.Ammo = ammo;
                    unit.Attrs["Ammo"] = ammo;
                }
            ApplyAuras();
            foreach (var unit in _all)
            {
                var live = unit.Info.Attributes;
                if (live is null || live.Count == 0)
                    continue;
                var bonus = new Dictionary<string, double>();
                // 플레이어 상태에 걸린 오라(Outlands Terror "격노 중 흡혈 · 대기 −3초")는 게임 값이 그 상태에서 찍혔으면 이미 들어 있다:
                // 강화로 남기면 늘 켜진 채 한 번 더 붙음(09:05 sandman06 Terror 실제 2회 1,100 vs 시뮬 10회 8,000 → 상대 9초 킬로 오판).
                var conditional = unit.Auras.Where(a => a.TryProp("Prerequisites", out var pr) && pr.GetRawText().Contains("TPrerequisitePlayer") &&
                        a.TryProp("Action", out var ca) && ca.ValueKind == JsonValueKind.Object)
                    .Select(a => { a.TryProp("Action", out var ca); return Str(ca, "AttributeType") ?? ""; }).ToHashSet();
                foreach (var key in LiveHigher)
                {
                    if (conditional.Contains(key))
                        continue;
                    // 다중 발동은 게임 기본값이 1(데이터에 없으면 0으로 읽힌다): 0과 1의 차이는 강화가 아니다.
                    var sim = key == "Multicast" ? Math.Max(1, unit.Attr(key)) : unit.Attr(key);
                    if (live.TryGetValue(key, out var v) && v - sim > 0.5)
                        bonus[key] = v - sim;
                }
                // 게임이 보낸 CooldownMax 는 감소(고정 · 퍼센트)가 이미 적용된 값이다(풍선 봇 4000 × 0.95 = 3799).
                // 시뮬도 감소를 적용한 대기시간과 비교해야 한다 — 기본값과 비교하면 Dinosawer "대기 −3초"를 두 번 뺀다.
                if (live.TryGetValue("CooldownMax", out var cd) && conditional.Contains("FlatCooldownReduction") &&
                    live.TryGetValue("FlatCooldownReduction", out var liveFlat))
                    cd += (int)Math.Max(0, liveFlat - unit.Attr("FlatCooldownReduction"));
                if (cd > 0 && unit.Attr("CooldownMax") > 0 && cd < unit.Cooldown - 1.5) // 게임은 퍼센트 감소를 버림해 1ms 짧다(5000 × 0.95 = 4749)
                {
                    var keep = 1 - Math.Clamp(unit.Attr("PercentCooldownReduction"), 0, 90) / 100.0;
                    bonus["CooldownMax"] = (cd - unit.Cooldown) / Math.Max(0.1, keep);
                }
                unit.Info.LiveBonus = bonus;
            }
            if (s_settleLive)
                SettleLive();
            // 자리 덕분에 스킬이 붙여 준 태그(무임승차 "맨 오른쪽 아이템은 탈것 · 탈것 대기 −5%")는 게임이 보낸 카드 태그에 이미 섞여 있다:
            // 떼지 않으면 카드를 옮겨도 남아, 두 배치가 서로 상대 쪽이 더 세다고 나와 자동 진행이 자리를 끝없이 맞바꿨다(12-24 9판 6일차).
            // 새 배치에서 받을 카드에는 오라가 다시 붙인다. 목록은 새로 만들어 바꾼다(다른 스레드가 읽는 중일 수 있음).
            foreach (var (target, given) in _auraTags)
            {
                if (target.Info.Section == "Stash")
                    continue;
                var own = target.Info.Tags.Where(x => !given.Contains(x) || target.Entry.AllTags.Contains(x)).ToList();
                if (own.Count < target.Info.Tags.Count)
                    target.Info.Tags = own;
            }
        }

        private static readonly bool s_settleLive = Environment.GetEnvironmentVariable("SETTLEOFF") is null;

        /// <summary>
        /// 강화를 더한 뒤 다른 카드의 값에 기대는 오라를 다시 계산해, 게임 수치보다 커진 만큼을 강화에서 뺀다.
        /// 가시 재킷 "의류의 보호막만큼 피해": 산호 갑옷이 런 중 얻은 보호막을 모른 채 잰 부족분을 강화로 남기고, 전투에서 그 보호막을 또 더해
        /// 회당 2,020 을 6,300 으로 계산했다(12-23, 이긴다던 13 · 14일차 패배).
        /// </summary>
        private void SettleLive()
        {
            if (_dynamicAuras.Count == 0)
                return;
            ApplyLiveAttributes();
            // 오라가 이어지면(보호막 → 피해 → 독) 한 번에 다 안 맞는다.
            for (var round = 0; round < 4; round++)
            {
                RefreshDynamicAuras();
                var moved = false;
                foreach (var unit in _all)
                {
                    if (unit.Info.LiveBonus is not { Count: > 0 } bonus || unit.Info.Attributes is not { } live)
                        continue;
                    foreach (var key in LiveHigher)
                    {
                        if (!bonus.TryGetValue(key, out var had) || had <= 0 || !live.TryGetValue(key, out var v))
                            continue;
                        var cut = Math.Min(had, unit.Attr(key) - v);
                        if (cut <= 0.5)
                            continue;
                        unit.Attrs[key] = unit.Attr(key) - cut;
                        if (had - cut > 0.5)
                            bonus[key] = had - cut;
                        else
                            bonus.Remove(key);
                        moved = true;
                    }
                }
                if (!moved)
                    return;
            }
        }

        /// <summary>지금 배치에서 태그 오라가 붙여 준 태그(대상 · 태그).</summary>
        private readonly List<(Unit Target, List<string> Tags)> _auraTags = new();

        private void ApplyAuras()
        {
            // 태그를 붙이는 오라(원시 핵 "인접 아이템은 유물" …)를 먼저: 다른 오라 · 효과의 태그 조건이 이것을 본다.
            foreach (var owner in _all)
            {
                foreach (var aura in owner.Auras)
                {
                    if (!aura.TryProp("Action", out var tagAction) || tagAction.ValueKind != JsonValueKind.Object ||
                        Str(tagAction, "$type") != "TAuraActionCardAddTagsList" || !Prerequisites(aura, owner))
                        continue;
                    var newTags = Items(tagAction, "Tags").Select(x => x.GetString() ?? "").Where(x => x.Length > 0).ToList();
                    foreach (var target in Targets(tagAction, owner, owner, 99).ToList())
                    {
                        if (!target.IsSkill)
                            _auraTags.Add((target, newTags));
                        target.Tags.UnionWith(newTags);
                        target.ExtraTypes.UnionWith(newTags);
                    }
                }
            }
            // "내 아이템들의 종류를 얻음"(사냥꾼의 썰매 · 유압 프레스 …): 출처 카드들의 종류를 대상에 붙인다.
            // 보관함 출처(사냥꾼의 가방)는 시뮬이 보관함을 모르므로 게임이 보낸 카드 태그(이미 얻은 종류)에 맡긴다.
            foreach (var owner in _all)
            {
                foreach (var aura in owner.Auras)
                {
                    if (!aura.TryProp("Action", out var bySource) || bySource.ValueKind != JsonValueKind.Object ||
                        Str(bySource, "$type") != "TAuraActionCardAddTagsBySource" || !Prerequisites(aura, owner) ||
                        !bySource.TryProp("Source", out var src) || src.ValueKind != JsonValueKind.Object)
                        continue;
                    if ((Str(src, "TargetSection") ?? "").Contains("Stash"))
                        continue;
                    var types = Targets(src, owner, owner, 99).SelectMany(u => u.Types).ToList();
                    foreach (var target in Targets(bySource, owner, owner, 99).ToList())
                    {
                        target.Tags.UnionWith(types);
                        target.ExtraTypes.UnionWith(types);
                    }
                }
            }
            var adds = new List<(Unit Target, string Attr, double Value)>();
            var multiplies = new List<(Unit Target, string Attr, double Value)>();
            // 다른 오라가 붙여 준 속성을 조건으로 보는 오라(룬 대도끼 "흡혈 무기 극대화 +" ← 필멸의 고리 "왼쪽 무기에 흡혈")를 위해
            // 덧셈 오라는 대상을 기억해 두었다가, 한 번 적용한 뒤 대상을 다시 보고 새로 조건을 갖춘 카드에도 붙인다.
            var later = new List<(Unit Owner, JsonElement Action, string Attr, double Value, HashSet<Unit> Applied)>();
            foreach (var owner in _all)
            {
                foreach (var aura in owner.Auras)
                {
                    if (!aura.TryProp("Action", out var action) || action.ValueKind != JsonValueKind.Object)
                        continue;
                    // "격노 중" 오라는 격노할 때 켜고 끝나면 끈다.
                    if (HasEnragedCondition(aura) && Str(action, "$type") == "TAuraActionCardModifyAttribute" &&
                        Str(action, "Operation") != "Multiply" && Str(action, "AttributeType") is { } enragedAttr)
                    {
                        _enragedAuras.Add((owner, action, enragedAttr, new List<(Unit, double)>()));
                        continue;
                    }
                    // 걸린 감속 합을 보는 오라(괴물 구슬)는 "상대 아이템 중 감속된 것이 있으면" 전제를 못 본다(상대 카드 상태 모름):
                    // 값이 걸린 양으로 정해지니(없으면 0) 전제 없이 둔다.
                    if (Str(action, "$type") == "TAuraActionCardModifyAttribute" && Str(action, "Operation") != "Multiply" &&
                        Str(action, "AttributeType") is { } statusAttr && StatusNeeds(aura) is { } needs)
                    {
                        _statusAuras.Add((owner, aura, action, statusAttr, needs, false));
                        continue;
                    }
                    if (Str(action, "$type") == "TAuraActionCardModifyAttribute" && Str(action, "Operation") != "Multiply" &&
                        Str(action, "AttributeType") is { } versusAttr && VersusCondition(aura) is not null)
                    {
                        _versusAuras.Add((owner, aura, action, versusAttr, new List<(Unit, double)>()));
                        continue;
                    }
                    var aggregate = action.TryProp("Value", out var agv) && agv.ValueKind == JsonValueKind.Object &&
                                    agv.GetRawText().Contains("TReferenceValueCardAttributeAggregate");
                    // "이것이 비행 중이면 다중 +1"(공중 포탑): 조건이 비행이면 비행이 바뀔 때마다 다시 본다. 전에는 시작할 때 한 번만 봐서
                    // 전투 중 날아올라도 붙지 않았다(공중 포탑 11판 실제 56회를 17회로, 12-23).
                    if (Str(action, "$type") == "TAuraActionCardModifyAttribute" && Str(action, "Operation") is not ("Multiply" or "Subtract") &&
                        Str(action, "AttributeType") is { } flyingAttr && s_flyingToo && aura.TryProp("Prerequisites", out var fp) && fp.GetRawText().Contains("\"Flying\""))
                    {
                        _flyingAuras.Add((owner, action, flyingAttr, Value(action, owner, owner), new HashSet<Unit>(), aura));
                        continue;
                    }
                    if (!aggregate && !Prerequisites(aura, owner))
                        continue;
                    var type = Str(action, "$type");
                    if (type == "TAuraActionPlayerModifyAttribute")
                    {
                        if (Str(action, "AttributeType") == "HealthRegen")
                        {
                            var regen = Value(action, owner, owner);
                            _playerRegen += regen;
                            if (ReadsStatus(action.GetRawText()))
                                _statusRegens.Add((owner, action, regen));
                        }
                        continue;
                    }
                    if (type is "TAuraActionCardAddTagsList" or "TAuraActionCardAddTagsBySource")
                        continue; // 위에서 먼저 붙였다.
                    if (type != "TAuraActionCardModifyAttribute")
                    {
                        _unsupported.Add(Name(owner, aura));
                        continue;
                    }
                    var attr = Str(action, "AttributeType");
                    if (attr is null || attr is "SellPrice" or "BuyPrice")
                        continue;
                    var value = Value(action, owner, owner);
                    var multiply = Str(action, "Operation") == "Multiply";
                    // "Subtract" 는 값을 빼라는 뜻(대기 감소를 빼면 대기가 늘어난다).
                    if (Str(action, "Operation") == "Subtract")
                        value = -value;
                    // "비행 중인 아이템" 오라(올리: 극대화 +20%)는 전투 중 비행이 바뀔 때마다 다시 계산한다.
                    if (!multiply && action.TryProp("Target", out var auraTarget) && auraTarget.GetRawText().Contains("\"Flying\""))
                    {
                        _flyingAuras.Add((owner, action, attr, value, new HashSet<Unit>(), null));
                        continue;
                    }
                    // 전투 중 바뀌는 속성(가치 · 피해 …)에 기대는 오라(배드블로커 "가치 10 넘는 아이템마다 다중 +1")는
                    // 그 속성이 바뀔 때마다 다시 계산한다.
                    if (!multiply && DependsOnChanging(action))
                    {
                        var applied = new List<(Unit, double)>();
                        foreach (var target in Targets(action, owner, owner).ToList())
                        {
                            target.Attrs[attr] = target.Attr(attr) + value;
                            applied.Add((target, value));
                        }
                        var deps = new HashSet<string>();
                        CollectAttributes(action, deps);
                        _dynamicAuras.Add((owner, action, attr, Str(action, "Operation") == "Subtract", applied, deps));
                        _dynamicDeps.UnionWith(deps);
                        continue;
                    }
                    var targets = Targets(action, owner, owner).ToList();
                    foreach (var target in targets)
                        (multiply ? multiplies : adds).Add((target, attr, value));
                    if (!multiply)
                        later.Add((owner, action, attr, value, targets.ToHashSet()));
                }
            }
            CollectEnemyAuras(adds, multiplies);
            foreach (var (target, attr, value) in adds)
                target.Attrs[attr] = target.Attr(attr) + value;
            foreach (var (owner, action, attr, value, applied) in later)
                foreach (var target in Targets(action, owner, owner))
                    if (applied.Add(target))
                        target.Attrs[attr] = target.Attr(attr) + value;
            foreach (var (target, attr, value) in multiplies)
                target.Attrs[attr] = target.Attr(attr) * value;
            RefreshFlyingAuras();
        }

        private readonly List<(Unit Owner, JsonElement Action, string Attr, double Value, HashSet<Unit> Applied, JsonElement? Needs)> _flyingAuras = new();
        private static readonly bool s_flyingToo = Environment.GetEnvironmentVariable("FLYOFF") is null;

        private readonly List<(Unit Owner, JsonElement Action, string Attr, bool Subtract, List<(Unit Target, double Value)> Applied, HashSet<string> Deps)> _dynamicAuras = new();
        private HashSet<string>? _changing;
        private bool _refreshing;

        /// <summary>전투 중 효과(TActionCardModifyAttribute)로 바뀌는 속성들.</summary>
        private HashSet<string> Changing()
        {
            if (_changing is not null)
                return _changing;
            _changing = new HashSet<string>();
            void Walk(JsonElement e)
            {
                if (e.ValueKind == JsonValueKind.Object)
                {
                    if (Str(e, "$type") == "TActionCardModifyAttribute" && Str(e, "AttributeType") is { } a)
                        _changing.Add(a);
                    foreach (var p in e.EnumerateObject())
                        Walk(p.Value);
                }
                else if (e.ValueKind == JsonValueKind.Array)
                    foreach (var x in e.EnumerateArray())
                        Walk(x);
            }
            foreach (var unit in _all)
                foreach (var ability in unit.Abilities)
                    if (ability.TryProp("Action", out var act))
                        Walk(act);
            // 아래는 너무 자주 바뀌거나(대기 · 탄약) 오라 계산과 무관하다.
            _changing.ExceptWith(new[] { "Custom_6" });
            // 대기 감소가 바뀌면 지금 대기(CooldownMax)도 바뀐다.
            if (_changing.Overlaps(s_cooldownParts))
                _changing.Add("CooldownMax");
            // 재생을 거는 카드가 있으면 내 재생(플레이어 HealthRegen)이 전투 중 쌓인다: "피해 + 내 재생"(Foundation Robe)이 따라 커짐.
            if (_all.Any(u => u.Abilities.Any(a => a.TryProp("Action", out var ra) && ra.ValueKind == JsonValueKind.Object &&
                                                   Str(ra, "$type") == "TActionPlayerRegenApply" && !TargetsOpponent(ra))))
                _changing.Add("HealthRegen");
            // 최대 체력을 늘리는 카드가 있으면 "최대 체력의 몇 %" 오라가 따라 큰다: 돌격 인장 · 야생 곰(곰 가면 "격노하면 최대 체력 +2000")이
            // 실제 1,891 · 946 인데 시작 체력으로만 1,066 · 534 로 계산해 진 싸움을 이긴다고 했다(12-24 16판 11일차).
            if (_all.Any(u => u.Abilities.Any(a => a.TryProp("Action", out var ha) && ha.ValueKind == JsonValueKind.Object &&
                                                   Str(ha, "$type") == "TActionPlayerModifyAttribute" && Str(ha, "AttributeType") == "HealthMax" && !TargetsOpponent(ha))))
                _changing.Add("HealthMax");
            // 시간마다 바뀌는 값(걸린 감속 합 …)에 기대는 오라가 바꾸는 속성, 그 속성에 기대는 오라가 바꾸는 속성 …도 바뀌는 속성
            // (괴물 구슬: 감속 합 → Custom_0 → Custom_1 → 피해).
            var auraList = _all.SelectMany(u => u.Auras).Where(a => a.TryProp("Action", out var x) && x.ValueKind == JsonValueKind.Object)
                .Select(a => a.GetProperty("Action")).ToList();
            for (var grew = true; grew;)
            {
                grew = false;
                foreach (var act in auraList)
                {
                    if (Str(act, "AttributeType") is not { } changed || _changing.Contains(changed) ||
                        !act.TryProp("Value", out var av) || av.ValueKind != JsonValueKind.Object)
                        continue;
                    var raw = av.GetRawText();
                    if (raw.Contains("TReferenceValueCardAttributeAggregate") || ReadsStatus(raw) ||
                        System.Text.RegularExpressions.Regex.Matches(raw, @"""AttributeType""\s*:\s*""(\w+)""").Any(m => _changing.Contains(m.Groups[1].Value)))
                    {
                        _changing.Add(changed);
                        grew = true;
                    }
                }
            }
            // 탄약은 쓸 때마다 줄고 재장전으로 찬다: "탄약만큼 다중"(잠수 추) 오라가 따라 바뀐다.
            if (_all.Any(u => u.Attr("AmmoMax") > 0))
                _changing.Add("Ammo");
            return _changing;
        }

        /// <summary>값이 걸린 독 · 화상 양을 보는지("상대 독의 3배만큼 회복" · "상대 화상만큼 보호막").</summary>
        private static bool ReadsStatus(string raw) =>
            raw.Contains("TReferenceValuePlayerAttribute") && System.Text.RegularExpressions.Regex.IsMatch(raw,
                @"""TReferenceValuePlayerAttribute(?:Unscaled)?""\s*,\s*""AttributeType""\s*:\s*""(?:Poison|Burn)""");

        private static readonly HashSet<string> s_poison = new() { "Poison" }, s_burn = new() { "Burn" };

        /// <summary>독 · 화상 양이 바뀌었다: 그 양을 보는 오라와 "상대 독의 절반만큼 재생"을 다시 맞춘다.</summary>
        private void StatusChanged(bool burn)
        {
            if (_dynamicAuras.Count > 0 && _dynamicDeps.Contains(burn ? "Burn" : "Poison"))
                RefreshDynamicAuras(burn ? s_burn : s_poison);
            for (var i = 0; i < _statusRegens.Count; i++)
            {
                var (owner, action, old) = _statusRegens[i];
                var value = owner.Disabled ? 0 : Value(action, owner, owner);
                _playerRegen += value - old;
                _statusRegens[i] = (owner, action, value);
            }
        }

        private readonly List<(Unit Owner, JsonElement Action, double Applied)> _statusRegens = new();

        /// <summary>전투 중 늘어난 내 최대 체력.</summary>
        private double _healthGain;

        // 지금 남은 내 보호막(스파이크 방패 · 역장 "보호막만큼 피해"). 상대가 깎는 몫은 알 수 없어 초마다 일정 비율로 준다고 본다.
        // 전에는 능력치 표의 시작 보호막(0)만 봐서 스파이크 방패 7판 실제 14,996 을 348 로 계산했다(12-23).
        private double _selfShield, _shieldAt;
        internal static readonly double s_shieldLeft = double.TryParse(Environment.GetEnvironmentVariable("SHLEFT"), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var sl) ? sl : 0.9;

        private double ShieldNow() => _selfShield * Math.Pow(s_shieldLeft, Math.Max(0, _time - _shieldAt));

        private void GainShield(double amount)
        {
            _selfShield = ShieldNow() + amount;
            _shieldAt = _time;
            if (_dynamicAuras.Count > 0 && _dynamicDeps.Contains("Shield"))
                RefreshDynamicAuras();
        }

        private bool DependsOnChanging(JsonElement action)
        {
            var parts = new List<string>();
            if (action.TryProp("Value", out var v)) parts.Add(v.GetRawText());
            if (action.TryProp("Target", out var t)) parts.Add(t.GetRawText());
            var raw = string.Join(" ", parts);
            if (raw.Contains("TReferenceValuePlayerAttribute") && raw.Contains("\"Tempo\""))
                return true;
            if (raw.Contains("TReferenceValuePlayerAttribute") && raw.Contains("\"HealthRegen\"") && Changing().Contains("HealthRegen"))
                return true;
            if (raw.Contains("TReferenceValuePlayerAttribute") && raw.Contains("\"HealthMax\"") && Changing().Contains("HealthMax"))
                return true;
            if (raw.Contains("TReferenceValuePlayerAttribute") && raw.Contains("\"Shield\""))
            {
                _timeDependentAuras = true;
                return true;
            }
            if (ReadsStatus(raw))
                return true;
            // 가속 · 감속 · 빙결된 아이템 수(바이올린 활 "가속된 아이템 하나당 피해 100")는 시간마다 바뀐다: 예전엔 처음 값 그대로라 실제 3,254 를 66 으로 봤다.
            if (System.Text.RegularExpressions.Regex.IsMatch(raw, @"""Attribute""\s*:\s*""(Haste|Slow|Freeze)"""))
            {
                _timeDependentAuras = true;
                return true;
            }
            // 걸린 감속 · 빙결 합(괴물 구슬)은 시간마다 바뀐다: 쓸 때마다 다시 계산.
            if (raw.Contains("TReferenceValueCardAttributeAggregate"))
            {
                _timeDependentAuras = true;
                return true;
            }
            if (!raw.Contains("TReferenceValueCard") && !raw.Contains("TCardConditionalAttribute"))
                return false;
            foreach (System.Text.RegularExpressions.Match m in System.Text.RegularExpressions.Regex.Matches(raw, @"""(?:Attribute|AttributeType)""\s*:\s*""(\w+)"""))
                if (Changing().Contains(m.Groups[1].Value))
                    return true;
            return false;
        }

        /// <summary>바뀌는 속성에 기대는 오라를 지금 값으로 다시 맞춘다(옛 값을 빼고 새로 더한다).</summary>
        /// <summary>바뀌는 오라가 값이나 대상 조건에서 보는 카드 속성들. 이 밖의 속성이 바뀌면 다시 계산하지 않는다(속도).</summary>
        private readonly HashSet<string> _dynamicDeps = new();

        private static void CollectAttributes(JsonElement e, HashSet<string> into)
        {
            switch (e.ValueKind)
            {
                case JsonValueKind.Object:
                    foreach (var p in e.EnumerateObject())
                    {
                        if (p.Name is "AttributeType" or "Attribute" && p.Value.ValueKind == JsonValueKind.String && p.Value.GetString() is { } a)
                            into.Add(a);
                        CollectAttributes(p.Value, into);
                    }
                    break;
                case JsonValueKind.Array:
                    foreach (var x in e.EnumerateArray())
                        CollectAttributes(x, into);
                    break;
            }
        }

        /// <summary>이 행동이 바뀌는 오라가 보는 속성을 건드리는지(묶음 행동은 안까지).</summary>
        private bool TouchesDynamicDeps(JsonElement action)
        {
            switch (Str(action, "$type"))
            {
                case "TActionCardModifyAttribute":
                    return Str(action, "AttributeType") is not { } a || _dynamicDeps.Contains(a) ||
                           (s_cooldownParts.Contains(a) && _dynamicDeps.Contains("CooldownMax"));
                case "TActionAnd":
                    return !action.TryProp("Actions", out var list) || list.ValueKind != JsonValueKind.Array ||
                           list.EnumerateArray().Any(TouchesDynamicDeps);
                default:
                    return false;
            }
        }

        /// <summary>행동이 바꾼 속성(모르면 null).</summary>
        private static readonly string[] s_cooldownParts = { "FlatCooldownReduction", "PercentCooldownReduction" };

        private static HashSet<string>? ModifiedAttributes(JsonElement action, HashSet<string>? into = null)
        {
            into ??= new HashSet<string>();
            switch (Str(action, "$type"))
            {
                case "TActionCardModifyAttribute":
                    if (Str(action, "AttributeType") is not { } a)
                        return null;
                    into.Add(a);
                    if (s_cooldownParts.Contains(a))
                        into.Add("CooldownMax");
                    return into;
                case "TActionAnd":
                    if (!action.TryProp("Actions", out var list) || list.ValueKind != JsonValueKind.Array)
                        return null;
                    foreach (var x in list.EnumerateArray())
                        if (ModifiedAttributes(x, into) is null)
                            return null;
                    return into;
                default:
                    return into;
            }
        }

        private static readonly bool s_fullAuraRefresh = Environment.GetEnvironmentVariable("AURAFULL") == "1";
        private static readonly bool s_triggerTargetAsPool = Environment.GetEnvironmentVariable("TTPOOL") == "1";
        private static readonly string s_cdMode = Environment.GetEnvironmentVariable("CDMODE") ?? "sub";
        private static readonly bool s_evRandom = Environment.GetEnvironmentVariable("EVRAND") == "1";

        /// <summary>
        /// 무작위 대상 가속 · 충전을 후보 모두에 기대값으로 나눈다. 배치 비교 중(<see cref="PositionFreeRandom"/>)엔 늘:
        /// 돌아가며 고르면 자리만 바꿔도 같은 순간 사건 순서가 달라져 "왼쪽이 푸는 쪽" 가속이 다른 아이템에 가고,
        /// 그 운으로 룬 쌍궁 두 번째 사격이 10초 전/후로 갈려 "병에 담긴 번개 ↔ 흑요석 파편 +1053" 같은 가짜 이득이 났다
        /// (사용자 "왜 6 5로 바꾸면 5 6으로 바꾸라고 하냐" — 기대값으로 나누면 두 순서 전투력이 똑같다 32330 = 32330).
        /// </summary>
        private static bool ExpectedRandom => s_evRandom || PositionFreeRandom;
        private static readonly bool s_selfCountsAsAny = Environment.GetEnvironmentVariable("SELFANY") != "0";

        /// <summary>
        /// 바뀌는 오라를 다시 계산한다. touched 를 주면 그 속성(과 그 사이 다시 계산한 오라가 바꾼 속성)에 기대는 오라만:
        /// 10일차 보드(스킬 19개)에서 피해 · 극대화가 바뀔 때마다 오라 10여 개의 대상을 모두 다시 찾느라 분석 시간의 1/3 을 썼다.
        /// </summary>
        private void RefreshDynamicAuras(HashSet<string>? touched = null)
        {
            if (_refreshing || _dynamicAuras.Count == 0)
                return;
            var dirty = s_fullAuraRefresh || touched is null ? null : new HashSet<string>(touched);
            _refreshing = true;
            try
            {
                foreach (var (owner, action, attr, subtract, applied, deps) in _dynamicAuras)
                {
                    if (dirty is not null)
                    {
                        if (!deps.Overlaps(dirty) && applied.All(a => !a.Target.Disabled) && !owner.Disabled)
                            continue;
                        dirty.Add(attr);
                    }
                    foreach (var (target, old) in applied)
                        target.Attrs[attr] = target.Attr(attr) - old;
                    applied.Clear();
                    if (owner.Disabled)
                        continue;
                    var value = Value(action, owner, owner) * (subtract ? -1 : 1);
                    foreach (var target in Targets(action, owner, owner))
                    {
                        target.Attrs[attr] = target.Attr(attr) + value;
                        applied.Add((target, value));
                    }
                }
            }
            finally
            {
                _refreshing = false;
            }
        }

        /// <summary>비행 상태에 따라 붙는 오라를 지금 비행 중인 카드에 맞춘다(새로 날면 더하고, 내려오면 뺀다).</summary>
        private void RefreshFlyingAuras()
        {
            foreach (var (owner, action, attr, value, applied, needs) in _flyingAuras)
            {
                var now = needs is { } aura && !Prerequisites(aura, owner) ? new HashSet<Unit>() : Targets(action, owner, owner).ToHashSet();
                foreach (var unit in now.Where(u => !applied.Contains(u)))
                    unit.Attrs[attr] = unit.Attr(attr) + value;
                foreach (var unit in applied.Where(u => !now.Contains(u)).ToList())
                    unit.Attrs[attr] = unit.Attr(attr) - value;
                applied.Clear();
                applied.UnionWith(now);
            }
        }

        // ───────────────────────── 발동 ─────────────────────────

        /// <summary>
        /// 아이템을 한 번 썼다. 게임 규칙(BazaarCardDealer.InvokeCombatCardEffects):
        /// 극대화는 쓸 때 한 번 굴리고 그 아이템 자신의 효과에만 붙는다(다른 카드가 "쓸 때마다" 발동한 효과는 극대화하지 않는다).
        /// 다중 시전은 자기 효과만 여러 번 하고, "아이템을 쓸 때"·"극대화할 때" 반응은 한 번만 일어난다.
        /// </summary>
        private bool _timeDependentAuras;

        private void Fire(Unit source, int casts = 1)
        {
            if (_timeDependentAuras)
                RefreshDynamicAuras();
            var name = source.Info.DisplayName ?? "?";
            // 극대화는 쓰는 순간 굴린다: 이 사용의 효과(편지 칼 "극대화 확률 −25%")보다 먼저의 확률로.
            var critAtUse = Math.Clamp(source.Attr("CritChance"), 0, 100) / 100.0;
            _uses[name] = _uses.GetValueOrDefault(name) + 1;
            // 다중 시전은 게임에서 시차를 두고 나간다(MulticastGap): 첫 시전만 지금, 나머지는 줄에 세워 그 시각에(전투가 끝나면 잘림).
            var deferred = MulticastGap > 0 && casts > 1;
            _casts[name] = _casts.GetValueOrDefault(name) + (deferred ? 1 : Math.Max(1, casts));
            if (!source.IsSkill)
            {
                _useTimes.Add(_time);
                // 게임: 대상 중 값이 가장 작은 카드 하나(같으면 먼저 본 것). 대기는 줄어든 실제 대기로(마법 융단 "극대화마다 −1초").
                var mine = source.Cooldown;
                var first = _board.Where(u => !u.Disabled && u.Cooldown > 0).OrderBy(u => u.Cooldown).FirstOrDefault();
                _useFastest.Add(mine > 0 && first == source);
                _useTags.Add(source.Tags.ToArray());
            }
            // 조건은 모두 먼저 본 뒤 실행한다("처음 한 번만" 카운터가 같은 발동에서 먼저 올라가 버리지 않도록).
            var ready = new List<(JsonElement Ability, Unit Unit)>();
            foreach (var unit in _all.Where(u => !u.Disabled))
            {
                foreach (var ability in unit.Abilities)
                {
                    var trigger = TriggerType(ability);
                    if (trigger is not ("TTriggerOnCardFired" or "TTriggerOnItemUsed"))
                        continue;
                    if (!SubjectMatches(ability, unit, source, defaultSelf: trigger == "TTriggerOnCardFired") ||
                        !Prerequisites(ability, unit))
                        continue;
                    ready.Add((ability, unit));
                }
            }
            // 게임 규칙(TCardAbility.Priority: Immediate → High … → Lowest)대로. 예전엔 기록과 덜 맞아(343 → 349) 보류했지만,
            // "가속을 얻으면" 반응을 줄에 세우게 고친 뒤로는 맞는 쪽이 됨(사용 오차 454 → 447, 피해 오차 14.8만 → 13.0만, 예보 91 → 92/102):
            // 비스트 콜은 "걸쇠 걸기"(Immediate)가 친구 가속보다 먼저여야 "친구를 가속하면 그 옆도"가 그 가속에만 걸린다.
            ready = ready.OrderByDescending(x => PriorityOf(x.Ability)).ToList();
            // 다중 시전은 시전마다 자기 효과를 차례로 한 번씩(능력별로 몰아서 하지 않는다): 개틀링 건 "처음 쓸 때 대기 절반"은
            // 같은 시전의 "사용 횟수 +1"이 먼저 끝나야 두 번째 시전에서 조건(Custom_2 == 0)이 깨진다. 몰아서 하면 절반이 두 번 걸려
            // 대기 1초(실제 4회 · 시뮬 6회). 두 번째 시전부터는 조건을 다시 본다.
            var maxCasts = Math.Max(1, casts);
            if (deferred)
            {
                for (var k = 1; k < maxCasts; k++)
                    _pendingCasts.Add((_time + k * MulticastGap, source, ready));
                maxCasts = 1;
            }
            for (var i = 0; i < maxCasts; i++)
            {
                if (i > 0)
                    FireTrigger("TTriggerOnBeforeItemUsed", source, 0);
                foreach (var (ability, unit) in ready)
                {
                    var own = ReferenceEquals(unit, source) && TriggerType(ability) == "TTriggerOnCardFired";
                    // "아이템을 쓸 때"(카르녹의 분노 "작은 아이템을 쓰면 분노 +4")도 시전마다 걸린다: 08:18 반딧불 랜턴(다중 3) 5번 = 15시전,
                    // 카르녹의 분노 실제 37회(칼 8 + 오소리 10 + 도끼 5 + 랜턴 15 − 마지막 1). 한 번만 걸면 분노가 모자라 격노 1번(실제 2번).
                    var perCast = own || TriggerType(ability) == "TTriggerOnItemUsed";
                    if (i > 0 && (!perCast || !Prerequisites(ability, unit)))
                        continue;
                    Execute(ability, unit, source, 0, use: own);
                }
            }

            // 극대화 성공 효과(예: 마법 융단 "극대화할 때 재사용 대기 −1초"): 쓸 때마다 확률을 쌓아 100%마다 한 번.
            var crit = critAtUse;
            if (crit > 0 && CanCrit(source))
            {
                // 다중 시전은 시전마다 극대화를 굴린다(UseCount 도 시전 수): "극대화할 때" 반응도 시전마다.
                // 한 번만 세던 때 사이버 사이 "극대화할 때 무기 피해 +"가 덜 쌓여 상대 개틀링 건 2860 → 시뮬 1754(시전마다 2231).
                source.CritAccumulated += crit * maxCasts;
                while (source.CritAccumulated >= 1 - 1e-9)
                {
                    source.CritAccumulated -= 1;
                    _inCrit++; try { FireTrigger("TTriggerOnCardCritted", source, 0); } finally { _inCrit--; }
                }
            }
        }

        /// <summary>
        /// 다중 시전의 시차(초). 게임 기록: 헌터 썰매(다중 11) 2번째 사용이 전투 끝에 잘려 16회, 랜턴(다중 3) 4회 —
        /// 한꺼번에 쏘면 3의 배수만 나온다. 시차 동안 "아이템을 쓸 때 충전"(신호 불 · 부싯깃통)이 나눠 걸려 더 자주 쓰인다.
        /// </summary>
        /// 전체 기록으로 맞춤(같은 기록 116판): 0초 사용 오차 494 · 예보 106 · 피해 오차 131941 → 0.35초 470 · 107 · 130360
        /// (0.3초 468 · 107 · 134856, 0.4초 477).
        /// 효과 줄(0.25초) 구현 뒤 다시 맞춤(12-19, 3233개): 0.35초 전체 오차 1168 · 피해 0.2334 · 예측 299 → 0.25초 1147 · 0.2346 · 299 — 게임의 CombatSimEffectDelay 와 같은 0.25초로.
        internal static readonly double MulticastGap = double.TryParse(Environment.GetEnvironmentVariable("MCGAP"), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var mcg) ? mcg : 0.25;

        /// <summary>같은 아이템을 다시 쓰기까지 최소 간격(초).</summary>
        internal static readonly double MinUseGap = double.TryParse(Environment.GetEnvironmentVariable("MINGAP"), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var mg) ? mg : 0.5;

        private readonly List<(double Time, Unit Source, List<(JsonElement Ability, Unit Unit)> Ready)> _pendingCasts = new();

        /// <summary>줄에 선 다중 시전 중 이 시각까지 온 것을 쏜다: 두 번째 시전부터처럼 자기 효과 · "아이템을 쓸 때"만, 조건은 다시 본다.</summary>
        private void RunPendingCasts(double time)
        {
            if (_pendingCasts.Count == 0)
                return;
            for (var idx = 0; idx < _pendingCasts.Count; idx++)
            {
                var (at, source, ready) = _pendingCasts[idx];
                if (at > time + 1e-9)
                    continue;
                _pendingCasts.RemoveAt(idx--);
                if (source.Disabled)
                    continue;
                var name = source.Info.DisplayName ?? "?";
                _casts[name] = _casts.GetValueOrDefault(name) + 1;
                // "아이템을 쓰기 전에"도 시전마다 걸린다: 개구리 골짜기 "친구를 쓰면 회복 · 독"이 사냥꾼의 썰매(다중 11) 옆에서
                // 실제 38번(독 304 = 8 × 38), 한 번씩만 걸던 때 13번 — 회복 · 보호막 2만을 5천으로 봤다(12-24 13판 11일차 패배).
                FireTrigger("TTriggerOnBeforeItemUsed", source, 0);
                foreach (var (ability, unit) in ready)
                {
                    if (unit.Disabled)
                        continue;
                    var own = ReferenceEquals(unit, source) && TriggerType(ability) == "TTriggerOnCardFired";
                    if (!(own || TriggerType(ability) == "TTriggerOnItemUsed") || !Prerequisites(ability, unit))
                        continue;
                    Execute(ability, unit, source, 0, use: own);
                }
                // 시전마다 극대화도 굴린다(한꺼번에 쏠 때와 같게).
                var crit = Math.Clamp(source.Attr("CritChance"), 0, 100) / 100.0;
                if (crit > 0 && CanCrit(source))
                {
                    source.CritAccumulated += crit;
                    while (source.CritAccumulated >= 1 - 1e-9)
                    {
                        source.CritAccumulated -= 1;
                        _inCrit++; try { FireTrigger("TTriggerOnCardCritted", source, 0); } finally { _inCrit--; }
                    }
                }
            }
        }

        private static int PriorityOf(JsonElement ability) => Str(ability, "Priority") switch
        {
            "Immediate" => 5,
            "Highest" => 4,
            "High" => 3,
            "Low" => 1,
            "Lowest" => 0,
            _ => 2,
        };

        /// <summary>극대화할 수 있는 아이템: 쓸 때 피해 · 회복 · 보호막처럼 수치가 있는 효과를 낸다.</summary>
        private static bool CanCrit(Unit unit) => unit.Abilities.Any(a =>
            TriggerType(a) == "TTriggerOnCardFired" && a.TryProp("Action", out var act) && act.ValueKind == JsonValueKind.Object &&
            Str(act, "$type") is "TActionPlayerDamage" or "TActionPlayerHeal" or "TActionPlayerShieldApply"
                or "TActionPlayerBurnApply" or "TActionPlayerPoisonApply" or "TActionPlayerRegenApply");

        /// <summary>"~할 때마다" 효과: 내 카드가 독·빙결 … 을 했을 때.</summary>
        /// <param name="onSelf">효과를 받은 쪽이 나면 true, 상대면 false, 모르면 null.
        /// 트리거의 Target(Self/Opponent)과 맞아야 발동한다("나에게 독을 걸 때"는 상대에게 건 독으로 발동하지 않는다).</param>
        private void Performed(Unit performer, string kind, int depth, bool? onSelf = null, IReadOnlyCollection<Unit>? affected = null)
        {
            FireTrigger("TTriggerOnCardPerformed" + kind, performer, depth, onSelf, affected);
        }

        [ThreadStatic] private static int _inCrit;

        /// <summary>
        /// "카드 수치가 바뀔 때" 반응(TTriggerOnCardAttributeChanged): 탄약을 쓸 때(바이오 융합 팔 …), 가속·감속을 받을 때(달 구슬).
        /// </summary>
        /// <summary>
        /// 탄약을 바꾸고 속성 값(Ammo)도 맞춘다. "탄약만큼 다중"(잠수 추) 같은 오라가 보면 다시 계산:
        /// 예전엔 처음 탄약(4)으로 고정돼 Mad Diver 전 잠수 추 실제 18회(6+5+4+3) vs 시뮬 24(6×4).
        /// </summary>
        private void SetAmmo(Unit unit, double value)
        {
            unit.Ammo = value;
            if (unit.Attr("AmmoMax") <= 0)
                return;
            unit.Attrs["Ammo"] = value;
            if (_dynamicAuras.Count > 0 && _dynamicDeps.Contains("Ammo"))
                RefreshDynamicAuras();
        }

        private void AttributeChanged(Unit card, string attribute, bool gain, int depth)
        {
            foreach (var (ability, unit) in CollectAttributeChanged(card, attribute, gain, depth))
                Execute(ability, unit, card, depth + 1);
        }

        /// <summary>"수치가 바뀔 때" 반응 중 지금(전제 포함) 걸리는 것. 실행은 부르는 쪽이 한다.</summary>
        private List<(JsonElement Ability, Unit Unit)> CollectAttributeChanged(Unit card, string attribute, bool gain, int depth)
        {
            var ready = new List<(JsonElement Ability, Unit Unit)>();
            if (depth >= MaxDepth)
                return ready;
            foreach (var unit in _all.Where(u => !u.Disabled))
            {
                foreach (var ability in unit.Abilities)
                {
                    if (TriggerType(ability) != "TTriggerOnCardAttributeChanged")
                        continue;
                    var trigger = ability.GetProperty("Trigger");
                    if (Str(trigger, "AttributeChanged") != attribute || Str(trigger, "ChangeType") != (gain ? "Gain" : "Loss") ||
                        !SubjectMatches(ability, unit, card, defaultSelf: true) || !Prerequisites(ability, unit))
                        continue;
                    ready.Add((ability, unit));
                }
            }
            return ready;
        }

        /// <summary>지금 내 아이템을 부수고 있는 카드(상대가 부수면 null).</summary>
        private Unit? _destroyer;

        /// <summary>카드가 한 일(피해 · 독 · 극대화 …)에 반응하는 능력을 모두 발동한다. Subject 가 그 카드를 가리켜야 한다.</summary>
        /// <param name="affected">그 행동을 받은 카드들. 트리거 Target 이 "이 카드"면(열 창 "이것을 가속하면") 여기 들어 있어야 발동한다.</param>
        private void FireTrigger(string triggerName, Unit performer, int depth, bool? onSelf = null, IReadOnlyCollection<Unit>? affected = null)
        {
            if (depth >= MaxDepth)
                return;
            List<(JsonElement Ability, Unit Unit)>? ready = null; // 걸리는 반응이 없는 때가 대부분: 있을 때만 만든다.
            foreach (var unit in _all)
            {
                if (unit.Disabled)
                    continue;
                foreach (var ability in unit.Abilities)
                {
                    if (TriggerType(ability) != triggerName)
                        continue;
                    if (!SubjectMatches(ability, unit, performer, defaultSelf: false) || !Prerequisites(ability, unit))
                        continue;
                    // "이 아이템이 파괴하면"(트랙터 빔 …, 트리거 Source = 자신)은 부순 것이 자기일 때만.
                    if (triggerName is "TTriggerOnBeforeCardDestroyed" or "TTriggerOnCardDestroyed" && _destroyer != unit &&
                        ability.TryProp("Trigger", out var dtr) && dtr.TryProp("Source", out var by) &&
                        by.ValueKind == JsonValueKind.Object && Str(by, "$type") == "TTargetCardSelf")
                        continue;
                    if (onSelf is { } self && ability.TryProp("Trigger", out var trig) &&
                        trig.TryProp("Target", out var who) && who.ValueKind == JsonValueKind.Object &&
                        Str(who, "TargetMode") is { } mode &&
                        (mode == "Self" && !self || mode == "Opponent" && self))
                        continue;
                    // 대상이 없는 "독을 걸면"(거머리 "독 걸 때마다 피해 +", 거미 철퇴 "독을 걸면 충전")은 나를 중독시킨 것도 센다(기본).
                    // 근거: combats.jsonl attrs — 12-19 17:24:56 거머리 피해 변화 17번 = 아드레날 2×2 + 팔찌 1×2 + 급속 주입기 자해 4 + 그 반응 7,
                    // 17:32 거미 철퇴 실제 9회 = 자해 포함 9 · 빼면 7. (한때 상대에게 건 것만 셌다가 되돌림 — 거머리 과다는 다른 원인.)
                    // SELFANY=0 이면 예전처럼 뺀다(비교용).
                    if (onSelf == true && !s_selfCountsAsAny && ability.TryProp("Trigger", out var trig2) &&
                        !(trig2.TryProp("Target", out var who2) && who2.ValueKind == JsonValueKind.Object))
                        continue;
                    if (affected is not null && ability.TryProp("Trigger", out var tr) &&
                        tr.TryProp("Target", out var tt) && tt.ValueKind == JsonValueKind.Object &&
                        Str(tt, "$type") == "TTargetCardSelf" && !affected.Contains(unit))
                        continue;
                    // 가속 반응 단계: 대상 조건 붙은 반응(늑대 "친구를 가속하면")은 행동마다 한 번, 나머지는 아이템마다.
                    // 창 치명타 "다른 아이템 모두 가속"에 늑대 +10 이 친구 수만큼(+50) 걸리던 것(09:40 Cloudtop 벌꿀오소리 실제 590 vs 1037).
                    if (_hastePhase != 0)
                    {
                        var targeted = ability.TryProp("Trigger", out var tr3) && tr3.TryProp("Target", out var tt3) &&
                            tt3.ValueKind == JsonValueKind.Object && Str(tt3, "$type") == "TTargetCardSection" &&
                            tt3.TryProp("Conditions", out var tc3) && tc3.ValueKind == JsonValueKind.Object;
                        if (targeted != (_hastePhase == 2))
                            continue;
                    }
                    // 트리거 대상이 조건 붙은 내 카드 묶음이면(늑대 "친구를 가속하면": SelfHand · Friend) 영향받은 카드가 그 안에 있어야 한다.
                    // 예전엔 아무 아이템이나 가속해도(노란 사마귀 → 창) 걸려 친구 피해가 부풀었다(09:40 Cloudtop 벌꿀오소리 실제 590 vs 1088).
                    // 트리거 대상이 조건 없는 내 카드 묶음이면(요정 고리 "내 아이템을 감속 · 빙결하면 그것을 충전"): 영향받은 것 중 내 카드가 있어야 한다.
                    // 예전엔 상대 아이템에 건 감속에도 걸려 13:06 요정 고리 상대 아이템마다 사용 실제 2 vs 시뮬 4.
                    if (affected is not null && ability.TryProp("Trigger", out var tr4) &&
                        tr4.TryProp("Target", out var tt4) && tt4.ValueKind == JsonValueKind.Object &&
                        Str(tt4, "$type") == "TTargetCardSection" && Str(tt4, "TargetSection") is "SelfHand" or "SelfBoard" &&
                        (!tt4.TryProp("Conditions", out var tc4) || tc4.ValueKind != JsonValueKind.Object) &&
                        affected.Count == 0)
                        continue;
                    if (affected is not null && ability.TryProp("Trigger", out var tr2) &&
                        tr2.TryProp("Target", out var tt2) && tt2.ValueKind == JsonValueKind.Object &&
                        Str(tt2, "$type") == "TTargetCardSection" && (Str(tt2, "TargetSection") ?? "").StartsWith("Self", StringComparison.Ordinal) &&
                        tt2.TryProp("Conditions", out var tc2) && tc2.ValueKind == JsonValueKind.Object)
                    {
                        var allowed = Targets(tt2, unit, performer, 99).ToHashSet();
                        if (!affected.Any(allowed.Contains))
                            continue;
                    }
                    (ready ??= new()).Add((ability, unit));
                }
            }
            if (ready is null)
                return;
            // 반응도 게임 규칙(Priority)대로: 곰 가면 "격노하면 최대 체력 +2000"(High)이 돌격 인장 "격노하면 최대 체력의 20% 피해"(Low)보다 먼저다.
            // 놓인 순서대로 하던 때 1,066(실제 1,891 · 지금 1,892). 652판에서 바뀐 카드 피해 오차 11,629 → 8,206.
            if (ready.Count > 1)
                ready = ready.OrderByDescending(x => PriorityOf(x.Ability)).ToList();
            foreach (var (ability, unit) in ready)
            {
                // "이 전투에서 처음 …할 때"(Into the Void: 자기 Custom_0 == 0)는 앞의 반응이 이미 표시했으면 다시 걸리지 않는다:
                // 같은 프레임에 여러 아이템이 쓰여 모은 반응이 한꺼번에 돌면 처음 한 번이 여러 번 터졌다(Void Golem 파괴 4번 → 실제 2번).
                if (unit.Disabled || ability.TryProp("Prerequisites", out var pre) && pre.ValueKind == JsonValueKind.Array && !Prerequisites(ability, unit))
                    continue;
                var saved = _triggerAffected;
                _triggerAffected = affected;
                try { Execute(ability, unit, performer, depth + 1); }
                finally { _triggerAffected = saved; }
            }
        }

        /// <summary>
        /// 지금 도는 반응을 일으킨 효과를 받은 카드들(가속 · 감속된 아이템 …): "그것"(TTargetCardTriggerTarget)이 가리키는 것.
        /// </summary>
        private IReadOnlyCollection<Unit>? _triggerAffected;

        /// <param name="use">아이템 자신을 써서 나온 효과면 true(극대화가 붙는다).</param>
        /// <summary>
        /// 게임 규칙(BazaarCombatEffectPriorityDelayObjectDictionary): 효과마다 줄이 있어 같은 효과는 CombatSimEffectDelay(0.25초)에 한 번만
        /// 나가고 나머지는 차례로 기다린다. 18:26 마법 융단 "극대화하면 대기 −1초"가 편지칼 둘 · 병 번개가 같이 극대화해도 0.25초마다 하나씩
        /// (cdtrace 프레임 101 · 106 · 111 …, 전체 기록의 대기 변화 간격도 5프레임이 가장 많음). 한꺼번에 걸면 융단이 쓰이기 직전에 몰려 버려진다.
        /// </summary>
        internal static readonly double EffectDelay = double.TryParse(Environment.GetEnvironmentVariable("EFFDELAY"), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var ed) ? ed : 0.25;

        private static readonly double s_effectLag = double.TryParse(Environment.GetEnvironmentVariable("EFFLAG"), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var el) ? el : 0.05;
        // ↑ 게임은 걸린 반응을 다음 프레임에 줄에 넣는다(EffectsAndActionsToAddNextFrame): 한 프레임(0.05초) 늦게. 0 → 0.05초:
        //   피해 오차 0.2342 → 0.2285, 사용 ±1 3063 → 3061/3243, 전체 오차 1156 → 1163, 승패 300 → 299/326(12-19).
        private readonly Dictionary<(Unit, string), double> _effectFree = new();
        private readonly List<(double Time, JsonElement Ability, Unit Owner, Unit Source, int Depth, IReadOnlyCollection<Unit>? Affected)> _deferred = new();

        /// <summary>줄에서 기다린 반응 중 이 시각이 된 것을 실행한다.</summary>
        private void RunDeferred(double time)
        {
            // 줄이 길 때 하나씩 빼며 뒤를 당기면 느리다: 남길 것만 앞으로 옮기고 끝에서 한 번에 자른다(도는 중 새로 선 것도 같은 순서로 본다).
            var kept = 0;
            for (var i = 0; i < _deferred.Count; i++)
            {
                var d = _deferred[i];
                if (d.Time > time + 1e-9)
                {
                    if (kept != i)
                        _deferred[kept] = d;
                    kept++;
                    continue;
                }
                // "파괴될 때" 효과(붐붐 봇 · 폭죽 · 화염 폭탄 …)는 한 프레임 뒤 자기가 이미 꺼진 다음에 나간다: 같이 버리면
                // 붐붐 봇 피해가 늘 0이었다(실제 기록 8판 중 6판에 피해, 12-24 02:17 은 2회 480).
                if (d.Owner.Disabled && TriggerType(d.Ability) != "TTriggerOnBeforeCardDestroyed")
                    continue;
                var saved = _triggerAffected;
                _triggerAffected = d.Affected;
                try { Execute(d.Ability, d.Owner, d.Source, d.Depth, queued: true); }
                finally { _triggerAffected = saved; }
            }
            _deferred.RemoveRange(kept, _deferred.Count - kept);
        }

        private void Execute(JsonElement ability, Unit owner, Unit source, int depth, bool use = false, bool queued = false)
        {
            if (!ability.TryProp("Action", out var action) || action.ValueKind != JsonValueKind.Object)
                return;
            // 반응(쓰는 효과가 아닌 것)은 같은 효과가 0.25초 안에 또 걸리면 줄을 세운다.
            if (!use && !queued && EffectDelay > 0 && _time > 0)
            {
                var key = (owner, Str(ability, "Id") ?? Str(ability, "InternalName") ?? "");
                var free = Math.Max(_effectFree.GetValueOrDefault(key, double.NegativeInfinity), _time + s_effectLag);
                if (_time + 1e-9 < free)
                {
                    _deferred.Add((free, ability, owner, source, depth, _triggerAffected));
                    _effectFree[key] = free + EffectDelay;
                    return;
                }
                _effectFree[key] = _time + EffectDelay;
            }
            Do(ability, action, owner, source, depth, use);
            // 속도: 바뀌는 오라가 보는 속성을 건드린 행동 뒤에만 다시 계산한다(프로파일에서 시뮬 시간의 절반 이상이 이 재계산).
            if (_dynamicAuras.Count > 0 && TouchesDynamicDeps(action))
                RefreshDynamicAuras(ModifiedAttributes(action));
        }

        /// <summary>행동 하나를 실행한다(TActionAnd 는 안의 행동을 차례로).</summary>
        private void Do(JsonElement ability, JsonElement action, Unit owner, Unit source, int depth, bool use)
        {
            var type = Str(action, "$type") ?? "";
            // "템포 N: 효과"(심벌즈 · 트럼펫 …): 템포가 모자라면 효과가 없고, 있으면 쓰고 한다.
            if (action.TryProp("Cost", out var cost) && cost.ValueKind == JsonValueKind.Object &&
                Str(cost, "$type") == "TActionCostPlayerAttribute" && Str(cost, "PlayerAttributeType") == "Tempo")
            {
                var need = cost.TryProp("Value", out var cv) && cv.ValueKind == JsonValueKind.Object ? Resolve(cv, owner, source) : 0;
                if (need > 0)
                {
                    if (_tempo + 1e-9 < need)
                        return;
                    _tempo -= need;
                    Add("템포 씀", need);
                    RefreshDynamicAuras();
                }
            }
            switch (type)
            {
                case "TActionPlayerTempoApply":
                    if (!TargetsOpponent(action))
                    {
                        var gain = Value(action, owner, source);
                        // "템포를 얻을 때"(아케이드 기계 "템포 10마다 다중 시전 +1", 백업 댄서 "템포를 얻으면 치유 · 보호막 +"):
                        // 예전엔 안 걸려 10:22 SZXS 아케이드 기계 실제 8 vs 시뮬 3.
                        GainTempo(gain, depth);
                    }
                    return;
                case "TActionAnd":
                    // 묶음 행동(예: 바람 용 "이 아이템과 다른 아이템 하나가 날기 시작").
                    if (action.TryProp("Actions", out var list) && list.ValueKind == JsonValueKind.Array)
                        foreach (var sub in list.EnumerateArray())
                            if (sub.ValueKind == JsonValueKind.Object)
                                Do(ability, sub, owner, source, depth, use);
                    return;
                case "TActionCardDisable":
                case "TActionCardDestroy":
                {
                    // 상대 아이템 무력화(거상의 눈 …): 남은 시간 동안 묶은 것으로 친다. 내 아이템이면(반물질 상자 "쓰고 나면 꺼짐") 끈다.
                    if (TargetsOpponentCards(action))
                    {
                        var count = action.TryProp("TargetCount", out var tc) && tc.ValueKind == JsonValueKind.Object
                            ? Math.Max(1, Resolve(tc, owner, source)) : Math.Max(1, owner.Attr("DisableTargets"));
                        Add("빙결", Math.Max(0, _end - _time) * count);
                        // 상대 아이템 파괴(공룡 엄마 · 딜리 …): 승패 예측에서 상대 시뮬의 아이템을 실제로 끄고,
                        // "아이템을 파괴할 때"(공룡 엄마 "공룡 피해 + 이 아이템 피해" …) 반응을 건다.
                        string? sizes = null;
                        if (action.TryProp("Target", out var dt) && dt.ValueKind == JsonValueKind.Object)
                            sizes = string.Join(",", SizeFilter(dt));
                        _controlEvents.Add(new ControlEvent(_time, false, 0, (int)count, Destroy: true, Sizes: sizes));
                        Performed(owner, "Destruction", depth);
                    }
                    else
                    {
                        // "오른쪽 다음 아이템 하나 파괴"(트랙터 빔)는 데이터에 "오른쪽 전부" + DisableTargets 1 로 적혀 있다: 켜진 것 중 앞에서 그 수만.
                        // 예전엔 다 부숴 2회 피해가 1050(실제 300)이었다.
                        var limit = owner.Attr("DisableTargets") is > 0 and var dn ? (int)dn : int.MaxValue;
                        foreach (var target in Targets(action, owner, source).Where(t => !t.Disabled).Take(limit).ToList())
                        {
                            _destroyer = owner;
                            // "파괴되기 전에"(보안 담요 …) 반응은 아직 켜져 있을 때, "무력화되면"(수리 …) 반응은 꺼진 뒤 다른 카드가.
                            // "이 아이템 파괴"(폭죽 · 섬광탄 · 격리실 …)는 데이터에 끄기(Disable)로 적혀 있지만 게임에선 파괴다: 실제 기록의 에너지 전이
                            // "아이템을 파괴할 때"가 폭죽 2 + 섬광탄 1 = 3번 걸렸고, 폭죽의 "파괴될 때 피해"도 들어갔다(12-24 셀프 점검).
                            FireTrigger("TTriggerOnBeforeCardDestroyed", target, depth);
                            target.Disabled = true;
                            FireTrigger("TTriggerOnCardDestroyed", target, depth);
                            _destroyer = null;
                            FireTrigger("TTriggerOnCardDisabled", target, depth);
                            // 내 아이템을 부숴도 "아이템을 파괴했을 때"(Void Render)는 걸린다(Into the Void "양쪽 보드에서 하나씩 파괴").
                            Performed(owner, "Destruction", depth);
                        }
                    }
                    return;
                }
                case "TActionCardRepair":
                    // 무력화된 아이템 되살리기.
                    foreach (var target in Targets(action, owner, source).Where(t => t.Disabled).ToList())
                    {
                        target.Disabled = false;
                        FireTrigger("TTriggerOnCardRepaired", target, depth);
                    }
                    return;
                case "TActionPlayerModifyAttribute":
                {
                    // 전투 중 내 능력치 변화: 최대 체력이 오르면 현재 체력도 같이 오르므로 회복으로 친다(귀걸이, 영원한 생명 …).
                    // 피해 감소(무적 물약)는 그 시간 동안 받을 피해를 막는 것 — 버티기로 어림하지 않고 넘긴다.
                    if (TargetsOpponent(action))
                        return;
                    var attr = Str(action, "AttributeType");
                    var v = Value(action, owner, source);
                    if (Str(action, "Operation") == "Subtract")
                        v = -v;
                    if (attr == "PercentDamageReduction" && v > 0 &&
                        action.TryProp("Duration", out var duration) && duration.ValueKind == JsonValueKind.Object &&
                        duration.TryProp("DurationInMs", out var ms) && ms.ValueKind == JsonValueKind.Number)
                    {
                        _guards.Add((_time, ms.GetDouble() / 1000.0, Math.Min(1, v / 100.0)));
                        return;
                    }
                    if (attr == "HealthMax" && v > 0)
                    {
                        Add("회복", v);
                        _healthGain += v;
                        if (_dynamicAuras.Count > 0 && _dynamicDeps.Contains("HealthMax"))
                            RefreshDynamicAuras();
                        Performed(owner, "Heal", depth);
                    }
                    return;
                }
                case "TActionCardForceUse":
                    // 다른 아이템을 바로 쓰게 한다(배고픈 칼날 …). 연쇄 폭주를 막으려고 깊이를 본다.
                    if (depth + 1 >= MaxDepth || _forcing >= 3)
                        return;
                    _forcing++;
                    try
                    {
                        // 자기 자신 쓰기는 "쓸 때" 반응에서만 막는다(무한 반복). 반딧불 랜턴 "격노가 끝나면 이것을 사용"처럼
                        // 다른 계기면 자기도 쓴다: 막던 때 09:55 랜턴 실제 18회 vs 시뮬 12, 08:51 40 vs 29.
                        var selfOk = TriggerType(ability) is not ("TTriggerOnCardFired" or "TTriggerOnItemUsed" or "TTriggerOnBeforeItemUsed");
                        foreach (var target in Targets(action, owner, source).ToList())
                            if (selfOk || !ReferenceEquals(target, owner))
                                // 강제 사용도 다중 시전: 반딧불 랜턴(다중 3) "격노가 끝나면 사용"이 1번만 나가 10:03~10:07 실제 9 vs 시뮬 7(3+3+1).
                                Fire(target, Math.Max(1, (int)Math.Round(target.Attr("Multicast"))));
                    }
                    finally
                    {
                        _forcing--;
                    }
                    return;
                case "TActionPlayerBurnRemove":
                case "TActionPlayerPoisonRemove":
                {
                    // 내 화상/독 줄이기: 자해 독만 시뮬레이션하므로 그만큼 줄인다.
                    if (TargetsOpponent(action))
                        return;
                    if (type == "TActionPlayerPoisonRemove")
                        _selfPoison = Math.Max(0, _selfPoison - Value(action, owner, source));
                    return;
                }
                case "TActionPlayerDamage":
                {
                    if (!TargetsOpponent(action))
                        return;
                    // 한 타가 상대 최대 체력을 넘는 만큼은 쓸모없다(과잉 피해): 룬 칼날 "극대화할 때마다 피해 2배"처럼
                    // 끝없이 불어나는 효과가 30초 합계를 수십억으로 만들어 추천을 망치지 않게.
                    var dealt = Math.Min(Value(action, owner, source) * DamageCritFactor(owner, use), OverkillCap);
                    Add("피해", dealt);
                    if (dealt > 0)
                        _hitTimes.Add(new HitTime(_time, false));
                    var who = owner.Info.DisplayName ?? "?";
                    _byCard[who] = _byCard.GetValueOrDefault(who) + dealt;
                    _hits[who] = _hits.GetValueOrDefault(who) + 1;
                    // 흡혈: 준 피해만큼 내 체력을 회복한다(막자사발이 오른쪽 무기에 준다).
                    if (owner.Attr("Lifesteal") > 0)
                    {
                        var healed = dealt * Math.Min(1, owner.Attr("Lifesteal") / 100.0);
                        Add("회복", healed);
                        _lifestealWaste += healed * LifestealWaste;
                    }
                    Performed(owner, "Damage", depth);
                    return;
                }
                case "TActionPlayerPoisonApply":
                {
                    // 독 · 화상도 게임에서는 극대화한다(12-23 용의 혀 3회 독 30+40+50 에 극대화 50 = 실제 170). 하지만 기대 배율을 곱하면
                    // 과거 전투 승패가 나빠져 아직 넣지 않았다(StatusCrit 0): 670판 613 → 607, 12-24 다시 재도 493판 426 → 421(다른 과대 요인과 함께 맞춰야 함).
                    var v = Value(action, owner, source) * StatusCritFactor(owner, use);
                    var toOpponent = TargetsOpponent(action);
                    if (toOpponent)
                    {
                        _oppPoison += v;
                        Add("독", v);
                        var pw = owner.Info.DisplayName ?? "?";
                        _poisonByCard[pw] = _poisonByCard.GetValueOrDefault(pw) + v;
                    }
                    else
                    {
                        _selfPoison += v;
                    }
                    StatusChanged(burn: false);
                    Performed(owner, "Poison", depth, onSelf: !toOpponent);
                    return;
                }
                case "TActionPlayerBurnApply":
                {
                    var v = Value(action, owner, source) * StatusCritFactor(owner, use);
                    _oppBurn += v;
                    StatusChanged(burn: true);
                    Add("화상", v);
                    var bw = owner.Info.DisplayName ?? "?";
                    _burnByCard[bw] = _burnByCard.GetValueOrDefault(bw) + v;
                    Performed(owner, "Burn", depth);
                    return;
                }
                case "TActionPlayerRageApply":
                    if (!TargetsOpponent(action))
                        GainRage(Value(action, owner, source), depth);
                    return;
                case "TActionPlayerRegenApply":
                {
                    var v = Value(action, owner, source);
                    _selfRegen += v;
                    Add("재생", v);
                    if (_dynamicAuras.Count > 0 && _dynamicDeps.Contains("HealthRegen"))
                        RefreshDynamicAuras();
                    Performed(owner, "Regen", depth);
                    return;
                }
                case "TActionPlayerShieldApply":
                {
                    var v = Value(action, owner, source) * CritFactor(owner, use);
                    Add("보호막", v);
                    GainShield(v);
                    Performed(owner, "Shield", depth);
                    return;
                }
                case "TActionPlayerHeal":
                    Add("회복", Value(action, owner, source) * CritFactor(owner, use));
                    Performed(owner, "Heal", depth);
                    return;
                case "TActionCardFreeze":
                case "TActionCardSlow":
                {
                    var freeze = type == "TActionCardFreeze";
                    var seconds = Value(action, owner, source) / 1000.0;
                    var atEnemyItem = _enemyTrigger && action.TryProp("Target", out var ft) && ft.ValueKind == JsonValueKind.Object &&
                                      Str(ft, "$type") == "TTargetCardTriggerSource";
                    var targetsAttr = owner.Attr(freeze ? "FreezeTargets" : "SlowTargets");
                    var allHands = action.TryProp("Target", out var ah) && ah.ValueKind == JsonValueKind.Object &&
                                   Str(ah, "TargetSection") is "AllHands";
                    // 양쪽 아이템 중 무작위 N개(요정 "아무 아이템이나 1초 감속 · 빙결"): 상대 쪽에 걸릴 확률만큼만 상대에, 나머지는 내 쪽에.
                    // 둘 다 다 걸던 때는 PSoeiro 전 상대 하마딜로 실제 10회 · 시뮬 6, 납땜총 14 · 9 로 상대를 너무 묶었음.
                    // 상대 보드 수는 모르니 6개로 어림(Performed 와 같은 값).
                    var opponentShare = 1.0;
                    if (allHands && targetsAttr > 0 && Str(ah, "$type") == "TTargetCardRandom")
                    {
                        var own = _board.Count(u => u != source && !u.Disabled && u.Cooldown > 0);
                        opponentShare = SimTuning.OpponentItems / (SimTuning.OpponentItems + own);
                    }
                    if (TargetsOpponentCards(action) || atEnemyItem || allHands)
                    {
                        // 대상 수가 없으면 모두(99 = 상대 보드 전부에 나눠 건다).
                        var count = atEnemyItem ? 1 : targetsAttr > 0 ? targetsAttr : 99;
                        Add(freeze ? "빙결" : "감속", seconds * opponentShare * Math.Min(count, 10));
                        _controlEvents.Add(new ControlEvent(_time, freeze, seconds * opponentShare, (int)count));
                    }
                    var ownTargets = new List<Unit>();
                    // 양쪽 무작위면 내 쪽에 걸리는 건 (1 − 상대 몫)번에 한 번: 그만큼만 "내 아이템이 감속 · 빙결됐다" 반응을 낸다(요정 고리).
                    var ownHit = true;
                    if (opponentShare < 1)
                    {
                        _ownHitCarry += 1 - opponentShare;
                        ownHit = _ownHitCarry >= 1 - 1e-9;
                        if (ownHit)
                            _ownHitCarry -= 1;
                    }
                    if (!(TargetsOpponentCards(action) || atEnemyItem))
                    {
                        foreach (var target in Targets(action, owner, source, targetsAttr))
                        {
                            target.SlowLeft += freeze ? 0 : seconds * (opponentShare < 1 ? 1 - opponentShare : 1) * Resist(target, false);
                            if (!ownHit)
                                continue;
                            ownTargets.Add(target);
                            AttributeChanged(target, freeze ? "Freeze" : "Slow", gain: true, depth);
                        }
                    }
                    // "빙결 · 감속할 때" 반응(거품껌 바닥 보호막 · 핫 박스 충전 · 굴절기 …)은 건 대상마다 한 번씩.
                    // 상대 아이템에 건 것도 센다: zoommie(거품껌 바닥 보호막 14000 · 피자 24회 · 핫 박스 18회)가 대상마다 셀 때만 맞고,
                    // 전체 기록 시전 오차 238 → 209. 대상 수를 모르면(모두) 상대 보드를 6개로 어림.
                    // 굴절기는 이러면 많게 나온다(enma 438 → 662) — 무지개 물약만의 예외일 수 있어 남김.
                    // "이것을 감속하면"(헤비 크로스보우 "가속 · 감속받으면 피해 +", 드라우즈드롭 "감속받으면 재장전")은 트리거 Target 이
                    // 이 카드 — 실제로 감속된 내 아이템에만 걸린다. 다 걸던 때 SlavOwner 전 크로스보우 피해 6095 vs 실제 1904.
                    if (!(TargetsOpponentCards(action) || atEnemyItem))
                        Performed(owner, freeze ? "Freeze" : "Slow", depth, affected: ownTargets);
                    else
                    {
                        var n = atEnemyItem ? 1 : (int)Math.Min(targetsAttr > 0 ? targetsAttr : 99, SimTuning.OpponentItems);
                        for (var i = 0; i < n; i++)
                            Performed(owner, freeze ? "Freeze" : "Slow", depth, affected: Array.Empty<Unit>());
                    }
                    return;
                }
                case "TActionCardHaste":
                {
                    var seconds = Value(action, owner, source) / 1000.0;
                    var hasted = Targets(action, owner, source, owner.Attr("HasteTargets")).ToList();
                    // 게임은 반응을 줄에 세우고 전제는 그때 본다: "가속을 얻으면" 반응은 지금 전제로 모아 두고,
                    // "가속할 때"(Immediate 우선: 비스트 콜 "걸쇠 풀기") 를 먼저 한 뒤 실행한다. 바로 실행하던 때는
                    // 비스트 콜 "친구를 가속하면 그 옆도 가속"이 걸쇠가 안 풀린 채 친구 → 옆 친구 → … 로 이어져
                    // 헤비 크로스보우가 한 번에 여러 번 가속(02:48 피해 14481 vs 실제 5758).
                    var changed = new List<(JsonElement Ability, Unit Unit, Unit Card)>();
                    var hastePool = ExpectedRandom ? RandomPool(action, owner, source, hasted.Count) : null;
                    if (hastePool is not null)
                        foreach (var u in hastePool)
                            u.HasteLeft += seconds * hasted.Count / hastePool.Count;
                    foreach (var target in hasted)
                    {
                        if (hastePool is null)
                            target.HasteLeft += seconds;
                        _hasteTimes.Add(_time);
                        foreach (var (ab, un) in CollectAttributeChanged(target, "Haste", gain: true, depth))
                            changed.Add((ab, un, target));
                        Add("가속", seconds);
                    }
                    // "가속할 때"(울버린 "가속할 때마다 피해 +40", 레이스 칼 "가속할 때마다 충전")는 가속한 아이템 하나마다.
                    // 45단계에서 행동마다로 바꿨었지만 그건 비스트 콜 연쇄 가속(50단계에서 고침) 탓이었음: 고친 뒤 기록 전체
                    // 울버린 피해 합 실제 37146 · 아이템마다 37735 · 행동마다 24643, 레이스 칼 13 · 13 · 9.
                    var phase = _hastePhase;
                    try
                    {
                        _hastePhase = 1;
                        foreach (var h in hasted)
                            Performed(owner, "Haste", depth, affected: new[] { h });
                        _hastePhase = 2;
                        if (hasted.Count > 0)
                            Performed(owner, "Haste", depth, affected: hasted);
                    }
                    finally
                    {
                        _hastePhase = phase;
                    }
                    // 양쪽 모두(섬광 수류탄 "모든 아이템 가속, 가속할 때마다 템포 1")는 상대 아이템도 가속한다: 상대 보드는 모르니
                    // 6개로 어림(감속과 같은 값). 내 쪽만 세던 때 00:33 Industry Plant 드래그 레이서(템포 8로 피해 2배) 실제 2575 vs 시뮬 1050.
                    if (action.TryProp("Target", out var hs) &&
                        hs.ValueKind == JsonValueKind.Object && Str(hs, "TargetSection") is "AllHands" && (Str(hs, "$type") != "TTargetCardRandom" || owner.Attr("HasteTargets") <= 0))
                        for (var i = 0; i < Math.Min(owner.Attr("HasteTargets") > 0 ? owner.Attr("HasteTargets") - hasted.Count : 99, SimTuning.OpponentItems); i++)
                            Performed(owner, "Haste", depth, affected: Array.Empty<Unit>());
                    foreach (var (ab, un, card) in changed)
                        Execute(ab, un, card, depth + 1);
                    return;
                }
                case "TActionCardCharge":
                {
                    var ms = Value(action, owner, source);
                    var charged = Targets(action, owner, source, owner.Attr("ChargeTargets")).ToList();
                    var chargePool = ExpectedRandom ? RandomPool(action, owner, source, charged.Count) : null;
                    foreach (var target in chargePool ?? charged)
                    {
                        if (double.IsNaN(target.Remaining))
                            target.Remaining = target.Cooldown;
                        target.Remaining -= chargePool is null ? ms : ms * charged.Count / chargePool.Count;
                    }
                    Add("충전", ms / 1000.0 * charged.Count);
                    Performed(owner, "Charge", depth, affected: charged);
                    // "충전을 받으면"(킹 바이티 …): 받은 쪽 기준.
                    foreach (var target in charged)
                        FireTrigger("TTriggerOnCardCharged", target, depth);
                    return;
                }
                case "TActionCardFlyingStart":
                case "TActionCardFlyingStop":
                case "TActionCardFlyingToggle":
                {
                    // 비행 시작/종료(올리 · 마법 융단 …): 상태를 바꾸고, "날기 시작할 때" 효과와 비행 오라를 다시 본다.
                    // 토글(스카이테러 …)은 대상마다 날고 있으면 내리고, 아니면 날게 한다.
                    var toggle = type == "TActionCardFlyingToggle";
                    var start = type == "TActionCardFlyingStart";
                    var changed = Targets(action, owner, source, Math.Max(1, owner.Attr("FlyingTargets")))
                        .Where(t => toggle || (t.Attr("Flying") > 0) != start)
                        .Select(t => (Unit: t, Start: toggle ? t.Attr("Flying") <= 0 : start)).ToList();
                    foreach (var (target, up) in changed)
                        target.Attrs["Flying"] = up ? 1 : 0;
                    if (changed.Count == 0)
                        return;
                    RefreshFlyingAuras();
                    foreach (var (target, up) in changed)
                    {
                        FireTrigger(up ? "TTriggerOnCardStartedFlying" : "TTriggerOnCardStoppedFlying", target, depth);
                        // "비행 수치가 바뀔 때"(헤드셋 "내 아이템이 비행을 시작하면 그것을 가속 2초")도 건다:
                        // 안 걸던 때 10:07 lgss.xs 다람쥐 슈트 실제 7 vs 시뮬 4.
                        AttributeChanged(target, "Flying", up, depth);
                    }
                    return;
                }
                case "TActionCardBeginSandstorm":
                    _stormAt = Math.Min(_stormAt, _time);
                    return;
                case "TActionCardEnchantRandom":
                    return; // 전투 시작 전에 EnchantAtStart 가 붙였다.
                case "TActionCardTransform":
                {
                    // 바뀌는 것은 대상이다: 재활용 쓰레기통 "소형 물약을 쓰면 그것을 다른 소형 물약으로"(TriggerSource).
                    // 예전엔 늘 이 카드 자신을 바꿔 쓰레기통이 첫 물약 사용에 물약으로 변해 버렸다(사용자 지적 "쓰레기통 계산 된 거냐").
                    var victim = owner;
                    if (action.TryProp("Target", out var tt) && tt.ValueKind == JsonValueKind.Object)
                    {
                        var tType = Str(tt, "$type");
                        if (tType == "TTargetCardTriggerSource")
                            victim = source;
                        else if (tType is not null && tType != "TTargetCardSelf")
                        {
                            // 바꿀 대상이 없으면 아무 일도 없다(예전엔 이 카드 자신이 바뀌었다: 쇠톱 "적 중형 아이템을 …").
                            if (Targets(action, owner, source, 1).FirstOrDefault() is not { } found)
                                return;
                            victim = found;
                        }
                        if (victim != owner && tt.TryProp("Conditions", out var tc) && tc.ValueKind == JsonValueKind.Object &&
                            !Condition(tc, victim, owner))
                            return;
                    }
                    TransformInCombat(action, victim, source);
                    return;
                }
                case "TActionCardReload":
                    foreach (var target in Targets(action, owner, source, owner.Attr("ReloadTargets")))
                    {
                        // 재장전 양(ReloadAmount: 항구 "탄약 4 재장전")만큼, 최대 탄약까지. 양이 없으면 가득.
                        var amount = owner.Attr("ReloadAmount");
                        var max = target.Attr("AmmoMax");
                        SetAmmo(target, amount > 0 ? Math.Min(max, target.Ammo + amount) : max);
                    }
                    Performed(owner, "Reload", depth);
                    return;
                case "TActionCardModifyAttribute":
                {
                    var attr = Str(action, "AttributeType");
                    if (attr is null)
                        return;
                    var value = Value(action, owner, source);
                    var multiply = Str(action, "Operation") == "Multiply";
                    // "Subtract" 는 값을 뺀다: 바다그림자 "쓸 때마다 이 아이템 대기 +3초"는 대기 감소에서 3초를 빼는 것.
                    if (Str(action, "Operation") == "Subtract")
                        value = -value;
                    // 상대 아이템 대기 늘리기(원자 시계 "적 아이템 하나 대기 +1초"): 상대 쪽 시뮬로 보낸다(받는 쪽이 켜진 아이템에 나눠 더함).
                    // 예전엔 대상(상대 손)이 없어 아무 일도 안 해 09:49 YeroOne 박쥐 실제 4회 vs 시뮬 7.
                    var cdAdd = attr == "CooldownMax" ? value : attr == "FlatCooldownReduction" ? -value : 0;
                    if (cdAdd > 0 && !multiply && action.TryProp("Target", out var mt) && mt.ValueKind == JsonValueKind.Object &&
                        (Str(mt, "TargetSection") ?? "").StartsWith("Opponent", StringComparison.Ordinal))
                    {
                        var n = Str(mt, "$type") == "TTargetCardRandom" ? Math.Max(1, action.TryProp("TargetCount", out var tcn) && tcn.ValueKind == JsonValueKind.Object ? (int)Resolve(tcn, owner, source) : 1) : (int)SimTuning.OpponentItems;
                        _controlEvents.Add(new ControlEvent(_time, false, 0, n, CooldownAdd: cdAdd));
                        return;
                    }
                    // 무작위 대상 하나의 대기 바꾸기(시간의 손 "다른 도구 하나 대기 −1초")는 기대값으로 후보 모두에 나눈다:
                    // 돌아가며 고르면 같은 아이템(얼음 집게)에 몰려 1초 대기가 돼 10:19 Cozachy 실제 6 vs 시뮬 15.
                    if (!multiply && attr is "FlatCooldownReduction" or "PercentCooldownReduction" or "CooldownMax" &&
                        action.TryProp("Target", out var rt) && rt.ValueKind == JsonValueKind.Object && Str(rt, "$type") == "TTargetCardRandom")
                    {
                        var picked = Targets(action, owner, source).ToList();
                        var pool = Targets(rt, owner, source, 99).ToList();
                        if (picked.Count > 0 && pool.Count > picked.Count)
                        {
                            var each = value * picked.Count / pool.Count;
                            foreach (var u in pool)
                                u.Attrs[attr] = u.Attr(attr) + each;
                            return;
                        }
                    }
                    foreach (var target in Targets(action, owner, source))
                        target.Attrs[attr] = multiply ? target.Attr(attr) * value : target.Attr(attr) + value;
                    return;
                }
                default:
                    _unsupported.Add(Name(owner, ability));
                    return;
            }
        }

        /// <summary>
        /// 무작위 대상 N개(TTargetCardRandom)를 고른 행동의 후보 전체 — 고른 수보다 후보가 많을 때만. 가속 · 충전량을 기대값으로 나눠 줄 때 쓴다.
        /// </summary>
        private List<Unit>? RandomPool(JsonElement action, Unit owner, Unit source, int picked)
        {
            if (picked <= 0 || !action.TryProp("Target", out var rt) || rt.ValueKind != JsonValueKind.Object || Str(rt, "$type") != "TTargetCardRandom")
                return null;
            var pool = Targets(rt, owner, source, 99).ToList();
            return pool.Count > picked ? pool : null;
        }

        // ───────────────────────── 값 · 대상 · 조건 ─────────────────────────

        private static readonly Dictionary<string, string> ActionAttribute = new()
        {
            ["TActionPlayerDamage"] = "DamageAmount",
            ["TActionPlayerHeal"] = "HealAmount",
            ["TActionPlayerShieldApply"] = "ShieldApplyAmount",
            ["TActionPlayerPoisonApply"] = "PoisonApplyAmount",
            ["TActionPlayerBurnApply"] = "BurnApplyAmount",
            ["TActionPlayerRegenApply"] = "RegenApplyAmount",
            ["TActionPlayerRageApply"] = "RageApplyAmount",
            ["TActionPlayerTempoApply"] = "TempoApplyAmount",
            ["TActionCardFreeze"] = "FreezeAmount",
            ["TActionCardSlow"] = "SlowAmount",
            ["TActionCardHaste"] = "HasteAmount",
            ["TActionCardCharge"] = "ChargeAmount",
            ["TActionCardReload"] = "ReloadAmount",
        };

        private double Value(JsonElement action, Unit owner, Unit source)
        {
            foreach (var prop in new[] { "Value", "ReferenceValue" })
            {
                if (action.TryProp(prop, out var value) && value.ValueKind == JsonValueKind.Object)
                    return Resolve(value, owner, source);
            }
            var type = Str(action, "$type") ?? "";
            return ActionAttribute.TryGetValue(type, out var attr) ? owner.Attr(attr) : 0;
        }

        private double Resolve(JsonElement value, Unit owner, Unit source)
        {
            var type = Str(value, "$type");
            double result;
            switch (type)
            {
                case "TFixedValue":
                    result = Num(value, "Value");
                    break;
                case "TReferenceValueCardAttribute":
                case "TReferenceValueCardAttributeUnscaled":
                {
                    var attr = Str(value, "AttributeType") ?? "";
                    var target = value.TryProp("Target", out var t) && t.ValueKind == JsonValueKind.Object ? Targets(t, owner, source).FirstOrDefault() : owner;
                    // 게임의 CooldownMax 는 줄거나 늘어난 지금 대기다: 용의 혀 "대기 1초마다 화상, 쓸 때마다 대기 +2초"는 쓸수록 커진다.
                    result = Effective(target ?? owner, attr ?? "");
                    if (result == 0)
                        result = Num(value, "DefaultValue");
                    break;
                }
                case "TReferenceValueAttributeChange":
                    // 방금 바뀐 양(아나콘다 "분노를 얻을 때마다 얻은 분노 ×2 만큼 피해 +"): PlayerGained 가 넘긴 값.
                    result = _lastChange;
                    break;
                case "TReferenceValueCardTagCount":
                {
                    // 대상 카드들의 종류 태그 수(지게차 "다른 아이템의 서로 다른 종류마다 피해 k"). Distinct 면 겹치는 종류는 한 번.
                    if (!value.TryProp("Target", out var tt) || tt.ValueKind != JsonValueKind.Object)
                    {
                        result = Num(value, "DefaultValue");
                        break;
                    }
                    var tagged = Targets(tt, owner, source, 99).ToList();
                    var distinct = !value.TryProp("Distinct", out var dv) || dv.ValueKind != JsonValueKind.False;
                    result = distinct
                        ? tagged.SelectMany(u => u.Types).Distinct().Count()
                        : tagged.Sum(u => u.Types.Count());
                    break;
                }
                case "TReferenceValueCardCount":
                    // 조건 맞는 카드 수(필멸의 고리 "흡혈 무기 수 × k 피해" …).
                    result = value.TryProp("Target", out var ct) && ct.ValueKind == JsonValueKind.Object
                        ? Targets(ct, owner, source, 99).Count()
                        : Num(value, "DefaultValue");
                    break;
                case "TReferenceValueCardAttributeAggregate":
                {
                    // 대상 카드들의 속성 합(괴물 구슬 "적 아이템에 걸린 감속 1초마다 피해 100"). 상대 카드 상태는 모르니
                    // 감속 · 빙결은 내가 건 것(_controlEvents)이 아직 남은 양으로 어림: 대상 하나마다 남은 시간(ms).
                    var attr = Str(value, "AttributeType") ?? "";
                    var section = value.TryProp("Target", out var at) && at.ValueKind == JsonValueKind.Object ? Str(at, "TargetSection") ?? "" : "";
                    if (attr is "Slow" or "Freeze")
                    {
                        var freeze = attr == "Freeze";
                        if (section.Contains("Opponent"))
                        {
                            var items = SimTuning.OpponentItems;
                            result = _controlEvents.Where(e => !e.Destroy && e.CooldownAdd == 0 && e.Freeze == freeze)
                                .Sum(e => Math.Min(e.Count, items) * Math.Max(0, e.Seconds - (_time - e.Time))) * 1000;
                        }
                        else
                        {
                            var units = value.TryProp("Target", out var ut) && ut.ValueKind == JsonValueKind.Object ? Targets(ut, owner, source, 99) : _board;
                            result = units.Sum(u => freeze ? u.FreezeLeft : u.SlowLeft) * 1000;
                        }
                    }
                    else
                    {
                        result = value.TryProp("Target", out var gt) && gt.ValueKind == JsonValueKind.Object
                            ? Targets(gt, owner, source, 99).Sum(u => u.Attr(attr))
                            : Num(value, "DefaultValue");
                    }
                    break;
                }
                case "TReferenceValuePlayerAttribute":
                case "TReferenceValuePlayerAttributeUnscaled":
                {
                    // 내 것은 지금 상태에서, 상대 것은 알 때만(승패 예측) — 모르면 기본값.
                    var opponent = value.TryProp("Target", out var pt) && pt.ValueKind == JsonValueKind.Object &&
                                   Str(pt, "TargetMode") is "Opponent";
                    var attr = Str(value, "AttributeType") ?? "";
                    var stats = opponent ? _opponent : _player;
                    // 템포는 전투 중에 쌓였다 쓰인다(고쟁 "템포만큼 피해 · 보호막", 티켓 테라 "템포마다 회복").
                    // 내 재생은 전투 중 쌓인 값(시작 재생 + 건 재생): 09:12 eclipse114514 Foundation Robe → 커틀러스 실제 6,671 vs 시뮬 1,198.
                    result = !opponent && attr == "Tempo" ? _tempo
                        : !opponent && attr == "HealthRegen" && _running ? _playerRegen + _selfRegen
                        : !opponent && attr == "Shield" && _running ? ShieldNow()
                        : !opponent && attr == "HealthMax" && _running && _healthGain > 0 && stats is not null && stats.TryGetValue(attr, out var baseMax) ? baseMax + _healthGain
                        // 걸린 독 · 화상은 전투 중 쌓인다: 능력치 표에 없어 늘 0 으로 보던 때, 리치의 엑토플라즘("상대 독의 3배만큼 회복")
                        // 실제 회복 780 을 0 으로 계산해 진 싸움을 이긴다고 했다.
                        : _running && attr == "Poison" ? (opponent ? _oppPoison : _selfPoison)
                        : _running && attr == "Burn" && opponent ? _oppBurn
                        : stats is not null && stats.TryGetValue(attr, out var pv)
                        ? pv
                        : opponent && attr == "HealthMax" && _opponent is null ? OpponentHealthGuess
                        : Num(value, "DefaultValue");
                    break;
                }
                default:
                    _unsupported.Add($"값 {type}");
                    return 0;
            }
            if (value.TryProp("Modifier", out var mod) && mod.ValueKind == JsonValueKind.Object &&
                mod.TryProp("Value", out var mv) && mv.ValueKind == JsonValueKind.Object)
            {
                var m = Resolve(mv, owner, source);
                result = Str(mod, "ModifyMode") switch
                {
                    "Multiply" => result * m,
                    "Add" => result + m,
                    "Divide" when m != 0 => result / m,
                    _ => result,
                };
            }
            return result;
        }

        private static bool TargetsOpponent(JsonElement action) =>
            !action.TryProp("Target", out var t) || t.ValueKind != JsonValueKind.Object ||
            Str(t, "TargetMode") is not "Self";

        private static bool TargetsOpponentCards(JsonElement action) =>
            action.TryProp("Target", out var t) && t.ValueKind == JsonValueKind.Object &&
            (Str(t, "TargetSection") ?? "").Contains("Opponent");

        /// <summary>대상 카드들. JSON의 Target 하나(또는 Action의 Target)를 내 보드 기준으로 푼다.</summary>
        private IEnumerable<Unit> Targets(JsonElement holder, Unit owner, Unit source, double count = 0)
        {
            t_conditionSource = source;
            if (holder.ValueKind != JsonValueKind.Object)
                return new[] { owner };
            var target = holder;
            if (holder.TryProp("Target", out var inner) && inner.ValueKind == JsonValueKind.Object &&
                Str(holder, "$type") is { } ht && !ht.StartsWith("TTarget", StringComparison.Ordinal))
            {
                target = inner;
                // 행동에 대상 수(TargetCount)가 적혀 있고 따로 받은 수가 없으면 그것을 쓴다: 시간의 손 "다른 도구 하나 대기 −1초"
                // (대상 수 1)가 도구 셋을 다 줄여 10:15 Grandfather Klok 멀티툴 실제 6 vs 시뮬 18 · 정밀 캘리퍼스 3 vs 11.
                if (count <= 0 && holder.TryProp("TargetCount", out var htc) && htc.ValueKind == JsonValueKind.Object)
                    count = Resolve(htc, owner, source);
            }
            var type = Str(target, "$type");
            var section = Str(target, "TargetSection") ?? "";
            var mode = Str(target, "TargetMode") ?? "";
            var excludeSelf = target.TryProp("ExcludeSelf", out var ex) && ex.ValueKind == JsonValueKind.True;
            // 상대 아이템 사용에 반응할 때 "그 아이템"(TriggerSource)은 상대 것: 내 카드로 잘못 잡지 않는다.
            if (_enemyTrigger && type == "TTargetCardTriggerSource")
                return Array.Empty<Unit>();

            switch (type)
            {
                case "TTargetCardSelf":
                    return Matches(target, owner, owner) ? new[] { owner } : Array.Empty<Unit>();
                case "TTargetCardTriggerTarget" when !s_triggerTargetAsPool && _triggerAffected is not null:
                    // "그것"(효과를 받은 카드): 정밀 도구 "도구를 가속하면 그 무기 피해 +", 사냥매 "가속된 아이템은 날기 시작".
                    // 예전엔 모르는 대상이라 조건 맞는 보드 전체가 돼, 도구 하나 가속에 모든 무기 피해 +5 · 아이템 전부 날기
                    // (10:37 사냥매 한 번 피해 실제 93 vs 시뮬 94 → 186, 사냥매 34판 합 실제 19389 vs 31328).
                    // 받은 카드를 모르는 반응(재장전 · 파괴 …)은 예전처럼 조건 맞는 보드 전체.
                    return _triggerAffected.Where(u => !u.Disabled && Matches(target, u, owner)).ToList();
                case "TTargetCardTriggerSource":
                    // 조건도 본다: 고기 "탄약이 다 떨어지면(원천 탄약 = 0) 오른쪽 회복 아이템 다중 +1"이 탄약을 쓸 때마다 걸려
                    // 백파이프가 다중 4가 되던 것(09:55 실제 29회 vs 시뮬 78).
                    return Matches(target, source, owner) ? new[] { source } : Array.Empty<Unit>();
                case "TTargetCardPositional":
                {
                    // 기준 카드(Origin): 보통 자기 자신, "TriggerSource"면 발동시킨 카드(비스트 콜 "가속한 친구의 옆").
                    // 늘 자기 옆으로 잡던 때 비스트 콜이 제 옆 헤비 크로스보우를 친구 하나 가속할 때마다 가속(피해 5722 vs 실제 669).
                    var origin = Str(target, "Origin") == "TriggerSource" && !source.IsSkill ? source : owner;
                    if (origin.Index < 0)
                        return Array.Empty<Unit>();
                    var left = _board.ElementAtOrDefault(origin.Index - 1);
                    var right = _board.ElementAtOrDefault(origin.Index + 1);
                    var includeOrigin = target.TryProp("IncludeOrigin", out var io) && io.ValueKind == JsonValueKind.True;
                    IEnumerable<Unit?> picked = mode switch
                    {
                        "LeftCard" => new[] { left },
                        "RightCard" => new[] { right },
                        // 천칭 "왼쪽/오른쪽 카드 수" …
                        "AllLeftCards" => _board.Take(origin.Index).ToArray(),
                        "AllRightCards" => _board.Skip(origin.Index + 1).ToArray(),
                        _ => new[] { left, right },
                    };
                    if (includeOrigin)
                        picked = picked.Append(origin);
                    return picked.OfType<Unit>().Where(u => Matches(target, u, owner)).ToList();
                }
            }

            if (section.Contains("Opponent") || section is "SelectionSet")
                return Array.Empty<Unit>();
            var pool = new List<Unit>(_board.Count);
            foreach (var u in _board)
                if (!(excludeSelf && u == owner) && Matches(target, u, owner))
                    pool.Add(u);
            if (section == "SelfNeighbors" && owner.Index >= 0)
                pool = pool.Where(u => Math.Abs(u.Index - owner.Index) == 1).ToList();
            pool = Aggregate(target, pool);

            switch (type)
            {
                case "TTargetCardRandom":
                {
                    if (pool.Count == 0)
                        return pool;
                    // 게임(TTargetCardRandom.SelectRandomCards): 대상 수가 없거나 0 이면 조건에 맞는 것 모두(날씨 기계 "모든 아이템 감속").
                    var n = count <= 0 ? pool.Count : Math.Max(1, (int)Math.Round(count));
                    // 돌아가며 고르는 순서는 자리와 무관하게(이름 순): 게임은 무작위라 자리를 바꿔도 대상 분포가 같은데,
                    // 보드 순서로 돌면 자리만 바꿔도 사냥매 가속이 다른 아이템에 가 "자리 바꾸면 버티기 +88" 같은 가짜 이득이 났다.
                    // 배치 비교 중에만 쓴다(전투 기록 비교에선 보드 순서가 더 잘 맞음 — 사용 횟수 오차 575 vs 602).
                    if (n < pool.Count && PositionFreeRandom)
                        pool = pool.OrderBy(u => u.Info.Name, StringComparer.Ordinal).ThenBy(u => u.Info.Id, StringComparer.Ordinal).ToList();
                    var result = new List<Unit>();
                    for (var i = 0; i < Math.Min(n, pool.Count); i++)
                        result.Add(pool[(_random++ + i) % pool.Count]);
                    return result.Distinct().ToList();
                }
                case "TTargetCardXMost":
                    if (pool.Count == 0)
                        return pool;
                    return new[] { mode.StartsWith("Left", StringComparison.Ordinal) ? pool.First() : pool.Last() };
                default:
                    return pool;
            }
        }

        /// <summary>
        /// "가장 빠른/느린 아이템"(TCardConditionalAttributeLowest/Highest, 선크레스트 "가장 빠른 아이템 충전"): 다른 조건을 거친 후보 중
        /// 그 속성이 가장 낮은/높은 카드 하나(같으면 앞의 것). 게임은 이것을 다른 조건 뒤에 따로 거른다(SortedCardConditionalSet.Aggregate).
        /// 예전엔 모르는 조건이라 모두 맞다고 봐서 선크레스트가 제 보드 아이템 전부를 매번 충전 → 26회(실제 11).
        /// </summary>
        private static List<Unit> Aggregate(JsonElement target, List<Unit> pool)
        {
            if (pool.Count == 0 || !target.TryProp("Conditions", out var c) || c.ValueKind != JsonValueKind.Object)
                return pool;
            var list = Str(c, "$type") == "TCardConditionalAnd" ? Items(c, "Conditions") : new[] { c };
            foreach (var cond in list)
            {
                var kind = Str(cond, "$type");
                // "가장 큰/작은 아이템"(밧줄 "가장 큰 아이템 가속 · 감속", 망각의 대포): 후보 중 그 크기인 카드 모두(게임 TCardConditionalSizeLargest).
                if (kind is "TCardConditionalSizeLargest" or "TCardConditionalSizeSmallest")
                {
                    static int Rank(Unit u) => (u.Info.Size ?? u.Entry.Size) switch { "Large" => 3, "Medium" => 2, _ => 1 };
                    var pick = kind.EndsWith("Largest", StringComparison.Ordinal) ? pool.Max(Rank) : pool.Min(Rank);
                    pool = pool.Where(u => Rank(u) == pick).ToList();
                    continue;
                }
                if (kind is not ("TCardConditionalAttributeLowest" or "TCardConditionalAttributeHighest") || Str(cond, "AttributeType") is not { } attr)
                    continue;
                var best = pool[0];
                foreach (var u in pool.Skip(1))
                    if (kind.EndsWith("Lowest", StringComparison.Ordinal) ? Effective(u, attr) < Effective(best, attr) : Effective(u, attr) > Effective(best, attr))
                        best = u;
                pool = new List<Unit> { best };
            }
            return pool;
        }

        /// <summary>
        /// 조건이 보는 속성 값. 게임의 CooldownMax 는 대기 감소(고정 · 퍼센트)가 반영된 값이라(플러그인이 보내는 값도 그렇다)
        /// 전투 중 줄어든 대기를 본다: 시간의 손 "대기 1초 넘는 도구의 대기 −1초"가 이미 1초 아래인 비스트 콜을 계속 줄여 0.05초까지(7회 vs 실제 2).
        /// </summary>
        /// <summary>
        /// 감속 · 빙결을 덜 받는 비율(PercentSlowReduction · PercentFreezeReduction: 얼음 분쇄기 "빙결을 절반만 받는다" = 50,
        /// 괴물 구슬 감속 100 = 안 받음). 예전엔 이 속성을 안 봐서 02:52 SkibidiTempo(상대 모든 아이템 빙결 −50%, 구슬 감속 면역)를
        /// 너무 묶었다(헌터 썰매 실제 27 vs 시뮬 9).
        /// </summary>
        private static double Resist(Unit unit, bool freeze) =>
            Math.Max(0, 1 - unit.Attr(freeze ? "PercentFreezeReduction" : "PercentSlowReduction") / 100.0);

        private static double Effective(Unit unit, string attr) =>
            attr switch
            {
                "CooldownMax" when unit.Attr("CooldownMax") > 0 => unit.Cooldown,
                // 지금 걸려 있는 남은 시간(ms).
                "Haste" => unit.HasteLeft * 1000,
                "Slow" => unit.SlowLeft * 1000,
                "Freeze" => unit.FreezeLeft * 1000,
                _ => unit.Attr(attr),
            };

        private static bool Matches(JsonElement target, Unit unit, Unit owner) =>
            !target.TryProp("Conditions", out var c) || c.ValueKind != JsonValueKind.Object || Condition(c, unit, owner);

        /// <summary>"발동시킨 카드"(TCardConditionalTriggerSource): 지금 대상을 고르는 효과를 일으킨 카드. Targets 가 정한다.</summary>
        [ThreadStatic] private static Unit? t_conditionSource;

        private static bool Condition(JsonElement c, Unit unit, Unit owner)
        {
            var isNot = c.TryProp("IsNot", out var n) && n.ValueKind == JsonValueKind.True;
            bool result;
            switch (Str(c, "$type"))
            {
                case "TCardConditionalAnd":
                    foreach (var x in Items(c, "Conditions"))
                        if (!Condition(x, unit, owner))
                            return false;
                    return true;
                case "TCardConditionalOr":
                    foreach (var x in Items(c, "Conditions"))
                        if (Condition(x, unit, owner))
                            return true;
                    return false;
                case "TCardConditionalTag":
                case "TCardConditionalHiddenTag":
                {
                    int found = 0, total = 0;
                    foreach (var x in Items(c, "Tags"))
                    {
                        total++;
                        if (unit.Tags.Contains(x.GetString() ?? ""))
                            found++;
                    }
                    result = Str(c, "Operator") switch
                    {
                        "All" => found == total,
                        "None" => found == 0,
                        _ => found > 0,
                    };
                    break;
                }
                case "TCardConditionalSize":
                    result = Items(c, "Sizes").Any(x => x.GetString() == (unit.Info.Size ?? unit.Entry.Size));
                    break;
                case "TCardConditionalType":
                    result = Str(c, "CardType") == (unit.IsSkill ? "Skill" : "Item");
                    break;
                case "TCardConditionalTier":
                    result = Items(c, "Tiers").Any(x => x.GetString() == unit.Info.Tier);
                    break;
                case "TCardConditionalId":
                    result = Str(c, "Id") == unit.Entry.Id;
                    break;
                case "TCardConditionalHasEnchantment":
                {
                    var wanted = Str(c, "Enchantment");
                    var has = unit.Info.Enchantment ?? unit.CombatEnchantment ?? (unit.EnchantedInCombat ? "?" : null);
                    // 게임: 인챈트 == 지정값 — 지정이 없으면 "인챈트 없음"(네온사인 "인챈트 없는 아이템", IsNot 이면 "인챈트된 아이템마다").
                    result = has == wanted;
                    break;
                }
                case "TCardConditionalCanCrit":
                    result = unit.Attr("DamageAmount") > 0 || unit.Attr("HealAmount") > 0 || unit.Attr("ShieldApplyAmount") > 0 ||
                             unit.Attr("PoisonApplyAmount") > 0 || unit.Attr("BurnApplyAmount") > 0;
                    break;
                case "TCardConditionalAttribute":
                {
                    var attr = Str(c, "Attribute") ?? "";
                    var compare = c.TryProp("ComparisonValue", out var cv) && cv.ValueKind == JsonValueKind.Object
                        ? (Str(cv, "$type") == "TFixedValue" ? Num(cv, "Value") : owner.Attr(Str(cv, "AttributeType") ?? ""))
                        : 0;
                    result = Compare(Effective(unit, attr), Str(c, "ComparisonOperator"), compare);
                    break;
                }
                case "TCardConditionalPlayerHero":
                {
                    // "내 영웅의 카드인지"(IsSameAsPlayerHero). 공용 카드는 어느 영웅과도 같지 않다(게임: 다른 영웅 = 내 영웅이 아닌 것).
                    var hero = owner.PlayerHero ?? unit.PlayerHero;
                    if (hero is null)
                        return true;
                    var same = unit.Entry.Heroes.Contains(hero);
                    var wantSame = !(c.TryProp("IsSameAsPlayerHero", out var sh) && sh.ValueKind == JsonValueKind.False);
                    result = same == wantSame;
                    break;
                }
                case "TCardConditionalTriggerSource":
                    // 서빙 접시 "극대화하면 다른 음식 충전", 피글스 보드 "장난감을 쓰면 다른 장난감 충전"(IsNot): 발동시킨 카드 빼고.
                    // 모르는 조건으로 보던 때는 IsNot 에 뒤집혀 늘 틀림 → 아무것도 충전 안 함.
                    result = t_conditionSource is { } src && ReferenceEquals(unit, src);
                    break;
                default:
                    // 모르는 조건(무작위 판정, 상대 상태 등)은 맞는다고 본다 — IsNot 이 붙어도(뒤집어 늘 틀리게 하지 않게).
                    return true;
            }
            return isNot ? !result : result;
        }

        /// <summary>능력의 전제 조건(예: "무기가 하나도 없으면"). 보드 기준으로 센다. 모르는 종류는 맞는다고 본다.</summary>
        private bool Prerequisites(JsonElement ability, Unit owner)
        {
            if (!ability.TryProp("Prerequisites", out var pres) || pres.ValueKind != JsonValueKind.Array)
                return true;
            foreach (var pre in pres.EnumerateArray())
            {
                // "격노 중일 때".
                if (IsEnragedCondition(pre))
                {
                    if (!_enraged)
                        return false;
                    continue;
                }
                if (IsVersus(pre))
                {
                    if (!VersusHolds(pre))
                        return false;
                    continue;
                }
                // "런 N일째 이후"(TRunConditionalCurrentDay).
                if (Str(pre, "$type") == "TPrerequisiteRun" && pre.TryProp("Conditions", out var rc) &&
                    rc.ValueKind == JsonValueKind.Object && Str(rc, "$type") == "TRunConditionalCurrentDay")
                {
                    if (t_day <= 0 || !Compare(t_day, Str(rc, "ComparisonOperator"), Num(rc, "CurrentDay")))
                        return false;
                    continue;
                }
                // "상대가 독/화상 상태일 때"(바실리스크 송곳니 "적이 중독이면 극대화 +75%" …): 내 쪽에 독/화상을 거는 카드가 있어야 켜진다.
                if (Str(pre, "$type") == "TPrerequisitePlayer" && pre.TryProp("Subject", out var foe) &&
                    foe.ValueKind == JsonValueKind.Object && Str(foe, "TargetMode") == "Opponent" &&
                    foe.TryProp("Conditions", out var fc) && fc.ValueKind == JsonValueKind.Object &&
                    Str(fc, "Attribute") is "Poison" or "Burn" && Str(fc, "ComparisonOperator") is "GreaterThan" or "GreaterThanOrEqual")
                {
                    var apply = Str(fc, "Attribute") + "ApplyAmount";
                    if (!_all.Any(u => !u.Disabled && (u.Attr(apply) > 0 || u.Abilities.Any(a => a.GetRawText().Contains("TActionPlayer" + Str(fc, "Attribute") + "Apply")))))
                        return false;
                }
                // "체력이 최대의 k 아래/위일 때": 승패 예측이 넘긴 체력 비율로 본다(없으면 예전처럼 건너뜀).
                if (Str(pre, "$type") == "TPrerequisitePlayer" && pre.TryProp("Subject", out var hpWho) &&
                    hpWho.ValueKind == JsonValueKind.Object && hpWho.TryProp("Conditions", out var hc) &&
                    hc.ValueKind == JsonValueKind.Object && Str(hc, "Attribute") == "Health" &&
                    (Str(hpWho, "TargetMode") == "Opponent" ? EnemyHealth : SelfHealth) is { } hpCurve &&
                    hc.TryProp("ComparisonValue", out var hcv) && hcv.ValueKind == JsonValueKind.Object &&
                    Str(hcv, "AttributeType") == "HealthMax")
                {
                    var k = hcv.TryProp("Modifier", out var hm) && hm.ValueKind == JsonValueKind.Object &&
                            hm.TryProp("Value", out var hmv) && hmv.ValueKind == JsonValueKind.Object ? Num(hmv, "Value") : 1;
                    if (!Compare(HealthAt(hpCurve, _time), Str(hc, "ComparisonOperator"), k))
                        return false;
                    continue;
                }
                // 체력 곡선이 없으면(배치 · 전투력 계산) 체력은 가득으로 본다: "최대 체력 50% 아래일 때 옆 아이템 대기 절반"(숨은 호수)이
                // 늘 켜져 09:42 Anaconda 송곳니 실제 8회 vs 시뮬 14.
                if (Str(pre, "$type") == "TPrerequisitePlayer" && pre.TryProp("Subject", out var hpWho2) &&
                    hpWho2.ValueKind == JsonValueKind.Object && hpWho2.TryProp("Conditions", out var hc2) &&
                    hc2.ValueKind == JsonValueKind.Object && Str(hc2, "Attribute") == "Health" &&
                    hc2.TryProp("ComparisonValue", out var hcv2) && hcv2.ValueKind == JsonValueKind.Object &&
                    Str(hcv2, "AttributeType") == "HealthMax")
                {
                    var k2 = hcv2.TryProp("Modifier", out var hm2) && hm2.ValueKind == JsonValueKind.Object &&
                             hm2.TryProp("Value", out var hmv2) && hmv2.ValueKind == JsonValueKind.Object ? Num(hmv2, "Value") : 1;
                    if (!Compare(1.0, Str(hc2, "ComparisonOperator"), k2))
                        return false;
                    continue;
                }
                // "내 보호막이 있을 때"(풍선 봇 "보호막이 있으면 대기 −2초" …): 전투 시작엔 보호막이 0이고 상대 공격에 금방 깎인다.
                // 실제 전투(두리의 풍선 봇 12초 3회 — 늘 켜졌다면 8회)와 맞게 켜지지 않은 것으로 본다.
                if (Str(pre, "$type") == "TPrerequisitePlayer" && pre.TryProp("Subject", out var who) &&
                    who.ValueKind == JsonValueKind.Object && who.TryProp("Conditions", out var pc) &&
                    pc.ValueKind == JsonValueKind.Object && Str(pc, "Attribute") == "Shield" &&
                    Str(pc, "ComparisonOperator") is "GreaterThan" or "GreaterThanOrEqual")
                    return false;
                // 카드 속성끼리 비교(천칭 "왼쪽 수 = 오른쪽 수면 모든 아이템 충전, 다르면 옆만").
                if (Str(pre, "$type") == "TPrerequisiteCardAttributeComparator")
                {
                    var subjects = pre.TryProp("Subject", out var cs) && cs.ValueKind == JsonValueKind.Object
                        ? Targets(cs, owner, owner, 99).ToList() : new List<Unit> { owner };
                    var others = pre.TryProp("SubjectOther", out var co) && co.ValueKind == JsonValueKind.Object
                        ? Targets(co, owner, owner, 99).ToList() : subjects;
                    var a = subjects.FirstOrDefault();
                    var b = others.FirstOrDefault();
                    if (a is null || b is null ||
                        !Compare(a.Attr(Str(pre, "Attribute") ?? ""), Str(pre, "Comparison"), b.Attr(Str(pre, "AttributeOther") ?? Str(pre, "Attribute") ?? "")))
                        return false;
                    continue;
                }
                if (Str(pre, "$type") != "TPrerequisiteCardCount")
                    continue;
                var count = pre.TryProp("Subject", out var subject) && subject.ValueKind == JsonValueKind.Object
                    ? Targets(subject, owner, owner, 99).Count()
                    : 0;
                // 스킬이 "이 카드(Id)가 보드에 1장"을 볼 때(애넥시안 사보타주 "모든 충전 · 빙결 · 감속 · 가속 절반"):
                // 대상 모음은 보드 아이템뿐이라 스킬 자신이 안 세어져 오라가 늘 꺼져 있었다(내 보드 거미 철퇴 충전 그대로).
                if (owner.IsSkill && subject.ValueKind == JsonValueKind.Object && subject.TryProp("Conditions", out var sc) &&
                    sc.ValueKind == JsonValueKind.Object && Str(sc, "$type") == "TCardConditionalId" && Str(sc, "Id") == owner.Entry.Id &&
                    Str(subject, "TargetSection") is "AllBoards" or "SelfBoard" or "SelfHand" or "AllHands")
                    count += _all.Count(u => u.IsSkill && u.Entry.Id == owner.Entry.Id);
                if (!Compare(count, Str(pre, "Comparison"), Num(pre, "Amount")))
                    return false;
            }
            return true;
        }

        /// <summary>트리거의 Subject(누가 그 행동을 했을 때인지)가 이 카드와 맞는지.</summary>
        private bool SubjectMatches(JsonElement ability, Unit owner, Unit performer, bool defaultSelf)
        {
            if (!ability.TryProp("Trigger", out var trigger) || trigger.ValueKind != JsonValueKind.Object ||
                !trigger.TryProp("Subject", out var subject) || subject.ValueKind != JsonValueKind.Object)
                return defaultSelf ? performer == owner : !performer.IsSkill;
            if (Str(subject, "$type") == "TTargetCardSelf")
                return performer == owner;
            // 플레이어가 주어인 트리거(격노할 때 …): 내 쪽이면 맞음.
            if (Str(subject, "$type") is "TTargetPlayerRelative" or "TTargetPlayerAbsolute")
                return Str(subject, "TargetMode") is not ("Opponent");
            if ((Str(subject, "TargetSection") ?? "").Contains("Opponent"))
                return false;
            // "내가 아이템을 파괴하면"(Void Render, 주어 SelfBoard)은 스킬이 파괴해도 걸린다(Into the Void): 09:08 Void Golem 실제 6회.
            if (performer.IsSkill && Str(trigger, "$type") == "TTriggerOnCardPerformedDestruction" &&
                _all.Contains(performer) && Str(subject, "$type") == "TTargetCardSection" &&
                (Str(subject, "TargetSection") ?? "").StartsWith("Self", StringComparison.Ordinal))
                return true;
            return Targets(subject, owner, performer, 99).Contains(performer);
        }

        private static bool Compare(double a, string? op, double b) => op switch
        {
            "Equal" => Math.Abs(a - b) < 1e-9,
            "NotEqual" => Math.Abs(a - b) >= 1e-9,
            "GreaterThan" => a > b,
            "GreaterThanOrEqual" => a >= b,
            "LessThan" => a < b,
            "LessThanOrEqual" => a <= b,
            _ => true,
        };

        /// <summary>"체력 &lt; 최대 체력 × k" 조건의 k(없으면 null).</summary>
        private static double? HealthThreshold(JsonElement ability)
        {
            if (!ability.TryProp("Prerequisites", out var pre) || pre.ValueKind != JsonValueKind.Array)
                return null;
            foreach (var p in pre.EnumerateArray())
            {
                if (Str(p, "$type") != "TPrerequisitePlayer" || !p.TryProp("Subject", out var subject) ||
                    subject.ValueKind != JsonValueKind.Object || !subject.TryProp("Conditions", out var c) ||
                    c.ValueKind != JsonValueKind.Object || Str(c, "Attribute") != "Health" ||
                    !c.TryProp("ComparisonValue", out var cmp) || cmp.ValueKind != JsonValueKind.Object)
                    continue;
                if (Str(cmp, "AttributeType") == "HealthMax")
                    return cmp.TryProp("Modifier", out var m) && m.ValueKind == JsonValueKind.Object &&
                           m.TryProp("Value", out var mv) && mv.ValueKind == JsonValueKind.Object
                        ? Num(mv, "Value")
                        : 1;
            }
            return null;
        }

        private static string? TriggerType(JsonElement ability) =>
            ability.TryProp("Trigger", out var t) && t.ValueKind == JsonValueKind.Object ? Str(t, "$type") : null;

        private static string Name(Unit owner, JsonElement ability) =>
            $"{owner.Info.DisplayName}: {Str(ability, "InternalName") ?? "?"}";

        private static string? Str(JsonElement e, string property) =>
            e.ValueKind == JsonValueKind.Object && e.TryProp(property, out var v) && v.ValueKind == JsonValueKind.String
                ? v.GetString()
                : null;

        private static double Num(JsonElement e, string property) =>
            e.ValueKind == JsonValueKind.Object && e.TryProp(property, out var v) && v.ValueKind == JsonValueKind.Number
                ? v.GetDouble()
                : 0;

        private static JsonElement[] Items(JsonElement e, string property) =>
            e.TryProp(property, out var v) && v.ValueKind == JsonValueKind.Array ? v.EnumerateArray() : Array.Empty<JsonElement>();
    }
}
