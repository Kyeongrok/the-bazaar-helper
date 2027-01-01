using System.Text.Json;

namespace BazaarAdvisor.Main.Services;

/// <summary>
/// 이벤트 예측 피드백(사용자 "점수를 높게 잡았는데 실제로 저 예상 점수 안 나오면 이것도 피드백 가게"):
/// 이벤트(소원의 분수 · 상인 …)를 고를 때의 기대 전투력과, 끝난 뒤 실제로 늘어난 전투력(가진 카드로 짠 가장 좋은 보드 기준)을
/// event-feedback.jsonl 에 남기고, 같은 이벤트의 다음 예측을 실제 / 예측 비율로 고친다(기록이 적으면 덜).
/// </summary>
public static class EventFeedback
{
    public sealed record Entry(DateTime Time, int Day, string Key, string Name, double Predicted, double Actual);

    private static readonly object Gate = new();
    private static List<Entry>? s_entries;

    public static string FilePath => Path.Combine(GamePaths.AdvisorData, "event-feedback.jsonl");

    /// <summary>
    /// 상인에서 아무것도 못 산 옛 방문(실제 0). 12-24 아침까지 이런 방문 498번 가운데 100번만 기록돼 상인이 늘 이득인 것처럼 보였다
    /// (사용자 "큐리오 자꾸 추천하냐 거의 살거 없던데"). 선택지 기록에서 되살린 것이라 예측은 어림. 지우면 없던 것으로 된다.
    /// </summary>
    private static string MissedPath => Path.Combine(GamePaths.AdvisorData, "event-feedback-missed.jsonl");

    private static List<Entry> Entries()
    {
        lock (Gate)
        {
            if (s_entries is not null)
                return s_entries;
            s_entries = new List<Entry>();
            try
            {
                foreach (var path in new[] { FilePath, MissedPath }.Where(File.Exists))
                    foreach (var line in File.ReadLines(path))
                    {
                        try
                        {
                            if (JsonSerializer.Deserialize<Entry>(line) is { } e)
                                s_entries.Add(e);
                        }
                        catch (JsonException)
                        {
                        }
                    }
            }
            catch (IOException)
            {
            }
            return s_entries;
        }
    }

    /// <summary>
    /// 가진 아이템 · 스킬 서명(id · 등급 · 인챈트): 이벤트에서 아무것도 안 받았는지 가린다. 스킬을 빼고 보던 때는 스킬만 산 방문이
    /// 0 으로 남아(12-28 까지 288번, 다시 계산하면 평균 +471) 스킬 상인을 실제의 54%로 쳤다(다른 곳은 90%).
    /// </summary>
    public static string Owned(Models.GameSnapshot s) =>
        string.Join(",", s.Board.Concat(s.Stash).Where(c => c.IsItem).Concat(s.Skills).Select(c => $"{c.Id}/{c.Tier}/{c.Enchantment}").OrderBy(x => x, StringComparer.Ordinal));

    public static void Record(Entry entry)
    {
        lock (Gate)
        {
            Entries().Add(entry);
            try
            {
                Directory.CreateDirectory(GamePaths.AdvisorData);
                File.AppendAllText(FilePath, JsonSerializer.Serialize(entry) + Environment.NewLine);
            }
            catch (IOException)
            {
            }
        }
    }

    /// <summary>
    /// 같은 이벤트(템플릿 id)와 같은 무리(상인 · 그 밖)의 기록으로 낸 보정 배율과 설명. 기록이 없으면 (1, null).
    /// 기록이 적은 이벤트는 무리의 배율로 당긴다. 못 산 방문까지 넣어 차례로 맞혀 보면 순위 상관은 예전과 같고(0.11) 오차만 442 → 385 로 준다.
    /// </summary>
    /// <param name="isShop">템플릿 id 가 리롤되는 상인인지.</param>
    /// <param name="day">지금 날짜와 이번 예측: 그 무렵 보통 예측보다 크면 줄인 몫까지 배율에 넣는다.</param>
    public static (double Factor, string? Text) Correction(string? key, Func<string, bool> isShop, int day, double predicted)
    {
        if (string.IsNullOrEmpty(key))
            return (1, null);
        lock (Gate)
        {
            var entries = Entries();
            if (s_tamed is null || s_tamedCount != entries.Count)
            {
                s_tamedCount = entries.Count;
                var all = entries.Where(e => e.Predicted > 1).ToList();
                s_usual = Enumerable.Range(0, 21).Select(d => Usual(all, d)).ToArray();
                s_tamed = all.Select(e => e with { Predicted = Tame(e.Predicted, s_usual[Math.Clamp(e.Day, 0, 20)]) }).ToList();
            }
            var (factor, text) = Correct(s_tamed, key, isShop);
            var tamed = Tame(predicted, s_usual![Math.Clamp(day, 0, 20)]);
            return tamed < predicted ? (factor * tamed / predicted, Lang.F($"{text} · 큰 예측은 실제가 못 따라와 줄임 ×{tamed / predicted:0.00}")) : (factor, text);
        }
    }

    private static List<Entry>? s_tamed;
    private static double[]? s_usual;
    private static int s_tamedCount;

    /// <summary>그 무렵(하루 앞뒤) 예측의 가운데 값. 기록이 20번이 안 되면 0(줄이지 않음).</summary>
    internal static double Usual(IReadOnlyList<Entry> all, int day)
    {
        var near = all.Where(e => Math.Abs(e.Day - day) <= 1).TakeLast(1200).Select(e => e.Predicted).Order().ToList();
        return near.Count < 20 ? 0 : near[near.Count / 2];
    }

    /// <summary>
    /// 보통보다 큰 예측은 넘는 만큼을 0.5제곱으로 줄인다: 8일차 뒤 예측 1589 넘는 것 150번의 실제는 대부분 0 이었다(12-24~27).
    /// 지난 기록만 보고 차례로 맞혀 보면 날 안 순위 상관 0.21 → 0.25(±0.006), 오차 1.34 → 1.25.
    /// 고른 뒤 실제 승률 변화와의 순위 상관(2829번)도 0.5 가 가장 확실했다: +0.012 ±0.005 (0.3 은 +0.009 ±0.007).
    /// </summary>
    internal static double Tame(double predicted, double usual) =>
        usual > 0 && predicted > usual ? usual * Math.Pow(predicted / usual, 0.5) : predicted;

    internal static (double Factor, string? Text) Correct(IReadOnlyList<Entry> all, string key, Func<string, bool> isShop)
    {
        // 음수는 그 사이 다른 일(팔기 · 날 바뀜 · 일시 효과 끝)이 섞인 것이라 0으로, 어쩌다 크게 뛴 것은 예측의 4배까지만 본다.
        static double Ratio(IReadOnlyList<Entry> es) => es.Sum(e => Math.Clamp(e.Actual, 0, 4 * e.Predicted)) / es.Sum(e => e.Predicted);
        var shop = isShop(key);
        var group = all.Where(e => isShop(e.Key) == shop).ToList();
        if (group.Count == 0)
            return (1, null);
        var usual = (Ratio(group) * group.Count + 20) / (group.Count + 20);
        var own = all.Where(e => e.Key == key).ToList();
        var factor = Math.Clamp(((own.Count > 0 ? Ratio(own) * own.Count : 0) + usual * 4) / (own.Count + 4), 0.2, 2);
        var kind = shop ? Lang.T("상인") : Lang.T("이벤트");
        var text = own.Count == 0 ? Lang.F($"{kind} 기록 {group.Count}번으로 보정 ×{factor:0.00}")
            : Lang.F($"실제 기록 {own.Count}번: 예측 평균 +{own.Average(e => e.Predicted):0} → 실제 +{own.Average(e => Math.Max(0, e.Actual)):0} (×{factor:0.00})");
        return (factor, text);
    }
}
