using BazaarAdvisor.Main.Models;

namespace BazaarAdvisor.Main.Services;

/// <summary>
/// 골드가 모자란 좋은 물건을 보관함 물건을 팔아서 사기. 12-23 기록: 5점 넘는 물건을 골드가 모자라 지나친 것이 하루 11번
/// (역병 글레이브 67점을 5골드, 37점을 17골드 모자라) — 그때마다 보관함에는 안 쓰는 물건이 5~9개 있었다.
/// </summary>
public sealed partial class RecommendationEngine
{
    /// <summary>한 번에 팔 수 있는 많아야 몇 개.</summary>
    private const int MaxFundSales = 4;

    /// <summary>파는 값을 빼고도 이만큼은 남아야 한다(점수).</summary>
    private const double MinFundGain = 3;

    /// <summary>
    /// 가기로 한 빌드(가능성 60% 이상)의 핵심 아이템은 이만큼만 남아도 판다. 34판 5일차: 물약 76% 인데 재활용 쓰레기통(2.3점)을
    /// 3골드 모자라 지나치고, 5초 뒤 용의 숨결(4골드)을 0.3점짜리 자리로 버렸다(사용자 "왜 물약 쓰레기통을 안 집냐").
    /// </summary>
    private const double MinFundGainCore = 1;

    /// <summary>모자란 골드를 채울 것들: 보관 가치 합이 가장 낮은 묶음(같으면 적게 파는 쪽). 못 채우면 null.</summary>
    /// <param name="stash">팔아도 되는 것: id, 파는 값(골드), 보관 가치(점수). 지킬 것은 무한대.</param>
    public static (IReadOnlyList<string> Sell, double Cost)? FundingPlan(int shortfall, IEnumerable<(string Id, int Gold, double Keep)> stash)
    {
        if (shortfall <= 0)
            return null;
        var items = stash.Where(x => x.Gold > 0 && !double.IsInfinity(x.Keep)).Take(16).ToList();
        (List<string> Sell, double Cost)? best = null;
        for (var mask = 1; mask < 1 << items.Count; mask++)
        {
            if (System.Numerics.BitOperations.PopCount((uint)mask) > MaxFundSales)
                continue;
            var picked = items.Where((_, i) => (mask >> i & 1) == 1).ToList();
            if (picked.Sum(x => x.Gold) < shortfall)
                continue;
            var cost = picked.Sum(x => Math.Max(0, x.Keep));
            if (best is not { } b || cost < b.Cost - 1e-9 || (Math.Abs(cost - b.Cost) < 1e-9 && picked.Count < b.Sell.Count))
                best = (picked.Select(x => x.Id).ToList(), cost);
        }
        return best is { } done ? (done.Sell, done.Cost) : null;
    }

    /// <summary>팔아서라도 살 만한 것이 지금 살 수 있는 가장 좋은 것보다 나으면 1순위로 올린다.</summary>
    internal static void FundBestBuy(GameSnapshot snapshot, List<OptionAdvice> options, IReadOnlyList<OwnedAdvice> owned, Func<string, string> cardName, Func<CardInfo, bool>? planCore = null)
    {
        if (snapshot.SelectionIsFree || snapshot.InCombat)
            return;
        var now = options.Where(o => o.Affordable).Select(o => o.Score).DefaultIfEmpty(0).Max();
        (OptionAdvice Option, IReadOnlyList<string> Sell, double Net)? best = null;
        foreach (var o in options.Where(o => !o.Affordable && (o.Card.IsItem || o.Card.IsSkill) && o.Card.BuyPrice is > 0 && o.Score >= MinFundGainCore))
        {
            var floor = o.Card.IsItem && planCore?.Invoke(o.Card) == true ? MinFundGainCore : MinFundGain;
            var stash = owned.Where(x => x.InStash && x.Card.IsItem && !string.IsNullOrEmpty(x.Card.Id) && !o.Partners.Contains(x.Card.Id!)
                    && (x.Card.TemplateId is null || x.Card.TemplateId != o.Card.TemplateId)) // 합칠 짝은 팔지 않는다.
                .Select(x => (x.Card.Id!, x.Card.SellPrice ?? 0, x.KeepWorth));
            if (FundingPlan(o.Card.BuyPrice!.Value - snapshot.Gold, stash) is not { } plan)
                continue;
            var net = o.Score - plan.Cost;
            if (net >= floor && net > now && (best is not { } b || net > b.Net))
                best = (o, plan.Sell, net);
        }
        if (best is not { } pick)
            return;
        var names = pick.Sell.Select(id => cardName(owned.First(x => x.Card.Id == id).Card.DisplayName));
        pick.Option.Affordable = true;
        pick.Option.SellToBuy = pick.Sell;
        pick.Option.Score = Math.Round(pick.Net, 1);
        pick.Option.Reasons = new[] { Lang.F($"보관함의 {string.Join(", ", names)} 팔아서 사기 — 모자란 {pick.Option.Card.BuyPrice - snapshot.Gold}G") }
            .Concat(pick.Option.Reasons.Where(r => !r.StartsWith(Lang.T("골드 부족"), StringComparison.Ordinal))).ToList();
        Rerank(options);
    }
}
