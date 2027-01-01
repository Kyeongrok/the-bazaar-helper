using System.Collections.Generic;
using System.Linq;

namespace BazaarAdvisor.Forms;

/// <summary>
/// 게임 안 단축키 목록과 기본 키(사용자 "단축키 다른걸로 지정 할 수 있게 하고 보조단축키도 넣을 수 있게").
/// 키 이름은 Unity Input System 의 Key 이름(A, Digit1, Numpad1, F1, Space …) — 플러그인이 그대로 읽는다.
/// 자리 배치(숫자 두 번)는 숫자 자체가 아이템 번호라 바꾸지 않는다.
/// </summary>
public static class GameHotkeys
{
    public sealed record Action(string Id, string Label, string Detail, string Primary, string Secondary);

    public static readonly IReadOnlyList<Action> All = new[]
    {
        new Action("recommend", Lang.T("추천 고르기"), Lang.T("지금 추천 1순위 선택지를 고르기 (오버레이 번호 1과 같음 — 조우 · 상점 · 스킬 · 업그레이드). 고를 게 없으면 전투 뒤 계속, 메인 메뉴에서는 재개"), "N", ""),
        new Action("choice1", Lang.T("선택지 1번"), Lang.T("오버레이 번호 1의 선택지 고르기 — 조우는 들어가기, 상점 아이템은 바로 사기(확인 없음), 스킬은 고르기, 업그레이드 · 강화 이벤트는 그 내 아이템을 받침대에"), "Q", ""),
        new Action("choice2", Lang.T("선택지 2번"), Lang.T("오버레이 번호 2"), "W", ""),
        new Action("choice3", Lang.T("선택지 3번"), Lang.T("오버레이 번호 3"), "E", ""),
        new Action("choice4", Lang.T("선택지 4번"), Lang.T("오버레이 번호 4"), "R", ""),
        new Action("choice5", Lang.T("선택지 5번"), Lang.T("오버레이 번호 5"), "T", ""),
        new Action("choice6", Lang.T("선택지 6번"), Lang.T("오버레이 번호 6"), "Y", ""),
        new Action("choice7", Lang.T("선택지 7번"), Lang.T("오버레이 번호 7"), "U", ""),
        new Action("choice8", Lang.T("선택지 8번"), Lang.T("오버레이 번호 8"), "I", ""),
        new Action("choice9", Lang.T("선택지 9번"), Lang.T("오버레이 번호 9"), "O", ""),
        new Action("choice10", Lang.T("선택지 10번"), Lang.T("오버레이 번호 10"), "P", ""),
        new Action("reroll", Lang.T("리롤"), Lang.T("상점 리롤 (골드 · 남은 횟수는 게임이 확인)"), "F", ""),
        new Action("exit", Lang.T("계속 · 나가기"), Lang.T("전투가 끝난 뒤: 계속 · 상점 / 조우: 나가기 (나갈 수 없는 선택이면 무시)"), "D", ""),
        new Action("storage", Lang.T("보관함"), Lang.T("보관함 열기 · 닫기"), "A", ""),
        new Action("arrange", Lang.T("추천대로 배치"), Lang.T("보드 옆 \"추천대로 배치\" 버튼과 같음 — 추천 배치대로 자리 옮기기(보관함 오가기 포함)"), "M", ""),
        new Action("sell", Lang.T("팔기 추천 실행"), Lang.T("오버레이 \"팔기 추천\" 창의 실행 버튼과 같음 — 맨 위 추천 하나를 팔기 (추천이 없거나 전투 중이면 무시)"), "V", ""),
        new Action("combo", Lang.T("조합 계산"), Lang.T("오버레이 \"조합 계산\" 버튼과 같음 — 가진 아이템으로 더 센 조합 찾기 (전투 중에는 무시)"), "C", ""),
        new Action("combo1", Lang.T("조합 추천 1 고르기"), Lang.T("조합 계산 결과의 추천 1을 추천 배치로 (다시 누르면 해제)"), "Z", ""),
        new Action("combo2", Lang.T("조합 추천 2 고르기"), Lang.T("조합 계산 결과의 추천 2를 추천 배치로 (다시 누르면 해제)"), "X", ""),
        new Action("auto", Lang.T("추천대로 이어서 진행"), Lang.T("오버레이 \"추천 진행\" 버튼과 같음 — 추천 1순위 고르기(N)를 추천이 새로 나올 때마다 설정한 횟수(기본 3)만큼 이어서. 진행 중에 다시 누르면 멈춤"), "K", ""),
        new Action("autostop", Lang.T("이어서 진행 멈추기"), Lang.T("추천대로 이어서 진행하는 중이면 바로 멈춤 (진행 중이 아니면 아무 일도 없음)"), "S", ""),
        new Action("quit", Lang.T("게임 종료 (런 도중)"), Lang.T("게임 안 메뉴의 종료와 같음 — 3초 안에 두 번 눌러야 꺼짐. 하던 런은 다음에 재개"), "", ""),
        new Action("concede", Lang.T("항복 (런 도중)"), Lang.T("게임 안 메뉴의 항복과 같음 — 3초 안에 두 번 눌러야 이 런을 포기. 전투 중에는 무시"), "", ""),
        new Action("resume", Lang.T("재개 (메인 메뉴)"), Lang.T("메인 메뉴의 재개 버튼"), "Q", "D"),
    }.Where(a => Features.AutoPlay || a.Id is not ("auto" or "autostop")).ToList();

    /// <summary>설정값(없으면 기본) → 동작별 (주, 보조) 키.</summary>
    public static (string Primary, string Secondary) Get(Dictionary<string, string[]>? bindings, Action action) =>
        bindings is not null && bindings.TryGetValue(action.Id, out var keys) && keys is not null
            ? (keys.ElementAtOrDefault(0) ?? "", keys.ElementAtOrDefault(1) ?? "")
            : (action.Primary, action.Secondary);

    /// <summary>오버레이 파일 줄: "#keys\tchoice1=Q,\treroll=F,…".</summary>
    public static string OverlayLine(Dictionary<string, string[]>? bindings) =>
        "#keys\t" + string.Join("\t", All.Select(a =>
        {
            var (p, s) = Get(bindings, a);
            return $"{a.Id}={p},{s}";
        }));

    /// <summary>WPF 키 이름 → Unity Key 이름. 못 쓰는 키면 null.</summary>
    public static string? FromWpf(System.Windows.Input.Key key)
    {
        var name = key.ToString();
        if (key >= System.Windows.Input.Key.A && key <= System.Windows.Input.Key.Z)
            return name;
        if (key >= System.Windows.Input.Key.D0 && key <= System.Windows.Input.Key.D9)
            return "Digit" + name[1];
        if (key >= System.Windows.Input.Key.NumPad0 && key <= System.Windows.Input.Key.NumPad9)
            return "Numpad" + name[^1];
        if (key >= System.Windows.Input.Key.F1 && key <= System.Windows.Input.Key.F12)
            return name;
        return key switch
        {
            System.Windows.Input.Key.Space => "Space",
            System.Windows.Input.Key.Tab => "Tab",
            System.Windows.Input.Key.Enter => "Enter",
            System.Windows.Input.Key.Insert => "Insert",
            System.Windows.Input.Key.Home => "Home",
            System.Windows.Input.Key.End => "End",
            System.Windows.Input.Key.PageUp => "PageUp",
            System.Windows.Input.Key.PageDown => "PageDown",
            System.Windows.Input.Key.Left => "LeftArrow",
            System.Windows.Input.Key.Right => "RightArrow",
            System.Windows.Input.Key.Up => "UpArrow",
            System.Windows.Input.Key.Down => "DownArrow",
            System.Windows.Input.Key.OemTilde => "Backquote",
            System.Windows.Input.Key.OemMinus => "Minus",
            System.Windows.Input.Key.OemPlus => "Equals",
            System.Windows.Input.Key.OemOpenBrackets => "LeftBracket",
            System.Windows.Input.Key.OemCloseBrackets => "RightBracket",
            System.Windows.Input.Key.OemPipe => "Backslash",
            System.Windows.Input.Key.OemSemicolon => "Semicolon",
            System.Windows.Input.Key.OemQuotes => "Quote",
            System.Windows.Input.Key.OemComma => "Comma",
            System.Windows.Input.Key.OemPeriod => "Period",
            System.Windows.Input.Key.OemQuestion => "Slash",
            System.Windows.Input.Key.Multiply => "NumpadMultiply",
            System.Windows.Input.Key.Add => "NumpadPlus",
            System.Windows.Input.Key.Subtract => "NumpadMinus",
            System.Windows.Input.Key.Divide => "NumpadDivide",
            _ => null,
        };
    }

    /// <summary>화면에 보일 이름(Digit1 → 1, Numpad1 → 숫자패드 1, LeftArrow → ←).</summary>
    public static string Display(string key) => key switch
    {
        "" => "",
        _ when key.StartsWith("Digit") => key[5..],
        _ when key.StartsWith("Numpad") && key.Length == 7 => Lang.T("숫자패드 ") + key[6..],
        "LeftArrow" => "←",
        "RightArrow" => "→",
        "UpArrow" => "↑",
        "DownArrow" => "↓",
        "Backquote" => "`",
        "Minus" => "-",
        "Equals" => "=",
        "LeftBracket" => "[",
        "RightBracket" => "]",
        "Backslash" => "\\",
        "Semicolon" => ";",
        "Quote" => "'",
        "Comma" => ",",
        "Period" => ".",
        "Slash" => "/",
        _ => key,
    };
}
