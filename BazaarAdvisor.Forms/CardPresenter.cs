using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using BazaarAdvisor.Main.Services;

namespace BazaarAdvisor.Forms;

/// <summary>
/// 카드를 화면에 보여 줄 때 필요한 것들을 모은다: 화면 언어 이름(게임 번역 DB), 카드 그림(플러그인이 저장한 PNG),
/// bazaardb.gg 검색 링크. 점수 계산은 항상 영어 이름으로 하고, 여기서는 보여 주기만 바꾼다.
/// </summary>
public sealed class CardPresenter
{
    private readonly ITranslator _translator;
    private readonly ICardDatabase _cards;
    private readonly IImageStore _images;
    private readonly Dictionary<string, ImageSource> _bitmaps = new();

    public CardPresenter(ITranslator translator, ICardDatabase cards, IImageStore images)
    {
        _translator = translator;
        _cards = cards;
        _images = images;
    }

    public bool IsEnglish => _translator.IsEnglish;

    /// <summary>화면 언어 이름.</summary>
    public string Name(string? english) => _translator.Translate(english);

    /// <summary>빌드 이름. 내 덱 이름은 "내 10승 (…) — Meat · Waterskin" 처럼 뒤에 영어 카드 이름이 붙어 있어 그것만 화면 언어로.</summary>
    public string BuildName(string name)
    {
        var at = name.IndexOf(" — ", StringComparison.Ordinal);
        return at < 0 ? name : name[..(at + 3)] + string.Join(" · ", name[(at + 3)..].Split(" · ").Select(Name));
    }

    /// <summary>번역됐으면 영어 원문(작게 같이 보여 줌), 아니면 빈 문자열.</summary>
    public string SubName(string? english)
    {
        if (string.IsNullOrEmpty(english))
            return "";
        var shown = Name(english);
        return shown == english ? "" : english;
    }

    /// <summary>티어·인챈트·태그 같은 게임 용어. 게임 번역 DB에 있다(Bronze → 브론즈, Heavy → 무거운).</summary>
    public string Term(string? english) => string.IsNullOrEmpty(english) ? "" : Name(english);

    /// <summary>
    /// 카드 그림. 상태에 실린 ArtKey가 없으면(가이드 아이템 등) 게임 카드 DB에서 이름으로 찾는다.
    /// 아직 파일이 없으면 null이고, 플러그인에 요청해 두었다가 생기면 ImagesChanged로 다시 그린다.
    /// </summary>
    /// <summary>카드 그림 파일 경로(없으면 null). 게임 오버레이 창에 그림을 그릴 때 플러그인에 넘긴다.</summary>
    public string? ImagePath(string? artKey, string? englishName = null) =>
        _images.PathFor(string.IsNullOrEmpty(artKey) ? _cards.Find(englishName)?.ArtKey : artKey);

    public ImageSource? Image(string? artKey, string? englishName = null)
    {
        var key = string.IsNullOrEmpty(artKey) ? _cards.Find(englishName)?.ArtKey : artKey;
        var path = _images.PathFor(key);
        if (path is null)
            return null;
        if (_bitmaps.TryGetValue(path, out var cached))
            return cached;

        try
        {
            var bitmap = new BitmapImage();
            bitmap.BeginInit();
            // 파일을 잠그지 않도록 바로 메모리로 읽는다(플러그인이 같은 파일을 다시 쓸 수 있음).
            bitmap.CacheOption = BitmapCacheOption.OnLoad;
            bitmap.UriSource = new Uri(path, UriKind.Absolute);
            bitmap.DecodePixelWidth = 128;
            bitmap.EndInit();
            bitmap.Freeze();
            _bitmaps[path] = bitmap;
            return bitmap;
        }
        catch (Exception ex) when (ex is IOException or NotSupportedException or InvalidOperationException)
        {
            return null;
        }
    }

    // 가이드 문장에 영어로 섞여 나오는 게임 용어(카드 이름 말고).
    private static readonly string[] GuideTerms =
    {
        "Reagent", "Potion", "Weapon", "Slow", "Freeze", "Poison", "Regen", "Burn", "Shield", "Haste",
        "Crit", "Ammo", "Multicast", "Transform", "Relic", "Tool", "Friend", "Property", "Small", "Medium", "Large",
    };

    /// <summary>
    /// 가이드 팁처럼 한글 문장에 영어 카드 이름이 섞인 글을 화면 언어로 바꾼다.
    /// 가이드에 나오는 카드 이름과 몇몇 게임 용어만, 긴 이름부터 단어 단위로 바꾼다(번역이 없으면 그대로).
    /// </summary>
    public string Localize(string text, IEnumerable<string> cardNames)
    {
        if (IsEnglish || string.IsNullOrEmpty(text))
            return text;
        foreach (var name in cardNames.Concat(GuideTerms).Distinct().OrderByDescending(n => n.Length))
        {
            if (!text.Contains(name, StringComparison.Ordinal))
                continue;
            var shown = Name(name);
            if (shown == name)
                continue;
            text = System.Text.RegularExpressions.Regex.Replace(
                text, $@"(?<![A-Za-z]){System.Text.RegularExpressions.Regex.Escape(name)}(?![A-Za-z])", shown.Replace("$", "$$"));
        }
        return text;
    }

    /// <summary>
    /// 번역한 문장을 조각으로 나눈다: 카드 이름 조각은 English(원래 이름)를 가진다(색·그림 툴팁용).
    /// </summary>
    public List<(string Text, string? English)> Segments(string text, IEnumerable<string> cardNames)
    {
        var localized = Localize(text, cardNames);
        var names = cardNames.Distinct()
            .Select(n => (English: n, Shown: Name(n)))
            .Where(x => x.Shown.Length >= 2)
            .OrderByDescending(x => x.Shown.Length)
            .ToList();
        var result = new List<(string Text, string? English)>();
        var i = 0;
        var plainStart = 0;
        while (i < localized.Length)
        {
            var hit = names.FirstOrDefault(x => string.CompareOrdinal(localized, i, x.Shown, 0, x.Shown.Length) == 0);
            if (hit.Shown is null)
            {
                i++;
                continue;
            }
            if (i > plainStart)
                result.Add((localized[plainStart..i], null));
            result.Add((hit.Shown, hit.English));
            i += hit.Shown.Length;
            plainStart = i;
        }
        if (plainStart < localized.Length)
            result.Add((localized[plainStart..], null));
        return result;
    }

    /// <summary>bazaardb.gg 검색 주소(설치돼 있던 BazaarWheelClickFunc 플러그인과 같은 형식).</summary>
    public static string DbUrl(string? englishName, string? type)
    {
        var category = type switch
        {
            "Skill" => "Skill",
            "Item" => "Item",
            _ => "Item",
        };
        return $"https://bazaardb.gg/search?c={category}&q={Uri.EscapeDataString(englishName ?? "")}";
    }
}
