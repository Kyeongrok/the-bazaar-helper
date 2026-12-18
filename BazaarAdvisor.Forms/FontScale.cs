using System.Windows;

namespace BazaarAdvisor.Forms;

/// <summary>
/// 글자 크기 조정. 화면들은 FontSize="{DynamicResource Font13}" 처럼 원래 크기 이름의 리소스를 쓰고,
/// 여기서 그 리소스를 "원래 크기 + 조정값"으로 채운다. 바꾸면 열린 화면에 바로 반영된다.
/// </summary>
public static class FontScale
{
    /// <summary>XAML에서 쓰는 원래 크기들(Font9 … Font22).</summary>
    private static readonly int[] BaseSizes = { 9, 10, 11, 12, 13, 14, 15, 16, 18, 20, 22 };

    public static void Apply(double offset)
    {
        var resources = Application.Current?.Resources;
        if (resources is null)
            return;
        foreach (var size in BaseSizes)
            resources[$"Font{size}"] = Math.Max(6.0, size + offset);
    }
}
