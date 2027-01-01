namespace BazaarAdvisor.Main.Services;

/// <summary>
/// 전투 기록을 런별로 묶는다(사용자 "전투만 나열돼 있어서 보기 힘드네"). 전투 기록에는 런 번호가 없어 앞 전투와 견줘 나눈다:
/// 영웅이 바뀌거나, 날짜 · 시간이나 승 · 패 수가 줄면 새 런. 런 번호가 있는 선택지 기록 53판과 모두 일치(12-24).
/// </summary>
public static class BattleRuns
{
    /// <param name="Battles">이 런의 전투(최신이 먼저).</param>
    public sealed record Run(DateTime Start, string? Hero, int LastDay, int Wins, int Losses, IReadOnlyList<BattleRecord> Battles);

    /// <summary>승수가 많은 런부터. 승수가 같으면 진 것이 적은 런, 그다음 최신 런(사용자 "전투기록 승수 내림차순 정렬이 기본").</summary>
    public static IReadOnlyList<Run> ByWins(IEnumerable<Run> runs) =>
        runs.OrderByDescending(r => r.Wins).ThenBy(r => r.Losses).ThenByDescending(r => r.Start).ToList();

    /// <summary>같은 날짜 · 시간의 전투가 이보다 떨어져 있으면 다른 런이다(1일차에 그만두고 새로 시작).</summary>
    private static readonly TimeSpan SameFight = TimeSpan.FromMinutes(3);

    /// <param name="newestFirst">최신이 먼저인 기록(BattleLog.Recent).</param>
    /// <param name="cut">기록이 더 있는데 잘라 읽었는지: 맨 앞 런은 앞부분이 없을 수 있어 뺀다.</param>
    /// <returns>최신 런이 먼저.</returns>
    public static IReadOnlyList<Run> Of(IReadOnlyList<BattleRecord> newestFirst, bool cut = false)
    {
        var groups = new List<List<BattleRecord>>();
        foreach (var battle in newestFirst)
            if (groups.Count > 0 && SameRun(battle, groups[^1][^1]))
                groups[^1].Add(battle);
            else
                groups.Add(new List<BattleRecord> { battle });
        if (cut && groups.Count > 1)
            groups.RemoveAt(groups.Count - 1);
        return groups.Select(g =>
        {
            var (wins, losses) = Score(g[0]);
            return new Run(g[^1].Time, g[0].Hero, g[0].Day, wins, losses, g);
        }).ToList();
    }

    private static bool SameRun(BattleRecord before, BattleRecord after)
    {
        var order = (after.Day, after.Hour).CompareTo((before.Day, before.Hour));
        var (w0, l0) = Score(before);
        var (w1, l1) = Score(after);
        return before.Hero == after.Hero && order >= 0 && w1 >= w0 && l1 >= l0 && (order > 0 || after.Time - before.Time <= SameFight);
    }

    /// <summary>"4승 5패" → (4, 5).</summary>
    private static (int Wins, int Losses) Score(BattleRecord r)
    {
        var m = System.Text.RegularExpressions.Regex.Match(r.Record ?? "", @"^(\d+)승 (\d+)패");
        return m.Success ? (int.Parse(m.Groups[1].Value), int.Parse(m.Groups[2].Value)) : (0, 0);
    }
}
