using System.Text;

namespace BazaarAdvisor.Main.Services;

/// <summary>
/// 카드 이름 비교용 키. 대소문자, 공백, 따옴표(’ ' 등), 기호를 무시한다.
/// 예: "Magnus' Femur" == "magnus femur" == "Magnus’ Femur".
/// </summary>
public static class NameKey
{
    public static string Of(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
            return "";
        var sb = new StringBuilder(name.Length);
        foreach (var ch in name)
        {
            if (char.IsLetterOrDigit(ch))
                sb.Append(char.ToLowerInvariant(ch));
            else if (ch == '&')
                sb.Append("and");
        }
        return sb.ToString();
    }
}
