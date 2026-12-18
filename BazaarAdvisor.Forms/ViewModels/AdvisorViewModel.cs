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
        ICardDatabase cards)
    {
        _cards = cards;
        _watcher = watcher;
        _catalogs = catalogs;
        _engine = engine;
        _presenter = presenter;
        _watcher.SnapshotChanged += snapshot =>
            Application.Current?.Dispatcher.InvokeAsync(() => Apply(snapshot));

        // 플러그인이 새 카드 그림을 저장하면 같은 상태로 다시 그려 그림을 채운다.
        images.ImagesChanged += () => Application.Current?.Dispatcher.InvokeAsync(Refresh);
    }

    /// <summary>마지막으로 받은 상태. 상태가 바뀌었다는 걸 다른 VM(타이틀바 연결 표시 등)이 알 수 있게 이벤트도 낸다.</summary>
    public GameSnapshot? Snapshot { get; private set; }

    public event Action<GameSnapshot>? SnapshotApplied;

    public ObservableCollection<BuildRow> Builds { get; } = new();
    public ObservableCollection<OptionRow> Options { get; } = new();
    public ObservableCollection<OwnedRow> Owned { get; } = new();
    public ObservableCollection<string> Notes { get; } = new();
    public ObservableCollection<string> Tips { get; } = new();
    public ObservableCollection<PlacedRow> Placement { get; } = new();
    public ObservableCollection<string> PlacementNotes { get; } = new();

    /// <summary>배치 추천에서 올리고(▲) 내리는(▼) 카드와 그 이유.</summary>
    public ObservableCollection<MoveRow> PlacementMoves { get; } = new();

    /// <summary>"30초 기준: 독 +8 · 피해 −120" — 지금 보드와 추천 보드의 카드 수치 차이.</summary>
    [ObservableProperty]
    private string _placementEffect = "";

    [ObservableProperty]
    private bool _hasPlacementEffect;

    /// <summary>보드 폭(10칸) — 배치 추천 보드를 그릴 때 쓴다.</summary>
    public double PlacementBoardWidth => RecommendationBoardSlots * PlacedRow.SlotWidth;

    private const int RecommendationBoardSlots = 10;

    /// <summary>상단 상태 줄 아래 상세 정보(안내·선택지·빌드·내 카드)를 보여 주는지. H 키로 토글한다.</summary>
    [ObservableProperty]
    private bool _isDetailVisible = true;

    [RelayCommand]
    private void ToggleDetail() => IsDetailVisible = !IsDetailVisible;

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

    private void Apply(GameSnapshot snapshot)
    {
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

        var result = _engine.Analyze(snapshot, catalog, _presenter.Name);
        Replace(Builds, result.Builds.Select(b => new BuildRow(b, ReferenceEquals(b, result.Target), _presenter)));
        Replace(Options, result.Options.Select(o => new OptionRow(o, _presenter)));
        Replace(Owned, result.Owned.Select(o => new OwnedRow(o, _presenter)));
        Replace(Notes, result.Notes);
        Replace(Tips, result.Target?.Guide.Tips ?? (IEnumerable<string>)Array.Empty<string>());
        ApplyPlacement(result.Placement);

        HasOptions = Options.Count > 0;
        HasNotes = Notes.Count > 0;
        TargetText = result.Target is null
            ? "목표 빌드: 아직 없음"
            : $"목표 빌드: {result.Target.Guide.DisplayName}  ({result.Target.Probability:P0}, 핵심 {result.Target.CoreOwned}/{result.Target.CoreTotal})";
        GuideUrl = result.Target?.Guide.Url ?? "";
        MissingText = result.MissingCore.Count == 0 ? "" : "찾아야 할 것: " + string.Join(", ", result.MissingCore);
        HasMissing = result.MissingCore.Count > 0;

        SnapshotApplied?.Invoke(snapshot);
    }

    private void ApplyPlacement(PlacementPlan plan)
    {
        var rows = new List<PlacedRow>();
        var socket = 0;
        foreach (var placed in plan.Board.OrderBy(p => p.Socket))
        {
            if (placed.Socket > socket)
                rows.Add(PlacedRow.Empty(placed.Socket - socket));
            rows.Add(new PlacedRow(placed, _presenter));
            socket = placed.Socket + placed.Width;
        }
        if (socket < RecommendationBoardSlots && rows.Count > 0)
            rows.Add(PlacedRow.Empty(RecommendationBoardSlots - socket));
        Replace(Placement, rows);

        var lines = new List<string>();
        if (plan.Unchanged)
            lines.Add("지금 배치가 가장 좋습니다.");
        if (!plan.Unchanged && plan.FromStash.Count == 0 && plan.ToStash.Count == 0)
            lines.Add("같은 아이템으로 자리만 바꾸면 됩니다.");
        PlacementSummary = string.Join("\n", lines);

        string Why(CardInfo c) => plan.Reasons.TryGetValue(c, out var r) ? r : "";
        Replace(PlacementMoves,
            plan.FromStash.Select(c => new MoveRow(true, _presenter.Name(c.DisplayName), CombatEstimate.Describe(c, _cards), Why(c)))
                .Concat(plan.ToStash.Select(c => new MoveRow(false, _presenter.Name(c.DisplayName), CombatEstimate.Describe(c, _cards), Why(c)))));

        // 지금 보드 → 추천 보드로 바꿨을 때 카드 수치(30초 전투 어림)가 어떻게 바뀌는지.
        var before = CombatEstimate.Total(Snapshot?.Board.Where(c => c.IsItem) ?? Enumerable.Empty<CardInfo>(), _cards);
        var after = CombatEstimate.Total(plan.Board.Select(p => p.Card), _cards);
        var diff = CombatEstimate.Difference(before, after);
        PlacementEffect = diff.Length == 0 ? "" : $"30초 전투 기준: {diff}";
        HasPlacementEffect = diff.Length > 0;
        Replace(PlacementNotes, plan.Notes);
        HasPlacement = plan.Board.Count > 0;
    }

    private void Clear()
    {
        Placement.Clear();
        PlacementNotes.Clear();
        HasPlacement = false;
        Builds.Clear();
        Options.Clear();
        Owned.Clear();
        Notes.Clear();
        Tips.Clear();
        HasOptions = false;
        HasMissing = false;
        TargetText = "목표 빌드: 아직 없음";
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
        if (s.Selection.Count == 0)
            return "지금 고를 선택지가 없습니다";
        var reroll = s.RerollCost is int cost ? $" · 리롤 {cost}G" + (s.RerollsRemaining is int left ? $" (남은 {left}회)" : "") : "";
        return $"선택지 {s.Selection.Count}개{reroll}";
    }
}
