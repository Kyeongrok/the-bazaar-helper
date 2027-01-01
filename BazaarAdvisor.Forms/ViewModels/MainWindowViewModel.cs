using System.Windows;
using BazaarAdvisor.Forms.UI.Views;
using BazaarAdvisor.Main.Services;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace BazaarAdvisor.Forms.ViewModels;

public partial class MainWindowViewModel : ObservableObject
{
    private readonly AdvisorViewModel _advisor;

    /// <summary>오른쪽 세로 바의 전투 기록 아이콘이 쓴다.</summary>
    public AdvisorViewModel Advisor => _advisor;
    private readonly GuideViewModel _guide;
    private readonly IGameStateWatcher _watcher;
    private readonly IPluginInstaller _installer;
    private readonly AppSettings _settings;
    private readonly ITranslator _translator;

    private bool _pluginOutdated;
    private object? _advisorPage;
    private object? _guidePage;

    public MainWindowViewModel(
        AdvisorViewModel advisor,
        GuideViewModel guide,
        IGameStateWatcher watcher,
        IPluginInstaller installer,
        AppSettings settings,
        ITranslator translator)
    {
        _translator = translator;
        _advisor = advisor;
        _guide = guide;
        _watcher = watcher;
        _installer = installer;
        _settings = settings;
        // 타이틀바 ▶/■: 게임이 켜져 있는지 1초마다 본다(켜져 있으면 끄기 버튼).
        _gameTimer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _gameTimer.Tick += (_, _) =>
        {
            GameRunning = System.Diagnostics.Process.GetProcessesByName("TheBazaar").Length > 0;
            RefreshRuns();
        };
        _runCount = settings.RunCount;
        _gameTimer.Start();
        GameRunning = System.Diagnostics.Process.GetProcessesByName("TheBazaar").Length > 0;
        _alwaysOnTop = settings.AlwaysOnTop;
        _advisor.ShowCardEffects = settings.ShowCardEffects;
        BattleSimulator.FullLength = settings.FullLengthFights;
        _advisor.ShowAppOpponent = settings.ShowAppOpponent;
        _advisor.ShowAppOptions = settings.ShowAppOptions;
        _advisor.IsMainPlacementVisible = settings.ShowMainPlacement;
        _advisor.MainPlacementChanged = v => { _settings.ShowMainPlacement = v; _settings.Save(); };
        CardTiles.ImageWidths = settings.ImageWidths;
        CardTiles.ImageHeights = settings.ImageHeights;
        CardTiles.ImageZooms = settings.ImageZooms;
        CardTiles.ImageOffsetsX = settings.ImageOffsetsX;
        CardTiles.ImageOffsetsY = settings.ImageOffsetsY;
        _advisor.ShowGameOverlay = settings.ShowGameOverlay;
        _advisor.OverlayOpacity = settings.OverlayOpacity;
        _advisor.OverlayPosition = settings.OverlayPosition;
        _advisor.OverlayFontScale = settings.OverlayFontScale;
        _advisor.OverlayBoardScale = settings.OverlayBoardScale;
        _advisor.OverlayBorderWidth = settings.OverlayBorderWidth;
        _advisor.OverlayBorderBest = settings.OverlayBorderBest;
        _advisor.OverlayBorderChange = settings.OverlayBorderChange;
        _advisor.OverlayPanelOpacity = settings.OverlayPanelOpacity;
        _advisor.OverlayBadges = settings.OverlayBadges;
        _advisor.OverlayMoves = settings.OverlayMoves;
        _advisor.OverlayBottomLine = settings.OverlayBottomLine;
        _advisor.OverlayOptionsPanel = settings.OverlayOptionsPanel;
        _advisor.GameHotkeys = settings.GameHotkeys;
        _advisor.HotkeyBindings = settings.HotkeyBindings;
        _advisor.StartPlayMode = settings.StartPlayMode ?? "";
        _advisor.AutoStepCount = settings.AutoStepCount;
        _advisor.Header.SetHidden(settings.HiddenHeaderItems);
        _advisor.OverlayPlacementPanel = settings.OverlayPlacementPanel;
        _advisor.OverlayOpponentPanel = settings.OverlayOpponentPanel;
        _advisor.OverlayBuildPanel = settings.OverlayBuildPanel;
        _advisor.OverlayReviewPanel = settings.OverlayReviewPanel;

        _advisor.SnapshotApplied += snapshot =>
        {
            ConnectionText = Lang.F($"● {DateTime.Now:HH:mm:ss} 갱신") + (_pluginOutdated ? Lang.T(" · 플러그인 업데이트 필요") : "");
            ConnectionBrush = _pluginOutdated ? "#D4A017" : "#2EA043";
            _guide.Refresh(snapshot.Hero);
        };
    }

    /// <summary>설정 창에서 확인을 눌렀을 때(창 쪽에서 항상 위 등 즉시 반영).</summary>
    public event Action? SettingsChanged;

    /// <summary>설정 창에서 투명도 슬라이더를 움직이는 동안 바로 보여 주기(창이 반영).</summary>
    public event Action<double>? OpacityPreview;

    /// <summary>설정 창에서 글자 크기 슬라이더를 움직이는 동안 바로 보여 주기.</summary>
    public event Action<double>? FontSizePreview;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsAdvisorActive))]
    [NotifyPropertyChangedFor(nameof(IsGuideActive))]
    private object? _currentPage;

    public bool IsAdvisorActive => ReferenceEquals(CurrentPage, _advisorPage);
    public bool IsGuideActive => ReferenceEquals(CurrentPage, _guidePage);

    private readonly System.Windows.Threading.DispatcherTimer _gameTimer;

    /// <summary>게임(TheBazaar.exe)이 켜져 있는지: 타이틀바 버튼이 실행(▶) 또는 끄기(■).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(GameButtonIcon))]
    [NotifyPropertyChangedFor(nameof(GameButtonTip))]
    private bool _gameRunning;

    public string GameButtonIcon => GameRunning ? "\uE71A" : "\uE768";
    public string GameButtonTip => GameRunning ? Lang.T("게임 끄기") : Lang.T("게임 실행 (Steam)");

    private static readonly string s_runRequest = System.IO.Path.Combine(GamePaths.AdvisorData, "run-request.txt");
    private static readonly string s_runStatus = System.IO.Path.Combine(GamePaths.AdvisorData, "run-status.txt");
    private DateTime _runAskedAt;

    /// <summary>오른쪽 바: 이어서 할 판 수(사용자 "런을 몇번 할지도 지정 할 수 있게").</summary>
    [ObservableProperty]
    private double _runCount;

    partial void OnRunCountChanged(double value)
    {
        _settings.RunCount = (int)Math.Clamp(value, 1, 99);
        _settings.Save();
    }

    /// <summary>판 이어 하기가 도는 중이거나 게임이 요청을 받기를 기다리는 중(버튼이 "멈춤").</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(RunButtonText))]
    private bool _runsActive;

    public string RunButtonText => RunsActive ? Lang.T("멈춤") : Lang.T("시작");

    /// <summary>버튼 아래 작은 글: "2/5판" · 시작 모드.</summary>
    [ObservableProperty]
    private string _runsText = "";

    [ObservableProperty]
    private string _runsTip = "";

    /// <summary>시작: 판 수를 플러그인에 넘긴다(게임이 꺼져 있으면 켠다). 도는 중이면 멈춘다.</summary>
    [RelayCommand]
    private void ToggleRuns()
    {
        if (!Features.AutoPlay)
            return;
        try
        {
            if (RunsActive)
            {
                // 게임이 아직 안 받은 요청은 지우면 끝, 도는 중이면 멈추라고 알린다.
                if (GameRunning)
                    System.IO.File.WriteAllText(s_runRequest, "0");
                else
                    System.IO.File.Delete(s_runRequest);
                _runAskedAt = default;
            }
            else
            {
                System.IO.File.WriteAllText(s_runRequest, _settings.RunCount.ToString());
                _runAskedAt = DateTime.UtcNow;
                if (!GameRunning)
                    LaunchGame();
            }
        }
        catch (System.IO.IOException)
        {
            // 플러그인이 읽는 중: 다시 누르면 된다.
        }
        RefreshRuns();
    }

    private void RefreshRuns()
    {
        var mode = _settings.StartPlayMode switch { "Ranked" => Lang.T("랭크"), "Unranked" => Lang.T("일반"), "Tournament" => Lang.T("토너먼트"), _ => Lang.T("마지막 모드") };
        var waiting = _runAskedAt != default && System.IO.File.Exists(s_runRequest);
        if (waiting && DateTime.UtcNow - _runAskedAt > TimeSpan.FromMinutes(5))
        {
            // 옛 플러그인은 이 요청을 모른다.
            System.IO.File.Delete(s_runRequest);
            _runAskedAt = default;
            waiting = false;
            RunsNote = Lang.T("게임이 받지 않았습니다. 게임을 끄고 플러그인을 설치한 뒤 다시 켜세요");
        }
        string[] status = Array.Empty<string>();
        try
        {
            if (GameRunning && System.IO.File.Exists(s_runStatus))
                status = System.IO.File.ReadAllText(s_runStatus).Split('\t');
        }
        catch (System.IO.IOException)
        {
            return; // 쓰는 중이면 다음 초에.
        }
        var looping = status.Length >= 4 && status[0] == "1";
        if (status.Length >= 4 && !waiting && status[3].Length > 0)
            RunsNote = status[3];
        if (looping || waiting)
            RunsNote = "";
        RunsActive = looping || waiting;
        RunsText = looping && int.TryParse(status[1], out var done) && int.TryParse(status[2], out var total) ? Lang.F($"{Math.Min(done + 1, total)}/{total}판") : waiting ? Lang.T("대기 중") : mode;
        RunsTip = RunsActive
            ? Lang.T("자동 진행과 남은 판을 멈춥니다(하던 판은 그대로 남음)")
            : Lang.F($"정한 판 수만큼 추천대로 자동으로 이어서 합니다. 하던 판이 있으면 그 판부터 셉니다.\n시작 모드: {mode} (설정에서 바꿈) · 캐릭터: 게임에서 고른 것") + (RunsNote.Length > 0 ? Lang.F($"\n지난번: {RunsNote}") : "");
    }

    private string RunsNote { get; set; } = "";

    /// <summary>타이틀바 오른쪽 연결 상태.</summary>
    [ObservableProperty]
    private string _connectionText = Lang.T("● 게임 대기 중");

    [ObservableProperty]
    private string _connectionBrush = "#888888";

    public void InitializePages(object advisorPage, object guidePage)
    {
        _advisorPage = advisorPage;
        _guidePage = guidePage;
        CurrentPage = _advisorPage;
    }

    /// <summary>창이 뜬 뒤 호출. 상태 파일 감시를 시작하고, 플러그인이 없으면 안내한다.</summary>
    public void Initialize()
    {
        _watcher.Start();
        _advisor.Initialize();

        if (!_installer.IsInstalled(_settings.GameDirectory))
        {
            ConnectionText = Lang.T("● 플러그인 미설치");
            ConnectionBrush = "#C42B1C";
        }
        else
        {
            CheckPluginVersion();
        }

        _ = CheckForUpdateAsync();
    }

    /// <summary>설치판이면 GitHub 릴리즈에서 새 버전을 받아 두고 다시 시작할지 묻는다. 단일 exe · zip · 직접 빌드한 것은 아무 일도 하지 않는다.</summary>
    private async Task CheckForUpdateAsync()
    {
        try
        {
            var updater = new UpdateService();
            var version = await updater.DownloadNewVersionAsync();
            if (version is null)
                return;
            var restart = MessageBox.Show(
                Lang.F($"새 버전 {version}을 받았습니다.\n지금 다시 시작해 업데이트할까요?\n(아니요를 누르면 다음에 헬퍼를 켤 때 적용됩니다)"),
                Lang.T("업데이트"), MessageBoxButton.YesNo, MessageBoxImage.Information) == MessageBoxResult.Yes;
            if (restart)
                updater.ApplyAndRestart();
        }
        catch (Exception)
        {
            // 네트워크가 없거나 GitHub 이 막혀도 헬퍼는 그대로 쓴다. 다음에 켤 때 다시 본다.
        }
    }

    /// <summary>게임에 깔린 플러그인이 옛 버전이면 타이틀바에 알린다(게임을 끄고 설정에서 다시 설치).</summary>
    private void CheckPluginVersion()
    {
        _pluginOutdated = _installer.IsOutdated(_settings.GameDirectory);
        if (_pluginOutdated)
        {
            ConnectionText = Lang.T("● 플러그인 업데이트 필요");
            ConnectionBrush = "#D4A017";
        }
        else if (ConnectionText == Lang.T("● 플러그인 업데이트 필요"))
        {
            ConnectionText = Lang.T("● 게임 대기 중");
            ConnectionBrush = "#888888";
        }
    }

    /// <summary>타이틀바 핀 버튼: 게임 위에 띄워 두기. 누르면 바로 반영하고 저장한다.</summary>
    [ObservableProperty]
    private bool _alwaysOnTop;

    [RelayCommand]
    private void ToggleAlwaysOnTop()
    {
        AlwaysOnTop = !AlwaysOnTop;
        _settings.AlwaysOnTop = AlwaysOnTop;
        _settings.Save();
        SettingsChanged?.Invoke();
    }

    /// <summary>
    /// 타이틀바 설치 아이콘: 앱에 들어 있는 플러그인을 게임 폴더(BepInEx\plugins)에 복사한다.
    /// 게임이 켜져 있으면 DLL이 잠겨 있으므로 끄라고만 알린다. 결과는 타이틀바 상태 글자로 보여 준다.
    /// </summary>
    [RelayCommand]
    private void InstallPlugin()
    {
        if (System.Diagnostics.Process.GetProcessesByName("TheBazaar").Length > 0)
        {
            ConnectionText = Lang.T("● 게임을 끈 뒤 플러그인 설치를 누르세요");
            ConnectionBrush = "#D4A017";
            return;
        }
        try
        {
            _installer.Install(_settings.GameDirectory);
            _pluginOutdated = false;
            ConnectionText = Lang.T("● 플러그인 설치됨 — 게임을 실행하세요");
            ConnectionBrush = "#2EA043";
        }
        catch (Exception ex)
        {
            ConnectionText = Lang.T("● 플러그인 설치 실패: ") + ex.Message;
            ConnectionBrush = "#E5534B";
        }
    }

    /// <summary>The Bazaar의 Steam 앱 번호(steamapps\appmanifest_1617400.acf).</summary>
    private const string SteamAppId = "1617400";

    /// <summary>
    /// 타이틀바 ▶: 게임을 Steam으로 실행한다(Steam 로그인·업데이트를 거치도록). 이미 켜져 있으면 아무것도 안 한다.
    /// Steam 주소를 못 열면 게임 폴더의 TheBazaar.exe를 직접 띄운다.
    /// </summary>
    [RelayCommand]
    private void LaunchGame()
    {
        // 켜져 있으면 끈다(사용자 "게임 실행 버튼은 게임이 실행 중이면 끄는 버튼으로"): 창 닫기를 먼저 보내고, 3초 안에 안 꺼지면 강제로.
        var running = System.Diagnostics.Process.GetProcessesByName("TheBazaar");
        if (running.Length > 0)
        {
            ConnectionText = Lang.T("● 게임 끄는 중…");
            ConnectionBrush = "#888888";
            foreach (var p in running)
            {
                var proc = p;
                _ = Task.Run(() =>
                {
                    try
                    {
                        proc.CloseMainWindow();
                        if (!proc.WaitForExit(3000))
                            proc.Kill();
                    }
                    catch
                    {
                        // 이미 꺼졌다.
                    }
                });
            }
            return;
        }
        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo($"steam://rungameid/{SteamAppId}") { UseShellExecute = true });
            ConnectionText = Lang.T("● 게임 실행 중…");
            ConnectionBrush = "#888888";
        }
        catch (Exception)
        {
            var exe = System.IO.Path.Combine(_settings.GameDirectory, "TheBazaar.exe");
            if (System.IO.File.Exists(exe))
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(exe) { UseShellExecute = true, WorkingDirectory = _settings.GameDirectory });
            else
                MessageBox.Show(Lang.T("Steam도, 게임 실행 파일도 찾지 못했습니다. 설정에서 게임 폴더를 확인하세요."), Lang.T("게임 실행"),
                    MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    [RelayCommand]
    private void ShowAdvisor() => CurrentPage = _advisorPage;

    [RelayCommand]
    private void ShowGuide() => CurrentPage = _guidePage;

    [RelayCommand]
    private void OpenSettings()
    {
        var previousLanguage = _settings.Language;
        var dialog = new SettingsDialog(_settings, _installer, _watcher.StatePath,
            value => OpacityPreview?.Invoke(value), value => FontSizePreview?.Invoke(value), ApplyOverlaySettings)
        {
            Owner = Application.Current?.MainWindow,
        };
        if (dialog.ShowDialog() == true)
        {
            // 언어는 다시 켜야 바뀐다(고정 표가 켤 때 한 번 만들어진다). 여기서는 카드 번역 파일이 있는지만 본다.
            if (_settings.Language != previousLanguage)
            {
                var found = _translator.SetLocale(_settings.Language);
                _translator.SetLocale(previousLanguage);
                MessageBox.Show(
                    "헬퍼를 껐다 켜면 언어가 바뀝니다.\nRestart the helper to change the language.",
                    Lang.T("언어"), MessageBoxButton.OK, MessageBoxImage.Information);
                if (!found)
                    MessageBox.Show(
                        Lang.T("이 언어의 번역 파일을 찾지 못했습니다. 게임을 한 번 실행하면 받아집니다. 지금은 영어로 표시합니다."),
                        Lang.T("언어"), MessageBoxButton.OK, MessageBoxImage.Information);
            }
            _settings.Save();
            _advisor.ShowCardEffects = _settings.ShowCardEffects;
            BattleSimulator.FullLength = _settings.FullLengthFights;
            ApplyOverlaySettings(_settings);
            CardTiles.ImageWidths = _settings.ImageWidths;
            CardTiles.ImageHeights = _settings.ImageHeights;
            CardTiles.ImageZooms = _settings.ImageZooms;
            CardTiles.ImageOffsetsX = _settings.ImageOffsetsX;
            CardTiles.ImageOffsetsY = _settings.ImageOffsetsY;
            _advisor.Refresh();
            _guide.Rebuild();
        }

        else
            ApplyOverlaySettings(_settings); // 설정 창에서 미리 보인 것을 되돌린다.

        // 취소했으면 원래 투명도로, 확인했으면 새 값으로 창을 맞춘다.
        SettingsChanged?.Invoke();

        if (_installer.IsInstalled(_settings.GameDirectory) && ConnectionText == Lang.T("● 플러그인 미설치"))
        {
            ConnectionText = Lang.T("● 게임 대기 중");
            ConnectionBrush = "#888888";
        }
        if (_installer.IsInstalled(_settings.GameDirectory))
            CheckPluginVersion();
    }

    /// <summary>오버레이 · 앱 표시 설정을 바로 반영한다. 설정 창에서 값을 바꾸는 동안에도 불린다(사용자 "설정에서 바꾸면 실시간으로 반영되게").</summary>
    private void ApplyOverlaySettings(AppSettings s)
    {
        _advisor.ShowAppOpponent = s.ShowAppOpponent;
        _advisor.ShowAppOptions = s.ShowAppOptions;
        _advisor.ShowGameOverlay = s.ShowGameOverlay;
        _advisor.OverlayOpacity = s.OverlayOpacity;
        _advisor.OverlayPosition = s.OverlayPosition;
        _advisor.OverlayFontScale = s.OverlayFontScale;
        _advisor.OverlayBoardScale = s.OverlayBoardScale;
        _advisor.OverlayBorderWidth = s.OverlayBorderWidth;
        _advisor.OverlayBorderBest = s.OverlayBorderBest;
        _advisor.OverlayBorderChange = s.OverlayBorderChange;
        _advisor.OverlayPanelOpacity = s.OverlayPanelOpacity;
        _advisor.OverlayBadges = s.OverlayBadges;
        _advisor.OverlayMoves = s.OverlayMoves;
        _advisor.OverlayBottomLine = s.OverlayBottomLine;
        _advisor.OverlayOptionsPanel = s.OverlayOptionsPanel;
        _advisor.GameHotkeys = s.GameHotkeys;
        _advisor.HotkeyBindings = s.HotkeyBindings;
        _advisor.StartPlayMode = s.StartPlayMode ?? "";
        _advisor.AutoStepCount = s.AutoStepCount;
        _advisor.Header.SetHidden(s.HiddenHeaderItems);
        _advisor.OverlayPlacementPanel = s.OverlayPlacementPanel;
        _advisor.OverlayOpponentPanel = s.OverlayOpponentPanel;
        _advisor.OverlayBuildPanel = s.OverlayBuildPanel;
        _advisor.OverlayReviewPanel = s.OverlayReviewPanel;
        _advisor.RewriteOverlay();
    }
}
