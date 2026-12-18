using System.Text.Json;
using BazaarAdvisor.Main.Models;

namespace BazaarAdvisor.Main.Services;

/// <summary>상대 아이템에 건 빙결/감속 하나: 시각(초), 빙결이면 true, 지속(초), 대상 수.</summary>
public readonly record struct ControlEvent(double Time, bool Freeze, double Seconds, int Count, bool Destroy = false, string? Sizes = null);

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
    public double Power => WeightedDamage + Sustain * 0.5 + Control * 25;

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

    public double DamageAt(double seconds) => At(DamageBySecond, seconds);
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

    /// <summary>체력에 반응하는 효과("체력을 잃을 때", "체력이 최대의 k 아래일 때")가 있다.</summary>
    public bool ReactsToHealth { get; init; }

    /// <summary>아이템을 쓴 시각들(초). 승패 예측에서 상대의 "적이 아이템을 쓸 때"(세이렌 · 덫 덩굴 …) 반응에 넘긴다.</summary>
    public IReadOnlyList<double> UseTimes { get; init; } = Array.Empty<double>();

    /// <summary>UseTimes 와 같은 순서로: 그때 쓴 아이템이 내 보드에서 가장 빠른(최대 대기가 가장 짧은) 아이템이었나(빌지 웜 "적이 가장 빠른 아이템을 쓸 때").</summary>
    public IReadOnlyList<bool> UseFastest { get; init; } = Array.Empty<bool>();

    private static double At(IReadOnlyList<double> list, double seconds) =>
        list.Count == 0 ? 0 : list[Math.Clamp((int)Math.Floor(seconds), 0, list.Count - 1)];

    /// <summary>계산하지 못한 효과 이름(시뮬레이션에서 빠진 것).</summary>
    public IReadOnlyList<string> Unsupported { get; init; } = Array.Empty<string>();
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
    private const double Step = 0.05;
    private const int MaxDepth = 4;

    private readonly ICardDatabase _db;

    public BattleSimulator(ICardDatabase db)
    {
        _db = db;
    }

    public ICardDatabase Database => _db;

    private static long s_runs, s_hits;
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, BattleResult> _cache = new();

    /// <summary>캐시로 건너뛴 시뮬 수(진단용).</summary>
    public static long CacheHits => Interlocked.Read(ref s_hits);

    private static string CacheKey(List<CardInfo> board, List<CardInfo> skills, double seconds, CardInfo? upgrade,
        IReadOnlyDictionary<string, int>? player, IReadOnlyDictionary<string, int>? opponent)
    {
        var sb = new System.Text.StringBuilder();
        // 배율이 바뀌면(기록으로 다시 맞춤) 예전 결과를 쓰지 않는다.
        sb.Append(SimTuning.IncomingSlow).Append(',').Append(SimTuning.IncomingFreeze).Append(',').Append(SimTuning.OpponentItems).Append('|');
        void Card(CardInfo c)
        {
            sb.Append(c.TemplateId).Append('/').Append(c.Name).Append('/').Append(c.Tier).Append('/').Append(c.Enchantment)
              .Append('/').Append(c.Socket).Append('/').Append(c.Size).Append('/').Append(c.Type).Append('/').Append(c.InternalName)
              .Append('/').Append(c.SellPrice).Append('/').Append(string.Join(",", c.Tags));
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
                    sb.Append(k).Append('=').Append(v).Append(',');
        }
        return sb.ToString();
    }

    /// <summary>지금까지 돌린 시뮬 수(계산 시간 진단용).</summary>
    public static long RunCount => Interlocked.Read(ref s_runs);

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
    public BattleResult Run(IEnumerable<CardInfo> board, IEnumerable<CardInfo> skills, double seconds = Seconds, CardInfo? upgrade = null,
        IReadOnlyDictionary<string, int>? player = null, IReadOnlyDictionary<string, int>? opponent = null,
        IReadOnlyList<ControlEvent>? incoming = null, IReadOnlyList<double>? enemyUses = null,
        IReadOnlyList<double>? selfHealth = null, IReadOnlyList<double>? enemyHealth = null,
        IReadOnlyList<bool>? enemyFastest = null)
    {
        Interlocked.Increment(ref s_runs);
        // 같은 입력이면 같은 결과(시뮬은 결정적): 추천은 같은 보드를 여러 번 돌리므로 기억해 둔다.
        string? key = null;
        if (incoming is null && enemyUses is null && selfHealth is null && enemyHealth is null)
        {
            var boardList = board.ToList();
            var skillList = skills.ToList();
            key = CacheKey(boardList, skillList, seconds, upgrade, player ?? t_player, opponent);
            if (_cache.TryGetValue(key, out var hit))
            {
                Interlocked.Increment(ref s_hits);
                return hit;
            }
            board = boardList;
            skills = skillList;
        }
        try
        {
            var run = new Simulation(_db, board.Where(c => c.IsItem || c.Type is null).ToList(), skills.ToList(), upgrade,
                player ?? t_player, opponent) { Incoming = incoming, EnemyUses = enemyUses, EnemyFastest = enemyFastest, SelfHealth = selfHealth, EnemyHealth = enemyHealth };
            var result = run.Execute(seconds);
            if (key is not null)
            {
                if (_cache.Count > 20000)
                    _cache.Clear();
                _cache[key] = result;
            }
            return result;
        }
        catch
        {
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
            new Simulation(_db, board, skills.ToList(), null, player ?? t_player).CalibrateLive();
        }
        catch
        {
            // 보정은 덤이다.
        }
    }

    /// <summary>고르면 아이템을 영구 강화하는 이벤트 선택지인지(예: "방어막 아이템 +20 방어막").</summary>
    public bool IsUpgrade(CardInfo card)
    {
        var entry = _db.FindById(card.TemplateId) ?? _db.Find(card.DisplayName);
        if (entry?.Abilities is not { ValueKind: JsonValueKind.Object } abilities)
            return false;
        return abilities.EnumerateObject().Any(p => Simulation.IsUpgradeAbility(p.Value));
    }

    /// <summary>카드 한 장(보드 아이템 또는 스킬)의 전투 중 상태.</summary>
    private sealed class Unit
    {
        public required CardInfo Info { get; init; }
        public required CardEntry Entry { get; init; }
        public required bool IsSkill { get; init; }
        public int Index { get; set; }

        /// <summary>전투 중 인챈트가 붙었다(네온사인 "전투 시작 때 이것과 N개 인챈트") — 무슨 인챈트인지는 무작위라 붙었다는 것만.</summary>
        public bool EnchantedInCombat { get; set; }
        public required Dictionary<string, double> Attrs { get; init; }
        public List<JsonElement> Abilities { get; } = new();
        public List<JsonElement> Auras { get; } = new();
        public HashSet<string> Tags { get; } = new(StringComparer.OrdinalIgnoreCase);
        /// <summary>전투에 보이는 종류(무기 · 기술 · 음식 …): 데이터 + 게임이 보낸 카드 태그(런 중 얻은 종류) + 오라로 얻은 종류.</summary>
        public HashSet<string> ExtraTypes { get; } = new();
        public IEnumerable<string> Types => Entry.Tags.Concat(Info.Tags).Concat(ExtraTypes).Distinct();
        /// <summary>
        /// 남은 대기시간(ms). 게임처럼 남은 값을 깎아 0 이 되면 쓰고 최대치로 되돌린다(BazaarCardDealer 전투 프레임).
        /// 최대 대기가 줄면 남은 값도 같은 만큼 줄고, 늘면 남은 값은 그대로(실제 기록과 비교해 정함 — 디컴파일한 전투 코드는 구버전이라 대기 감소 속성이 없다).
        /// NaN 이면 아직 시작 전(첫 프레임에 최대치로).
        /// </summary>
        public double Remaining = double.NaN;
        public double LastCooldown = double.NaN;
        public double HasteLeft;
        public double SlowLeft;
        public double FreezeLeft;
        public double Ammo;

        /// <summary>쌓인 극대화 확률. 1(100%)이 찰 때마다 "극대화에 성공할 때" 효과를 한 번 발동한다.</summary>
        // 0.5 에서 시작: 확률을 반올림해서 센다(85% 는 첫 번째에 바로 극대화, 10% 는 다섯 번째에). 0 에서 시작하면 높은 확률도 한 번 늦게 터진다.
        public double CritAccumulated = 0.5;

        /// <summary>무력화됨(반물질 상자처럼 한 번 쓰고 꺼짐 …): 더는 쓰이지도, 반응하지도 않는다.</summary>
        public bool Disabled;

        /// <summary>속성 값. 끝없이 불어나는 효과(룬 칼날 "극대화마다 피해 2배" …)는 10만에서 멈춘다(게임도 속성 최댓값이 있다).</summary>
        public double Attr(string name) => Attrs.TryGetValue(name, out var v) ? Math.Min(v, MaxAttribute) : 0;

        public const double MaxAttribute = 100_000;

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
                return Math.Max(Step * 1000, cd);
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
        private int _random;

        private readonly Unit? _upgrade;

        public static bool IsUpgradeAbility(JsonElement ability) =>
            ability.ValueKind == JsonValueKind.Object && TriggerType(ability) == "TTriggerOnCardSelected" &&
            ability.TryGetProperty("Action", out var a) && Str(a, "$type") == "TActionCardModifyAttribute";

        private readonly IReadOnlyDictionary<string, int> _player;

        /// <summary>상대가 내 아이템에 거는 빙결 · 감속(시각순). 대상은 무작위라 덜 묶인 아이템부터 돌아가며 고른다.</summary>
        public IReadOnlyList<ControlEvent>? Incoming { get; init; }
        private int _nextIncoming, _incomingTurn, _nextEnemyUse;
        private readonly List<double> _useTimes = new();
        private readonly List<bool> _useFastest = new();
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
            foreach (var (curve, mode) in new[] { (SelfHealth, "Self"), (EnemyHealth, "Opponent") })
            {
                if (curve is null || HealthAt(curve, time) >= HealthAt(curve, time - Step) - 1e-9)
                    continue;
                var ready = new List<(JsonElement Ability, Unit Unit)>();
                foreach (var unit in _all.Where(u => !u.Disabled))
                {
                    foreach (var ability in unit.Abilities)
                    {
                        if (TriggerType(ability) != "TTriggerOnPlayerAttributeChanged" || !ability.TryGetProperty("Trigger", out var trig) ||
                            Str(trig, "AttributeType") != "Health" || Str(trig, "ChangeType") != "Loss" ||
                            !trig.TryGetProperty("Subject", out var subject) || subject.ValueKind != JsonValueKind.Object ||
                            (Str(subject, "TargetMode") ?? "Self") != mode)
                            continue;
                        if (ability.TryGetProperty("Action", out var act) && act.ValueKind == JsonValueKind.Object &&
                            Str(act, "$type") is "TActionPlayerShieldApply" or "TActionPlayerHeal" && HealthThreshold(ability) is not null)
                            continue;
                        if (!Prerequisites(ability, unit))
                            continue;
                        ready.Add((ability, unit));
                    }
                }
                foreach (var (ability, unit) in ready)
                    Execute(ability, unit, unit, 1);
            }
        }

        /// <summary>상대가 아이템을 쓰는 시각(시각순).</summary>
        public IReadOnlyList<double>? EnemyUses { get; init; }
        public IReadOnlyList<bool>? EnemyFastest { get; init; }

        /// <summary>대상 조건 안의 크기 조건(TCardConditionalSize, And/Or 안까지).</summary>
        private static IEnumerable<string> SizeFilter(JsonElement target)
        {
            if (!target.TryGetProperty("Conditions", out var c) || c.ValueKind != JsonValueKind.Object)
                yield break;
            var stack = new Stack<JsonElement>();
            stack.Push(c);
            while (stack.Count > 0)
            {
                var x = stack.Pop();
                if (Str(x, "$type") == "TCardConditionalSize" && x.TryGetProperty("Sizes", out var sz) && sz.ValueKind == JsonValueKind.Array &&
                    !(x.TryGetProperty("IsNot", out var not) && not.ValueKind == JsonValueKind.True))
                    foreach (var v in sz.EnumerateArray())
                        yield return v.GetString() ?? "";
                if (x.TryGetProperty("Conditions", out var inner) && inner.ValueKind == JsonValueKind.Array)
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
                   (!subject.TryGetProperty("Conditions", out var c) || c.ValueKind != JsonValueKind.Object);
        }

        /// <summary>상대가 아이템을 쓸 때: 트리거 주어가 상대 쪽(OpponentHand …)인 "아이템을 쓸 때" 반응.</summary>
        private void ApplyEnemyUses(double time)
        {
            if (EnemyUses is null)
                return;
            while (_nextEnemyUse < EnemyUses.Count && EnemyUses[_nextEnemyUse] <= time + 1e-9)
            {
                var fastest = EnemyFastest is { } ef && _nextEnemyUse < ef.Count ? ef[_nextEnemyUse] : (bool?)null;
                _nextEnemyUse++;
                var ready = new List<(JsonElement Ability, Unit Unit)>();
                foreach (var unit in _all.Where(u => !u.Disabled))
                {
                    foreach (var ability in unit.Abilities)
                    {
                        if (TriggerType(ability) != "TTriggerOnItemUsed" || !ability.TryGetProperty("Trigger", out var trig) ||
                            !trig.TryGetProperty("Subject", out var subject) || subject.ValueKind != JsonValueKind.Object ||
                            !EnemySubject(subject) || !Prerequisites(ability, unit))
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
                if (e.Destroy)
                {
                    // 파괴: 크기 조건에 맞는 켜진 아이템 중 차례대로(무작위 대신 돌아가며).
                    var sizes = string.IsNullOrEmpty(e.Sizes) ? null : e.Sizes.Split(',');
                    var alive = _board.Where(u => !u.Disabled && (sizes is null || sizes.Contains(u.Info.Size ?? u.Entry.Size))).ToList();
                    foreach (var u in alive.Skip(turn % Math.Max(1, alive.Count)).Concat(alive).Distinct().Take(Math.Max(1, e.Count)).ToList())
                    {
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
                        if (e.Freeze) u.FreezeLeft += share * SimTuning.IncomingFreeze; else u.SlowLeft += share * SimTuning.IncomingSlow;
                    }
                    continue;
                }
                foreach (var u in picked)
                {
                    if (e.Freeze)
                        u.FreezeLeft += e.Seconds;
                    else
                        u.SlowLeft += e.Seconds;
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
                foreach (var ability in owner.Abilities)
                {
                    if (TriggerType(ability) != "TTriggerOnFightStarted" || !ability.TryGetProperty("Action", out var action) ||
                        Str(action, "$type") != "TActionCardEnchantRandom" || !action.TryGetProperty("Target", out var target))
                        continue;
                    if (Str(target, "$type") == "TTargetCardSelf")
                    {
                        if (owner.Info.Enchantment is null)
                            owner.EnchantedInCombat = true;
                        continue;
                    }
                    var count = (int)Math.Max(1, owner.Attr("EnchantTargets"));
                    foreach (var u in _board.Where(u => u != owner && u.Info.Enchantment is null && !u.EnchantedInCombat).Take(count))
                        u.EnchantedInCombat = true;
                }
            }
        }
        private int _spawnTurn;

        /// <summary>
        /// 전투 중 변신(포션 포션 "물약 N개로 바뀐다"): 이 아이템을 끄고 그 자리에 조건에 맞는 아이템 N개를 넣는다.
        /// 무엇이 나올지는 무작위라 후보를 차례로 돌려 고른다(같은 입력엔 같은 결과).
        /// </summary>
        private void TransformInCombat(JsonElement action, Unit owner, Unit source)
        {
            if (owner.IsSkill || owner.Index < 0 || owner.Disabled ||
                !action.TryGetProperty("SpawnContext", out var spawn) || spawn.ValueKind != JsonValueKind.Object ||
                !spawn.TryGetProperty("Groups", out var groups) || groups.ValueKind != JsonValueKind.Array)
                return;
            var count = spawn.TryGetProperty("Limit", out var lim) && lim.ValueKind == JsonValueKind.Object
                ? (int)Math.Round(Resolve(lim, owner, source)) : 1;
            if (count <= 0)
                return;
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
                    if (Str(x, "$type") == "ConstraintTag" && x.TryGetProperty("Tags", out var tl) && tl.ValueKind == JsonValueKind.Array)
                        (x.TryGetProperty("IsNot", out var isn) && isn.ValueKind == JsonValueKind.True ? notTags : tags)
                            .AddRange(tl.EnumerateArray().Select(t => t.GetString() ?? ""));
                    foreach (var p in x.EnumerateObject()) stack.Push(p.Value);
                }
                else if (x.ValueKind == JsonValueKind.Array)
                    foreach (var y in x.EnumerateArray()) stack.Push(y);
            }
            var pool = _sdb.All
                .Where(e => e.Type == "Item" && e.StartingTier != "Legendary" && (sizes.Count == 0 || sizes.Contains(e.Size ?? "")) &&
                            tags.All(t => e.AllTags.Contains(t)) && !notTags.Any(t => e.AllTags.Contains(t)) && e.Id != owner.Entry.Id)
                .OrderBy(e => e.Id)
                .ToList();
            if (pool.Count == 0)
                return;
            owner.Disabled = true;
            var at = _board.IndexOf(owner);
            for (var i = 0; i < count; i++)
            {
                var e = pool[(_spawnTurn++ * 7 + i) % pool.Count];
                var info = new CardInfo { TemplateId = e.Id, Name = e.Name, InternalName = e.Name, Type = "Item", Tier = owner.Info.Tier, Size = e.Size };
                if (Make(_sdb, info, false, at + 1 + i) is not { } unit)
                    continue;
                unit.Ammo = unit.Attr("AmmoMax");
                _board.Insert(Math.Min(_board.Count, at + 1 + i), unit);
                _all.Add(unit);
            }
            for (var k = 0; k < _board.Count; k++)
                _board[k].Index = k;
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
            unit.Tags.UnionWith(card.Tags);
            unit.Tags.UnionWith(entry.AllTags);
            AddObjects(unit.Abilities, entry.Abilities);
            AddObjects(unit.Auras, entry.Auras);
            if (card.Enchantment is not null && entry.EnchantmentData is { } enchants &&
                enchants.TryGetProperty(card.Enchantment, out var ench) && ench.ValueKind == JsonValueKind.Object)
            {
                if (ench.TryGetProperty("Abilities", out var a)) AddObjects(unit.Abilities, a);
                if (ench.TryGetProperty("Auras", out var u)) AddObjects(unit.Auras, u);
                if (ench.TryGetProperty("Tags", out var t) && t.ValueKind == JsonValueKind.Array)
                    unit.Tags.UnionWith(t.EnumerateArray().Select(x => x.GetString() ?? ""));
                if (ench.TryGetProperty("HiddenTags", out var h) && h.ValueKind == JsonValueKind.Array)
                    unit.Tags.UnionWith(h.EnumerateArray().Select(x => x.GetString() ?? ""));
            }
            // 끝낸 퀘스트 보상(능력치 · 능력). 진행은 카드 속성 Quest_N 으로 온다.
            foreach (var quest in ItemQuests.Of(entry).Where(q => q.Done(card)))
            {
                if (quest.Reward.ValueKind != JsonValueKind.Object)
                    continue;
                if (quest.Reward.TryGetProperty("Tiers", out var rt) && rt.ValueKind == JsonValueKind.Object &&
                    rt.TryGetProperty(card.Tier ?? entry.StartingTier ?? "Bronze", out var tierReward) &&
                    tierReward.TryGetProperty("Attributes", out var ra) && ra.ValueKind == JsonValueKind.Object)
                    foreach (var p in ra.EnumerateObject().Where(p => p.Value.ValueKind == JsonValueKind.Number))
                        unit.Attrs[p.Name] = p.Value.GetDouble();
                if (quest.Reward.TryGetProperty("Abilities", out var qa)) AddObjects(unit.Abilities, qa);
                if (quest.Reward.TryGetProperty("Auras", out var qu)) AddObjects(unit.Auras, qu);
                if (quest.Reward.TryGetProperty("HiddenTags", out var qh) && qh.ValueKind == JsonValueKind.Array)
                    unit.Tags.UnionWith(qh.EnumerateArray().Select(x => x.GetString() ?? ""));
            }
            unit.Ammo = unit.Attr("AmmoMax");
            return unit;
        }

        private static void AddObjects(List<JsonElement> list, JsonElement? owner)
        {
            if (owner is { ValueKind: JsonValueKind.Object } o)
                foreach (var ability in o.EnumerateObject().Select(p => p.Value).Where(v => v.ValueKind == JsonValueKind.Object))
                    list.AddRange(SplitOr(ability));
        }

        /// <summary>
        /// "A 또는 B 일 때"(TTriggerOr, 예: "아이템을 쓰거나 극대화가 터질 때") 능력을 조건마다 하나씩으로 나눈다.
        /// 나머지 조건 · 행동은 그대로 두고 Trigger 만 바꾼 복사본.
        /// </summary>
        private static IEnumerable<JsonElement> SplitOr(JsonElement ability)
        {
            if (!ability.TryGetProperty("Trigger", out var trigger) || trigger.ValueKind != JsonValueKind.Object ||
                Str(trigger, "$type") != "TTriggerOr" ||
                !trigger.TryGetProperty("Triggers", out var subs) || subs.ValueKind != JsonValueKind.Array)
            {
                yield return ability;
                yield break;
            }
            foreach (var sub in subs.EnumerateArray())
            {
                var copy = new Dictionary<string, JsonElement>();
                foreach (var p in ability.EnumerateObject())
                    copy[p.Name] = p.Name == "Trigger" ? sub : p.Value;
                yield return JsonSerializer.SerializeToElement(copy);
            }
        }

        public BattleResult Execute(double seconds)
        {
            if (_board.Count == 0 && _all.Count == 0)
                return BattleResult.Empty;

            // 고르는 순간 적용되는 영구 강화(이벤트 선택지).
            if (_upgrade is not null)
                foreach (var ability in _upgrade.Abilities.Where(IsUpgradeAbility))
                    Execute(ability, _upgrade, _upgrade, 0);

            EnchantAtStart();
            ApplyAuras();
            ApplyLiveAttributes();
            foreach (var unit in _board)
                unit.Ammo = unit.Attr("AmmoMax");

            // 전투 시작 효과.
            foreach (var unit in _all)
                foreach (var ability in unit.Abilities)
                    if (TriggerType(ability) == "TTriggerOnFightStarted" && Prerequisites(ability, unit))
                        Execute(ability, unit, unit, 0);

            // 부활: "처음 쓰러질 때" 회복하는 카드(TTriggerOnPlayerDied + 부활 회복/회복). 승패 예측이 체력을 따라갈 때 쓴다.
            var revives = new List<double>();
            foreach (var unit in _all)
            {
                var heal = unit.Abilities
                    .Where(a => TriggerType(a) == "TTriggerOnPlayerDied" && a.TryGetProperty("Action", out var act) &&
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
                        !ability.TryGetProperty("Action", out var act) || act.ValueKind != JsonValueKind.Object ||
                        Str(act, "$type") is not ("TActionPlayerShieldApply" or "TActionPlayerHeal") ||
                        HealthThreshold(ability) is not { } fraction)
                        continue;
                    var once = ability.TryGetProperty("Prerequisites", out var pre) && pre.ValueKind == JsonValueKind.Array &&
                               pre.EnumerateArray().Any(p => Str(p, "$type") == "TPrerequisiteCardCount");
                    lowHealth.Add((fraction, Value(act, unit, unit), once));
                }
            }

            var damageCurve = new List<double> { 0 };
            var sustainCurve = new List<double> { 0 };
            var shieldCurve = new List<double> { 0 };
            var controlCurve = new List<double> { 0 };
            double nextPoison = 1, nextBurn = 0.5, nextSample = 1;
            _end = seconds;
            var sandstorm = false;
            for (var time = Step; time <= seconds + 1e-9; time += Step)
            {
                _time = time;
                ApplyIncoming(time);
                ApplyEnemyUses(time);
                ApplyHealthLoss(time);
                if (_enraged && time + 1e-9 >= _enragedUntil)
                    EndEnrage();
                // 모래폭풍이 시작될 때(30초, 버텨내기 …).
                if (!sandstorm && time + 1e-9 >= SandstormStart)
                {
                    sandstorm = true;
                    if ((_board.FirstOrDefault() ?? _all.FirstOrDefault()) is { } anyone)
                        FireTrigger("TTriggerOnSandstorm", anyone, 0);
                }
                foreach (var unit in _board.ToList())
                {
                    var cooldown = unit.Cooldown;
                    if (cooldown <= 0 || unit.Attr("CooldownDisabled") > 0 || unit.Disabled)
                        continue;
                    if (unit.FreezeLeft > 0)
                    {
                        // 얼어 있으면 대기가 멈춘다(게임: Freeze 값을 프레임마다 50ms 씩 깎고 그동안 대기 진행 0).
                        unit.FreezeLeft = Math.Max(0, unit.FreezeLeft - Step);
                        unit.HasteLeft = Math.Max(0, unit.HasteLeft - Step);
                        unit.SlowLeft = Math.Max(0, unit.SlowLeft - Step);
                        continue;
                    }
                    var rate = unit.SlowLeft > 0 ? 0.5 : 1.0;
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
                        // 대기가 줄면 남은 대기도 같은 비율로 준다(진행 비율 유지). 전체 기록에서 "같은 만큼 빼기"(마법 융단 실제 165 vs 193)나
                        // "자르기만"(134)보다 맞음(154, 전체 시전 오차 154 → 147).
                        unit.Remaining *= cooldown / unit.LastCooldown;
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
                    // 쓰이면 남은 대기를 최대치로 되돌린다(넘친 만큼은 버려진다).
                    unit.Remaining = cooldown;
                    // "아이템을 쓰기 전에"(개구리 골짜기 …): 쓰는 효과보다 먼저.
                    FireTrigger("TTriggerOnBeforeItemUsed", unit, 0);
                    if (unit.Attr("AmmoMax") > 0)
                    {
                        unit.Ammo -= 1;
                        AttributeChanged(unit, "Ammo", gain: false, 0);
                    }
                    Fire(unit, Math.Max(1, (int)Math.Round(unit.Attr("Multicast"))));
                }

                if (time + 1e-9 >= nextPoison)
                {
                    nextPoison += 1;
                    Add("독 피해", _oppPoison);
                    Add("재생 회복", _selfRegen + _playerRegen);
                    Add("자해 독", _selfPoison);
                }
                if (time + 1e-9 >= nextBurn)
                {
                    nextBurn += 0.5;
                    Add("화상 피해", _oppBurn);
                    // 게임 모드 BurnDecrementByAsPercentage 3: 피해를 줄 때마다 연소가 3%씩 준다(옛 규칙은 1씩; 올림, 최소 1).
                    _oppBurn = Math.Max(0, _oppBurn - Math.Max(1, Math.Ceiling(_oppBurn * BurnDecay)));
                }
                if (time + 1e-9 >= nextSample)
                {
                    nextSample += 1;
                    damageCurve.Add(Get("피해") + Get("독 피해") + Get("화상 피해"));
                    sustainCurve.Add(Get("보호막") + Get("회복") + Get("재생 회복") - Get("자해 독"));
                    shieldCurve.Add(Get("보호막"));
                    controlCurve.Add(Get("빙결") + Get("감속") / 2);
                }
            }

            var damage = Get("피해") + Get("독 피해") + Get("화상 피해");
            return new BattleResult
            {
                Totals = new Dictionary<string, double>(_totals),
                DamageByCard = new Dictionary<string, double>(_byCard),
                HitsByCard = new Dictionary<string, int>(_hits),
                UsesByCard = new Dictionary<string, int>(_uses),
                CastsByCard = new Dictionary<string, int>(_casts),
                Revives = revives,
                Guards = _guards.ToList(),
                LowHealth = lowHealth,
                TotalDamage = damage,
                // 버티기는 최대 체력까지만 친다: 흡혈처럼 큰 회복도 받은 피해 이상은 쓸모가 없다(체력은 최대치를 못 넘는다).
                Sustain = Math.Min(Get("보호막") + Get("회복") + Get("재생 회복") - Get("자해 독"), SustainCap),
                Control = Get("빙결") + Get("감속") / 2,
                Unsupported = _unsupported.OrderBy(x => x).ToList(),
                DamageBySecond = damageCurve,
                SustainBySecond = sustainCurve,
                ShieldBySecond = shieldCurve,
                ControlBySecond = controlCurve,
                ControlEvents = _controlEvents.ToList(),
                UseTimes = _useTimes.ToList(),
                UseFastest = _useFastest.ToList(),
                ReactsToEnemy = _all.Any(u => u.Abilities.Any(a => TriggerType(a) == "TTriggerOnItemUsed" &&
                    a.TryGetProperty("Trigger", out var tr) && tr.TryGetProperty("Subject", out var sj) && sj.ValueKind == JsonValueKind.Object &&
                    (Str(sj, "TargetSection") ?? "").Contains("Opponent"))),
                ReactsToHealth = _all.Any(u => u.Abilities.Concat(u.Auras).Any(a =>
                    (TriggerType(a) == "TTriggerOnPlayerAttributeChanged" && a.GetProperty("Trigger").TryGetProperty("AttributeType", out var at) && at.ValueKind == JsonValueKind.String && at.GetString() == "Health") ||
                    HealthThreshold(a) is not null)),
            };
        }

        /// <summary>극대화 기대 배율: 극대화하면 2배(GameRules.CritPercentMultiplier 200%)이므로 1 + 확률.</summary>
        private static double CritFactor(Unit owner, bool use) =>
            use ? 1 + Math.Clamp(owner.Attr("CritChance"), 0, 100) / 100.0 : 1;

        private double Get(string key) => _totals.TryGetValue(key, out var v) ? v : 0;

        /// <summary>카드별 직접 피해(설명·디버그용).</summary>
        private readonly Dictionary<string, double> _byCard = new();
        private readonly Dictionary<string, int> _hits = new();
        private readonly Dictionary<string, int> _uses = new();
        private readonly Dictionary<string, int> _casts = new();
        private int _forcing;
        private double _time, _end;

        /// <summary>모래폭풍 시작(게임 모드 Base: 20초 + 카운트다운 10초).</summary>
        private const double SandstormStart = 30;
        private readonly List<(double, double, double)> _guards = new();

        /// <summary>버티기 상한: 내 최대 체력(모르면 500).</summary>
        /// <summary>상대 최대 체력을 모를 때(배치 비교 등)의 어림값: 내 최대 체력과 비슷하다고 본다.</summary>
        private double OpponentHealthGuess => _player.TryGetValue("HealthMax", out var hp) && hp > 0 ? hp : 0;

        // ───── 분노(Rage) ─────
        // 분노가 최대치(RageMax, 영웅 75 · 몬스터 데이터 기본 50)에 차면 격노(EnragedDurationMax, 기본 5초)가 되고 분노는 0으로.
        // 격노 동안 "격노 중" 오라가 켜지고, 시작 · 끝에 TTriggerOnPlayerEnraged · TTriggerOnPlayerEnrageEnded 가 걸린다.
        private double _rage;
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
            Str(pre, "$type") == "TPrerequisitePlayer" && pre.TryGetProperty("Subject", out var who) &&
            who.ValueKind == JsonValueKind.Object && Str(who, "TargetMode") != "Opponent" &&
            who.TryGetProperty("Conditions", out var c) && c.ValueKind == JsonValueKind.Object && Str(c, "Attribute") == "Enraged";

        private static bool HasEnragedCondition(JsonElement aura) =>
            aura.TryGetProperty("Prerequisites", out var pres) && pres.ValueKind == JsonValueKind.Array &&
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
                    if (TriggerType(ability) != "TTriggerOnPlayerAttributeChanged" || !ability.TryGetProperty("Trigger", out var trig) ||
                        Str(trig, "AttributeType") != attribute || (Str(trig, "ChangeType") ?? "Gain") != "Gain")
                        continue;
                    if (trig.TryGetProperty("Subject", out var subject) && subject.ValueKind == JsonValueKind.Object &&
                        (Str(subject, "TargetMode") ?? "Self") != "Self")
                        continue;
                    if (Prerequisites(ability, unit))
                        ready.Add((ability, unit));
                }
            foreach (var (ability, unit) in ready)
                Execute(ability, unit, unit, depth + 1);
        }

        private const double BurnDecay = 0.03;

        private void GainRage(double amount, int depth)
        {
            if (amount <= 0)
                return;
            Add("분노", amount);
            PlayerGained("Rage", depth);
            var anyone = _board.FirstOrDefault() ?? _all.FirstOrDefault();
            if (_enraged)
            {
                if (anyone is not null)
                    FireTrigger("TTriggerOnPlayerRagedWhileEnraged", anyone, depth);
                return;
            }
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

        private double SustainCap => _player.TryGetValue("HealthMax", out var hp) && hp > 0 ? hp : 500;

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
        };

        /// <summary>
        /// 런 중 얻은 영구 강화(Calibrate 가 구한 LiveBonus)를 더한다. 자리 효과는 이 배치의 오라로 이미 계산됐다.
        /// </summary>
        private void ApplyLiveAttributes()
        {
            foreach (var unit in _all)
            {
                if (unit.Info.LiveBonus is not { Count: > 0 } bonus)
                    continue;
                foreach (var (key, value) in bonus)
                    unit.Attrs[key] = unit.Attr(key) + value;
            }
        }

        /// <summary>게임 배치 그대로 오라를 계산하고, 게임 수치와 다른 만큼을 카드의 LiveBonus 로 남긴다.</summary>
        public void CalibrateLive()
        {
            ApplyAuras();
            foreach (var unit in _all)
            {
                var live = unit.Info.Attributes;
                if (live is null || live.Count == 0)
                    continue;
                var bonus = new Dictionary<string, double>();
                foreach (var key in LiveHigher)
                {
                    // 다중 발동은 게임 기본값이 1(데이터에 없으면 0으로 읽힌다): 0과 1의 차이는 강화가 아니다.
                    var sim = key == "Multicast" ? Math.Max(1, unit.Attr(key)) : unit.Attr(key);
                    if (live.TryGetValue(key, out var v) && v - sim > 0.5)
                        bonus[key] = v - sim;
                }
                // 게임이 보낸 CooldownMax 는 감소(고정 · 퍼센트)가 이미 적용된 값이다(풍선 봇 4000 × 0.95 = 3799).
                // 시뮬도 감소를 적용한 대기시간과 비교해야 한다 — 기본값과 비교하면 Dinosawer "대기 −3초"를 두 번 뺀다.
                if (live.TryGetValue("CooldownMax", out var cd) && cd > 0 && unit.Attr("CooldownMax") > 0 && cd < unit.Cooldown - 0.5)
                {
                    var keep = 1 - Math.Clamp(unit.Attr("PercentCooldownReduction"), 0, 90) / 100.0;
                    bonus["CooldownMax"] = (cd - unit.Cooldown) / Math.Max(0.1, keep);
                }
                unit.Info.LiveBonus = bonus;
            }
        }

        private void ApplyAuras()
        {
            // 태그를 붙이는 오라(원시 핵 "인접 아이템은 유물" …)를 먼저: 다른 오라 · 효과의 태그 조건이 이것을 본다.
            foreach (var owner in _all)
            {
                foreach (var aura in owner.Auras)
                {
                    if (!aura.TryGetProperty("Action", out var tagAction) || tagAction.ValueKind != JsonValueKind.Object ||
                        Str(tagAction, "$type") != "TAuraActionCardAddTagsList" || !Prerequisites(aura, owner))
                        continue;
                    var newTags = Items(tagAction, "Tags").Select(x => x.GetString() ?? "").Where(x => x.Length > 0).ToList();
                    foreach (var target in Targets(tagAction, owner, owner, 99).ToList())
                    {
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
                    if (!aura.TryGetProperty("Action", out var bySource) || bySource.ValueKind != JsonValueKind.Object ||
                        Str(bySource, "$type") != "TAuraActionCardAddTagsBySource" || !Prerequisites(aura, owner) ||
                        !bySource.TryGetProperty("Source", out var src) || src.ValueKind != JsonValueKind.Object)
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
                    if (!aura.TryGetProperty("Action", out var action) || action.ValueKind != JsonValueKind.Object)
                        continue;
                    // "격노 중" 오라는 격노할 때 켜고 끝나면 끈다.
                    if (HasEnragedCondition(aura) && Str(action, "$type") == "TAuraActionCardModifyAttribute" &&
                        Str(action, "Operation") != "Multiply" && Str(action, "AttributeType") is { } enragedAttr)
                    {
                        _enragedAuras.Add((owner, action, enragedAttr, new List<(Unit, double)>()));
                        continue;
                    }
                    if (!Prerequisites(aura, owner))
                        continue;
                    var type = Str(action, "$type");
                    if (type == "TAuraActionPlayerModifyAttribute")
                    {
                        if (Str(action, "AttributeType") == "HealthRegen")
                            _playerRegen += Value(action, owner, owner);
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
                    if (!multiply && action.TryGetProperty("Target", out var auraTarget) && auraTarget.GetRawText().Contains("\"Flying\""))
                    {
                        _flyingAuras.Add((owner, action, attr, value, new HashSet<Unit>()));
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
                        _dynamicAuras.Add((owner, action, attr, Str(action, "Operation") == "Subtract", applied));
                        continue;
                    }
                    var targets = Targets(action, owner, owner).ToList();
                    foreach (var target in targets)
                        (multiply ? multiplies : adds).Add((target, attr, value));
                    if (!multiply)
                        later.Add((owner, action, attr, value, targets.ToHashSet()));
                }
            }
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

        private readonly List<(Unit Owner, JsonElement Action, string Attr, double Value, HashSet<Unit> Applied)> _flyingAuras = new();

        private readonly List<(Unit Owner, JsonElement Action, string Attr, bool Subtract, List<(Unit Target, double Value)> Applied)> _dynamicAuras = new();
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
                    if (ability.TryGetProperty("Action", out var act))
                        Walk(act);
            // 아래는 너무 자주 바뀌거나(대기 · 탄약) 오라 계산과 무관하다.
            _changing.ExceptWith(new[] { "Custom_6" });
            return _changing;
        }

        private bool DependsOnChanging(JsonElement action)
        {
            var parts = new List<string>();
            if (action.TryGetProperty("Value", out var v)) parts.Add(v.GetRawText());
            if (action.TryGetProperty("Target", out var t)) parts.Add(t.GetRawText());
            var raw = string.Join(" ", parts);
            if (raw.Contains("TReferenceValuePlayerAttribute") && raw.Contains("\"Tempo\""))
                return true;
            if (!raw.Contains("TReferenceValueCard") && !raw.Contains("TCardConditionalAttribute"))
                return false;
            foreach (System.Text.RegularExpressions.Match m in System.Text.RegularExpressions.Regex.Matches(raw, @"""(?:Attribute|AttributeType)""\s*:\s*""(\w+)"""))
                if (Changing().Contains(m.Groups[1].Value))
                    return true;
            return false;
        }

        /// <summary>바뀌는 속성에 기대는 오라를 지금 값으로 다시 맞춘다(옛 값을 빼고 새로 더한다).</summary>
        private void RefreshDynamicAuras()
        {
            if (_refreshing || _dynamicAuras.Count == 0)
                return;
            _refreshing = true;
            try
            {
                foreach (var (owner, action, attr, subtract, applied) in _dynamicAuras)
                {
                    foreach (var (target, old) in applied)
                        target.Attrs[attr] = target.Attr(attr) - old;
                    applied.Clear();
                    if (owner.Disabled)
                        continue;
                    var value = Value(action, owner, owner) * (subtract ? -1 : 1);
                    foreach (var target in Targets(action, owner, owner).ToList())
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
            foreach (var (owner, action, attr, value, applied) in _flyingAuras)
            {
                var now = Targets(action, owner, owner).ToHashSet();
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
        private void Fire(Unit source, int casts = 1)
        {
            var name = source.Info.DisplayName ?? "?";
            // 극대화는 쓰는 순간 굴린다: 이 사용의 효과(편지 칼 "극대화 확률 −25%")보다 먼저의 확률로.
            var critAtUse = Math.Clamp(source.Attr("CritChance"), 0, 100) / 100.0;
            _uses[name] = _uses.GetValueOrDefault(name) + 1;
            _casts[name] = _casts.GetValueOrDefault(name) + Math.Max(1, casts);
            if (!source.IsSkill)
            {
                _useTimes.Add(_time);
                // 게임: 대상 중 값이 가장 작은 카드 하나(같으면 먼저 본 것). 대기는 줄어든 실제 대기로(마법 융단 "극대화마다 −1초").
                var mine = source.Cooldown;
                var first = _board.Where(u => !u.Disabled && u.Cooldown > 0).OrderBy(u => u.Cooldown).FirstOrDefault();
                _useFastest.Add(mine > 0 && first == source);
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
            // 다중 시전은 시전마다 자기 효과를 차례로 한 번씩(능력별로 몰아서 하지 않는다): 개틀링 건 "처음 쓸 때 대기 절반"은
            // 같은 시전의 "사용 횟수 +1"이 먼저 끝나야 두 번째 시전에서 조건(Custom_2 == 0)이 깨진다. 몰아서 하면 절반이 두 번 걸려
            // 대기 1초(실제 4회 · 시뮬 6회). 두 번째 시전부터는 조건을 다시 본다.
            var maxCasts = Math.Max(1, casts);
            for (var i = 0; i < maxCasts; i++)
            {
                foreach (var (ability, unit) in ready)
                {
                    var own = ReferenceEquals(unit, source) && TriggerType(ability) == "TTriggerOnCardFired";
                    if (i > 0 && (!own || !Prerequisites(ability, unit)))
                        continue;
                    Execute(ability, unit, source, 0, use: own);
                }
            }

            // 극대화 성공 효과(예: 마법 융단 "극대화할 때 재사용 대기 −1초"): 쓸 때마다 확률을 쌓아 100%마다 한 번.
            var crit = critAtUse;
            if (crit > 0 && CanCrit(source))
            {
                source.CritAccumulated += crit;
                while (source.CritAccumulated >= 1 - 1e-9)
                {
                    source.CritAccumulated -= 1;
                    FireTrigger("TTriggerOnCardCritted", source, 0);
                }
            }
        }

        /// <summary>극대화할 수 있는 아이템: 쓸 때 피해 · 회복 · 보호막처럼 수치가 있는 효과를 낸다.</summary>
        private static bool CanCrit(Unit unit) => unit.Abilities.Any(a =>
            TriggerType(a) == "TTriggerOnCardFired" && a.TryGetProperty("Action", out var act) && act.ValueKind == JsonValueKind.Object &&
            Str(act, "$type") is "TActionPlayerDamage" or "TActionPlayerHeal" or "TActionPlayerShieldApply"
                or "TActionPlayerBurnApply" or "TActionPlayerPoisonApply" or "TActionPlayerRegenApply");

        /// <summary>"~할 때마다" 효과: 내 카드가 독·빙결 … 을 했을 때.</summary>
        /// <param name="onSelf">효과를 받은 쪽이 나면 true, 상대면 false, 모르면 null.
        /// 트리거의 Target(Self/Opponent)과 맞아야 발동한다("나에게 독을 걸 때"는 상대에게 건 독으로 발동하지 않는다).</param>
        private void Performed(Unit performer, string kind, int depth, bool? onSelf = null, IReadOnlyCollection<Unit>? affected = null) =>
            FireTrigger("TTriggerOnCardPerformed" + kind, performer, depth, onSelf, affected);

        /// <summary>
        /// "카드 수치가 바뀔 때" 반응(TTriggerOnCardAttributeChanged): 탄약을 쓸 때(바이오 융합 팔 …), 가속·감속을 받을 때(달 구슬).
        /// </summary>
        private void AttributeChanged(Unit card, string attribute, bool gain, int depth)
        {
            if (depth >= MaxDepth)
                return;
            var ready = new List<(JsonElement Ability, Unit Unit)>();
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
            foreach (var (ability, unit) in ready)
                Execute(ability, unit, card, depth + 1);
        }

        /// <summary>카드가 한 일(피해 · 독 · 극대화 …)에 반응하는 능력을 모두 발동한다. Subject 가 그 카드를 가리켜야 한다.</summary>
        /// <param name="affected">그 행동을 받은 카드들. 트리거 Target 이 "이 카드"면(열 창 "이것을 가속하면") 여기 들어 있어야 발동한다.</param>
        private void FireTrigger(string triggerName, Unit performer, int depth, bool? onSelf = null, IReadOnlyCollection<Unit>? affected = null)
        {
            if (depth >= MaxDepth)
                return;
            var ready = new List<(JsonElement Ability, Unit Unit)>();
            foreach (var unit in _all.Where(u => !u.Disabled))
            {
                foreach (var ability in unit.Abilities)
                {
                    if (TriggerType(ability) != triggerName)
                        continue;
                    if (!SubjectMatches(ability, unit, performer, defaultSelf: false) || !Prerequisites(ability, unit))
                        continue;
                    if (onSelf is { } self && ability.TryGetProperty("Trigger", out var trig) &&
                        trig.TryGetProperty("Target", out var who) && who.ValueKind == JsonValueKind.Object &&
                        Str(who, "TargetMode") is { } mode &&
                        (mode == "Self" && !self || mode == "Opponent" && self))
                        continue;
                    if (affected is not null && ability.TryGetProperty("Trigger", out var tr) &&
                        tr.TryGetProperty("Target", out var tt) && tt.ValueKind == JsonValueKind.Object &&
                        Str(tt, "$type") == "TTargetCardSelf" && !affected.Contains(unit))
                        continue;
                    ready.Add((ability, unit));
                }
            }
            foreach (var (ability, unit) in ready)
                Execute(ability, unit, performer, depth + 1);
        }

        /// <param name="use">아이템 자신을 써서 나온 효과면 true(극대화가 붙는다).</param>
        private void Execute(JsonElement ability, Unit owner, Unit source, int depth, bool use = false)
        {
            if (!ability.TryGetProperty("Action", out var action) || action.ValueKind != JsonValueKind.Object)
                return;
            Do(ability, action, owner, source, depth, use);
            if (_dynamicAuras.Count > 0 && Str(action, "$type") is "TActionCardModifyAttribute" or "TActionAnd")
                RefreshDynamicAuras();
        }

        /// <summary>행동 하나를 실행한다(TActionAnd 는 안의 행동을 차례로).</summary>
        private void Do(JsonElement ability, JsonElement action, Unit owner, Unit source, int depth, bool use)
        {
            var type = Str(action, "$type") ?? "";
            // "템포 N: 효과"(심벌즈 · 트럼펫 …): 템포가 모자라면 효과가 없고, 있으면 쓰고 한다.
            if (action.TryGetProperty("Cost", out var cost) && cost.ValueKind == JsonValueKind.Object &&
                Str(cost, "$type") == "TActionCostPlayerAttribute" && Str(cost, "PlayerAttributeType") == "Tempo")
            {
                var need = cost.TryGetProperty("Value", out var cv) && cv.ValueKind == JsonValueKind.Object ? Resolve(cv, owner, source) : 0;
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
                        _tempo += gain;
                        Add("템포", gain);
                        RefreshDynamicAuras();
                    }
                    return;
                case "TActionAnd":
                    // 묶음 행동(예: 바람 용 "이 아이템과 다른 아이템 하나가 날기 시작").
                    if (action.TryGetProperty("Actions", out var list) && list.ValueKind == JsonValueKind.Array)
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
                        var count = action.TryGetProperty("TargetCount", out var tc) && tc.ValueKind == JsonValueKind.Object
                            ? Math.Max(1, Resolve(tc, owner, source)) : Math.Max(1, owner.Attr("DisableTargets"));
                        Add("빙결", Math.Max(0, _end - _time) * count);
                        // 상대 아이템 파괴(공룡 엄마 · 딜리 …): 승패 예측에서 상대 시뮬의 아이템을 실제로 끄고,
                        // "아이템을 파괴할 때"(공룡 엄마 "공룡 피해 + 이 아이템 피해" …) 반응을 건다.
                        string? sizes = null;
                        if (action.TryGetProperty("Target", out var dt) && dt.ValueKind == JsonValueKind.Object)
                            sizes = string.Join(",", SizeFilter(dt));
                        _controlEvents.Add(new ControlEvent(_time, false, 0, (int)count, Destroy: true, Sizes: sizes));
                        Performed(owner, "Destruction", depth);
                    }
                    else
                    {
                        foreach (var target in Targets(action, owner, source).Where(t => !t.Disabled).ToList())
                        {
                            // "파괴되기 전에"(보안 담요 …) 반응은 아직 켜져 있을 때, "무력화되면"(수리 …) 반응은 꺼진 뒤 다른 카드가.
                            if (type == "TActionCardDestroy")
                                FireTrigger("TTriggerOnBeforeCardDestroyed", target, depth);
                            target.Disabled = true;
                            FireTrigger(type == "TActionCardDestroy" ? "TTriggerOnCardDestroyed" : "TTriggerOnCardDisabled", target, depth);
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
                        action.TryGetProperty("Duration", out var duration) && duration.ValueKind == JsonValueKind.Object &&
                        duration.TryGetProperty("DurationInMs", out var ms) && ms.ValueKind == JsonValueKind.Number)
                    {
                        _guards.Add((_time, ms.GetDouble() / 1000.0, Math.Min(1, v / 100.0)));
                        return;
                    }
                    if (attr == "HealthMax" && v > 0)
                    {
                        Add("회복", v);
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
                        foreach (var target in Targets(action, owner, source).ToList())
                            if (!ReferenceEquals(target, owner))
                                Fire(target);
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
                    var dealt = Math.Min(Value(action, owner, source) * CritFactor(owner, use), OverkillCap);
                    Add("피해", dealt);
                    var who = owner.Info.DisplayName ?? "?";
                    _byCard[who] = _byCard.GetValueOrDefault(who) + dealt;
                    _hits[who] = _hits.GetValueOrDefault(who) + 1;
                    // 흡혈: 준 피해만큼 내 체력을 회복한다(막자사발이 오른쪽 무기에 준다).
                    if (owner.Attr("Lifesteal") > 0)
                        Add("회복", dealt * Math.Min(1, owner.Attr("Lifesteal") / 100.0));
                    Performed(owner, "Damage", depth);
                    return;
                }
                case "TActionPlayerPoisonApply":
                {
                    var v = Value(action, owner, source);
                    var toOpponent = TargetsOpponent(action);
                    if (toOpponent)
                    {
                        _oppPoison += v;
                        Add("독", v);
                    }
                    else
                    {
                        _selfPoison += v;
                    }
                    Performed(owner, "Poison", depth, onSelf: !toOpponent);
                    return;
                }
                case "TActionPlayerBurnApply":
                {
                    var v = Value(action, owner, source);
                    _oppBurn += v;
                    Add("화상", v);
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
                    Performed(owner, "Regen", depth);
                    return;
                }
                case "TActionPlayerShieldApply":
                    Add("보호막", Value(action, owner, source) * CritFactor(owner, use));
                    Performed(owner, "Shield", depth);
                    return;
                case "TActionPlayerHeal":
                    Add("회복", Value(action, owner, source) * CritFactor(owner, use));
                    Performed(owner, "Heal", depth);
                    return;
                case "TActionCardFreeze":
                case "TActionCardSlow":
                {
                    var freeze = type == "TActionCardFreeze";
                    var seconds = Value(action, owner, source) / 1000.0;
                    var atEnemyItem = _enemyTrigger && action.TryGetProperty("Target", out var ft) && ft.ValueKind == JsonValueKind.Object &&
                                      Str(ft, "$type") == "TTargetCardTriggerSource";
                    var targetsAttr = owner.Attr(freeze ? "FreezeTargets" : "SlowTargets");
                    var allHands = action.TryGetProperty("Target", out var ah) && ah.ValueKind == JsonValueKind.Object &&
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
                    if (!(TargetsOpponentCards(action) || atEnemyItem))
                    {
                        foreach (var target in Targets(action, owner, source, targetsAttr))
                        {
                            ownTargets.Add(target);
                            target.SlowLeft += freeze ? 0 : seconds * (opponentShare < 1 ? 1 - opponentShare : 1);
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
                    foreach (var target in hasted)
                    {
                        target.HasteLeft += seconds;
                        AttributeChanged(target, "Haste", gain: true, depth);
                        Add("가속", seconds);
                    }
                    // "가속할 때"(레이스 칼 "가속할 때마다 충전" …)는 가속한 아이템 하나마다 걸린다:
                    // 기록에서 레이스 칼 실제 11회 — 한 번씩이면 7, 대상마다면 10.
                    foreach (var h in hasted)
                        Performed(owner, "Haste", depth, affected: new[] { h });
                    return;
                }
                case "TActionCardCharge":
                {
                    var ms = Value(action, owner, source);
                    var charged = Targets(action, owner, source, owner.Attr("ChargeTargets")).ToList();
                    foreach (var target in charged)
                    {
                        if (double.IsNaN(target.Remaining))
                            target.Remaining = target.Cooldown;
                        target.Remaining -= ms;
                        Add("충전", ms / 1000.0);
                    }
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
                        FireTrigger(up ? "TTriggerOnCardStartedFlying" : "TTriggerOnCardStoppedFlying", target, depth);
                    return;
                }
                case "TActionCardEnchantRandom":
                    return; // 전투 시작 전에 EnchantAtStart 가 붙였다.
                case "TActionCardTransform":
                    TransformInCombat(action, owner, source);
                    return;
                case "TActionCardReload":
                    foreach (var target in Targets(action, owner, source, owner.Attr("ReloadTargets")))
                        target.Ammo = target.Attr("AmmoMax");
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
                    foreach (var target in Targets(action, owner, source))
                        target.Attrs[attr] = multiply ? target.Attr(attr) * value : target.Attr(attr) + value;
                    return;
                }
                default:
                    _unsupported.Add(Name(owner, ability));
                    return;
            }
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
                if (action.TryGetProperty(prop, out var value) && value.ValueKind == JsonValueKind.Object)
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
                    var target = value.TryGetProperty("Target", out var t) && t.ValueKind == JsonValueKind.Object ? Targets(t, owner, source).FirstOrDefault() : owner;
                    result = (target ?? owner).Attr(attr);
                    if (result == 0)
                        result = Num(value, "DefaultValue");
                    break;
                }
                case "TReferenceValueCardTagCount":
                {
                    // 대상 카드들의 종류 태그 수(지게차 "다른 아이템의 서로 다른 종류마다 피해 k"). Distinct 면 겹치는 종류는 한 번.
                    if (!value.TryGetProperty("Target", out var tt) || tt.ValueKind != JsonValueKind.Object)
                    {
                        result = Num(value, "DefaultValue");
                        break;
                    }
                    var tagged = Targets(tt, owner, source, 99).ToList();
                    var distinct = !value.TryGetProperty("Distinct", out var dv) || dv.ValueKind != JsonValueKind.False;
                    result = distinct
                        ? tagged.SelectMany(u => u.Types).Distinct().Count()
                        : tagged.Sum(u => u.Types.Count());
                    break;
                }
                case "TReferenceValueCardCount":
                    // 조건 맞는 카드 수(필멸의 고리 "흡혈 무기 수 × k 피해" …).
                    result = value.TryGetProperty("Target", out var ct) && ct.ValueKind == JsonValueKind.Object
                        ? Targets(ct, owner, source, 99).Count()
                        : Num(value, "DefaultValue");
                    break;
                case "TReferenceValuePlayerAttribute":
                case "TReferenceValuePlayerAttributeUnscaled":
                {
                    // 내 것은 지금 상태에서, 상대 것은 알 때만(승패 예측) — 모르면 기본값.
                    var opponent = value.TryGetProperty("Target", out var pt) && pt.ValueKind == JsonValueKind.Object &&
                                   Str(pt, "TargetMode") is "Opponent";
                    var attr = Str(value, "AttributeType") ?? "";
                    var stats = opponent ? _opponent : _player;
                    // 템포는 전투 중에 쌓였다 쓰인다(고쟁 "템포만큼 피해 · 보호막", 티켓 테라 "템포마다 회복").
                    result = !opponent && attr == "Tempo" ? _tempo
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
            if (value.TryGetProperty("Modifier", out var mod) && mod.ValueKind == JsonValueKind.Object &&
                mod.TryGetProperty("Value", out var mv) && mv.ValueKind == JsonValueKind.Object)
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
            !action.TryGetProperty("Target", out var t) || t.ValueKind != JsonValueKind.Object ||
            Str(t, "TargetMode") is not "Self";

        private static bool TargetsOpponentCards(JsonElement action) =>
            action.TryGetProperty("Target", out var t) && t.ValueKind == JsonValueKind.Object &&
            (Str(t, "TargetSection") ?? "").Contains("Opponent");

        /// <summary>대상 카드들. JSON의 Target 하나(또는 Action의 Target)를 내 보드 기준으로 푼다.</summary>
        private IEnumerable<Unit> Targets(JsonElement holder, Unit owner, Unit source, double count = 0)
        {
            if (holder.ValueKind != JsonValueKind.Object)
                return new[] { owner };
            var target = holder;
            if (holder.TryGetProperty("Target", out var inner) && inner.ValueKind == JsonValueKind.Object &&
                Str(holder, "$type") is { } ht && !ht.StartsWith("TTarget"))
                target = inner;
            var type = Str(target, "$type");
            var section = Str(target, "TargetSection") ?? "";
            var mode = Str(target, "TargetMode") ?? "";
            var excludeSelf = target.TryGetProperty("ExcludeSelf", out var ex) && ex.ValueKind == JsonValueKind.True;
            // 상대 아이템 사용에 반응할 때 "그 아이템"(TriggerSource)은 상대 것: 내 카드로 잘못 잡지 않는다.
            if (_enemyTrigger && type == "TTargetCardTriggerSource")
                return Array.Empty<Unit>();

            switch (type)
            {
                case "TTargetCardSelf":
                    return Matches(target, owner, owner) ? new[] { owner } : Array.Empty<Unit>();
                case "TTargetCardTriggerSource":
                    return new[] { source };
                case "TTargetCardPositional":
                {
                    if (owner.Index < 0)
                        return Array.Empty<Unit>();
                    var left = _board.ElementAtOrDefault(owner.Index - 1);
                    var right = _board.ElementAtOrDefault(owner.Index + 1);
                    IEnumerable<Unit?> picked = mode switch
                    {
                        "LeftCard" => new[] { left },
                        "RightCard" => new[] { right },
                        // 천칭 "왼쪽/오른쪽 카드 수" …
                        "AllLeftCards" => _board.Take(owner.Index).ToArray(),
                        "AllRightCards" => _board.Skip(owner.Index + 1).ToArray(),
                        _ => new[] { left, right },
                    };
                    return picked.OfType<Unit>().Where(u => Matches(target, u, owner)).ToList();
                }
            }

            if (section.Contains("Opponent") || section is "SelectionSet")
                return Array.Empty<Unit>();
            var pool = _board.Where(u => !(excludeSelf && u == owner) && Matches(target, u, owner)).ToList();
            if (section == "SelfNeighbors" && owner.Index >= 0)
                pool = pool.Where(u => Math.Abs(u.Index - owner.Index) == 1).ToList();

            switch (type)
            {
                case "TTargetCardRandom":
                {
                    if (pool.Count == 0)
                        return pool;
                    // 게임(TTargetCardRandom.SelectRandomCards): 대상 수가 없거나 0 이면 조건에 맞는 것 모두(날씨 기계 "모든 아이템 감속").
                    var n = count <= 0 ? pool.Count : Math.Max(1, (int)Math.Round(count));
                    var result = new List<Unit>();
                    for (var i = 0; i < Math.Min(n, pool.Count); i++)
                        result.Add(pool[(_random++ + i) % pool.Count]);
                    return result.Distinct().ToList();
                }
                case "TTargetCardXMost":
                    if (pool.Count == 0)
                        return pool;
                    return new[] { mode.StartsWith("Left") ? pool.First() : pool.Last() };
                default:
                    return pool;
            }
        }

        private static bool Matches(JsonElement target, Unit unit, Unit owner) =>
            !target.TryGetProperty("Conditions", out var c) || c.ValueKind != JsonValueKind.Object || Condition(c, unit, owner);

        private static bool Condition(JsonElement c, Unit unit, Unit owner)
        {
            var isNot = c.TryGetProperty("IsNot", out var n) && n.ValueKind == JsonValueKind.True;
            bool result;
            switch (Str(c, "$type"))
            {
                case "TCardConditionalAnd":
                    return Items(c, "Conditions").All(x => Condition(x, unit, owner));
                case "TCardConditionalOr":
                    return Items(c, "Conditions").Any(x => Condition(x, unit, owner));
                case "TCardConditionalTag":
                case "TCardConditionalHiddenTag":
                {
                    var tags = Items(c, "Tags").Select(x => x.GetString() ?? "").ToList();
                    result = Str(c, "Operator") == "All" ? tags.All(unit.Tags.Contains) : tags.Any(unit.Tags.Contains);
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
                    var has = unit.Info.Enchantment ?? (unit.EnchantedInCombat ? "?" : null);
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
                    var compare = c.TryGetProperty("ComparisonValue", out var cv) && cv.ValueKind == JsonValueKind.Object
                        ? (Str(cv, "$type") == "TFixedValue" ? Num(cv, "Value") : owner.Attr(Str(cv, "AttributeType") ?? ""))
                        : 0;
                    result = Compare(unit.Attr(attr), Str(c, "ComparisonOperator"), compare);
                    break;
                }
                default:
                    // 모르는 조건(무작위 판정, 상대 상태 등)은 맞는다고 본다.
                    result = true;
                    break;
            }
            return isNot ? !result : result;
        }

        /// <summary>능력의 전제 조건(예: "무기가 하나도 없으면"). 보드 기준으로 센다. 모르는 종류는 맞는다고 본다.</summary>
        private bool Prerequisites(JsonElement ability, Unit owner)
        {
            if (!ability.TryGetProperty("Prerequisites", out var pres) || pres.ValueKind != JsonValueKind.Array)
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
                // "런 N일째 이후"(TRunConditionalCurrentDay).
                if (Str(pre, "$type") == "TPrerequisiteRun" && pre.TryGetProperty("Conditions", out var rc) &&
                    rc.ValueKind == JsonValueKind.Object && Str(rc, "$type") == "TRunConditionalCurrentDay")
                {
                    if (t_day <= 0 || !Compare(t_day, Str(rc, "ComparisonOperator"), Num(rc, "CurrentDay")))
                        return false;
                    continue;
                }
                // "상대가 독/화상 상태일 때"(바실리스크 송곳니 "적이 중독이면 극대화 +75%" …): 내 쪽에 독/화상을 거는 카드가 있어야 켜진다.
                if (Str(pre, "$type") == "TPrerequisitePlayer" && pre.TryGetProperty("Subject", out var foe) &&
                    foe.ValueKind == JsonValueKind.Object && Str(foe, "TargetMode") == "Opponent" &&
                    foe.TryGetProperty("Conditions", out var fc) && fc.ValueKind == JsonValueKind.Object &&
                    Str(fc, "Attribute") is "Poison" or "Burn" && Str(fc, "ComparisonOperator") is "GreaterThan" or "GreaterThanOrEqual")
                {
                    var apply = Str(fc, "Attribute") + "ApplyAmount";
                    if (!_all.Any(u => !u.Disabled && (u.Attr(apply) > 0 || u.Abilities.Any(a => a.GetRawText().Contains("TActionPlayer" + Str(fc, "Attribute") + "Apply")))))
                        return false;
                }
                // "체력이 최대의 k 아래/위일 때": 승패 예측이 넘긴 체력 비율로 본다(없으면 예전처럼 건너뜀).
                if (Str(pre, "$type") == "TPrerequisitePlayer" && pre.TryGetProperty("Subject", out var hpWho) &&
                    hpWho.ValueKind == JsonValueKind.Object && hpWho.TryGetProperty("Conditions", out var hc) &&
                    hc.ValueKind == JsonValueKind.Object && Str(hc, "Attribute") == "Health" &&
                    (Str(hpWho, "TargetMode") == "Opponent" ? EnemyHealth : SelfHealth) is { } hpCurve &&
                    hc.TryGetProperty("ComparisonValue", out var hcv) && hcv.ValueKind == JsonValueKind.Object &&
                    Str(hcv, "AttributeType") == "HealthMax")
                {
                    var k = hcv.TryGetProperty("Modifier", out var hm) && hm.ValueKind == JsonValueKind.Object &&
                            hm.TryGetProperty("Value", out var hmv) && hmv.ValueKind == JsonValueKind.Object ? Num(hmv, "Value") : 1;
                    if (!Compare(HealthAt(hpCurve, _time), Str(hc, "ComparisonOperator"), k))
                        return false;
                    continue;
                }
                // "내 보호막이 있을 때"(풍선 봇 "보호막이 있으면 대기 −2초" …): 전투 시작엔 보호막이 0이고 상대 공격에 금방 깎인다.
                // 실제 전투(두리의 풍선 봇 12초 3회 — 늘 켜졌다면 8회)와 맞게 켜지지 않은 것으로 본다.
                if (Str(pre, "$type") == "TPrerequisitePlayer" && pre.TryGetProperty("Subject", out var who) &&
                    who.ValueKind == JsonValueKind.Object && who.TryGetProperty("Conditions", out var pc) &&
                    pc.ValueKind == JsonValueKind.Object && Str(pc, "Attribute") == "Shield" &&
                    Str(pc, "ComparisonOperator") is "GreaterThan" or "GreaterThanOrEqual")
                    return false;
                // 카드 속성끼리 비교(천칭 "왼쪽 수 = 오른쪽 수면 모든 아이템 충전, 다르면 옆만").
                if (Str(pre, "$type") == "TPrerequisiteCardAttributeComparator")
                {
                    var subjects = pre.TryGetProperty("Subject", out var cs) && cs.ValueKind == JsonValueKind.Object
                        ? Targets(cs, owner, owner, 99).ToList() : new List<Unit> { owner };
                    var others = pre.TryGetProperty("SubjectOther", out var co) && co.ValueKind == JsonValueKind.Object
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
                var count = pre.TryGetProperty("Subject", out var subject) && subject.ValueKind == JsonValueKind.Object
                    ? Targets(subject, owner, owner, 99).Count()
                    : 0;
                if (!Compare(count, Str(pre, "Comparison"), Num(pre, "Amount")))
                    return false;
            }
            return true;
        }

        /// <summary>트리거의 Subject(누가 그 행동을 했을 때인지)가 이 카드와 맞는지.</summary>
        private bool SubjectMatches(JsonElement ability, Unit owner, Unit performer, bool defaultSelf)
        {
            if (!ability.TryGetProperty("Trigger", out var trigger) || trigger.ValueKind != JsonValueKind.Object ||
                !trigger.TryGetProperty("Subject", out var subject) || subject.ValueKind != JsonValueKind.Object)
                return defaultSelf ? performer == owner : !performer.IsSkill;
            if (Str(subject, "$type") == "TTargetCardSelf")
                return performer == owner;
            // 플레이어가 주어인 트리거(격노할 때 …): 내 쪽이면 맞음.
            if (Str(subject, "$type") is "TTargetPlayerRelative" or "TTargetPlayerAbsolute")
                return Str(subject, "TargetMode") is not ("Opponent");
            if ((Str(subject, "TargetSection") ?? "").Contains("Opponent"))
                return false;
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
            if (!ability.TryGetProperty("Prerequisites", out var pre) || pre.ValueKind != JsonValueKind.Array)
                return null;
            foreach (var p in pre.EnumerateArray())
            {
                if (Str(p, "$type") != "TPrerequisitePlayer" || !p.TryGetProperty("Subject", out var subject) ||
                    subject.ValueKind != JsonValueKind.Object || !subject.TryGetProperty("Conditions", out var c) ||
                    c.ValueKind != JsonValueKind.Object || Str(c, "Attribute") != "Health" ||
                    !c.TryGetProperty("ComparisonValue", out var cmp) || cmp.ValueKind != JsonValueKind.Object)
                    continue;
                if (Str(cmp, "AttributeType") == "HealthMax")
                    return cmp.TryGetProperty("Modifier", out var m) && m.ValueKind == JsonValueKind.Object &&
                           m.TryGetProperty("Value", out var mv) && mv.ValueKind == JsonValueKind.Object
                        ? Num(mv, "Value")
                        : 1;
            }
            return null;
        }

        private static string? TriggerType(JsonElement ability) =>
            ability.TryGetProperty("Trigger", out var t) && t.ValueKind == JsonValueKind.Object ? Str(t, "$type") : null;

        private static string Name(Unit owner, JsonElement ability) =>
            $"{owner.Info.DisplayName}: {Str(ability, "InternalName") ?? "?"}";

        private static string? Str(JsonElement e, string property) =>
            e.ValueKind == JsonValueKind.Object && e.TryGetProperty(property, out var v) && v.ValueKind == JsonValueKind.String
                ? v.GetString()
                : null;

        private static double Num(JsonElement e, string property) =>
            e.ValueKind == JsonValueKind.Object && e.TryGetProperty(property, out var v) && v.ValueKind == JsonValueKind.Number
                ? v.GetDouble()
                : 0;

        private static IEnumerable<JsonElement> Items(JsonElement e, string property) =>
            e.TryGetProperty(property, out var v) && v.ValueKind == JsonValueKind.Array ? v.EnumerateArray() : Enumerable.Empty<JsonElement>();
    }
}
