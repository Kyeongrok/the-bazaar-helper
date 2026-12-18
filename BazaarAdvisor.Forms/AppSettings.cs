using System.IO;
using System.Text.Json;
using BazaarAdvisor.Main.Services;

namespace BazaarAdvisor.Forms;

/// <summary>
/// 타이틀바 왼쪽 ⚙ 버튼의 설정 창에서 바꾸는 사용자 설정.
/// %AppData%\BazaarAdvisor\settings.json에 저장해 다음 실행에도 유지한다.
/// </summary>
public sealed class AppSettings
{
    private static readonly string SettingsPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "BazaarAdvisor", "settings.json");

    /// <summary>The Bazaar 설치 폴더(플러그인 설치에 쓴다).</summary>
    public string GameDirectory { get; set; } = PluginInstaller.DefaultGameDirectory;

    /// <summary>게임 위에 창을 띄워 둘지. 게임을 창 모드로 하고 옆에 붙여 쓰기 좋다.</summary>
    public bool AlwaysOnTop { get; set; }

    /// <summary>카드 이름 등 표시 언어. 게임의 번역 DB(ko-KR, ja-JP …)를 쓴다. "en"이면 영어 원문.</summary>
    public string Language { get; set; } = "ko-KR";

    /// <summary>창 배경 불투명도(0.2~1). 낮추면 게임이 비쳐 보여 "항상 위"로 얹어 두기 좋다.</summary>
    public double BackgroundOpacity { get; set; } = 1.0;

    public const double MinimumBackgroundOpacity = 0.2;

    /// <summary>글자 크기 조정(포인트). 화면의 모든 글자에 더한다. 기본 +2.</summary>
    public double FontSizeOffset { get; set; } = 2;

    public const double MinimumFontSizeOffset = -2;
    public const double MaximumFontSizeOffset = 10;

    /// <summary>선택지에 카드 효과 문장(툴팁 내용)을 보일지. 게임에도 나오므로 기본은 끔.</summary>
    public bool ShowCardEffects { get; set; }

    public static AppSettings Load()
    {
        try
        {
            if (File.Exists(SettingsPath))
            {
                var loaded = JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(SettingsPath));
                if (loaded is not null)
                {
                    if (string.IsNullOrWhiteSpace(loaded.GameDirectory))
                        loaded.GameDirectory = PluginInstaller.DefaultGameDirectory;
                    if (string.IsNullOrWhiteSpace(loaded.Language))
                        loaded.Language = "ko-KR";
                    loaded.BackgroundOpacity = Math.Clamp(loaded.BackgroundOpacity, MinimumBackgroundOpacity, 1.0);
                    loaded.FontSizeOffset = Math.Clamp(loaded.FontSizeOffset, MinimumFontSizeOffset, MaximumFontSizeOffset);
                    return loaded;
                }
            }
        }
        catch
        {
            // 설정 파일이 없거나 깨졌으면 기본값으로 시작한다.
        }

        return new AppSettings();
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(SettingsPath)!);
            File.WriteAllText(
                SettingsPath,
                JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch
        {
            // 저장 실패는 무시(이번 실행에만 적용된다).
        }
    }
}
