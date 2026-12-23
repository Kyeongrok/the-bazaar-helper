using System;
using System.Collections.Generic;
using System.Linq;

namespace BazaarAdvisor.Plugin;

/// <summary>
/// 받을 아이템의 자리를 내려고 무엇을 팔지. 한 칸짜리로 꽉 찬 보관함에서 한 개만 팔아 보고 포기하면
/// 두 칸 · 세 칸짜리는 골드가 있어도 못 산다 → 이어진 칸을 비우는 데 드는 값(보관 가치 합)이 가장 낮은 자리를 고른다.
/// </summary>
public static class RoomPlan
{
    /// <summary>한 번에 팔 수 있는 많아야 몇 개(가장 큰 아이템이 세 칸).</summary>
    public const int MaxSales = 3;

    /// <summary>gone 을 치우면 size 칸이 이어져 비는지.</summary>
    public static bool Fits(IReadOnlyList<string?> sockets, Func<int, bool> open, int size, ICollection<string> gone) =>
        Enumerable.Range(0, Math.Max(0, sockets.Count - size + 1)).Any(left =>
            Enumerable.Range(left, size).All(k => open(k) && (sockets[k] is not { } id || gone.Contains(id))));

    /// <param name="sockets">칸마다 놓인 아이템 id(빈칸은 null). 여러 칸짜리는 같은 id 가 이어진다.</param>
    /// <param name="open">그 칸이 열려 있는지.</param>
    /// <param name="cost">팔아도 되는 아이템과 그 값. 여기 없는 것은 팔지 않는다.</param>
    /// <returns>팔 것들과 값의 합. 예산 안에서 자리를 못 내면 null, 이미 자리가 있으면 빈 목록.</returns>
    public static (List<string> Sell, double Cost)? Cheapest(IReadOnlyList<string?> sockets, Func<int, bool> open, int size,
        IReadOnlyDictionary<string, double> cost, double budget, int maxSales = MaxSales)
    {
        (List<string> Sell, double Cost)? best = null;
        for (var left = 0; left + size <= sockets.Count; left++)
        {
            var range = Enumerable.Range(left, size).ToList();
            if (!range.All(open))
                continue;
            var sell = range.Select(k => sockets[k]).Where(id => id is not null).Select(id => id!).Distinct().ToList();
            if (sell.Count > maxSales || !sell.All(cost.ContainsKey))
                continue;
            var total = sell.Sum(id => Math.Max(0, cost[id]));
            if (total > budget && total > 0)
                continue;
            if (best is not { } b || total < b.Cost - 1e-9 || (Math.Abs(total - b.Cost) < 1e-9 && sell.Count < b.Sell.Count))
                best = (sell, total);
        }
        return best;
    }
}
