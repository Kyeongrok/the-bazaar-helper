namespace BazaarAdvisor.Main.Services;

/// <summary>상점에서 사는 셈: 보이는 것 중 남은 골드로 살 수 있는 것을 좋은 것부터 산다. 지금 상점과 리롤 뒤 묶음을 같은 방식으로 세려고 따로 둔다.</summary>
internal static class ShopMath
{
    /// <summary>보드 칸을 나눠 쓰는 몫: 둘째 0.6, 셋째 0.35 만 친다.</summary>
    private static readonly double[] Share = { 1.0, 0.6, 0.35 };

    /// <summary>
    /// 살 것들의 값. 빈칸에 들어가면 다 치고, 꽉 찼으면 칸을 나눠 쓰는 몫만 친다.
    /// Missed = 가장 좋은 것(값 &gt; 0)이 있는데 골드가 모자라 못 산다.
    /// </summary>
    public static (double Value, int Count, bool Missed) Buy(IEnumerable<(double Value, int Price, int Width)> shown, int money, int buys, int freeSlots)
    {
        double sum = 0;
        int crowded = 0, count = 0;
        bool first = true, missed = false;
        foreach (var (value, price, width) in shown.Where(x => x.Value > 0).OrderByDescending(x => x.Value))
        {
            if (first)
            {
                first = false;
                missed = price > money;
            }
            if (count >= buys)
                break;
            if (price > money)
                continue;
            money -= price;
            count++;
            if (width <= freeSlots)
            {
                freeSlots -= width;
                sum += value;
            }
            else
                sum += value * Share[Math.Min(Share.Length - 1, crowded++)];
        }
        return (sum, count, missed);
    }

    /// <summary>
    /// 상점에 들어가(또는 리롤해) 묶음을 볼 때의 기대값. 리롤하면 앞 묶음은 사라지므로, 지금 묶음의 값이 "한 번 더 돌릴 때의 기대값 − 리롤 값"보다
    /// 낮을 때만 돌린다. 예전엔 다 본 뒤 가장 나은 묶음을 고르는 셈이라 리롤이 좋게 나왔다.
    /// </summary>
    /// <param name="batch">골드 → 묶음 하나를 뽑아 산 값.</param>
    /// <param name="rerollValue">리롤 한 번에 쓰는 골드의 전투력.</param>
    public static double Expected(Func<int, double> batch, int? money, int rerolls, int rerollCost, double rerollValue, int samples)
    {
        var again = double.NegativeInfinity;
        if (rerolls > 0 && (money is null || money >= rerollCost))
            again = Expected(batch, money - rerollCost, rerolls - 1, rerollCost, rerollValue, samples) - rerollValue;
        double sum = 0;
        for (var s = 0; s < samples; s++)
            sum += Math.Max(batch(money ?? int.MaxValue), again);
        return sum / samples;
    }
}
