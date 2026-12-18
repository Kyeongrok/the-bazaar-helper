namespace BazaarAdvisor.Main.Services;

/// <summary>
/// 이름 뒤에 붙는 조사를 받침에 맞춰 고른다(예: "마법 융단과", "편지 칼과", "물약 증류소와").
/// 한글이 아닌 글자로 끝나면(영어 이름) 받침이 없는 쪽을 쓴다.
/// </summary>
public static class Josa
{
    public static string WaGwa(string word) => HasFinalConsonant(word) ? "과" : "와";

    public static string EunNeun(string word) => HasFinalConsonant(word) ? "은" : "는";

    public static string IGa(string word) => HasFinalConsonant(word) ? "이" : "가";

    private static bool HasFinalConsonant(string word)
    {
        var trimmed = word.TrimEnd(' ', ')', '\'', '"');
        if (trimmed.Length == 0)
            return false;
        var last = trimmed[^1];
        if (last < '가' || last > '힣')
            return false;
        return (last - '가') % 28 != 0;
    }
}
