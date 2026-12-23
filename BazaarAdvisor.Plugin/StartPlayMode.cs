using System;
using System.Linq;
using System.Reflection;
using TheBazaar.UI.MainMenu;
using TheBazaar.UI.Menu;
using UnityEngine;
using UnityEngine.UI;

namespace BazaarAdvisor.Plugin;

/// <summary>
/// 런을 시작할 때 미리 골라질 모드(사용자 "일반 랭크 토너먼트 중에 런 시작할 때 어떤 걸로 자동 선택될지 지정").
/// 게임은 마지막에 시작한 일반 · 랭크만 기억한다. 메인 메뉴에 들어올 때마다 한 번, 설정한 모드 단추를 사람이 누른 것과 같은 길로 켠다.
/// 그 뒤 손으로 바꾼 것은 그대로 두고, 런 시작은 누르지 않는다.
/// </summary>
internal sealed class StartPlayMode
{
    private const BindingFlags Any = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;

    private readonly Action<string> _log;
    private readonly Func<string> _wanted;
    private int _doneMenu;
    private float _nextAt;
    private int _menu;
    private int _tries;
    private bool _failed;

    public StartPlayMode(Action<string> log, Func<string> wanted)
    {
        _log = log;
        _wanted = wanted;
    }

    public void Tick()
    {
        if (_failed || Time.unscaledTime < _nextAt)
            return;
        _nextAt = Time.unscaledTime + 0.5f;
        if (!Enum.TryParse<EMainMenuState>(_wanted(), out var wanted) ||
            wanted is not (EMainMenuState.Unranked or EMainMenuState.Ranked or EMainMenuState.Tournament))
            return;
        try
        {
            Apply(wanted);
        }
        catch (Exception ex)
        {
            // 게임 업데이트로 메뉴 구조가 바뀐 경우: 이번 실행에서는 그만둔다(게임 기본 동작 그대로).
            _failed = true;
            _log($"시작 모드 고르기 실패: {ex}");
        }
    }

    private void Apply(EMainMenuState wanted)
    {
        // 런 중에는 메뉴를 찾지 않는다(FindObjectOfType 는 무겁다).
        if (TheBazaar.Data.HasActiveRun)
            return;
        var controller = UnityEngine.Object.FindObjectOfType<MainMenuController>();
        if (controller == null || !controller.gameObject.activeInHierarchy)
            return;
        var id = controller.GetInstanceID();
        if (id == _doneMenu)
            return;
        if (id != _menu)
        {
            // 메뉴가 막 떴다: 다음 번(0.5초 뒤)부터.
            _menu = id;
            _tries = 0;
            return;
        }
        // 메뉴 준비 전(Empty) · 재개할 런이 있으면(Resume) 기다린다.
        var now = Field<MainMenuStateMachine>(controller, "_stateMachine").CurrentPanel;
        if (now is EMainMenuState.Empty or EMainMenuState.Resume)
            return;
        // 이미 그 모드면 끝. 튜토리얼 중이거나 토너먼트에서 돌아왔으면 건드리지 않는다(대기실에서 나갈지 묻는 창이 뜬다).
        if (now == wanted || now is EMainMenuState.Tutorial or EMainMenuState.Tournament)
        {
            _doneMenu = id;
            return;
        }
        if (++_tries > 6)
        {
            _doneMenu = id;
            _log($"시작 모드: {wanted} 를 고를 수 없음(잠겨 있거나 단추가 없음)");
            return;
        }
        var view = Field<PlaymodeSelectionViewComponent>(controller.GetComponent<MainMenuBaseView>(), "_playmodeSelectionView");
        var toggle = Field<Array>(view, "_playmodeOptions").Cast<object>()
            .Where(o => Field<EMainMenuState>(o, "PlayState") == wanted)
            .Select(o => Field<Toggle>(o, "Toggle"))
            .FirstOrDefault(t => t != null && t.isActiveAndEnabled && t.interactable);
        if (toggle == null)
            return;
        _log($"시작 모드: {now} → {wanted}");
        toggle.isOn = true;
    }

    private static T Field<T>(object target, string name) =>
        target.GetType().GetField(name, Any)?.GetValue(target) is T value
            ? value
            : throw new MissingFieldException(target.GetType().Name, name);
}
