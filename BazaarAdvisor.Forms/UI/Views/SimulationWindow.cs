using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using BazaarAdvisor.Main.Services;

namespace BazaarAdvisor.Forms.UI.Views;

/// <summary>
/// 지금 배치와 추천 배치의 30초 전투 시뮬레이션을 좌우로 놓고, 어떤 효과 · 어떤 카드 때문에 추천이 나은지 보여 준다.
/// </summary>
public sealed class SimulationWindow : Window
{
    private static readonly Brush Back = new SolidColorBrush(Color.FromRgb(0x1E, 0x1E, 0x1E));
    private static readonly Brush Panel = new SolidColorBrush(Color.FromRgb(0x2A, 0x2A, 0x2A));
    private static readonly Brush Text = new SolidColorBrush(Color.FromRgb(0xE6, 0xE6, 0xE6));
    private static readonly Brush Dim = new SolidColorBrush(Color.FromRgb(0x9A, 0x9A, 0x9A));
    private static readonly Brush Up = new SolidColorBrush(Color.FromRgb(0x4C, 0xAF, 0x50));
    private static readonly Brush Down = new SolidColorBrush(Color.FromRgb(0xE5, 0x73, 0x73));

    /// <summary>효과 종류(시뮬레이터 Totals 키)와 보여 줄 이름.</summary>
    private static readonly (string Key, string Label, string Unit)[] Kinds =
    {
        ("피해", Lang.T("피해"), ""), ("독 피해", Lang.T("독 피해"), ""), ("화상 피해", Lang.T("화상 피해"), ""),
        ("보호막", Lang.T("보호막"), ""), ("회복", Lang.T("회복"), ""), ("재생 회복", Lang.T("재생 회복"), ""),
        ("가속", Lang.T("가속"), Lang.T("초")), ("빙결", Lang.T("빙결"), Lang.T("초")), ("감속", Lang.T("감속"), Lang.T("초")), ("충전", Lang.T("충전"), Lang.T("초")),
    };

    public SimulationWindow(string currentOrder, BattleResult current, string plannedOrder, BattleResult planned, Func<string, string> name)
    {
        Title = Lang.F($"배치 시뮬레이션 비교 ({current.Seconds}초)");
        Width = 980;
        Height = 720;
        Background = Back;
        Foreground = Text;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        var root = new Grid { Margin = new Thickness(12) };
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        root.ColumnDefinitions.Add(new ColumnDefinition());
        root.ColumnDefinitions.Add(new ColumnDefinition());

        // 위: 왜 추천이 나은가(차이가 큰 순).
        var why = new StackPanel { Margin = new Thickness(0, 0, 0, 10) };
        var gain = planned.Power - current.Power;
        why.Children.Add(Line(Lang.F($"추천 배치 전투력 {planned.Power:0} vs 지금 {current.Power:0}  ({Signed(gain)})"), gain >= 0 ? Up : Down, 16, bold: true));
        var reasons = new List<(double Size, string Text, bool Good)>();
        foreach (var (key, label, unit) in Kinds)
        {
            var d = Get(planned, key) - Get(current, key);
            if (Math.Abs(d) >= (unit.Length > 0 ? 0.5 : 1))
                reasons.Add((Math.Abs(d) * (unit.Length > 0 ? 25 : 1), $"{label} {Signed(d)}{unit}  ({Get(current, key):0.#} → {Get(planned, key):0.#})", d > 0));
        }
        foreach (var card in current.AllDamageByCard.Keys.Union(planned.AllDamageByCard.Keys))
        {
            var before = current.AllDamageByCard.GetValueOrDefault(card);
            var after = planned.AllDamageByCard.GetValueOrDefault(card);
            var d = after - before;
            if (Math.Abs(d) < 1)
                continue;
            var hitsBefore = current.HitsByCard.GetValueOrDefault(card);
            var hitsAfter = planned.HitsByCard.GetValueOrDefault(card);
            var note = before < 0.5 ? Lang.T("새로 들어감") : after < 0.5 ? Lang.T("빠짐") : Lang.F($"{hitsBefore}회 → {hitsAfter}회, 회당 {Per(before, hitsBefore):0} → {Per(after, hitsAfter):0}");
            reasons.Add((Math.Abs(d), Lang.F($"{name(card)} 피해 {Signed(d)}  ({note})"), d > 0));
        }
        why.Children.Add(Line(Lang.T("무엇 때문에 달라지나 (차이 큰 순):"), Dim, 13));
        foreach (var r in reasons.OrderByDescending(r => r.Size).Take(10))
            why.Children.Add(Line((r.Good ? "▲ " : "▼ ") + r.Text, r.Good ? Up : Down, 13));
        Grid.SetColumnSpan(why, 2);
        root.Children.Add(why);

        var left = Column(Lang.T("지금 배치"), currentOrder, current, name);
        var right = Column(Lang.T("추천 배치"), plannedOrder, planned, name);
        Grid.SetRow(left, 1);
        Grid.SetRow(right, 1);
        Grid.SetColumn(right, 1);
        root.Children.Add(left);
        root.Children.Add(right);

        Content = root;
    }

    private static double Per(double damage, int hits) => hits > 0 ? damage / hits : 0;

    private static double Get(BattleResult r, string key) => r.Totals.TryGetValue(key, out var v) ? v : 0;

    private static string Signed(double v) => $"{(v >= 0 ? "+" : "−")}{Math.Abs(v):0.#}";

    private static UIElement Column(string title, string order, BattleResult r, Func<string, string> name)
    {
        var panel = new StackPanel { Margin = new Thickness(6) };
        panel.Children.Add(Line(title, Text, 15, bold: true));
        panel.Children.Add(Line(order, Dim, 12));
        panel.Children.Add(Line(Lang.F($"전투력 {r.Power:0} · 총 피해 {r.TotalDamage:0} · 버티기 {r.Sustain:0} · 묶기 {r.Control:0.#}초"), Text, 13));
        panel.Children.Add(Line(Lang.F($"효과별 {r.Seconds}초 합계"), Dim, 12, top: 8));
        foreach (var (key, label, unit) in Kinds)
        {
            var v = Get(r, key);
            if (Math.Abs(v) >= 0.05)
                panel.Children.Add(Line($"  {label} {v:0.#}{unit}", Text, 13));
        }
        panel.Children.Add(Line(Lang.F($"카드별 사용 횟수({r.Seconds}초)"), Dim, 12, top: 8));
        foreach (var (card, uses) in r.UsesByCard.OrderByDescending(k => k.Value))
            panel.Children.Add(Line(Lang.F($"  {name(card)} {uses}회"), Text, 13));
        panel.Children.Add(Line(Lang.T("카드별 피해 (횟수, 회당)"), Dim, 12, top: 8));
        foreach (var (card, dmg) in r.AllDamageByCard.OrderByDescending(k => k.Value))
        {
            var hits = r.HitsByCard.GetValueOrDefault(card);
            panel.Children.Add(Line(Lang.F($"  {name(card)} {dmg:0}  ({hits}회, 회당 {Per(dmg, hits):0})"), Text, 13));
        }
        return new Border
        {
            Background = Panel,
            CornerRadius = new CornerRadius(4),
            Margin = new Thickness(4),
            Child = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = panel },
        };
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
