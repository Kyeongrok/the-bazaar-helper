using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using BazaarAdvisor.Main.Models;
using BazaarAdvisor.Main.Services;

namespace BazaarAdvisor.Forms.UI.Views;

/// <summary>
/// 전투 기록 한 판을 다시 본다: 위에 상대 보드, 아래에 내 보드를 그림으로 깔고,
/// "시뮬레이션"을 누르면 같은 두 보드로 시뮬을 돌려 승패 · 쓰러지는 시각 · 체력 선 · 카드별 사용 횟수를 실제와 나란히 보인다.
/// </summary>
public sealed class BattleReplayWindow : Window
{
    private static readonly Brush Back = new SolidColorBrush(Color.FromRgb(0x1E, 0x1E, 0x1E));
    private static readonly Brush PanelBrush = new SolidColorBrush(Color.FromRgb(0x2A, 0x2A, 0x2A));
    private static readonly Brush TextBrush = new SolidColorBrush(Color.FromRgb(0xE6, 0xE6, 0xE6));
    private static readonly Brush Dim = new SolidColorBrush(Color.FromRgb(0x9A, 0x9A, 0x9A));
    private static readonly Brush Good = new SolidColorBrush(Color.FromRgb(0x4C, 0xAF, 0x50));
    private static readonly Brush Bad = new SolidColorBrush(Color.FromRgb(0xE5, 0x73, 0x73));
    private static readonly Brush MineBrush = new SolidColorBrush(Color.FromRgb(0x58, 0xA6, 0xFF));
    private static readonly Brush TheirBrush = new SolidColorBrush(Color.FromRgb(0xF8, 0x51, 0x49));
    private static readonly JsonSerializerOptions Json = new() { PropertyNameCaseInsensitive = true };

    private const double SlotWidth = 64;
    private const double CardHeight = 96;

    private readonly BattleRecord _record;
    private readonly ICardDatabase _db;
    private readonly CardPresenter _presenter;
    private readonly StackPanel _result = new() { Margin = new Thickness(0, 8, 0, 0) };
    private readonly Button _simulate;

    public BattleReplayWindow(BattleRecord record, ICardDatabase db, CardPresenter presenter)
    {
        _record = record;
        _db = db;
        _presenter = presenter;
        var who = record.Opponent is null ? "상대 정보 없음"
            : $"{(string.IsNullOrEmpty(record.Opponent.Name) ? "" : record.Opponent.Name + " ")}({record.Opponent.Hero})";
        Title = $"전투 다시 보기 · {record.Day}일차 {record.Hour}시 · {who} · {(record.Win ? "승" : "패")}";
        Width = 1000;
        Height = 860;
        Background = Back;
        Foreground = TextBrush;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        var root = new StackPanel { Margin = new Thickness(12) };
        var head = new StackPanel { Orientation = Orientation.Horizontal };
        head.Children.Add(Line($"{record.Day}일차 {record.Hour}시 · {who} · 실제 {(record.Win ? "승" : "패")}" +
                               (record.Actual is { Seconds: > 0 } a ? $" ({a.Seconds:0.#}초)" : ""),
            record.Win ? Good : Bad, 16, bold: true));
        _simulate = new Button
        {
            Content = "▶ 시뮬레이션",
            Margin = new Thickness(16, 0, 0, 0),
            Padding = new Thickness(14, 4, 14, 4),
            FontSize = 14,
            IsEnabled = record.Opponent is { Board.Count: > 0 } && record.Board.Count > 0,
            ToolTip = "이 두 보드로 시뮬을 돌려 실제 결과와 비교",
        };
        _simulate.Click += async (_, _) => await Simulate();
        head.Children.Add(_simulate);
        root.Children.Add(head);

        if (record.Opponent is { } opp)
        {
            root.Children.Add(Line($"상대 보드 · HP {opp.HealthMax}", TheirBrush, 13, bold: true, top: 10));
            root.Children.Add(Board(opp.Board));
            if (opp.Skills.Count > 0)
                root.Children.Add(Skills(opp.Skills));
        }
        else
            root.Children.Add(Line("상대 보드가 기록되지 않은 판입니다.", Dim, 13, top: 10));

        root.Children.Add(Line($"내 보드 · HP {record.HealthMax}", MineBrush, 13, bold: true, top: 14));
        root.Children.Add(Board(record.Board));
        if (record.Skills.Count > 0)
            root.Children.Add(Skills(record.Skills));

        root.Children.Add(_result);
        Content = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = root };
    }

    // ───────────── 보드 그림 ─────────────

    private static int SizeUnits(string? size) => size switch { "Medium" => 2, "Large" => 3, _ => 1 };

    private static Brush TierBrush(string? tier) => new SolidColorBrush(tier switch
    {
        "Silver" => Color.FromRgb(0xC0, 0xC0, 0xC0),
        "Gold" => Color.FromRgb(0xFF, 0xD7, 0x00),
        "Diamond" => Color.FromRgb(0x9F, 0xE8, 0xFF),
        "Legendary" => Color.FromRgb(0xFF, 0x8C, 0x00),
        _ => Color.FromRgb(0xCD, 0x7F, 0x32),
    });

    private UIElement Board(IEnumerable<BattleCard> cards)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 4, 0, 0) };
        foreach (var c in cards.OrderBy(c => c.Socket ?? 99))
        {
            var w = SizeUnits(c.Size) * SlotWidth;
            var grid = new Grid { Width = w, Height = CardHeight };
            if (_presenter.Image(null, c.Name) is { } img)
                grid.Children.Add(new Image { Source = img, Stretch = Stretch.UniformToFill });
            else
                grid.Children.Add(new Border { Background = PanelBrush });
            grid.Children.Add(new Border
            {
                VerticalAlignment = VerticalAlignment.Bottom,
                Background = new SolidColorBrush(Color.FromArgb(0xB0, 0, 0, 0)),
                Child = new TextBlock
                {
                    Text = _presenter.Name(c.Name ?? "?") + (string.IsNullOrEmpty(c.Enchantment) ? "" : $" [{_presenter.Name(c.Enchantment)}]"),
                    Foreground = Brushes.White,
                    FontSize = 11,
                    TextWrapping = TextWrapping.Wrap,
                    TextAlignment = TextAlignment.Center,
                    Margin = new Thickness(2),
                },
            });
            row.Children.Add(new Border
            {
                Margin = new Thickness(0, 0, 4, 0),
                BorderBrush = TierBrush(c.Tier),
                BorderThickness = new Thickness(2),
                CornerRadius = new CornerRadius(4),
                ClipToBounds = true,
                Child = grid,
                ToolTip = $"{_presenter.Name(c.Name ?? "?")} ({c.Tier})",
            });
        }
        return row;
    }

    private UIElement Skills(IEnumerable<BattleCard> skills)
    {
        var wrap = new WrapPanel { Margin = new Thickness(0, 4, 0, 0) };
        foreach (var s in skills)
        {
            var panel = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 8, 2) };
            if (_presenter.Image(null, s.Name) is { } img)
                panel.Children.Add(new Image { Source = img, Width = 22, Height = 22, Margin = new Thickness(0, 0, 3, 0) });
            panel.Children.Add(new TextBlock { Text = _presenter.Name(s.Name ?? "?"), Foreground = TierBrush(s.Tier), FontSize = 12, VerticalAlignment = VerticalAlignment.Center });
            wrap.Children.Add(panel);
        }
        return wrap;
    }

    // ───────────── 시뮬레이션 ─────────────

    private static List<CardInfo> Cards(IEnumerable<BattleCard> cards, string type) =>
        (JsonSerializer.Deserialize<List<CardInfo>>(JsonSerializer.Serialize(cards), Json) ?? new())
        .Select(c => { c.Type ??= type; c.Tags ??= new(); c.Attributes ??= new(); return c; }).OrderBy(c => c.Socket ?? 99).ToList();

    private async Task Simulate()
    {
        if (_record.Opponent is not { } opp)
            return;
        _simulate.IsEnabled = false;
        _result.Children.Clear();
        _result.Children.Add(Line("시뮬레이션 중…", Dim, 13));
        try
        {
            var record = _record;
            var (forecast, mine, theirs, seconds) = await Task.Run(() =>
            {
                var sim = new BattleSimulator(_db);
                var me = new GameSnapshot
                {
                    Day = record.Day,
                    Hour = record.Hour,
                    Hero = record.Hero,
                    InRun = true,
                    State = record.Kind == "npc" ? "Combat" : "PVPCombat",
                    Attributes = new Dictionary<string, int>(record.Attributes ?? new()) { ["HealthMax"] = record.HealthMax, ["Health"] = record.HealthMax },
                    Board = Cards(record.Board, "Item"),
                    Skills = Cards(record.Skills, "Skill"),
                };
                var oppAttrs = new Dictionary<string, int>(opp.Attributes ?? new()) { ["HealthMax"] = opp.HealthMax };
                var them = new OpponentInfo
                {
                    Name = opp.Name, Hero = opp.Hero, Level = opp.Level, Attributes = oppAttrs,
                    Board = Cards(opp.Board, "Item"), Skills = Cards(opp.Skills, "Skill"),
                };
                var previousDay = BattleSimulator.AmbientDay;
                BattleSimulator.AmbientDay = record.Day;
                try
                {
                    var f = FightForecast.Predict(sim, me, them);
                    // 카드별 사용 횟수는 실제 걸린 시간(없으면 예측한 끝 시각)만큼 돌린 것과 비교한다.
                    var secs = record.Actual is { Seconds: > 0 } a ? a.Seconds
                        : Math.Min(f?.MyKill ?? FightForecast.Horizon, f?.TheirKill ?? FightForecast.Horizon);
                    var theirCards = them.Board.Concat(them.Skills).ToList();
                    var myCards = me.Board.Concat(me.Skills).ToList();
                    var m = sim.Run(me.Board, me.Skills, secs, player: me.Attributes, opponent: oppAttrs, enemyCards: theirCards);
                    var t = sim.Run(them.Board, them.Skills, secs, player: oppAttrs, opponent: me.Attributes, enemyCards: myCards);
                    return (f, m, t, secs);
                }
                finally
                {
                    BattleSimulator.AmbientDay = previousDay;
                }
            });
            ShowResult(forecast, mine, theirs, seconds);
        }
        catch (Exception ex)
        {
            _result.Children.Clear();
            _result.Children.Add(Line("시뮬레이션 실패: " + ex.Message, Bad, 13));
        }
        finally
        {
            _simulate.IsEnabled = true;
        }
    }

    private void ShowResult(FightForecast? f, BattleResult mine, BattleResult theirs, double seconds)
    {
        _result.Children.Clear();
        if (f is null)
        {
            _result.Children.Add(Line("상대 보드가 비어 있어 시뮬레이션할 수 없습니다.", Bad, 13));
            return;
        }
        var predicted = f.Win switch { true => "이김", false => "짐", _ => "120초 안에 안 끝남" };
        var right = f.Win == _record.Win;
        _result.Children.Add(Line($"시뮬 결과: {predicted}" + (f.Win is null ? "" : right ? "  (실제와 같음)" : "  (실제와 다름 ✗)"),
            f.Win is null ? Dim : right ? Good : Bad, 15, bold: true, top: 8));
        string When(double? t) => t is { } v ? $"{v:0.#}초" : "120초 안에 못 함";
        _result.Children.Add(Line($"내가 상대를 쓰러뜨림: {When(f.MyKill)} · 상대가 나를 쓰러뜨림: {When(f.TheirKill)}" +
                                  (_record.Actual is { Seconds: > 0 } a ? $" · 실제 {a.Seconds:0.#}초에 끝남" : ""), TextBrush, 13));
        _result.Children.Add(Curves(f));

        // 카드별: 실제 사용 횟수 · 피해 vs 시뮬(같은 시간만큼).
        _result.Children.Add(Line($"카드별 사용 횟수 · 피해 (실제 vs 시뮬, {seconds:0.#}초 기준)", Dim, 12, top: 10));
        var grid = new Grid { Margin = new Thickness(0, 2, 0, 0) };
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        var left = Side("나", _record.Board.Concat(_record.Skills), mine, true);
        var rightPanel = Side("상대", _record.Opponent!.Board.Concat(_record.Opponent.Skills), theirs, false);
        Grid.SetColumn(rightPanel, 1);
        grid.Children.Add(left);
        grid.Children.Add(rightPanel);
        _result.Children.Add(grid);
    }

    private UIElement Side(string title, IEnumerable<BattleCard> cards, BattleResult sim, bool mineSide)
    {
        var panel = new StackPanel { Margin = new Thickness(0, 0, 12, 0) };
        panel.Children.Add(Line($"{title}: 시뮬 총 피해 {sim.TotalDamage:0} · 버티기 {sim.Sustain:0}", mineSide ? MineBrush : TheirBrush, 13, bold: true));
        var actual = (_record.Actual?.Cards ?? new()).Where(c => c.Mine == mineSide).ToList();
        foreach (var name in cards.Select(c => c.Name ?? "?").Distinct())
        {
            var real = actual.Where(c => c.Name == name).ToList();
            var realUses = real.Sum(c => c.Uses);
            var realDamage = real.Sum(c => c.Damage);
            var simUses = sim.CastsByCard.GetValueOrDefault(name);
            var simDamage = sim.AllDamageByCard.GetValueOrDefault(name);
            if (realUses == 0 && simUses == 0 && realDamage == 0 && simDamage < 0.5)
                continue;
            var off = real.Count > 0 && Math.Abs(realUses - simUses) >= 2;
            var text = $"{_presenter.Name(name)}: " +
                       (real.Count > 0 ? $"실제 {realUses}회" + (realDamage > 0 ? $" {realDamage}" : "") : "실제 기록 없음") +
                       $"  /  시뮬 {simUses}회" + (simDamage >= 0.5 ? $" {simDamage:0}" : "");
            panel.Children.Add(Line(text, off ? Bad : TextBrush, 12));
        }
        return panel;
    }

    /// <summary>나 · 상대 남은 체력(%) 선그래프.</summary>
    private static UIElement Curves(FightForecast f)
    {
        const double w = 900, h = 160;
        var canvas = new Canvas { Width = w, Height = h + 20, Margin = new Thickness(0, 6, 0, 0), Background = PanelBrush };
        var len = Math.Max(f.MyLife.Count, f.TheirLife.Count);
        var end = Math.Clamp(len + 1, 10, 121);
        for (var s = 10; s < end; s += 10)
        {
            var x = w * s / (end - 1);
            canvas.Children.Add(new System.Windows.Shapes.Line { X1 = x, X2 = x, Y1 = 0, Y2 = h, Stroke = new SolidColorBrush(Color.FromArgb(0x30, 0xFF, 0xFF, 0xFF)) });
            var label = new TextBlock { Text = $"{s}초", Foreground = Dim, FontSize = 11 };
            Canvas.SetLeft(label, x - 12);
            Canvas.SetTop(label, h + 2);
            canvas.Children.Add(label);
        }
        foreach (var (life, brush, name) in new[] { (f.MyLife, MineBrush, "내 체력"), (f.TheirLife, TheirBrush, "상대 체력") })
        {
            var line = new Polyline { Stroke = brush, StrokeThickness = 2.5 };
            for (var i = 0; i < life.Count; i++)
                line.Points.Add(new Point(w * i / (end - 1), h - h * Math.Clamp(life[i], 0, 1)));
            canvas.Children.Add(line);
        }
        var legend = new TextBlock { FontSize = 12, Margin = new Thickness(6, 2, 0, 0) };
        legend.Inlines.Add(new System.Windows.Documents.Run("━ 내 체력  ") { Foreground = MineBrush });
        legend.Inlines.Add(new System.Windows.Documents.Run("━ 상대 체력") { Foreground = TheirBrush });
        canvas.Children.Add(legend);
        return canvas;
    }

    private static TextBlock Line(string text, Brush brush, double size, bool bold = false, double top = 0) => new()
    {
        Text = text,
        Foreground = brush,
        FontSize = size,
        FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal,
        TextWrapping = TextWrapping.Wrap,
        Margin = new Thickness(0, top, 0, 2),
        VerticalAlignment = VerticalAlignment.Center,
    };
}
