using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;

namespace BazaarAdvisor.Main.Services;

/// <summary>영어 원문 → 화면 언어 문자열. 번역이 없으면 원문을 그대로 돌려준다.</summary>
public interface ITranslator
{
    /// <summary>현재 언어 코드(예: ko-KR). 영어면 "en".</summary>
    string Locale { get; }

    bool IsEnglish { get; }

    string Translate(string? english);

    /// <summary>언어를 바꾼다. 번역 DB가 없으면 false(영어로 남음).</summary>
    bool SetLocale(string locale);
}

/// <summary>번역 DB 한 개(해시 → 번역문).</summary>
public interface ITranslationSource : IDisposable
{
    string? Find(string hash);
}

/// <summary>
/// 게임과 같은 방식으로 번역한다: 영어 원문을 UTF-8 MD5(소문자 16진수)로 바꿔 번역 DB에서 찾는다.
/// (TheBazaar.Localization.LocalizationService.TryGetText / LocalizationUtility.GetHash와 동일)
/// </summary>
public sealed class Translator : ITranslator, IDisposable
{
    public const string English = "en";

    private readonly Func<string, ITranslationSource?> _open;
    private readonly ConcurrentDictionary<string, string> _cache = new();

    // 번역 DB 연결(SQLite)은 여러 스레드가 함께 쓰면 안 된다. 추천 계산이 백그라운드에서도 번역을 부른다.
    private readonly object _gate = new();
    private ITranslationSource? _source;

    /// <param name="open">언어 코드로 번역 DB를 연다(없으면 null).</param>
    public Translator(Func<string, ITranslationSource?> open)
    {
        _open = open;
    }

    public string Locale { get; private set; } = English;

    public bool IsEnglish => _source is null;

    public bool SetLocale(string locale)
    {
        lock (_gate)
            return SetLocaleLocked(locale);
    }

    private bool SetLocaleLocked(string locale)
    {
        _source?.Dispose();
        _source = null;
        _cache.Clear();
        Locale = English;

        if (string.IsNullOrEmpty(locale) || locale == English)
            return true;

        _source = _open(locale);
        if (_source is null)
            return false;
        Locale = locale;
        return true;
    }

    /// <summary>
    /// 캐시된 번역 파일이 게임 화면과 다른 이름(게임이 새 번역을 받아 쓰는 경우). 게임에 보이는 이름으로 맞춘다.
    /// </summary>
    private static readonly Dictionary<string, string> Overrides = new(StringComparer.Ordinal)
    {
    };

    public string Translate(string? english)
    {
        if (string.IsNullOrEmpty(english))
            return english ?? "";
        if (_source is null)
            return english;
        if (Overrides.TryGetValue(english, out var fixedName))
            return fixedName;
        return _cache.GetOrAdd(english, e =>
        {
            try
            {
                lock (_gate)
                    return _source?.Find(Hash(e)) ?? e;
            }
            catch
            {
                return e;
            }
        });
    }

    public static string Hash(string text)
    {
        var bytes = MD5.HashData(Encoding.UTF8.GetBytes(text));
        return Convert.ToHexString(bytes).ToLowerInvariant();
    }

    public void Dispose() => _source?.Dispose();
}
