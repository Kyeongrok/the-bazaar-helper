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

    /// <summary>화면 언어: ko-KR · en. 카드 이름은 게임의 번역 DB, 헬퍼 글은 Lang\*.tsv 를 쓴다. 처음 켤 때는 Windows 언어를 따른다.</summary>
    public string Language { get; set; } = DefaultLanguage;

    private static string DefaultLanguage =>
        System.Globalization.CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "ko" ? "ko-KR" : "en";

    /// <summary>창 배경 불투명도(0.2~1). 낮추면 게임이 비쳐 보여 "항상 위"로 얹어 두기 좋다.</summary>
    public double BackgroundOpacity { get; set; } = 1.0;

    public const double MinimumBackgroundOpacity = 0.2;

    /// <summary>글자 크기 조정(포인트). 화면의 모든 글자에 더한다. 기본 +2.</summary>
    public double FontSizeOffset { get; set; } = 2;

    public const double MinimumFontSizeOffset = -2;
    public const double MaximumFontSizeOffset = 10;

    /// <summary>9일차부터도 전투를 30초까지 시뮬레이션할지. 기본 끔: 9일차부터는 20초 넘는 전투가 거의 없어 20초까지만(사용자 요청).</summary>
    public bool FullLengthFights { get; set; }

    /// <summary>선택지에 카드 효과 문장(툴팁 내용)을 보일지. 게임에도 나오므로 기본은 끔.</summary>
    public bool ShowCardEffects { get; set; }

    /// <summary>앱 메인에 "이번 상대"(선택지가 없을 때 상대 보드 · 승패 예측) 보이기. 기본 숨김(사용자 요청).</summary>
    public bool ShowAppOpponent { get; set; }

    /// <summary>앱 메인에 선택지 추천 목록 보이기. 기본 숨김(사용자 요청 — 게임 오버레이에 같은 내용).</summary>
    public bool ShowAppOptions { get; set; }

    /// <summary>메인 창의 "배치 추천" 영역(카드 그림 · 올리기/내리기 · 30초 전투)을 펼칠지. 게임 위 오버레이에도 나오므로 기본은 접힘.</summary>
    public bool ShowMainPlacement { get; set; }

    /// <summary>게임 화면의 선택지 카드 위에 순위·점수 배지를 띄울지(플러그인이 그린다). 기본 켬.</summary>
    public bool ShowGameOverlay { get; set; } = true;

    /// <summary>게임 화면 배지 · 창의 배경 불투명도(0.1~1). 낮추면 아래 카드 수치가 비쳐 보인다.</summary>
    public double OverlayOpacity { get; set; } = 0.9;

    /// <summary>카드 배지 위치: top(카드 윗변에 걸침, 기본) · inside(카드 안 위쪽) · middle(가운데) · bottom(카드 아래).</summary>
    public string OverlayPosition { get; set; } = "top";

    /// <summary>게임 오버레이 글자 크기 배율(0.6~2, 기본 1).</summary>
    public double OverlayFontScale { get; set; } = 1.0;

    /// <summary>오버레이 배치 추천 그림 크기 배율(1~3, 기본 1).</summary>
    public double OverlayBoardScale { get; set; } = 1.0;

    /// <summary>배치 추천 창 테두리 두께(0~10px, 0이면 안 그림) · 색("지금이 가장 좋음" · "다시 놓을 것 있음").</summary>
    public double OverlayBorderWidth { get; set; } = 3;
    public string OverlayBorderBest { get; set; } = "#40BF59";
    public string OverlayBorderChange { get; set; } = "#FF9926";

    /// <summary>오버레이 창별 배경 불투명도(0~1, 창 키 → 값). 없으면 공통 불투명도(OverlayOpacity).</summary>
    public Dictionary<string, double> OverlayPanelOpacity { get; set; } = new();

    /// <summary>게임 오버레이에 보일 항목: 선택지 카드 위 순위·점수 배지.</summary>
    public bool OverlayBadges { get; set; } = true;

    /// <summary>게임 오버레이에 보일 항목: 내 카드 위 배치 배지 (→ 2번째, ↓ 보관함으로).</summary>
    public bool OverlayMoves { get; set; } = true;

    /// <summary>게임 안 단축키(Q 재개 · 나가기, 1 · 2 · 3 고르기, R 리롤, 숫자 두 번 자리 바꾸기)를 쓸지.</summary>
    public bool GameHotkeys { get; set; } = true;

    /// <summary>런을 시작할 때 미리 골라질 모드: Unranked · Ranked · Tournament. 빈 문자열이면 게임이 기억한 대로(마지막에 시작한 일반 · 랭크).</summary>
    public string StartPlayMode { get; set; } = "";

    /// <summary>"추천 진행" 버튼 · K 키가 이어서 진행할 횟수(1~500, 사용자 "진행할 횟수 지정하는 기능을 설정에 넣으면 되지 기본값은 3이고").</summary>
    public int AutoStepCount { get; set; } = 3;

    /// <summary>메인 창 오른쪽 "시작"이 이어서 할 판 수(1~99).</summary>
    public int RunCount { get; set; } = 1;

    /// <summary>단축키 지정: 동작 id(GameHotkeys.All) → [주 키, 보조 키](Unity Key 이름, 빈 문자열 = 없음). 없으면 기본 키.</summary>
    public Dictionary<string, string[]> HotkeyBindings { get; set; } = new();

    /// <summary>게임 오버레이에 보일 항목: 화면 아래 전투 요약 줄.</summary>
    public bool OverlayBottomLine { get; set; }

    /// <summary>앱 상단 줄에서 숨길 항목 키(HeaderItems.All).</summary>
    public List<string> HiddenHeaderItems { get; set; } = new();

    /// <summary>게임 오버레이에 보일 항목: 선택지 추천 창.</summary>
    public bool OverlayOptionsPanel { get; set; } = true;

    /// <summary>게임 오버레이에 보일 항목: 배치 추천 창.</summary>
    public bool OverlayPlacementPanel { get; set; } = true;

    /// <summary>게임 오버레이에 보일 항목: 이번 상대 창.</summary>
    public bool OverlayOpponentPanel { get; set; } = true;

    /// <summary>게임 오버레이에 보일 항목: 목표 빌드 창.</summary>
    public bool OverlayBuildPanel { get; set; } = true;

    /// <summary>게임 오버레이에 보일 항목: 패배 회고 창(지고 나서 다음 전투 전까지).</summary>
    public bool OverlayReviewPanel { get; set; } = true;

    /// <summary>앱을 켤 때 창 위치(화면 좌표 X, Y). 비어 있으면 Windows 가 정한 기본 위치.</summary>
    public double? WindowLeft { get; set; }

    public double? WindowTop { get; set; }

    /// <summary>
    /// 배치 추천 · 상대 보드 칸 안에 그릴 그림 크기(픽셀). 1칸(작은) · 2칸(중간) · 3칸(큰) 아이템마다 가로 · 세로.
    /// 칸 크기는 고정이고, 그림은 가운데 맞춰 칸 밖은 잘린다. 칸보다 작게 하면 여백이 생긴다.
    /// </summary>
    public double[] ImageWidths { get; set; } = { 72, 156, 240 };

    public double[] ImageHeights { get; set; } = { 156, 156, 156 };

    /// <summary>칸 안 그림 확대(%). 100 = 그대로, 크게 하면 그림 가운데를 확대해 보여 준다.</summary>
    public double[] ImageZooms { get; set; } = { 100, 100, 100 };

    /// <summary>칸 안 그림 위치 이동(px). X 는 +가 오른쪽, Y 는 +가 아래.</summary>
    public double[] ImageOffsetsX { get; set; } = { 0, 0, 0 };

    public double[] ImageOffsetsY { get; set; } = { 0, 0, 0 };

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
                        loaded.Language = DefaultLanguage;
                    loaded.BackgroundOpacity = Math.Clamp(loaded.BackgroundOpacity, MinimumBackgroundOpacity, 1.0);
                    if (loaded.ImageWidths is not { Length: 3 })
                        loaded.ImageWidths = new double[] { 72, 156, 240 };
                    if (loaded.ImageOffsetsX is not { Length: 3 })
                        loaded.ImageOffsetsX = new double[3];
                    if (loaded.ImageOffsetsY is not { Length: 3 })
                        loaded.ImageOffsetsY = new double[3];
                    if (loaded.ImageZooms is not { Length: 3 })
                        loaded.ImageZooms = new double[] { 100, 100, 100 };
                    if (loaded.ImageHeights is not { Length: 3 })
                        loaded.ImageHeights = new double[] { 156, 156, 156 };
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
