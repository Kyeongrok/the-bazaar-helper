using System.Diagnostics;

namespace BazaarAdvisor.Main.Services;

/// <summary>
/// 분석 단계 하나에 걸린 시간과 그동안 부른 시뮬레이션 수. Hits 는 그중 같은 입력이라 저장해 둔 결과를 꺼낸 수
/// (새로 계산한 수 = Runs − Hits; 사용자 "시뮬레이션을 뭐 이리 많이 하냐").
/// </summary>
public sealed record PhaseTiming(string Name, long Milliseconds, long Runs, long Hits = 0)
{
    public long Fresh => Math.Max(0, Runs - Hits);
}

/// <summary>지금 도는 분석: 단계 경로(바깥 → 안), 그 단계에서 보는 것(아이템 · 선택지), 경과, 시뮬 수, 끝난 단계.</summary>
public sealed record AnalysisStatus(IReadOnlyList<string> Path, string Note, double Seconds, long Runs, IReadOnlyList<PhaseTiming> Done);

/// <summary>
/// 분석 단계별 시간 재기(사용자 "뭐 연산하는데 시간 많이 걸리는지 보는 메뉴"). 분석 스레드마다 따로 모은다.
/// 시뮬 수는 전체 카운터의 차이라 같은 때 다른 분석이 돌면 섞일 수 있다.
/// 지금 단계는 <see cref="Current"/> 로 다른 스레드(앱 · 오버레이 "계산 중" 표시)에서 읽는다(사용자 "뭐 계산중인지 나오게").
/// </summary>
public static class AnalysisTimer
{
    [ThreadStatic] private static List<PhaseTiming>? t_list;

    private static readonly object s_gate = new();
    private static readonly List<string> s_path = new();
    private static List<PhaseTiming>? s_done;
    private static string s_note = "";
    private static Stopwatch? s_clock;
    private static long s_runs;

    public static void Begin()
    {
        t_list = new List<PhaseTiming>();
        lock (s_gate)
        {
            s_path.Clear();
            s_done = t_list;
            s_note = "";
            s_clock = Stopwatch.StartNew();
            s_runs = BattleSimulator.RunCount;
        }
    }

    public static IReadOnlyList<PhaseTiming> End()
    {
        var list = t_list ?? new List<PhaseTiming>();
        t_list = null;
        lock (s_gate)
            if (ReferenceEquals(s_done, list))
            {
                s_done = null;
                s_clock = null;
                s_path.Clear();
                s_note = "";
            }
        return list;
    }

    /// <summary>지금 단계에서 보는 것(예: "선택지 2/3 · 톡의 시계"). 단계가 끝나면 지워진다.</summary>
    public static void Note(string text)
    {
        if (t_list is null && s_done is null)
            return;
        lock (s_gate)
            s_note = text;
    }

    /// <summary>지금 도는 분석. 없으면 null.</summary>
    public static AnalysisStatus? Current
    {
        get
        {
            lock (s_gate)
                return s_clock is null
                    ? null
                    : new AnalysisStatus(s_path.ToList(), s_note, s_clock.Elapsed.TotalSeconds, BattleSimulator.RunCount - s_runs, s_done?.ToList() ?? new List<PhaseTiming>());
        }
    }

    public static T Measure<T>(string name, Func<T> work)
    {
        var list = t_list;
        if (list is null)
            return work();
        var runs = BattleSimulator.RunCount;
        var hits = BattleSimulator.CacheHits;
        var sw = Stopwatch.StartNew();
        lock (s_gate)
        {
            s_path.Add(name);
            s_note = "";
        }
        try
        {
            return work();
        }
        finally
        {
            lock (s_gate)
            {
                list.Add(new PhaseTiming(name, sw.ElapsedMilliseconds, BattleSimulator.RunCount - runs, BattleSimulator.CacheHits - hits));
                if (s_path.Count > 0)
                    s_path.RemoveAt(s_path.Count - 1);
                s_note = "";
            }
        }
    }

    public static void Measure(string name, Action work) => Measure<object?>(name, () => { work(); return null; });
}
