using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using BazaarAdvisor.Main.Services;

namespace BazaarAdvisor.Forms.UI.Views;

/// <summary>
/// "선택 트리": 하루가 한 줄, 왼쪽에서 오른쪽으로 시간이 간다. 화면마다 나온 것이 가지로 갈라지고 고른 것이 다음 화면으로 이어진다.
/// 추천 점수와 크게 갈린 곳을 왼쪽에 모아, 누르면 그 자리로 간다(사용자 "어떤 선택이 더 좋았을 수 있는지 복기").
/// </summary>
public sealed class ChoiceTreeWindow : Window
{
    private static readonly Brush Back = Solid(0x1E, 0x1E, 0x1E);
    private static readonly Brush PanelBrush = Solid(0x2A, 0x2A, 0x2A);
    private static readonly Brush PickedBack = Solid(0x1F, 0x3A, 0x52);
    private static readonly Brush TextBrush = Solid(0xE6, 0xE6, 0xE6);
    private static readonly Brush Dim = Solid(0x9A, 0x9A, 0x9A);
    private static readonly Brush Path = Solid(0x4F, 0xA3, 0xE0);
    private static readonly Brush Branch = Solid(0x4A, 0x4A, 0x4A);
    private static readonly Brush Good = Solid(0x4C, 0xAF, 0x50);
    private static readonly Brush Bad = Solid(0xE0, 0x6C, 0x6C);
    private static readonly Brush Warn = Solid(0xE0, 0xA8, 0x30);

    private const double NodeWidth = 186, NodeHeight = 44, NodeGap = 6, ColumnGap = 58, HeadHeight = 40;

    /// <summary>이만큼(점)은 차이 나야 되짚어 볼 곳으로 표시한다(작은 차이는 점수 오차).</summary>
    private const double WorthReview = 1;

    private readonly CardPresenter _presenter;
    private readonly ICardDatabase _db;
    private readonly Func<IReadOnlyList<ChoiceTree.Run>> _load;
    private readonly ComboBox _runs = new() { MinWidth = 300, FontSize = 14 };
    private readonly StackPanel _worst = new();
    private readonly StackPanel _days = new();
    private readonly WrapPanel _jump = new() { Margin = new Thickness(0, 8, 0, 8) };
    private readonly StackPanel _detail = new();
    private readonly ScrollViewer _scroll = new() { HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
    private readonly Dictionary<int, Border> _heads = new();
    private IReadOnlyList<ChoiceTree.Run> _loaded = Array.Empty<ChoiceTree.Run>();
    private Border? _selected;

    public ChoiceTreeWindow(Func<IReadOnlyList<ChoiceTree.Run>> load, CardPresenter presenter, ICardDatabase db)
    {
        _db = db;
        _load = load;
        _presenter = presenter;
        Title = Lang.T("선택 트리");
        Width = 1320;
        Height = 860;
        Background = Back;
        Foreground = TextBrush;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        var top = new DockPanel();
        DockPanel.SetDock(_runs, Dock.Left);
        top.Children.Add(_runs);
        var legend = Line(Lang.T("파란 길 = 고른 것 · 초록 테두리 = 점수가 더 높던 것 · 노란 제목 = 되짚어 볼 곳 · 제목을 누르면 그때 보드 · 안 고른 카드를 누르면 그날 대인전 비교"), Dim, 12);
        legend.VerticalAlignment = VerticalAlignment.Center;
        legend.Margin = new Thickness(16, 0, 0, 0);
        top.Children.Add(legend);

        var side = new DockPanel { Width = 270, Margin = new Thickness(0, 0, 12, 0) };
        var title = Line(Lang.T("되짚어 볼 곳"), TextBrush, 15, bold: true);
        DockPanel.SetDock(title, Dock.Top);
        side.Children.Add(title);
        var note = Line(Lang.T("점수가 높다고 늘 더 좋은 선택은 아닙니다. 안 고른 쪽의 그 뒤 결과는 기록에 없습니다."), Dim, 12, top: 8);
        DockPanel.SetDock(note, Dock.Bottom);
        side.Children.Add(note);
        side.Children.Add(new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = _worst });

        var detail = new Border { Background = PanelBrush, CornerRadius = new CornerRadius(4), Padding = new Thickness(10, 6, 10, 6), Margin = new Thickness(0, 8, 0, 0), Height = 190, Child = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = _detail } };
        _scroll.Content = _days;
        // 휠은 위아래, Shift + 휠은 좌우.
        _scroll.PreviewMouseWheel += (_, e) =>
        {
            if (Keyboard.Modifiers != ModifierKeys.Shift)
                return;
            _scroll.ScrollToHorizontalOffset(_scroll.HorizontalOffset - e.Delta);
            e.Handled = true;
        };

        var root = new DockPanel { Margin = new Thickness(12) };
        DockPanel.SetDock(top, Dock.Top);
        DockPanel.SetDock(_jump, Dock.Top);
        DockPanel.SetDock(side, Dock.Left);
        DockPanel.SetDock(detail, Dock.Bottom);
        root.Children.Add(top);
        root.Children.Add(_jump);
        root.Children.Add(side);
        root.Children.Add(detail);
        root.Children.Add(_scroll);
        Content = root;

        _runs.SelectionChanged += (_, _) => Show(_runs.SelectedIndex);
        Loaded += async (_, _) => await Reload();
    }

    private async Task Reload()
    {
        _days.Children.Add(Line(Lang.T("기록을 읽는 중…"), Dim, 13));
        try
        {
            _loaded = await Task.Run(_load);
        }
        catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException)
        {
            _days.Children.Clear();
            _days.Children.Add(Line(Lang.T("기록 파일을 읽지 못했습니다: ") + ex.Message, Warn, 13));
            return;
        }
        _runs.ItemsSource = _loaded.Select(r => Lang.F($"{r.Info.Start:MM-dd HH:mm} · {_presenter.Name(r.Info.Hero)} · {r.Info.Wins}승 {r.Info.Losses}패 · {r.Info.LastDay}일차{(r.Info.Ended ? "" : Lang.T(" (진행 중)"))}")).ToList();
        if (_loaded.Count > 0)
            _runs.SelectedIndex = 0;
        else
            Show(-1);
    }

    private void Show(int index)
    {
        _days.Children.Clear();
        _worst.Children.Clear();
        _jump.Children.Clear();
        _detail.Children.Clear();
        _heads.Clear();
        _selected = null;
        if (index < 0 || index >= _loaded.Count)
        {
            _days.Children.Add(Line(Lang.T("아직 기록이 없습니다."), Dim, 13));
            return;
        }
        var run = _loaded[index];
        foreach (var day in run.Days)
        {
            var row = DayRow(day);
            _days.Children.Add(row);
            var button = new Button
            {
                Content = Lang.F($"{day.Number}일차{(day.Fight is null ? "" : day.Fight.Win ? Lang.T(" 승") : Lang.T(" 패"))}"),
                Foreground = day.Fight is null ? Dim : day.Fight.Win ? Good : Bad,
                Background = PanelBrush, BorderBrush = Branch, FontSize = 13, Padding = new Thickness(8, 2, 8, 2), Margin = new Thickness(0, 0, 4, 4),
            };
            button.Click += (_, _) => ScrollTo(row, left: 0);
            _jump.Children.Add(button);
        }
        var worst = ChoiceTree.Worst(run, WorthReview, 20);
        if (worst.Count == 0)
            _worst.Children.Add(Line(Lang.T("크게 갈린 선택이 없습니다."), Good, 13, top: 6));
        foreach (var step in worst)
            _worst.Children.Add(WorstRow(step));
        _detail.Children.Add(Line(Lang.T("트리의 제목이나 왼쪽 목록을 누르면 그때 보드와 갈린 까닭이 나옵니다."), Dim, 13));
        _scroll.ScrollToHome();
    }

    private UIElement WorstRow(ChoiceTree.Step step)
    {
        var d = step.Diffs[0];
        var text = new StackPanel();
        text.Children.Add(Line(Lang.F($"{step.Offer.Day}일차 {step.Offer.Hour}시 · {d.Gap:0.#}점 차이"), Warn, 13, bold: true));
        text.Children.Add(Line(Lang.T("고름: ") + (d.Picked is null ? Lang.T("안 고름") : _presenter.Name(d.Picked.Name)), TextBrush, 12));
        text.Children.Add(Line(d.Best is null ? Lang.T("안 사는 쪽이 점수가 높음") : Lang.T("높던 것: ") + _presenter.Name(d.Best.Name), Good, 12));
        var row = new Border { Background = PanelBrush, CornerRadius = new CornerRadius(4), Padding = new Thickness(8, 5, 8, 5), Margin = new Thickness(0, 4, 6, 0), Cursor = Cursors.Hand, Child = text };
        row.MouseLeftButtonUp += (_, _) => Select(step, scroll: true, step.Diffs[0].Best, step.Diffs[0].Best is null ? step.Diffs[0].Picked : null);
        return row;
    }

    private FrameworkElement DayRow(ChoiceTree.Day day)
    {
        var box = new StackPanel { Margin = new Thickness(0, 0, 0, 18), HorizontalAlignment = HorizontalAlignment.Left };
        var first = day.Steps.FirstOrDefault(s => s.Offer.Win is not null)?.Offer.Win;
        var last = day.Steps.LastOrDefault(s => s.Offer.Win is not null)?.Offer.Win;
        box.Children.Add(Line(Lang.F($"{day.Number}일차 · {day.Wins}승 {day.Losses}패로 시작") + (first is null ? "" : Lang.F($" · 보드 승률 {first:P0} → {last:P0}")), TextBrush, 15, bold: true));

        var tallest = day.Steps.Max(s => s.Offer.Cards.Count + (s.Passed ? 1 : 0));
        var bodyHeight = tallest * (NodeHeight + NodeGap) - NodeGap;
        var middle = HeadHeight + bodyHeight / 2;
        var canvas = new Canvas { Height = HeadHeight + bodyHeight, Background = Brushes.Transparent };
        var x = 0.0;
        List<double>? from = null; // 앞 화면에서 고른 것들의 가운데 높이
        foreach (var step in day.Steps)
        {
            var nodes = step.Offer.Cards.Select(c => (Card: (OfferedCard?)c, Picked: c.Picked is not null)).ToList();
            if (step.Passed)
                nodes.Add((null, true));
            var y = middle - (nodes.Count * (NodeHeight + NodeGap) - NodeGap) / 2;
            var joint = new Point(x - ColumnGap / 2, middle);
            foreach (var start in from ?? new List<double>())
                Curve(canvas, new Point(x - ColumnGap, start), joint, true);
            var head = Head(step);
            Put(canvas, head, x, Math.Max(0, y - HeadHeight));
            _heads[step.Index] = head;
            var picked = new List<double>();
            foreach (var (card, isPicked) in nodes)
            {
                var center = y + NodeHeight / 2;
                if (from is not null)
                    Curve(canvas, joint, new Point(x, center), isPicked);
                Put(canvas, Node(step, card, isPicked), x, y);
                if (isPicked)
                    picked.Add(center);
                y += NodeHeight + NodeGap;
            }
            from = picked;
            x += NodeWidth + ColumnGap;
        }
        if (day.Fight is { } fight)
        {
            foreach (var start in from ?? new List<double>())
                Curve(canvas, new Point(x - ColumnGap, start), new Point(x, middle), true);
            var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            text.Children.Add(Line(fight.Win ? Lang.T("대인전 승") : Lang.T("대인전 패"), fight.Win ? Good : Bad, 15, bold: true));
            text.Children.Add(Line((fight.Opponent?.Hero is { } hero ? _presenter.Name(hero) : Lang.T("상대 모름")) + (fight.Actual is { Seconds: > 0 } a ? Lang.F($" · {a.Seconds:0.#}초") : ""), Dim, 12));
            Put(canvas, new Border { Width = 130, Height = 56, Background = PanelBrush, BorderBrush = fight.Win ? Good : Bad, BorderThickness = new Thickness(2), CornerRadius = new CornerRadius(4), Padding = new Thickness(10, 0, 6, 0), Child = text }, x, middle - 28);
            x += 130 + ColumnGap;
        }
        canvas.Width = Math.Max(0, x - ColumnGap);
        box.Children.Add(canvas);
        return box;
    }

    private Border Head(ChoiceTree.Step step)
    {
        var o = step.Offer;
        var where = o.State switch
        {
            "LevelUp" => Lang.T("레벨 업 보상"),
            "Loot" => Lang.T("전리품") + (o.Encounter is null ? "" : " · " + _presenter.Name(o.Encounter)),
            _ => o.Encounter is null ? (o.Cards.Any(c => c.Type == "CombatEncounter") ? Lang.T("싸울 상대") : Lang.T("갈 곳")) : _presenter.Name(o.Encounter),
        } + (o.Reroll > 0 ? Lang.F($" (리롤 {o.Reroll})") : "");
        var text = new StackPanel();
        text.Children.Add(OneLine(Lang.F($"{o.Day}일차 {o.Hour}시 · {where}"), step.Gap >= WorthReview ? Warn : TextBrush, 12, bold: true));
        text.Children.Add(OneLine(Lang.F($"{o.Gold}골드") + (o.Win is null ? "" : Lang.F($" · 승률 {o.Win:P0}")), Dim, 11));
        var head = new Border { Width = NodeWidth, Height = HeadHeight - 4, Padding = new Thickness(4, 0, 4, 0), Background = Brushes.Transparent, BorderBrush = Brushes.Transparent, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(3), Cursor = Cursors.Hand, ToolTip = where, Child = text };
        head.MouseLeftButtonUp += (_, _) => Select(step, scroll: false, step.Diffs.FirstOrDefault()?.Best);
        return head;
    }

    private UIElement Node(ChoiceTree.Step step, OfferedCard? card, bool picked)
    {
        var better = card is not null && step.Diffs.Any(d => d.Gap >= WorthReview && ReferenceEquals(d.Best, card));
        var node = new Border
        {
            Width = NodeWidth, Height = NodeHeight, CornerRadius = new CornerRadius(4), Padding = new Thickness(3),
            Background = picked ? PickedBack : PanelBrush,
            BorderBrush = better ? Good : picked ? Path : Branch,
            BorderThickness = new Thickness(better || picked ? 2 : 1),
        };
        if (card is null)
        {
            var pass = OneLine(step.Offer.End == "reroll" ? Lang.T("안 고르고 리롤") : Lang.T("안 고르고 나감"), TextBrush, 13);
            pass.VerticalAlignment = VerticalAlignment.Center;
            pass.Margin = new Thickness(6, 0, 0, 0);
            node.Child = pass;
            return node;
        }
        var row = new DockPanel();
        if (_presenter.Image(null, card.Name) is { } img)
        {
            var picture = new Image { Source = img, Width = 36, Height = 36, Stretch = Stretch.UniformToFill, Margin = new Thickness(0, 0, 6, 0), Opacity = picked || better ? 1 : 0.6 };
            DockPanel.SetDock(picture, Dock.Left);
            row.Children.Add(picture);
        }
        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        text.Children.Add(OneLine(_presenter.Name(card.Name), picked || better ? TextBrush : Dim, 13));
        text.Children.Add(OneLine((card.Score is null ? Lang.T("점수 없음") : Lang.F($"{card.Score:0.#}점")) + (card.Price is > 0 && !step.Offer.Free ? Lang.F($" · {card.Price}골드") : ""), better ? Good : Dim, 11));
        row.Children.Add(text);
        node.Child = row;
        node.ToolTip = $"{_presenter.Name(card.Name)} · {_presenter.Term(card.Tier)}" + (card.Enchantment is null ? "" : $" · {_presenter.Term(card.Enchantment)}")
            + (card.Win is null ? "" : Lang.F($"\n골랐을 때 승률 {card.Win:P0}(고르기 전 {step.Offer.Win:P0})")) + (picked ? "\n" + Who(card.PickedBy) : "");
        if (!picked)
        {
            node.Cursor = Cursors.Hand;
            node.ToolTip += Lang.T("\n눌러서 이걸 골랐다면 그날 대인전이 어땠을지 보기");
            node.MouseLeftButtonUp += (_, _) => Select(step, scroll: false, card);
        }
        return node;
    }

    /// <param name="instead">이걸 골랐다면 그날 대인전이 어땠을지 견줄 카드.</param>
    /// <param name="without">instead 가 없을 때, 안 샀다면을 견줄 산 카드.</param>
    private void Select(ChoiceTree.Step step, bool scroll, OfferedCard? instead = null, OfferedCard? without = null)
    {
        if (_selected is not null)
            (_selected.BorderBrush, _selected.Background) = (Brushes.Transparent, Brushes.Transparent);
        _selected = _heads[step.Index];
        (_selected.BorderBrush, _selected.Background) = (Warn, PanelBrush);
        if (scroll)
            ScrollTo(_selected, left: _selected.TranslatePoint(new Point(), _days).X - NodeWidth - ColumnGap);

        _detail.Children.Clear();
        _detail.Children.Add(Line(Lang.F($"{step.Offer.Day}일차 {step.Offer.Hour}시 · {step.Offer.Gold}골드 · 레벨 {step.Offer.Level}"), TextBrush, 14, bold: true));
        foreach (var d in step.Diffs.Where(d => d.Gap >= WorthReview))
            _detail.Children.Add(Line(Why(d), Warn, 13));
        if (instead is not null || without is not null)
        {
            var fight = new StackPanel();
            _detail.Children.Add(fight);
            _ = Fight(fight, step, instead, without);
        }
        _detail.Children.Add(Cards(Lang.T("보드"), step.Board));
        _detail.Children.Add(Cards(Lang.T("보관함"), step.Stash));
    }

    /// <summary>그날 대인전을 실제 보드와 바꾼 보드로 다시 붙여 이길 확률을 견준다. 이만큼(%p)보다 작은 차이는 시뮬 오차로 본다.</summary>
    private const double Meaningful = 0.05;

    private async Task Fight(StackPanel into, ChoiceTree.Step step, OfferedCard? instead, OfferedCard? without)
    {
        var fight = _loaded[_runs.SelectedIndex].Days.First(d => d.Number == step.Offer.Day).Fight;
        var plan = instead is not null ? ChoiceFight.PlanFor(step.Offer, instead, fight)
            : new ChoiceFight.Plan(null, without, fight?.Opponent is { Board.Count: > 0 } ? null : Lang.T("그날 대인전 기록이 없어 견줄 수 없습니다."));
        if (plan.Why is not null)
        {
            into.Children.Add(Line((instead is null ? "" : _presenter.Name(instead.Name) + ": ") + plan.Why, Dim, 13));
            return;
        }
        into.Children.Add(Line(Lang.T("그날 대인전을 다시 붙여 보는 중…"), Dim, 13));
        ChoiceFight.Result? result;
        try
        {
            result = await Task.Run(() => ChoiceFight.Compare(new BattleSimulator(_db), fight!, plan.Add, plan.Drop));
        }
        catch (Exception ex)
        {
            into.Children.Clear();
            into.Children.Add(Line(Lang.T("다시 붙여 보지 못했습니다: ") + ex.Message, Warn, 13));
            return;
        }
        into.Children.Clear();
        if (result is null)
            return;
        var gain = result.After - result.Before;
        var what = plan.Add is null ? Lang.F($"{_presenter.Name(plan.Drop!.Name)} 없이") : Lang.F($"{_presenter.Name(plan.Add.Name)} 골랐다면");
        into.Children.Add(Line(Lang.F($"그날 대인전 이길 확률: 실제 보드 {result.Before:P0} → {what} {result.After:P0} ({gain * 100:+0;-0;0}%p")
            + (Math.Abs(gain) < Meaningful ? Lang.T(", 거의 같음") : "") + Lang.F($") · 실제 결과 {(fight!.Win ? Lang.T("승") : Lang.T("패"))}"),
            Math.Abs(gain) < Meaningful ? TextBrush : gain > 0 ? Good : Bad, 14, bold: true));
        var notes = new List<string>();
        if (result.Unused)
            notes.Add(Lang.T("보드에 넣어 나아지는 자리가 없었습니다"));
        if (result.Removed.Count > 0)
            notes.Add(Lang.T("뺀 카드: ") + string.Join(", ", result.Removed.Select(_presenter.Name)));
        notes.Add(Lang.T("그날 고른 나머지는 그대로 두고 가장 좋은 자리에 넣어 본 계산 · 그 뒤 날짜는 알 수 없음"));
        into.Children.Add(Line(string.Join(" · ", notes), Dim, 12));
    }

    private string Why(ChoiceReview.Choice d)
    {
        string Named(OfferedCard c) => Lang.F($"{_presenter.Name(c.Name)}({c.Score:0.#}점{(c.Win is null ? "" : Lang.F($", 승률 {c.Win:P0}"))})");
        return d.Kind switch
        {
            ChoiceReview.Kind.LowBought => Lang.F($"{Named(d.Picked!)} — 점수가 0보다 낮은데 샀습니다."),
            ChoiceReview.Kind.HighSkipped => Lang.F($"골드가 되는데 고를 수 있던 것: {Named(d.Best!)} — 고르지 않았습니다."),
            _ => Lang.F($"{Named(d.Picked!)} 대신 {Named(d.Best!)} — {d.Gap:0.#}점 높았습니다."),
        } + (d.Picked is null ? "" : $" ({Who(d.By)})");
    }

    private static string Who(string? by) => by switch { "auto" => Lang.T("자동 진행이 고름"), "key" => Lang.T("추천 1번 키로 고름"), "manual" => Lang.T("직접 고름"), _ => Lang.T("누가 골랐는지 모름") };

    private UIElement Cards(string label, IReadOnlyList<OwnedCard> cards)
    {
        var row = new WrapPanel { Margin = new Thickness(0, 3, 0, 0) };
        var name = Line(cards.Count == 0 ? label + Lang.T(": 비어 있음") : label, Dim, 12);
        name.MinWidth = 50;
        name.VerticalAlignment = VerticalAlignment.Center;
        row.Children.Add(name);
        foreach (var c in cards)
        {
            var tip = $"{_presenter.Name(c.Name)} · {_presenter.Term(c.Tier)}" + (c.Enchantment is null ? "" : $" · {_presenter.Term(c.Enchantment)}");
            row.Children.Add(_presenter.Image(null, c.Name) is { } img
                ? new Image { Source = img, Width = 34, Height = 34, Stretch = Stretch.UniformToFill, Margin = new Thickness(0, 0, 4, 0), ToolTip = tip }
                : new TextBlock { Text = _presenter.Name(c.Name), Foreground = TextBrush, FontSize = 12, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0), ToolTip = tip });
        }
        return row;
    }

    private void ScrollTo(UIElement e, double left)
    {
        _scroll.ScrollToVerticalOffset(Math.Max(0, e.TranslatePoint(new Point(), _days).Y - 60));
        _scroll.ScrollToHorizontalOffset(Math.Max(0, left));
    }

    private static void Curve(Canvas canvas, Point a, Point b, bool picked)
    {
        var bend = (b.X - a.X) / 2;
        var figure = new PathFigure(a, new[] { new BezierSegment(new Point(a.X + bend, a.Y), new Point(b.X - bend, b.Y), b, true) }, false);
        var line = new System.Windows.Shapes.Path { Data = new PathGeometry(new[] { figure }), Stroke = picked ? Path : Branch, StrokeThickness = picked ? 3 : 1.2, IsHitTestVisible = false };
        // 고른 길이 안 고른 가지 위로.
        Panel.SetZIndex(line, picked ? 1 : 0);
        canvas.Children.Add(line);
    }

    private static void Put(Canvas canvas, UIElement e, double x, double y)
    {
        Canvas.SetLeft(e, x);
        Canvas.SetTop(e, y);
        Panel.SetZIndex(e, 2);
        canvas.Children.Add(e);
    }

    private static Brush Solid(byte r, byte g, byte b)
    {
        var brush = new SolidColorBrush(Color.FromRgb(r, g, b));
        brush.Freeze();
        return brush;
    }

    private static TextBlock OneLine(string text, Brush brush, double size, bool bold = false)
    {
        var line = Line(text, brush, size, bold);
        line.TextWrapping = TextWrapping.NoWrap;
        line.TextTrimming = TextTrimming.CharacterEllipsis;
        line.Margin = default;
        return line;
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
