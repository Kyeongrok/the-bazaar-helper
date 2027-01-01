using System.Linq;
using System.Collections.Generic;
using System.Windows;
using BazaarAdvisor.Main.Services;
using Microsoft.Win32;

namespace BazaarAdvisor.Forms.UI.Views;

public partial class SettingsDialog : Window
{
    private readonly AppSettings _settings;
    private readonly IPluginInstaller _installer;
    private readonly Action<double>? _previewOpacity;
    private readonly Action<double>? _previewFontSize;
    private readonly Action<AppSettings>? _previewSettings;
    private readonly System.Windows.Threading.DispatcherTimer _previewTimer;
    private bool _ready;

    /// <param name="previewOpacity">슬라이더를 움직이는 동안 창에 바로 반영(취소하면 호출한 쪽이 원래 값으로 되돌림).</param>
    public SettingsDialog(AppSettings settings, IPluginInstaller installer, string statePath, Action<double>? previewOpacity = null,
        Action<double>? previewFontSize = null, Action<AppSettings>? previewSettings = null)
    {
        _previewTimer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(120) };
        _previewTimer.Tick += (_, _) =>
        {
            _previewTimer.Stop();
            Preview();
        };
        InitializeComponent();
        _previewSettings = previewSettings;
        _settings = settings;
        _installer = installer;
        _previewOpacity = previewOpacity;
        _previewFontSize = previewFontSize;

        GameDirectoryTextBox.Text = settings.GameDirectory;
        OpacitySlider.Value = settings.BackgroundOpacity;
        FontSizeSlider.Value = settings.FontSizeOffset;
        ShowCardEffectsCheckBox.IsChecked = settings.ShowCardEffects;
        FullLengthFightsCheckBox.IsChecked = settings.FullLengthFights;
        ShowAppOpponentCheckBox.IsChecked = settings.ShowAppOpponent;
        ShowAppOptionsCheckBox.IsChecked = settings.ShowAppOptions;
        ShowGameOverlayCheckBox.IsChecked = settings.ShowGameOverlay;
        OverlayBadgesCheckBox.IsChecked = settings.OverlayBadges;
        OverlayMovesCheckBox.IsChecked = settings.OverlayMoves;
        OverlaySummaryCheckBox.IsChecked = settings.OverlayBottomLine;
        OverlayOptionsPanelCheckBox.IsChecked = settings.OverlayOptionsPanel;
        GameHotkeysCheckBox.IsChecked = settings.GameHotkeys;
        BuildHotkeyRows(settings.HotkeyBindings);
        AutoStepCountBox.Text = settings.AutoStepCount.ToString();
        StartPlayModeCombo.SelectedItem = StartPlayModeCombo.Items.OfType<System.Windows.Controls.ComboBoxItem>()
            .FirstOrDefault(i => (string)i.Tag == (settings.StartPlayMode ?? "")) ?? StartPlayModeCombo.Items[0];
        foreach (var (key, label) in BazaarAdvisor.Forms.ViewModels.HeaderItems.All)
            HeaderItemsPanel.Children.Add(new System.Windows.Controls.CheckBox
            {
                Content = label,
                Tag = key,
                IsChecked = !settings.HiddenHeaderItems.Contains(key),
                Margin = new Thickness(0, 4, 16, 0),
                Foreground = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(0xCC, 0xCC, 0xCC)),
            });
        OverlayPlacementPanelCheckBox.IsChecked = settings.OverlayPlacementPanel;
        OverlayOpponentPanelCheckBox.IsChecked = settings.OverlayOpponentPanel;
        OverlayBuildPanelCheckBox.IsChecked = settings.OverlayBuildPanel;
        OverlayReviewPanelCheckBox.IsChecked = settings.OverlayReviewPanel;
        OverlayFontSlider.Value = Math.Clamp(settings.OverlayFontScale, 0.6, 2);
        OverlayFontText.Text = $"{OverlayFontSlider.Value:P0}";
        OverlayBoardSlider.Value = Math.Clamp(settings.OverlayBoardScale, 1, 3);
        OverlayBoardText.Text = $"{OverlayBoardSlider.Value:P0}";
        OverlayBorderSlider.Value = Math.Clamp(settings.OverlayBorderWidth, 0, 10);
        OverlayBorderText.Text = $"{OverlayBorderSlider.Value:0}px";
        OverlayBorderBestBox.Text = settings.OverlayBorderBest;
        OverlayBorderChangeBox.Text = settings.OverlayBorderChange;
        BuildPanelOpacityRows(settings);
        OverlayOpacitySlider.Value = Math.Clamp(settings.OverlayOpacity, 0.1, 1);
        OverlayOpacityText.Text = $"{OverlayOpacitySlider.Value:P0}";
        foreach (System.Windows.Controls.ComboBoxItem item in OverlayPositionCombo.Items)
            if ((string)item.Tag == settings.OverlayPosition)
                OverlayPositionCombo.SelectedItem = item;
        if (OverlayPositionCombo.SelectedItem is null)
            OverlayPositionCombo.SelectedIndex = 0;
        ShowTileSizes(settings.ImageWidths, settings.ImageHeights, settings.ImageZooms, settings.ImageOffsetsX, settings.ImageOffsetsY);
        WindowLeftTextBox.Text = settings.WindowLeft?.ToString("0") ?? "";
        WindowTopTextBox.Text = settings.WindowTop?.ToString("0") ?? "";
        FontSizeText.Text = FontSizeLabel(settings.FontSizeOffset);
        OpacityText.Text = $"{settings.BackgroundOpacity:P0}";
        LanguageComboBox.SelectedItem = LanguageComboBox.Items
            .OfType<System.Windows.Controls.ComboBoxItem>()
            .FirstOrDefault(item => (string)item.Tag == settings.Language)
            ?? LanguageComboBox.Items[0];
        StatePathText.Text = Lang.F($"상태 파일: {statePath}");
        RefreshPluginStatus();
        // 무엇이든 바꾸면 잠시 뒤 오버레이에 바로 반영한다(확인 전 미리 보기, 취소하면 호출한 쪽이 되돌린다).
        void Changed(object? _, RoutedEventArgs __)
        {
            if (!_ready)
                return;
            _previewTimer.Stop();
            _previewTimer.Start();
        }
        AddHandler(System.Windows.Controls.Primitives.RangeBase.ValueChangedEvent, new RoutedPropertyChangedEventHandler<double>((o, e) => Changed(o, e)));
        AddHandler(System.Windows.Controls.Primitives.TextBoxBase.TextChangedEvent, new System.Windows.Controls.TextChangedEventHandler((o, e) => Changed(o, e)));
        AddHandler(System.Windows.Controls.Primitives.ToggleButton.CheckedEvent, new RoutedEventHandler(Changed));
        AddHandler(System.Windows.Controls.Primitives.ToggleButton.UncheckedEvent, new RoutedEventHandler(Changed));
        AddHandler(System.Windows.Controls.Primitives.Selector.SelectionChangedEvent, new System.Windows.Controls.SelectionChangedEventHandler((o, e) => Changed(o, e)));
        Closed += (_, _) => _previewTimer.Stop();
        _ready = true;
    }

    private void Preview()
    {
        if (_previewSettings is null)
            return;
        // 원래 설정은 그대로 두고 사본에 지금 값을 담아 보낸다(배열까지 따로 복사되게 JSON 으로).
        var copy = System.Text.Json.JsonSerializer.Deserialize<AppSettings>(System.Text.Json.JsonSerializer.Serialize(_settings));
        if (copy is null)
            return;
        ReadInto(copy);
        _previewSettings(copy);
    }

    private void RefreshPluginStatus()
    {
        PluginStatusText.Text = _installer.Describe(GameDirectoryTextBox.Text.Trim());
    }

    private void OnGameDirectoryChanged(object sender, System.Windows.Controls.TextChangedEventArgs e)
    {
        // InitializeComponent 중에도 불리므로 아직 없는 컨트롤은 건너뛴다.
        if (PluginStatusText is not null && _installer is not null)
            RefreshPluginStatus();
    }

    private void OnOpacityChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        // InitializeComponent 중(값 초기화)에는 아직 텍스트가 없다.
        if (OpacityText is null)
            return;
        OpacityText.Text = $"{e.NewValue:P0}";
        _previewOpacity?.Invoke(e.NewValue);
    }

    private void OnFontSizeChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        // InitializeComponent 중(값 초기화)에는 아직 텍스트가 없다.
        if (FontSizeText is null)
            return;
        FontSizeText.Text = FontSizeLabel(e.NewValue);
        _previewFontSize?.Invoke(e.NewValue);
    }

    private static string FontSizeLabel(double offset) => offset > 0 ? $"+{offset:0}" : $"{offset:0}";

    private void OnBrowseClick(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog
        {
            Title = Lang.T("The Bazaar 설치 폴더 선택"),
            InitialDirectory = GameDirectoryTextBox.Text.Trim(),
        };
        if (dialog.ShowDialog(this) == true)
            GameDirectoryTextBox.Text = dialog.FolderName;
    }

    private void ShowTileSizes(double[] widths, double[] heights, double[] zooms, double[] offsetsX, double[] offsetsY)
    {
        var tileW = new[] { TileW0, TileW1, TileW2 };
        var tileH = new[] { TileH0, TileH1, TileH2 };
        var tileZ = new[] { TileZ0, TileZ1, TileZ2 };
        var tileX = new[] { TileX0, TileX1, TileX2 };
        var tileY = new[] { TileY0, TileY1, TileY2 };
        for (var i = 0; i < 3; i++)
        {
            tileX[i].Text = offsetsX[i].ToString("0");
            tileY[i].Text = offsetsY[i].ToString("0");
            tileW[i].Text = widths[i].ToString("0");
            tileH[i].Text = heights[i].ToString("0");
            tileZ[i].Text = zooms[i].ToString("0");
        }
    }

    private void OnTileDefaultClick(object sender, RoutedEventArgs e) =>
        ShowTileSizes(new double[] { 72, 156, 240 }, new double[] { 156, 156, 156 }, new double[] { 100, 100, 100 }, new double[3], new double[3]);

    private void OnCurrentPositionClick(object sender, RoutedEventArgs e)
    {
        if ((Owner ?? Application.Current.MainWindow) is not { } main)
            return;
        WindowLeftTextBox.Text = main.Left.ToString("0");
        WindowTopTextBox.Text = main.Top.ToString("0");
    }

    private void OnClearPositionClick(object sender, RoutedEventArgs e)
    {
        WindowLeftTextBox.Text = "";
        WindowTopTextBox.Text = "";
    }

    private void OnInstallClick(object sender, RoutedEventArgs e)
    {
        try
        {
            _installer.Install(GameDirectoryTextBox.Text.Trim());
            RefreshPluginStatus();
            MessageBox.Show(this, Lang.T("플러그인을 설치했습니다. 게임을 (다시) 실행하면 상태가 전달됩니다."), Lang.T("설치 완료"),
                MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex.Message, Lang.T("설치 실패"), MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void OnOkClick(object sender, RoutedEventArgs e)
    {
        _previewTimer.Stop();
        ReadInto(_settings);
        DialogResult = true;
    }

    /// <summary>창의 값들을 설정에 담는다(확인 · 미리 보기).</summary>
    private void ReadInto(AppSettings _settings)
    {
        var dir = GameDirectoryTextBox.Text.Trim();
        _settings.GameDirectory = string.IsNullOrEmpty(dir) ? PluginInstaller.DefaultGameDirectory : dir;
        _settings.BackgroundOpacity = Math.Clamp(OpacitySlider.Value, AppSettings.MinimumBackgroundOpacity, 1.0);
        _settings.ShowCardEffects = ShowCardEffectsCheckBox.IsChecked == true;
        _settings.FullLengthFights = FullLengthFightsCheckBox.IsChecked == true;
        _settings.ShowAppOpponent = ShowAppOpponentCheckBox.IsChecked == true;
        _settings.ShowAppOptions = ShowAppOptionsCheckBox.IsChecked == true;
        _settings.ShowGameOverlay = ShowGameOverlayCheckBox.IsChecked == true;
        _settings.OverlayBadges = OverlayBadgesCheckBox.IsChecked == true;
        _settings.OverlayMoves = OverlayMovesCheckBox.IsChecked == true;
        _settings.OverlayBottomLine = OverlaySummaryCheckBox.IsChecked == true;
        _settings.OverlayOptionsPanel = OverlayOptionsPanelCheckBox.IsChecked == true;
        _settings.GameHotkeys = GameHotkeysCheckBox.IsChecked == true;
        if (int.TryParse(AutoStepCountBox.Text.Trim(), out var autoSteps))
            _settings.AutoStepCount = Math.Clamp(autoSteps, 1, 500);
        _settings.StartPlayMode = (StartPlayModeCombo.SelectedItem as System.Windows.Controls.ComboBoxItem)?.Tag as string ?? "";
        _settings.HotkeyBindings = _hotkeyBoxes.ToDictionary(b => b.Key, b => new[] { (string)b.Value.Primary.Tag, (string)b.Value.Secondary.Tag });
        _settings.HiddenHeaderItems = HeaderItemsPanel.Children.OfType<System.Windows.Controls.CheckBox>()
            .Where(c => c.IsChecked != true).Select(c => (string)c.Tag).ToList();
        _settings.OverlayPlacementPanel = OverlayPlacementPanelCheckBox.IsChecked == true;
        _settings.OverlayOpponentPanel = OverlayOpponentPanelCheckBox.IsChecked == true;
        _settings.OverlayBuildPanel = OverlayBuildPanelCheckBox.IsChecked == true;
        _settings.OverlayReviewPanel = OverlayReviewPanelCheckBox.IsChecked == true;
        _settings.OverlayOpacity = Math.Clamp(OverlayOpacitySlider.Value, 0.1, 1);
        _settings.OverlayFontScale = Math.Clamp(OverlayFontSlider.Value, 0.6, 2);
        _settings.OverlayBoardScale = Math.Clamp(OverlayBoardSlider.Value, 1, 3);
        _settings.OverlayBorderWidth = Math.Clamp(OverlayBorderSlider.Value, 0, 10);
        _settings.OverlayPanelOpacity = _panelOpacitySliders.ToDictionary(kv => kv.Key, kv => Math.Clamp(kv.Value.Value, 0, 1));
        if (ParseColor(OverlayBorderBestBox.Text) is not null)
            _settings.OverlayBorderBest = OverlayBorderBestBox.Text.Trim();
        if (ParseColor(OverlayBorderChangeBox.Text) is not null)
            _settings.OverlayBorderChange = OverlayBorderChangeBox.Text.Trim();
        _settings.OverlayPosition = (OverlayPositionCombo.SelectedItem as System.Windows.Controls.ComboBoxItem)?.Tag as string ?? "top";
        var tileW = new[] { TileW0, TileW1, TileW2 };
        var tileH = new[] { TileH0, TileH1, TileH2 };
        var tileZ = new[] { TileZ0, TileZ1, TileZ2 };
        var tileX = new[] { TileX0, TileX1, TileX2 };
        var tileY = new[] { TileY0, TileY1, TileY2 };
        for (var i = 0; i < 3; i++)
        {
            if (double.TryParse(tileX[i].Text.Trim(), out var ox))
                _settings.ImageOffsetsX[i] = Math.Clamp(ox, -300, 300);
            if (double.TryParse(tileY[i].Text.Trim(), out var oy))
                _settings.ImageOffsetsY[i] = Math.Clamp(oy, -300, 300);
            if (double.TryParse(tileZ[i].Text.Trim(), out var z))
                _settings.ImageZooms[i] = Math.Clamp(z, 50, 400);
            if (double.TryParse(tileW[i].Text.Trim(), out var w))
                _settings.ImageWidths[i] = Math.Clamp(w, 20, 600);
            if (double.TryParse(tileH[i].Text.Trim(), out var h))
                _settings.ImageHeights[i] = Math.Clamp(h, 20, 600);
        }
        _settings.WindowLeft = double.TryParse(WindowLeftTextBox.Text.Trim(), out var x) ? x : null;
        _settings.WindowTop = double.TryParse(WindowTopTextBox.Text.Trim(), out var y) ? y : null;
        if (_settings.WindowLeft is null || _settings.WindowTop is null)
            _settings.WindowLeft = _settings.WindowTop = null;
        _settings.FontSizeOffset = Math.Clamp(FontSizeSlider.Value, AppSettings.MinimumFontSizeOffset, AppSettings.MaximumFontSizeOffset);
        _settings.Language = (LanguageComboBox.SelectedItem as System.Windows.Controls.ComboBoxItem)?.Tag as string ?? "ko-KR";
    }

    private void OnCancelClick(object sender, RoutedEventArgs e)
    {
        _previewTimer.Stop();
        DialogResult = false;
    }

    private static readonly (string Key, string Label)[] s_opacityPanels =
    {
        ("options", Lang.T("선택지 추천")), ("placement", Lang.T("배치 추천")), ("opponent", Lang.T("상대 · 전투 예측")),
        ("build", Lang.T("목표 빌드")), ("review", Lang.T("복기")), ("sell", Lang.T("팔기 추천")),
    };

    private readonly Dictionary<string, System.Windows.Controls.Slider> _panelOpacitySliders = new();

    /// <summary>창마다 배경 불투명도 슬라이더(사용자 "오버레이별로 배경 투명도 지정할 수 있게"). 처음 값은 공통 불투명도.</summary>
    private void BuildPanelOpacityRows(AppSettings settings)
    {
        var gray = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(0xCC, 0xCC, 0xCC));
        foreach (var (key, label) in s_opacityPanels)
        {
            var grid = new System.Windows.Controls.Grid { Margin = new Thickness(0, 6, 0, 0) };
            grid.ColumnDefinitions.Add(new System.Windows.Controls.ColumnDefinition { Width = new GridLength(130) });
            grid.ColumnDefinitions.Add(new System.Windows.Controls.ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new System.Windows.Controls.ColumnDefinition { Width = new GridLength(50) });
            var name = new System.Windows.Controls.TextBlock { Text = label, FontSize = 13, Foreground = gray, VerticalAlignment = VerticalAlignment.Center };
            var value = settings.OverlayPanelOpacity.TryGetValue(key, out var v) ? v : settings.OverlayOpacity;
            var slider = new System.Windows.Controls.Slider
            {
                Minimum = 0, Maximum = 1, TickFrequency = 0.05, IsSnapToTickEnabled = true,
                Value = Math.Clamp(value, 0, 1), VerticalAlignment = VerticalAlignment.Center,
            };
            var text = new System.Windows.Controls.TextBlock
            {
                Text = $"{slider.Value:P0}", FontSize = 13, Foreground = gray,
                HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center,
            };
            slider.ValueChanged += (_, e) => text.Text = $"{e.NewValue:P0}";
            System.Windows.Controls.Grid.SetColumn(slider, 1);
            System.Windows.Controls.Grid.SetColumn(text, 2);
            grid.Children.Add(name);
            grid.Children.Add(slider);
            grid.Children.Add(text);
            PanelOpacityPanel.Children.Add(grid);
            _panelOpacitySliders[key] = slider;
        }
    }

    private void OnOverlayBorderChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (OverlayBorderText is not null)
            OverlayBorderText.Text = $"{e.NewValue:0}px";
    }

    /// <summary>"#RRGGBB" 색 글자를 읽는다(틀리면 null).</summary>
    private static System.Windows.Media.Color? ParseColor(string? text)
    {
        try
        {
            return text is { Length: > 0 } t && t.Trim().StartsWith('#')
                ? (System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString(t.Trim())
                : null;
        }
        catch (FormatException)
        {
            return null;
        }
    }

    private void OnOverlayBorderColorChanged(object sender, System.Windows.Controls.TextChangedEventArgs e)
    {
        if (OverlayBorderBestSwatch is null || OverlayBorderChangeSwatch is null)
            return;
        foreach (var (box, swatch) in new[] { (OverlayBorderBestBox, OverlayBorderBestSwatch), (OverlayBorderChangeBox, OverlayBorderChangeSwatch) })
            if (box is not null)
                swatch.Background = ParseColor(box.Text) is { } c ? new System.Windows.Media.SolidColorBrush(c) : System.Windows.Media.Brushes.Transparent;
    }

    private void OnOverlayBoardChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (OverlayBoardText is not null)
            OverlayBoardText.Text = $"{e.NewValue:P0}";
    }

    private void OnOverlayFontChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (OverlayFontText is not null)
            OverlayFontText.Text = $"{e.NewValue:P0}";
    }

    private void OnOverlayOpacityChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (OverlayOpacityText is not null)
            OverlayOpacityText.Text = $"{e.NewValue:P0}";
    }

    private readonly Dictionary<string, (System.Windows.Controls.TextBox Primary, System.Windows.Controls.TextBox Secondary)> _hotkeyBoxes = new();

    /// <summary>단축키 표: 동작 · 주 키 · 보조 키 · 설명. 칸을 누르고 키를 누르면 바뀐다.</summary>
    private void BuildHotkeyRows(Dictionary<string, string[]>? bindings)
    {
        HotkeyGrid.Children.Clear();
        HotkeyGrid.RowDefinitions.Clear();
        _hotkeyBoxes.Clear();
        var header = new[] { Lang.T("동작"), Lang.T("주 키"), Lang.T("보조 키"), Lang.T("설명") };
        HotkeyGrid.RowDefinitions.Add(new System.Windows.Controls.RowDefinition { Height = GridLength.Auto });
        for (var c = 0; c < header.Length; c++)
        {
            var h = new System.Windows.Controls.TextBlock { Text = header[c], FontSize = 12, Foreground = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(0x88, 0x88, 0x88)), Margin = new Thickness(0, 0, 0, 4) };
            System.Windows.Controls.Grid.SetColumn(h, c);
            HotkeyGrid.Children.Add(h);
        }
        var row = 1;
        foreach (var action in BazaarAdvisor.Forms.GameHotkeys.All)
        {
            HotkeyGrid.RowDefinitions.Add(new System.Windows.Controls.RowDefinition { Height = GridLength.Auto });
            var (primary, secondary) = BazaarAdvisor.Forms.GameHotkeys.Get(bindings, action);
            var label = new System.Windows.Controls.TextBlock { Text = action.Label, FontSize = 13, FontWeight = FontWeights.Bold, Foreground = System.Windows.Media.Brushes.White, Margin = new Thickness(0, 4, 0, 4), VerticalAlignment = VerticalAlignment.Center };
            System.Windows.Controls.Grid.SetRow(label, row);
            HotkeyGrid.Children.Add(label);
            var p = KeyBox(primary);
            var s = KeyBox(secondary);
            System.Windows.Controls.Grid.SetRow(p, row);
            System.Windows.Controls.Grid.SetColumn(p, 1);
            System.Windows.Controls.Grid.SetRow(s, row);
            System.Windows.Controls.Grid.SetColumn(s, 2);
            HotkeyGrid.Children.Add(p);
            HotkeyGrid.Children.Add(s);
            var detail = new System.Windows.Controls.TextBlock { Text = action.Detail, FontSize = 12, Foreground = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(0xCC, 0xCC, 0xCC)), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(8, 4, 0, 4), VerticalAlignment = VerticalAlignment.Center };
            System.Windows.Controls.Grid.SetRow(detail, row);
            System.Windows.Controls.Grid.SetColumn(detail, 3);
            HotkeyGrid.Children.Add(detail);
            _hotkeyBoxes[action.Id] = (p, s);
            row++;
        }
        UpdateHotkeyConflicts();
    }

    private System.Windows.Controls.TextBox KeyBox(string key)
    {
        var box = new System.Windows.Controls.TextBox
        {
            Tag = key,
            Text = BazaarAdvisor.Forms.GameHotkeys.Display(key),
            IsReadOnly = true,
            IsReadOnlyCaretVisible = false,
            Margin = new Thickness(0, 2, 6, 2),
            Padding = new Thickness(4, 2, 4, 2),
            HorizontalContentAlignment = HorizontalAlignment.Center,
            Cursor = System.Windows.Input.Cursors.Hand,
            ToolTip = Lang.T("누르고 쓸 키를 누르세요 (Delete · Backspace = 지우기)"),
        };
        box.PreviewKeyDown += (_, e) =>
        {
            var k = e.Key == System.Windows.Input.Key.System ? e.SystemKey : e.Key;
            if (k is System.Windows.Input.Key.Escape)
                return;
            e.Handled = true;
            if (k is System.Windows.Input.Key.Delete or System.Windows.Input.Key.Back)
            {
                box.Tag = "";
                box.Text = "";
            }
            else if (BazaarAdvisor.Forms.GameHotkeys.FromWpf(k) is { } name)
            {
                box.Tag = name;
                box.Text = BazaarAdvisor.Forms.GameHotkeys.Display(name);
                // 다른 동작에 이미 쓰던 키면 거기서는 푼다(사용자 "보조 단축키는 지정하면 기존 단축키는 풀리게, 알림만").
                // 메인 메뉴의 재개는 다른 화면이라 겹쳐도 된다.
                var mine = _hotkeyBoxes.FirstOrDefault(b => b.Value.Primary == box || b.Value.Secondary == box).Key;
                var freed = new List<string>();
                foreach (var (id, (pBox, sBox)) in _hotkeyBoxes)
                {
                    if (id == "resume" || mine == "resume")
                        continue;
                    foreach (var other in new[] { pBox, sBox })
                    {
                        if (other == box || (string)other.Tag != name)
                            continue;
                        other.Tag = "";
                        other.Text = "";
                        freed.Add(BazaarAdvisor.Forms.GameHotkeys.All.FirstOrDefault(a => a.Id == id)?.Label ?? id);
                    }
                }
                UpdateHotkeyConflicts();
                if (freed.Count > 0)
                    HotkeyConflictText.Text = Lang.F($"{BazaarAdvisor.Forms.GameHotkeys.Display(name)} 키를 '{string.Join("', '", freed)}'에서 풀었습니다");
                return;
            }
            UpdateHotkeyConflicts();
        };
        return box;
    }

    /// <summary>같은 화면에서 겹치는 키 알림(메인 메뉴의 재개는 다른 화면이라 겹쳐도 된다).</summary>
    private void UpdateHotkeyConflicts()
    {
        var used = _hotkeyBoxes.Where(b => b.Key != "resume")
            .SelectMany(b => new[] { (b.Key, Key: (string)b.Value.Primary.Tag), (b.Key, Key: (string)b.Value.Secondary.Tag) })
            .Where(x => x.Key.Length > 0).ToList();
        var dup = used.GroupBy(x => x.Key).Where(g => g.Count() > 1).Select(g => BazaarAdvisor.Forms.GameHotkeys.Display(g.Key)).ToList();
        HotkeyConflictText.Text = dup.Count > 0 ? Lang.F($"겹치는 키: {string.Join(", ", dup)} — 위 동작이 먼저 실행됩니다") : "";
    }

    private void OnHotkeysResetClick(object sender, RoutedEventArgs e) => BuildHotkeyRows(null);
}
