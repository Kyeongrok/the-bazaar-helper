using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using BazaarAdvisor.Main.Models;
using BazaarAdvisor.Main.Services;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace BazaarAdvisor.Forms.ViewModels;

/// <summary>
/// "추천" 화면. 플러그인이 내보낸 상태가 바뀔 때마다 추천 엔진을 다시 돌려 화면을 갱신한다.
/// </summary>
public partial class AdvisorViewModel : ObservableObject
{
    private readonly IGameStateWatcher _watcher;
    private readonly IBuildCatalogService _catalogs;
    private readonly RecommendationEngine _engine;
    private readonly CardPresenter _presenter;
    private readonly ICardDatabase _cards;

    public AdvisorViewModel(
        IGameStateWatcher watcher,
        IBuildCatalogService catalogs,
        RecommendationEngine engine,
        CardPresenter presenter,
        IImageStore images,
        ICardDatabase cards,
        BattleLog battles)
    {
        _cards = cards;
        _battles = battles;
        _watcher = watcher;
        _catalogs = catalogs;
        _engine = engine;
        _presenter = presenter;
        _watcher.SnapshotChanged += snapshot =>
        {
            _battles.Observe(snapshot);
            Application.Current?.Dispatcher.InvokeAsync(() => Apply(snapshot));
        };
        _battles.Recorded += _ =>
        {
            Application.Current?.Dispatcher.InvokeAsync(LoadBattles);
            StartTuning();
        };
        LoadBattles();
        // 지난번에 기록으로 맞춘 시뮬 배율을 쓰고, 켤 때 한 번 다시 맞춘다.
        SimTuner.LoadSaved();
        StartTuning();

        // 플러그인이 새 카드 그림을 저장하면 같은 상태로 다시 그려 그림을 채운다.
        images.ImagesChanged += () => Application.Current?.Dispatcher.InvokeAsync(Refresh);
    }

    private int _tuning;

    /// <summary>
    /// 전투 기록이 늘 때마다 시뮬 배율을 기록에 다시 맞춘다(뒤에서, 낮은 우선순위로 — 게임을 방해하지 않게).
    /// 맞춘 값이 바뀌면 지금 화면을 다시 계산한다.
    /// </summary>
    private void StartTuning()
    {
        if (Interlocked.Exchange(ref _tuning, 1) == 1)
            return;
        var thread = new Thread(() =>
        {
            try
            {
                var before = SimTuning.Snapshot();
                var result = new SimTuner(_cards).Tune();
                if (result?.Values is { } v && v != before)
                    Application.Current?.Dispatcher.InvokeAsync(Refresh);
            }
            catch (Exception)
            {
                // 맞춤이 실패해도 추천은 기존 배율로 계속.
            }
            finally
            {
                Interlocked.Exchange(ref _tuning, 0);
            }
        })
        { IsBackground = true, Priority = ThreadPriority.Lowest, Name = "SimTuner" };
        thread.Start();
    }

    /// <summary>마지막으로 받은 상태. 상태가 바뀌었다는 걸 다른 VM(타이틀바 연결 표시 등)이 알 수 있게 이벤트도 낸다.</summary>
    public GameSnapshot? Snapshot { get; private set; }

    public event Action<GameSnapshot>? SnapshotApplied;

    public ObservableCollection<BuildRow> Builds { get; } = new();
    public ObservableCollection<OptionRow> Options { get; } = new();
    public ObservableCollection<OwnedRow> Owned { get; } = new();
    public ObservableCollection<string> Notes { get; } = new();
    public ObservableCollection<TipRow> Tips { get; } = new();
    public ObservableCollection<PlacedRow> Placement { get; } = new();

    /// <summary>팔아도 되는 아이템(배치 추천 아래에 보인다).</summary>
    public ObservableCollection<OwnedRow> SellItems { get; } = new();

    [ObservableProperty]
    private bool _hasSellItems;

    /// <summary>전투 중 상대 보드(선택지가 없을 때 그 자리에 보여 준다).</summary>
    public ObservableCollection<PlacedRow> OpponentBoard { get; } = new();

    /// <summary>상대 스킬 아이콘(마우스를 올리면 설명).</summary>
    public ObservableCollection<BuildCard> OpponentSkills { get; } = new();

    [ObservableProperty]
    private bool _hasOpponentSkills;

    [ObservableProperty]
    private bool _hasOpponent;

    [ObservableProperty]
    private string _opponentTitle = "";

    [ObservableProperty]
    private string _opponentHeadline = "";

    [ObservableProperty]
    private string _opponentHeadlineBrush = "#DDDDDD";

    [ObservableProperty]
    private string _opponentDetail = "";
    public ObservableCollection<string> PlacementNotes { get; } = new();

    /// <summary>배치 추천에서 올리고(▲) 내리는(▼) 카드와 그 이유.</summary>
    public ObservableCollection<MoveRow> PlacementMoves { get; } = new();

    /// <summary>"30초 기준: 독 +8 · 피해 −120" — 지금 보드와 추천 보드의 카드 수치 차이.</summary>
    [ObservableProperty]
    private string _placementEffect = "";

    [ObservableProperty]
    private bool _hasPlacementEffect;

    /// <summary>추천 배치로 30초 전투에서 내는 양(피해·독·재생·빙결 …).</summary>
    [ObservableProperty]
    private string _placementPerformance = "";

    [ObservableProperty]
    private bool _hasPlacementPerformance;

    /// <summary>보드 폭(10칸) — 배치 추천 보드를 그릴 때 쓴다.</summary>
    public double PlacementBoardWidth => Placement.Sum(r => r.Width + 4);

    private int _placementSlots = RecommendationBoardSlots;

    private const int RecommendationBoardSlots = 10;

    /// <summary>상단 상태 줄 아래 상세 정보(안내·선택지·빌드·내 카드)를 보여 주는지. H 키로 토글한다.</summary>
    [ObservableProperty]
    private bool _isDetailVisible = true;

    /// <summary>지금 화면의 추천을 글로 클립보드에 복사한다(대화에 붙여 넣기용).</summary>
    [RelayCommand]
    private void CopyReport()
    {
        try
        {
            Clipboard.SetText(Report());
            CopyText = "복사됨 ✓";
        }
        catch (Exception ex)
        {
            CopyText = "복사 실패";
            Debug.WriteLine(ex);
        }
        _ = ResetCopyTextAsync();
    }

    private async Task ResetCopyTextAsync()
    {
        await Task.Delay(1500);
        CopyText = "복사";
    }

    [ObservableProperty]
    private string _copyText = "복사";

    private string Report()
    {
        var sb = new System.Text.StringBuilder();
        string Names(IEnumerable<CardInfo> cards) =>
            string.Join(" · ", cards.Select(c => _presenter.Name(c.DisplayName) + (string.IsNullOrEmpty(c.Tier) ? "" : $"({_presenter.Term(c.Tier)})")));
        sb.AppendLine($"[바자르 도우미] {HeroText} · {DayText} · {RecordText} · {GoldText} · {LevelText} · HP {HealthText} · {StateText} · {BuildButtonText.TrimEnd('▾', ' ')}");
        if (Snapshot is { } s)
        {
            sb.AppendLine("보드: " + Names(s.Board.Where(c => c.IsItem).OrderBy(c => c.Socket ?? 99)));
            if (s.Stash.Count > 0)
                sb.AppendLine("보관함: " + Names(s.Stash));
            if (s.Skills.Count > 0)
                sb.AppendLine("스킬: " + Names(s.Skills));
        }
        if (HasPlacement)
        {
            sb.AppendLine().AppendLine("## 배치 추천");
            if (PlacementSummary.Length > 0)
                sb.AppendLine(PlacementSummary);
            foreach (var m in PlacementMoves)
                sb.AppendLine($"{m.Arrow} {m.Name}" + (m.Reason.Length > 0 ? $" — {m.Reason}" : ""));
            if (PlacementPerformance.Length > 0)
                sb.AppendLine(PlacementPerformance);
            if (PlacementEffect.Length > 0)
                sb.AppendLine(PlacementEffect);
            foreach (var n in PlacementNotes)
                sb.AppendLine("- " + n);
            string ByCard(BattleResult r) => string.Join(", ", r.DamageByCard.OrderByDescending(k => k.Value)
                .Where(k => k.Value >= 0.5).Select(k => $"{_presenter.Name(k.Key)} {k.Value:0}"));
            if (_lastPlan?.Current is { } cur && cur.DamageByCard.Count > 0)
                sb.AppendLine($"카드별 30초 피해(지금, 전투력 {cur.Power:0}): {ByCard(cur)}");
            if (_lastPlan is { Unchanged: false, Planned: { } next } && next.DamageByCard.Count > 0)
                sb.AppendLine($"카드별 30초 피해(추천, 전투력 {next.Power:0}): {ByCard(next)}");
        }
        if (Options.Count > 0)
        {
            sb.AppendLine().AppendLine($"## {SelectionTitle}");
            foreach (var o in Options)
            {
                var meta = string.Join(" ", new[] { o.TierText, o.PriceText }.Where(x => x.Length > 0));
                sb.AppendLine($"{o.RankText}. {o.Name}" + (meta.Length > 0 ? $" ({meta})" : "") + $" — {o.VerdictText} {o.ScoreText}");
                foreach (var line in o.ReasonsText.Split('\n', StringSplitOptions.RemoveEmptyEntries))
                    sb.AppendLine("   " + line);
                if (o.HasLoot)
                    sb.AppendLine($"   전리품: {o.LootName} {o.LootText}");
            }
        }
        if (HasOpponent)
        {
            sb.AppendLine().AppendLine($"## {OpponentTitle}");
            if (OpponentHeadline.Length > 0)
                sb.AppendLine(OpponentHeadline);
            if (OpponentBoard.Count > 0)
                sb.AppendLine("상대 보드: " + string.Join(" · ", OpponentBoard.Where(r => !r.IsEmpty).Select(r => r.Name)));
            if (OpponentDetail.Length > 0)
                sb.AppendLine(OpponentDetail);
        }
        if (SellItems.Count > 0)
            sb.AppendLine().AppendLine("팔아도 되는 것: " + string.Join(", ", SellItems.Select(r => $"{r.Name}({r.WhereText})")));
        if (Notes.Count > 0)
        {
            sb.AppendLine().AppendLine("## 메모");
            foreach (var n in Notes)
                sb.AppendLine("- " + n);
        }
        return sb.ToString().TrimEnd();
    }

    [RelayCommand]
    private void ToggleDetail() => IsDetailVisible = !IsDetailVisible;

    /// <summary>지금 배치와 추천 배치의 시뮬레이션을 좌우로 비교하는 창.</summary>
    [RelayCommand]
    private void ShowSimulation()
    {
        if (_lastPlan?.Current is not { } current)
            return;
        var planned = _lastPlan.Planned ?? current;
        string Order(IEnumerable<CardInfo> cards) => string.Join(" · ", cards.Select(c => _presenter.Name(c.DisplayName)));
        var now = Order(Snapshot?.Board.Where(c => c.IsItem).OrderBy(c => c.Socket ?? 99) ?? Enumerable.Empty<CardInfo>());
        var next = Order(_lastPlan.Board.OrderBy(b => b.Socket).Select(b => b.Card));
        new BazaarAdvisor.Forms.UI.Views.SimulationWindow(now, current, next, planned, _presenter.Name)
        {
            Owner = System.Windows.Application.Current?.MainWindow,
        }.Show();
    }

    /// <summary>목표 빌드·빌드 가능성 펼침 여부. 기본은 접힘(배치·선택지가 메인).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(BuildArrow))]
    private bool _isBuildExpanded;

    public string BuildArrow => IsBuildExpanded ? "▼" : "▶";

    [RelayCommand]
    private void ToggleBuild() => IsBuildExpanded = !IsBuildExpanded;

    private readonly BattleLog _battles;

    /// <summary>선택지에 카드 효과 문장을 보일지(설정, 기본 끔).</summary>
    public bool ShowCardEffects { get; set; }

    /// <summary>게임 화면 위 순위·점수 배지(설정, 기본 켬). 끄면 overlay.txt 를 비운다.</summary>
    public bool ShowGameOverlay { get; set; } = true;

    /// <summary>게임 화면 배지 · 창의 배경 불투명도(설정).</summary>
    public double OverlayOpacity { get; set; } = 0.9;

    /// <summary>카드 배지 위치(설정): top · above · middle · bottom.</summary>
    public string OverlayPosition { get; set; } = "top";

    /// <summary>게임 오버레이 글자 크기 배율(설정).</summary>
    public double OverlayFontScale { get; set; } = 1.0;

    /// <summary>오버레이 배치 추천 그림 크기 배율(설정).</summary>
    public double OverlayBoardScale { get; set; } = 1.0;
    public bool OverlayBadges { get; set; } = true;
    public bool OverlayMoves { get; set; } = true;
    public bool OverlayBottomLine { get; set; }
    public bool OverlayOptionsPanel { get; set; } = true;
    public bool OverlayPlacementPanel { get; set; } = true;
    public bool OverlayOpponentPanel { get; set; } = true;

    private List<(OptionAdvice Advice, OptionRow Row)> _overlayOptions = new();

    /// <summary>설정이 바뀌었을 때 마지막 내용으로 오버레이 파일을 다시 쓴다.</summary>
    public void RewriteOverlay() => WriteOverlay(_overlayOptions);

    private static readonly string OverlayPath = Path.Combine(GamePaths.AdvisorData, "overlay.txt");
    private string? _lastOverlay;
    private string _overlaySummary = "";
    private string _overlaySummary2 = "";
    private string _mineIds = "";

    /// <summary>게임 화면의 내 카드 위 배치 배지("→ 3번째", "보관함 → 2번째", "↓ 보관함으로"). 오버레이 한 줄 형식.</summary>
    private List<string> _moveLines = new();
    private PlacementPlan? _lastPlan;
    private string _stashIds = "";

    /// <summary>
    /// 플러그인이 게임 화면의 카드 위에 그릴 배지. 한 줄에 한 장:
    /// 카드 InstanceId \t 순위 \t 판정 \t 색(#RRGGBB) \t 점수 \t 한 줄 요약.
    /// </summary>
    private void WriteOverlay(IEnumerable<(OptionAdvice Advice, OptionRow Row)> options)
    {
        _overlayOptions = options.ToList();
        options = _overlayOptions;
        var lines = ShowGameOverlay && OverlayBadges
            ? options.Where(o => !string.IsNullOrEmpty(o.Advice.Card.Id)).Select(o => string.Join("\t",
                Clean(o.Advice.Card.Id!), o.Advice.Rank, Clean(o.Row.VerdictText), o.Row.VerdictBrush,
                Clean(o.Row.ScoreText), Clean(OverlaySummary(o.Advice))))
            : Enumerable.Empty<string>();
        if (ShowGameOverlay)
        {
            // 선택지 배지가 이미 붙은 카드에는 배치 배지를 겹치지 않는다.
            var taken = options.Select(o => o.Advice.Card.Id).Where(id => !string.IsNullOrEmpty(id)).ToHashSet();
            if (OverlayMoves)
                lines = lines.Concat(_moveLines.Where(l => !taken.Contains(l.Split('\t')[0])));
        }
        // 배지 · 창 모양(배경 불투명도, 배지 위치).
        if (ShowGameOverlay)
            lines = lines.Append(string.Join("\t", "#style",
                Math.Clamp(OverlayOpacity, 0.1, 1).ToString("0.00", System.Globalization.CultureInfo.InvariantCulture), OverlayPosition,
                Math.Clamp(OverlayFontScale, 0.6, 2).ToString("0.00", System.Globalization.CultureInfo.InvariantCulture),
                Math.Clamp(OverlayBoardScale, 1, 3).ToString("0.00", System.Globalization.CultureInfo.InvariantCulture)));
        // 배치 추천 창의 그림: 추천 보드를 왼쪽부터 "그림 경로|이름|칸 수|표시(옮김·보관함에서)".
        if (ShowGameOverlay && OverlayPlacementPanel && _lastPlan is { Board.Count: > 0 } boardPlan)
            lines = lines.Append(string.Join("\t", new[] { "#board" }.Concat(boardPlan.Board.OrderBy(b => b.Socket).Select(b =>
                string.Join("|",
                    _presenter.ImagePath(b.Card.ArtKey, b.Card.Name) ?? "",
                    Clean(_presenter.Name(b.Card.DisplayName)).Replace('|', ' '),
                    Math.Max(1, b.Width),
                    b.FromStash ? "up" : b.Moved ? "move" : "")))));
        // 배치 창 상태: 지금이 가장 좋음(best) / 바꾸면 좋아짐(change), 30초 총 피해 지금 → 추천.
        if (ShowGameOverlay && OverlayPlacementPanel && _lastPlan is { Board.Count: > 0, Current: { } nowRun } infoPlan)
        {
            var nextRun = infoPlan.Planned ?? nowRun;
            var change = !infoPlan.Unchanged && infoPlan.Planned is not null;
            var diff = nextRun.TotalDamage - nowRun.TotalDamage;
            var infoText = change
                ? $"30초 총 피해 {nowRun.TotalDamage:N0} → {nextRun.TotalDamage:N0} ({(diff >= 0 ? "+" : "")}{diff:N0})"
                : $"30초 {BattleSummary(nowRun)}";
            // 바꾸면: 추천 배치의 내역(피해 종류 · 버티기 …)도 같이.
            if (change)
                infoText += $" · 추천 배치: {BattleSummary(nextRun)}";
            lines = lines.Append(string.Join("\t", "#boardinfo", change ? "change" : "best", infoText));
            // 새 플러그인: 머리줄과 내역(게임 키워드 아이콘 · 색으로 그림)을 따로.
            // 전투가 30초까지 가는 일은 드물어 10 · 20 · 30초 누적 피해를 같이(바꾸면 지금 → 추천).
            static double At(BattleResult r, int sec) =>
                r.DamageBySecond.Count > sec ? r.DamageBySecond[sec] : r.TotalDamage;
            var head = "총 피해 " + string.Join(" · ", new[] { 10, 20, 30 }.Select(sec =>
            {
                var a = sec == 30 ? nowRun.TotalDamage : At(nowRun, sec);
                if (!change)
                    return $"{sec}초 {a:N0}";
                var b = sec == 30 ? nextRun.TotalDamage : At(nextRun, sec);
                return $"{sec}초 {a:N0}→{b:N0}({(b - a >= 0 ? "+" : "")}{b - a:N0})";
            }));
            lines = lines.Append(string.Join("\t", "#boardhead", head));
            lines = lines.Append(string.Join("\t", new[] { "#boardstats" }.Concat(BattleStats(nextRun))));
        }
        if (ShowGameOverlay && OverlayBottomLine && _overlaySummary.Length > 0)
            lines = lines.Append(string.Join("\t", "#summary", Clean(_overlaySummary), Clean(_overlaySummary2)));
        // 게임 화면 좌우 빈 곳에 띄울 창(플러그인이 끌어서 옮길 수 있게 그린다): "#panel \t 키 \t 제목 \t 줄 \t 줄 …".
        if (ShowGameOverlay)
            lines = lines.Concat(OverlayPanels(options).Where(p => p.Key switch
            {
                "options" => OverlayOptionsPanel,
                "placement" => OverlayPlacementPanel,
                "opponent" => OverlayOpponentPanel,
                _ => true,
            }).Select(p =>
                string.Join("\t", new[] { "#panel", p.Key, Clean(p.Title) }.Concat(p.Lines.Where(l => l.Length > 0).Select(Clean)))));
        // 보관함이 열리면 플러그인이 상점·선택지 배지를 숨기고 내 카드(보드·보관함) 배지만 남긴다.
        if (ShowGameOverlay && _stashIds.Length > 0)
            lines = lines.Append("#stash\t" + _stashIds).Append("#mine\t" + _mineIds);
        var text = string.Join("\n", lines);
        if (text == _lastOverlay)
            return;
        try
        {
            Directory.CreateDirectory(GamePaths.AdvisorData);
            var tmp = OverlayPath + ".tmp";
            File.WriteAllText(tmp, text, new System.Text.UTF8Encoding(false));
            File.Move(tmp, OverlayPath, overwrite: true);
            _lastOverlay = text;
        }
        catch (IOException)
        {
            // 플러그인이 읽는 중이면 다음 갱신 때 다시 쓴다.
        }

        static string Clean(string value) => value.Replace('\t', ' ').Replace('\n', ' ').Replace('\r', ' ');
    }

    /// <summary>게임 화면 좌우에 띄울 창들: 선택지 추천, 배치, 이번 상대.</summary>
    private IEnumerable<(string Key, string Title, List<string> Lines)> OverlayPanels(IEnumerable<(OptionAdvice Advice, OptionRow Row)> options)
    {
        var picks = options.OrderBy(o => o.Advice.Rank).Take(6).Select(o =>
        {
            var why = o.Advice.Reasons.FirstOrDefault() ?? "";
            if (why.Length > 60)
                why = why[..60] + "…";
            // 판정 색(추천 초록 · 보통 노랑 · 낮음 회색): 플러그인이 <color> 태그로 칠한다. 어두운 배경에서 보이게 밝은 색으로.
            var color = o.Row.VerdictText switch
            {
                "추천" => "#3FB950",
                "보통" => "#E3B341",
                "낮음" => "#9DA5AE",
                "패스" => "#8B949E",
                _ => o.Row.VerdictBrush,
            };
            static string Plain(string t) => t.Replace("<", "‹").Replace(">", "›");
            return $"{o.Advice.Rank}. {Plain(o.Row.Name)}  <color={color}><b>[{o.Row.VerdictText} {o.Row.ScoreText}]</b></color>" +
                   (why.Length > 0 ? $"  {Plain(why)}" : "") +
                   // 전투 선택지면 전리품(이기면 무작위 1장)도 한 줄 더.
                   (o.Row.HasLoot ? $"\n    전리품 <color=#E3B341>{Plain(o.Row.LootName)}</color> <color=#7EE787>{Plain(o.Row.LootText)}</color>" : "");
        }).SelectMany(l => l.Split('\n')).ToList();
        if (picks.Count > 0)
            yield return ("options", "선택지 추천", picks);

        var placement = new List<string>();
        placement.AddRange(PlacementSummary.Split('\n'));
        placement.AddRange(PlacementMoves.Select(m => $"{m.Arrow} {m.Name}" + (m.Reason.Length > 0 ? $" — {m.Reason}" : "")));
        if (PlacementEffect.Length > 0)
            placement.Add(PlacementEffect);
        if (placement.Any(l => l.Length > 0))
            yield return ("placement", "배치 추천", placement);

        if (HasOpponent && OpponentHeadline.Length > 0)
            yield return ("opponent", OpponentTitle.Length > 0 ? OpponentTitle : "이번 상대",
                new[] { OpponentHeadline }.Concat(OpponentDetail.Split('\n')).ToList());
    }

    /// <summary>배지 맨 오른쪽 짧은 값: 전투력 변화("+1647"), 전투면 "이김"/"질 위험".</summary>
    private static string OverlaySummary(OptionAdvice advice)
    {
        var first = advice.Reasons.FirstOrDefault() ?? "";
        foreach (var fight in new[] { "이김", "질 위험", "결판 안 남" })
            if (first.StartsWith(fight, StringComparison.Ordinal))
                return fight;
        return advice.PowerGain is double gain && Math.Abs(gain) >= 0.5 ? $"{gain:+0;-0}" : "";
    }

    /// <summary>최근 전투 기록(최신이 먼저).</summary>
    public ObservableCollection<BattleRow> Battles { get; } = new();

    [ObservableProperty]
    private bool _hasBattles;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(BattlesArrow))]
    private bool _isBattlesExpanded;

    public string BattlesArrow => IsBattlesExpanded ? "▼" : "▶";

    public string BattlesTitle => HasBattles ? $" 전투 기록 ({Battles.Count})" : " 전투 기록";

    [RelayCommand]
    private void ToggleBattles() => IsBattlesExpanded = !IsBattlesExpanded;

    [RelayCommand]
    private void OpenBattleFile()
    {
        if (File.Exists(_battles.FilePath))
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(_battles.FilePath) { UseShellExecute = true });
    }

    private void LoadBattles()
    {
        Replace(Battles, _battles.Recent().Select(r => new BattleRow(r, _presenter.Name)));
        HasBattles = Battles.Count > 0;
        OnPropertyChanged(nameof(BattlesTitle));
    }

    /// <summary>내 카드 목록 펼침 여부. 게임 화면에서도 보이는 정보라 기본은 접힘.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(OwnedArrow))]
    private bool _isOwnedExpanded;

    public string OwnedArrow => IsOwnedExpanded ? "▼" : "▶";

    [RelayCommand]
    private void ToggleOwned() => IsOwnedExpanded = !IsOwnedExpanded;

    [ObservableProperty]
    private bool _hasPlacement;

    [ObservableProperty]
    private string _placementSummary = "";

    /// <summary>게임 상태를 한 번이라도 받았는지. 못 받았으면 안내 화면을 보여 준다.</summary>
    [ObservableProperty]
    private bool _hasSnapshot;

    [ObservableProperty]
    private string _waitingMessage =
        "게임 상태를 기다리는 중입니다.\n⚙ 설정에서 플러그인을 설치하고 게임을 실행하세요.";

    [ObservableProperty]
    private string _heroText = "";

    [ObservableProperty]
    private string _dayText = "";

    [ObservableProperty]
    private string _recordText = "";

    [ObservableProperty]
    private string _goldText = "";

    [ObservableProperty]
    private string _levelText = "";

    [ObservableProperty]
    private string _healthText = "";

    [ObservableProperty]
    private string _stateText = "";

    [ObservableProperty]
    private string _selectionTitle = "선택지";

    [ObservableProperty]
    private bool _hasOptions;

    [ObservableProperty]
    private string _targetText = "목표 빌드: 아직 없음";

    /// <summary>상단 빌드 버튼 글자: 지금 가장 유력한 빌드와 확률("자가 독 (재생) 62% ▾").</summary>
    [ObservableProperty]
    private string _buildButtonText = "목표 빌드 ▾";

    [ObservableProperty]
    private string _missingText = "";

    [ObservableProperty]
    private bool _hasMissing;

    [ObservableProperty]
    private bool _hasNotes;

    [ObservableProperty]
    private string _guideUrl = "";

    /// <summary>앱 시작 시 마지막으로 남아 있던 상태로 한 번 그린다.</summary>
    public void Initialize()
    {
        if (_watcher.Current is not null)
            Apply(_watcher.Current);
    }

    /// <summary>마지막 상태로 다시 그린다(언어를 바꿨거나 새 그림이 생겼을 때).</summary>
    public void Refresh()
    {
        if (Snapshot is not null)
            Apply(Snapshot);
    }

    /// <summary>카드의 bazaardb.gg 페이지를 브라우저로 연다.</summary>
    [RelayCommand]
    private void OpenUrl(string? url)
    {
        if (!string.IsNullOrEmpty(url))
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
    }

    /// <summary>가이드 JSON을 고친 뒤 다시 읽어 현재 상태로 다시 계산한다.</summary>
    [RelayCommand]
    private void ReloadGuides()
    {
        _catalogs.Reload();
        if (Snapshot is not null)
            Apply(Snapshot);
    }

    [RelayCommand]
    private void OpenGuide()
    {
        if (!string.IsNullOrEmpty(GuideUrl))
            Process.Start(new ProcessStartInfo(GuideUrl) { UseShellExecute = true });
    }

    [RelayCommand]
    private void OpenGuideFolder()
    {
        Directory.CreateDirectory(_catalogs.UserFolder);
        Process.Start(new ProcessStartInfo(_catalogs.UserFolder) { UseShellExecute = true });
    }

    private int _applyVersion;

    /// <summary>상태가 바뀌면 다시 계산한다. 전투 시뮬레이션이 1초 가까이 걸릴 수 있어 계산은 백그라운드에서 하고,
    /// 그 사이 새 상태가 오면 늦게 끝난 옛 결과는 버린다.</summary>
    private async void Apply(GameSnapshot snapshot)
    {
        _mineIds = string.Join("\t", snapshot.Board.Concat(snapshot.Stash).Select(c => c.Id).Where(id => !string.IsNullOrEmpty(id))!);
        _stashIds = string.Join("\t", snapshot.Stash.Select(c => c.Id).Where(id => !string.IsNullOrEmpty(id))!);
        var version = ++_applyVersion;
        Snapshot = snapshot;
        HasSnapshot = true;

        HeroText = snapshot.Hero ?? "";
        DayText = snapshot.InRun ? $"{snapshot.Day}일차 {snapshot.Hour}시" : "런 밖";
        RecordText = snapshot.InRun ? $"{snapshot.Victories}승 {snapshot.Losses}패" : "";
        GoldText = $"{snapshot.Gold}G" + (snapshot.Income > 0 ? $" (+{snapshot.Income})" : "");
        LevelText = $"Lv {snapshot.Level}";
        HealthText = snapshot.HealthMax > 0 ? $"♥ {snapshot.Health}/{snapshot.HealthMax}" : "";
        StateText = StateLabel(snapshot.State);
        SelectionTitle = SelectionLabel(snapshot);

        var catalog = _catalogs.Get(snapshot.Hero);
        // 가이드가 없는 영웅(스텔라 …)도 전투력(시뮬)만으로 추천한다: 빈 가이드.
        if (catalog is null && snapshot.InRun && !string.IsNullOrEmpty(snapshot.Hero))
            catalog = BuildCatalog.Empty(snapshot.Hero!);
        if (catalog is null)
        {
            Clear();
            Notes.Add(snapshot.InRun
                ? $"{snapshot.Hero} 빌드 가이드가 없습니다. Data 폴더에 {snapshot.Hero?.ToLowerInvariant()}_builds.json을 추가하면 추천합니다."
                : "진행 중인 런이 없습니다. 게임에서 런을 시작하면 자동으로 갱신됩니다.");
            HasNotes = true;
            SnapshotApplied?.Invoke(snapshot);
            return;
        }

        AdvisorResult result;
        FightForecast? fight;
        try
        {
            (result, fight) = await Task.Run(() => (
                _engine.Analyze(snapshot, catalog, _presenter.Name),
                snapshot.Selection.Count == 0 ? _engine.ForecastOpponent(snapshot) : null));
        }
        catch (Exception ex)
        {
            Options.Clear();
            HasOptions = false;
            HasOpponent = false;
            WriteOverlay(Array.Empty<(OptionAdvice, OptionRow)>());
            Notes.Clear();
            Notes.Add($"추천 계산 중 오류: {ex.Message}");
            HasNotes = true;
            return;
        }
        if (version != _applyVersion)
            return;
        var ownedNames = snapshot.Board.Concat(snapshot.Stash).Concat(snapshot.Skills)
            .Select(c => c.DisplayName).Where(n => !string.IsNullOrEmpty(n)).ToList();
        Replace(Builds, result.Builds.Select(b => new BuildRow(b, ReferenceEquals(b, result.Target), _presenter, ownedNames!)));
        var optionRows = result.Options.Select(o => (Advice: o, Row: OptionRowFor(o, snapshot))).ToList();
        // 나갈 수도 리롤할 수도 없을 때만 "고를 수밖에 없음"(상점처럼 나가기·리롤이 되면 사지 않아도 된다).
        if (optionRows.Count == 1 && !snapshot.CanExit && snapshot.RerollsRemaining is not > 0)
            optionRows[0].Row.MarkOnlyChoice();
        foreach (var (advice, row) in optionRows)
            if (advice.Loot is { } loot)
                row.LootToolTip = Describe(loot) +
                                  $"\n— 이기면 상대 아이템·스킬 {advice.LootKinds}가지 중 하나가 무작위로 들어옵니다(고르지 않음)." +
                                  $"\n  이건 그중 가장 좋은 것: 전투력 +{advice.LootValue:0} · 하나 받을 때 기대값 +{advice.LootExpected:0}(점수엔 기대값만)";
        Replace(Options, optionRows.Select(o => o.Row));
        Replace(Owned, result.Owned.Select(o => new OwnedRow(o, _presenter)));
        // 보관함 것을 먼저(공간 확보), 그다음 보드에서 빠지는 것.
        Replace(SellItems, result.Owned.Where(o => o.SellCandidate).OrderByDescending(o => o.InStash)
            .Select(o => new OwnedRow(o, _presenter)));
        HasSellItems = SellItems.Count > 0;
        Replace(Notes, result.Notes);
        Replace(Tips, (result.Target?.Guide.Tips ?? (IEnumerable<string>)Array.Empty<string>())
            .Select(tip => new TipRow(tip, GuideCardNames(catalog).ToList(), _presenter)));
        ApplyPlacement(result.Placement);
        ApplyOpponent(snapshot, fight);
        WriteOverlay(optionRows);

        HasOptions = Options.Count > 0;
        HasNotes = Notes.Count > 0;
        TargetText = result.Target is null
            ? "목표 빌드: 아직 없음"
            : $"목표 빌드: {result.Target.Guide.DisplayName}  ({result.Target.Probability:P0}, 핵심 {result.Target.CoreOwned}/{result.Target.CoreTotal})";
        var top = result.Builds.OrderByDescending(b => b.Probability).FirstOrDefault();
        // 버튼이 길어 줄바꿈되지 않게 괄호 앞 이름만(예: "마법 융단 (극대화 무기)" → "마법 융단").
        var shortName = top?.Guide.DisplayName.Split(" (")[0] ?? "";
        BuildButtonText = top is null ? "목표 빌드 ▾" : $"{shortName} {top.Probability:P0} ▾";
        GuideUrl = result.Target?.Guide.Url ?? "";
        MissingText = result.MissingCore.Count == 0 ? "" : "찾아야 할 것: " + string.Join(", ", result.MissingCore);
        HasMissing = result.MissingCore.Count > 0;

        SnapshotApplied?.Invoke(snapshot);
    }

    /// <summary>
    /// 고를 선택지가 없고 상대 보드가 들어와 있으면(전투 로딩 · 전투 중) 그 자리에 상대와 승패 예측을 보여 준다.
    /// </summary>
    private void ApplyOpponent(GameSnapshot snapshot, FightForecast? fight)
    {
        var opponent = snapshot.Opponent;
        var items = opponent?.Board.Where(c => c.IsItem).OrderBy(c => c.Socket ?? 99).ToList() ?? new();
        if (snapshot.Selection.Count > 0 || snapshot.State == "Pedestal" || opponent is null || items.Count == 0)
        {
            OpponentBoard.Clear();
            OpponentSkills.Clear();
            HasOpponentSkills = false;
            HasOpponent = false;
            return;
        }

        var who = opponent.Name ?? "상대";
        var hero = string.IsNullOrEmpty(opponent.Hero) || opponent.Hero == "Common" ? "" : $" ({opponent.Hero}";
        if (hero.Length > 0)
            hero += opponent.Level is int lv ? $" Lv{lv})" : ")";
        OpponentTitle = $"이번 상대: {who}{hero}";
        SelectionTitle = OpponentTitle;

        Replace(OpponentBoard, items.Select(c => new PlacedRow(new PlacedCard
        {
            Card = c,
            Socket = c.Socket ?? 0,
            Width = c.Size switch { "Medium" => 2, "Large" => 3, _ => 1 },
            Role = "",
        }, _presenter) { ToolTip = Describe(c) }));
        Replace(OpponentSkills, opponent.Skills.Select(k => new BuildCard(k.DisplayName, true, true, _presenter)
        {
            BorderBrush = OptionRow.TierColor(k.Tier),
            ToolTip = Describe(k),
        }));
        HasOpponentSkills = OpponentSkills.Count > 0;

        if (fight is null)
        {
            OpponentHeadline = "상대 보드를 계산하지 못했습니다";
            OpponentHeadlineBrush = "#DDDDDD";
            OpponentDetail = "";
        }
        else
        {
            OpponentHeadline = fight.Headline();
            OpponentHeadlineBrush = fight.Win switch { true => "#2EA043", false => "#E5534B", _ => "#D29922" };
            var myHp = snapshot.HealthMax > 0 ? snapshot.HealthMax : snapshot.Health;
            OpponentDetail = fight.EnemyLine() + "\n" + fight.MineLine(myHp);
        }
        HasOpponent = true;
    }

    /// <summary>마우스 오버 설명: 이름 · 등급 · 카드 효과 문장(게임 툴팁과 같은 내용).</summary>
    private string Describe(CardInfo card)
    {
        var lines = CardText.Lines(card, _cards, _presenter.Name).ToList();
        var head = $"{_presenter.Name(card.DisplayName)}" +
                   (string.IsNullOrEmpty(card.Tier) ? "" : $" ({_presenter.Term(card.Tier)})") +
                   (string.IsNullOrEmpty(card.Enchantment) ? "" : $" · {_presenter.Term(card.Enchantment)}");
        return lines.Count == 0 ? head : head + "\n" + string.Join("\n", lines);
    }

    /// <summary>선택지 한 장: 카드 설명(수치 채움), 30초 수치, 내 보드와의 상호작용까지.</summary>
    private OptionRow OptionRowFor(OptionAdvice advice, GameSnapshot snapshot)
    {
        var card = advice.Card;
        if (!card.IsItem && !card.IsSkill)
            return new OptionRow(advice, _presenter);
        var board = snapshot.Board.Where(c => c.IsItem).Concat(snapshot.Skills);
        // 카드 효과 문장은 게임 툴팁에도 나오므로 설정에서 켰을 때만 보인다(기본 끔).
        if (!ShowCardEffects)
            return new OptionRow(advice, _presenter, "", CardText.BoardInteraction(card, board, _cards));
        var lines = CardText.Lines(card, _cards, _presenter.Name).ToList();
        var stats = card.IsItem ? CombatEstimate.Format(CombatEstimate.OfCard(card, _cards)) : "";
        if (stats.Length > 0)
            lines.Add($"30초 동안: {stats}");
        return new OptionRow(advice, _presenter, string.Join("\n", lines), CardText.BoardInteraction(card, board, _cards));
    }

    private void ApplyPlacement(PlacementPlan plan)
    {
        var rows = new List<PlacedRow>();
        var socket = 0;
        foreach (var placed in plan.Board.OrderBy(p => p.Socket))
        {
            if (placed.Socket > socket)
                rows.Add(PlacedRow.Empty(placed.Socket - socket));
            rows.Add(new PlacedRow(placed, _presenter, Describe(placed.Card)));
            socket = placed.Socket + placed.Width;
        }
        _placementSlots = plan.Slots;
        if (socket < plan.Slots && rows.Count > 0)
            rows.Add(PlacedRow.Empty(plan.Slots - socket));
        Replace(Placement, rows);
        OnPropertyChanged(nameof(PlacementBoardWidth));

        var lines = new List<string>();
        if (plan.Unchanged)
            lines.Add("지금 배치가 가장 좋습니다.");
        if (!plan.Unchanged)
        {
            // 위 그림 줄은 "추천" 배치다(지금 보드가 아님). 헷갈리지 않게 지금 순서와 추천 순서를 글로도 적는다.
            string Order(IEnumerable<CardInfo> cards) => string.Join(" · ", cards.Select(c => _presenter.Name(c.DisplayName)));
            var currentOrder = Order(Snapshot?.Board.Where(c => c.IsItem).OrderBy(c => c.Socket ?? 99) ?? Enumerable.Empty<CardInfo>());
            var recommended = Order(plan.Board.OrderBy(b => b.Socket).Select(b => b.Card));
            if (plan.FromStash.Count == 0 && plan.ToStash.Count == 0)
                lines.Add("같은 아이템으로 자리만 바꾸면 됩니다 (위 그림은 추천 배치).");
            lines.Add($"지금: {currentOrder}");
            lines.Add($"추천: {recommended}");
        }
        PlacementSummary = string.Join("\n", lines);

        string Why(CardInfo c) => plan.Reasons.TryGetValue(c, out var r) ? r : "";
        Replace(PlacementMoves,
            plan.FromStash.Select(c => new MoveRow(true, _presenter.Name(c.DisplayName), CombatEstimate.Describe(c, _cards), Why(c)))
                .Concat(plan.ToStash.Select(c => new MoveRow(false, _presenter.Name(c.DisplayName), CombatEstimate.Describe(c, _cards), Why(c)))));

        // 지금 보드 → 추천 보드로 바꿨을 때 카드 수치(30초 전투 어림)가 어떻게 바뀌는지.
        var before = CombatEstimate.Total(Snapshot?.Board.Where(c => c.IsItem) ?? Enumerable.Empty<CardInfo>(), _cards);
        var after = CombatEstimate.Total(plan.Board.Select(p => p.Card), _cards);
        var diff = CombatEstimate.Difference(before, after);
        var performance = CombatEstimate.Format(after);
        // 전투 시뮬레이션 결과가 있으면(시너지·패시브·스킬 포함) 그것을 쓴다.
        if (plan.Planned is { } planned)
        {
            performance = BattleSummary(planned);
            diff = plan.Current is { } current && !plan.Unchanged ? BattleDifference(current, planned) : "";
        }
        PlacementPerformance = performance.Length == 0 ? "" : $"이 배치로 30초 동안: {performance}";
        // 게임 화면 아래쪽(내 영웅 밑) 오버레이: 지금 보드의 30초 전투, 추천대로 바꾸면 얼마나 세지는지.
        _overlaySummary = plan.Current is { } now ? $"지금 보드 30초: {BattleSummary(now)}" : "";
        _overlaySummary2 = plan.Current is { } cur && plan.Planned is { } next && !plan.Unchanged && next.Power - cur.Power >= 0.5
            ? $"추천 배치로 바꾸면 전투력 +{next.Power - cur.Power:0}"
            : "";
        _moveLines = MoveBadges(plan);
        _lastPlan = plan;
        HasPlacementPerformance = performance.Length > 0;
        PlacementEffect = diff;
        HasPlacementEffect = diff.Length > 0;
        Replace(PlacementNotes, plan.Notes);
        HasPlacement = plan.Board.Count > 0;
    }

    /// <summary>
    /// 추천 배치로 바꿀 때 옮길 카드마다 배지: 왼쪽부터 몇 번째로 갈지(보관함에서 올리는 것 포함), 내릴 것은 "↓ 보관함으로".
    /// 받침대 화면은 내 카드 위에 받침대 순위가 뜨므로 그리지 않는다.
    /// </summary>
    private List<string> MoveBadges(PlacementPlan plan)
    {
        var lines = new List<string>();
        if (plan.Unchanged || Snapshot?.State == "Pedestal" ||
            plan.Current is not { } cur || plan.Planned is not { } next || next.Power - cur.Power < 0.5)
            return lines;
        var ordered = plan.Board.OrderBy(p => p.Socket).ToList();
        // 남는 카드끼리의 순서가 그대로면 배지를 달지 않는다(앞 카드가 빠져 한 칸씩 밀리는 것은 옮길 필요가 없다).
        var planIds = ordered.Where(p => !p.FromStash).Select(p => p.Card.Id).ToList();
        var nowIds = (Snapshot?.Board ?? new List<CardInfo>()).Where(c => c.IsItem).OrderBy(c => c.Socket ?? 99)
            .Select(c => c.Id).Where(planIds.Contains).ToList();
        for (var i = 0; i < ordered.Count; i++)
        {
            var p = ordered[i];
            if (string.IsNullOrEmpty(p.Card.Id))
                continue;
            if (!p.FromStash && nowIds.IndexOf(p.Card.Id) == planIds.IndexOf(p.Card.Id))
                continue;
            var label = p.FromStash ? $"보관함 → {i + 1}번째" : $"→ {i + 1}번째";
            lines.Add(string.Join("\t", p.Card.Id!, label, "", p.FromStash ? "#2EA043" : "#0078D4", "", ""));
        }
        foreach (var c in plan.ToStash.Where(c => !string.IsNullOrEmpty(c.Id)))
            lines.Add(string.Join("\t", c.Id!, "↓ 보관함으로", "", "#C0392B", "", ""));
        return lines;
    }

    /// <summary>가이드에 나오는 모든 카드·스킬 이름(팁 문장 번역용).</summary>
    internal static IEnumerable<string> GuideCardNames(BuildCatalog catalog) => catalog.Builds
        .SelectMany(b => b.Core.Concat(b.Early).Concat(b.Mid).Concat(b.Late).Concat(b.Support).Concat(b.Filler)
            .Concat(b.SkillsKey).Concat(b.SkillsOk))
        .Concat(catalog.Aliases.Keys);

    /// <summary>"총 피해 4743 (피해 2311 · 독 피해 2432) · 버티기 780 · 빙결 10초" 식 요약.</summary>
    private static string BattleSummary(BattleResult r)
    {
        double T(string k) => r.Totals.TryGetValue(k, out var v) ? v : 0;
        var damageParts = new[] { ("피해", T("피해")), ("독 피해", T("독 피해")), ("화상 피해", T("화상 피해")) }
            .Where(x => x.Item2 >= 0.5).Select(x => $"{x.Item1} {x.Item2:0}");
        var parts = new List<string> { $"총 피해 {r.TotalDamage:0}" + (r.TotalDamage > 0 ? $" ({string.Join(" · ", damageParts)})" : "") };
        if (r.Sustain >= 0.5)
            parts.Add($"버티기 {r.Sustain:0}");
        if (T("빙결") >= 0.05)
            parts.Add($"빙결 {T("빙결"):0.#}초");
        if (T("감속") >= 0.05)
            parts.Add($"감속 {T("감속"):0.#}초");
        return string.Join(" · ", parts);
    }

    /// <summary>오버레이 내역 칩: "속성|이름|값"(속성은 게임 키워드 아이콘 · 색을 찾는 열쇠).</summary>
    private static IEnumerable<string> BattleStats(BattleResult r)
    {
        double T(string k) => r.Totals.TryGetValue(k, out var v) ? v : 0;
        if (T("피해") >= 0.5) yield return $"DamageAmount|피해|{T("피해"):N0}";
        if (T("독 피해") >= 0.5) yield return $"PoisonApplyAmount|독|{T("독 피해"):N0}";
        if (T("화상 피해") >= 0.5) yield return $"BurnApplyAmount|연소|{T("화상 피해"):N0}";
        if (T("보호막") >= 0.5) yield return $"ShieldApplyAmount|보호막|{T("보호막"):N0}";
        var heal = T("회복") + T("재생 회복");
        if (heal >= 0.5) yield return $"HealAmount|회복|{heal:N0}";
        if (T("빙결") >= 0.05) yield return $"FreezeAmount|빙결|{T("빙결"):0.#}초";
        if (T("감속") >= 0.05) yield return $"SlowAmount|감속|{T("감속"):0.#}초";
        if (T("가속") >= 0.05) yield return $"HasteAmount|가속|{T("가속"):0.#}초";
    }

    private static string BattleDifference(BattleResult before, BattleResult after)
    {
        var parts = new List<string>();
        void Part(string label, double delta, string unit = "")
        {
            if (Math.Abs(delta) >= (unit.Length > 0 ? 0.05 : 0.5))
                parts.Add($"{label} {(delta > 0 ? "+" : "−")}{(unit.Length > 0 ? Math.Abs(delta).ToString("0.#") : Math.Abs(delta).ToString("N0"))}{unit}");
        }
        Part("전투력", after.Power - before.Power);
        Part("총 피해", after.TotalDamage - before.TotalDamage);
        Part("버티기", after.Sustain - before.Sustain);
        Part("묶기", after.Control - before.Control, "초");
        return string.Join(" · ", parts);
    }

    private void Clear()
    {
        _overlaySummary = "";
        _overlaySummary2 = "";
        WriteOverlay(Array.Empty<(OptionAdvice, OptionRow)>());
        Placement.Clear();
        PlacementNotes.Clear();
        SellItems.Clear();
        HasSellItems = false;
        HasPlacement = false;
        Builds.Clear();
        Options.Clear();
        Owned.Clear();
        Notes.Clear();
        Tips.Clear();
        HasOptions = false;
        OpponentBoard.Clear();
        OpponentSkills.Clear();
        HasOpponentSkills = false;
        HasOpponent = false;
        HasMissing = false;
        TargetText = "목표 빌드: 아직 없음";
        BuildButtonText = "목표 빌드 ▾";
        GuideUrl = "";
    }

    private static void Replace<T>(ObservableCollection<T> target, IEnumerable<T> items)
    {
        target.Clear();
        foreach (var item in items)
            target.Add(item);
    }

    private static string StateLabel(string? state) => state switch
    {
        "Choice" => "상점 / 선택",
        "Encounter" => "이벤트",
        "LevelUp" => "레벨업 (스킬 선택)",
        "Loot" => "전리품",
        "Pedestal" => "페데스탈",
        "Combat" => "전투 중",
        "PVPCombat" => "PvP 전투 중",
        "NewRun" => "새 런",
        "EndRunVictory" => "런 승리",
        "EndRunDefeat" => "런 종료",
        null => "",
        _ => state,
    };

    private static string SelectionLabel(GameSnapshot s)
    {
        if (s.State == "Pedestal" && s.Selection.Count == 0)
            return "받침대: 어느 아이템에 올릴지 (전투력 순)";
        if (s.Selection.Count == 0)
            return "지금 고를 선택지가 없습니다";
        var reroll = s.RerollCost is int cost ? $" · 리롤 {cost}G" + (s.RerollsRemaining is int left ? $" (남은 {left}회)" : "") : "";
        return $"선택지 {s.Selection.Count}개{reroll}";
    }
}
