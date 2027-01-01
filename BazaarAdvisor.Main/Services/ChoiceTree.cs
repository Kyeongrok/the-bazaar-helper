namespace BazaarAdvisor.Main.Services;

/// <summary>
/// 한 런의 선택 과정을 트리로 그릴 재료(사용자 "선택 과정을 트리로 표현하는 화면", "그 트리로 어떤 선택이 더 좋았을 수 있는지 복기").
/// 화면마다 나온 것 전부가 가지, 고른 것이 다음 화면으로 이어지는 길. 안 고른 쪽의 그 뒤는 기록에 없다.
/// </summary>
public static class ChoiceTree
{
    /// <param name="Index">런 안에서 몇 번째 화면인지.</param>
    /// <param name="Offer">화면 기록(나온 것 · 점수 · 고른 것).</param>
    /// <param name="Diffs">추천 점수와 갈린 것(없으면 빈 목록).</param>
    /// <param name="Board">그때 내 보드 · 보관함(상점 화면에는 안 적힌 때가 있어 앞 화면 것을 잇는다).</param>
    public sealed record Step(int Index, OfferRecord Offer, IReadOnlyList<ChoiceReview.Choice> Diffs, IReadOnlyList<OwnedCard> Board, IReadOnlyList<OwnedCard> Stash)
    {
        /// <summary>가장 크게 갈린 점수 차이(없으면 0).</summary>
        public double Gap => Diffs.Count == 0 ? 0 : Diffs.Max(d => d.Gap);

        /// <summary>아무것도 안 고르고 지나갔다.</summary>
        public bool Passed => Offer.Cards.All(c => c.Picked is null);
    }

    /// <param name="Fight">그날의 대인전(기록이 없으면 null).</param>
    public sealed record Day(int Number, int Wins, int Losses, IReadOnlyList<Step> Steps, BattleRecord? Fight);

    public sealed record Run(ChoiceReview.Run Info, IReadOnlyList<Day> Days);

    public static IReadOnlyList<Run> Load(string offersPath, IReadOnlyList<BattleRecord> battles, int count = 15) =>
        Of(ChoiceReview.Read(offersPath, count), battles).Take(count).ToList();

    public static IReadOnlyList<Run> Of(IReadOnlyList<OfferRecord> offers, IReadOnlyList<BattleRecord> battles)
    {
        var infos = ChoiceReview.Of(offers, battles);
        var byRun = offers.GroupBy(o => o.Run).ToDictionary(g => g.Key, g => g.OrderBy(o => o.Time).ToList());
        var result = new List<Run>();
        for (var i = 0; i < infos.Count; i++)
        {
            var info = infos[i];
            var until = i == 0 ? DateTime.MaxValue : infos[i - 1].Start;
            var fights = battles.Where(b => b.Kind == "pvp" && b.Time > info.Start && b.Time < until).ToList();
            IReadOnlyList<OwnedCard> board = Array.Empty<OwnedCard>(), stash = Array.Empty<OwnedCard>();
            var steps = new List<Step>();
            // 다시 적힌 같은 화면은 뺀다. 단, 앞줄이 앱을 끄며 고르기 전에 적힌 것이면 다시 적힌 쪽에 고른 것이 있다.
            foreach (var o in WithoutRepeats(byRun[info.Id]))
            {
                if (o.Board.Count > 0)
                    (board, stash) = (o.Board, o.Stash);
                var diffs = ChoiceReview.Compare(o).Where(c => c.Kind != ChoiceReview.Kind.Agree).OrderByDescending(c => c.Gap).ToList();
                steps.Add(new Step(steps.Count, o, diffs, board, stash));
            }
            var days = steps.GroupBy(s => s.Offer.Day).OrderBy(g => g.Key)
                .Select(g => new Day(g.Key, g.First().Offer.Wins, g.First().Offer.Losses, g.ToList(), fights.LastOrDefault(b => b.Day == g.Key))).ToList();
            result.Add(new Run(info, days));
        }
        return result;
    }

    /// <summary>되짚어 볼 곳: 크게 갈린 화면부터.</summary>
    public static IReadOnlyList<Step> Worst(Run run, double atLeast, int count) =>
        run.Days.SelectMany(d => d.Steps).Where(s => s.Gap >= atLeast).OrderByDescending(s => s.Gap).Take(count).ToList();

    private static IEnumerable<OfferRecord> WithoutRepeats(List<OfferRecord> offers)
    {
        var kept = new List<OfferRecord>();
        foreach (var o in offers)
        {
            if (o.Resumed && kept.Count > 0 && Same(kept[^1], o))
            {
                if (kept[^1].Cards.All(c => c.Picked is null))
                    kept[^1] = o;
                continue;
            }
            kept.Add(o);
        }
        return kept;
    }

    private static bool Same(OfferRecord a, OfferRecord b) =>
        a.Day == b.Day && a.Hour == b.Hour && a.State == b.State && a.Cards.Select(c => c.Name).SequenceEqual(b.Cards.Select(c => c.Name));
}
