using System.Windows;
using System.Windows.Media;

namespace BazaarAdvisor.Support.UI.Units;

public class BazaarWindow : Window
{
    static BazaarWindow()
    {
        DefaultStyleKeyProperty.OverrideMetadata(typeof(BazaarWindow),
            new FrameworkPropertyMetadata(typeof(BazaarWindow)));
    }

    public BazaarWindow()
    {
        // 창 모서리를 둥글게(3) 그리려면 창 자체가 투명해야 하고, 투명 창은 WindowStyle=None이어야 한다.
        // 테마 스타일은 창 핸들이 생긴 뒤에 붙을 수 있어 AllowsTransparency를 스타일로 주면 예외가 나므로 여기서 정한다.
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = System.Windows.Media.Brushes.Transparent;
    }

    /// <summary>타이틀바 가운데에 표시할 앱별 콘텐츠(예: 화면 전환 버튼).</summary>
    public static readonly DependencyProperty TitleBarContentProperty =
        DependencyProperty.Register(
            nameof(TitleBarContent), typeof(object), typeof(BazaarWindow),
            new PropertyMetadata(null));

    public object? TitleBarContent
    {
        get => GetValue(TitleBarContentProperty);
        set => SetValue(TitleBarContentProperty, value);
    }

    /// <summary>타이틀바에 창 제목을 표시할지 여부. 제목을 다른 곳(메뉴 등)에 두는 창은 끈다.</summary>
    public static readonly DependencyProperty ShowTitleTextProperty =
        DependencyProperty.Register(
            nameof(ShowTitleText), typeof(bool), typeof(BazaarWindow),
            new PropertyMetadata(true));

    public bool ShowTitleText
    {
        get => (bool)GetValue(ShowTitleTextProperty);
        set => SetValue(ShowTitleTextProperty, value);
    }

    /// <summary>타이틀바 맨 왼쪽(제목 앞)에 표시할 앱별 콘텐츠(예: 설정 버튼).</summary>
    public static readonly DependencyProperty TitleBarLeftContentProperty =
        DependencyProperty.Register(
            nameof(TitleBarLeftContent), typeof(object), typeof(BazaarWindow),
            new PropertyMetadata(null));

    public object? TitleBarLeftContent
    {
        get => GetValue(TitleBarLeftContentProperty);
        set => SetValue(TitleBarLeftContentProperty, value);
    }

    /// <summary>타이틀바 오른쪽(최소화 버튼 앞)에 표시할 앱별 콘텐츠(예: 계정 로그인 상태).</summary>
    public static readonly DependencyProperty TitleBarRightContentProperty =
        DependencyProperty.Register(
            nameof(TitleBarRightContent), typeof(object), typeof(BazaarWindow),
            new PropertyMetadata(null));

    public object? TitleBarRightContent
    {
        get => GetValue(TitleBarRightContentProperty);
        set => SetValue(TitleBarRightContentProperty, value);
    }

    /// <summary>
    /// 창 배경(본문·타이틀바)의 불투명도(0.1~1). 게임 위에 "항상 위"로 띄워 둘 때 낮춰서 게임이 비쳐 보이게 한다.
    /// 글자와 버튼은 그대로 또렷하게 두고 배경만 투명해진다.
    /// </summary>
    public static readonly DependencyProperty BackgroundOpacityProperty =
        DependencyProperty.Register(
            nameof(BackgroundOpacity), typeof(double), typeof(BazaarWindow),
            new PropertyMetadata(1.0, (d, _) => ((BazaarWindow)d).UpdateChromeBrushes()));

    public double BackgroundOpacity
    {
        get => (double)GetValue(BackgroundOpacityProperty);
        set => SetValue(BackgroundOpacityProperty, value);
    }

    private static readonly DependencyPropertyKey ChromeBackgroundPropertyKey =
        DependencyProperty.RegisterReadOnly(
            nameof(ChromeBackground), typeof(Brush), typeof(BazaarWindow),
            new PropertyMetadata(Frozen(0x1E, 1.0)));

    public static readonly DependencyProperty ChromeBackgroundProperty = ChromeBackgroundPropertyKey.DependencyProperty;

    /// <summary>본문 배경(#1E1E1E에 BackgroundOpacity 적용).</summary>
    public Brush ChromeBackground => (Brush)GetValue(ChromeBackgroundProperty);

    private static readonly DependencyPropertyKey TitleBarBackgroundPropertyKey =
        DependencyProperty.RegisterReadOnly(
            nameof(TitleBarBackground), typeof(Brush), typeof(BazaarWindow),
            new PropertyMetadata(Frozen(0x2D, 1.0)));

    public static readonly DependencyProperty TitleBarBackgroundProperty = TitleBarBackgroundPropertyKey.DependencyProperty;

    /// <summary>타이틀바 배경(#2D2D2D에 BackgroundOpacity 적용). 완전히 투명해지면 창을 못 잡으니 조금 더 진하게 둔다.</summary>
    public Brush TitleBarBackground => (Brush)GetValue(TitleBarBackgroundProperty);

    private void UpdateChromeBrushes()
    {
        var opacity = Math.Clamp(BackgroundOpacity, 0.1, 1.0);
        SetValue(ChromeBackgroundPropertyKey, Frozen(0x1E, opacity));
        SetValue(TitleBarBackgroundPropertyKey, Frozen(0x2D, Math.Min(1.0, opacity + 0.2)));
    }

    private static Brush Frozen(byte gray, double opacity)
    {
        var brush = new SolidColorBrush(Color.FromArgb((byte)Math.Round(opacity * 255), gray, gray, gray));
        brush.Freeze();
        return brush;
    }

    protected override void OnStateChanged(EventArgs e)
    {
        base.OnStateChanged(e);
        if (WindowState == WindowState.Maximized)
            MaxHeight = SystemParameters.WorkArea.Height;
        else
            MaxHeight = double.PositiveInfinity;
    }
}
