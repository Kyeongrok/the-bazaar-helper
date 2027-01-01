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
        BattleLog battles,
        ChoiceLog choices)
    {
        _choices = choices;
        _cards = cards;
        _battles = battles;
        _watcher = watcher;
        _catalogs = catalogs;
        _engine = engine;
        _engine.DeferSellTransform = true;
        _presenter = presenter;
        _watcher.SnapshotChanged += snapshot =>
        {
            _battles.Observe(snapshot);
            _choices.Observe(snapshot);
            Application.Current?.Dispatcher.InvokeAsync(() => Apply(snapshot));
        };
        // 런이 끝나면 단추에 표시만 한다(창을 띄우면 게임에서 입력을 뺏는다).
        _choices.RunEnded += () => Application.Current?.Dispatcher.InvokeAsync(() => ChoiceReviewText = Lang.T("내 선택 비교 · 새 결과"));
        _battles.CardName = n => _presenter.Name(n);
        // 지면 뒤에서 회고가 끝나는 대로 오버레이 "패배 회고" 창과 앱에 띄운다(다음 전투가 시작되면 오버레이에서는 걷는다).
        _battles.LossReviewed += review => Application.Current?.Dispatcher.InvokeAsync(() =>
        {
            ReviewHeadline = review.Headline;
            ReviewDetail = string.Join("\n", review.Lines);
            HasReview = true;
            RewriteOverlay();
        });
        _battles.Recorded += battle =>
        {
            // 새 판의 첫 전투: 방금 끝난 판의 덱을 목표 빌드에 넣는다(기록이 커서 뒤에서 읽는다).
            if (battle.Day == 1)
                Task.Run(_catalogs.Reload);
            Application.Current?.Dispatcher.InvokeAsync(LoadBattles);
            StartTuning();
        };
        LoadBattles();
        // 지난번에 기록으로 맞춘 시뮬 배율을 쓰고, 켤 때 한 번 다시 맞춘다.
        SimTuner.LoadSaved();
        PowerTuner.LoadSaved();
        StartTuning();
        StartComboWatch();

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
                // 진 판에서 추천 가중치 배우기(사용자 "졌는데 … 그 전에 등장했던 것들 중에 추천할 때 가중치를 조정"):
                // 회고는 한 판에 수십 초라 한 번에 3판씩만 새로 하고, 가중치가 바뀌면 다시 계산한다.
                var (s0, c0) = (PowerWeights.Sustain, PowerWeights.Control);
                new PowerTuner(new BattleSimulator(_cards)).Tune(maxNew: 3);
                if (PowerWeights.Sustain != s0 || PowerWeights.Control != c0)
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

    /// <summary>목표 빌드에서 찾아야 할 것(그림).</summary>
    public ObservableCollection<MissingCard> MissingCards { get; } = new();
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
    [NotifyPropertyChangedFor(nameof(AppOpponentVisible), nameof(SelectionSectionVisible))]
    private bool _hasOpponent;

    /// <summary>앱 메인에 이번 상대를 보일지(설정, 기본 숨김).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(AppOpponentVisible), nameof(SelectionSectionVisible))]
    private bool _showAppOpponent;

    public bool AppOpponentVisible => HasOpponent && ShowAppOpponent;

    /// <summary>앱 메인에 선택지 추천 목록을 보일지(설정, 기본 숨김 — 게임 오버레이에 같은 내용이 나온다).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SelectionSectionVisible))]
    private bool _showAppOptions;

    /// <summary>선택지 제목 줄: 목록이나 이번 상대 중 하나라도 보일 때만.</summary>
    public bool SelectionSectionVisible => ShowAppOptions || AppOpponentVisible;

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
            CopyText = Lang.T("복사됨 ✓");
        }
        catch (Exception ex)
        {
            CopyText = Lang.T("복사 실패");
            Debug.WriteLine(ex);
        }
        _ = ResetCopyTextAsync();
    }

    private async Task ResetCopyTextAsync()
    {
        await Task.Delay(1500);
        CopyText = Lang.T("복사");
    }

    [ObservableProperty]
    private string _copyText = Lang.T("복사");

    private string Report()
    {
        var sb = new System.Text.StringBuilder();
        string Names(IEnumerable<CardInfo> cards) =>
            string.Join(" · ", cards.Select(c => _presenter.Name(c.DisplayName) + (string.IsNullOrEmpty(c.Tier) ? "" : $"({_presenter.Term(c.Tier)})")));
        sb.AppendLine(Lang.F($"[바자르 도우미] {HeroText} · {DayText} · {RecordText} · {GoldText} · {LevelText} · HP {HealthText} · {StateText} · {BuildButtonText.TrimEnd('▾', ' ')}"));
        if (Snapshot is { } s)
        {
            sb.AppendLine(Lang.T("보드: ") + Names(s.Board.Where(c => c.IsItem).OrderBy(c => c.Socket ?? 99)));
            if (s.Stash.Count > 0)
                sb.AppendLine(Lang.T("보관함: ") + Names(s.Stash));
            if (s.Skills.Count > 0)
                sb.AppendLine(Lang.T("스킬: ") + Names(s.Skills));
            // 내 아이템 전부(보드 + 보관함)의 수치: 복사본만 보고도 분석할 수 있게(사용자 요청 "인벤토리에 있는 것까지 다 복사").
            var mineAll = s.Board.Where(c => c.IsItem).OrderBy(c => c.Socket ?? 99).Select(c => (Lang.T("보드"), c))
                .Concat(s.Stash.Select(c => (Lang.T("보관함"), c))).ToList();
            string Stats(CardInfo c, bool shop)
            {
                string? At(string key, string label, double scale = 1, string unit = "") =>
                    c.Attributes.TryGetValue(key, out var v) && v != 0 ? $"{label} {v / scale:0.#}{unit}" : null;
                var stats = new[]
                {
                    At("CooldownMax", Lang.T("대기"), 1000, Lang.T("초")), At("DamageAmount", Lang.T("피해")), At("HealAmount", Lang.T("회복")),
                    At("ShieldApplyAmount", Lang.T("보호막")), At("BurnApplyAmount", Lang.T("화상")), At("PoisonApplyAmount", Lang.T("독")),
                    At("RegenApplyAmount", Lang.T("재생")), At("CritChance", Lang.T("극대화"), 1, "%"), At("Multicast", Lang.T("다중")),
                    At("AmmoMax", Lang.T("탄약")), At("HasteAmount", Lang.T("가속"), 1000, Lang.T("초")), At("SlowAmount", Lang.T("감속"), 1000, Lang.T("초")),
                    At("FreezeAmount", Lang.T("빙결"), 1000, Lang.T("초")), At("ChargeAmount", Lang.T("충전"), 1000, Lang.T("초")), At("Lifesteal", Lang.T("흡혈"), 1, "%"),
                    shop ? (c.BuyPrice is int bp ? Lang.F($"가격 {bp}G") : At("BuyPrice", Lang.T("가격"), 1, "G")) : At("SellPrice", Lang.T("판매"), 1, "G"),
                }.Where(x => x is not null && x != Lang.T("다중 1"));
                var ench = string.IsNullOrEmpty(c.Enchantment) || c.Enchantment == "None" ? "" : $" [{_presenter.Term(c.Enchantment)}]";
                var size = string.IsNullOrEmpty(c.Size) ? "" : $", {_presenter.Term(c.Size)}";
                return $"{_presenter.Name(c.DisplayName)}({_presenter.Term(c.Tier)}{size}){ench}: {string.Join(" · ", stats)}";
            }
            if (mineAll.Count > 0)
            {
                sb.AppendLine().AppendLine(Lang.T("## 내 아이템 수치"));
                foreach (var (where, c) in mineAll)
                    sb.AppendLine($"- {where} {Stats(c, shop: false)}");
            }
            // 지금 열린 상점 · 선택지의 아이템 수치(사용자 "현재 열린 상점에서 파는 물건도 같이 복사").
            var offered = s.Selection.Where(c => c.IsItem).ToList();
            if (offered.Count > 0)
            {
                sb.AppendLine().AppendLine(Lang.T("## 상점 · 선택지 아이템 수치"));
                foreach (var c in offered)
                    sb.AppendLine($"- {Stats(c, shop: true)}");
            }
        }
        if (HasPlacement)
        {
            sb.AppendLine().AppendLine(Lang.T("## 배치 추천"));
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
            string ByCard(BattleResult r) => string.Join(", ", r.AllDamageByCard.OrderByDescending(k => k.Value)
                .Where(k => k.Value >= 0.5).Select(k => $"{_presenter.Name(k.Key)} {k.Value:0}"));
            if (_lastPlan?.Current is { } cur && cur.AllDamageByCard.Count > 0)
                sb.AppendLine(Lang.F($"카드별 {cur.Seconds}초 피해(지금, 전투력 {cur.Power:0}): {ByCard(cur)}"));
            if (_lastPlan is { Unchanged: false, Planned: { } next } && next.AllDamageByCard.Count > 0)
                sb.AppendLine(Lang.F($"카드별 {next.Seconds}초 피해(추천, 전투력 {next.Power:0}): {ByCard(next)}"));
            if (_lastPlan?.Contribution is { Count: > 0 } contrib)
                sb.AppendLine(Lang.T("카드별 기여(빼면 전투력): ") + string.Join(", ", contrib.OrderByDescending(k => k.Value)
                    .Select(k => $"{_presenter.Name(k.Key)} {-k.Value:+0;-0;0}")));
        }
        if (Options.Count > 0)
        {
            sb.AppendLine().AppendLine($"## {SelectionTitle}");
            if (RerollText.Length > 0)
                sb.AppendLine(RerollText);
            foreach (var o in Options)
            {
                var meta = string.Join(" ", new[] { o.TierText, o.PriceText }.Where(x => x.Length > 0));
                sb.AppendLine($"{o.RankText}. {o.Name}" + (meta.Length > 0 ? $" ({meta})" : "") + $" — {o.VerdictText} {o.ScoreText}");
                foreach (var line in o.ReasonsText.Split('\n', StringSplitOptions.RemoveEmptyEntries))
                    sb.AppendLine("   " + line);
                if (o.HasLoot)
                    sb.AppendLine(Lang.F($"   전리품: {o.LootName} {o.LootText}"));
            }
        }
        if (HasOpponent)
        {
            sb.AppendLine().AppendLine($"## {OpponentTitle}");
            if (OpponentHeadline.Length > 0)
                sb.AppendLine(OpponentHeadline);
            if (OpponentBoard.Count > 0)
                sb.AppendLine(Lang.T("상대 보드: ") + string.Join(" · ", OpponentBoard.Where(r => !r.IsEmpty).Select(r => r.Name)));
            if (OpponentDetail.Length > 0)
                sb.AppendLine(OpponentDetail);
        }
        if (SellItems.Count > 0)
            sb.AppendLine().AppendLine(Lang.T("팔아도 되는 것: ") + string.Join(", ", SellItems.Select(r => $"{r.Name}({r.WhereText})")));
        if (Notes.Count > 0 || _sellNotes.Count > 0)
        {
            sb.AppendLine().AppendLine(Lang.T("## 메모"));
            foreach (var n in Notes.Concat(_sellNotes))
                sb.AppendLine("- " + n);
        }
        if (HasTimings)
            sb.AppendLine().AppendLine(Lang.T("## 연산 시간 ") + TimingSummary).AppendLine(TimingText);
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
    private readonly ChoiceLog _choices;

    /// <summary>메인 창 배치 추천 영역을 펼칠지(기본 접힘, 제목 옆 ▸/▾ 로 켜고 끔 · 설정에 저장).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(MainPlacementArrow))]
    private bool _isMainPlacementVisible;

    public string MainPlacementArrow => IsMainPlacementVisible ? Lang.T("▾ 접기") : Lang.T("▸ 펼치기");

    /// <summary>펼침이 바뀌면 설정에 저장한다(MainWindowViewModel 이 단다).</summary>
    public System.Action<bool>? MainPlacementChanged { get; set; }

    partial void OnIsMainPlacementVisibleChanged(bool value) => MainPlacementChanged?.Invoke(value);

    [RelayCommand]
    private void ToggleMainPlacement() => IsMainPlacementVisible = !IsMainPlacementVisible;

    /// <summary>분석 단계별 시간(메인 창 "연산 시간", 기본 접힘).</summary>
    [ObservableProperty]
    private string _timingText = "";

    [ObservableProperty]
    private bool _hasTimings;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(TimingButtonText))]
    private bool _isTimingVisible;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(TimingButtonText))]
    private string _timingSummary = "";

    public string TimingButtonText => Lang.F($"{(IsTimingVisible ? "▾" : "▸")} 연산 시간 {TimingSummary}");

    [RelayCommand]
    private void ToggleTiming() => IsTimingVisible = !IsTimingVisible;

    private void ApplyTimings(IReadOnlyList<PhaseTiming> timings, long forecastMs, long forecastRuns)
    {
        HasTimings = timings.Count > 0;
        if (!HasTimings)
            return;
        var total = timings[0];
        var allRuns = total.Runs + forecastRuns;
        var allFresh = allRuns - total.Hits - _forecastHits;
        TimingSummary = Lang.F($"{(total.Milliseconds + forecastMs) / 1000.0:0.0}초 · 시뮬 {allRuns:N0}번 (새로 계산 {allFresh:N0} · 저장된 결과 {allRuns - allFresh:N0})") +
                        (_sellTransformMs > 0 ? Lang.F($" (+ 나중에 {_sellTransformMs / 1000.0:0.0}초)") : "");
        var rows = timings.Skip(1).Append(new PhaseTiming(Lang.T("이번 상대 예측"), forecastMs, forecastRuns, _forecastHits))
            .Append(new PhaseTiming(Lang.T("팔아서 바꾸기 메모(나중에)"), _sellTransformMs, _sellTransformRuns, _sellTransformHits))
            .Where(t => t.Milliseconds >= 1 || t.Runs > 0)
            // 같은 이름(자리 순서 찾기가 두 번 등)은 합친다.
            .GroupBy(t => t.Name).Select(g => new PhaseTiming(g.Key, g.Sum(t => t.Milliseconds), g.Sum(t => t.Runs), g.Sum(t => t.Hits)))
            .ToList();
        if (rows.Count == 0)
            return;
        var width = rows.Max(r => r.Name.Length);
        // 큰 단계는 시간 순, "배치 · …" 세부는 "배치 추천" 바로 아래에(예전엔 맨 뒤 다른 단계 사이에 섞였다).
        bool Sub(PhaseTiming r) => r.Name.StartsWith(Lang.T("배치 ·"), StringComparison.Ordinal);
        var ordered = new List<PhaseTiming>();
        foreach (var r in rows.Where(r => !Sub(r)).OrderByDescending(r => r.Milliseconds))
        {
            ordered.Add(r);
            if (r.Name == Lang.T("배치 추천"))
                ordered.AddRange(rows.Where(Sub).OrderByDescending(x => x.Milliseconds));
        }
        TimingText = string.Join("\n", ordered
            .Select(r =>
            {
                var share = total.Milliseconds > 0 ? 100.0 * r.Milliseconds / (total.Milliseconds + forecastMs) : 0;
                var name = r.Name.StartsWith(Lang.T("배치 ·"), StringComparison.Ordinal) ? "  └ " + r.Name[Lang.T("배치 · ").Length..] : r.Name;
                return Lang.F($"{name.PadRight(width + 2)} {r.Milliseconds / 1000.0,6:0.00}초 {share,4:0}%  시뮬 {r.Runs,6:N0}  새로 {r.Fresh,6:N0}");
            }));
    }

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
    public double OverlayBorderWidth { get; set; } = 3;
    public string OverlayBorderBest { get; set; } = "#40BF59";
    public string OverlayBorderChange { get; set; } = "#FF9926";
    public Dictionary<string, double> OverlayPanelOpacity { get; set; } = new();
    public bool OverlayBadges { get; set; } = true;
    public bool OverlayMoves { get; set; } = true;
    public bool OverlayBottomLine { get; set; }

    /// <summary>게임 안 단축키를 쓸지(끄면 오버레이 파일에 "#hotkeys 0" — 플러그인이 키를 무시).</summary>
    public bool GameHotkeys { get; set; } = true;

    /// <summary>런 시작 모드(AppSettings.StartPlayMode) — 플러그인이 메인 메뉴에서 골라 둔다.</summary>
    public string StartPlayMode { get; set; } = "";

    /// <summary>추천 진행 횟수(AppSettings.AutoStepCount).</summary>
    public int AutoStepCount { get; set; } = 3;

    /// <summary>설정의 단축키 지정(동작 id → [주, 보조]).</summary>
    public Dictionary<string, string[]>? HotkeyBindings { get; set; }
    public bool OverlayOptionsPanel { get; set; } = true;

    /// <summary>상단 줄에서 보일 항목(설정에서 끔).</summary>
    public HeaderItems Header { get; } = new();
    public bool OverlayPlacementPanel { get; set; } = true;
    public bool OverlayOpponentPanel { get; set; } = true;
    public bool OverlayBuildPanel { get; set; } = true;
    public bool OverlayReviewPanel { get; set; } = true;

    private List<(OptionAdvice Advice, OptionRow Row)> _overlayOptions = new();

    /// <summary>설정이 바뀌었을 때 마지막 내용으로 오버레이 파일을 다시 쓴다.</summary>
    public void RewriteOverlay() => WriteOverlay(_overlayOptions);

    /// <summary>
    /// 계산 상태: "" = 쉼, "wait" = 자리 옮기기가 끝나길 기다림(2초), "sim" = 추천 계산 · 시뮬레이션 중.
    /// 앱 "배치 추천" 제목 옆과 오버레이 배치 창 제목 옆에 아이콘으로(사용자 "연산중인지 시뮬레이션중인지 아이콘").
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(BusyIcon), nameof(BusyTip), nameof(IsBusy))]
    private string _busyState = "";

    public bool IsBusy => BusyState.Length > 0;
    public string BusyIcon => BusyState == "sim" ? "⟳" : BusyState == "wait" ? "⏸" : "";
    public string BusyTip => BusyState == "sim" ? (BusyDetail.Length > 0 ? BusyDetail : Lang.T("추천 계산 · 시뮬레이션 중")) : BusyState == "wait" ? Lang.T("자리 옮기기가 끝나길 기다리는 중 (2초 뒤 계산)") : "";

    /// <summary>계산 중 상세(지금 단계 · 보는 항목 · 경과 · 끝난 단계). 앱 아이콘 툴팁과 오버레이 "계산 중"을 누르면 보이는 내용.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(BusyTip))]
    private string _busyDetail = "";

    private System.Windows.Threading.DispatcherTimer? _busyTimer;
    private static readonly string BusyPath = Path.Combine(GamePaths.AdvisorData, "overlay-busy.txt");
    private string? _lastBusyFile;

    /// <summary>계산하는 동안 0.3초마다 지금 단계를 읽어 앱 툴팁과 오버레이용 작은 파일(overlay-busy.txt)에 쓴다(사용자 "뭐 계산중인지 나오게").</summary>
    private void PollBusy()
    {
        var status = AnalysisTimer.Current;
        string head = "", detail = "";
        if (BusyState == "sim" && status is not null)
        {
            static string Short(string name) => name.StartsWith(Lang.T("배치 · "), StringComparison.Ordinal) ? name[Lang.T("배치 · ").Length..] : name;
            head = status.Path.Count > 0 ? Short(status.Path[^1]) : Lang.T("준비");
            var lines = new List<string>
            {
                Lang.F($"단계: {(status.Path.Count > 0 ? string.Join(" › ", status.Path.Select(Short)) : Lang.T("준비"))}"),
            };
            if (status.Note.Length > 0)
                lines.Add(Lang.F($"항목: {status.Note}"));
            lines.Add(Lang.F($"경과 {status.Seconds:0.0}초 · 시뮬 {status.Runs:N0}번"));
            var done = status.Done.Where(d => d.Milliseconds >= 50).OrderByDescending(d => d.Milliseconds).Take(5).ToList();
            if (done.Count > 0)
            {
                lines.Add(Lang.T("끝난 단계(오래 걸린 순):"));
                lines.AddRange(done.Select(d => Lang.F($"  {Short(d.Name)} {d.Milliseconds / 1000.0:0.0}초 · 시뮬 {d.Runs:N0} (새로 {d.Fresh:N0})")));
            }
            detail = string.Join("\n", lines);
        }
        BusyDetail = detail;
        var text = detail.Length == 0 ? "" : head + "\t" + detail.Replace("\t", " ").Replace('\n', '\u001E');
        if (text == _lastBusyFile)
            return;
        if (WriteShared(BusyPath, text))
            _lastBusyFile = text;
    }

    /// <summary>
    /// 플러그인이 읽는 파일을 통째로 바꿔 쓴다. 플러그인이 마침 읽는 중이라 실패하면 잠깐씩 기다리며 몇 번 더 해 본다:
    /// 예전엔 "다음 갱신 때"로 미뤘는데, 계산이 끝나 "#busy" 를 지우는 쓰기가 실패하면 다음 갱신이 오지 않아
    /// 오버레이에 "계산 중"이 계속 남았다(사용자 "과거 상대 붙기는 금방 끝나는데 계속 돌아가는 것처럼 보이지").
    /// </summary>
    private static bool WriteShared(string path, string text)
    {
        try
        {
            Directory.CreateDirectory(GamePaths.AdvisorData);
        }
        catch (IOException)
        {
            return false;
        }
        var tmp = path + ".tmp";
        for (var attempt = 0; attempt < 8; attempt++)
        {
            try
            {
                File.WriteAllText(tmp, text, new System.Text.UTF8Encoding(false));
                File.Move(tmp, path, overwrite: true);
                return true;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Thread.Sleep(25);
            }
        }
        return false;
    }

    private string _rerollBest = "";
    private string _rerollBlocked = "";
    private bool _exitBest;
    private int _busyCount;
    private bool _busyWaiting;

    private void UpdateBusy()
    {
        var state = _busyCount > 0 ? "sim" : _busyWaiting ? "wait" : "";
        if (state == BusyState)
            return;
        BusyState = state;
        if (state == "sim")
        {
            _busyTimer ??= new System.Windows.Threading.DispatcherTimer(TimeSpan.FromSeconds(0.3), System.Windows.Threading.DispatcherPriority.Background, (_, _) => PollBusy(), Application.Current.Dispatcher);
            _busyTimer.Start();
        }
        else
            _busyTimer?.Stop();
        PollBusy();
        RewriteOverlay();
    }

    private static readonly string OverlayPath = Path.Combine(GamePaths.AdvisorData, "overlay.txt");
    /// <summary>지금 보이는 선택지가 간단한 순위(배치 · 승률을 보기 전)인지.</summary>
    private bool _previewing;
    private string? _lastOverlay;
    private string _overlaySummary = "";
    private string _overlaySummary2 = "";
    private string _mineIds = "";

    /// <summary>게임 화면의 내 카드 위 배치 배지("→ 3번째", "보관함 → 2번째", "↓ 보관함으로"). 오버레이 한 줄 형식.</summary>
    private List<string> _moveLines = new();
    private PlacementPlan? _lastPlan;

    /// <summary>
    /// 플레이어와 싸운 뒤 화면(다시보기 · 계속): 배치 추천(카드 배지 · 버튼 · 창)을 띄우지 않는다. 몬스터와 싸운 뒤에는 띄운다
    /// (사용자 "몬스터와 전투 후에는 배치 추천이 돌 수도 있는데 플레이어와 전투 후에는 안나와야해").
    /// </summary>
    private bool AfterPlayerFight => Snapshot is { InPostCombat: true } s &&
        (s.State == "PVPCombat" || (s.State != "Combat" && s.Opponent?.Hero is { Length: > 0 } hero && !string.Equals(hero, "Common", StringComparison.OrdinalIgnoreCase)));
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
            // 전투 중(플레이어 · NPC)에는 자리를 못 바꾸므로 "→ N번째" 배지를 띄우지 않는다.
            if (OverlayMoves && Snapshot?.InCombat != true && !AfterPlayerFight)
                lines = lines.Concat(_moveLines.Where(l => !taken.Contains(l.Split('\t')[0])));
            // 팔기 배지(사용자 "상점 들어가면 가장 팔아도 되는 것 표시", "보관함 열면 팔 것 추천"):
            // 보관함의 팔아도 되는 것은 언제나(보관함을 열면 보인다), 보드의 것은 상점에서 1순위 하나만. 배치 배지가 달린 카드는 그것을 둔다.
            if (Snapshot is { InCombat: false } now)
            {
                var shopOpen = now.State == "Choice" && now.Selection.Any(c => c.IsItem && (c.BuyPrice ?? 0) > 0);
                var stashIds = now.Stash.Select(c => c.Id).Where(id => id is not null).ToHashSet();
                for (var i = 0; i < _sellOrder.Count; i++)
                {
                    var sellId = _sellOrder[i];
                    if (taken.Contains(sellId) || (OverlayMoves && _moveLines.Any(l => l.Split('\t')[0] == sellId)))
                        continue;
                    if (!stashIds.Contains(sellId) && !(shopOpen && i == 0))
                        continue;
                    // "$ 1순위"만(사용자 "팔기, 몇 골드는 표시하지 마 어차피 알아").
                    var label = Lang.F($"$ {i + 1}순위");
                    lines = lines.Append(string.Join("\t", sellId, label, "", i == 0 ? "#B08800" : "#7A6A2A", "", ""));
                }
            }
            // 보드 옆 "추천대로 배치" 버튼: 같은 아이템으로 순서만 바꿀 때 추천 순서(카드 InstanceId, 왼쪽부터)를 넘긴다
            // (사용자 "보드 한쪽에 버튼 있어서 누르면 추천대로 배열되게"). 보관함을 오가는 추천도: 추천 보드에 없는 보드 아이템은
            // 보관함으로, 보관함에서 올 것은 보드로 — 플러그인이 목록만 보고 정한다(사용자 "보관함 연 상태에서도 추천대로 배치").
            if (Snapshot?.InCombat != true && !AfterPlayerFight && _moveLines.Count > 0 && _lastPlan is { Unchanged: false } arrangePlan &&
                arrangePlan.Board.Count >= 2 && arrangePlan.Board.All(b => !string.IsNullOrEmpty(b.Card.Id)))
                lines = lines.Append("#arrange\t" + string.Join("\t", arrangePlan.Board.OrderBy(b => b.Socket).Select(b => b.Card.Id!)));
        }
        // 배지 · 창 모양(배경 불투명도, 배지 위치).
        if (ShowGameOverlay)
            lines = lines.Append(string.Join("\t", "#style",
                Math.Clamp(OverlayOpacity, 0.1, 1).ToString("0.00", System.Globalization.CultureInfo.InvariantCulture), OverlayPosition,
                Math.Clamp(OverlayFontScale, 0.6, 2).ToString("0.00", System.Globalization.CultureInfo.InvariantCulture),
                Math.Clamp(OverlayBoardScale, 1, 3).ToString("0.00", System.Globalization.CultureInfo.InvariantCulture),
                Math.Clamp(OverlayBorderWidth, 0, 10).ToString("0.0", System.Globalization.CultureInfo.InvariantCulture),
                OverlayBorderBest, OverlayBorderChange,
                // 창별 배경 불투명도 "options=0.40;placement=0.00"(상대 창 값은 몬스터 체력 곡선 창에도).
                string.Join(";", OverlayPanelOpacity.SelectMany(kv => kv.Key == "opponent" ? new[] { kv, new KeyValuePair<string, double>("fights", kv.Value) } : new[] { kv })
                    .Select(kv => kv.Key + "=" + Math.Clamp(kv.Value, 0, 1).ToString("0.00", System.Globalization.CultureInfo.InvariantCulture)))));
        // 배치 추천 창의 그림: 추천 보드를 왼쪽부터 "그림 경로|이름|칸 수|표시(옮김·보관함에서)".
        if (ShowGameOverlay && OverlayPlacementPanel && !AfterPlayerFight && _lastPlan is { Board.Count: > 0 } boardPlan)
            lines = lines.Append(string.Join("\t", new[] { "#board" }.Concat(boardPlan.Board.OrderBy(b => b.Socket).Select(b =>
                string.Join("|",
                    _presenter.ImagePath(b.Card.ArtKey, b.Card.Name) ?? "",
                    Clean(_presenter.Name(b.Card.DisplayName)).Replace('|', ' '),
                    Math.Max(1, b.Width),
                    b.FromStash ? "up" : b.Moved ? "move" : "")))));
        // 배치 창 상태: 지금이 가장 좋음(best) / 바꾸면 좋아짐(change), 30초 총 피해 지금 → 추천.
        if (ShowGameOverlay && OverlayPlacementPanel && !AfterPlayerFight && _lastPlan is { Board.Count: > 0, Current: { } nowRun } infoPlan)
        {
            var nextRun = infoPlan.Planned ?? nowRun;
            var change = !infoPlan.Unchanged && infoPlan.Planned is not null;
            var diff = nextRun.TotalDamage - nowRun.TotalDamage;
            var infoText = change
                ? Lang.F($"{nowRun.Seconds}초 총 피해 {nowRun.TotalDamage:N0} → {nextRun.TotalDamage:N0} ({Pct(nowRun.TotalDamage, nextRun.TotalDamage)})")
                : Lang.F($"{nowRun.Seconds}초 {BattleSummary(nowRun)}");
            // 바꾸면: 추천 배치의 내역(피해 종류 · 버티기 …)도 같이.
            if (change)
                infoText += Lang.F($" · 추천 배치: {BattleSummary(nextRun)}");
            lines = lines.Append(string.Join("\t", "#boardinfo", change ? "change" : "best", infoText));
            // 새 플러그인: 머리줄과 내역(게임 키워드 아이콘 · 색으로 그림)을 따로.
            // 전투가 30초까지 가는 일은 드물어 10 · 20 · 30초 누적 피해를 같이(바꾸면 지금 → 추천).
            static double At(BattleResult r, int sec) =>
                r.DamageBySecond.Count > sec ? r.DamageBySecond[sec] : r.TotalDamage;
            var head = Lang.T("총 피해 ") + string.Join(" · ", new[] { 10, 20, 30 }.Select(sec =>
            {
                var a = sec == 30 ? nowRun.TotalDamage : At(nowRun, sec);
                if (!change)
                    return Lang.F($"{sec}초 {a:N0}");
                var b = sec == 30 ? nextRun.TotalDamage : At(nextRun, sec);
                return Lang.F($"{sec}초 {a:N0}→{b:N0}({Pct(a, b)})");
            }));
            lines = lines.Append(string.Join("\t", "#boardhead", head));
            // 누적 피해 선그래프(0~30초, 1초마다): 지금 · 추천(바꿀 때만).
            static string Curve(BattleResult r) => string.Join(",", Enumerable.Range(0, 31).Select(sec =>
                (sec == 30 ? r.TotalDamage : r.DamageBySecond.Count > sec ? r.DamageBySecond[sec] : r.TotalDamage).ToString("0", System.Globalization.CultureInfo.InvariantCulture)));
            lines = lines.Append(change
                ? string.Join("\t", "#boardcurve", Lang.T("지금|#9DA5AE|") + Curve(nowRun), Lang.T("추천|#FFB454|") + Curve(nextRun))
                : string.Join("\t", "#boardcurve", Lang.T("지금|#7EE787|") + Curve(nowRun)));
            // 바꾸면: 지금 보드도 그림 · 내역으로 같이 보내 나란히 비교하게(추천 내역 값엔 지금 대비 차이).
            if (change && Snapshot is { } now)
            {
                lines = lines.Append(string.Join("\t", new[] { "#boardnow" }.Concat(now.Board.Where(c => c.IsItem).OrderBy(c => c.Socket ?? 99).Select(c =>
                    string.Join("|",
                        _presenter.ImagePath(c.ArtKey, c.Name) ?? "",
                        Clean(_presenter.Name(c.DisplayName)).Replace('|', ' '),
                        Math.Max(1, RecommendationEngineWidth(c.Size)),
                        "")))));
                lines = lines.Append(string.Join("\t", new[] { "#boardstatsnow" }.Concat(BattleStats(nowRun))));
                lines = lines.Append(string.Join("\t", new[] { "#boardstats" }.Concat(BattleStats(nextRun, nowRun))));
            }
            else
                lines = lines.Append(string.Join("\t", new[] { "#boardstats" }.Concat(BattleStats(nextRun))));
        }
        // 목표 빌드 1~5위(사용자 "목표빌드 가능성 있는 것 순으로 1~5위까지 … 핵심아이템 이미지는 더 작게"): 빌드마다 한 줄, 핵심 아이템 그림(가진 것은 "보유").
        if (ShowGameOverlay && OverlayBuildPanel && PlacementBuildText.Length > 0)
            lines = lines.Concat(_buildIcons);
        if (_sellOrder.Count > 0)
            lines = lines.Append(string.Join("\t", new[] { "#sellorder" }.Concat(_sellOrder)));
        // 골드가 모자란 1순위: 먼저 팔 보관함 물건들.
        if (_fundOrder.Count > 0)
            lines = lines.Append(string.Join("\t", new[] { "#fund" }.Concat(_fundOrder)));
        if (_fallbackOrder.Count > 0)
            lines = lines.Append(string.Join("\t", new[] { "#fallback" }.Concat(_fallbackOrder)));
        if (_roomOrder.Count > 0)
            lines = lines.Append(string.Join("\t", new[] { "#roomorder", FormattableString.Invariant($"budget={_roomBudget:0.###}") }.Concat(_roomOrder)));
        // 배치 창 복사 아이콘이 클립보드에 넣을 보고서(앱 "복사"와 같은 글, 줄바꿈은 \u001F).
        if (ShowGameOverlay && (OverlayPlacementPanel || OverlayOptionsPanel))
        {
            try
            {
                lines = lines.Append("#copy\t" + Report().Replace("\r", "").Replace('\n', '\u001F').Replace('\t', ' '));
            }
            catch
            {
                // 보고서를 못 만들면 아이콘만 안 보인다.
            }
        }
        // 선택지(상인 · 이벤트)마다 그 아래 나올 만한 것 그림 줄: 볼 확률 높은 순, "+전투력 · 확률".
        if (ShowGameOverlay && OverlayOptionsPanel)
            foreach (var (advice, row) in options.OrderBy(o => o.Advice.Rank))
            {
                if (advice.Offers.Count == 0)
                    continue;
                var cells = string.Join("\t", advice.Offers.Select(x =>
                    string.Join("|", _presenter.ImagePath(x.ArtKey, x.Name) ?? "", _presenter.Name(x.Name).Replace('|', ' ').Replace('\t', ' '),
                        SkillCell(x.Name) ? 2 : Math.Max(1, RecommendationEngineWidth(x.Size)), $"+{x.Gain:N0} · {x.Chance:P0}", SkillCell(x.Name) ? "s" : "")));
                lines = lines.Append(Lang.F($"#icons\toptions#{advice.Rank}\t{advice.Rank}. {Clean(row.Name)} — 나올 만한 것 (볼 확률 순)\t") + cells);
            }
        // 간단한 추천이 보이는 동안은 계산이 막 끝난 순간에도 "계산 중": 자동 진행이 자세한 순위 전에 누르지 않게.
        if (BusyState.Length > 0 || _previewing || _oddsPending)
            lines = lines.Append("#busy\t" + (BusyState.Length > 0 ? BusyState : "sim"));
        if (ShowGameOverlay && _rerollBest.Length > 0)
            lines = lines.Append("#rerollbest\t" + _rerollBest);
        if (ShowGameOverlay && _rerollBlocked.Length > 0)
            lines = lines.Append("#rerollno\t" + _rerollBlocked);
        if (ShowGameOverlay && _comboStatus.Length > 0)
            lines = lines.Append(string.Join("\t", new[] { "#combo", _comboStatus, Clean(_comboText), (_comboPicked + 1).ToString() }.Concat(_comboChoices.Select(ComboCell))));
        if (ShowGameOverlay && _exitBest)
            lines = lines.Append("#exitbest");
        lines = lines.Append("#autosteps\t" + Math.Clamp(AutoStepCount, 1, 500));
        // 플러그인이 그리는 글(버튼 · 머리글)의 언어.
        lines = lines.Append("#lang\t" + Lang.Current);
        if (StartPlayMode.Length > 0)
            lines = lines.Append("#playmode\t" + StartPlayMode);
        if (!GameHotkeys)
            lines = lines.Append("#hotkeys\t0");
        else
            lines = lines.Append(BazaarAdvisor.Forms.GameHotkeys.OverlayLine(HotkeyBindings));
        if (ShowGameOverlay && _rerollIcons.Length > 0)
            lines = lines.Append("#reroll\t" + _rerollIcons);
        if (ShowGameOverlay && OverlayBottomLine && _overlaySummary.Length > 0)
            lines = lines.Append(string.Join("\t", "#summary", Clean(_overlaySummary), AfterPlayerFight ? "" : Clean(_overlaySummary2)));
        // 이번 상대 창: 양쪽 남은 체력(%) 선그래프 — 먼저 쓰러지는 쪽 + 2초까지(최소 10초, 최대 60초).
        if (HasOpponent && _opponentFight is { } fc && fc.MyLife.Count > 1 && fc.TheirLife.Count > 1)
        {
            var end = (int)Math.Clamp(Math.Min(fc.MyLife.Count, fc.TheirLife.Count) - 1 + 2, 10, 60);
            string Life(IReadOnlyList<double> life) => string.Join(",", Enumerable.Range(0, end + 1).Select(s =>
                (100 * (s < life.Count ? life[s] : life[^1])).ToString("0", System.Globalization.CultureInfo.InvariantCulture)));
            lines = lines.Append(string.Join("\t", "#oppcurve", Lang.T("내 체력|#58A6FF|") + Life(fc.MyLife), Lang.T("상대 체력|#F85149|") + Life(fc.TheirLife)));
        }
        // 몬스터 고르기: 후보마다 양쪽 체력 곡선(사용자 "몬스터 선택하는 경우 NPC랑 전투 전에 이 그래프 나오면 좋겠는데").
        // "#fightcurve \t 머리글 \t 내 체력|색|값 \t 상대 체력|색|값", 순위 순.
        if (ShowGameOverlay && OverlayOpponentPanel && !HasOpponent && Snapshot?.InCombat != true)
            foreach (var (advice, row) in options.Where(o => o.Advice.Fight is { MyLife.Count: > 1, TheirLife.Count: > 1 }).OrderBy(o => o.Advice.Rank))
            {
                var f = advice.Fight!;
                var end = (int)Math.Clamp(Math.Min(f.MyLife.Count, f.TheirLife.Count) - 1 + 2, 10, 60);
                string Life(IReadOnlyList<double> life) => string.Join(",", Enumerable.Range(0, end + 1).Select(s =>
                    (100 * (s < life.Count ? life[s] : life[^1])).ToString("0", System.Globalization.CultureInfo.InvariantCulture)));
                var color = f.Close ? "#E3B341" : f.Win switch { true => "#3FB950", false => "#F85149", _ => "#E3B341" };
                lines = lines.Append(string.Join("\t", "#fightcurve",
                    // 머리글은 짧게(사용자 "이김 몇 초까지만"): "이김 16초" · "짐 8초" · "결판 안 남".
                    Clean($"{advice.Rank}. {row.Name}  <color={color}>{f.Win switch { true when f.Close => Lang.F($"접전 {f.WinChance * 100:0}% ({f.MyKill:0.0}초 vs {f.TheirKill:0.0}초)"), true => Lang.F($"이김 {Math.Ceiling(f.MyKill ?? 0):0}초"), false => Lang.F($"짐 {Math.Ceiling(f.TheirKill ?? 0):0}초"), _ => Lang.T("결판 안 남") }}</color>"),
                    Lang.T("내 체력|#58A6FF|") + Life(f.MyLife), Lang.T("상대 체력|#F85149|") + Life(f.TheirLife)));
            }
        // 게임 화면 좌우 빈 곳에 띄울 창(플러그인이 끌어서 옮길 수 있게 그린다): "#panel \t 키 \t 제목 \t 줄 \t 줄 …".
        if (ShowGameOverlay)
            lines = lines.Concat(OverlayPanels(options).Where(p => p.Key switch
            {
                "options" => OverlayOptionsPanel,
                "placement" => OverlayPlacementPanel && !AfterPlayerFight && _lastPlan is { Board.Count: > 0 },
                "opponent" or "fights" => OverlayOpponentPanel,
                "build" => OverlayBuildPanel,
                "review" => OverlayReviewPanel,
                _ => true,
            }).Select(p =>
                string.Join("\t", new[] { "#panel", p.Key, Clean(p.Title) }.Concat(p.Lines.Where(l => l.Length > 0).Select(Clean)))));
        if (ShowGameOverlay && _sellAction.Length > 0 && _sellNotes.Count > 0 && Snapshot?.InCombat != true)
            lines = lines.Append(_sellAction);
        if (ShowGameOverlay && _sellNotes.Count > 0 && Snapshot?.InCombat != true)
            lines = lines.Concat(SellIconRows());
        // 촉매 추천을 아직 계산 중: 자동 진행이 이것을 못 보고 다음 선택으로 넘어가지 않게 잠깐 기다리게 한다.
        if (_sellPending)
            lines = lines.Append("#sellpending");
        // 보관함이 열리면 플러그인이 상점·선택지 배지를 숨기고 내 카드(보드·보관함) 배지만 남긴다.
        if (ShowGameOverlay && _stashIds.Length > 0)
            lines = lines.Append("#stash\t" + _stashIds);
        // 내 카드 목록은 보관함이 비어도 보낸다: 받침대에 올릴 수 있는지를 이것으로 안다(24판 3일차, 빈 보관함에서 받침대에 멈춤).
        if (ShowGameOverlay && _mineIds.Length > 0)
            lines = lines.Append("#mine\t" + _mineIds);
        var text = string.Join("\n", lines);
        if (text == _lastOverlay)
            return;
        if (WriteShared(OverlayPath, text))
            _lastOverlay = text;

        static string Clean(string value) => value.Replace('\t', ' ').Replace('\n', ' ').Replace('\r', ' ');
    }

    /// <summary>게임 화면 좌우에 띄울 창들: 선택지 추천, 배치, 이번 상대.</summary>
    private IEnumerable<(string Key, string Title, List<string> Lines)> OverlayPanels(IEnumerable<(OptionAdvice Advice, OptionRow Row)> options)
    {
        if (Snapshot is { AtMenu: true, InRun: false, HeroLabel.Length: > 0 } menu)
        {
            yield return ("hero", Lang.F($"선택한 캐릭터: {menu.HeroLabel}"), _heroLines);
            yield break;
        }
        // "패스" 후보는 나에게 의미가 없어 뺀다(맨 위 하나는 남김) — 대신 "오늘 나오면 좋은 것" 그림을 보여 준다.
        var ranked = options.OrderBy(o => o.Advice.Rank).ToList();
        var picks = ranked.Where((o, i) => i == 0 || o.Row.VerdictText != Lang.T("패스")).Take(6).Select(o =>
        {
            var why = o.Advice.Reasons.FirstOrDefault() ?? "";
            if (why.Length > 60)
                why = why[..60] + "…";
            // 판정 색(추천 초록 · 보통 노랑 · 낮음 회색): 플러그인이 <color> 태그로 칠한다. 어두운 배경에서 보이게 밝은 색으로.
            var verdict = o.Row.VerdictText;
            var color = verdict == Lang.T("추천") ? "#3FB950"
                : verdict == Lang.T("보통") ? "#E3B341"
                : verdict == Lang.T("낮음") ? "#9DA5AE"
                : verdict == Lang.T("패스") ? "#8B949E"
                : o.Row.VerdictBrush;
            static string Plain(string t) => t.Replace("<", "‹").Replace(">", "›");
            // 스킬은 이름 대신 둥근 아이콘(사용자 "스킬 이름 대신 아이콘으로, 동그라미로 감싼"): "\u0002그림\u0003이름\u0002" 를 줄 앞에,
            // 플러그인이 그 자리에 그림을 그리고 마우스를 올리면 이름을 보인다.
            // 그림에 마우스를 올리면 효과까지(사용자 "마우스오버시 효과 나오게"). 플러그인이 이 자리의 줄바꿈은 풀지 않아 한 문단으로 잇는다.
            string Tip(CardInfo c)
            {
                var parts = Plain(Describe(c)).Replace("\r", "").Replace('\t', ' ').Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                return parts.Length < 2 ? string.Concat(parts) : $"{parts[0]} — {string.Join(" / ", parts.Skip(1))}";
            }
            var card = o.Advice.Card;
            var skillIcon = card.IsSkill && _presenter.ImagePath(card.ArtKey, card.DisplayName) is { Length: > 0 } sp
                ? $"\u0002{sp}\u0003{Tip(card)}\u0002" : null;
            // 아이템이면 그 그림, 전투면 전리품(아이템 · 스킬) 그림을 줄 앞에: 접힌 창에도 보인다(사용자 "여기 아이콘까지 나오게 해줘 스킬이던 아이템이던"). 이름은 그대로 둔다.
            var shown = card.IsItem ? card : o.Advice.Loot;
            var frontIcon = skillIcon ?? (shown is not null && _presenter.ImagePath(shown.ArtKey, shown.DisplayName) is { Length: > 0 } lp
                ? $"\u0002{lp}\u0003{(card.IsItem ? "" : Lang.T("전리품 "))}{Tip(shown)}\u0002" : "");
            return $"{frontIcon}{o.Advice.Rank}. {(skillIcon is null ? Plain(o.Row.Name) : "")}  <color={color}><b>[{o.Row.VerdictText} {o.Row.ScoreText}]</b></color>" +
                   (why.Length > 0 ? $"  {Plain(why)}" : "") +
                   // 전투 선택지면 전리품(이기면 무작위 1장)도 한 줄 더.
                   (o.Row.HasLoot ? Lang.F($"\n    전리품 <color=#E3B341>{Plain(o.Row.LootName)}</color> <color=#7EE787>{Plain(o.Row.LootText)}</color>") +
                                    // 마우스를 올리면 뜨는 설명(앱의 전리품 툴팁과 같은 글): 줄 뒤에 \u001F 로 붙이고 줄바꿈은 \u001E 로.
                                    (o.Row.LootToolTip is { Length: > 0 } tip ? "\u001F" + Plain(tip).Replace("\r", "").Replace("\n", "\u001E") : "")
                                  : "") +
                   // 그다음으로 나올 확률이 높은 전리품(사용자 "두번째로 나올 확률 높은것도 보여줘 아이템도 돼"): 그림은 줄 앞에만 그려진다.
                   (o.Advice.NextLoot is { } next
                       ? "\n" + (_presenter.ImagePath(next.Card.ArtKey, next.Card.DisplayName) is { Length: > 0 } np ? Lang.F($"\u0002{np}\u0003전리품 {Tip(next.Card)}\u0002") : "    ") +
                         // 접은 창(플러그인 OptionsSummary)은 </b></color> 까지만 남긴다: 이름과 확률을 그 안에 넣어 접어도 보이게(사용자 "스킬만 나오는데").
                         Lang.F($"<color=#E3B341><b>또는 {Plain(_presenter.Name(next.Card.DisplayName))} {next.Chance:P0}</b></color> <color={(next.Value > 0 ? "#7EE787" : "#8B949E")}>{next.Value:+0;-0;0}</color>")
                       : "");
        }).SelectMany(l => l.Split('\n')).ToList();
        // 리롤 점수(사용자 요청: "리롤 하는 것도 점수 표시"): 선택지 아래 한 줄, 추천이면 초록.
        if (picks.Count > 0 && RerollText.Length > 0)
            picks.Add($"<color={(RerollText.Contains(Lang.T(" 추천 ")) ? "#3FB950" : "#8B949E")}><b>{RerollText.Replace("<", "‹").Replace(">", "›")}</b></color>");
        if (picks.Count > 0)
            yield return ("options", _previewing ? Lang.T("선택지 추천 · 간단히(자세히 계산 중)") : Lang.T("선택지 추천"), picks);

        // 10승 가능성(사용자 "10승 하는게 목표니까"): 접힌 창에서도 보이게 숫자는 제목에, 까닭은 펼치면.
        if (_tenWin is { WinsNeeded: > 0 } ten && Snapshot?.InRun == true)
            yield return ("tenwin", Lang.F($"10승 약 {ten.Chance * 100:0}% ({ten.Low * 100:0}~{ten.High * 100:0}%)"), new List<string>
            {
                Lang.F($"다음 상대 이길 확률 {_tenWinDeck:P0}"),
                Lang.F($"남은 승리 {ten.WinsNeeded} · 프레스티지 {ten.Prestige}"),
                ten.LossesLeft == 1 ? Lang.T("<color=#F85149>다음에 지면 끝</color>") : Lang.F($"내리 지면 {ten.LossesLeft}번째 패배에 끝") + (ten.LastStand ? Lang.T("(1로 버티기 1번 포함)") : ""),
                Lang.T("<color=#8B949E>과거 런으로 맞춘 어림. 폭은 앞으로 덱이 크는 운</color>"),
            });

        // 팔아서 바꾸기 추천: 길어서 "할 일"과 "— 기대 …"를 두 줄로.
        if (_sellNotes.Count > 0 && Snapshot?.InCombat != true)
            yield return ("sell", Lang.T("팔기 추천"), new List<string>()); // 내용은 그림 줄(SellIconRows)로.

        var placement = new List<string>();
        placement.AddRange(PlacementSummary.Split('\n'));
        placement.AddRange(PlacementMoves.Select(m => $"{m.Arrow} {m.Name}" + (m.Reason.Length > 0 ? $" — {m.Reason}" : "")));
        if (PlacementEffect.Length > 0)
            placement.Add(PlacementEffect);
        // 아이템마다 빼면 줄어드는 전투력(남을 강화하는 아이템도 값이 보이게).
        if (_lastPlan?.Contribution is { Count: > 0 } contrib && Snapshot?.InCombat != true)
            placement.Add(Lang.T("빼면: ") + string.Join(" · ", contrib.OrderByDescending(k => k.Value).Take(8)
                .Select(k => $"{_presenter.Name(k.Key)} {-k.Value:+0;-0;0}")));
        if (placement.Any(l => l.Length > 0))
            yield return ("placement", "", placement); // 제목 글자 없음(사용자 "배치 추천 글자 빼") — 제목줄엔 버튼만.

        // 목표 빌드(따로 띄우는 창): 상단 빌드 버튼과 같은 이름 · 확률을 제목에, 핵심 보유 · 찾아야 할 것을 본문에.
        if (PlacementBuildText.Length > 0)
        {
            // 1~5위는 그림 줄(#icons build#1..5)로 그린다. 그림이 없을 때만 글로.
            var build = new List<string>();
            if (_buildIcons.Count == 0)
                build.Add(TargetText.Replace(Lang.T("목표 빌드: "), ""));
            yield return ("build", Lang.T("목표 빌드 가능성"), build);
        }

        // 패배 회고: 다음 전투가 시작되기 전까지(전투 중에는 걷는다).
        if (HasReview && Snapshot?.InCombat != true)
            yield return ("review", Lang.T("패배 회고"), new[] { ReviewHeadline }.Concat(ReviewDetail.Split('\n')).ToList());

        if (!HasOpponent && Snapshot?.InCombat != true && options.Any(o => o.Advice.Fight is { MyLife.Count: > 1 }))
            yield return ("fights", Lang.T("몬스터별 예상 전투"), new List<string>());

        if (HasOpponent && OpponentHeadline.Length > 0)
            yield return ("opponent", OpponentTitle.Length > 0 ? OpponentTitle : Lang.T("이번 상대"),
                new[] { ColoredVerdict(OpponentHeadline) }.Concat(OpponentDetail.Split('\n')).ToList());
    }

    /// <summary>"이김 예상 · …"의 판정 부분을 색으로(이김 초록 · 질 위험 빨강 · 결판 안 남 노랑).</summary>
    private static string ColoredVerdict(string headline)
    {
        var color = headline.StartsWith(Lang.T("이김"), StringComparison.Ordinal) ? "#3FB950"
            : headline.StartsWith(Lang.T("질"), StringComparison.Ordinal) ? "#F85149"
            : "#E3B341";
        var cut = headline.IndexOf(" · ", StringComparison.Ordinal);
        return cut > 0
            ? $"<color={color}><b>{headline[..cut]}</b></color>{headline[cut..]}"
            : $"<color={color}><b>{headline}</b></color>";
    }

    /// <summary>배지 맨 오른쪽 짧은 값: 전투력 변화("+1647"), 전투면 "이김"/"질 위험".</summary>
    private static string OverlaySummary(OptionAdvice advice)
    {
        var first = advice.Reasons.FirstOrDefault() ?? "";
        foreach (var fight in new[] { Lang.T("이김"), Lang.T("질 위험"), Lang.T("결판 안 남") })
            if (first.StartsWith(fight, StringComparison.Ordinal))
                return fight;
        return advice.PowerGain is double gain && Math.Abs(gain) >= 0.5 ? $"{gain:+0;-0}" : "";
    }

    /// <summary>런별로 묶은 전투 기록(최신 런이 먼저).</summary>
    public ObservableCollection<BattleRunRow> BattleRuns { get; } = new();

    /// <summary>직접 펼치거나 접은 런(시작 시각 → 펼침). 나머지는 접어 런 목록이 한눈에 보이게 한다.</summary>
    private readonly Dictionary<DateTime, bool> _battleRunOpen = new();
    private int _battleLoads;

    /// <summary>보여 줄 런 수와 한 쪽에 담을 런 수(사용자 "최근 50전 보게 하고 페이징 되게").</summary>
    private const int RunsShown = 50;
    private const int RunsPerPage = 10;

    /// <summary>전투 기록에서 읽을 전투 수(한 런에 많아야 30번쯤).</summary>
    private const int BattlesRead = RunsShown * 30;

    /// <summary>읽어 둔 런(최신이 먼저). 전투마다 두 보드의 수치가 들어 있어 커서, 기록 창이 열려 있는 동안만 들고 있는다.</summary>
    private IReadOnlyList<Main.Services.BattleRuns.Run> _runs = Array.Empty<Main.Services.BattleRuns.Run>();
    private int _runPage;

    /// <summary>기록 창에 보이는 차례(전투 창의 이전 · 다음은 늘 시간순이라 _runs 를 쓴다).</summary>
    private IReadOnlyList<Main.Services.BattleRuns.Run> _runsInOrder = Array.Empty<Main.Services.BattleRuns.Run>();

    /// <summary>최신 런부터(기본) 또는 승수가 많은 런부터.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(RunSortText))]
    private bool _runsByWins;

    public string RunSortText => RunsByWins ? Lang.T("승수순 ▾") : Lang.T("최신순 ▾");

    [RelayCommand]
    private void ToggleRunSort()
    {
        RunsByWins = !RunsByWins;
        OrderRuns();
        ShowRunPage(0);
    }

    private void OrderRuns() => _runsInOrder = RunsByWins ? Main.Services.BattleRuns.ByWins(_runs) : _runs;

    [ObservableProperty]
    private bool _hasBattles;

    [ObservableProperty]
    private bool _isBattlesExpanded;

    partial void OnIsBattlesExpandedChanged(bool value)
    {
        if (value)
        {
            LoadBattles();
            return;
        }
        _battleLoads++; // 읽는 중이었으면 버린다.
        _runs = _runsInOrder = Array.Empty<Main.Services.BattleRuns.Run>();
        BattleRuns.Clear();
    }

    public string BattlesTitle => _runs.Count > 0 ? Lang.F($"전투 기록 (최근 {_runs.Count}런)") : HasBattles ? Lang.T("전투 기록 · 불러오는 중…") : Lang.T("전투 기록");

    private int RunPages => Math.Max(1, (_runs.Count + RunsPerPage - 1) / RunsPerPage);
    public bool HasRunPages => RunPages > 1;
    public string RunPageText => $"{_runPage + 1} / {RunPages}";

    private bool CanNewerRuns() => _runPage > 0;
    private bool CanOlderRuns() => _runPage < RunPages - 1;

    [RelayCommand(CanExecute = nameof(CanNewerRuns))]
    private void NewerRuns() => ShowRunPage(_runPage - 1);

    [RelayCommand(CanExecute = nameof(CanOlderRuns))]
    private void OlderRuns() => ShowRunPage(_runPage + 1);

    private void ShowRunPage(int page)
    {
        _runPage = Math.Clamp(page, 0, RunPages - 1);
        Replace(BattleRuns, _runsInOrder.Skip(_runPage * RunsPerPage).Take(RunsPerPage)
            .Select(r => new BattleRunRow(r, _presenter, _battleRunOpen.GetValueOrDefault(r.Start), open => _battleRunOpen[r.Start] = open)));
        OnPropertyChanged(nameof(BattlesTitle));
        OnPropertyChanged(nameof(HasRunPages));
        OnPropertyChanged(nameof(RunPageText));
        NewerRunsCommand.NotifyCanExecuteChanged();
        OlderRunsCommand.NotifyCanExecuteChanged();
    }

    [RelayCommand]
    private void ToggleBattles() => IsBattlesExpanded = !IsBattlesExpanded;

    [ObservableProperty]
    private string _choiceReviewText = Lang.T("내 선택 비교");

    /// <summary>추천 점수와 실제로 고른 것을 런마다 견주는 창.</summary>
    [RelayCommand]
    private void ShowChoiceReview()
    {
        ChoiceReviewText = Lang.T("내 선택 비교");
        new BazaarAdvisor.Forms.UI.Views.ChoiceReviewWindow(() => ChoiceReview.Load(_choices.FilePath, _battles.Recent(400)), _presenter)
        {
            Owner = Application.Current?.MainWindow,
        }.Show();
    }

    /// <summary>런 하나의 선택 과정을 트리로 펼쳐 되짚어 보는 창(사용자 요청).</summary>
    [RelayCommand]
    private void ShowChoiceTree() =>
        new BazaarAdvisor.Forms.UI.Views.ChoiceTreeWindow(() => ChoiceTree.Load(_choices.FilePath, _battles.Recent(400)), _presenter, _cards)
        {
            Owner = Application.Current?.MainWindow,
        }.Show();

    /// <summary>전투 기록 한 줄을 누르면: 상대 · 내 보드를 깔고 시뮬레이션할 수 있는 창(사용자 요청).</summary>
    [RelayCommand]
    private void OpenBattle(BattleRow? row)
    {
        if (row is null)
            return;
        var battles = _runs.SelectMany(r => r.Battles).Reverse().ToList();
        var at = battles.IndexOf(row.Record);
        if (at < 0)
            (battles, at) = (new List<BattleRecord> { row.Record }, 0);
        IsBattlesExpanded = false;
        new BazaarAdvisor.Forms.UI.Views.BattleReplayWindow(battles, at, _cards, _presenter)
        {
            Owner = Application.Current?.MainWindow,
        }.Show();
    }

    [RelayCommand]
    private void OpenBattleFile()
    {
        if (File.Exists(_battles.FilePath))
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(_battles.FilePath) { UseShellExecute = true });
    }

    /// <summary>기록 파일이 20MB 를 넘어 읽기와 풀기는 뒤에서 한다.</summary>
    private async void LoadBattles()
    {
        if (!IsBattlesExpanded)
        {
            HasBattles = File.Exists(_battles.FilePath);
            return;
        }
        var load = ++_battleLoads;
        OnPropertyChanged(nameof(BattlesTitle));
        var runs = await Task.Run(() =>
        {
            var recent = _battles.Recent(BattlesRead);
            return Main.Services.BattleRuns.Of(recent, cut: recent.Count == BattlesRead).Take(RunsShown).ToList();
        });
        if (load != _battleLoads)
            return; // 그사이 더 새로 읽기 시작했거나 창을 닫았다.
        _runs = runs;
        OrderRuns();
        HasBattles = runs.Count > 0;
        ShowRunPage(_runPage);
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
        Lang.T("게임 상태를 기다리는 중입니다.\n⚙ 설정에서 플러그인을 설치하고 게임을 실행하세요.");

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
    private string _selectionTitle = Lang.T("선택지");

    [ObservableProperty]
    private bool _hasOptions;

    [ObservableProperty]
    private string _targetText = Lang.T("목표 빌드: 아직 없음");

    /// <summary>상단 빌드 버튼 글자: 지금 가장 유력한 빌드와 확률("자가 독 (재생) 62% ▾").</summary>
    [ObservableProperty]
    private string _buildButtonText = Lang.T("목표 빌드 ▾");

    /// <summary>마지막 패배 회고 한 줄("상대: 이길 수 있는 조합이 있었음").</summary>
    [ObservableProperty]
    private string _reviewHeadline = "";

    /// <summary>오버레이 목표 빌드 창에 그릴 "찾아야 할 것" 그림 줄(#icons).</summary>
    private string _missingIcons = "";
    private List<string> _buildIcons = new();

    /// <summary>싸우기 직전의 빌드 추천만 담은 결과: 전투 중엔 새로 계산하지 않고 이것을 그대로 보인다(사용자 "빌드 추천은 전투중에도 나오게").</summary>
    private AdvisorResult _builds = AdvisorResult.Empty;
    private List<string> _sellOrder = new();
    /// <summary>골드가 모자란 1순위의 id, 그다음 먼저 팔 것들. 없으면 빈 목록.</summary>
    private List<string> _fundOrder = new();
    private List<string> _roomOrder = new();
    private List<string> _fallbackOrder = new();
    private double _roomBudget;

    /// <summary>오버레이 리롤 버튼 옆에 그릴 "리롤하면 나올 수 있는 것" 줄(#reroll \t 머리글 \t 카드들).</summary>
    private string _rerollIcons = "";

    /// <summary>오버레이 선택지 창에 그릴 "오늘 나오면 좋은 것" 그림 줄(#icons, 표시 = 전투력 이득).</summary>
    private string _likelyIcons = "";

    /// <summary>오버레이 그림 칸이 스킬이면 플러그인이 둥글게 그린다(칸 끝 "|s").</summary>
    private bool SkillCell(string? name) => _cards.Find(name)?.Type == "Skill";

    private static int RecommendationEngineWidth(string? size) => size switch { "Medium" => 2, "Large" => 3, _ => 1 };

    /// <summary>패배 회고 내역(바꿀 보드 · 넣고 뺄 카드 · 예측).</summary>
    [ObservableProperty]
    private string _reviewDetail = "";

    [ObservableProperty]
    private bool _hasReview;

    /// <summary>오버레이 "목표 빌드" 창 제목에 보이는 빌드("카르스트 격노 35%"). 없으면 빈 글자(창 없음).</summary>
    [ObservableProperty]
    private string _placementBuildText = "";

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
        // 상태는 같아도 다시 계산해야 하는 경우(언어 · 그림 · 시뮬 배율 · 설정): 계산 키를 비운다.
        _lastComputeKey = null;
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
        Refresh();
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
    private string? _lastComputeKey;

    /// <summary>
    /// 추천 결과에 영향을 주는 것만 모은 키: 날짜 · 시간 · 상태 · 승패 · 골드 · 레벨(칸) · 선택지 · 보드(자리 · 등급 · 수치) · 보관함 · 스킬 · 상대 보드.
    /// 전투 중에는 카드 수치를 빼고(프레임마다 바뀜) 카드 구성만 본다.
    /// </summary>
    private static string ComputeKey(GameSnapshot s, BuildCatalog catalog)
    {
        var sb = new System.Text.StringBuilder();
        sb.Append(catalog.Hero).Append('|').Append(s.InRun).Append('|').Append(s.Day).Append('|').Append(s.Hour).Append('|').Append(s.State)
          .Append('|').Append(s.InCombat).Append('|').Append(s.InPostCombat).Append('|').Append(s.Victories).Append('|').Append(s.Losses)
          .Append('|').Append(s.EncounterId).Append('|').Append(s.RerollsRemaining).Append('|').Append(s.CanExit).Append('|').Append(s.SelectionIsFree)
          .Append('|').Append(string.Join(",", s.UnlockedSockets));
        if (!s.InCombat)
            foreach (var (k, v) in s.Attributes.Where(a => a.Key is not ("Health" or "Shield")).OrderBy(a => a.Key, StringComparer.Ordinal))
                sb.Append(k).Append('=').Append(v).Append(',');
        void Cards(string tag, IEnumerable<CardInfo> cards, bool values)
        {
            sb.Append('|').Append(tag).Append(':');
            foreach (var c in cards)
            {
                sb.Append(c.Id).Append('/').Append(c.TemplateId).Append('/').Append(c.Tier).Append('/').Append(c.Enchantment)
                  .Append('/').Append(c.Socket).Append('/').Append(c.BuyPrice).Append(';');
                if (values)
                    foreach (var (k, v) in c.Attributes.OrderBy(a => a.Key, StringComparer.Ordinal))
                        sb.Append(k).Append('=').Append(v).Append(',');
            }
        }
        var values = !s.InCombat;
        Cards("sel", s.Selection, values);
        Cards("board", s.Board, values);
        Cards("stash", s.Stash, values);
        Cards("skills", s.Skills, values);
        if (s.Opponent is { } o)
        {
            sb.Append("|opp:").Append(o.Name);
            Cards("ob", o.Board, values);
            Cards("os", o.Skills, values);
        }
        return sb.ToString();
    }

    /// <summary>상태가 바뀌면 다시 계산한다. 전투 시뮬레이션이 1초 가까이 걸릴 수 있어 계산은 백그라운드에서 하고,
    /// 그 사이 새 상태가 오면 늦게 끝난 옛 결과는 버린다.</summary>
    private string? _lastArrangement;
    private string? _lastIdSet;
    private string? _movingArrangement;
    private DateTime _movedAt;

    /// <summary>선택지 화면에 나온 이벤트들(템플릿 id → 이름 · 보정 전 기대 전투력)과 그때 전투력.</summary>
    private (Dictionary<string, (string Name, double Predicted)> Events, double Power, int Day, string Items)? _eventOffer;

    /// <summary>들어간 이벤트: 끝나면(다른 조우로 바뀌면) 실제 전투력 변화를 기록한다.</summary>
    private (string Key, string Name, double Predicted, double Power, int Day, string Items)? _eventPick;

    /// <summary>
    /// 이벤트 예측 피드백(사용자 "점수를 높게 잡았는데 실제로 안 나오면 피드백"): 선택지 화면의 기대 전투력을 기억했다가,
    /// 그 이벤트에 들어가(EncounterId = 그 카드) 끝나고 나오면 가진 카드로 짠 가장 좋은 보드의 전투력 차이를 실제로 기록한다.
    /// </summary>
    private void TrackEventFeedback(GameSnapshot snapshot, AdvisorResult result)
    {
        if (!snapshot.InRun)
        {
            _eventOffer = null;
            _eventPick = null;
            return;
        }
        if (snapshot.InCombat || (result.Placement.Planned ?? result.Placement.Current) is not { } best)
            return;
        var power = best.Power;
        if (_eventPick is { } pick)
        {
            if (snapshot.Day > pick.Day + 1)
                _eventPick = null;
            else if (snapshot.EncounterId != pick.Key)
            {
                // 아무것도 안 받고 나왔으면: 상인은 살 것이 없었던 것이라 0으로 남긴다(전엔 빼서 산 방문만 남아 큐리오를 자꾸 추천했다).
                // 그 밖의 이벤트는 골드 · 경험치만 받은 것일 수 있어 기록하지 않는다.
                if (EventFeedback.Owned(snapshot) == pick.Items)
                {
                    if (_engine.IsShop(pick.Key))
                        EventFeedback.Record(new EventFeedback.Entry(DateTime.Now, pick.Day, pick.Key, pick.Name, Math.Round(pick.Predicted), 0));
                }
                else
                    EventFeedback.Record(new EventFeedback.Entry(DateTime.Now, pick.Day, pick.Key, pick.Name, Math.Round(pick.Predicted), Math.Round(power - pick.Power)));
                _eventPick = null;
            }
            else
                return;
        }
        if (_eventOffer is { } offer && snapshot.EncounterId is { } enc && offer.Events.TryGetValue(enc, out var chosen) && snapshot.Day <= offer.Day + 1)
        {
            _eventPick = (enc, chosen.Name, chosen.Predicted, offer.Power, offer.Day, offer.Items);
            _eventOffer = null;
            return;
        }
        var events = result.Options.Where(o => o.PredictedRaw is not null && !string.IsNullOrEmpty(o.Card.TemplateId))
            .GroupBy(o => o.Card.TemplateId!)
            .ToDictionary(g => g.Key, g => (g.First().Card.DisplayName ?? g.Key, g.First().PredictedRaw!.Value));
        if (events.Count > 0)
            _eventOffer = (events, power, snapshot.Day, EventFeedback.Owned(snapshot));
    }

    /// <summary>상태마다 새 번호(되돌린 _applyVersion 과 겹치지 않게 따로 센다)와, 마지막으로 계산을 시작한 번호.</summary>
    private int _versionCounter, _computeVersion;
    private int _analysisTries;
    private string _analysisFailedOn = "";

    /// <summary>계산 오류의 자리(스택)를 errors.log 에 남긴다(1MB 넘으면 새로).</summary>
    private static void LogError(Exception ex, GameSnapshot snapshot)
    {
        try
        {
            var path = Path.Combine(GamePaths.AdvisorData, "errors.log");
            if (File.Exists(path) && new FileInfo(path).Length > 1_000_000)
                File.Delete(path);
            File.AppendAllText(path, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {snapshot.Day}일차 {snapshot.Hour}시 {snapshot.State}\n{ex}\n\n");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
        }
    }

    private async void Apply(GameSnapshot snapshot)
    {
        _mineIds = string.Join("\t", snapshot.Board.Concat(snapshot.Stash).Select(c => c.Id).Where(id => !string.IsNullOrEmpty(id))!);
        _stashIds = string.Join("\t", snapshot.Stash.Select(c => c.Id).Where(id => !string.IsNullOrEmpty(id))!);
        var version = _applyVersion = ++_versionCounter;
        Snapshot = snapshot;
        HasSnapshot = true;
        // 전투가 시작되면 계산을 기다리지 않고 바로 "→ N번째" 배지를 걷는다.
        if (snapshot.InCombat)
            RewriteOverlay();

        HeroText = snapshot.HeroLabel;
        DayText = snapshot.InRun ? Lang.F($"{snapshot.Day}일차 {snapshot.Hour}시") : snapshot.AtMenu ? Lang.T("첫 화면") : Lang.T("런 밖");
        RecordText = snapshot.InRun ? Lang.F($"{snapshot.Victories}승 {snapshot.Losses}패") : "";
        // 10승이면 그 보드를 목표 빌드에 저장(같은 아이템 묶음은 한 번만).
        if (snapshot.Victories >= 9 && _catalogs is BuildCatalogService wonStore && snapshot.Hero is { } wonHero)
        {
            try
            {
                if (wonStore.AddWonBuild(wonHero, snapshot.Day,
                        snapshot.Board.Where(c => c.IsItem).OrderBy(c => c.Socket ?? 99).Select(c => c.Name).ToList(),
                        snapshot.Skills.Select(c => c.Name).ToList(), snapshot.Victories))
                    Notes.Insert(0, Lang.F($"{snapshot.Victories}승 보드를 목표 빌드에 저장했습니다(목표 빌드 목록 맨 아래 \"내 {snapshot.Victories}승\")."));
            }
            catch
            {
                // 저장 실패는 조용히 넘긴다.
            }
        }
        GoldText = snapshot.InRun ? $"{snapshot.Gold}G" + (snapshot.Income > 0 ? $" (+{snapshot.Income})" : "") : "";
        LevelText = snapshot.InRun ? $"Lv {snapshot.Level}" : "";
        HealthText = snapshot.HealthMax > 0 ? $"♥ {snapshot.Health}/{snapshot.HealthMax}" : "";
        // 런 밖 · 불러오는 중에는 게임이 단계를 주지 않아 빈 칸만 보였다(사용자 "시작 전에는 아무것도 안나올때가 있던데").
        StateText = snapshot.InRun ? StateLabel(snapshot.State) : Lang.T("시작 전");
        SelectionTitle = SelectionLabel(snapshot);

        var catalog = _catalogs.Get(snapshot.Hero);
        // 가이드가 없는 영웅(스텔라 …)도 전투력(시뮬)만으로 추천한다: 빈 가이드.
        if (catalog is null && snapshot.InRun && !string.IsNullOrEmpty(snapshot.Hero))
            catalog = BuildCatalog.Empty(snapshot.Hero!);
        // 첫 화면: 고른 캐릭터와 그 캐릭터로 쓸 빌드를 알려 준다.
        if (snapshot.AtMenu && !snapshot.InRun)
        {
            _lastComputeKey = "";
            _heroLines = snapshot.HeroLabel.Length == 0 ? new List<string>() : HeroPickLines(catalog);
            Clear();
            Notes.Add(snapshot.HeroLabel.Length == 0
                ? Lang.T("첫 화면입니다. 고른 캐릭터를 읽는 중입니다.")
                : Lang.F($"선택한 캐릭터: {snapshot.HeroLabel} — {string.Join(" · ", _heroLines)}"));
            HasNotes = true;
            SnapshotApplied?.Invoke(snapshot);
            return;
        }
        if (catalog is null)
        {
            Clear();
            Notes.Add(snapshot.InRun
                ? Lang.F($"{snapshot.Hero} 빌드 가이드가 없습니다. Data 폴더에 {snapshot.Hero?.ToLowerInvariant()}_builds.json을 추가하면 추천합니다.")
                : Lang.T("진행 중인 런이 없습니다. 게임에서 런을 시작하면 자동으로 갱신됩니다."));
            HasNotes = true;
            SnapshotApplied?.Invoke(snapshot);
            return;
        }

        // 결과를 바꾸는 것(날짜 · 시간 · 상태 · 선택지 · 내 카드 · 골드 · 상대 보드)이 그대로면 다시 계산하지 않는다.
        // 전투 중에는 카드 수치가 프레임마다 바뀌므로(전투 중 강화) 수치는 보지 않는다: 전투 시작 때 한 번만.
        var key = ComputeKey(snapshot, catalog);
        if (key == _lastComputeKey)
        {
            // 이미 계산했거나 계산 중인 화면이다: 그 계산을 그대로 살린다. 예전엔 계산 중에 같은 내용의 상태가 또 오면 결과를 버리고
            // 다시 계산하지도 않아, 산 카드가 1순위로 남은 채 자동 진행이 멈췄다(24판 8일차). 옮기기를 기다리던 계산은 버려진다.
            _applyVersion = _computeVersion;
            _busyWaiting = false;
            UpdateBusy();
            SnapshotApplied?.Invoke(snapshot);
            return;
        }
        // 자리만 옮기는 중이면(내 아이템은 그대로, 칸 · 보드/보관함만 바뀜) 옮기기가 끝나고 2초 뒤에 한 번만 계산한다
        // (사용자 "시뮬레이션은 배치가 끝나고 2초 후에 돌게"). 그 사이 또 옮기면 앞의 것은 버린다.
        var arrangement = string.Join("\t", snapshot.Board.Select(c => $"{c.Id}@{c.Socket}"))
            + "|" + string.Join("\t", snapshot.Stash.Select(c => $"{c.Id}@{c.Socket}"));
        var idSet = string.Join("\t", snapshot.Board.Concat(snapshot.Stash).Select(c => c.Id).OrderBy(id => id, StringComparer.Ordinal));
        var moveOnly = !snapshot.InCombat && _lastIdSet == idSet && _lastArrangement is not null && _lastArrangement != arrangement;
        if (moveOnly)
        {
            // 2초는 마지막으로 자리가 바뀐 때부터(자리 그대로인 새 상태 파일이 와도 시계를 다시 돌리지 않는다).
            if (arrangement != _movingArrangement)
            {
                _movingArrangement = arrangement;
                _movedAt = DateTime.UtcNow;
            }
            var wait = _movedAt.AddSeconds(2) - DateTime.UtcNow;
            if (wait > TimeSpan.Zero)
            {
                _busyWaiting = true;
                UpdateBusy();
                await Task.Delay(wait);
                if (version == _applyVersion)
                {
                    _busyWaiting = false;
                    UpdateBusy();
                }
            }
            if (version != _applyVersion)
                return;
        }
        _lastArrangement = arrangement;
        _lastIdSet = idSet;
        _lastComputeKey = key;
        _computeVersion = version;

        AdvisorResult result;
        FightForecast? fight;
        _previewing = false;
        var finished = false;
        // 간단한 추천 먼저(사용자 "간단한 추천부터 띄우는거"): 자세한 계산이 곧 끝나면 깜빡이지 않게 0.4초 기다려 본 뒤 띄운다.
        async void ShowPreview(AdvisorResult quick)
        {
            await Task.Delay(400);
            if (finished || version != _applyVersion || version != _computeVersion)
                return;
            _previewing = true;
            // 앞 화면의 리롤 · 나가기 · 자리 마련 · 팔기 추천은 이 화면 것이 아니다.
            _rerollBest = _rerollIcons = _rerollBlocked = RerollText = "";
            _exitBest = false;
            _fundOrder = new List<string>();
            _fallbackOrder = new List<string>();
            _roomOrder = new List<string>();
            _sellNotes = new List<string>();
            _sellAction = "";
            var rows = OptionRowsFor(quick, snapshot);
            Replace(Options, rows.Select(o => o.Row));
            HasOptions = Options.Count > 0;
            WriteOverlay(rows);
        }
        long forecastMs, forecastRuns;
        try
        {
            _busyWaiting = false;
            _busyCount++;
            UpdateBusy();
            try
            {
                // 다음 화면의 계산이 시작되면 이 계산은 멈춘다.
                (result, fight, forecastMs, forecastRuns) = await Task.Run(() => BattleSimulator.StopWhen(() => version != Volatile.Read(ref _computeVersion), () =>
                {
                    // 전투 중엔 바꿀 것이 없으니 추천은 계산하지 않는다(사용자 "전투 시작하면 계산 안해도 돼"). 상대 보드가 보이면 승패 예측 하나만.
                    var analysis = snapshot.InCombat ? _builds : _engine.Analyze(snapshot, catalog, _presenter.Name,
                        quick => Application.Current?.Dispatcher.InvokeAsync(() => ShowPreview(quick)));
                    var sw = System.Diagnostics.Stopwatch.StartNew();
                    var runs = BattleSimulator.RunCount;
                    var hits = BattleSimulator.CacheHits;
                    var forecast = snapshot.Selection.Count == 0 ? _engine.ForecastOpponent(snapshot) : null;
                    _forecastHits = BattleSimulator.CacheHits - hits;
                    return (analysis, forecast, sw.ElapsedMilliseconds, BattleSimulator.RunCount - runs);
                }));
            }
            finally
            {
                finished = true;
                _busyCount--;
                UpdateBusy();
            }
        }
        catch (Exception) when (version != _computeVersion)
        {
            return;
        }
        catch (Exception ex)
        {
            _previewing = false;
            _lastComputeKey = null;
            Options.Clear();
            HasOptions = false;
            HasOpponent = false;
            WriteOverlay(Array.Empty<(OptionAdvice, OptionRow)>());
            Notes.Clear();
            Notes.Add(Lang.F($"추천 계산 중 오류: {ex.Message}"));
            HasNotes = true;
            LogError(ex, snapshot);
            // 게임 상태가 그대로면 새 상태 파일이 오지 않아 추천이 빈 채로 멈춘다(12-23 5일차 "Collection was modified" 로 자동 진행이 섬): 세 번까지 다시.
            var screen = $"{snapshot.Day}|{snapshot.Hour}|{string.Join(",", snapshot.Selection.Select(c => c.Id))}";
            _analysisTries = screen == _analysisFailedOn ? _analysisTries + 1 : 1;
            _analysisFailedOn = screen;
            if (_analysisTries > 3)
                return;
            await Task.Delay(500);
            if (version == _applyVersion)
                Apply(snapshot);
            return;
        }
        if (version == _computeVersion)
            _previewing = false;
        if (version != _applyVersion)
            return;
        if (!snapshot.InCombat)
            _builds = new AdvisorResult { Builds = result.Builds, Target = result.Target, MissingCore = result.MissingCore, MissingCoreItems = result.MissingCoreItems, MissingCoreSkills = result.MissingCoreSkills };
        _sellTransformMs = _sellTransformRuns = _sellTransformHits = 0;
        ApplyTimings(result.Timings, forecastMs, forecastRuns);
        var ownedNames = snapshot.Board.Concat(snapshot.Stash).Concat(snapshot.Skills)
            .Select(c => c.DisplayName).Where(n => !string.IsNullOrEmpty(n)).ToList();
        Replace(Builds, result.Builds.Select(b => new BuildRow(b, ReferenceEquals(b, result.Target), _presenter, ownedNames!)));
        var optionRows = OptionRowsFor(result, snapshot);
        Replace(Options, optionRows.Select(o => o.Row));
        // 리롤 점수: 새 묶음의 기대 전투력 vs 지금 것을 같은 셈으로 산 값(점수는 선택지와 같은 단위 = 전투력/100).
        RerollText = result.Reroll is { } rr
            ? Lang.F($"리롤 {rr.Cost}G {(rr.Gain > 0 ? Lang.T("추천") : Lang.T("안 함"))} {rr.Gain / 100:+0;-0;0} — 새로 볼 것 {rr.Expected / 100:+0;-0;0} vs 지금 {rr.Current / 100:+0;-0;0} · 리롤 뒤 {rr.GoldAfter}G: 쓸 만한 것 살 확률 {rr.BuyChance:P0}, 제일 좋은 게 떠도 돈 모자랄 확률 {rr.MissChance:P0}")
            : "";
        // 리롤이 있는 곳인데 못 하면 왜 못 하는지(사용자 "골드 부족 이런건 나오게").
        _rerollBlocked = snapshot.InCombat || snapshot.RerollCost is not { } rerollCost ? ""
            : snapshot.RerollsRemaining is <= 0 ? Lang.T("남은 횟수 없음")
            : snapshot.Gold < rerollCost ? Lang.F($"골드 부족 ({snapshot.Gold}/{rerollCost}G)") : "";
        if (_rerollBlocked.Length > 0)
            RerollText = Lang.T("리롤 불가 · ") + _rerollBlocked;
        if (RerollText.Length > 0)
            SelectionTitle += " · " + RerollText.Split(" — ")[0];
        // 리롤이 지금 살 수 있는 가장 좋은 것보다 나으면 추천 1순위는 리롤(오버레이 "#rerollbest": N = 리롤, 리롤 버튼에 추천 표시).
        _rerollBest = result.Reroll is { Gain: > 0, BuyFirst: false } best ? $"+{best.Gain / 100:0.#}" : "";
        // 나갈 수 있고, 살(고를) 만한 게 없고(돈이 모자라거나 점수 0 이하), 리롤도 이득이 아니면 나가기가 추천
        // (사용자 "돈도 없고 살만한 것도 없으면 나가는 걸 추천"). 오버레이 "#exitbest": N = 나가기.
        // 전투 뒤 전리품(Loot)은 공짜라 받아 두면 팔아서라도 골드가 된다: 받을 게 남아 있으면 나가기를 권하지 않는다
        // (사용자 "NPC 끝나고 아이템을 얻고 나가는 게 유리한데 나가기를 먼저 추천" — 전투력 −0.1 이라도 판매가만큼 이득).
        // 전리품 상태가 아니어도 값이 없는(0G) 아이템 선택지는 공짜로 받는 것이다.
        // 무료 선택(무기고 "골드 등급 무기를 하나 얻습니다")도 같다: 전투력이 조금 낮아도 받아서 팔면 골드(사용자 "무기고에서 집을 게 있는데 나가기를 추천").
        var freeLoot = result.Options.Any(o => o.Card.IsItem &&
                                               (snapshot.State == "Loot" || snapshot.InPostCombat || snapshot.SelectionIsFree || (o.Card.BuyPrice ?? 0) <= 0));
        // 승급대(공짜 승급 · 인챈트)도 강해지는 것이 있으면 나가지 않는다: 과거 상대 승수가 하나 줄었다고 −2점이 돼
        // 공짜 승급을 두고 나왔다(12-23, B1&B2).
        var freeRaise = snapshot.State == "Pedestal" && result.Options.Any(o => o.PowerGain > 0.5);
        _exitBest = snapshot.CanExit && !snapshot.InCombat && !freeLoot && !freeRaise && result.Options.Count > 0 && _rerollBest.Length == 0 &&
                    result.Options.All(o => !o.Affordable || o.Score <= 0);
        if (_exitBest)
            SelectionTitle += Lang.T(" · 나가기 추천(살 만한 것 없음)");
        // 리롤 버튼 옆 그림 줄: 리롤하면 나올 수 있는 것(볼 확률 순).
        _rerollIcons = result.Reroll is { Offers.Count: > 0 } ro
            ? Lang.F($"리롤하면 나올 것 (후보 {ro.PoolSize}개 중 살 수 있는 것 · 확률순)\t") + string.Join("\t", ro.Offers.Select(x =>
                string.Join("|", _presenter.ImagePath(x.ArtKey, x.Name) ?? "", _presenter.Name(x.Name).Replace('|', ' ').Replace('\t', ' '),
                    Math.Max(1, RecommendationEngineWidth(x.Size)), $"+{x.Gain:N0} · {x.Chance:P0}")))
            : "";
        Replace(Owned, result.Owned.Select(o => new OwnedRow(o, _presenter)));
        // 보관함 것을 먼저(공간 확보), 그다음 보드에서 빠지는 것.
        Replace(SellItems, result.Owned.Where(o => o.SellCandidate).OrderByDescending(o => o.InStash)
            .Select(o => new OwnedRow(o, _presenter)));
        HasSellItems = SellItems.Count > 0;
        // 자리가 없어 받을 수 없을 때 플러그인이 먼저 팔 순서(사용자 "인벤토리 자리가 없어서 추가가 불가능할 때는 가장 팔아도 되는 걸 팔아서 자리를 마련").
        _sellOrder = result.Owned.Where(o => o.SellCandidate && !string.IsNullOrEmpty(o.Card.Id))
            .OrderByDescending(o => o.InStash).ThenBy(o => o.KeepMargin).ThenBy(o => o.Value).Select(o => o.Card.Id!).ToList();
        SetPurchaseOrders(result);
        Replace(Notes, result.Notes);
        Replace(Tips, (result.Target?.Guide.ShownTips ?? (IEnumerable<string>)Array.Empty<string>())
            .Select(tip => new TipRow(tip, GuideCardNames(catalog).ToList(), _presenter)));
        TargetText = result.Target is null
            ? Lang.T("목표 빌드: 아직 없음")
            : Lang.F($"목표 빌드: {_presenter.BuildName(result.Target.Guide.DisplayName)}  ({result.Target.Probability:P0}, 핵심 {result.Target.CoreOwned}/{result.Target.CoreTotal})");
        var top = result.Builds.OrderByDescending(b => b.Probability).FirstOrDefault();
        // 버튼이 길어 줄바꿈되지 않게 괄호 앞 이름만(예: "마법 융단 (극대화 무기)" → "마법 융단").
        var shortName = top?.Guide.DisplayName.Split(" (")[0] ?? "";
        BuildButtonText = top is null ? Lang.T("목표 빌드 ▾") : $"{shortName} {top.Probability:P0} ▾";
        GuideUrl = result.Target?.Guide.Url ?? "";
        Replace(MissingCards, result.MissingCoreItems
            .Select(n => new MissingCard(n, SkillCell(n), RecommendationEngineWidth(_cards.Find(n)?.Size), _presenter))
            .Concat(result.MissingCoreSkills.Select(n => new MissingCard(n, true, 1, _presenter))));
        // 오버레이 "목표 빌드" 창의 찾아야 할 것: 그림(경로|이름|칸 수|표시).
        _missingIcons = string.Join("\t", result.MissingCoreItems.Select(n =>
            string.Join("|", _presenter.ImagePath(null, n) ?? "", _presenter.Name(n).Replace('|', ' ').Replace('\t', ' '),
                SkillCell(n) ? 2 : Math.Max(1, RecommendationEngineWidth(_cards.Find(n)?.Size)), "", SkillCell(n) ? "s" : "")));
        HasMissing = result.MissingCore.Count > 0;
        _buildIcons = result.Builds.OrderByDescending(b => b.Probability).Take(5).Select((b, i) =>
        {
            var have = b.CoreHave.ToHashSet(StringComparer.OrdinalIgnoreCase);
            var icons = b.Guide.Core.OrderByDescending(have.Contains).Select(n =>
                string.Join("|", _presenter.ImagePath(null, n) ?? "", _presenter.Name(n).Replace('|', ' ').Replace('\t', ' '),
                    SkillCell(n) ? 2 : Math.Max(1, RecommendationEngineWidth(_cards.Find(n)?.Size)), have.Contains(n) ? Lang.T("보유") : "", SkillCell(n) ? "s" : ""));
            // 내 덱 · 나를 이긴 덱은 날짜까지 적어 서로 가려 본다("내 10승"만 여러 줄이었다).
            var date = System.Text.RegularExpressions.Regex.Match(b.Guide.DisplayName, @" \((\d\d-\d\d) ");
            var caption = Lang.F($"{i + 1}. {b.Guide.DisplayName.Split(" (")[0]}{(date.Success ? " " + date.Groups[1].Value : "")} {b.Probability:P0} · 핵심 {b.CoreOwned}/{b.CoreTotal}");
            return string.Join("\t", new[] { "#icons", $"build#{i + 1}", caption.Replace('\t', ' ') }.Concat(icons));
        }).ToList();
        _likelyIcons = string.Join("\t", result.LikelyGood.Select(x =>
            string.Join("|", _presenter.ImagePath(x.ArtKey, x.Name) ?? "", _presenter.Name(x.Name).Replace('|', ' ').Replace('\t', ' '),
                Math.Max(1, RecommendationEngineWidth(x.Size)), $"+{x.Gain:N0} · {x.Chance:P1}")));
        // 오버레이 "목표 빌드" 창(상단 빌드 버튼과 같은 이름 · 확률). 오버레이를 쓰기 전에 정한다.
        PlacementBuildText = top is null ? "" : $"{shortName} {top.Probability:P0}";
        _choices.Score(result);
        TrackEventFeedback(snapshot, result);
        ApplyPlacement(ComboPlacement(snapshot, result.Placement));
        _sellOrder = _sellOrder.Where(id => !ComboUses(id)).ToList();
        ApplyOpponent(snapshot, fight);
        _sellNotes = new List<string>();
        _sellAction = "";
        _sellPending = _engine.DeferSellTransform && !snapshot.InCombat &&
                       snapshot.Stash.Concat(snapshot.Board).Any(c => c.InternalName is "Catalyst" or "Echo Crystal" || c.Name is "Catalyst" or "Echo Crystal") ||
                       _engine.DeferSellTransform && _engine.HasSellBuff(snapshot);
        _oddsPending = !snapshot.InCombat && _rerollBest.Length == 0 &&
                       result.Options.Count(o => o.Affordable && o.Score > 0 && (o.Card.IsItem || o.Card.IsSkill)) > 1;
        WriteOverlay(optionRows);

        HasOptions = Options.Count > 0;
        HasNotes = Notes.Count > 0;

        SnapshotApplied?.Invoke(snapshot);

        await ShowWinOdds(snapshot, result, version);
        if (version != _applyVersion)
            return;

        // "팔아서 바꾸기" 메모(촉매 등)는 결과를 먼저 보인 뒤 따로 계산해 붙인다: 첫 분석에서 가장 오래 걸리는 단계(10일차 5초).
        if (_engine.DeferSellTransform)
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            var runs = BattleSimulator.RunCount;
            var hits = BattleSimulator.CacheHits;
            IReadOnlyList<string> extra;
            IReadOnlyList<RecommendationEngine.SellPlan> plans;
            try
            {
                plans = await Task.Run(() => BattleSimulator.StopWhen(() => version != Volatile.Read(ref _computeVersion), () => _engine.SellTransformPlansFor(snapshot, _presenter.Name)));
                // 바꿀 것이 없으면 돈 아이템(금 덩어리 …)을 판다: 들고만 있으면 핵심을 살 때 못 쓴다.
                if (RecommendationEngine.CashPlan(snapshot, _presenter.Name) is { } cash)
                    plans = plans.Prepend(cash).ToList();
                if (RecommendationEngine.CanePlan(snapshot, result.CaneReady, _presenter.Name) is { } cane)
                    plans = plans.Prepend(cane).ToList();
                if (!plans.Any(p => p.SellerId is not null) && RecommendationEngine.JunkPlan(snapshot, result.Owned, _presenter.Name) is { } junk)
                    plans = plans.Append(junk).ToList();
                extra = plans.Select(SellNote).ToList();
            }
            catch
            {
                return;
            }
            if (version != _applyVersion)
                return;
            _sellTransformMs = sw.ElapsedMilliseconds;
            _sellTransformRuns = BattleSimulator.RunCount - runs;
            _sellTransformHits = BattleSimulator.CacheHits - hits;
            ApplyTimings(result.Timings, forecastMs, forecastRuns);
            if (extra.Count > 0)
            {
                // 팔아서 바꾸기(촉매 …) 메모는 메인 메모에서 뺀다(사용자 "촉매 팔기 추천은 메인에서 빼"): 오버레이 · 복사 보고에만.
                foreach (var note in extra.Where(n => !n.Contains(Lang.T("팔기 추천"))))
                    Notes.Add(note);
                HasNotes = Notes.Count > 0;
                // 게임 화면에도 창으로(사용자 "촉매 팔기 추천도 게임에 오버레이로").
                _sellNotes = extra.Where(n => n.Contains(Lang.T("팔기 추천"))).ToList();
                _sellPlans = plans.Zip(extra).Where(x => x.Second.Contains(Lang.T("팔기 추천"))).ToList();
                // 제목 옆 "팔기" 버튼: 가장 좋은 추천 하나(팔 카드 · 맨 왼쪽에 둘 카드).
                _sellAction = plans.FirstOrDefault(p => !(p.WinAfter < p.WinNow) && p.SellerId is not null && p.TargetId is not null && p.Note.Contains(Lang.T("팔기 추천"))) is { } sellBest
                    ? $"#sellplan\t{sellBest.SellerId}\t{sellBest.TargetId}" : "";
                if (_sellNotes.Count > 0 && !_sellPending)
                    RewriteOverlay();
            }
            if (_sellPending)
            {
                _sellPending = false;
                RewriteOverlay();
            }
        }
    }

    /// <summary>팔아서 바꾸기 메모 + 바꾸기 전후 승률 · 10승 가능성(사용자 "그런걸로도 10승가능점수가 올라갈 수 있을텐데").</summary>
    private string SellNote(RecommendationEngine.SellPlan plan)
    {
        if (plan.WinNow is not double now || plan.WinAfter is not double after || Snapshot is not { } s)
            return plan.Note;
        var stood = TenWinOdds.LastStandUsed(s, _battles.Recent(40));
        var ten = TenWinOdds.For(s, now, stood) is { } a && TenWinOdds.For(s, after, stood) is { } b ? Lang.F($" · 10승 {a.Chance:P0} → {b.Chance:P0}") : "";
        return Lang.F($"{plan.Note} · 승률 {now:P0} → {after:P0}{ten}");
    }

    private List<(RecommendationEngine.SellPlan Plan, string Note)> _sellPlans = new();

    /// <summary>팔기 추천 창의 그림 줄: 결과 한 줄 + [팔 카드] [바뀌는 카드].</summary>
    private IEnumerable<string> SellIconRows()
    {
        if (Snapshot is not { } s)
            yield break;
        var cards = s.Stash.Concat(s.Board).Where(c => c.IsItem).ToList();
        string Cell(string? id, string mark) => cards.FirstOrDefault(c => c.Id == id) is { } a || (a = cards.FirstOrDefault(c => c.TemplateId == id)) is not null
            ? string.Join("|", _presenter.ImagePath(a.ArtKey, a.DisplayName) ?? "", _presenter.Name(a.DisplayName).Replace('|', ' ').Replace('\t', ' '),
                Math.Max(1, RecommendationEngineWidth(a.Size)), mark, "")
            : "";
        for (var i = 0; i < _sellPlans.Count; i++)
        {
            var (plan, note) = _sellPlans[i];
            // 메모 뒤에 붙은 승률 · 10승 변화는 그대로 이어 보인다.
            var text = plan.Short + (note.Length > plan.Note.Length ? note[plan.Note.Length..] : "");
            var cells = new[] { Cell(plan.SellerId, Lang.T("팔기")), plan.TouchesTarget ? Cell(plan.TargetId, Lang.T("맨 왼쪽")) : "" }.Where(c => c.Length > 0);
            yield return $"#icons\tsell#{i + 1}\t<color=#7EE787>{text.Replace("<", "‹").Replace(">", "›").Replace('\t', ' ')}</color>\t" + string.Join("\t", cells);
        }
    }

    private long _sellTransformMs, _sellTransformRuns, _sellTransformHits;

    /// <summary>나중에 붙는 "팔아서 바꾸기" 추천(촉매 …): 게임 화면 창 "팔기 추천".</summary>
    private List<string> _sellNotes = new();
    private string _sellAction = "";
    private bool _sellPending;
    private long _forecastHits;

    /// <summary>
    /// 고를 선택지가 없고 상대 보드가 들어와 있으면(전투 로딩 · 전투 중) 그 자리에 상대와 승패 예측을 보여 준다.
    /// </summary>
    /// <summary>이번 상대 예측(게임 화면 선그래프용).</summary>
    private FightForecast? _opponentFight;

    private void ApplyOpponent(GameSnapshot snapshot, FightForecast? fight)
    {
        _opponentFight = fight;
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

        // NPC(몬스터) 전투엔 플러그인이 이름을 따로 안 보내 직전 PvP 상대 이름이 남는다(카이버 수벌인데 "YeroOne"): 조우 카드의 몬스터 이름으로.
        var who = opponent.Name ?? Lang.T("상대");
        if (string.IsNullOrEmpty(opponent.Hero) || opponent.Hero == "Common")
            who = (_cards.FindById(snapshot.EncounterId) is { } enc ? _cards.FindMonster(enc.MonsterId)?.Name ?? enc.Name : null) is { } monster
                ? _presenter.Name(monster)
                : "NPC";
        var hero = string.IsNullOrEmpty(opponent.Hero) || opponent.Hero == "Common" ? "" : $" ({opponent.Hero}";
        if (hero.Length > 0)
            hero += opponent.Level is int lv ? $" Lv{lv})" : ")";
        OpponentTitle = Lang.F($"이번 상대: {who}{hero}");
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
            OpponentHeadline = Lang.T("상대 보드를 계산하지 못했습니다");
            OpponentHeadlineBrush = "#DDDDDD";
            OpponentDetail = "";
        }
        else
        {
            OpponentHeadline = fight.Headline();
            OpponentHeadlineBrush = fight.Close ? "#D29922" : fight.Win switch { true => "#2EA043", false => "#E5534B", _ => "#D29922" };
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
    private List<(OptionAdvice Advice, OptionRow Row)> OptionRowsFor(AdvisorResult result, GameSnapshot snapshot)
    {
        var optionRows = result.Options.OrderBy(o => o.Rank).Select(o => (Advice: o, Row: OptionRowFor(o, snapshot))).ToList();
        // 나갈 수도 리롤할 수도 없을 때만 "고를 수밖에 없음"(상점처럼 나가기·리롤이 되면 사지 않아도 된다).
        if (optionRows.Count == 1 && !snapshot.CanExit && snapshot.RerollsRemaining is not > 0)
            optionRows[0].Row.MarkOnlyChoice();
        foreach (var (advice, row) in optionRows)
            if (advice.Loot is { } loot)
                row.LootToolTip = Describe(loot) +
                                  Lang.F($"\n— 이기면 상대 아이템·스킬 {advice.LootKinds}가지 중 하나가 무작위로 들어옵니다(고르지 않음).") +
                                  Lang.F($"\n  이건 그중 가장 좋은 것: 나올 확률 {advice.LootChance:P0} · 전투력 +{advice.LootValue:0} · 하나 받을 때 기대값 +{advice.LootExpected:0}(점수엔 기대값만)");
        return optionRows;
    }

    /// <summary>
    /// 승률은 추천을 먼저 보인 뒤 붙인다: 제목에 지금 승률, 선택지마다 "승률 62% → 68%". 과거 상대 기록이 적으면(8명 미만) 안 나온다.
    /// </summary>
    private TenWin? _tenWin;
    private double _tenWinDeck;

    /// <summary>1순위에 딸린 것(자리 비울 순서 · 팔아서 살 것 · 차선): 승률로 1순위가 바뀌면 다시 정한다.</summary>
    private void SetPurchaseOrders(AdvisorResult result)
    {
        // 자동 진행용: 꼭 팔 것은 아니지만 자리가 없으면 비울 보관함 아이템 — 새로 받을 1순위의 점수보다 보관 가치가 낮은 것만, 낮은 순.
        var incoming = result.Options.Where(o => o.Affordable).Select(o => o.Score).DefaultIfEmpty(0).Max();
        // 추천 배치로 옮기려고 자리를 낼 때는 그 배치로 세지는 만큼과 견준다.
        if (result.Placement is { Planned: { } then, Current: { } now })
            incoming = RecommendationEngine.RoomBudget(incoming, then.Power - now.Power, result.Placement.WinGain);
        _roomOrder = result.Owned.Where(o => o.InStash && !o.SellCandidate && o.KeepMargin < incoming && o.Card.IsItem && !string.IsNullOrEmpty(o.Card.Id))
            .OrderBy(o => o.KeepMargin).Select(o => FormattableString.Invariant($"{o.Card.Id}={o.KeepMargin:0.###}")).ToList();
        // 1순위를 사면 배치에서 밀려나는 보드 아이템도: 어차피 보관함으로 갈 것인데 거기도 꽉 차 자리가 없으면 1순위를 통째로 놓쳤다
        // (12-24 하룻밤에 6번: 실험체 알파 83.9점, 무스의 지팡이 10.8점을 53골드 쥐고). 목표 빌드 핵심은 빼고.
        if (result.Options.FirstOrDefault(o => o.Rank == 1) is { Affordable: true, Displaced.Count: > 0 } top1 && result.Placement?.Current is { } nowBoard &&
            RecommendationEngine.WorthDisplacing(top1.PowerGain, nowBoard.Power))
            _roomOrder.AddRange(result.Owned.Where(o => !o.InStash && !o.SellCandidate && o.Card.IsItem && o.Card.Id is { } id && top1.Displaced.Contains(id) &&
                                                        !RecommendationEngine.IsCoreRole(o.RoleInTarget))
                .Select(o => FormattableString.Invariant($"{o.Card.Id}={RecommendationEngine.DisplacedCost(nowBoard.Power):0.###}")));
        // 추천 배치에서 빠지는 보드 아이템(배치할 때만 쓰므로 "leave:" 를 붙인다: 상점에서 받을 자리를 낼 때는 보지 않는다).
        _roomOrder.AddRange(result.Owned.Where(o => o.LeaveCost is not null && !string.IsNullOrEmpty(o.Card.Id))
            .Select(o => FormattableString.Invariant($"leave:{o.Card.Id}={o.LeaveCost:0.###}")));
        _roomBudget = incoming;
        _fallbackOrder = RecommendationEngine.FallbackPicks(result.Options).Select(o => FormattableString.Invariant($"{o.Id}={o.Score:0.###}")).ToList();
        _fundOrder = result.Options.FirstOrDefault(o => o.Rank == 1) is { SellToBuy.Count: > 0 } fund && !string.IsNullOrEmpty(fund.Card.Id)
            ? fund.SellToBuy.Prepend(fund.Card.Id!).ToList() : new List<string>();
    }

    /// <summary>승률로 1순위가 바뀔 수 있어 아직 정해지지 않음: 자동 진행이 기다리게 "계산 중"으로 둔다.</summary>
    private bool _oddsPending;

    private void EndOddsWait(int version)
    {
        if (version != _applyVersion || !_oddsPending)
            return;
        _oddsPending = false;
        WriteOverlay(_overlayOptions);
    }

    private async Task ShowWinOdds(GameSnapshot snapshot, AdvisorResult result, int version)
    {
        WinOdds? odds;
        var stood = false;
        try
        {
            (odds, stood) = await Task.Run(() => BattleSimulator.StopWhen(() => version != Volatile.Read(ref _computeVersion), () => (_engine.WinOddsFor(snapshot, result, () => version == _applyVersion),
                TenWinOdds.LastStandUsed(snapshot, _battles.Recent(40)))));
        }
        catch
        {
            EndOddsWait(version);
            return;
        }
        if (odds is null || version != _applyVersion)
        {
            EndOddsWait(version);
            return;
        }
        // 리롤이 1순위면 그대로 둔다(모의 판에서 시험하지 않은 경우).
        if (_oddsPending && RecommendationEngine.PreferByOdds(result.Options, odds))
            SetPurchaseOrders(result);
        _oddsPending = false;
        result.WinNow = odds.Now;
        result.TenWin = _tenWin = TenWinOdds.For(snapshot, odds.Now, stood);
        _tenWinDeck = odds.Now;
        foreach (var o in result.Options)
            if (odds.ByOption.TryGetValue(o.Card, out var then))
            {
                o.WinChance = then;
                o.TenWinChance = TenWinOdds.For(snapshot, then, stood)?.Chance;
                o.Reasons = o.Reasons.Prepend(Lang.F($"승률 {odds.Now:P0} → {then:P0}")).ToList();
            }
        _choices.Score(result);
        SelectionTitle += Lang.F($" · 지금 승률 {odds.Now:P0}(과거 상대 {odds.Opponents}명)") + (_tenWin is { } ten ? Lang.F($" · 10승 약 {ten.Chance:P0}({ten.Low:P0}~{ten.High:P0})") : "");
        var rows = OptionRowsFor(result, snapshot);
        Replace(Options, rows.Select(o => o.Row));
        WriteOverlay(rows);
    }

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
            lines.Add(Lang.F($"30초 동안: {stats}"));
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
            lines.Add(Lang.T("지금 배치가 가장 좋습니다."));
        if (!plan.Unchanged && plan.Board.Count > 0)
        {
            // 위 그림 줄은 "추천" 배치다(지금 보드가 아님). 헷갈리지 않게 지금 순서와 추천 순서를 글로도 적는다.
            string Order(IEnumerable<CardInfo> cards) => string.Join(" · ", cards.Select(c => _presenter.Name(c.DisplayName)));
            var currentOrder = Order(Snapshot?.Board.Where(c => c.IsItem).OrderBy(c => c.Socket ?? 99) ?? Enumerable.Empty<CardInfo>());
            var recommended = Order(plan.Board.OrderBy(b => b.Socket).Select(b => b.Card));
            if (plan.FromStash.Count == 0 && plan.ToStash.Count == 0)
                lines.Add(Lang.T("같은 아이템으로 자리만 바꾸면 됩니다 (위 그림은 추천 배치)."));
            lines.Add(Lang.F($"지금: {currentOrder}"));
            lines.Add(Lang.F($"추천: {recommended}"));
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
            // 차이가 작으면(2% 미만) 그렇다고 밝힌다: 자리 바꾸기는 공짜라 추천은 하되, 사용자가 "거의 같은데 왜 추천해?"라고 헷갈림.
            if (diff.Length > 0 && plan.Current is { Power: > 0 } c0 && Math.Abs(planned.Power - c0.Power) < c0.Power * 0.02)
                diff += Lang.F($" — 차이 {(planned.Power - c0.Power) / c0.Power * 100:+0.0;-0.0}%로 작음: 공짜 교체라 추천만 함, 안 해도 거의 같음");
        }
        PlacementPerformance = performance.Length == 0 ? "" : Lang.F($"이 배치로 {(plan.Planned ?? plan.Current)?.Seconds ?? 30}초 동안: {performance}");
        // 게임 화면 아래쪽(내 영웅 밑) 오버레이: 지금 보드의 30초 전투, 추천대로 바꾸면 얼마나 세지는지.
        _overlaySummary = plan.Current is { } now ? Lang.F($"지금 보드 {now.Seconds}초: {BattleSummary(now)}") : "";
        _overlaySummary2 = plan.Current is { } cur && plan.Planned is { } next && !plan.Unchanged && next.Power - cur.Power >= 0.5
            ? Lang.F($"추천 배치로 바꾸면 전투력 +{next.Power - cur.Power:0}")
            : plan.WorthMoving ? Lang.F($"추천 배치로 바꾸면 이길 확률 +{plan.WinGain * 100:0}%p") : "";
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
        if (!plan.WorthMoving || Snapshot?.State == "Pedestal")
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
            var label = p.FromStash ? Lang.F($"보관함 → {i + 1}번째") : Lang.F($"→ {i + 1}번째");
            lines.Add(string.Join("\t", p.Card.Id!, label, "", p.FromStash ? "#2EA043" : "#0078D4", "", ""));
        }
        foreach (var c in plan.ToStash.Where(c => !string.IsNullOrEmpty(c.Id)))
            lines.Add(string.Join("\t", c.Id!, Lang.T("↓ 보관함으로"), "", "#C0392B", "", ""));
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
        var damageParts = new[] { (Lang.T("피해"), T("피해")), (Lang.T("독 피해"), T("독 피해")), (Lang.T("화상 피해"), T("화상 피해")) }
            .Where(x => x.Item2 >= 0.5).Select(x => $"{x.Item1} {x.Item2:0}");
        var parts = new List<string> { Lang.F($"총 피해 {r.TotalDamage:0}") + (r.TotalDamage > 0 ? $" ({string.Join(" · ", damageParts)})" : "") };
        if (r.Sustain >= 0.5)
            parts.Add(Lang.F($"버티기 {r.Sustain:0}"));
        if (T("빙결") >= 0.05)
            parts.Add(Lang.F($"빙결 {T("빙결"):0.#}초"));
        if (T("감속") >= 0.05)
            parts.Add(Lang.F($"감속 {T("감속"):0.#}초"));
        return string.Join(" · ", parts);
    }

    /// <summary>오버레이 내역 칩: "속성|이름|값"(속성은 게임 키워드 아이콘 · 색을 찾는 열쇠).</summary>
    /// <summary>지금 → 추천 차이를 퍼센트로("+4.5%", "−0.1%", 지금이 0이면 "새로"). 큰 숫자 차이는 한눈에 안 들어와서.</summary>
    private static string Pct(double before, double after)
    {
        if (Math.Abs(before) < 0.5)
            return Math.Abs(after) < 0.5 ? "0%" : Lang.T("새로");
        var p = (after - before) / Math.Abs(before) * 100;
        var text = Math.Abs(p) >= 10 ? $"{Math.Abs(p):0}" : $"{Math.Abs(p):0.#}";
        return text == "0" ? "0%" : $"{(p > 0 ? "+" : "−")}{text}%";
    }

    /// <summary>30초 내역 칩 "속성|이름|값". before 를 주면 값 뒤에 지금 대비 차이(+/−)를 붙이고, 어느 쪽에든 있는 항목은 모두 보인다.</summary>
    private static IEnumerable<string> BattleStats(BattleResult r, BattleResult? before = null)
    {
        static double T(BattleResult x, string k) => x.Totals.TryGetValue(k, out var v) ? v : 0;
        var rows = new (string Attr, string Label, Func<BattleResult, double> Get, bool Seconds)[]
        {
            ("DamageAmount", Lang.T("피해"), x => T(x, "피해"), false),
            ("PoisonApplyAmount", Lang.T("독"), x => T(x, "독 피해"), false),
            ("BurnApplyAmount", Lang.T("연소"), x => T(x, "화상 피해"), false),
            ("ShieldApplyAmount", Lang.T("보호막"), x => T(x, "보호막"), false),
            ("HealAmount", Lang.T("회복"), x => T(x, "회복") + T(x, "재생 회복"), false),
            ("FreezeAmount", Lang.T("빙결"), x => T(x, "빙결"), true),
            ("SlowAmount", Lang.T("감속"), x => T(x, "감속"), true),
            ("HasteAmount", Lang.T("가속"), x => T(x, "가속"), true),
        };
        foreach (var (attr, label, get, seconds) in rows)
        {
            var v = get(r);
            var b = before is null ? 0 : get(before);
            var min = seconds ? 0.05 : 0.5;
            if (v < min && b < min)
                continue;
            var text = seconds ? Lang.F($"{v:0.#}초") : $"{v:N0}";
            if (before is not null)
            {
                var d = v - b;
                if (Math.Abs(d) >= min)
                    text += $" ({Pct(b, v)})";
            }
            yield return $"{attr}|{label}|{text}";
        }
    }

    private static string BattleDifference(BattleResult before, BattleResult after)
    {
        var parts = new List<string>();
        void Part(string label, double delta, string unit = "")
        {
            if (Math.Abs(delta) >= (unit.Length > 0 ? 0.05 : 0.5))
                parts.Add($"{label} {(delta > 0 ? "+" : "−")}{(unit.Length > 0 ? Math.Abs(delta).ToString("0.#") : Math.Abs(delta).ToString("N0"))}{unit}");
        }
        Part(Lang.T("전투력"), after.Power - before.Power);
        Part(Lang.T("총 피해"), after.TotalDamage - before.TotalDamage);
        Part(Lang.T("버티기"), after.Sustain - before.Sustain);
        Part(Lang.T("묶기"), after.Control - before.Control, Lang.T("초"));
        // 30초 합계는 같은데 전투력만 오르면: 같은 피해가 더 일찍 들어간다(전투력은 이른 피해에 무게를 더 준다).
        if (parts.Count == 1 && after.Power > before.Power)
        {
            var early = Enumerable.Range(1, Math.Max(1, after.Seconds)).Select(sec => (sec, d: after.DamageAt(sec) - before.DamageAt(sec)))
                .FirstOrDefault(x => Math.Abs(x.d) >= 1);
            parts.Add(early.sec > 0
                ? Lang.F($"{after.Seconds}초 합계는 같고 피해가 더 일찍 들어감({early.sec}초까지 {before.DamageAt(early.sec):N0} → {after.DamageAt(early.sec):N0})")
                : Lang.F($"{after.Seconds}초 합계는 같고 피해가 조금 더 일찍 들어감"));
        }
        return string.Join(" · ", parts);
    }

    private List<string> _heroLines = new();

    private static List<string> HeroPickLines(BuildCatalog? catalog)
    {
        var builds = catalog?.Builds ?? new List<BuildGuide>();
        var mine = builds.Count(b => b.NameKo?.StartsWith("내 ", StringComparison.Ordinal) == true);
        return builds.Count == 0
            ? new List<string> { Lang.T("빌드 가이드 없음: 전투력 계산만으로 추천") }
            : new List<string> { Lang.F($"목표 빌드 {builds.Count}개") + (mine > 0 ? Lang.F($"(내 덱 {mine}개)") : "") };
    }

    private void Clear()
    {
        _tenWin = null;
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
        TargetText = Lang.T("목표 빌드: 아직 없음");
        BuildButtonText = Lang.T("목표 빌드 ▾");
        PlacementBuildText = "";
        _buildIcons = new List<string>();
        _builds = AdvisorResult.Empty;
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
        "Choice" => Lang.T("상점 / 선택"),
        "Encounter" => Lang.T("이벤트"),
        "LevelUp" => Lang.T("레벨업 (스킬 선택)"),
        "Loot" => Lang.T("전리품"),
        "Pedestal" => Lang.T("페데스탈"),
        "Combat" => Lang.T("전투 중"),
        "PVPCombat" => Lang.T("PvP 전투 중"),
        "NewRun" => Lang.T("새 런"),
        "EndRunVictory" => Lang.T("런 승리"),
        "EndRunDefeat" => Lang.T("런 종료"),
        "Shutdown" => Lang.T("런 정리 중"),
        "TournamentWaitingRoom" => Lang.T("토너먼트 대기실"),
        "TournamentPvpChoice" => Lang.T("토너먼트 상대 고르기"),
        null or "" => Lang.T("불러오는 중"),
        _ => state,
    };

    /// <summary>상점 리롤 점수 한 줄(리롤할 수 없거나 상인이 아니면 빈 문자열).</summary>
    public string RerollText { get; private set; } = "";

    private static string SelectionLabel(GameSnapshot s)
    {
        if (s.State == "Pedestal" && s.Selection.Count == 0)
            return Lang.T("받침대: 어느 아이템에 올릴지 (전투력 순)");
        if (s.Selection.Count == 0)
            return Lang.T("지금 고를 선택지가 없습니다");
        var reroll = s.RerollCost is int cost ? Lang.F($" · 리롤 {cost}G") + (s.RerollsRemaining is int left ? Lang.F($" (남은 {left}회)") : "") : "";
        return Lang.F($"선택지 {s.Selection.Count}개{reroll}");
    }
}
