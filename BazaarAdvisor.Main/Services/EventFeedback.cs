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

    private static List<Entry> Entries()
    {
        lock (Gate)
        {
            if (s_entries is not null)
                return s_entries;
            s_entries = new List<Entry>();
            try
            {
                if (File.Exists(FilePath))
                    foreach (var line in File.ReadLines(FilePath))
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
    /// 같은 이벤트(템플릿 id)의 기록으로 낸 보정 배율과 설명. 기록이 없으면 (1, null).
    /// 배율 = 1 + w × (Σ실제 / Σ예측 − 1), w = n / (n + 2) — 한두 번은 운일 수 있어 조금만 움직인다. 0.2 ~ 1.5 로 묶는다.
    /// </summary>
    public static (double Factor, string? Text) Correction(string? key)
    {
        if (string.IsNullOrEmpty(key))
            return (1, null);
        List<Entry> list;
        lock (Gate)
            list = Entries().Where(e => e.Key == key && e.Predicted > 1).ToList();
        if (list.Count == 0)
            return (1, null);
        var predicted = list.Sum(e => e.Predicted);
        // 음수는 그 사이 다른 일(팔기 · 날 바뀜 · 일시 효과 끝)이 섞인 것이라 0으로 본다.
        var actual = list.Sum(e => Math.Max(0, e.Actual));
        var w = list.Count / (list.Count + 2.0);
        var factor = Math.Clamp(1 + w * (actual / predicted - 1), 0.2, 1.5);
        var text = $"실제 기록 {list.Count}번: 예측 평균 +{predicted / list.Count:0} → 실제 {(actual >= 0 ? "+" : "−")}{Math.Abs(actual) / list.Count:0} (×{factor:0.00})";
        return (factor, text);
    }
}
