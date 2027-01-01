using System.Collections.Generic;
using System.Linq;

namespace BazaarAdvisor.Plugin;

/// <summary>
/// 선택지를 누가 골랐는지: "auto"(자동 진행) · "key"(추천 1번 키 · 버튼). 여기 없으면 사용자가 직접 고른 것.
/// 앱이 "내 선택 비교"에서 직접 고른 것만 추천과 견준다(사용자 "니가 준 점수랑 내 선택이랑 비교도 되나").
/// </summary>
internal static class PickSource
{
    private static readonly List<KeyValuePair<string, string>> s_picks = new();

    /// <summary>자동 진행 중인지(아무것도 안 사고 나간 화면이 누구 것인지 알려고).</summary>
    public static bool AutoOn { get; set; }

    public static void Mark(string? id, bool auto)
    {
        if (id is null)
            return;
        s_picks.RemoveAll(p => p.Key == id);
        s_picks.Add(new KeyValuePair<string, string>(id, auto ? "auto" : "key"));
        if (s_picks.Count > 12)
            s_picks.RemoveAt(0);
    }

    /// <summary>
    /// 이미 고른 것만(아직 선택지에 있으면 뺀다): 누른 순간 상태가 바뀌면 앱이 같은 화면을 다시 계산하고,
    /// 자동 진행이 그것을 새 추천으로 알고 서버 응답 전에 한 번 더 누를 수 있다.
    /// </summary>
    public static IEnumerable<KeyValuePair<string, string>> Done(ICollection<string>? shown) =>
        s_picks.Where(p => shown is null || !shown.Contains(p.Key));
}
