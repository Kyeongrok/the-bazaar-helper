using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Text;

namespace BazaarAdvisor
{
    /// <summary>
    /// 헬퍼가 쓰는 글(메뉴 · 추천 이유 · 설정 …)의 화면 언어. 한국어 원문이 곧 번역표의 키다.
    /// 번역표: Lang\언어.tsv (한 줄 = 원문 \t 번역, 줄바꿈은 \n). 끼워 넣는 값은 {0}, {1:0.#} 꼴로 적는다.
    /// 번역이 없으면 한국어 원문을 그대로 쓴다. 앱과 게임 플러그인이 이 파일을 같이 쓴다.
    /// 카드 이름은 게임 번역 DB(Translator)가 맡는다.
    /// </summary>
    public static class Lang
    {
        public const string Korean = "ko";

        private static Dictionary<string, string>? s_table;

        /// <summary>지금 언어: ko · en.</summary>
        public static string Current { get; private set; } = Korean;

        public static bool IsKorean => s_table is null;

        /// <summary>설정의 언어 코드(ko-KR · en …)로 맞춘다. 번역표가 없는 언어면 한국어로 둔다.</summary>
        public static void Use(string? locale)
        {
            var code = (locale ?? "").Split('-')[0].ToLowerInvariant();
            if (code == Current)
                return;
            var table = code.Length == 0 || code == Korean ? null : Load(code);
            s_table = table;
            Current = table is null ? Korean : code;
        }

        /// <summary>고정된 글.</summary>
        /// <remarks>같은 한국어가 자리에 따라 다르게 번역될 때는 뒤에 "§자리"를 붙인다(일반§설정 탭). 화면에는 § 앞만 나온다.</remarks>
        public static string T(string korean)
        {
            if (s_table is { } table && table.TryGetValue(korean, out var text))
                return text;
            var mark = korean.IndexOf('§');
            return mark < 0 ? korean : korean.Substring(0, mark);
        }

        /// <summary>값을 끼워 넣는 글: Lang.F($"{n}승").</summary>
        public static string F(FormattableString text) =>
            s_table is { } table && table.TryGetValue(text.Format, out var format)
                ? string.Format(CultureInfo.CurrentCulture, format, text.GetArguments())
                : text.ToString(CultureInfo.CurrentCulture);

        /// <summary>번역표를 읽는다(없으면 null).</summary>
        public static Dictionary<string, string>? Load(string code)
        {
            using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("Lang." + code + ".tsv");
            if (stream is null)
                return null;
            var table = new Dictionary<string, string>(StringComparer.Ordinal);
            using var reader = new StreamReader(stream, Encoding.UTF8);
            while (reader.ReadLine() is { } line)
            {
                var tab = line.IndexOf('\t');
                if (tab > 0 && line[0] != '#')
                    table[Unescape(line.Substring(0, tab))] = Unescape(line.Substring(tab + 1));
            }
            return table;
        }

        private static string Unescape(string text) => text.Replace("\\n", "\n").Replace("\\t", "\t");
    }
}
