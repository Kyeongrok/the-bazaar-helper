using System;
using System.Reflection;
using UnityEngine;

namespace BazaarAdvisor.Plugin;

/// <summary>
/// 런 도중의 "종료"(게임 끄기) · "항복"(이 런 포기) — 게임 안 메뉴(FightMenuDialog)의 같은 단추가 하는 일을 그대로 부른다
/// (사용자 "중간에 종료와 항복이 있는데 두가지 기능도 되게 해"). 되돌릴 수 없어 3초 안에 두 번 눌러야 한다.
/// 게임이 항복을 막는 때(전투 · 상대 찾기 · 런 끝 화면)에는 하지 않는다.
/// </summary>
internal sealed class RunMenu
{
    public enum Command { None, Quit, Concede }

    private const float ConfirmSeconds = 3f;
    private const BindingFlags Any = BindingFlags.Instance | BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public;

    private static readonly Type? s_dialog = typeof(TheBazaar.Data).Assembly.GetType("FightMenuDialog", throwOnError: false);
    private static readonly MethodInfo? s_quit = s_dialog?.GetMethod("OnExitClick", Any);
    private static readonly MethodInfo? s_concede = s_dialog?.GetMethod("OnGiveupClick", Any);
    private static readonly MethodInfo? s_concedeBlocked = s_dialog?.GetMethod("IsConcedeBlockedByState", Any);

    private readonly Action<string> _log;
    private UnityEngine.Object? _found;
    private float _findAt;
    private Command _armed;
    private float _armedAt = -10f;

    public RunMenu(Action<string> log) => _log = log;

    /// <summary>런 화면인가(게임 안 메뉴가 있다) — 단추를 보일 때.</summary>
    public bool Available { get; private set; }

    /// <summary>지금 항복할 수 있는가.</summary>
    public bool CanConcede { get; private set; }

    /// <summary>한 번 눌러 확인을 기다리는 것.</summary>
    public Command Armed => Time.unscaledTime - _armedAt < ConfirmSeconds ? _armed : Command.None;

    public void Tick()
    {
        if (s_dialog is null || Time.unscaledTime < _findAt)
            return;
        _findAt = Time.unscaledTime + 0.5f;
        try
        {
            if (!TheBazaar.Data.HasActiveRun)
                _found = null;
            else if (_found == null)
                _found = UnityEngine.Object.FindObjectOfType(s_dialog);
            Available = _found != null;
            CanConcede = Available && s_concede is not null && s_concedeBlocked?.Invoke(null, null) is false;
        }
        catch (Exception ex)
        {
            Available = CanConcede = false;
            _findAt = Time.unscaledTime + 10f;
            _log($"종료 · 항복 단추 준비 실패: {ex}");
        }
    }

    /// <summary>단추 · 단축키를 눌렀다: 처음이면 확인을 기다리고, 3초 안에 같은 것을 또 누르면 한다.</summary>
    public void Press(Command command)
    {
        if (!Available || _found == null || (command == Command.Concede && !CanConcede))
            return;
        if (Armed != command)
        {
            _armed = command;
            _armedAt = Time.unscaledTime;
            return;
        }
        _armedAt = -10f;
        try
        {
            _log(command == Command.Quit ? "게임 종료 누름" : "항복 누름");
            (command == Command.Quit ? s_quit : s_concede)?.Invoke(_found, null);
        }
        catch (Exception ex)
        {
            _log($"종료 · 항복 실패: {ex}");
        }
    }
}
