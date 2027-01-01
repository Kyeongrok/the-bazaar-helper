using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using BazaarAdvisor.Main.Services;

namespace BazaarAdvisor.Forms.UI.Views;

/// <summary>
/// "내 선택 비교": 런마다 추천 점수와 실제로 고른 것을 견줘 크게 갈린 것부터 보여 준다
/// (사용자 "니가 준 점수랑 내 선택이랑 비교도 되나").
/// </summary>
public sealed class ChoiceReviewWindow : Window
{
    private static readonly Brush Back = new SolidColorBrush(Color.FromRgb(0x1E, 0x1E, 0x1E));
    private static readonly Brush PanelBrush = new SolidColorBrush(Color.FromRgb(0x2A, 0x2A, 0x2A));
    private static readonly Brush TextBrush = new SolidColorBrush(Color.FromRgb(0xE6, 0xE6, 0xE6));
    private static readonly Brush Dim = new SolidColorBrush(Color.FromRgb(0x9A, 0x9A, 0x9A));
    private static readonly Brush Good = new SolidColorBrush(Color.FromRgb(0x4C, 0xAF, 0x50));
    private static readonly Brush Warn = new SolidColorBrush(Color.FromRgb(0xE0, 0xA8, 0x30));

    private readonly CardPresenter _presenter;
    private readonly Func<IReadOnlyList<ChoiceReview.Run>> _load;
    private readonly ComboBox _runs = new() { MinWidth = 300, FontSize = 14 };
    private readonly CheckBox _auto = new() { Content = Lang.T("자동 진행이 고른 것도 보기"), Visibility = Features.AutoPlayVisibility, Foreground = TextBrush, FontSize = 13, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(16, 0, 0, 0) };
    private readonly StackPanel _summary = new() { Margin = new Thickness(0, 10, 0, 8) };
    private readonly StackPanel _rows = new();
    private IReadOnlyList<ChoiceReview.Run> _loaded = Array.Empty<ChoiceReview.Run>();

    public ChoiceReviewWindow(Func<IReadOnlyList<ChoiceReview.Run>> load, CardPresenter presenter)
    {
        _load = load;
        _presenter = presenter;
        Title = Lang.T("내 선택 비교");
        Width = 860;
        Height = 760;
        Background = Back;
        Foreground = TextBrush;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        var top = new StackPanel { Orientation = Orientation.Horizontal };
        top.Children.Add(_runs);
        top.Children.Add(_auto);
        var root = new DockPanel { Margin = new Thickness(12) };
        var note = Line(Lang.T("점수가 높은 쪽이 늘 옳은 것은 아닙니다. 크게 갈린 선택을 되짚어 보는 용도입니다."), Dim, 12, top: 8);
        DockPanel.SetDock(top, Dock.Top);
        DockPanel.SetDock(_summary, Dock.Top);
        DockPanel.SetDock(note, Dock.Bottom);
        root.Children.Add(top);
        root.Children.Add(_summary);
        root.Children.Add(note);
        root.Children.Add(new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = _rows });
        Content = root;

        _runs.SelectionChanged += (_, _) => Show(_runs.SelectedIndex);
        _auto.Click += (_, _) => Show(_runs.SelectedIndex);
        Loaded += async (_, _) => await Reload();
    }

    private async Task Reload()
    {
        _summary.Children.Clear();
        _summary.Children.Add(Line(Lang.T("기록을 읽는 중…"), Dim, 13));
        try
        {
            _loaded = await Task.Run(_load);
        }
        catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException)
        {
            _summary.Children.Clear();
            _summary.Children.Add(Line(Lang.T("기록 파일을 읽지 못했습니다: ") + ex.Message, Warn, 13));
            return;
        }
        _runs.ItemsSource = _loaded.Select(r => Lang.F($"{r.Start:MM-dd HH:mm} · {r.Wins}승 {r.Losses}패 · {r.LastDay}일차{(r.Ended ? "" : Lang.T(" (진행 중)"))}")).ToList();
        if (_loaded.Count > 0)
            _runs.SelectedIndex = 0;
        else
            Show(-1);
    }

    private void Show(int index)
    {
        _summary.Children.Clear();
        _rows.Children.Clear();
        if (index < 0 || index >= _loaded.Count)
        {
            _summary.Children.Add(Line(Lang.T("아직 기록이 없습니다."), Dim, 13));
            return;
        }
        var run = _loaded[index];
        foreach (var (label, by) in new[] { (Lang.T("직접 고름"), "manual"), (Lang.T("추천 1번 키"), "key"), (Lang.T("자동 진행"), "auto"), (Lang.T("누가 골랐는지 기록하기 전"), "unknown") })
        {
            var mine = run.Choices.Where(c => c.By == by && c.Kind != ChoiceReview.Kind.HighSkipped).ToList();
            if (mine.Count == 0)
                continue;
            var same = mine.Count(c => c.Kind == ChoiceReview.Kind.Agree);
            _summary.Children.Add(Line(Lang.F($"{label}: {mine.Count}번 중 {same}번 추천과 같음 ({100.0 * same / mine.Count:0}%)"), by == "manual" ? TextBrush : Dim, 14, bold: by == "manual"));
        }
        var shown = run.Choices.Where(c => c.Kind != ChoiceReview.Kind.Agree && (_auto.IsChecked == true || c.By != "auto")).OrderByDescending(c => c.Gap).ToList();
        if (shown.Count == 0)
            _rows.Children.Add(Line(Lang.T("갈린 선택이 없습니다."), Good, 14, top: 8));
        foreach (var c in shown)
            _rows.Children.Add(Row(c));
    }

    private UIElement Row(ChoiceReview.Choice c)
    {
        var grid = new Grid();
        foreach (var width in new[] { new GridLength(170), new GridLength(1, GridUnitType.Star), new GridLength(1, GridUnitType.Star), new GridLength(70) })
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = width });
        var where = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0) };
        where.Children.Add(Line(Lang.F($"{c.Day}일차 {c.Hour}시"), TextBrush, 14, bold: true));
        where.Children.Add(Line((c.Where is null ? "" : _presenter.Name(c.Where) + " · ") + c.Kind switch
        {
            ChoiceReview.Kind.LowBought => Lang.T("점수가 0보다 낮은데 삼"),
            ChoiceReview.Kind.HighSkipped => Lang.T("점수가 높은데 안 삼"),
            _ => Lang.T("다른 것을 고름"),
        }, Dim, 12));
        if (c.By is "auto" or "key")
            where.Children.Add(Line(c.By == "auto" ? Lang.T("자동 진행") : Lang.T("추천 1번 키"), Warn, 11));
        grid.Children.Add(where);
        Put(grid, 1, Card(Lang.T("고른 것"), c.Picked, TextBrush));
        Put(grid, 2, Card(Lang.T("점수가 더 높던 것"), c.Best, Good));
        var gap = Line(Lang.F($"{c.Gap:0.#}점"), Warn, 16, bold: true);
        gap.VerticalAlignment = VerticalAlignment.Center;
        gap.HorizontalAlignment = HorizontalAlignment.Right;
        Put(grid, 3, gap);
        return new Border { Background = PanelBrush, CornerRadius = new CornerRadius(4), Padding = new Thickness(10, 6, 10, 6), Margin = new Thickness(0, 0, 6, 6), Child = grid };
    }

    private UIElement Card(string label, OfferedCard? card, Brush scoreBrush)
    {
        if (card is null)
            return new Border();
        var row = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        if (_presenter.Image(null, card.Name) is { } img)
            row.Children.Add(new Image { Source = img, Width = 48, Height = 48, Stretch = Stretch.UniformToFill, Margin = new Thickness(0, 0, 8, 0) });
        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center, MaxWidth = 210 };
        text.Children.Add(Line(label, Dim, 11));
        text.Children.Add(Line(_presenter.Name(card.Name), TextBrush, 14));
        text.Children.Add(Line(Lang.F($"{card.Score:0.#}점") + (card.Price is > 0 ? Lang.F($" · {card.Price}골드") : ""), scoreBrush, 12));
        row.Children.Add(text);
        return row;
    }

    private static void Put(Grid grid, int column, UIElement e)
    {
        Grid.SetColumn(e, column);
        grid.Children.Add(e);
    }

    private static TextBlock Line(string text, Brush brush, double size, bool bold = false, double top = 0) => new()
    {
        Text = text,
        Foreground = brush,
        FontSize = size,
        FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal,
        TextWrapping = TextWrapping.Wrap,
        Margin = new Thickness(0, top, 0, 2),
    };
}
