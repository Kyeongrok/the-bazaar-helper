namespace BazaarAdvisor.Plugin;

/// <summary>
/// 정한 판 수만큼 이어서 하기(사용자 "런을 몇번 할지도 지정 할 수 있게 … 시작 버튼도"). 게임을 모르는 순수 상태 기계라 테스트할 수 있다:
/// 메뉴면 시작 버튼을 누르고, 판에 들어가면 자동 진행을 켜고, 판이 끝나 메뉴로 돌아오면 한 판으로 센다. 하던 판이 있으면 그 판이 첫 판이다.
/// </summary>
public sealed class RunLoop
{
    public enum Act { None, PressPlay, BeginAuto }

    private enum Phase { Idle, Starting, Playing }

    /// <summary>메뉴가 뜬 뒤 시작을 누르기까지(시작 모드 고르기 · 버튼 준비).</summary>
    internal const float MenuWait = 5f;
    internal const float RetryWait = 20f;
    internal const float GiveUp = 180f;

    /// <summary>한 판에 시작 버튼을 누르는 횟수(사용자 "시도는 최대 3번만").</summary>
    internal const int MaxPresses = 3;

    private Phase _phase;
    private int _presses, _errors;
    private float _since, _nextPress;
    private bool _menuSeen;

    public int Total { get; private set; }
    public int Done { get; private set; }
    public string Note { get; private set; } = "";
    public bool Active => _phase != Phase.Idle;

    public void Request(int runs, float now, int serverErrors)
    {
        if (runs <= 0)
        {
            Stop(Lang.T("멈춤"));
            return;
        }
        Total = runs;
        Done = 0;
        Note = "";
        Wait(now, serverErrors);
    }

    public void Stop(string why)
    {
        if (!Active)
            return;
        _phase = Phase.Idle;
        Note = why;
    }

    private void Wait(float now, int serverErrors)
    {
        _phase = Phase.Starting;
        _presses = 0;
        _errors = serverErrors;
        _since = now;
        _menuSeen = false;
    }

    /// <param name="atMenu">메인 메뉴의 시작(재개) 버튼이 보이는지.</param>
    /// <param name="activeRun">하던 판이 있는지(메뉴로 나와 있어도 true).</param>
    /// <param name="inRun">판 화면에 들어와 있는지.</param>
    /// <param name="autoOn">자동 진행이 켜져 있는지.</param>
    /// <param name="tournament">토너먼트가 골라져 있는지(대신 시작하지 않는다).</param>
    public Act Tick(float now, bool atMenu, bool activeRun, bool inRun, bool autoOn, bool tournament, int serverErrors)
    {
        if (_phase == Phase.Playing)
        {
            if (atMenu && !activeRun)
            {
                Done++;
                if (Done >= Total)
                    Stop(Lang.F($"{Total}판을 다 했습니다"));
                else
                    Wait(now, serverErrors);
            }
            else if (!autoOn)
                Stop(Lang.T("자동 진행이 멈춰 남은 판도 멈춤"));
            return Act.None;
        }
        if (_phase != Phase.Starting)
            return Act.None;
        if (serverErrors != _errors)
        {
            Stop(Lang.T("서버가 거절해 멈춤"));
            return Act.None;
        }
        if (inRun && activeRun && !atMenu)
        {
            _phase = Phase.Playing;
            return Act.BeginAuto;
        }
        if (now - _since > GiveUp)
        {
            Stop(Lang.T("3분 동안 판에 들어가지 못해 멈춤"));
            return Act.None;
        }
        if (!atMenu)
        {
            _menuSeen = false;
            return Act.None;
        }
        if (!_menuSeen)
        {
            _menuSeen = true;
            _nextPress = now + (_presses == 0 ? MenuWait : RetryWait);
        }
        if (now < _nextPress)
            return Act.None;
        if (tournament && !activeRun)
        {
            Stop(Lang.T("토너먼트는 대신 시작하지 않음"));
            return Act.None;
        }
        if (_presses >= MaxPresses)
        {
            Stop(Lang.T("시작을 세 번 눌러도 안 돼 멈춤"));
            return Act.None;
        }
        _presses++;
        _nextPress = now + RetryWait;
        return Act.PressPlay;
    }
}
