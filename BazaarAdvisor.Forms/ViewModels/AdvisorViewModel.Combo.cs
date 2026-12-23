using System.IO;
using System.Windows.Threading;
using BazaarAdvisor.Main.Models;
using BazaarAdvisor.Main.Services;

namespace BazaarAdvisor.Forms.ViewModels;

/// <summary>오버레이 "조합 계산" 버튼: 플러그인이 combo-request.txt 를 만들면 가진 아이템의 조합 전체를 훑고, 찾은 것을 추천 배치로 띄운다.</summary>
public partial class AdvisorViewModel
{
    private static readonly string ComboRequestPath = Path.Combine(GamePaths.AdvisorData, "combo-request.txt");

    private DispatcherTimer? _comboTimer;
    private bool _comboPending, _comboRunning;
    private string _comboStatus = "", _comboText = "", _comboFor = "";

    /// <summary>찾은 조합들(최대 2)과 고른 것(없으면 −1). 가진 아이템이 그대로인 동안 붙들어 두고, 고른 조합을 평소 추천이 덮어쓰지 않는다.</summary>
    private IReadOnlyList<ComboChoice> _comboChoices = Array.Empty<ComboChoice>();
    private int _comboPicked = -1;
    private string _comboItems = "";
    private PlacementPlan? _comboNormal;

    private void StartComboWatch()
    {
        _comboTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(0.3) };
        _comboTimer.Tick += async (_, _) => await ComboTick();
        _comboTimer.Start();
    }

    private async Task ComboTick()
    {
        try
        {
            if (File.Exists(ComboRequestPath))
            {
                // 앱이 꺼져 있을 때 눌러 둔 오래된 요청은 버린다.
                var fresh = DateTime.UtcNow - File.GetLastWriteTimeUtc(ComboRequestPath) < TimeSpan.FromSeconds(15);
                var request = File.ReadAllText(ComboRequestPath).Trim();
                File.Delete(ComboRequestPath);
                if (request.StartsWith("pick ", StringComparison.Ordinal))
                {
                    if (fresh && int.TryParse(request.AsSpan(5), out var number))
                        PickCombo(number - 1);
                }
                else if (fresh && !_comboRunning && !_comboPending)
                {
                    _comboPending = true;
                    ClearCombo();
                    SetCombo("run", "");
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return; // 플러그인이 쓰는 중: 다음 번에.
        }
        // 평소 추천 계산이 도는 중이면 끝난 뒤에(CPU 를 나눠 쓰면 둘 다 늦다).
        if (!_comboPending || _comboRunning || _busyCount > 0 || _busyWaiting)
            return;
        _comboPending = false;
        await RunCombo();
    }

    private async Task RunCombo()
    {
        if (Snapshot is not { InRun: true } snapshot || snapshot.InCombat)
        {
            SetCombo("none", "전투 중이거나 런 밖이라 계산할 수 없음");
            return;
        }
        string items = ComboItems(snapshot), from = ComboOrder(snapshot);
        _comboRunning = true;
        _busyCount++;
        ComboResult? result = null;
        string error = "";
        try
        {
            UpdateBusy();
            result = await Task.Run(() => _engine.FindStrongest(snapshot, _presenter.Name));
        }
        catch (Exception ex)
        {
            error = "계산 오류: " + ex.Message;
        }
        finally
        {
            _comboRunning = false;
            _busyCount--;
            UpdateBusy();
        }
        if (result is null)
        {
            SetCombo("none", error);
            return;
        }
        if (Snapshot is not { } current || ComboItems(current) != items || ComboOrder(current) != from)
        {
            SetCombo("none", "계산하는 동안 보드가 바뀜 — 다시 눌러 주세요");
            return;
        }
        _comboChoices = result.Choices;
        _comboItems = items;
        _comboPicked = -1;
        SetCombo(result.Choices.Count == 0 ? "none" : "found", result.Message);
        // 처음엔 가장 센 추천 1 을 골라 둔다. 오버레이에서 2 를 누르면 바뀌고, 고른 것을 다시 누르면 평소 추천으로.
        // 덜 이기는 조합(⚠)뿐이면 고르지 않은 채 둔다.
        if (result.Choices.Count > 0 && !result.Choices[0].Risky)
            PickCombo(0);
    }

    /// <summary>추천 1 · 2 중 하나를 고른다(고른 것을 다시 누르면 푼다). 배치 추천 · "추천대로 배치"가 그 조합을 따른다.</summary>
    private void PickCombo(int index)
    {
        if (index < 0 || index >= _comboChoices.Count || Snapshot is not { } snapshot || snapshot.InCombat || ComboItems(snapshot) != _comboItems)
            return;
        _comboPicked = index == _comboPicked ? -1 : index;
        _sellOrder = _sellOrder.Where(id => !ComboUses(id)).ToList();
        if (_comboPicked >= 0)
            ApplyPlacement(ComboPlan(snapshot, _comboChoices[_comboPicked].Plan));
        else if (_comboNormal is { } normal)
            ApplyPlacement(normal);
        RewriteOverlay();
    }

    private void ClearCombo()
    {
        _comboChoices = Array.Empty<ComboChoice>();
        _comboPicked = -1;
        _comboStatus = _comboText = "";
    }

    /// <summary>오버레이 한 칸: 설명 줄들을 | 로 잇는다.</summary>
    private static string ComboCell(ComboChoice choice) => string.Join("|", choice.Lines.Select(l => l.Replace('|', ' ').Replace('\t', ' ').Replace('\n', ' ')));

    private void SetCombo(string status, string text)
    {
        _comboStatus = status;
        _comboText = text;
        _comboFor = Snapshot is { } s ? ComboItems(s) + "|" + ComboOrder(s) : "";
        RewriteOverlay();
    }

    /// <summary>고른 조합에 들어가는 카드인지(팔 것으로 권하지 않게).</summary>
    private bool ComboUses(string? id) => id is not null && _comboPicked >= 0 && _comboChoices[_comboPicked].Plan.Board.Any(b => b.Card.Id == id);

    /// <summary>새 상태가 왔을 때 보일 배치: 고른 조합이 아직 유효하면 그것, 아니면 평소 추천.</summary>
    private PlacementPlan ComboPlacement(GameSnapshot snapshot, PlacementPlan normal)
    {
        _comboNormal = normal;
        var items = ComboItems(snapshot);
        if (_comboChoices.Count > 0)
        {
            // 아이템을 사거나 팔면 더는 맞지 않는다. 옮기기만 한 것은(배치하는 중간 · 1 을 놓고 2 를 보는 것) 그대로 둔다.
            if (items != _comboItems)
                ClearCombo();
            else
                return _comboPicked >= 0 ? ComboPlan(snapshot, _comboChoices[_comboPicked].Plan) : normal;
        }
        else if (!_comboRunning && !_comboPending && _comboText.Length > 0 && _comboFor != items + "|" + ComboOrder(snapshot))
            _comboStatus = _comboText = "";
        return normal;
    }

    /// <summary>찾은 조합을 지금 보드 기준으로 다시 쓴다: 어느 것이 보관함에 있고 어느 것을 옮겨야 하는지는 옮길 때마다 달라진다.</summary>
    private static PlacementPlan ComboPlan(GameSnapshot snapshot, PlacementPlan plan)
    {
        var offset = snapshot.EffectiveSockets.Min();
        var stash = snapshot.Stash.Where(c => c.Id is not null).Select(c => c.Id!).ToHashSet();
        var now = snapshot.Board.Where(c => c.IsItem).ToDictionary(c => c.Id ?? c.DisplayName, c => c.Socket - offset);
        var board = plan.Board.Select(b =>
        {
            var inStash = b.Card.Id is { } id && stash.Contains(id);
            return new PlacedCard
            {
                Card = b.Card, Socket = b.Socket, Width = b.Width, FromStash = inStash,
                Moved = inStash || now.GetValueOrDefault(b.Card.Id ?? b.Card.DisplayName) != b.Socket,
            };
        }).ToList();
        var used = plan.Board.Select(b => b.Card.Id ?? b.Card.DisplayName).ToHashSet();
        var down = snapshot.Board.Where(c => c.IsItem && !used.Contains(c.Id ?? c.DisplayName)).ToList();
        var done = down.Count == 0 && string.Join(",", board.OrderBy(b => b.Socket).Select(b => b.Card.Id)) == ComboOrder(snapshot);
        if (done)
            board = board.Select(b => new PlacedCard { Card = b.Card, Socket = b.Socket, Width = b.Width }).ToList();
        var up = board.Where(b => b.FromStash).Select(b => b.Card).ToList();
        return new PlacementPlan
        {
            Slots = plan.Slots,
            Current = done ? plan.Planned : plan.Current,
            Planned = plan.Planned,
            Board = board,
            FromStash = up,
            ToStash = down,
            Reasons = up.Select(c => (c, "조합 계산에서 찾음")).Concat(down.Select(c => (c, "고른 조합에 안 들어감"))).ToDictionary(x => x.c, x => x.Item2),
            Notes = done ? new[] { "조합 계산에서 고른 배치를 쓰는 중(아이템이 바뀌면 다시 추천)" } : plan.Notes,
            Unchanged = done,
        };
    }

    /// <summary>가진 아이템 · 등급 · 인챈트 · 스킬 · 칸 수: 하나라도 바뀌면 찾은 조합이 더는 맞지 않는다.</summary>
    private static string ComboItems(GameSnapshot s) =>
        ItemsSignature(s) + "|" + string.Join(",", s.Skills.Select(c => $"{c.TemplateId}/{c.Tier}").OrderBy(x => x)) + "|" + s.BoardSlots;

    private static string ComboOrder(GameSnapshot s) =>
        string.Join(",", s.Board.Where(c => c.IsItem).OrderBy(c => c.Socket ?? 99).Select(c => c.Id));
}
