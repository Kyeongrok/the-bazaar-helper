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
        _settings.FontSizeOffset = Math.Clamp(FontSizeSlider.Value, AppSettings.MinimumFontSizeOffset, AppSettings.MaximumFontSizeOffset);
        _settings.Language = (LanguageComboBox.SelectedItem as System.Windows.Controls.ComboBoxItem)?.Tag as string ?? "ko-KR";
        DialogResult = true;
    }

    private void OnCancelClick(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
    }
}
