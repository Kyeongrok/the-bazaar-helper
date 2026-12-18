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

    /// <summary>상대가 나를 쓰러뜨리는 시각(초).</summary>
    public double? TheirKill { get; init; }

    /// <summary>true 이김, false 짐, null 판단 어려움(둘 다 못 쓰러뜨림).</summary>
    public bool? Win => MyKill is { } m ? (TheirKill is not { } t || m < t) : TheirKill is null ? null : false;

    /// <summary>상대가 30초 동안 주는 피해(내 묶기 반영 전).</summary>
    public double TheirDamage30 => Theirs.DamageAt(30);

    public const double Horizon = 60;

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

        var myBoard = snapshot.Board.Where(c => c.IsItem).OrderBy(c => c.Socket ?? 99).ToList();
        var mine = simulator.Run(myBoard, snapshot.Skills, Horizon);
        var theirs = simulator.Run(monster.Items, monster.Skills, Horizon);

        var myHp = snapshot.HealthMax > 0 ? snapshot.HealthMax : snapshot.Health;
        var myCut = ControlShare(mine, monster.Items.Count);
        var theirCut = ControlShare(theirs, myBoard.Count);

        double? KillTime(BattleResult attacker, double attackerCut, BattleResult defender, double defenderCut, int hp)
        {
            if (hp <= 0)
                return null;
            for (var s = 1; s <= Horizon; s++)
            {
                if (attacker.DamageAt(s) * (1 - attackerCut) >= hp + defender.SustainAt(s) * (1 - defenderCut))
                    return s;
            }
            return null;
        }

        return new FightForecast
        {
            Monster = monster,
            Mine = mine,
            Theirs = theirs,
            Theirs30 = simulator.Run(monster.Items, monster.Skills),
            MyKill = KillTime(mine, theirCut, theirs, myCut, monster.HealthMax),
            TheirKill = KillTime(theirs, myCut, mine, theirCut, myHp),
        };
    }

    /// <summary>상대 아이템이 묶여 있는 시간 비율(최대 70%).</summary>
    private static double ControlShare(BattleResult controller, int victimItems) =>
        victimItems <= 0 ? 0 : Math.Min(0.7, controller.ControlAt(30) / (30.0 * victimItems));

    /// <summary>한 줄 요약: "이김 (14초 처치)".</summary>
    public string Short() => Win switch
    {
        true => $"이김 ({MyKill:0}초 처치)",
        false => $"질 위험 (상대가 {TheirKill:0}초에 처치)",
        _ => "결판 안 남",
    };

    public string Headline() => Win switch
    {
        true => $"이김 예상 · 내가 {MyKill:0}초에 처치" + (TheirKill is { } t ? $", 상대는 {t:0}초 걸림" : ", 상대는 나를 못 쓰러뜨림"),
        false => $"질 위험 · 상대가 {TheirKill:0}초에 나를 처치" + (MyKill is { } m ? $", 나는 {m:0}초 걸림" : $", 나는 {Horizon:0}초 안에 못 쓰러뜨림"),
        _ => $"{Horizon:0}초 안에 결판 안 남 (모래폭풍 싸움)",
    };

    public string EnemyLine()
    {
        double T(string k) => Theirs30.Totals.TryGetValue(k, out var v) ? v : 0;
        var parts = new List<string>();
        foreach (var (label, key) in new[] { ("피해", "피해"), ("독", "독 피해"), ("화상", "화상 피해") })
            if (T(key) >= 0.5)
                parts.Add($"{label} {T(key):0}");
        var sustain = Theirs.SustainAt(30);
        var control = Theirs.ControlAt(30);
        return $"상대 HP {Monster.HealthMax} · 30초 피해 {TheirDamage30:0}" +
               (parts.Count > 0 ? $" ({string.Join(" · ", parts)})" : "") +
               (sustain >= 0.5 ? $" · 버티기 {sustain:0}" : "") +
               (control >= 0.05 ? $" · 묶기 {control:0.#}초" : "");
    }

    public string MineLine(int myHp) =>
        $"나 HP {myHp} · 30초 피해 {Mine.DamageAt(30):0}" +
        (Mine.SustainAt(30) >= 0.5 ? $" · 버티기 {Mine.SustainAt(30):0}" : "") +
        (Mine.ControlAt(30) >= 0.05 ? $" · 묶기 {Mine.ControlAt(30):0.#}초" : "");
}
