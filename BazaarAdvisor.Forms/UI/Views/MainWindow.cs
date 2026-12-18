using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using BazaarAdvisor.Forms.ViewModels;
using BazaarAdvisor.Support.UI.Units;

namespace BazaarAdvisor.Forms.UI.Views;

public class MainWindow : BazaarWindow
{
    static MainWindow()
    {
        DefaultStyleKeyProperty.OverrideMetadata(typeof(MainWindow),
            new FrameworkPropertyMetadata(typeof(MainWindow)));
    }

    public MainWindow(
        MainWindowViewModel viewModel,
        AdvisorViewModel advisorViewModel,
        GuideViewModel guideViewModel,
        AppSettings settings)
    {
        FontScale.Apply(settings.FontSizeOffset);
        DataContext = viewModel;

        // 작업 표시줄·Alt+Tab에 릴리즈 버전을 표시한다(BazaarAdvisor.csproj의 <Version>).
        var version = System.Reflection.Assembly.GetEntryAssembly()?.GetName().Version;
        if (version is not null)
            Title = $"Bazaar Advisor v{version.ToString(3)}";

        // 추천·가이드 화면은 각자 자체 ViewModel을 DataContext로 쓴다(페이지 전환과 무관하게 상태 유지).
        var advisorView = new AdvisorView { DataContext = advisorViewModel };
        var guideView = new GuideView { DataContext = guideViewModel };
        viewModel.InitializePages(advisorView, guideView);

        // 게임 옆에 띄워 두고 쓰는 앱이라 "항상 위"를 설정에서 켤 수 있게 한다.
        // 배경 투명도를 낮추면 게임이 비쳐 보인다(글자·버튼은 그대로).
        ApplySettings(settings);
        // 설정한 실행 위치. 연결된 모니터 밖이면 무시한다(모니터를 뺀 경우 창이 안 보이지 않게).
        if (settings.WindowLeft is { } left && settings.WindowTop is { } top &&
            left >= SystemParameters.VirtualScreenLeft && top >= SystemParameters.VirtualScreenTop &&
            left < SystemParameters.VirtualScreenLeft + SystemParameters.VirtualScreenWidth - 50 &&
            top < SystemParameters.VirtualScreenTop + SystemParameters.VirtualScreenHeight - 50)
        {
            WindowStartupLocation = WindowStartupLocation.Manual;
            Left = left;
            Top = top;
        }
        viewModel.SettingsChanged += () => ApplySettings(settings);
        viewModel.OpacityPreview += ApplyOpacity;
        viewModel.FontSizePreview += FontScale.Apply;

        // H: 상단 상태 줄만 남기고 상세 정보를 숨겼다 펼친다(게임 화면을 가리지 않게).
        // 창이 포커스를 가졌을 때만 동작한다(게임 안 H 입력은 가로채지 않음).
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.H && Keyboard.Modifiers == ModifierKeys.None &&
                e.OriginalSource is not TextBox && viewModel.IsAdvisorActive)
            {
                advisorViewModel.ToggleDetailCommand.Execute(null);
                e.Handled = true;
            }
        };

        Loaded += (_, _) => viewModel.Initialize();
    }

    private void ApplySettings(AppSettings settings)
    {
        FontScale.Apply(settings.FontSizeOffset);
        Topmost = settings.AlwaysOnTop;
        ApplyOpacity(settings.BackgroundOpacity);
    }

    /// <summary>
    /// 창 배경과, 화면 안 카드·칸 배경(PanelBrush / PillBrush 리소스)을 함께 투명하게 한다.
    /// 화면들은 이 브러시를 DynamicResource로 쓰므로 바로 바뀐다.
    /// </summary>
    private void ApplyOpacity(double opacity)
    {
        opacity = Math.Clamp(opacity, AppSettings.MinimumBackgroundOpacity, 1.0);
        BackgroundOpacity = opacity;
        var resources = Application.Current.Resources;
        resources["PanelBrush"] = Frozen(0x25, 0x25, 0x26, Math.Min(1.0, opacity + 0.1));
        resources["PillBrush"] = Frozen(0x2D, 0x2D, 0x2D, Math.Min(1.0, opacity + 0.1));
    }

    private static Brush Frozen(byte r, byte g, byte b, double opacity)
    {
        var brush = new SolidColorBrush(Color.FromArgb((byte)Math.Round(opacity * 255), r, g, b));
        brush.Freeze();
        return brush;
    }

    public override void OnApplyTemplate()
    {
        base.OnApplyTemplate();

        if (GetTemplateChild("PART_MinimizeButton") is Button minimizeButton)
            minimizeButton.Click += (s, e) => WindowState = System.Windows.WindowState.Minimized;

        if (GetTemplateChild("PART_MaximizeButton") is Button maximizeButton)
            maximizeButton.Click += (s, e) =>
                WindowState = WindowState == System.Windows.WindowState.Maximized
                    ? System.Windows.WindowState.Normal
                    : System.Windows.WindowState.Maximized;

        if (GetTemplateChild("PART_CloseButton") is Button closeButton)
            closeButton.Click += (s, e) => Close();
    }
}
