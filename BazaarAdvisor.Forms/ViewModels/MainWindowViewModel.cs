using System.Windows;
using BazaarAdvisor.Forms.UI.Views;
using BazaarAdvisor.Main.Services;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace BazaarAdvisor.Forms.ViewModels;

public partial class MainWindowViewModel : ObservableObject
{
    private readonly AdvisorViewModel _advisor;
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
        _advisor.OverlayBadges = settings.OverlayBadges;
        _advisor.OverlayMoves = settings.OverlayMoves;
        _advisor.OverlayBottomLine = settings.OverlayBottomLine;
        _advisor.OverlayOptionsPanel = settings.OverlayOptionsPanel;
        _advisor.GameHotkeys = settings.GameHotkeys;
        _advisor.HotkeyBindings = settings.HotkeyBindings;
        _advisor.Header.SetHidden(settings.HiddenHeaderItems);
        _advisor.OverlayPlacementPanel = settings.OverlayPlacementPanel;
        _advisor.OverlayOpponentPanel = settings.OverlayOpponentPanel;
        _advisor.OverlayBuildPanel = settings.OverlayBuildPanel;
        _advisor.OverlayReviewPanel = settings.OverlayReviewPanel;

        _advisor.SnapshotApplied += snapshot =>
        {
            ConnectionText = $"● {DateTime.Now:HH:mm:ss} 갱신" + (_pluginOutdated ? " · 플러그인 업데이트 필요" : "");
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

    /// <summary>타이틀바 오른쪽 연결 상태.</summary>
    [ObservableProperty]
    private string _connectionText = "● 게임 대기 중";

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
            ConnectionText = "● 플러그인 미설치";
            ConnectionBrush = "#C42B1C";
        }
        else
        {
            CheckPluginVersion();
        }
    }

    /// <summary>게임에 깔린 플러그인이 옛 버전이면 타이틀바에 알린다(게임을 끄고 설정에서 다시 설치).</summary>
    private void CheckPluginVersion()
    {
        _pluginOutdated = _installer.IsOutdated(_settings.GameDirectory);
        if (_pluginOutdated)
        {
            ConnectionText = "● 플러그인 업데이트 필요";
            ConnectionBrush = "#D4A017";
        }
        else if (ConnectionText == "● 플러그인 업데이트 필요")
        {
            ConnectionText = "● 게임 대기 중";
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
            ConnectionText = "● 게임을 끈 뒤 플러그인 설치를 누르세요";
            ConnectionBrush = "#D4A017";
            return;
        }
        try
        {
            _installer.Install(_settings.GameDirectory);
            _pluginOutdated = false;
            ConnectionText = "● 플러그인 설치됨 — 게임을 실행하세요";
            ConnectionBrush = "#2EA043";
        }
        catch (Exception ex)
        {
            ConnectionText = "● 플러그인 설치 실패: " + ex.Message;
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
        if (System.Diagnostics.Process.GetProcessesByName("TheBazaar").Length > 0)
        {
            ConnectionText = "● 게임이 이미 실행 중입니다";
            return;
        }
        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo($"steam://rungameid/{SteamAppId}") { UseShellExecute = true });
            ConnectionText = "● 게임 실행 중…";
            ConnectionBrush = "#888888";
        }
        catch (Exception)
        {
            var exe = System.IO.Path.Combine(_settings.GameDirectory, "TheBazaar.exe");
            if (System.IO.File.Exists(exe))
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(exe) { UseShellExecute = true, WorkingDirectory = _settings.GameDirectory });
            else
                MessageBox.Show("Steam도, 게임 실행 파일도 찾지 못했습니다. 설정에서 게임 폴더를 확인하세요.", "게임 실행",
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
            value => OpacityPreview?.Invoke(value), value => FontSizePreview?.Invoke(value))
        {
            Owner = Application.Current?.MainWindow,
        };
        if (dialog.ShowDialog() == true)
        {
            if (_settings.Language != previousLanguage && !_translator.SetLocale(_settings.Language))
            {
                MessageBox.Show(
                    "이 언어의 번역 파일을 찾지 못했습니다. 게임을 한 번 실행하면 받아집니다. 지금은 영어로 표시합니다.",
                    "언어", MessageBoxButton.OK, MessageBoxImage.Information);
            }
            _settings.Save();
            _advisor.ShowCardEffects = _settings.ShowCardEffects;
            BattleSimulator.FullLength = _settings.FullLengthFights;
            _advisor.ShowAppOpponent = _settings.ShowAppOpponent;
            _advisor.ShowAppOptions = _settings.ShowAppOptions;
            _advisor.ShowGameOverlay = _settings.ShowGameOverlay;
            _advisor.OverlayOpacity = _settings.OverlayOpacity;
            _advisor.OverlayPosition = _settings.OverlayPosition;
            _advisor.OverlayFontScale = _settings.OverlayFontScale;
            _advisor.OverlayBoardScale = _settings.OverlayBoardScale;
            _advisor.OverlayBadges = _settings.OverlayBadges;
            _advisor.OverlayMoves = _settings.OverlayMoves;
            _advisor.OverlayBottomLine = _settings.OverlayBottomLine;
            _advisor.OverlayOptionsPanel = _settings.OverlayOptionsPanel;
            _advisor.GameHotkeys = _settings.GameHotkeys;
            _advisor.HotkeyBindings = _settings.HotkeyBindings;
            _advisor.Header.SetHidden(_settings.HiddenHeaderItems);
            _advisor.OverlayPlacementPanel = _settings.OverlayPlacementPanel;
            _advisor.OverlayOpponentPanel = _settings.OverlayOpponentPanel;
            _advisor.OverlayBuildPanel = _settings.OverlayBuildPanel;
            _advisor.OverlayReviewPanel = _settings.OverlayReviewPanel;
            _advisor.RewriteOverlay();
            CardTiles.ImageWidths = _settings.ImageWidths;
            CardTiles.ImageHeights = _settings.ImageHeights;
            CardTiles.ImageZooms = _settings.ImageZooms;
            CardTiles.ImageOffsetsX = _settings.ImageOffsetsX;
            CardTiles.ImageOffsetsY = _settings.ImageOffsetsY;
            _advisor.Refresh();
            _guide.Rebuild();
        }

        // 취소했으면 원래 투명도로, 확인했으면 새 값으로 창을 맞춘다.
        SettingsChanged?.Invoke();

        if (_installer.IsInstalled(_settings.GameDirectory) && ConnectionText == "● 플러그인 미설치")
        {
            ConnectionText = "● 게임 대기 중";
            ConnectionBrush = "#888888";
        }
        if (_installer.IsInstalled(_settings.GameDirectory))
            CheckPluginVersion();
    }
}
