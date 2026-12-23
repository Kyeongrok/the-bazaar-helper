using BazaarAdvisor.Main.Models;

namespace BazaarAdvisor.Main.Services;

/// <summary>
/// 이 런이 10승으로 끝날 확률 어림(0~1). Low~High 는 앞으로 덱이 어떻게 크느냐(운 · 선택)에 따른 폭 — 가운데 절반쯤이 이 사이.
/// </summary>
/// <param name="Prestige">계산에 쓴 프레스티지.</param>
/// <param name="LastStand">한 번뿐인 "0 이하가 될 패배를 1로 버티기"가 아직 남았는지.</param>
/// <param name="LossesLeft">다음 전투부터 내리 질 때 몇 번째 패배에 끝나는지.</param>
public sealed record TenWin(double Chance, double Low, double High, int WinsNeeded, int Prestige, bool LastStand, int LossesLeft)
{
    /// <summary>식을 바꾸면 올린다(기록에 같이 남겨 나중에 섞이지 않게).</summary>
    public const int Model = 1;
}

/// <summary>
/// 10승 확률(사용자 "10승 하는게 목표니까"): 하루에 플레이어전 한 번, 지면 그 일차만큼 프레스티지가 깎이고,
/// 0 이하가 될 패배는 런에 한 번만 1로 버틴다(과거 42런 기록과 모두 맞음). 남은 날을 끝까지 셈한다.
/// </summary>
/// <remarks>
/// 앞날의 하루 승률은 과거 PvP 277판으로 맞췄다: 지금 덱의 승률이 힘을 쓰는 것은 하루 이틀 뒤까지고 나흘쯤이면 평균(약 66%)과 다름없다.
/// 끝까지 간 런 24판뿐이라 덱 · 일차별 가중치는 더 못 나눈다 — offers.jsonl 에 값과 재료를 남기니 쌓이면 다시 맞춘다.
/// </remarks>
public static class TenWinOdds
{
    public const int Goal = 10;

    // logit(그날 승률) = (다음 전투 0 · 그 뒤 Growth) + Deck × Fade^(며칠 뒤) × logit(지금 승률) + 런마다의 운(표준편차 Luck)
    private const double Growth = 0.66, Deck = 0.80, Fade = 0.43, Luck = 1.0;

    /// <summary>표준정규를 같은 무게 9칸으로 나눈 가운데 값.</summary>
    private static readonly double[] Lucks = { -1.593, -0.967, -0.589, -0.282, 0, 0.282, 0.589, 0.967, 1.593 };

    /// <summary>지금 상태에서. 프레스티지를 모르면 null.</summary>
    public static TenWin? For(GameSnapshot s, double winNow, bool lastStandUsed)
    {
        var prestige = s.Attribute("Prestige");
        if (!s.InRun || s.Day <= 0 || prestige <= 0)
            return null;
        // 오늘 플레이어전을 이미 했으면(승+패 = 일차) 다음 전투는 내일.
        var day = s.Victories + s.Losses >= s.Day ? s.Day + 1 : s.Day;
        return For(day, s.Victories, prestige, lastStandUsed, winNow);
    }

    public static TenWin For(int day, int wins, int prestige, bool lastStandUsed, double winNow)
    {
        var values = Lucks.Select(luck => Run(day, wins, prestige, lastStandUsed, winNow, luck * Luck)).ToList();
        var left = 0;
        for (int d = day, p = prestige, used = lastStandUsed ? 1 : 0; ; d++)
        {
            left++;
            if (p - d > 0)
                p -= d;
            else if (used == 1)
                break;
            else
                (p, used) = (1, 1);
        }
        // 폭은 운 하위 · 상위 1/4 쯤(아홉 칸의 셋째 · 일곱째).
        return new TenWin(values.Average(), values[2], values[6], Math.Max(0, Goal - wins), prestige, !lastStandUsed, left);
    }

    private static double Run(int firstDay, int wins, int prestige, bool used, double winNow, double luck)
    {
        var x = Math.Log(Math.Clamp(winNow, 0.02, 0.98) / (1 - Math.Clamp(winNow, 0.02, 0.98)));
        var memo = new Dictionary<(int, int, int, bool), double>();
        double Go(int day, int w, int p, bool u)
        {
            if (w >= Goal)
                return 1;
            if (memo.TryGetValue((day, w, p, u), out var known))
                return known;
            var ahead = day - firstDay;
            var win = 1 / (1 + Math.Exp(-((ahead == 0 ? 0 : Growth) + Deck * Math.Pow(Fade, ahead) * x + luck)));
            var left = p - day;
            var lose = left > 0 ? Go(day + 1, w, left, u) : u ? 0 : Go(day + 1, w, 1, true);
            return memo[(day, w, p, u)] = win * Go(day + 1, w + 1, p, u) + (1 - win) * lose;
        }
        return Go(firstDay, wins, prestige, used);
    }

    /// <summary>
    /// 이번 런에서 "1로 버티기"를 이미 썼는지: 과거 전투(최신이 먼저)에서 이 런의 플레이어전 패배 때 프레스티지가 일차 이하였는지 본다.
    /// 기록이 없으면 프레스티지가 1일 때 썼다고 본다(정확히 1이 되는 일은 드물다).
    /// </summary>
    public static bool LastStandUsed(GameSnapshot s, IEnumerable<BattleRecord> newestFirst)
    {
        if (s.Losses == 0)
            return false;
        int day = s.Day + 1, losses = 0;
        foreach (var b in newestFirst.Where(b => b.Kind == "pvp"))
        {
            if (b.Hero != s.Hero || b.Day >= day || losses >= s.Losses)
                break;
            day = b.Day;
            if (b.Win)
                continue;
            losses++;
            if (b.Attributes?.TryGetValue("Prestige", out var p) != true)
                break;
            if (b.Attributes["Prestige"] - b.Day <= 0)
                return true;
        }
        return losses < s.Losses && s.Attribute("Prestige") == 1;
    }
}
