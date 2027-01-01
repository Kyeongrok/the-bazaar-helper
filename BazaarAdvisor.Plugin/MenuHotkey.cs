using System.Collections.Generic;
using System;
using System.Linq;
using System.Reflection;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.UI;

namespace BazaarAdvisor.Plugin;

/// <summary>
/// 단축키(앱 설정에서 주 · 보조 키를 바꿀 수 있다, 아래는 기본): 숫자 = 자리 배치(두 번: 5 → 1 맞바꾸기, 보관함이 열려 있으면 보관함 4 → 보드 5 교체), Q W E R T Y U I O P = 오버레이 번호 1~10 선택지(사기 · 고르기 · 업그레이드할 내 아이템),
/// N = 추천 1순위 고르기, F = 리롤, A = 보관함 열기 · 닫기, D = 전투 뒤 계속 · 나가기, 메인 메뉴에서 Q · D = 재개.
/// 사용자가 키를 누를 때 버튼 한 번 누르는 것과 같다(스스로 아무것도 하지 않는다).
/// </summary>
internal sealed class MenuHotkey
{
    private readonly Action<string> _warn;
    private Type? _viewType;
    private FieldInfo? _playField;
    private bool _resolved;
    private string? _lastError;

    private readonly ScoreOverlay? _overlay;

    private static readonly MethodInfo s_buttonAction = typeof(TheBazaar.RerollButton)
        .GetMethod("ButtonAction", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public)!;

    public MenuHotkey(Action<string> warn, ScoreOverlay? overlay = null)
    {
        _warn = warn;
        _overlay = overlay;
    }

    public void Tick()
    {
        try
        {
            // 오버레이 "추천대로 배치" 버튼으로 시작한 자리 옮기기는 키 설정과 상관없이 이어 간다.
            // 단축키를 꺼도 판 이어 하기가 메뉴를 알아야 해서 맨 먼저.
            // 메인 메뉴 찾기는 0.5초마다(매 프레임 FindObjectOfType 는 무겁다).
            if (Time.unscaledTime >= _menuFindAt)
            {
                _menuFindAt = Time.unscaledTime + 0.5f;
                _mainMenu = Resolve() ? UnityEngine.Object.FindObjectOfType(_viewType!) as Component : null;
            }
            var mainMenu = _mainMenu;
            if (mainMenu == null || !mainMenu.gameObject.activeInHierarchy)
                mainMenu = null;
            // 메인 메뉴: 재개 키(Q · D) 또는 추천 키(N) = 재개(사용자 "여기도 n 누르면 재개").
            PlayButton = mainMenu is not null && _playField!.GetValue(mainMenu) is Button play && play.gameObject.activeInHierarchy ? play : null;
            QueueTick();
            ArrangeTick();
            SellTick();
            RoomSelectTick();
            AutoTick();
#if AUTOPLAY
            RunsTick(mainMenu);
#endif
            var keyboard = Keyboard.current;
            if (keyboard is null || _overlay is { HotkeysEnabled: false })
                return;
            if (Typing())
                return;
            // 숫자(숫자줄 · 숫자패드) = 자리 배치만: 두 번 누르면(5 → 1) 두 보드 아이템 자리 바꾸기,
            // 보관함이 열려 있으면 첫 숫자 = 보관함 아이템, 둘째 = 바꿀 보드 아이템. 선택지 고르기는 Q W E R T 로 옮겼다
            // (사용자 "선택할게 있을 때 자리배치 단축키 쓰면 선택이 되버리는데 … 자리배치는 숫자로 분기는 qwert 로").
            if (PressedDigit(keyboard) is int digit && !BoundElsewhere(keyboard))
            {
                if (_pending is int first && Time.unscaledTime - _pendingAt < 3f)
                {
                    _pending = null;
                    if (_pendingStash)
                        StashToBoard(first, digit);
                    else if (first != digit)
                        SwapBoard(first, digit);
                    return;
                }
                _pendingStash = TheBazaar.Data.IsStorageOpen;
                _pending = digit;
                _pendingAt = Time.unscaledTime;
                return;
            }
            if (mainMenu is not null)
            {
                // 게임을 켰을 때 하던 런이 있으면(버튼이 "재개") 한 번 자동으로 누른다(사용자 "게임 실행했을 때 이전 게임 플레이 중이면 재개 자동으로").
                // 게임을 켠 뒤 처음 본 메인 메뉴에서만: 런 도중 일부러 메뉴로 나온 것까지 되돌리지 않게.
                if (!_autoResumeDone && PlayButton is { } resume)
                {
                    _autoResumeAt ??= Time.unscaledTime + 1.5f; // 메뉴가 다 뜬 뒤(버튼이 눌리게 되기까지) 잠깐 기다린다.
                    if (Time.unscaledTime >= _autoResumeAt)
                    {
                        _autoResumeDone = true;
                        if (_overlay is not { AutoResume: false } && ButtonText(resume) is { } label &&
                            (label.Contains("재개") || label.IndexOf("resume", StringComparison.OrdinalIgnoreCase) >= 0 || label.IndexOf("continue", StringComparison.OrdinalIgnoreCase) >= 0))
                        {
                            _warn($"자동 재개: \"{label}\" 누름");
                            PressPlay(mainMenu);
                        }
                    }
                }
#if AUTOPLAY
                if (Pressed(keyboard, "autostop"))
                {
                    _runs.Stop("단축키로 멈춤");
                    return;
                }
#endif
                if (Pressed(keyboard, "resume") || Pressed(keyboard, "recommend"))
                    PressPlay(mainMenu);
                return;
            }
            // Q ~ P = 오버레이 번호 1 ~ 10 의 선택지(조우 들어가기 · 상점 사기 · 스킬 고르기).
            // N = 추천 1순위 고르기(사용자 "n 누르면 다음 추천 선택지 선택").
            // 고를 선택지가 없으면 전투 뒤 "계속".
            // 전투가 끝나 "계속"이 보이면 그것부터(사용자 "전투 끝나면 계속 누르는 것도 n 으로"), 아니면 추천 1순위.
            if (Pressed(keyboard, "recommend"))
            {
                FollowRecommendation(auto: false);
                return;
            }
#if AUTOPLAY
            // S: 이어서 진행하는 중이면 멈추기만(사용자 "자동 진행중에 멈추는 단축키 추가 s").
            if (Pressed(keyboard, "autostop"))
            {
                if (_overlay?.StopAuto() == true)
                    _warn("추천 진행: 단축키로 멈춤");
                return;
            }
            // K: 추천대로 설정한 횟수만큼 이어서(진행 중이면 멈춤).
            if (Pressed(keyboard, "auto"))
            {
                _overlay?.RequestAuto();
                return;
            }
#endif
            for (var i = 0; i < 10; i++)
            {
                if (Pressed(keyboard, $"choice{i + 1}"))
                {
                    SelectWithRoom(i + 1);
                    return;
                }
            }
            // 게임 종료 · 항복(기본 키 없음, 3초 안에 두 번).
            if (Pressed(keyboard, "quit"))
            {
                _overlay?.RunMenu?.Press(RunMenu.Command.Quit);
                return;
            }
            if (Pressed(keyboard, "concede"))
            {
                _overlay?.RunMenu?.Press(RunMenu.Command.Concede);
                return;
            }
            // F: 상점 리롤 버튼(골드 부족 · 남은 횟수 · 전투 중 확인은 게임이 한다).
            if (Pressed(keyboard, "reroll"))
            {
                PressReroll();
                return;
            }
            // M: 추천대로 배치(보드 옆 버튼과 같음, 사용자 "추천대로 배치도 단축키 … 기본값은 m").
            if (Pressed(keyboard, "arrange"))
            {
                _overlay?.RequestArrange();
                return;
            }
            // V: 팔기 추천 실행(창의 버튼과 같음, 사용자 "팔기 추천 실행도 단축키 달아줘").
            if (Pressed(keyboard, "sell"))
            {
                if (_overlay is { Selling: false, SellPlanKey.Length: > 0 } && !TheBazaar.Data.IsInCombat)
                    _overlay.RequestSell();
                return;
            }
            // C: 조합 계산, Z · X: 나온 추천 1 · 2 고르기(사용자 "조합계산도 단축키 지정할 수 있게").
            if (Pressed(keyboard, "combo"))
            {
                _overlay?.RequestCombo();
                return;
            }
            for (var i = 1; i <= 2; i++)
            {
                if (Pressed(keyboard, $"combo{i}"))
                {
                    _overlay?.PickCombo(i);
                    return;
                }
            }
            // A: 보관함 열기 · 닫기(게임의 보관함 버튼과 같은 경로, 게임이 상호작용을 막는 중이면 무시).
            if (Pressed(keyboard, "storage"))
            {
                global::BoardManager.Instance?.TryToggleStorage();
                _arrangeOpenedStash = false; // 사용자가 직접 연 · 닫은 보관함은 배치가 끝나도 그대로 둔다.
                return;
            }
            // D: 전투 뒤 "계속", 아니면 나가기(상점 · 조우). 나갈 수 없는 선택이면 게임이 막는다.
            if (Pressed(keyboard, "exit") && !ContinueAfterCombat() && !ContinueEndOfRun())
                ExitEncounter();
        }
        catch (Exception ex)
        {
            if (ex.Message != _lastError)
            {
                _lastError = ex.Message;
                _warn($"menu hotkey failed: {ex}");
            }
        }
    }

    /// <summary>메인 메뉴의 재개 버튼(보일 때만) — 오버레이가 그 위에 키를 표시한다.</summary>
    public static Button? PlayButton { get; private set; }

    private Component? _mainMenu;
    private float _menuFindAt;

    private string? _arrangeScene;
    private int _arrangeCount;

    /// <summary>
    /// 자동 진행이 같은 곳(날 · 시 · 만난 곳 · 가진 아이템)에서 배치를 맞추는 것은 세 번까지. 추천이 두 배치를 오가면
    /// "바로 앞 추천과 다르다"만 봐서는 못 막아, 같은 상점에서 25분 넘게 자리만 맞바꿨다(12-24 9판 6일차).
    /// </summary>
    private bool MayArrange()
    {
        var player = TheBazaar.Data.Run?.Player;
        var mine = (player?.Hand is { } hand ? Ordered(hand) : new()).Concat(player?.Stash is { } stash ? Ordered(stash) : new())
            .Select(c => c.InstanceId.Value).OrderBy(x => x, StringComparer.Ordinal);
        var scene = $"{TheBazaar.Data.Run?.Day}|{TheBazaar.Data.Run?.Hour}|{TheBazaar.Data.CurrentState?.CurrentEncounterId}|{string.Join(",", mine)}";
        if (scene != _arrangeScene)
            (_arrangeScene, _arrangeCount) = (scene, 0);
        if (_arrangeCount >= 3)
            return false;
        if (++_arrangeCount == 3)
            _warn("추천 진행: 같은 곳에서 배치를 세 번 맞춤 — 더 맞추지 않고 다음으로");
        return true;
    }

    /// <summary>
    /// 추천 1순위 하나를 한다(N 키와 같음): 전투 뒤 계속 → 리롤 → 나가기 → 1순위 고르기 → (고를 게 없으면) 보관함 열기.
    /// 자동 진행이면 마지막을 "추천대로 배치"로(보관함 오가기까지 한 번에). 무언가 했으면 true.
    /// </summary>
    private bool FollowRecommendation(bool auto)
    {
        if (ContinueAfterCombat() || ContinueEndOfRun())
            return true;
        // 결과 화면의 연출이 끝나길 기다린다(그동안 누르면 횟수만 버린다).
        if (auto && s_continueNotReady)
            return false;
        // 서버 응답 대기 · 화면 연출 중에는 아무 명령도 보내지 않는다.
        if (auto && !CanSend())
            return false;
        // 받침대에 올린 뒤엔 화면이 넘어갈 때까지 아무것도 보내지 않는다: 서버는 이미 다음 화면인데 연출이 6초 걸려,
        // 그 사이 "살 것 없음 → 나가기"를 보냈다가 "Not Allowed to Exit State" 로 거절됐다(12-23).
        if (_overlay is { PedestalSettling: true })
            return false;
        if (MovesInFlight)
            return false;
        // 자동 진행: 팔기 추천(촉매로 시약 바꾸기)이 있으면 그것부터(같은 추천은 한 번만). 전에는 촉매를 쌓아 두기만 했다.
        // 배치보다 먼저: 이 추천은 지금 보드로 계산한 것이라 배치를 바꾼 뒤엔 낡는다(실제로 향로 대신 송곳니가 바뀐 적이 있다).
        if (auto && _overlay is { Selling: false, SellPlanKey.Length: > 0 } && _overlay.SellPlanKey != _autoSold && CanSend())
        {
            _autoSold = _overlay.SellPlanKey;
            _overlay.RequestSell();
            return true;
        }
        // 자동 진행: 고르기 전에 추천 배치부터(같은 추천은 한 번만). 예전엔 고를 것이 늘 먼저라 추천 배치를 두고 옛 배치로 싸웠다.
        if (auto && _overlay is { CanArrange: true, Arranging: false } && ArrangeTurn() is var turnKey && turnKey != _autoArranged && MayArrange())
        {
            _autoArranged = turnKey;
            _overlay.RequestArrange();
            return true;
        }
        // 받침대(내 아이템 하나 올리기)에서 1순위가 보관함에 있으면 보관함을 열어야 올릴 수 있다. 전에는 닫힌 채 기다리다 멈췄고,
        // 열어 줘도 바로 아래에서 도로 닫았다. 여는 것은 받침대마다 많아야 두 번.
        if (auto && TheBazaar.AppState.CurrentState is TheBazaar.PedestalState && _overlay?.BadgeId(1) is { } raise &&
            TheBazaar.Data.Run?.Player?.Stash is { } stashNow && Ordered(stashNow).Any(c => c.InstanceId.Value == raise))
        {
            if (TheBazaar.Data.IsStorageOpen)
                return Time.unscaledTime - _stashOpenedAt > 1f && SelectBest(auto);
            var turn = $"{TheBazaar.Data.Run?.Day}|{TheBazaar.Data.Run?.Hour}";
            if (turn != _pedestalStashTurn)
                (_pedestalStashTurn, _pedestalStashOpens) = (turn, 0);
            if (_pedestalStashOpens < 2 && CanSend())
            {
                _pedestalStashOpens++;
                OpenStashByPlugin();
            }
            return false;
        }
        // 보관함을 연 채 고르면 전투 결과 화면에서 갇힌다(게임이 "계속"도 보관함 닫기도 받지 않는다): 먼저 닫는다.
        if (auto && TheBazaar.Data.IsStorageOpen)
        {
            CloseOpenedStash(always: true);
            return false;
        }
        // 리롤이 추천 1순위면 리롤(사용자 "상점에서 리롤 하는 것도 추천에 포함").
        if (_overlay is { RerollBest.Length: > 0 } && PressReroll())
            return true;
        // 살 만한 게 없으면 나가기(사용자 "돈도 없고 살만한 것도 없으면 나가는 걸 추천").
        // 나가기 단추가 아직 안 눌리는 때면 기다린다(예전엔 그대로 내려가 살 만하지 않은 1순위를 샀다).
        if (_overlay is { ExitBest: true })
            return ExitEncounter();
        if (SelectBest(auto))
            return true;
        if (auto && _overlay is { CanArrange: true, Arranging: false } && MayArrange())
        {
            _overlay.RequestArrange();
            return true;
        }
        // 고를 것이 없고 추천 배치에 "↓ 보관함으로"가 있으면 보관함을 연다(사용자 "보관함으로 있을 때 n 누르면 보관함 열리게").
        if (!auto && _overlay is { WantsStorage: true } && !TheBazaar.Data.IsStorageOpen)
        {
            OpenStashByPlugin();
            return true;
        }
        return false;
    }

    /// <summary>1순위를 고르고, 추천을 따른 것이라고 남긴다(직접 고른 것과 구분).</summary>
    private bool SelectBest(bool auto)
    {
        _takenRank = 1;
        if (!SelectWithRoom(1, auto))
            return false;
        // 1순위를 놓을 자리가 없어 다음 순위를 골랐으면 그것으로, 아무것도 못 골라 나갔으면(0) 남기지 않는다.
        if (_takenRank > 0)
            PickSource.Mark(_overlay?.BadgeId(_takenRank), auto);
        return true;
    }

    private int _takenRank = 1;

    /// <summary>자동 진행에서 이 순위를 놓을 자리가 끝내 없을 때: 놓을 수 있는 다음 순위를 고르고, 그것도 없으면 나간다.</summary>
    private bool NextOrExit(int rank)
    {
        for (var next = rank + 1; next <= 10; next++)
            if (_overlay?.BadgeId(next) is { } id && _overlay.Fallbacks.ContainsKey(id))
            {
                _warn($"추천 진행: {rank}순위를 놓을 자리가 없어 {next}순위 {id}");
                _takenRank = next;
                return SelectWithRoom(next, auto: true);
            }
        _takenRank = 0;
        return ExitEncounter();
    }

    /// <summary>배치 · 팔기가 끝나지 않았거나 서버 응답을 기다리는 중: 이때 고르면 명령이 버려지거나, 덜 옮긴 옛 배치로 전투에 들어간다.</summary>
    private bool MovesInFlight =>
        _arrangeTarget is not null || _sellTarget is not null || _moves.Count > 0 || _roomSelectId is not null || TheBazaar.AppState.IsWaitingForServerResponse;

    private string _pedestalStashTurn = "";
    private int _pedestalStashOpens;

    private string? _roomSelectId;
    private List<string> _roomSell = new();
    private int _roomSelectErrors;

    /// <summary>자리를 내려고 팔아도 되는 것과 그 값: 팔기 추천은 0, 자동 진행이면 보관 가치가 낮은 것도.</summary>
    private Dictionary<string, double> SaleCosts(bool auto)
    {
        var costs = auto ? new Dictionary<string, double>(_overlay!.RoomCosts) : new Dictionary<string, double>();
        foreach (var id in _overlay!.SellOrder)
            costs[id] = 0;
        return costs;
    }

    private static List<string?> SocketIds(BazaarGameShared.Domain.Cards.SocketedContainer c) =>
        c.Sockets.Select(x => x is null ? null : (x as BazaarGameClient.Domain.Models.Cards.ItemCard)?.InstanceId.Value ?? "?").ToList();

    private static Func<int, bool> Unlocked(BazaarGameShared.Domain.Cards.SocketedContainer c)
    {
        var open = c.GetUnlockedSockets();
        return k => open.Length <= k || open[k];
    }

    private float _roomSelectAt, _roomSelectUntil;

    /// <summary>
    /// 선택지 rank 고르기. 받을 아이템인데 보드 · 보관함 어디에도 자리가 없으면, 앱이 정한 "팔아도 되는 것" 중
    /// 팔면 자리가 나는 첫 아이템을 팔고 잠시 뒤에 고른다(사용자 "자리가 없어서 추가가 불가능할 때는 가장 팔아도 되는 걸 팔아서 자리를 마련").
    /// </summary>
    private bool SelectWithRoom(int rank, bool auto = false)
    {
        if (_overlay is null || MovesInFlight)
            return false;
        if (_overlay.OfferedItem(rank) is not { } offered)
        {
            // 골드가 모자란 1순위 스킬: 팔고 배운다(자리는 필요 없다). 5일차에 4.6점 스킬을 1골드 모자라 놓쳤다(12-23).
            if (rank == 1 && _overlay.FundOrder is { Count: > 1 } forSkill && _overlay.BadgeId(1) == forSkill[0] && _overlay.OffersSkill(forSkill[0]) &&
                TheBazaar.Data.Run?.Player is { Stash: not null } me && TheBazaar.AppState.CurrentState is { } here)
            {
                var kept = Ordered(me.Stash).ToDictionary(c => c.InstanceId.Value, c => c);
                var sales = forSkill.Skip(1).ToList();
                if (sales.All(kept.ContainsKey))
                {
                    _warn($"팔아서 배우기: {string.Join(", ", sales)} 팔고 {forSkill[0]} 배우기");
                    here.SellCardCommand(kept[sales[0]]);
                    _roomSell = sales.Skip(1).ToList();
                    _roomSelectId = forSkill[0];
                    _roomSelectErrors = ServerErrorWatch.Count;
                    _roomSelectAt = Time.unscaledTime + 0.5f;
                    _roomSelectUntil = Time.unscaledTime + 4f;
                    return true;
                }
                if (auto)
                    return ExitEncounter();
            }
            return _overlay.SelectByRank(rank);
        }
        var player = TheBazaar.Data.Run?.Player;
        var state = TheBazaar.AppState.CurrentState;
        var board = player?.Hand?.Container as BazaarGameShared.Domain.Cards.SocketedContainer;
        var stash = player?.Stash?.Container as BazaarGameShared.Domain.Cards.SocketedContainer;
        // 골드가 모자란 1순위: 앱이 고른 보관함 물건을 팔고 산다. 판 뒤에도 놓을 자리가 있을 때만.
        if (player is not null && state != null && board is not null && stash is not null && rank == 1 &&
            _overlay.FundOrder is { Count: > 1 } fund && fund[0] == offered.Id)
        {
            var toSell = fund.Skip(1).ToList();
            var inStash = Ordered(player.Stash).ToDictionary(c => c.InstanceId.Value, c => c);
            _roomShiftSize = 0;
            // 골드는 채워도 자리가 안 나면 자리까지 나게 더 판다: 15판 6일차에 1골드 모자란 비밀의 책(5점)을 자리가 없어 두 번 두고 나갔다.
            if (auto && !offered.Fuses && FreeSpot(board, offered.Size) < 0 && toSell.All(inStash.ContainsKey))
            {
                var (cells, open, costsNow) = (SocketIds(stash), Unlocked(stash), SaleCosts(auto));
                if (RoomPlan.WithRoom(cells, open, offered.Size, toSell, costsNow, _overlay.RoomBudget) is { } joined)
                    toSell = joined;
                // 팔 것이 핵심 카드 사이에 흩어져 있으면 팔고 몰아서 낸다: 22판 8일차에 다섯 칸어치를 팔 수 있는데도
                // 이어진 세 칸이 없다며 무스의 지팡이(24.7점)를 두고 나갔다.
                else if (RoomPlan.WithLooseRoom(cells, open, offered.Size, toSell, costsNow, _overlay.RoomBudget) is { } loose)
                {
                    toSell = loose;
                    _roomShiftStash = true;
                    _roomShiftSize = offered.Size;
                    _roomShiftLast = "";
                    _roomShifts = 0;
                }
            }
            if (toSell.All(inStash.ContainsKey) &&
                (_roomShiftSize > 0 || offered.Fuses || FreeSpot(board, offered.Size) >= 0 || RoomPlan.Fits(SocketIds(stash), Unlocked(stash), offered.Size, toSell)))
            {
                _warn($"팔아서 사기: {string.Join(", ", toSell)} 팔고 {offered.Id} 사기");
                state.SellCardCommand(inStash[toSell[0]]);
                _roomSell = toSell.Skip(1).ToList();
                _roomSelectId = offered.Id;
                _roomSelectErrors = ServerErrorWatch.Count;
                _roomSelectAt = Time.unscaledTime + 0.5f;
                _roomSelectUntil = Time.unscaledTime + 4f;
                return true;
            }
            if (auto)
            {
                _warn($"추천 진행: {offered.Id} 팔아서 살 자리가 없음");
                return NextOrExit(rank);
            }
        }
        if (player is null || state == null || board is null || offered.Fuses ||
            FreeSpot(board, offered.Size) >= 0 || (stash is not null && FreeSpot(stash, offered.Size) >= 0))
            return _overlay.SelectByRank(rank);
        var mine = Ordered(player.Hand).Select(c => (Card: c, Box: board))
            .Concat(stash is null ? Enumerable.Empty<(BazaarGameClient.Domain.Models.Cards.ItemCard Card, BazaarGameShared.Domain.Cards.SocketedContainer Box)>()
                : Ordered(player.Stash).Select(c => (Card: c, Box: stash)))
            .ToDictionary(x => x.Card.InstanceId.Value, x => x);
        // 여러 개를 팔아야 할 수도 있다: 한 칸짜리로 꽉 찬 보관함에 두 칸짜리를 받을 때. 보관함 · 보드 중 값이 덜 드는 쪽.
        var costs = SaleCosts(auto);
        var budget = auto ? _overlay.RoomBudget : 0;
        if (auto && rank > 1)
        {
            // 다음 순위는 제 점수까지만 판다. 보드에서 밀려날 것의 값은 1순위를 샀을 때 이야기라 쓰지 않는다.
            budget = _overlay.Fallbacks.TryGetValue(offered.Id, out var worth) ? worth : 0;
            foreach (var id in Ordered(player.Hand).Select(c => c.InstanceId.Value).Where(id => !_overlay.SellOrder.Contains(id)))
                costs.Remove(id);
        }
        var plan = new[] { stash, board }.Where(c => c is not null)
            .Select(c => RoomPlan.Cheapest(SocketIds(c!), Unlocked(c!), offered.Size, costs, budget))
            .Where(x => x is { Sell.Count: > 0 }).OrderBy(x => x!.Value.Cost).ThenBy(x => x!.Value.Sell.Count).FirstOrDefault();
        // 이어진 자리가 안 나면 보드에서 떨어진 것들을 팔고 왼쪽으로 몰아 낸다(열기구 엔진 · 프로펠러를 빼고 세 칸짜리 지팡이).
        // 보관함도 몰아 낸다: 18판 5일차에 아이템 다섯 개뿐인 보관함의 빈칸이 떨어져 있어 물약 증류소(세 칸)를 두고 나갔다.
        _roomShiftSize = 0;
        if (plan is null && auto)
        {
            var inBoard = RoomPlan.CheapestLoose(SocketIds(board), Unlocked(board), offered.Size, costs, budget);
            var inStash = stash is null ? null : RoomPlan.CheapestLoose(SocketIds(stash), Unlocked(stash), offered.Size, costs, budget);
            _roomShiftStash = RoomPlan.PreferStash(inStash, inBoard);
            plan = _roomShiftStash ? inStash : inBoard;
            _roomShiftSize = offered.Size;
            _roomShiftLast = "";
            _roomShifts = 0;
        }
        if (plan is { } room && room.Sell.All(mine.ContainsKey))
        {
            _warn(room.Sell.Count == 0 ? $"자리 마련: {(_roomShiftStash ? "보관함" : "보드")} 빈칸을 몰아 {offered.Id} 받기" : $"자리 마련: {string.Join(", ", room.Sell)} 팔고 {offered.Id} 받기");
            if (room.Sell.Count > 0)
                state.SellCardCommand(mine[room.Sell[0]].Card);
            _roomSell = room.Sell.Skip(1).ToList();
            _roomSelectId = offered.Id;
            _roomSelectErrors = ServerErrorWatch.Count;
            _roomSelectAt = Time.unscaledTime + 0.5f;
            _roomSelectUntil = Time.unscaledTime + 4f;
            return true;
        }
        // 자동 진행: 자리를 못 만들면 눌러도 거절만 되풀이되니 나간다.
        if (auto)
        {
            _warn($"추천 진행: {offered.Id} 받을 자리를 못 만듦");
            return NextOrExit(rank);
        }
        return _overlay.SelectByRank(rank);
    }

    /// <summary>판 뒤 고르기: 팔기가 반영되면(자리가 생기면) 고른다. 4초 안에 안 되면 그만.</summary>
    private void RoomSelectTick()
    {
        if (_roomSelectId is null || _overlay is null || Time.unscaledTime < _roomSelectAt)
            return;
        if (TheBazaar.AppState.IsWaitingForServerResponse)
        {
            // 팔기 응답 전에 고르면 게임이 고르기를 버린다.
            _roomSelectAt = Time.unscaledTime + 0.1f;
            return;
        }
        // 서버가 거절했으면 남은 것을 팔지도 고르지도 않는다.
        if (ServerErrorWatch.Count != _roomSelectErrors)
        {
            _roomSell.Clear();
            _roomSelectId = null;
            return;
        }
        // 더 팔 것이 있으면 하나씩, 앞의 것이 반영된 뒤에.
        if (_roomSell.Count > 0)
        {
            if (!CanSend() && Time.unscaledTime <= _roomSelectUntil)
            {
                _roomSelectAt = Time.unscaledTime + 0.1f;
                return;
            }
            var id = _roomSell[0];
            _roomSell.RemoveAt(0);
            var player = TheBazaar.Data.Run?.Player;
            var card = player is null ? null : Ordered(player.Stash).Concat(Ordered(player.Hand)).FirstOrDefault(c => c.InstanceId.Value == id);
            if (card is null || TheBazaar.AppState.CurrentState is not { } state)
            {
                _roomSell.Clear();
                _roomSelectId = null;
                return;
            }
            state.SellCardCommand(card);
            _roomSelectAt = Time.unscaledTime + 0.5f;
            _roomSelectUntil = Time.unscaledTime + 4f;
            return;
        }
        if (_roomShiftSize > 0 && ShiftForRoom())
            return;
        if (_overlay.SelectCard(_roomSelectId) || Time.unscaledTime > _roomSelectUntil)
            _roomSelectId = null;
        else
            _roomSelectAt = Time.unscaledTime + 0.25f;
    }

    private bool _roomShiftStash;
    private int _roomShiftSize, _roomShifts;
    private string _roomShiftLast = "";

    /// <summary>판 뒤에도 빈칸이 흩어져 있으면 보드(보관함) 아이템을 하나씩 왼쪽으로 당긴다. 아직 옮기는 중(기다릴 것)이면 true.</summary>
    private bool ShiftForRoom()
    {
        if (TheBazaar.Data.Run?.Player is not { } player || TheBazaar.AppState.CurrentState is not { } state ||
            (_roomShiftStash ? player.Stash?.Container : player.Hand?.Container) is not BazaarGameShared.Domain.Cards.SocketedContainer board ||
            FreeSpot(board, _roomShiftSize) >= 0 || Time.unscaledTime > _roomSelectUntil)
            return false;
        _roomSelectAt = Time.unscaledTime + 0.25f;
        if (!CanSend())
            return true;
        var sockets = SocketIds(board);
        var layout = string.Join(",", sockets.Select(x => x ?? "-"));
        // 앞의 이동이 아직 반영되지 않았으면 다시 보내지 않고 기다린다. 많아야 아이템 수만큼.
        if (layout == _roomShiftLast || _roomShifts >= 9)
            return true;
        if (RoomPlan.NextShift(sockets, Unlocked(board)) is not { } next ||
            (_roomShiftStash ? Ordered(player.Stash) : Ordered(player.Hand)).FirstOrDefault(c => c.InstanceId.Value == next.Id) is not { } card)
            return false;
        _roomShiftLast = layout;
        _roomShifts++;
        state.MoveCardCommand(card, Enumerable.Range(next.To, (int)card.Size).Select(k => (BazaarGameShared.Domain.Core.Types.EContainerSocketId)k).ToList(),
            _roomShiftStash ? BazaarGameShared.Domain.Core.Types.EInventorySection.Stash : BazaarGameShared.Domain.Core.Types.EInventorySection.Hand);
        _roomSelectUntil = Time.unscaledTime + 4f;
        return true;
    }

    private float _autoNextAt, _autoActedAt;
    private bool _autoInRun;
    private string _autoArranged = "", _autoSold = "";

    /// <summary>
    /// 추천 배치 + 지금 보드. 추천만 견주던 때, 촉매로 바꾸느라 흐트러진 보드의 추천이 앞서 맞춘 배치와 같아서 건너뛰고
    /// 알루델 대신 묘비석을 올린 채 싸웠다(12-25 50판 4일차 몬스터전). 되풀이는 <see cref="MayArrange"/> 가 막는다.
    /// </summary>
    private string ArrangeTurn() => $"{_overlay?.ArrangeOrderKey}<{(TheBazaar.Data.Run?.Player?.Hand is { } hand ? string.Join("|", Ordered(hand).Select(c => c.InstanceId.Value)) : "")}";
    private float _sellPendingUntil = -1f;
    private float _busyUntil = -1f;
    private string _emptyExit = "";
    private int _continueTries, _sameTries;
    private int _serverErrors;

    /// <summary>서버 거절을 알아차릴 수 있는지. 못 하면 자동 진행은 하지 않는다.</summary>
    public bool WatchesServer { get; set; }
    private DateTime _autoOverlayAt;

    /// <summary>
    /// 추천대로 설정한 횟수(기본 3)만큼 진행(사용자 "k 누르면 3번 동안 니가 추천한 대로 진행"): 한 번 하고, 앱이 바뀐 상태로 추천을 새로 쓸 때까지
    /// (오버레이 파일이 바뀌고 계산 중이 아닐 때) 기다렸다 다음 번. 15초 동안 할 게 없거나 추천이 안 바뀌면 멈춘다.
    /// </summary>
    private void AutoTick()
    {
        if (_overlay is null)
            return;
        PickSource.AutoOn = _overlay.AutoSteps > 0;
        // 오버레이 "추천 1번" 버튼 = N 키.
        if (_overlay.TakeRecommendRequest() && _overlay.AutoSteps == 0)
        {
            FollowRecommendation(auto: false);
            return;
        }
#if AUTOPLAY
        if (_overlay.TakeAutoRequest())
        {
            if (_overlay.AutoSteps > 0)
            {
                _warn($"추천 진행: 진행 단추 · K 키로 멈춤({_overlay.AutoTotal - _overlay.AutoSteps}/{_overlay.AutoTotal}번째)");
                _overlay.AutoSteps = 0;
                return;
            }
            _overlay.AutoSteps = _overlay.AutoTotal = _overlay.AutoStepCount;
            _autoInRun = TheBazaar.Data.HasActiveRun;
            _autoNextAt = Time.unscaledTime;
            _autoActedAt = Time.unscaledTime;
            _autoOverlayAt = default;
        }
        if (_overlay.TakeAutoFileRequest() is int asked)
        {
            _overlay.AutoSteps = _overlay.AutoTotal = asked;
            _autoInRun = TheBazaar.Data.HasActiveRun;
            _autoNextAt = _autoActedAt = Time.unscaledTime;
            _autoOverlayAt = default;
        }
        // 런이 끝나 메인 메뉴면 새 런을 시작하지 않고 멈춘다.
        if (_overlay.AutoSteps > 0 && _autoInRun && PlayButton != null && !TheBazaar.Data.HasActiveRun)
            _overlay.AutoSteps = 0;
        if (_overlay.AutoSteps <= 0)
        {
            _serverErrors = ServerErrorWatch.Count;
            return;
        }
        // 서버가 한 번이라도 거절했으면 바로 멈춘다(되풀이하면 이상 접속으로 보일 수 있다).
        if (!WatchesServer || ServerErrorWatch.Count != _serverErrors)
        {
            _warn(WatchesServer ? "추천 진행: 서버가 명령을 거절해 멈춤" : "추천 진행: 서버 거절을 감지할 수 없어 멈춤");
            _serverErrors = ServerErrorWatch.Count;
            _overlay.AutoSteps = 0;
            return;
        }
        // 고를 것이 있는 화면으로 넘어갔으면 "이 빈 상점은 나갔다"를 지운다. 전에는 런이 바뀌어도 남아, 33판 1일차 1시에 다 사고 나온 상인을
        // 36판 1일차 1시에 또 만나자 이미 나간 곳으로 보고 15초 뒤 멈췄다.
        if (_emptyExit.Length > 0 && TheBazaar.Data.CurrentState?.SelectionSet is { Count: > 0 })
            _emptyExit = "";
        if (Time.unscaledTime < _autoNextAt)
            return;
        // 전투(재생) 중에는 기다리기만 한다(끝나면 "계속"이 다음 번).
        if (TheBazaar.Data.IsInCombat)
            _autoActedAt = Time.unscaledTime;
        if (Time.unscaledTime - _autoActedAt > 15f)
        {
            _warn("추천 진행: 15초 동안 진행할 게 없어 멈춤");
            _warn(StuckReport());
            _overlay.AutoSteps = 0;
            return;
        }
        // 배치 · 팔기 중이거나 앱이 계산 중이면, 또는 지난 행동 뒤 추천이 아직 안 바뀌었으면 기다린다.
        // 전투 뒤 "계속"은 추천이 새로 나오지 않는 화면이라 추천을 기다리지 않고(누름이 안 먹었으면 다시) 누르고,
        // 그 밖에도 6초 동안 추천이 안 바뀌면 누름이 안 먹은 것으로 보고 다시 한다.
        var sinceAct = Time.unscaledTime - _autoActedAt;
        var sameOverlay = _autoOverlayAt != default && _overlay.OverlayTime == _autoOverlayAt;
        var retryContinue = sameOverlay && sinceAct > 3f && !TheBazaar.Data.IsInCombat;
        if (retryContinue && _continueTries >= 2 && ContinueAfterCombat(press: false))
        {
            // 눌러도 화면이 안 바뀌면 끝없이 누르지 않고 멈춰서 알린다.
            // 처음 누름까지 많아야 3번(사용자 "시도는 최대 3번만 해라 저쪽 서버에서 이상감지 할수도 있어").
            _warn("추천 진행: \"계속\"을 세 번 눌러도 넘어가지 않아 멈춤");
            _continueTries = 0;
            _overlay.AutoSteps = 0;
            return;
        }
        if (retryContinue && _continueTries < 2 && (ContinueAfterCombat() || ContinueEndOfRun()))
        {
            _continueTries++;
            _autoActedAt = Time.unscaledTime;
            _autoNextAt = Time.unscaledTime + 1.5f;
            return;
        }
        // 앱이 계산 중이면 15초 멈춤을 세지 않는다(많아야 150초: 무거운 솥 덱은 75초를 넘겨 멈췄다, 12-26): 승급 · 전투 고르기 계산이 15초를 넘겨 두 번 멈췄다(12-23).
        if (!_overlay.Busy)
            _busyUntil = -1f;
        else
        {
            if (_busyUntil < 0)
                _busyUntil = Time.unscaledTime + 150f;
            if (Time.unscaledTime < _busyUntil)
                _autoActedAt = Time.unscaledTime;
        }
        if (_overlay.Arranging || _overlay.Selling || _overlay.Busy || (sameOverlay && sinceAct < 6f))
        {
            _autoNextAt = Time.unscaledTime + 0.25f;
            return;
        }
        if (!sameOverlay)
            _continueTries = 0;
        // 상점 물건을 다 사서 비면 추천이 나오지 않는다: 8초 동안 그대로면 나간다(그 상점에서 한 번만). 전에는 멈춰 버렸다(12-23 1일차).
        if (sinceAct > 8f && !TheBazaar.Data.IsInCombat && TheBazaar.AppState.CurrentState is not TheBazaar.PedestalState &&
            TheBazaar.Data.CurrentState?.SelectionSet is { Count: 0 } && CanSend() && !MovesInFlight)
        {
            var here = $"{TheBazaar.Data.Run?.Day}|{TheBazaar.Data.Run?.Hour}|{TheBazaar.Data.CurrentState?.CurrentEncounterId}";
            if (here != _emptyExit && ExitEncounter())
            {
                _emptyExit = here;
                _warn("추천 진행: 상점이 비어 나가기");
                _overlay.AutoSteps--;
                _autoActedAt = Time.unscaledTime;
                _autoNextAt = Time.unscaledTime + 1.5f;
                return;
            }
        }
        // 촉매 추천이 계산되는 동안은 잠깐(많아야 8초) 기다린다.
        if (_overlay.SellPending)
        {
            if (_sellPendingUntil < 0)
                _sellPendingUntil = Time.unscaledTime + 8f;
            if (Time.unscaledTime < _sellPendingUntil)
            {
                _autoActedAt = Time.unscaledTime;
                _autoNextAt = Time.unscaledTime + 0.25f;
                return;
            }
        }
        else
            _sellPendingUntil = -1f;
        // 같은 추천을 세 번 해도 화면이 그대로면(게임이 거절) 되풀이하지 않고 멈춰서 알린다.
        if (!sameOverlay)
            _sameTries = 0;
        else if (_sameTries >= 3)
        {
            _warn("추천 진행: 같은 추천이 세 번 안 먹혀 멈춤");
            _sameTries = 0;
            _overlay.AutoSteps = 0;
            return;
        }
        if (FollowRecommendation(auto: true))
        {
            _sameTries++;
            if (--_overlay.AutoSteps == 0)
                _warn($"추천 진행: {_overlay.AutoTotal}번을 다 해서 멈춤");
            _autoActedAt = Time.unscaledTime;
            _autoOverlayAt = _overlay.OverlayTime;
            // 게임 애니메이션 · 상태 전송이 끝나고 앱이 다시 계산할 틈.
            _autoNextAt = Time.unscaledTime + 1.2f;
        }
        else
            _autoNextAt = Time.unscaledTime + 1f;
#endif
    }

#if AUTOPLAY
    /// <summary>무엇을 기다리다 멈췄는지. 24판 3일차에 받침대에서 명령을 하나도 보내지 않고 멈췄는데 이유가 남아 있지 않았다.</summary>
    private string StuckReport()
    {
        try
        {
            var board = global::BoardManager.Instance;
            return $"멈춘 상태: 화면 {TheBazaar.AppState.CurrentState?.GetType().Name}, 서버 응답 대기 {TheBazaar.AppState.IsWaitingForServerResponse}, " +
                   $"조작 가능 {(board != null ? board.AllowInteraction.ToString() : "보드 없음")}, 보관함 열림 {TheBazaar.Data.IsStorageOpen}, " +
                   $"배치 중 {_arrangeTarget is not null}/{_overlay?.Arranging}, 팔기 중 {_sellTarget is not null}/{_overlay?.Selling}, 옮기기 {_moves.Count}, 자리 마련 {_roomSelectId ?? "-"}, " +
                   $"계산 중 {_overlay?.Busy}, 받침대 대기 {_overlay?.PedestalSettling}, 계속 대기 {s_continueNotReady}, 1순위 {_overlay?.BadgeId(1) ?? "-"}, " +
                   $"나가기 1순위 {_overlay?.ExitBest}, 리롤 1순위 {_overlay?.RerollBest}";
        }
        catch (Exception e)
        {
            return "멈춘 상태: 읽지 못함 " + e.GetType().Name;
        }
    }
#endif

    private static bool PressReroll()
    {
        var reroll = UnityEngine.Object.FindObjectOfType<TheBazaar.RerollButton>();
        if (reroll == null || !reroll.isActiveAndEnabled)
            return false;
        s_buttonAction.Invoke(reroll, null);
        return true;
    }

    private static bool _autoResumeDone;
    private float? _autoResumeAt;

    /// <summary>버튼 글자(TextMeshPro 는 플러그인이 참조하지 않아 text 속성을 이름으로 읽는다).</summary>
    private static string? ButtonText(Button button)
    {
        foreach (var c in button.GetComponentsInChildren<Component>(true))
        {
            if (c == null || !c.GetType().Name.Contains("Text"))
                continue;
            if (c.GetType().GetProperty("text")?.GetValue(c) is string s && s.Trim().Length > 0)
                return s.Trim();
        }
        return null;
    }

#if AUTOPLAY
    private readonly RunLoop _runs = new();
    private string _runsShown = "";

    /// <summary>한 판에 자동 진행이 누르는 횟수의 한도(한 판은 대개 250~400번).</summary>
    private const int RunSteps = 1000;

    /// <summary>앱의 "시작" 버튼(run-request.txt)으로 받은 판 수만큼 이어서. 상태는 run-status.txt 로 앱에 알린다.</summary>
    private void RunsTick(Component? mainMenu)
    {
        if (_overlay is null)
            return;
        var active = TheBazaar.Data.HasActiveRun;
        if (_overlay.TakeRunsRequest() is int runs)
        {
            _warn(runs > 0 ? $"판 이어 하기: {runs}판 시작" : "판 이어 하기: 앱에서 멈춤");
            if (runs == 0)
                _overlay.StopAuto();
            _runs.Request(runs, Time.unscaledTime, ServerErrorWatch.Count);
        }
        var before = _runs.Active;
        var act = _runs.Tick(Time.unscaledTime, PlayButton != null, active, active && TheBazaar.Data.CurrentState is not null, _overlay.AutoSteps > 0,
            TheBazaar.Data.SelectedPlayMode == BazaarGameShared.Domain.Core.Types.EPlayMode.Tournament, ServerErrorWatch.Count);
        if (act == RunLoop.Act.PressPlay && mainMenu != null)
        {
            _warn($"판 이어 하기: {_runs.Done + 1}/{_runs.Total}판 시작 누름({TheBazaar.Data.SelectedPlayMode})");
            PressPlay(mainMenu);
        }
        else if (act == RunLoop.Act.BeginAuto)
        {
            _overlay.AutoSteps = _overlay.AutoTotal = RunSteps;
            _autoInRun = true;
            _autoNextAt = _autoActedAt = Time.unscaledTime;
            _autoOverlayAt = default;
        }
        if (before && !_runs.Active)
            _warn("판 이어 하기: " + _runs.Note);
        _overlay.RunsText = _runs.Active ? Lang.F($"{Math.Min(_runs.Done + 1, _runs.Total)}/{_runs.Total}판") : "";
        var shown = $"{(_runs.Active ? 1 : 0)}\t{_runs.Done}\t{_runs.Total}\t{_runs.Note}";
        if (shown != _runsShown && _overlay.WriteRunsStatus(shown))
            _runsShown = shown;
    }
#endif

    private void PressPlay(Component view)
    {
        if (_playField!.GetValue(view) is not Button button || !button.gameObject.activeInHierarchy || !button.IsInteractable())
            return;
        button.onClick.Invoke();
    }

    private static readonly Dictionary<string, string[]> s_defaultKeys = new()
    {
        ["recommend"] = new[] { "N" },
        ["choice1"] = new[] { "Q" }, ["choice2"] = new[] { "W" }, ["choice3"] = new[] { "E" }, ["choice4"] = new[] { "R" }, ["choice5"] = new[] { "T" },
        ["choice6"] = new[] { "Y" }, ["choice7"] = new[] { "U" }, ["choice8"] = new[] { "I" }, ["choice9"] = new[] { "O" }, ["choice10"] = new[] { "P" },
        ["reroll"] = new[] { "F" }, ["exit"] = new[] { "D" }, ["storage"] = new[] { "A" }, ["arrange"] = new[] { "M" }, ["sell"] = new[] { "V" }, ["combo"] = new[] { "C" }, ["combo1"] = new[] { "Z" }, ["combo2"] = new[] { "X" }, ["auto"] = new[] { "K" }, ["autostop"] = new[] { "S" }, ["resume"] = new[] { "Q", "D" }, ["quit"] = new string[0], ["concede"] = new string[0],
    };
    private readonly Dictionary<string, Key> _keyCache = new();

    /// <summary>앱 설정의 주 · 보조 키(없으면 기본 키) 중 하나가 이번 프레임에 눌렸는지.</summary>
    private bool Pressed(Keyboard keyboard, string action)
    {
        var bindings = _overlay?.KeyBindings;
        var names = bindings is not null && bindings.TryGetValue(action, out var k) ? k : s_defaultKeys.TryGetValue(action, out var d) ? d : Array.Empty<string>();
        foreach (var name in names)
        {
            if (string.IsNullOrEmpty(name))
                continue;
            if (!_keyCache.TryGetValue(name, out var key))
            {
                key = Enum.TryParse<Key>(name, out var parsed) ? parsed : Key.None;
                _keyCache[name] = key;
            }
            if (key != Key.None && keyboard[key].wasPressedThisFrame)
                return true;
        }
        return false;
    }

    /// <summary>눌린 숫자 키가 다른 동작(선택지 · 리롤 …)에 지정돼 있으면 자리 배치로 쓰지 않는다.</summary>
    private bool BoundElsewhere(Keyboard keyboard) =>
        s_defaultKeys.Keys.Where(a => a != "resume").Any(a => Pressed(keyboard, a));

    private List<string>? _arrangeTarget;
    private float _arrangeNextAt, _arrangeDeadline;
    private string? _arrangeLast;
    private int _arrangeMoves;

    /// <summary>
    /// 추천 순서(InstanceId, 왼쪽부터)대로 보드를 한 칸씩 맞춘다: 왼쪽부터 처음 틀린 자리 i 에, 거기 와야 할 아이템(늘 i 보다 오른쪽)을
    /// 끼워 넣는다(게임의 같은 줄 이동은 끼워 넣기 — 사이 아이템이 한 칸씩 밀림). 한 번 옮기면 게임에 반영될 때까지 기다렸다가 다음 것.
    /// 아이템이 바뀌었거나, 사이에 빈칸이 있거나, 2초 안에 반영되지 않으면 멈춘다.
    /// </summary>
    private bool _arrangeOpenedStash;
    private float _stashOpenedAt = -10f, _closeStashAt = -1f;
    private int _closeStashTries;
    private float _closeStashUntil;

    /// <summary>도우미가 보관함을 연다(N "보관함으로" · 팔기 · 배치). 배치가 끝나면 이렇게 연 보관함은 닫는다.</summary>
    private void OpenStashByPlugin()
    {
        if (TheBazaar.Data.IsStorageOpen)
            return;
        global::BoardManager.Instance?.TryToggleStorage();
        _arrangeOpenedStash = true;
        _stashOpenedAt = Time.unscaledTime;
    }

    /// <summary>보관함을 닫는다: 배치가 끝났으면(always) 누가 열었든, 중간에 멈췄으면 배치하려고 연 것만
    /// (사용자 "배치 끝나고 인벤토리 열려 있으면 닫아야지").
    /// 마지막 이동 직후엔 게임이 토글을 무시할 때가 있어(사용자 "추천 배치 끝나고 인벤토리 열었으면 닫아야지"),
    /// 조금 뒤에 닫고, 아직 열려 있으면 몇 번 더 시도한다.</summary>
    private void CloseOpenedStash(bool always = false)
    {
        if (!_arrangeOpenedStash && !(always && TheBazaar.Data.IsStorageOpen))
            return;
        _arrangeOpenedStash = false;
        _closeStashAt = Time.unscaledTime + 0.4f;
        _closeStashTries = 0;
        _closeStashUntil = Time.unscaledTime + SendWaitSeconds;
    }

    private void CloseStashTick()
    {
        // 사용자가 직접 닫았으면 "도우미가 연 것" 표시를 지운다(열자마자 한동안은 게임 값이 늦게 바뀌니 기다린다).
        if (_arrangeOpenedStash && _arrangeTarget is null && Time.unscaledTime - _stashOpenedAt > 1.5f && !TheBazaar.Data.IsStorageOpen)
            _arrangeOpenedStash = false;
        if (_closeStashAt < 0 || Time.unscaledTime < _closeStashAt)
            return;
        if (!TheBazaar.Data.IsStorageOpen || _closeStashTries >= 3)
        {
            _closeStashAt = -1f;
            return;
        }
        // 마지막 이동의 응답 · 보관함 움직임이 끝나기 전에 누르면 무시되니 기다린다(너무 오래면 그만).
        if (!CanSend())
        {
            _closeStashAt = Time.unscaledTime > _closeStashUntil ? -1f : Time.unscaledTime + 0.1f;
            return;
        }
        global::BoardManager.Instance?.TryToggleStorage();
        _closeStashTries++;
        _closeStashAt = Time.unscaledTime + 0.8f;
    }

    /// <summary>
    /// 지금 카드를 옮기거나 팔아도 되는지. 게임(Cmd.ExecuteAndProcess)은 앞 명령의 서버 응답을 기다리는 동안 온 명령을 말없이 버리는데
    /// 화면은 이미 옮겨진 것으로 바꿔 놓는다 → 화면과 서버 보드가 어긋나 "No suitable space found" 가 뜨고, 전투는 서버의 옛 배치로 치른다.
    /// 그래서 사람이 끌어 놓을 때와 같은 조건(응답 대기 · 보관함 움직임 · 연출 중이 아님)일 때만 보낸다.
    /// </summary>
    private static bool CanSend() =>
        !TheBazaar.AppState.IsWaitingForServerResponse && global::BoardManager.Instance is { } board && board != null && board.AllowInteraction;

    /// <summary>응답을 이만큼 기다려도 보낼 수 없으면(오류 창 · 전투 시작 · 연결 끊김) 그만둔다.</summary>
    private const float SendWaitSeconds = 8f;

    private readonly Queue<Action> _moves = new();
    private float _movesNextAt, _movesGiveUpAt;

    /// <summary>숫자 키 자리 바꾸기처럼 여러 번 옮기는 것: 한 번에 하나씩, 앞의 것이 서버에 반영된 뒤 보낸다.</summary>
    private void Enqueue(params Action[] moves)
    {
        foreach (var move in moves)
            _moves.Enqueue(move);
        _movesGiveUpAt = Time.unscaledTime + SendWaitSeconds;
    }

    private void QueueTick()
    {
        if (_moves.Count == 0 || Time.unscaledTime < _movesNextAt)
            return;
        if (!CanSend())
        {
            if (Time.unscaledTime > _movesGiveUpAt)
            {
                _moves.Clear();
                _warn("자리 바꾸기: 게임이 응답하지 않아 멈춤");
            }
            return;
        }
        var next = _moves.Dequeue();
        _movesNextAt = Time.unscaledTime + 0.15f;
        _movesGiveUpAt = Time.unscaledTime + SendWaitSeconds;
        try
        {
            next();
        }
        catch
        {
            _moves.Clear(); // 앞의 것이 실패하면 뒤의 것은 자리가 맞지 않는다.
            throw;
        }
    }

    private float _arrangeBlockedAt = -1f, _sellBlockedAt = -1f;

    private int _arrangeSold;

    private void ArrangeTick()
    {
        CloseStashTick();
        if (_overlay?.TakeArrangeRequest() is { } request)
        {
            _arrangeTarget = request;
            _arrangeMoves = 0;
            _arrangeSold = 0;
            _arrangeLast = null;
            _arrangeNextAt = 0;
            _arrangeBlockedAt = -1f;
            _closeStashAt = -1f;
            // 보관함과 주고받을 게 있으면(보드에서 빠지거나 보관함에서 올라올 아이템) 닫혀 있을 때 열고, 끝나면 다시 닫는다
            // (사용자 "보관함 안 열려 있으면 열어서 배치 후 보관함 닫아, 열 필요 없으면 그냥").
            var board = TheBazaar.Data.Run?.Player?.Hand is { } h ? Ordered(h).Select(c => c.InstanceId.Value).ToList() : new List<string>();
            var needsStash = request.Any(id => !board.Contains(id)) || board.Any(id => !request.Contains(id));
            if (needsStash && !TheBazaar.Data.IsStorageOpen)
            {
                OpenStashByPlugin();
                _arrangeNextAt = Time.unscaledTime + 0.6f;
            }
        }
        if (_overlay is not null)
            _overlay.Arranging = _arrangeTarget is not null;
        if (_arrangeTarget is null || Time.unscaledTime < _arrangeNextAt)
            return;
        void Stop(string why)
        {
            _warn("추천대로 배치: " + why);
            _arrangeTarget = null;
            if (_overlay is not null)
                _overlay.Arranging = false;
            CloseOpenedStash();
        }
        if (_moves.Count > 0 || !CanSend())
        {
            if (_arrangeBlockedAt < 0)
                _arrangeBlockedAt = Time.unscaledTime;
            else if (Time.unscaledTime - _arrangeBlockedAt > SendWaitSeconds)
                Stop("게임이 응답하지 않아 멈춤");
            return;
        }
        if (_arrangeBlockedAt >= 0)
        {
            // 응답이 막 왔다: 받은 보드가 화면에 반영될 틈을 주고, 반영 제한 시간도 이제부터 센다.
            _arrangeBlockedAt = -1f;
            _arrangeNextAt = Time.unscaledTime + 0.1f;
            _arrangeDeadline = Time.unscaledTime + 2f;
            return;
        }
        var player = TheBazaar.Data.Run?.Player;
        var hand = player?.Hand;
        var state = TheBazaar.AppState.CurrentState;
        if (hand?.Container is not BazaarGameShared.Domain.Cards.SocketedContainer container || state == null)
        {
            Stop("보드를 찾지 못함");
            return;
        }
        var items = Ordered(hand);
        var stashItems = Ordered(player!.Stash);
        var ids = items.Select(c => c.InstanceId.Value).ToList();
        var signature = string.Join(",", ids) + "|" + string.Join(",", stashItems.Select(c => c.InstanceId.Value + "@" + (int)c.LeftSocketId!.Value)) +
                        "|" + string.Join(",", items.Select(c => (int)c.LeftSocketId!.Value));
        if (signature == _arrangeLast)
        {
            if (Time.unscaledTime > _arrangeDeadline)
                Stop("옮긴 것이 게임에 반영되지 않아 멈춤");
            return;
        }
        if (_arrangeMoves >= 30)
        {
            Stop("너무 많이 옮겨 멈춤");
            return;
        }
        void Moved()
        {
            _arrangeLast = signature;
            _arrangeDeadline = Time.unscaledTime + 2f;
            _arrangeNextAt = Time.unscaledTime + 0.15f;
            _arrangeMoves++;
        }
        static List<BazaarGameShared.Domain.Core.Types.EContainerSocketId> Sockets(int left, int size) =>
            Enumerable.Range(left, size).Select(k => (BazaarGameShared.Domain.Core.Types.EContainerSocketId)k).ToList();
        // 열린 칸에서 size 만큼 비어 있는 첫 자리(왼쪽부터). 없으면 -1.
        static int FreeRun(BazaarGameShared.Domain.Cards.SocketedContainer c, int size)
        {
            var open = c.GetUnlockedSockets();
            for (var left = 0; left + size <= c.Sockets.Length; left++)
            {
                var ok = true;
                for (var k = left; k < left + size && ok; k++)
                    ok = (open.Length <= k || open[k]) && c.Sockets[k] == null;
                if (ok)
                    return left;
            }
            return -1;
        }
        // 열린 첫 빈칸보다 오른쪽에 있는 첫 아이템을 그 빈칸으로 당긴다. 당길 게 없으면(이미 다 몰려 있음) null.
        (BazaarGameClient.Domain.Models.Cards.ItemCard Card, int To)? Compact(BazaarGameShared.Domain.Cards.SocketedContainer c)
        {
            var open = c.GetUnlockedSockets();
            bool Free(int k) => k < c.Sockets.Length && (open.Length <= k || open[k]) && c.Sockets[k] == null;
            for (var f = 0; f < c.Sockets.Length; f++)
            {
                if (!Free(f))
                    continue;
                var next = items.FirstOrDefault(x => (int)x.LeftSocketId!.Value > f);
                if (next is null)
                    return null;
                // 빈칸 f 부터 아이템 크기만큼(자기 자리와 겹치는 건 괜찮음) 비어 있어야 옮길 수 있다.
                var left = (int)next.LeftSocketId!.Value;
                var ok = true;
                for (var k = f; k < f + (int)next.Size && ok; k++)
                    ok = Free(k) || (k >= left && k < left + (int)next.Size);
                return ok ? (next, f) : null;
            }
            return null;
        }
        // 1) 추천 보드에 없는 보드 아이템 → 보관함.
        if (items.FirstOrDefault(c => !_arrangeTarget.Contains(c.InstanceId.Value)) is { } outgoing)
        {
            if (player.Stash?.Container is not BazaarGameShared.Domain.Cards.SocketedContainer stash || FreeRun(stash, (int)outgoing.Size) is var free && free < 0)
            {
                // 팔지 않고 맞바꿔서 되는 순서가 있으면 그 첫 걸음만 보내고, 반영되면 다시 본다(두 칸짜리 하나 ↔ 한 칸짜리 둘도).
                if (player.Stash?.Container is BazaarGameShared.Domain.Cards.SocketedContainer packed &&
                    SwapPlan.Find(SocketIds(container), Unlocked(container), SocketIds(packed), Unlocked(packed), _arrangeTarget) is { Count: > 0 } swaps &&
                    items.Concat(stashItems).FirstOrDefault(c => c.InstanceId.Value == swaps[0].Id) is { } first)
                {
                    state.MoveCardCommand(first, Sockets(swaps[0].Left, (int)first.Size), swaps[0].ToBoard
                        ? BazaarGameShared.Domain.Core.Types.EInventorySection.Hand : BazaarGameShared.Domain.Core.Types.EInventorySection.Stash);
                    Moved();
                    return;
                }
                // 보관함이 꽉 찼으면 올라올 같은 크기 아이템을 그 자리에 놓아 맞바꾼다(게임이 한 번에 바꿈, 사용자 "칸이 같은 거 하나랑 자리를 바꾸면 되는데").
                var swapIn = stashItems.FirstOrDefault(c => !ids.Contains(c.InstanceId.Value) && _arrangeTarget.Contains(c.InstanceId.Value) && c.Size == outgoing.Size);
                if (swapIn is null)
                {
                    // 자동 진행: 보관 가치가 가장 낮은 자리를 비운다(한 번 배치에 세 개까지, 하나씩). 추천 배치에 들어가는 것은 팔지 않는다.
                    var room = _overlay is { AutoSteps: > 0 } && player.Stash?.Container is BazaarGameShared.Domain.Cards.SocketedContainer full
                        ? RoomPlan.Cheapest(SocketIds(full), Unlocked(full), (int)outgoing.Size,
                            SaleCosts(auto: true).Where(x => !_arrangeTarget.Contains(x.Key)).ToDictionary(x => x.Key, x => x.Value),
                            _overlay.RoomBudget, RoomPlan.MaxSales - _arrangeSold)
                        : null;
                    // 보관함에서 비울 것이 없거나 더 아까우면, 어차피 보드에서 빠질 이 아이템을 판다.
                    // 빠질 것이 여럿이면 모두 팔아도 될 때만: 하나만 팔고 막히면 보드만 약해진다.
                    var leaving = items.Where(c => !_arrangeTarget.Contains(c.InstanceId.Value)).ToList();
                    if (_overlay is { AutoSteps: > 0 } && _arrangeSold + leaving.Count <= RoomPlan.MaxSales &&
                        leaving.All(c => _overlay.RoomCosts.TryGetValue("leave:" + c.InstanceId.Value, out var each) && each <= _overlay.RoomBudget) &&
                        RoomPlan.SellLeaving(_overlay.RoomCosts.TryGetValue("leave:" + outgoing.InstanceId.Value, out var leave) ? leave : null,
                            room?.Cost, _overlay.RoomBudget))
                    {
                        _arrangeSold++;
                        state.SellCardCommand(outgoing);
                        _warn($"추천대로 배치: 둘 자리가 없어 빠질 {outgoing.InstanceId.Value} 을 팜");
                        Moved();
                        return;
                    }
                    if (room is { Sell.Count: > 0 } chosen &&
                        stashItems.FirstOrDefault(c => c.InstanceId.Value == chosen.Sell[0]) is { } victim)
                    {
                        _arrangeSold++;
                        state.SellCardCommand(victim);
                        _warn($"추천대로 배치: {victim.InstanceId.Value} 팔아 보관함 자리 마련");
                        Moved();
                        return;
                    }
                    Stop("보관함에 빈자리가 없고 맞바꿀 같은 크기 아이템도 없어 멈춤");
                    return;
                }
                state.MoveCardCommand(swapIn, Sockets((int)outgoing.LeftSocketId!.Value, (int)swapIn.Size), BazaarGameShared.Domain.Core.Types.EInventorySection.Hand);
                Moved();
                return;
            }
            state.MoveCardCommand(outgoing, Sockets(free, (int)outgoing.Size), BazaarGameShared.Domain.Core.Types.EInventorySection.Stash);
            Moved();
            return;
        }
        // 2) 보관함에서 올 아이템 → 보드의 빈자리(순서는 3 · 4 에서 맞춘다).
        var stashIds = stashItems.Select(c => c.InstanceId.Value).ToList();
        if (_arrangeTarget.FirstOrDefault(id => !ids.Contains(id) && stashIds.Contains(id)) is { } upId)
        {
            var incoming = stashItems[stashIds.IndexOf(upId)];
            var spot = FreeRun(container, (int)incoming.Size);
            if (spot < 0)
            {
                // 빈칸이 흩어져 있으면(시작 보드처럼 가운데만 열려 작은 아이템이 사이에 있음) 아이템을 왼쪽으로 밀어 빈칸을 오른쪽에 모은다
                // (사용자 "아이템을 한쪽으로 몰면 빈 공간이 나오는데 넣을 수 있잖아"). 한 번에 하나씩, 반영되면 다시 본다.
                if (Compact(container) is { } push)
                {
                    state.MoveCardCommand(push.Card, Sockets(push.To, (int)push.Card.Size), BazaarGameShared.Domain.Core.Types.EInventorySection.Hand);
                    Moved();
                    return;
                }
                Stop("보드에 빈자리가 없어 멈춤");
                return;
            }
            state.MoveCardCommand(incoming, Sockets(spot, (int)incoming.Size), BazaarGameShared.Domain.Core.Types.EInventorySection.Hand);
            Moved();
            return;
        }
        var target = _arrangeTarget.Where(ids.Contains).ToList();
        if (target.Count != ids.Count || target.Count != _arrangeTarget.Count)
        {
            Stop("보드 아이템이 추천과 달라 멈춤");
            return;
        }
        // 3) 빈칸 메우기: 아이템 사이 빈칸이 있으면 그 오른쪽 첫 아이템을 빈칸 쪽으로 당긴다(끼워 넣기는 빈칸이 있으면 밀리는 방향이 달라짐).
        for (var k = 0; k + 1 < items.Count; k++)
        {
            var end = (int)items[k].LeftSocketId!.Value + (int)items[k].Size;
            var next = items[k + 1];
            if ((int)next.LeftSocketId!.Value > end)
            {
                state.MoveCardCommand(next, Sockets(end, (int)next.Size), BazaarGameShared.Domain.Core.Types.EInventorySection.Hand);
                Moved();
                return;
            }
        }
        var at = -1;
        for (var k = 0; k < ids.Count; k++)
        {
            if (ids[k] != target[k])
            {
                at = k;
                break;
            }
        }
        if (at < 0)
        {
            _arrangeTarget = null; // 다 맞췄다.
            if (_overlay is not null)
                _overlay.Arranging = false;
            CloseOpenedStash(always: true);
            return;
        }
        var mover = items[ids.IndexOf(target[at])];
        var place = items[at];
        int left = (int)place.LeftSocketId!.Value, moverRight = (int)mover.LeftSocketId!.Value + (int)mover.Size - 1;
        for (var k = left; k <= moverRight; k++)
        {
            if (container.Sockets[k] == null)
            {
                Stop("사이에 빈칸이 있어 멈춤 — 빈칸을 없앤 뒤 다시 눌러 주세요");
                return;
            }
        }
        var to = Enumerable.Range(left, (int)mover.Size).Select(k => (BazaarGameShared.Domain.Core.Types.EContainerSocketId)k).ToList();
        state.MoveCardCommand(mover, to, BazaarGameShared.Domain.Core.Types.EInventorySection.Hand);
        Moved();
    }

    private List<string>? _sellTarget; // [팔 카드, 맨 왼쪽에 둘 카드]
    private float _sellNextAt, _sellDeadline;
    private string? _sellLast;
    private int _sellSteps;
    private bool _sellRetried;

    /// <summary>
    /// "팔기 추천" 실행(사용자 "누르면 팔기 추천처럼 인벤토리 열어서 팔기 진행"): 보관함을 열고, 대상이 보드 맨 왼쪽이 아니면 맨 왼쪽에 끼워 넣는다
    /// (보관함에서 올릴 때 보드에 자리가 없으면 맨 오른쪽 아이템 하나를 보관함으로). 대상이 맨 왼쪽이면 팔 카드를 판다.
    /// 한 단계씩, 게임에 반영된 것을 보고 다음 단계로. 2초 안에 반영되지 않으면 멈춘다.
    /// </summary>
    private string? _sellSettled;
    private float _sellSettledAt;

    private void SellTick()
    {
        if (_overlay?.TakeSellRequest() is { } request)
        {
            _sellTarget = request;
            _sellSteps = 0;
            _sellRetried = false;
            _sellLast = null;
            _sellSettled = null;
            _sellNextAt = 0;
            _sellBlockedAt = -1f;
        }
        if (_overlay is not null)
            _overlay.Selling = _sellTarget is not null;
        if (_sellTarget is null || Time.unscaledTime < _sellNextAt)
            return;
        void Stop(string why)
        {
            _warn("팔기 추천 실행: " + why);
            _sellTarget = null;
            CloseOpenedStash();
            if (_overlay is not null)
                _overlay.Selling = false;
        }
        if (_moves.Count > 0 || !CanSend())
        {
            if (_sellBlockedAt < 0)
                _sellBlockedAt = Time.unscaledTime;
            else if (Time.unscaledTime - _sellBlockedAt > SendWaitSeconds)
                Stop("게임이 응답하지 않아 멈춤");
            return;
        }
        if (_sellBlockedAt >= 0)
        {
            _sellBlockedAt = -1f;
            _sellNextAt = Time.unscaledTime + 0.1f;
            _sellDeadline = Time.unscaledTime + 2f;
            return;
        }
        var player = TheBazaar.Data.Run?.Player;
        var state = TheBazaar.AppState.CurrentState;
        if (player?.Hand?.Container is not BazaarGameShared.Domain.Cards.SocketedContainer board || state == null)
        {
            Stop("보드를 찾지 못함");
            return;
        }
        var items = Ordered(player.Hand);
        var stashItems = Ordered(player.Stash);
        var all = items.Concat(stashItems).ToList();
        var signature = string.Join(",", items.Select(c => c.InstanceId.Value + "@" + (int)c.LeftSocketId!.Value)) + "|" +
                        string.Join(",", stashItems.Select(c => c.InstanceId.Value)) + "|" + TheBazaar.Data.IsStorageOpen;
        if (signature == _sellLast)
        {
            if (Time.unscaledTime > _sellDeadline)
            {
                // 게임이 보관함 여닫기 · 옮기기를 가끔 무시한다. 자동 진행은 같은 팔기를 다시 부르지 않아 전리품이 남았다: 한 번만 더 해 본다.
                if (_sellRetried)
                    Stop("게임에 반영되지 않아 멈춤");
                else
                {
                    _sellRetried = true;
                    _sellLast = null;
                    _warn("팔기 추천 실행: 게임에 반영되지 않아 한 번 더 시도(보관함 " + (TheBazaar.Data.IsStorageOpen ? "열림" : "닫힘") + ")");
                }
            }
            return;
        }
        if (_sellSteps >= 8)
        {
            Stop("너무 많이 옮겨 멈춤");
            return;
        }
        void Step()
        {
            _sellLast = signature;
            _sellDeadline = Time.unscaledTime + 2f;
            _sellNextAt = Time.unscaledTime + 0.2f;
            _sellSteps++;
        }
        var seller = all.FirstOrDefault(c => c.InstanceId.Value == _sellTarget[0]);
        var target = all.FirstOrDefault(c => c.InstanceId.Value == _sellTarget[1]);
        if (seller is null)
        {
            Stop("팔 아이템이 없음(이미 팔았나 봄)");
            return;
        }
        if (target is null)
        {
            Stop("맨 왼쪽에 둘 아이템을 찾지 못함");
            return;
        }
        // 1) 보관함 열기(사용자가 보며 확인할 수 있게, 보관함 아이템을 옮길 때도 필요).
        if (!TheBazaar.Data.IsStorageOpen)
        {
            OpenStashByPlugin();
            Step();
            return;
        }
        var size = (int)target.Size;
        var toLeft = Enumerable.Range(0, size).Select(k => (BazaarGameShared.Domain.Core.Types.EContainerSocketId)k).ToList();
        var hand = BazaarGameShared.Domain.Core.Types.EInventorySection.Hand;
        // 2) 대상이 보관함에 있으면 보드 맨 왼쪽으로. 자리가 모자라면 맨 오른쪽 보드 아이템(팔 카드 · 대상 말고)을 보관함으로.
        if (!items.Contains(target))
        {
            var used = items.Sum(c => (int)c.Size);
            var open = board.GetUnlockedSockets().Count(x => x);
            if (used + size > open)
            {
                // 보드가 꽉 찼으면 같은 크기 보드 아이템과 맞바꾼다(맨 왼쪽부터 — 맨 왼쪽이 같은 크기면 한 번에 끝).
                // 팔 아이템은 되도록 빼지 않는다(보관함에서도 팔 수는 있다).
                var same = items.FirstOrDefault(c => c.Size == target.Size && c != seller) ?? items.FirstOrDefault(c => c.Size == target.Size);
                if (same is not null)
                {
                    state.MoveCardCommand(target, Enumerable.Range((int)same.LeftSocketId!.Value, size).Select(k => (BazaarGameShared.Domain.Core.Types.EContainerSocketId)k).ToList(), hand);
                    Step();
                    return;
                }
                var drop = items.LastOrDefault(c => c != seller);
                var stash = player.Stash?.Container as BazaarGameShared.Domain.Cards.SocketedContainer;
                var spot = drop is null || stash is null ? -1 : FreeSpot(stash, (int)drop.Size);
                if (drop is null || spot < 0)
                {
                    Stop("보드에 자리가 없고 보관함도 꽉 차 멈춤");
                    return;
                }
                state.MoveCardCommand(drop, Enumerable.Range(spot, (int)drop.Size).Select(k => (BazaarGameShared.Domain.Core.Types.EContainerSocketId)k).ToList(),
                    BazaarGameShared.Domain.Core.Types.EInventorySection.Stash);
                Step();
                return;
            }
            state.MoveCardCommand(target, toLeft, hand);
            Step();
            return;
        }
        // 3) 보드에 있지만 맨 왼쪽이 아니면 맨 왼쪽으로 끼워 넣기.
        if (items[0] != target)
        {
            state.MoveCardCommand(target, toLeft, hand);
            Step();
            return;
        }
        // 4) 팔기. 화면은 서버가 받아들이기 전에 먼저 바뀌어 보인다: 맨 왼쪽에 있는 것이 1.2초 그대로일 때만 판다(되돌릴 수 없으니까).
        if (_sellSettled != signature)
        {
            _sellSettled = signature;
            _sellSettledAt = Time.unscaledTime;
        }
        if (Time.unscaledTime - _sellSettledAt < 1.2f)
        {
            _sellLast = null;
            _sellNextAt = Time.unscaledTime + 0.1f;
            return;
        }
        state.SellCardCommand(seller);
        _warn($"팔기 추천 실행: {_sellTarget[0]} 팔아 맨 왼쪽 {items[0].InstanceId.Value} 바꾸기 보냄");
        _sellTarget = null;
        CloseOpenedStash();
        if (_overlay is not null)
            _overlay.Selling = false;
    }

    private static int FreeSpot(BazaarGameShared.Domain.Cards.SocketedContainer c, int size)
    {
        var open = c.GetUnlockedSockets();
        for (var left = 0; left + size <= c.Sockets.Length; left++)
        {
            var ok = true;
            for (var k = left; k < left + size && ok; k++)
                ok = (open.Length <= k || open[k]) && c.Sockets[k] == null;
            if (ok)
                return left;
        }
        return -1;
    }

    private int? _pending;
    private float _pendingAt;
    private bool _pendingStash;

    /// <summary>카드가 정말 그 줄에 있는지: 이동이 꼬이면 보드로 간 카드가 보관함 목록에도 남을 때가 있다(카드의 Section 이 맞는 쪽).</summary>
    private static bool InSection(BazaarGameShared.Domain.Players.IPlayerInventory inventory, BazaarGameClient.Domain.Models.Cards.ItemCard card) =>
        card.Section is not { } section || TheBazaar.Data.Run?.Player is not { } player ||
        ReferenceEquals(inventory, section == BazaarGameShared.Domain.Core.Types.EInventorySection.Hand ? player.Hand : player.Stash);

    private static List<BazaarGameClient.Domain.Models.Cards.ItemCard> Ordered(BazaarGameShared.Domain.Players.IPlayerInventory? inventory) =>
        inventory?.GetItems().OfType<BazaarGameClient.Domain.Models.Cards.ItemCard>()
            .Where(c => c.LeftSocketId.HasValue && InSection(inventory, c)).OrderBy(c => (int)c.LeftSocketId!.Value).ToList()
        ?? new List<BazaarGameClient.Domain.Models.Cards.ItemCard>();

    /// <summary>
    /// 보관함 아이템(왼쪽부터 stashIndex번)을 보드 아이템(boardIndex번) 자리로 내리고 그 보드 아이템은 보관함으로 올린다
    /// (사용자 "보관함 4 → 보드 5 교체"). 보드가 꽉 차 있으면 게임의 맞바꾸기(SwapItemsOnToBoard)가 한 번에 한다.
    /// 빈칸이 있으면 게임은 끼워 넣기라: 보드 아이템을 먼저 보관함으로 올리고, 비운 칸에 보관함 아이템을 내린다.
    /// </summary>
    private void StashToBoard(int stashIndex, int boardIndex)
    {
        var player = TheBazaar.Data.Run?.Player;
        var state = TheBazaar.AppState.CurrentState;
        if (player?.Hand?.Container is not BazaarGameShared.Domain.Cards.SocketedContainer board || state == null)
            return;
        var stashItems = Ordered(player.Stash);
        var boardItems = Ordered(player.Hand);
        if (stashIndex > stashItems.Count || boardIndex > boardItems.Count)
            return;
        var incoming = stashItems[stashIndex - 1];
        var outgoing = boardItems[boardIndex - 1];
        int size = (int)incoming.Size, left = (int)outgoing.LeftSocketId!.Value;
        // 들어갈 칸: 나갈 아이템 왼쪽 칸부터 들어올 크기만큼. 열린 칸 끝을 넘으면 왼쪽으로 당긴다.
        var unlocked = board.GetUnlockedSockets();
        var lastOpen = Array.LastIndexOf(unlocked, true);
        if (lastOpen < 0)
            lastOpen = board.Sockets.Length - 1;
        if (left + size - 1 > lastOpen)
            left = Math.Max(0, lastOpen - size + 1);
        var target = Enumerable.Range(left, size).Select(i => (BazaarGameShared.Domain.Core.Types.EContainerSocketId)i).ToList();
        var hand = BazaarGameShared.Domain.Core.Types.EInventorySection.Hand;
        if (!board.HasSpaceFor(incoming))
        {
            Enqueue(() => state.MoveCardCommand(incoming, target, hand));
            return;
        }
        var stashSockets = Enumerable.Range((int)incoming.LeftSocketId!.Value, (int)outgoing.Size)
            .Select(i => (BazaarGameShared.Domain.Core.Types.EContainerSocketId)i).ToList();
        Enqueue(
            () => state.MoveCardCommand(outgoing, stashSockets, BazaarGameShared.Domain.Core.Types.EInventorySection.Stash),
            () => TheBazaar.AppState.CurrentState?.MoveCardCommand(incoming, target, hand));
    }

    private static int? PressedDigit(Keyboard k)
    {
        var keys = new[]
        {
            (k.digit1Key, k.numpad1Key), (k.digit2Key, k.numpad2Key), (k.digit3Key, k.numpad3Key), (k.digit4Key, k.numpad4Key), (k.digit5Key, k.numpad5Key),
            (k.digit6Key, k.numpad6Key), (k.digit7Key, k.numpad7Key), (k.digit8Key, k.numpad8Key), (k.digit9Key, k.numpad9Key), (k.digit0Key, k.numpad0Key),
        };
        for (var i = 0; i < keys.Length; i++)
            if (keys[i].Item1.wasPressedThisFrame || keys[i].Item2.wasPressedThisFrame)
                return i + 1; // 0 = 10번째
        return null;
    }

    /// <summary>
    /// 보드 아이템(왼쪽부터 1번) 두 개의 자리를 바꾼다(사용자 "5 1 순서대로 누르면 두개가 자리를 바꾸게").
    /// 게임의 같은 줄 이동은 끼워 넣기(사이 아이템이 밀림)라 두 번 옮긴다: 오른쪽 것 B 를 왼쪽 것 A 자리로(→ B, A, 사이…),
    /// 그다음 A 를 B 가 있던 오른쪽 끝으로(→ B, 사이…, A). 사이에 빈칸이 있으면 밀리는 방향이 달라져 하지 않는다.
    /// </summary>
    private void SwapBoard(int first, int second)
    {
        var hand = TheBazaar.Data.Run?.Player?.Hand;
        if (hand?.Container is not BazaarGameShared.Domain.Cards.SocketedContainer container)
            return;
        var items = Ordered(hand);
        if (first > items.Count || second > items.Count)
            return;
        var a = items[Math.Min(first, second) - 1];
        var b = items[Math.Max(first, second) - 1];
        int aLeft = (int)a.LeftSocketId!.Value, bLeft = (int)b.LeftSocketId!.Value;
        int aSize = (int)a.Size, bSize = (int)b.Size;
        var bRight = bLeft + bSize - 1;
        for (var i = aLeft; i <= bRight; i++)
        {
            if (container.Sockets[i] == null)
            {
                _warn("board swap: 사이에 빈칸이 있어 자리 바꾸기를 하지 않음");
                return;
            }
        }
        var state = TheBazaar.AppState.CurrentState;
        if (state == null)
            return;
        var toA = Enumerable.Range(aLeft, bSize).Select(i => (BazaarGameShared.Domain.Core.Types.EContainerSocketId)i).ToList();
        Enqueue(() => state.MoveCardCommand(b, toA, BazaarGameShared.Domain.Core.Types.EInventorySection.Hand));
        // 사이 아이템이 없으면(붙어 있던 둘) 이미 B, A.
        if (bLeft == aLeft + aSize)
            return;
        var toEnd = Enumerable.Range(bRight - aSize + 1, aSize).Select(i => (BazaarGameShared.Domain.Core.Types.EContainerSocketId)i).ToList();
        Enqueue(() => TheBazaar.AppState.CurrentState?.MoveCardCommand(a, toEnd, BazaarGameShared.Domain.Core.Types.EInventorySection.Hand));
    }

    private static readonly MethodInfo s_exitCanInteract = typeof(TheBazaar.ExitButton)
        .GetMethod("CanInteract", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public)!;
    private static readonly MethodInfo s_exitAction = typeof(TheBazaar.ExitButton)
        .GetMethod("ButtonAction", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public)!;

    /// <summary>전투가 끝난 뒤 "계속" 버튼이 보이면 누른다(사용자 "q 누르면 전투 끝나고 계속 누르게").</summary>
    private static readonly MethodInfo? s_endOfRunContinue = typeof(TheBazaar.UI.EndOfRun.EndOfRunScreenController)
        .GetMethod("OnContinueClick", BindingFlags.Instance | BindingFlags.NonPublic);
    private static readonly FieldInfo? s_endOfRunButton = typeof(TheBazaar.UI.EndOfRun.EndOfRunScreenController)
        .GetField("continueButton", BindingFlags.Instance | BindingFlags.NonPublic);

    /// <summary>런이 끝난 화면(승리 · 패배 요약 · 보상)의 "계속"(사용자 "끝나고도 n 누르면 계속 눌러지게"). 게임의 버튼 처리를 그대로 부른다.</summary>
    private static bool ContinueEndOfRun()
    {
        if (s_endOfRunContinue is null)
            return false;
        foreach (var screen in UnityEngine.Object.FindObjectsOfType<TheBazaar.UI.EndOfRun.EndOfRunScreenController>())
        {
            if (!screen.isActiveAndEnabled)
                continue;
            if (s_endOfRunButton?.GetValue(screen) is Component button && (button == null || !button.gameObject.activeInHierarchy))
                continue;
            s_endOfRunContinue.Invoke(screen, null);
            return true;
        }
        return false;
    }

    private static readonly MethodInfo? s_setStorage = typeof(global::BoardManager)
        .GetMethod("SetStorageOpenFromSystemAsync", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);

    private static readonly PropertyInfo? s_continueAllowed = typeof(TheBazaar.BoardRecapReplayButtonsController)
        .GetProperty("AllowInteraction", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
    private static bool s_continueNotReady;

    private static bool ContinueAfterCombat(bool press = true)
    {
        s_continueNotReady = false;
        TheBazaar.BoardRecapReplayButtonsController? owner = null;
        // 같은 컨트롤러가 여럿일 수 있어(보드마다) 계속 버튼이 보이는 것을 찾는다.
        Button? button = null;
        foreach (var recap in UnityEngine.Object.FindObjectsOfType<TheBazaar.BoardRecapReplayButtonsController>())
        {
            if (recap.isActiveAndEnabled && recap.ShownContinue is { } shown)
            {
                button = shown;
                owner = recap;
                break;
            }
        }
        if (button == null)
            return false;
        if (!press)
            return true;
        // 보관함이 열려 있으면 게임이 "계속"을 무시하고, 이 화면에서는 보관함 단추도 안 먹는다: 게임이 스스로 닫을 때 쓰는 함수로 닫고 다음에 누른다.
        if (TheBazaar.Data.IsStorageOpen && global::BoardManager.Instance is { } boards && boards != null && s_setStorage is not null)
        {
            s_setStorage.Invoke(boards, new object[] { false });
            return true;
        }
        if (s_continueAllowed?.GetValue(owner) is false)
        {
            s_continueNotReady = true;
            return false;
        }
        button.onClick.Invoke();
        return true;
    }

    /// <summary>상점 · 조우의 나가기 버튼을 누른다(사용자 "상점에서 q 누르면 인카운터 나가기"). 누를 수 없는 상태면 아무것도 안 한다.</summary>
    private static bool ExitEncounter()
    {
        var exit = UnityEngine.Object.FindObjectOfType<TheBazaar.ExitButton>();
        if (exit == null || !exit.isActiveAndEnabled)
            return false;
        if (s_exitCanInteract.Invoke(exit, null) is not true)
            return false;
        s_exitAction.Invoke(exit, null);
        return true;
    }

    private static bool Typing()
    {
        var selected = UnityEngine.EventSystems.EventSystem.current?.currentSelectedGameObject;
        return selected != null && selected.GetComponent("TMP_InputField") != null;
    }

    private bool Resolve()
    {
        if (_resolved)
            return _viewType is not null && _playField is not null;
        _resolved = true;
        foreach (var asm in AppDomain.CurrentDomain.GetAssemblies())
        {
            _viewType = asm.GetType("TheBazaar.UI.MainMenu.MainMenuBaseView", throwOnError: false);
            if (_viewType is not null)
                break;
        }
        _playField = _viewType?.GetField("_playButton", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
        if (_viewType is null || _playField is null)
            _warn("menu hotkey: MainMenuBaseView._playButton not found");
        return _viewType is not null && _playField is not null;
    }
}
