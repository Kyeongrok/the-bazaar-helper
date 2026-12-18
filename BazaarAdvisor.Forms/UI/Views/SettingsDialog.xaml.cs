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

    /// <param name="previewOpacity">슬라이더를 움직이는 동안 창에 바로 반영(취소하면 호출한 쪽이 원래 값으로 되돌림).</param>
    public SettingsDialog(AppSettings settings, IPluginInstaller installer, string statePath, Action<double>? previewOpacity = null,
        Action<double>? previewFontSize = null)
    {
        InitializeComponent();
        _settings = settings;
        _installer = installer;
        _previewOpacity = previewOpacity;
        _previewFontSize = previewFontSize;

        GameDirectoryTextBox.Text = settings.GameDirectory;
        OpacitySlider.Value = settings.BackgroundOpacity;
        FontSizeSlider.Value = settings.FontSizeOffset;
        ShowCardEffectsCheckBox.IsChecked = settings.ShowCardEffects;
        ShowGameOverlayCheckBox.IsChecked = settings.ShowGameOverlay;
        OverlayBadgesCheckBox.IsChecked = settings.OverlayBadges;
        OverlayMovesCheckBox.IsChecked = settings.OverlayMoves;
        OverlaySummaryCheckBox.IsChecked = settings.OverlayBottomLine;
        OverlayOptionsPanelCheckBox.IsChecked = settings.OverlayOptionsPanel;
        OverlayPlacementPanelCheckBox.IsChecked = settings.OverlayPlacementPanel;
        OverlayOpponentPanelCheckBox.IsChecked = settings.OverlayOpponentPanel;
        OverlayFontSlider.Value = Math.Clamp(settings.OverlayFontScale, 0.6, 2);
        OverlayFontText.Text = $"{OverlayFontSlider.Value:P0}";
        OverlayBoardSlider.Value = Math.Clamp(settings.OverlayBoardScale, 1, 3);
        OverlayBoardText.Text = $"{OverlayBoardSlider.Value:P0}";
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
        StatePathText.Text = $"상태 파일: {statePath}";
        RefreshPluginStatus();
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
            Title = "The Bazaar 설치 폴더 선택",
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
            MessageBox.Show(this, "플러그인을 설치했습니다. 게임을 (다시) 실행하면 상태가 전달됩니다.", "설치 완료",
                MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex.Message, "설치 실패", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void OnOkClick(object sender, RoutedEventArgs e)
    {
        var dir = GameDirectoryTextBox.Text.Trim();
        _settings.GameDirectory = string.IsNullOrEmpty(dir) ? PluginInstaller.DefaultGameDirectory : dir;
        _settings.BackgroundOpacity = Math.Clamp(OpacitySlider.Value, AppSettings.MinimumBackgroundOpacity, 1.0);
        _settings.ShowCardEffects = ShowCardEffectsCheckBox.IsChecked == true;
        _settings.ShowGameOverlay = ShowGameOverlayCheckBox.IsChecked == true;
        _settings.OverlayBadges = OverlayBadgesCheckBox.IsChecked == true;
        _settings.OverlayMoves = OverlayMovesCheckBox.IsChecked == true;
        _settings.OverlayBottomLine = OverlaySummaryCheckBox.IsChecked == true;
        _settings.OverlayOptionsPanel = OverlayOptionsPanelCheckBox.IsChecked == true;
        _settings.OverlayPlacementPanel = OverlayPlacementPanelCheckBox.IsChecked == true;
        _settings.OverlayOpponentPanel = OverlayOpponentPanelCheckBox.IsChecked == true;
        _settings.OverlayOpacity = Math.Clamp(OverlayOpacitySlider.Value, 0.1, 1);
        _settings.OverlayFontScale = Math.Clamp(OverlayFontSlider.Value, 0.6, 2);
        _settings.OverlayBoardScale = Math.Clamp(OverlayBoardSlider.Value, 1, 3);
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
        DialogResult = true;
    }

    private void OnCancelClick(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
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
}
