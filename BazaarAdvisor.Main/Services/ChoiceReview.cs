using System.Text.Json;

namespace BazaarAdvisor.Main.Services;

/// <summary>
/// 추천 점수와 실제로 고른 것을 견준다(사용자 "니가 준 점수랑 내 선택이랑 비교도 되나"). offers.jsonl 만 읽는다.
/// 점수가 옳다는 뜻은 아니다: 어디서 크게 갈렸는지 보여 줄 뿐이다.
/// </summary>
public static class ChoiceReview
{
    public enum Kind { Agree, Other, LowBought, HighSkipped }

    /// <param name="By">manual(직접) · key(추천 1번 키) · auto(자동 진행) · unknown(기록하기 전).</param>
    /// <param name="Picked">고른 것(높은 점수를 안 산 화면이면 null).</param>
    /// <param name="Best">점수로는 그것보다 나았던 것(없으면 null).</param>
    /// <param name="Gap">점수 차이(클수록 크게 갈렸다).</param>
    public sealed record Choice(DateTime Time, int Day, int Hour, string? Where, string By, Kind Kind, OfferedCard? Picked, OfferedCard? Best, double Gap);

    public sealed record Run(string Id, DateTime Start, string? Hero, int LastDay, int Wins, int Losses, bool Ended, IReadOnlyList<Choice> Choices);

    /// <summary>이만큼(점)도 차이 나지 않으면 같은 선택으로 본다(점수는 소수 한 자리까지 적힌다).</summary>
    private const double Same = 0.05;

    /// <summary>안 산 카드가 이만큼은 돼야 "높은데 안 삼"으로 센다(작은 점수는 아껴도 그만).</summary>
    private const double WorthBuying = 2;

    /// <summary>기록 파일에서 최근 런들(새 것부터).</summary>
    public static IReadOnlyList<Run> Load(string offersPath, IReadOnlyList<BattleRecord> battles, int count = 15) =>
        Of(Read(offersPath, count), battles).Take(count).ToList();

    /// <summary>최근 런 count 개를 담을 만큼 뒤쪽 줄만 읽는다(맨 앞 런은 잘려 있을 수 있다).</summary>
    public static IReadOnlyList<OfferRecord> Read(string offersPath, int count)
    {
        var all = new List<OfferRecord>();
        if (File.Exists(offersPath))
        {
            using var file = new FileStream(offersPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(file);
            var recent = new Queue<string>();
            while (reader.ReadLine() is { } line)
            {
                recent.Enqueue(line);
                // 한 런은 많아야 250줄쯤: 오래된 줄은 풀지 않고 버린다.
                if (recent.Count > count * 250)
                    recent.Dequeue();
            }
            foreach (var line in recent)
            {
                try
                {
                    if (line.Length > 0 && JsonSerializer.Deserialize<OfferRecord>(line) is { } o)
                        all.Add(o);
                }
                catch (JsonException)
                {
                    // 앱이 꺼지며 잘린 줄은 건너뛴다.
                }
            }
        }
        return all;
    }

    public static IReadOnlyList<Run> Of(IEnumerable<OfferRecord> offers, IReadOnlyList<BattleRecord> battles)
    {
        var runs = offers.GroupBy(o => o.Run).Select(g => g.OrderBy(o => o.Time).ToList()).OrderByDescending(g => g[0].Time).ToList();
        var result = new List<Run>();
        for (var i = 0; i < runs.Count; i++)
        {
            var g = runs[i];
            var last = g[^1];
            var until = i == 0 ? DateTime.MaxValue : runs[i - 1][0].Time;
            // 마지막 전투의 승패는 그 뒤 선택지가 없으면 여기 안 남는다: 전투 기록에서 마저 센다.
            var after = battles.Where(b => b.Kind == "pvp" && b.Time > last.Time && b.Time < until).ToList();
            var choices = g.Where(o => !o.Resumed).SelectMany(Compare).ToList();
            result.Add(new Run(g[0].Run, g[0].Time, last.Hero, last.Day, last.Wins + after.Count(b => b.Win), last.Losses + after.Count(b => !b.Win),
                last.End == "runEnd" || i > 0, choices));
        }
        return result;
    }

    /// <summary>화면 하나에서 갈린 것들. 점수가 안 붙은 카드(계산 전에 고름)는 견주지 않는다.</summary>
    public static IEnumerable<Choice> Compare(OfferRecord o)
    {
        Choice Make(string by, Kind kind, OfferedCard? picked, OfferedCard? best, double gap) =>
            new(o.Time, o.Day, o.Hour, o.Encounter, by, kind, picked, best, gap);
        var scored = o.Cards.Where(c => c.Score is not null).ToList();
        var picked = o.Cards.Where(c => c.Picked is not null).OrderBy(c => c.Picked).ToList();
        var shop = !o.Free && o.State != "Loot" && o.Cards.Any(c => c.Price is > 0);
        if (!shop)
        {
            // 하나를 고르는 화면(상인 · 이벤트 · 전투 · 보상). 고를 것이 하나뿐이면 견줄 게 없다.
            if (o.Cards.Count < 2 || scored.Count != o.Cards.Count || picked.Count != 1)
                yield break;
            var best = scored.MaxBy(c => c.Score)!;
            var gap = best.Score!.Value - picked[0].Score!.Value;
            yield return gap <= Same ? Make(By(picked[0]), Kind.Agree, picked[0], null, 0) : Make(By(picked[0]), Kind.Other, picked[0], best, gap);
            yield break;
        }
        // 상점: 산 것마다, 그리고 살 수 있었는데 안 산 것 중 가장 높은 하나.
        var left = o.Gold - picked.Sum(c => c.Price ?? 0);
        var skipped = scored.Where(c => c.Picked is null && c.Score >= WorthBuying).OrderByDescending(c => c.Score).ToList();
        OfferedCard? told = null;
        foreach (var p in picked.Where(c => c.Score is not null).OrderBy(c => c.Score))
        {
            // 이것 대신 살 수 있던 더 좋은 것(둘 다 살 골드는 없던 때).
            var instead = told is null ? skipped.FirstOrDefault(c => c.Price > left && c.Price <= left + (p.Price ?? 0) && c.Score > p.Score + Same) : null;
            if (instead is not null)
            {
                told = instead;
                yield return Make(By(p), Kind.Other, p, instead, instead.Score!.Value - p.Score!.Value);
            }
            else if (p.Score < 0)
                yield return Make(By(p), Kind.LowBought, p, null, -p.Score.Value);
            else
                yield return Make(By(p), Kind.Agree, p, null, 0);
        }
        // 받을 자리가 있었는지는 기록에 없어 골드만 본다.
        if (skipped.FirstOrDefault(c => c != told && c.Price <= left) is { } missed)
            yield return Make(picked.Count > 0 ? By(picked[^1]) : o.Auto switch { true => "auto", false => "manual", _ => "unknown" },
                Kind.HighSkipped, null, missed, missed.Score!.Value);
    }

    private static string By(OfferedCard c) => c.PickedBy ?? "unknown";
}
