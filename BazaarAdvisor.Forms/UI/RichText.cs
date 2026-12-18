using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using BazaarAdvisor.Forms.ViewModels;

namespace BazaarAdvisor.Forms.UI;

/// <summary>
/// TextBlock 에 조각(TextSegment) 목록을 붙인다: 카드 이름은 금색으로, 마우스를 올리면 카드 그림, 누르면 bazaardb.gg.
/// </summary>
public static class RichText
{
    public static readonly DependencyProperty SegmentsProperty = DependencyProperty.RegisterAttached(
        "Segments", typeof(IReadOnlyList<TextSegment>), typeof(RichText),
        new PropertyMetadata(null, (d, e) => Build((TextBlock)d, e.NewValue as IReadOnlyList<TextSegment>)));

    public static void SetSegments(DependencyObject d, IReadOnlyList<TextSegment>? value) => d.SetValue(SegmentsProperty, value);
    public static IReadOnlyList<TextSegment>? GetSegments(DependencyObject d) => (IReadOnlyList<TextSegment>?)d.GetValue(SegmentsProperty);

    private static void Build(TextBlock block, IReadOnlyList<TextSegment>? segments)
    {
        block.Inlines.Clear();
        if (segments is null)
            return;
        foreach (var s in segments)
        {
            var run = new Run(s.Text);
            if (s.IsCard)
            {
                run.Foreground = new SolidColorBrush(Color.FromRgb(0xE3, 0xB3, 0x41));
                run.FontWeight = FontWeights.SemiBold;
                run.Cursor = Cursors.Hand;
                run.ToolTip = CardTip(s);
                var url = s.DbUrl;
                run.MouseLeftButtonUp += (_, _) => Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
            }
            block.Inlines.Add(run);
        }
    }

    private static object CardTip(TextSegment s)
    {
        var panel = new StackPanel();
        if (s.Image is not null)
            panel.Children.Add(new Image { Source = s.Image, Width = 128, Height = 128, Stretch = Stretch.Uniform });
        panel.Children.Add(new TextBlock { Text = s.Text, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 4, 0, 0) });
        return panel;
    }
}
