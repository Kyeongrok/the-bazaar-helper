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

    /// <summary>보드에서 빠질 아이템을 둘 자리가 없을 때, 보관함 것을 파는 대신(stashCost, 없으면 못 냄) 빠질 아이템 자체를 팔지.</summary>
    public static bool SellLeaving(double? leaveCost, double? stashCost, double budget) =>
        leaveCost is { } cost && cost <= budget && (stashCost is not { } other || cost < other);

    /// <summary>골드를 채우려고 팔 것(selling)에 더해, 자리까지 나게 더 팔 것을 붙인 목록. 못 내면 null.</summary>
    public static List<string>? WithRoom(IReadOnlyList<string?> sockets, Func<int, bool> open, int size, IReadOnlyCollection<string> selling,
        IReadOnlyDictionary<string, double> cost, double budget)
    {
        var after = sockets.Select(id => id is not null && selling.Contains(id) ? null : id).ToList();
        return Cheapest(after, open, size, cost, budget) is { } more ? selling.Concat(more.Sell).ToList() : null;
    }

    /// <summary>WithRoom 과 같되 떨어진 칸도 센다(팔고 나서 왼쪽으로 몰아야 자리가 난다). 못 내면 null.</summary>
    public static List<string>? WithLooseRoom(IReadOnlyList<string?> sockets, Func<int, bool> open, int size, IReadOnlyCollection<string> selling,
        IReadOnlyDictionary<string, double> cost, double budget)
    {
        var after = sockets.Select(id => id is not null && selling.Contains(id) ? null : id).ToList();
        return CheapestLoose(after, open, size, cost, budget) is { } more ? selling.Concat(more.Sell).ToList() : null;
    }

    /// <summary>떨어진 칸이라도 팔고 나서 왼쪽으로 몰면 size 칸이 나는, 값이 가장 낮은 묶음(열린 칸이 이어진 보드용). 없으면 null.</summary>
    public static (List<string> Sell, double Cost)? CheapestLoose(IReadOnlyList<string?> sockets, Func<int, bool> open, int size,
        IReadOnlyDictionary<string, double> cost, double budget, int maxSales = MaxSales)
    {
        var cells = Enumerable.Range(0, sockets.Count).Where(open).ToList();
        var free = cells.Count(k => sockets[k] is null);
        var items = cells.Where(k => sockets[k] is { } id && cost.ContainsKey(id)).GroupBy(k => sockets[k]!)
            .Select(g => (Id: g.Key, Width: g.Count(), Cost: Math.Max(0, cost[g.Key]))).ToList();
        (List<string> Sell, double Cost)? best = null;
        void Try(int from, List<string> sell, int width, double total)
        {
            if (total > budget && total > 0)
                return;
            if (free + width >= size)
            {
                if (best is not { } b || total < b.Cost - 1e-9 || (Math.Abs(total - b.Cost) < 1e-9 && sell.Count < b.Sell.Count))
                    best = (sell.ToList(), total);
                return;
            }
            if (sell.Count >= maxSales)
                return;
            for (var i = from; i < items.Count; i++)
                Try(i + 1, sell.Append(items[i].Id).ToList(), width + items[i].Width, total + items[i].Cost);
        }
        Try(0, new List<string>(), 0, 0);
        return best;
    }

    /// <summary>몰아서 자리를 낼 때 보관함 쪽을 쓸지: 값이 같거나 덜 들면 보관함(보드 자리는 건드리지 않는 편이 낫다).</summary>
    public static bool PreferStash((List<string> Sell, double Cost)? stash, (List<string> Sell, double Cost)? board) =>
        stash is { } s && (board is not { } b || s.Cost <= b.Cost + 1e-9);

    /// <summary>빈칸을 오른쪽에 모으려고 왼쪽 빈칸으로 당길 다음 아이템과 그 자리. 이미 몰려 있으면 null.</summary>
    public static (string Id, int To)? NextShift(IReadOnlyList<string?> sockets, Func<int, bool> open)
    {
        for (var gap = 0; gap < sockets.Count; gap++)
        {
            if (!open(gap) || sockets[gap] is not null)
                continue;
            for (var k = gap + 1; k < sockets.Count && open(k); k++)
                if (sockets[k] is { } id)
                    return (id, gap);
            return null;
        }
        return null;
    }
}
