using System.Windows;

namespace BazaarAdvisor.Forms;

/// <summary>빌드에 따라 들어가고 빠지는 기능(Directory.Build.props).</summary>
public static class Features
{
    /// <summary>자동 진행(추천 진행 · 판 이어 하기). 릴리즈 빌드에는 없다.</summary>
#if AUTOPLAY
    public static bool AutoPlay => true;
#else
    public static bool AutoPlay => false;
#endif

    public static Visibility AutoPlayVisibility => AutoPlay ? Visibility.Visible : Visibility.Collapsed;
}
