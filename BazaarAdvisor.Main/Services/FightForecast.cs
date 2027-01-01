using BazaarAdvisor.Main.Models;

namespace BazaarAdvisor.Main.Services;

/// <summary>NPC 전투 예측: 양쪽 보드를 각각 시뮬레이션해 누가 먼저 쓰러지는지 본다.</summary>
public sealed class FightForecast
{
    public required Monster Monster { get; init; }
    public required BattleResult Mine { get; init; }
    public required BattleResult Theirs { get; init; }

    /// <summary>상대 30초 시뮬레이션(종류별 내역용).</summary>
    public required BattleResult Theirs30 { get; init; }

    /// <summary>내가 상대를 쓰러뜨리는 시각(초). 시뮬레이션 시간 안에 못 하면 null.</summary>
    public double? MyKill { get; init; }

    /// <summary>초마다 남은 체력 비율(0~1, 0초부터 쓰러질 때까지): 게임 화면 "이번 상대" 선그래프용.</summary>
    public IReadOnlyList<double> MyLife { get; init; } = Array.Empty<double>();
    public IReadOnlyList<double> TheirLife { get; init; } = Array.Empty<double>();

    /// <summary>상대가 나를 쓰러뜨리는 시각(초).</summary>
    public double? TheirKill { get; init; }

    /// <summary>true 이김, false 짐, null 판단 어려움(둘 다 못 쓰러뜨림).</summary>
    public bool? Win => MyKill is { } m ? (TheirKill is not { } t || m < t) : TheirKill is null ? null : false;

    /// <summary>
    /// 이길 확률(어림): 서로 쓰러뜨리는 시각의 차이 ÷ 빠른 쪽 시각. 실제 전투 기록에 맞춘 값 — NPC 전에서 여유 35% 넘으면 93~98% 이겼지만
    /// 10~35% 는 11판 중 8판(PvP 35판 중 25판), ±10% 는 33판 중 15판뿐이었다(사용자 "니가 이긴다고 해서 했는데 졌잖아").
    /// 계산이 정확해진 뒤 플레이어전 879판으로 다시 맞춤(12-24): 옛 표는 20% 라던 싸움을 9%, 30% 를 11%, 58% 를 70% 이겼다.
    /// 맞추는 데 안 쓴 판의 로그손실 0.394 → 0.376.
    /// 접전은 더 가파르다(12-28): 조금 앞서면(0 ~ 5%) 65%, 조금 뒤지면(−5 ~ −10%) 14% 이겼는데 옛 표는 52% · 37% 라고 했다. 0 근처에 점을 둘로 나눔.
    /// 플레이어전 1,548판을 앞뒤로 나눠 안 쓴 쪽 로그손실 −0.0035 ± 0.0023, 맞추는 데 안 쓴 몬스터전 1,663판 0.1099 → 0.1072(−0.0027 ± 0.0009).
    /// </summary>
    public double WinChance => AgainstMonster && Win == true ? MonsterOdds(ByMargin, LowestLife) : ByMargin;

    /// <summary>몬스터(NPC)와의 싸움인지.</summary>
    public bool AgainstMonster { get; init; }

    /// <summary>내가 상대를 쓰러뜨릴 때까지 내 체력이 가장 낮았던 비율(0~1).</summary>
    private double LowestLife => MyLife.Count == 0 ? 1 : MyLife.Take(Math.Max(1, (int)Math.Floor(MyKill ?? Horizon) + 1)).Min();

    /// <summary>
    /// 이긴다고 나온 몬스터전은 체력이 넉넉하면 거의 다 이기고(95% 라던 1,218판 실제 99.6%), 죽을 뻔한 싸움은 그보다 자주 진다
    /// (불꽃 저글러: 체력 780 에 화상 747 을 버틴다고 95% 라 했지만 9판 중 3판 졌다). 1,608판을 앞뒤로 나눠 안 쓴 쪽 로그손실
    /// 0.093 → 0.054 · 0.098 → 0.061. 플레이어전은 남은 체력을 넣어도 나아지지 않아(1,548판) 쓰지 않는다. 진다고 나온 55판은 그대로가 맞다(19% · 실제 20%).
    /// </summary>
    internal static double MonsterOdds(double odds, double lowestLife)
    {
        var logit = Math.Log(odds / (1 - odds)) + 1.0 + 2.5 * (Math.Clamp(lowestLife, 0, 1) - 0.6);
        // 체력이 바닥까지 내려가는 싸움은 시각 차이가 커도 치명타 한 번에 뒤집힌다: 01-01 칼리코(최저 12%)를 94% 라 하고 졌다.
        // 1,762판 중 최저 10% 밑 4판은 91% 라 했지만 다 졌다. 상한이 걸린 27판 평균 91 → 71%, 실제 74%. 앞뒤로 나눠 맞춰도 안 쓴 쪽 로그손실이 준다.
        return Math.Clamp(Math.Min(1 / (1 + Math.Exp(-logit)), 0.3 + 2 * Math.Clamp(lowestLife, 0, 1)), 0.01, 0.995);
    }

    private double ByMargin
    {
        get
        {
            if (MyKill is null && TheirKill is null)
                return 0.5;
            double mine = Math.Max(1, MyKill ?? Horizon), theirs = Math.Max(1, TheirKill ?? Horizon);
            var margin = (theirs - mine) / Math.Min(mine, theirs);
            var points = new (double M, double P)[] { (-1.2, 0.035), (-0.7, 0.08), (-0.2, 0.18), (-0.05, 0.28), (0.05, 0.66), (0.2, 0.86), (0.45, 0.90), (0.8, 0.95) };
            if (margin <= points[0].M)
                return points[0].P;
            for (var i = 1; i < points.Length; i++)
                if (margin <= points[i].M)
                {
                    var (a, b) = (points[i - 1], points[i]);
                    return a.P + (b.P - a.P) * (margin - a.M) / (b.M - a.M);
                }
            return points[^1].P;
        }
    }

    /// <summary>이긴다고 나왔지만 여유가 적어 자주 지는 싸움.</summary>
    public bool Close => Win == true && WinChance < 0.85;

    /// <summary>상대가 30초 동안 주는 피해(내 묶기 반영 전).</summary>
    public double TheirDamage30 => Theirs.DamageAt(30);

    /// <summary>게임 전투 최대 시간(skCombatSimMaxTime 120초).</summary>
    public const double Horizon = 120;

    /// <summary>
    /// 회복은 걸린 독 · 화상을 회복량의 5% 만큼 정화한다(게임 설명 "Cleanses 5% Poison and Burn"). 쌓인 양의 5%로도 재 봤지만 실제 전투와 덜 맞았다.
    /// 플레이어전 351건: 적중 299 → 301, 30초 넘는 30건은 22 → 24 · 끝나는 시각 오차 8.9 → 6.5초.
    /// 보호막은 화상에 절반만 깎이고 독은 막지 못한다(게임 설명). 기록이 적을 땐 적중이 줄어 미뤘다가 12-24 에 넣음:
    /// 플레이어전 595건 적중 505 → 506, 끝나는 시각 오차 2.20 → 2.02초, 로그우도 −253.0 → −253.4(같음).
    /// </summary>
    private const double Cleanse = 0.05;

    /// <summary>지는 쪽 시각이 이기는 쪽의 이 배를 넘으면 이길 확률이 더 바뀌지 않는다(<see cref="WinChance"/> 표의 가장 먼 점 −1.2).</summary>
    private const double DecidedRatio = 2.2;

    /// <summary>승률 계산도 늘 끝(120초)까지 돌린다(짧게 도는 계산과 답이 같은지 견주는 용도).</summary>
    internal static bool FullHorizon { get; set; }

    /// <summary>
    /// 모래폭풍 누적 피해(초 단위, 0~120초). 게임 규칙(BazaarCardDealer.SimulateCombat, 기본 모드 설정):
    /// 30초에 시작(20초부터 10초 카운트다운), 첫 피해 1. 틱 간격 250ms 에서 틱마다 10ms 씩 줄어 150ms 바닥,
    /// 바닥에 닿은 뒤로는 틱마다 피해 +2. 50ms 프레임 단위로 돈다. 양쪽 모두에게 들어간다.
    /// </summary>
    public static readonly double[] SandstormBySecond = BuildSandstorm();

    /// <summary>폭풍이 stormAt 초에 시작했을 때 time 초까지의 누적 피해. 병에 담긴 토네이도("모래폭풍이 시작된다")는 4.5초에도 연다.</summary>
    internal static double SandstormAt(double time, double stormAt)
    {
        var at = Math.Clamp(time - stormAt + BattleSimulator.SandstormStart, 0, SandstormBySecond.Length - 1);
        var i = (int)at;
        return SandstormBySecond[i] + (i + 1 < SandstormBySecond.Length ? (at - i) * (SandstormBySecond[i + 1] - SandstormBySecond[i]) : 0);
    }

    private static double[] BuildSandstorm()
    {
        const int start = 30000, frame = 50, max = 152000;
        var bySecond = new double[max / 1000 + 1];
        double damage = 1, rate = 250, wait = 0, total = 0;
        var on = false;
        for (var t = 0; t < max; t += frame)
        {
            if (t == start)
            {
                on = true;
                total += Math.Round(damage);
                rate -= 10;
            }
            if (on)
            {
                wait += frame;
                if (wait >= rate)
                {
                    total += Math.Round(damage);
                    if (rate > 150)
                        rate -= 10;
                    if (rate <= 150)
                        damage += 2;
                    wait = 0;
                }
            }
            if ((t + frame) % 1000 == 0)
                bySecond[(t + frame) / 1000] = total;
        }
        return bySecond;
    }

    /// <summary>
    /// 내 묶기(빙결·감속)는 상대 아이템이 일하는 시간을 줄인다고 보고, 상대 출력에 (1 − 묶은 비율)을 곱한다.
    /// 쓰러뜨림 = 누적 피해 ≥ 체력 + 상대의 누적 버티기.
    /// </summary>
    public static FightForecast? Predict(BattleSimulator simulator, ICardDatabase db, GameSnapshot snapshot, CardInfo encounter)
    {
        var entry = db.FindById(encounter.TemplateId) ?? db.Find(encounter.DisplayName);
        var monster = db.FindMonster(entry?.MonsterId);
        if (monster is null || monster.Items.Count == 0)
            return null;
        if (MonsterHealth is { } known && known.TryGetValue(monster.Name, out var real) && real > 0)
            monster = monster with { HealthMax = real };
        return Predict(simulator, snapshot, monster, MonsterStats);
    }

    /// <summary>싸워 본 몬스터의 실제 최대 체력(이름별, 가장 최근 기록). 서버 값이 설치된 게임 데이터와 다른 것이 있다(12-25, 90종 중 3종):
    /// 폭력배는 데이터 2,550 · 실제 5,760 — 고를 때는 14초에 이긴다고 하고 전투가 시작되면 진다고 했다. 다섯 번 골라 다섯 번 졌다.</summary>
    internal static IReadOnlyDictionary<string, int>? MonsterHealth { get; set; }

    private static readonly IReadOnlyDictionary<string, int> MonsterStats = new Dictionary<string, int> { ["RageMax"] = 50, [BattleSimulator.MonsterFightKey] = 1 };

    /// <summary>전투 중 상대(플레이어 또는 NPC)의 실제 보드로 예측한다. 보드가 아직 안 왔으면 null.</summary>
    /// <param name="calibrate">false 면 카드의 LiveBonus 를 다시 맞추지 않는다(패배 회고: 실제 보드로 한 번 맞춘 뒤 가상 보드를 여러 번 돌릴 때).</param>
    /// <param name="winOnly">true 면 승패 · 쓰러지는 시각만 쓴다: 화면용 "상대 30초 피해" 시뮬을 건너뛴다(과거 상대와 붙여 보기 · 패배 돌아보기 — 상대마다 1번씩 아낌).</param>
    public static FightForecast? Predict(BattleSimulator simulator, GameSnapshot snapshot, OpponentInfo? opponent, bool calibrate = true, bool winOnly = false, bool oddsOnly = false)
    {
        var items = opponent?.Board.Where(c => c.IsItem).OrderBy(c => c.Socket ?? 99).ToList();
        if (opponent is null || items is null || items.Count == 0)
            return null;
        if (calibrate)
        {
            simulator.Calibrate(items, opponent.Skills, opponent.Attributes);
            simulator.Calibrate(snapshot.Board, snapshot.Skills, snapshot.Attributes);
        }
        var hp = opponent.HealthMax > 0 ? opponent.HealthMax
            : opponent.Attributes.TryGetValue("Health", out var h) ? h : 0;
        // NPC(몬스터) 전투(State "Combat")면 몬스터 분노 최대치 50, 플레이어면 시뮬 기본(영웅 100).
        var stats = opponent.Attributes;
        if (snapshot.State == "Combat")
        {
            var beast = new Dictionary<string, int>(stats) { [BattleSimulator.MonsterFightKey] = 1 };
            beast.TryAdd("RageMax", 50);
            stats = beast;
        }
        var foe = new Monster(opponent.Name ?? opponent.Hero ?? Lang.T("상대"), hp, opponent.Level ?? 0, items, opponent.Skills);
        // 이길 확률은 이기는 쪽 시각의 2.2배(WinChance 표의 끝)보다 뒤를 보지 않는다. 그래서 짧게 돌려 보고 모자랄 때만 더 길게 돌린다:
        // 뒷날 전투는 대개 10초 안팎에 끝나는데 늘 120초를 돌려 추천이 늦었다(12-26 사용자 "뒷날 가면 계산이 너무 느린데").
        if (oddsOnly && !FullHorizon)
            foreach (var span in new[] { 30.0, 60.0 })
            {
                var quick = Predict(simulator, snapshot, foe, stats, true, span);
                var needs = Math.Min(quick.MyKill ?? double.MaxValue, quick.TheirKill ?? double.MaxValue) * DecidedRatio;
                if (needs <= span)
                    return quick;
                // 30초 안에 아무도 안 쓰러지면(또는 27초 뒤면) 60초로도 결론이 안 난다: 바로 끝까지 돌린다.
                if (needs > 60)
                    break;
            }
        return Predict(simulator, snapshot, foe, stats, winOnly);
    }

    /// <summary>
    /// 상대(defender)가 실제로 중독된 구간: 내가 건 독 + 상대의 자해 독 − 상대 회복이 지운 것. "적이 중독인 동안" 효과가 없으면 null.
    /// 독 카드만 있으면 내내 중독으로 보던 때, 12-25 51판 7일차 Eridann 전(독 8, 상대 회복 1,869)에서 바실리스크 송곳니(+75%) · 독성(+15%) 극대화가
    /// 내내 켜져 실제로는 한 번도 안 터진 극대화로 진 싸움을 12초에 이긴다고 했다.
    /// </summary>
    private static IReadOnlyList<(double From, double To)>? PoisonedSpans(BattleResult attacker, BattleResult defender)
    {
        if (!attacker.ReactsToEnemyPoison)
            return null;
        var spans = new List<(double From, double To)>();
        double level = 0, since = -1;
        foreach (var (time, change) in attacker.PoisonChanges.Where(c => c.Enemy != 0).Select(c => (c.Time, c.Enemy))
                     .Concat(defender.PoisonChanges.Where(c => c.Self != 0).Select(c => (c.Time, c.Self))).OrderBy(c => c.Item1))
        {
            level = Math.Max(0, level + change);
            if (level > 0 && since < 0)
                since = time;
            else if (level <= 0 && since >= 0)
            {
                spans.Add((since, time));
                since = -1;
            }
        }
        if (since >= 0)
            spans.Add((since, Horizon + 1));
        return spans;
    }

    private static FightForecast Predict(BattleSimulator simulator, GameSnapshot snapshot, Monster monster,
        IReadOnlyDictionary<string, int> theirStats, bool winOnly = false, double horizon = Horizon)
    {
        var myBoard = snapshot.Board.Where(c => c.IsItem).OrderBy(c => c.Socket ?? 99).ToList();
        // 서로의 능력치를 넘긴다: 낫 "상대 최대 체력의 k% 피해"처럼 상대 체력에 비례하는 효과가 있다.
        var myHpForThem = snapshot.HealthMax > 0 ? snapshot.HealthMax : snapshot.Health;
        var myStats = new Dictionary<string, int>(snapshot.Attributes) { ["HealthMax"] = myHpForThem };
        var theirFull = new Dictionary<string, int>(theirStats);
        if (monster.HealthMax > 0)
            theirFull["HealthMax"] = monster.HealthMax;
        // 서로 건 빙결 · 감속을 상대 시뮬에 실제로 건다: 먼저 따로 돌려 각자 건 것을 얻고,
        // 그것을 받은 채로 다시 돌린다(묶여서 덜 쓰이면 덜 묶으므로 한 번 더 맞춰 본다).
        // 서로의 카드: 상대 오라 중 내 쪽에도 걸리는 것(애넥시안 사보타주 …)을 넣는다.
        var theirCards = monster.Items.Concat(monster.Skills).ToList();
        var myCards = myBoard.Concat(snapshot.Skills).ToList();
        var split = winOnly && horizon > 60;
        var (mine, theirs) = BattleSimulator.Both(
            () => simulator.Run(myBoard, snapshot.Skills, horizon, player: snapshot.Attributes, opponent: theirFull, enemyCards: theirCards),
            () => simulator.Run(monster.Items, monster.Skills, horizon, player: theirFull, opponent: myStats, enemyCards: myCards), split);
        // "적이 아이템을 쓸 때"(세이렌 · 덫 덩굴 …) 반응도 서로 쓴 시각을 넘겨 맞춘다.
        // 서로 영향을 줄 것(빙결 · 감속 · 파괴, "적이 쓸 때" 반응)이 있을 때만 한 번 더 돌린다(계산 시간).
        if (mine.ControlEvents.Count > 0 || theirs.ControlEvents.Count > 0 || mine.ReactsToEnemy || theirs.ReactsToEnemy ||
            mine.ReactsToHits || theirs.ReactsToHits || mine.ReactsToEnemyPoison || theirs.ReactsToEnemyPoison)
        {
            var (m, t) = (mine, theirs);
            (mine, theirs) = BattleSimulator.Both(
                () => simulator.Run(myBoard, snapshot.Skills, horizon, player: snapshot.Attributes, opponent: theirFull,
                    incoming: t.ControlEvents, enemyUses: t.UseTimes, enemyFastest: t.UseFastest, enemyUseTags: t.UseTags, enemyHastes: t.HasteTimes, enemyCards: theirCards,
                    enemyHits: m.ReactsToHits ? t.HitTimes : null, enemyPoisoned: PoisonedSpans(m, t)),
                () => simulator.Run(monster.Items, monster.Skills, horizon, player: theirFull, opponent: myStats,
                    incoming: m.ControlEvents, enemyUses: m.UseTimes, enemyFastest: m.UseFastest, enemyUseTags: m.UseTags, enemyHastes: m.HasteTimes, enemyCards: myCards,
                    enemyHits: t.ReactsToHits ? m.HitTimes : null, enemyPoisoned: PoisonedSpans(t, m)), split);
        }

        var myHp = snapshot.HealthMax > 0 ? snapshot.HealthMax : snapshot.Health;
        // 묶기 비율은 초마다 다르다: 그 무렵(최근 5초) 상대 아이템을 얼마나 묶어 두었는지.
        // 빙결 · 감속은 위에서 시뮬에 직접 걸었으므로 피해를 따로 깎지 않는다.
        Func<int, double> myCut = _ => 0;
        Func<int, double> theirCut = _ => 0;

        double? KillTime(BattleResult attacker, Func<int, double> attackerCut, BattleResult defender, Func<int, double> defenderCut, int hp,
            List<double>? trace = null, List<double>? shieldDamage = null, List<bool>? shielded = null)
        {
            trace?.Add(1);
            shieldDamage?.Add(0);
            shielded?.Add(false);
            if (hp <= 0)
                return null;
            // 폭풍은 누가 열든 양쪽 모두에게 분다.
            var stormAt = Math.Min(attacker.StormAt, defender.StormAt);
            // 초마다 체력을 따라간다: 받은 피해를 빼고 회복·보호막을 더하되 최대 체력은 넘지 않는다
            // (흡혈처럼 큰 회복을 그냥 쌓으면 체력이 무한히 느는 것으로 잘못 본다).
            var life = (double)hp;
            var top = (double)hp; // 지금 최대 체력(축소 물약이 깎는다)
            // 보호막은 체력과 따로: 최대 체력에 막히지 않고 쌓였다가 피해를 먼저 받는다.
            var shield = 0.0;
            var revives = new Queue<double>(defender.Revives);
            var low = defender.LowHealth.Select(x => (x.Fraction, x.Amount, x.Once, Used: false)).ToList();
            var safeUntil = 0;
            // 걸린 화상 · 독: 회복에 정화되지 않았을 때(plain)와 정화될 때(live). 두 값의 비로 화상 · 독 피해를 줄인다.
            double plainBurn = 0, liveBurn = 0, plainPoison = 0, livePoison = 0;
            for (var s = 1; s <= horizon; s++)
            {
                var status = attacker.StatusDuring(s);
                var healing = defender.StatusDuring(s);
                plainBurn += status.Burn;
                liveBurn += status.Burn;
                plainPoison += status.Poison;
                livePoison += status.Poison;
                var burnHit = status.BurnDamage * (plainBurn > 0 ? liveBurn / plainBurn : 1) * (1 - attackerCut(s));
                var poisonHit = status.PoisonDamage * (plainPoison > 0 ? livePoison / plainPoison : 1) * (1 - attackerCut(s));
                for (var tick = 0; tick < 2; tick++)
                {
                    plainBurn = Math.Max(0, plainBurn - Math.Max(1, plainBurn * 0.03));
                    liveBurn = Math.Max(0, liveBurn - Math.Max(1, liveBurn * 0.03));
                }
                liveBurn = Math.Max(0, liveBurn - Cleanse * healing.Heal);
                livePoison = Math.Max(0, livePoison - Cleanse * healing.Heal);
                var damage = Math.Max(0, attacker.DamageAt(s) - attacker.DamageAt(s - 1) - status.BurnDamage - status.PoisonDamage) * (1 - attackerCut(s)) +
                             burnHit + poisonHit + SandstormAt(s, stormAt) - SandstormAt(s - 1, stormAt);
                var shieldGain = Math.Max(0, defender.ShieldAt(s) - defender.ShieldAt(s - 1)) * (1 - defenderCut(s));
                var heal = Math.Max(0, defender.SustainAt(s) - defender.SustainAt(s - 1) - (defender.ShieldAt(s) - defender.ShieldAt(s - 1))) * (1 - defenderCut(s));
                // 피해 감소 구간(무적 물약 …): 이 1초와 겹치는 만큼 피해를 줄인다.
                var guard = defender.Guards.Sum(g =>
                    Math.Max(0, Math.Min(s, g.Start + g.Seconds) - Math.Max(s - 1, g.Start)) * g.Percent);
                damage *= 1 - Math.Clamp(guard, 0, 1);
                // 보호막이 있었다면 깎았을 양의 누적(화상은 절반만 깎고 독은 지나간다).
                shieldDamage?.Add(shieldDamage[^1] + Math.Max(0, damage - (burnHit / 2 + poisonHit) * (1 - Math.Clamp(guard, 0, 1))));
                var before = life;
                if (s > safeUntil)
                {
                    var burnPart = burnHit * (1 - Math.Clamp(guard, 0, 1));
                    var poisonPart = poisonHit * (1 - Math.Clamp(guard, 0, 1));
                    var direct = damage - burnPart - poisonPart;
                    var absorbed = Math.Min(shield, direct);
                    shield -= absorbed;
                    var burnAbsorbed = Math.Min(shield * 2, burnPart);
                    shield -= burnAbsorbed / 2;
                    life -= direct - absorbed + burnPart - burnAbsorbed + poisonPart;
                }
                shielded?.Add(shield > 0);
                // 이 1초 안의 어느 순간에 쓰러지는지: 정수 초로만 보면 12.1초와 12.9초가 같아 접전을 반반으로 봤다.
                // 플레이어전 1063판 적중 915 → 924, 로그손실 0.3547 → 0.3501(차이 −0.0046 ±0.0014, 12-26).
                var part = before > 0 && before > life ? Math.Clamp(before / (before - life), 0, 1) : 1;
                foreach (var cut in attacker.MaxCuts)
                    if (cut.Time > s - 1 && cut.Time <= s)
                        top = Math.Max(1, top - cut.Amount);
                // 늘어난 최대 체력만큼 상한도 오른다: 안 올리던 때 상대가 최대 체력을 늘리는 70판에서 내 승률을 12.5%p 높게 봤다(12-26).
                foreach (var gain in defender.MaxGains)
                    if (gain.Time > s - 1 && gain.Time <= s)
                        top += gain.Amount;
                life = Math.Min(life, top);
                if (life <= 0)
                {
                    // 처음 쓰러질 때 되살아나는 카드: 회복하고 그 초는 피해를 받지 않는다(메멘토 모리 "1초 무적"과 같게).
                    if (revives.Count == 0)
                    {
                        trace?.Add(0);
                        return s - 1 + part;
                    }
                    var amount = revives.Dequeue();
                    life = Math.Min(top, amount > 0 ? amount : top);
                    safeUntil = s + 1;
                }
                // 체력이 기준 아래면 그 보호막·회복이 들어간다(한 번만인 것은 한 번, 아니면 그 초마다).
                for (var i = 0; i < low.Count; i++)
                {
                    var x = low[i];
                    if (x.Used || life >= top * x.Fraction)
                        continue;
                    life += x.Amount;
                    low[i] = x with { Used = x.Once };
                }
                life = Math.Min(top, life + heal);
                trace?.Add(Math.Clamp(life / top, 0, 1));
                shield += shieldGain;
            }
            return null;
        }

        // 체력에 반응하는 효과(트롤로사우루스 "처음 절반 아래면 파괴", "체력이 절반 아래면 …")를 위해:
        // 지금 결과로 양쪽 체력을 초마다 따라간 뒤, 그 체력을 넘겨 한 번 더 돌린다.
        var myLife = new List<double>();
        var theirLife = new List<double>();
        var onMyShield = new List<double>();
        var onTheirShield = new List<double>();
        List<bool> myShielded = new(), theirShielded = new();
        KillTime(theirs, myCut, mine, theirCut, myHp, myLife, onMyShield, myShielded);
        KillTime(mine, theirCut, theirs, myCut, monster.HealthMax, theirLife, onTheirShield, theirShielded);
        if (mine.ReadsShield || theirs.ReadsShield ||
            (mine.ReactsToHealth || theirs.ReactsToHealth) && (myLife.Any(x => x < 0.999) || theirLife.Any(x => x < 0.999)))
        {
            var (m, t) = (mine, theirs);
            (mine, theirs) = BattleSimulator.Both(() => simulator.Run(myBoard, snapshot.Skills, horizon, player: snapshot.Attributes, opponent: theirFull,
                incoming: t.ControlEvents, enemyUses: t.UseTimes, selfHealth: myLife, enemyHealth: theirLife, enemyFastest: t.UseFastest, enemyUseTags: t.UseTags, enemyHastes: t.HasteTimes, enemyCards: theirCards,
                enemyHits: m.ReactsToHits ? t.HitTimes : null, enemyPoisoned: PoisonedSpans(m, t), shieldDamage: m.ReadsShield ? onMyShield : null, enemyShielded: m.ReactsToHealth ? theirShielded : null),
            () => simulator.Run(monster.Items, monster.Skills, horizon, player: theirFull, opponent: myStats,
                incoming: m.ControlEvents, enemyUses: m.UseTimes, selfHealth: theirLife, enemyHealth: myLife, enemyFastest: m.UseFastest, enemyUseTags: m.UseTags, enemyHastes: m.HasteTimes, enemyCards: myCards,
                enemyHits: t.ReactsToHits ? m.HitTimes : null, enemyPoisoned: PoisonedSpans(t, m), shieldDamage: t.ReadsShield ? onTheirShield : null, enemyShielded: t.ReactsToHealth ? myShielded : null), split);
        }

        var myLifeFinal = new List<double>();
        var theirLifeFinal = new List<double>();
        var myKill = KillTime(mine, theirCut, theirs, myCut, monster.HealthMax, theirLifeFinal);
        var theirKill = KillTime(theirs, myCut, mine, theirCut, myHp, myLifeFinal);
        return new FightForecast
        {
            Monster = monster,
            AgainstMonster = theirStats.ContainsKey(BattleSimulator.MonsterFightKey),
            MyLife = myLifeFinal,
            TheirLife = theirLifeFinal,
            Mine = mine,
            Theirs = theirs,
            Theirs30 = winOnly ? theirs : simulator.Run(monster.Items, monster.Skills, BattleSimulator.Seconds, player: theirFull, opponent: myStats),
            MyKill = myKill,
            TheirKill = theirKill,
        };
    }

    /// <summary>한 줄 요약: "이김 (14초 처치)".</summary>
    public string Short() => Win switch
    {
        true when Close => Lang.F($"접전 · 이길 확률 약 {WinChance * 100:0}% (내가 {MyKill:0.0}초, 상대 {TheirKill:0.0}초)"),
        true => Lang.F($"이김 ({Math.Ceiling(MyKill ?? 0):0}초 처치)"),
        false => Lang.F($"질 위험 (상대가 {Math.Ceiling(TheirKill ?? 0):0}초에 처치)"),
        _ => Lang.T("결판 안 남"),
    };

    public string Headline() => Win switch
    {
        true when Close => Lang.F($"접전 · 이길 확률 약 {WinChance * 100:0}% — 내가 {MyKill:0.0}초, 상대는 {TheirKill:0.0}초에 처치"),
        true => Lang.F($"이김 예상 · 내가 {Math.Ceiling(MyKill ?? 0):0}초에 처치") + (TheirKill is { } t ? Lang.F($", 상대는 {Math.Ceiling(t):0}초 걸림") : Lang.T(", 상대는 나를 못 쓰러뜨림")),
        false => Lang.F($"질 위험 · 상대가 {Math.Ceiling(TheirKill ?? 0):0}초에 나를 처치") + (MyKill is { } m ? Lang.F($", 나는 {Math.Ceiling(m):0}초 걸림") : Lang.F($", 나는 {Horizon:0}초 안에 못 쓰러뜨림")),
        _ => Lang.F($"{Horizon:0}초 안에 결판 안 남 (모래폭풍 싸움)"),
    };

    public string EnemyLine()
    {
        double T(string k) => Theirs30.Totals.TryGetValue(k, out var v) ? v : 0;
        var parts = new List<string>();
        foreach (var (label, key) in new[] { (Lang.T("피해"), "피해"), (Lang.T("독"), "독 피해"), (Lang.T("화상"), "화상 피해") })
            if (T(key) >= 0.5)
                parts.Add($"{label} {T(key):0}");
        var sustain = Theirs.SustainAt(30);
        var control = Theirs.ControlAt(30);
        return Lang.F($"상대 HP {Monster.HealthMax} · 30초 피해 {TheirDamage30:0}") +
               (parts.Count > 0 ? $" ({string.Join(" · ", parts)})" : "") +
               (sustain >= 0.5 ? Lang.F($" · 버티기 {sustain:0}") : "") +
               (control >= 0.05 ? Lang.F($" · 묶기 {control:0.#}초") : "");
    }

    public string MineLine(int myHp) =>
        Lang.F($"나 HP {myHp} · 30초 피해 {Mine.DamageAt(30):0}") +
        (Mine.SustainAt(30) >= 0.5 ? Lang.F($" · 버티기 {Mine.SustainAt(30):0}") : "") +
        (Mine.ControlAt(30) >= 0.05 ? Lang.F($" · 묶기 {Mine.ControlAt(30):0.#}초") : "");
}
