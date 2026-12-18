using System.IO;

namespace BazaarAdvisor.Main.Services;

/// <summary>게임과 플러그인이 쓰는 폴더 위치.</summary>
public static class GamePaths
{
    /// <summary>플러그인 출력 폴더: %LocalAppData%\BazaarAdvisor (state.json, images\, wanted.txt).</summary>
    public static string AdvisorData { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "BazaarAdvisor");

    /// <summary>
    /// 게임(Unity)의 persistentDataPath 아래 캐시: %UserProfile%\AppData\LocalLow\Tempo Storm\The Bazaar\prod\cache.
    /// 여기에 cards.json(전체 카드 DB)과 translations\ko-KR.bytes(번역 DB)가 있다.
    /// </summary>
    public static string GameCache { get; } = Path.Combine(
        Directory.GetParent(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData))!.FullName,
        "LocalLow", "Tempo Storm", "The Bazaar", "prod", "cache");

    public static string CardsJson => Path.Combine(GameCache, "cards.json");

    /// <summary>게임이 지금 쓰는 카드 데이터(SQLite, 카드마다 JSON).</summary>
    public static string GameDataDb => Path.Combine(GameCache, "GameData.db");

    public static string TranslationDb(string locale) => Path.Combine(GameCache, "translations", locale + ".bytes");
}
