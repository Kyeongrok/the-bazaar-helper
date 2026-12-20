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
            if (mainMenu is not null)
            {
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
                if (ContinueAfterCombat())
                    return;
                // 리롤이 추천 1순위면 리롤(사용자 "상점에서 리롤 하는 것도 추천에 포함").
                if (_overlay is { RerollBest.Length: > 0 } && PressReroll())
                    return;
                // 살 만한 게 없으면 나가기(사용자 "돈도 없고 살만한 것도 없으면 나가는 걸 추천").
                if (_overlay is { ExitBest: true } && ExitEncounter())
                    return;
                _overlay?.SelectByRank(1);
                return;
            }
            for (var i = 0; i < 10; i++)
            {
                if (Pressed(keyboard, $"choice{i + 1}"))
                {
                    _overlay?.SelectByRank(i + 1);
                    return;
                }
            }
            // F: 상점 리롤 버튼(골드 부족 · 남은 횟수 · 전투 중 확인은 게임이 한다).
            if (Pressed(keyboard, "reroll"))
            {
                PressReroll();
                return;
            }
            // A: 보관함 열기 · 닫기(게임의 보관함 버튼과 같은 경로, 게임이 상호작용을 막는 중이면 무시).
            if (Pressed(keyboard, "storage"))
            {
                global::BoardManager.Instance?.TryToggleStorage();
                return;
            }
            // D: 전투 뒤 "계속", 아니면 나가기(상점 · 조우). 나갈 수 없는 선택이면 게임이 막는다.
            if (Pressed(keyboard, "exit") && !ContinueAfterCombat())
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

    private static bool PressReroll()
    {
        var reroll = UnityEngine.Object.FindObjectOfType<TheBazaar.RerollButton>();
        if (reroll == null || !reroll.isActiveAndEnabled)
            return false;
        s_buttonAction.Invoke(reroll, null);
        return true;
    }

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
        ["reroll"] = new[] { "F" }, ["exit"] = new[] { "D" }, ["storage"] = new[] { "A" }, ["resume"] = new[] { "Q", "D" },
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

    private int? _pending;
    private float _pendingAt;
    private bool _pendingStash;

    private static List<BazaarGameClient.Domain.Models.Cards.ItemCard> Ordered(BazaarGameShared.Domain.Players.IPlayerInventory? inventory) =>
        inventory?.GetItems().OfType<BazaarGameClient.Domain.Models.Cards.ItemCard>()
            .Where(c => c.LeftSocketId.HasValue).OrderBy(c => (int)c.LeftSocketId!.Value).ToList()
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
            state.MoveCardCommand(incoming, target, hand);
            return;
        }
        var stashSockets = Enumerable.Range((int)incoming.LeftSocketId!.Value, (int)outgoing.Size)
            .Select(i => (BazaarGameShared.Domain.Core.Types.EContainerSocketId)i).ToList();
        state.MoveCardCommand(outgoing, stashSockets, BazaarGameShared.Domain.Core.Types.EInventorySection.Stash);
        state.MoveCardCommand(incoming, target, hand);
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
        state.MoveCardCommand(b, toA, BazaarGameShared.Domain.Core.Types.EInventorySection.Hand);
        // 사이 아이템이 없으면(붙어 있던 둘) 이미 B, A.
        if (bLeft == aLeft + aSize)
            return;
        var toEnd = Enumerable.Range(bRight - aSize + 1, aSize).Select(i => (BazaarGameShared.Domain.Core.Types.EContainerSocketId)i).ToList();
        state.MoveCardCommand(a, toEnd, BazaarGameShared.Domain.Core.Types.EInventorySection.Hand);
    }

    private static readonly MethodInfo s_exitCanInteract = typeof(TheBazaar.ExitButton)
        .GetMethod("CanInteract", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public)!;
    private static readonly MethodInfo s_exitAction = typeof(TheBazaar.ExitButton)
        .GetMethod("ButtonAction", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public)!;

    /// <summary>전투가 끝난 뒤 "계속" 버튼이 보이면 누른다(사용자 "q 누르면 전투 끝나고 계속 누르게").</summary>
    private static bool ContinueAfterCombat()
    {
        // 같은 컨트롤러가 여럿일 수 있어(보드마다) 계속 버튼이 보이는 것을 찾는다.
        Button? button = null;
        foreach (var recap in UnityEngine.Object.FindObjectsOfType<TheBazaar.BoardRecapReplayButtonsController>())
        {
            if (recap.isActiveAndEnabled && recap.ShownContinue is { } shown)
            {
                button = shown;
                break;
            }
        }
        if (button == null)
            return false;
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
