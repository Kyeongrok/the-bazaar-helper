using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;

namespace BazaarAdvisor.Forms.UI;

/// <summary>
/// 숫자 입력칸 + ▲/▼ 버튼. 마우스 휠 · 위/아래 방향키로도 Step 만큼 바뀐다(Shift 를 누르면 10배).
/// 비워 둘 수 있다(빈칸 = 값 없음). 기존 코드와 맞추려고 Text 로 읽고 쓴다.
/// </summary>
public sealed class NumericSpinner : Grid
{
    private readonly TextBox _box;

    public double Minimum { get; set; } = double.MinValue;
    public double Maximum { get; set; } = double.MaxValue;
    public double Step { get; set; } = 1;

    public NumericSpinner()
    {
        Height = 30;
        ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(16) });
        RowDefinitions.Add(new RowDefinition());
        RowDefinitions.Add(new RowDefinition());

        _box = new TextBox { HorizontalContentAlignment = HorizontalAlignment.Center };
        // 창 리소스에 있는 어두운 입력칸 모양을 화면 트리에서 찾아 쓴다(못 찾으면 직접 어둡게).
        _box.SetResourceReference(StyleProperty, "DarkTextBoxStyle");
        _box.Background = new SolidColorBrush(Color.FromRgb(0x2B, 0x2B, 0x2B));
        _box.Foreground = Brushes.White;
        _box.BorderBrush = new SolidColorBrush(Color.FromRgb(0x44, 0x44, 0x44));
        _box.CaretBrush = Brushes.White;
        _box.VerticalContentAlignment = VerticalAlignment.Center;
        SetRowSpan(_box, 2);
        Children.Add(_box);
        Children.Add(Arrow("▲", 0, +1));
        Children.Add(Arrow("▼", 1, -1));

        _box.PreviewKeyDown += (_, e) =>
        {
            if (e.Key is Key.Up or Key.Down)
            {
                Bump(e.Key == Key.Up ? 1 : -1);
                e.Handled = true;
            }
        };
        _box.PreviewTextInput += (_, e) => e.Handled = !e.Text.All(c => char.IsDigit(c) || c is '-' or '.');
        _box.TextChanged += (_, _) =>
        {
            if (double.TryParse(_box.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out var typed))
                SetCurrentValue(ValueProperty, Math.Clamp(typed, Minimum, Maximum));
        };
        // 비웠거나 범위를 벗어난 글자는 칸을 떠날 때 실제 값으로 되돌린다(값을 묶어 쓸 때만).
        _box.LostKeyboardFocus += (_, _) =>
        {
            if (System.Windows.Data.BindingOperations.IsDataBound(this, ValueProperty))
                _box.Text = Value.ToString("0", CultureInfo.InvariantCulture);
        };
        MouseWheel += (_, e) =>
        {
            Bump(e.Delta > 0 ? 1 : -1);
            e.Handled = true;
        };
    }

    /// <summary>묶어 쓰는 숫자 값(Text 와 같은 칸).</summary>
    public static readonly DependencyProperty ValueProperty = DependencyProperty.Register(nameof(Value), typeof(double), typeof(NumericSpinner),
        new FrameworkPropertyMetadata(double.NaN, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault, (d, e) =>
        {
            var box = ((NumericSpinner)d)._box;
            var value = (double)e.NewValue;
            if (!box.IsKeyboardFocused && !double.IsNaN(value))
                box.Text = value.ToString("0", CultureInfo.InvariantCulture);
        }));

    public double Value
    {
        get => (double)GetValue(ValueProperty);
        set => SetValue(ValueProperty, value);
    }

    public string Text
    {
        get => _box.Text;
        set => _box.Text = value;
    }

    private RepeatButton Arrow(string glyph, int row, int direction)
    {
        var button = new RepeatButton
        {
            Content = new TextBlock { Text = glyph, FontSize = 7, Foreground = new SolidColorBrush(Color.FromRgb(0xAA, 0xAA, 0xAA)) },
            Background = new SolidColorBrush(Color.FromRgb(0x33, 0x33, 0x33)),
            BorderThickness = new Thickness(0),
            Padding = new Thickness(0),
            Focusable = false,
            Cursor = Cursors.Hand,
            Delay = 350,
            Interval = 60,
        };
        SetColumn(button, 1);
        SetRow(button, row);
        button.Click += (_, _) => Bump(direction);
        return button;
    }

    private void Bump(int direction)
    {
        var step = Step * (Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) ? 10 : 1);
        var current = double.TryParse(_box.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : 0;
        var next = Math.Clamp(current + direction * step, Minimum, Maximum);
        _box.Text = next.ToString("0", CultureInfo.InvariantCulture);
        _box.CaretIndex = _box.Text.Length;
    }
}
