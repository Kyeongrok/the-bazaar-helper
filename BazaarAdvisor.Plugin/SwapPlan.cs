using System;
using System.Collections.Generic;
using System.Linq;

namespace BazaarAdvisor.Plugin;

/// <summary>
/// 보관함이 꽉 찼을 때 팔지 않고 보드를 맞추는 순서. 자리가 모자란 줄에 아이템을 놓으면 게임(SocketOperations.SwapItemsOnToBoard)은
/// 그 칸들에 걸친 아이템을 모두 반대쪽으로 보낸다 → 두 칸짜리 하나와 한 칸짜리 둘도 한 번에 바뀐다
/// (사용자 "1칸짜리 2개 위에 2칸짜리 1개를 맞춰서 올리면 자리가 바뀐다"). 떨어져 있으면 먼저 한쪽으로 모은다.
/// </summary>
public static class SwapPlan
{
    /// <summary>한 번 옮기기: 무엇을, 보드로(아니면 보관함으로), 놓을 가장 왼쪽 칸.</summary>
    public readonly struct Step
    {
        public Step(string id, bool toBoard, int left) => (Id, ToBoard, Left) = (id, toBoard, left);

        public string Id { get; }
        public bool ToBoard { get; }
        public int Left { get; }
    }

    private const int MaxSteps = 4;
    private const int MaxStates = 6000;

    /// <summary>추천 보드(target)의 아이템이 모두 보드에 있고 나머지는 보드에 없게 하는 가장 짧은 순서. 없으면 null, 이미 맞으면 빈 목록.</summary>
    /// <param name="board">칸마다 놓인 아이템 id(빈칸은 null). 여러 칸짜리는 같은 id 가 이어진다.</param>
    public static List<Step>? Find(IReadOnlyList<string?> board, Func<int, bool> boardOpen, IReadOnlyList<string?> stash, Func<int, bool> stashOpen,
        ICollection<string> target)
    {
        var openBoard = Enumerable.Range(0, board.Count).Select(boardOpen).ToArray();
        var openStash = Enumerable.Range(0, stash.Count).Select(stashOpen).ToArray();
        var wanted = target.Where(id => board.Contains(id) || stash.Contains(id)).ToList();
        bool Done(string?[] b) => wanted.All(b.Contains) && b.All(id => id is null || target.Contains(id));
        static string Key(string?[] b, string?[] s) => string.Join(",", b) + "|" + string.Join(",", s);

        var start = (Board: board.ToArray(), Stash: stash.ToArray(), Path: new List<Step>());
        if (Done(start.Board))
            return start.Path;
        var seen = new HashSet<string> { Key(start.Board, start.Stash) };
        var queue = new Queue<(string?[] Board, string?[] Stash, List<Step> Path)>();
        queue.Enqueue(start);
        while (queue.Count > 0 && seen.Count < MaxStates)
        {
            var (b, s, path) = queue.Dequeue();
            if (path.Count >= MaxSteps)
                continue;
            // 잘못 놓인 것만 옮긴다: 보드에서 빠질 것 · 보관함에서 올라올 것.
            var wrong = b.Where(id => id is not null && !target.Contains(id)).Select(id => (Id: id!, OnBoard: true))
                .Concat(s.Where(id => id is not null && target.Contains(id)).Select(id => (Id: id!, OnBoard: false))).Distinct().ToList();
            foreach (var across in new[] { true, false })
                foreach (var (id, onBoard) in wrong)
                    for (var left = 0; left < (across == onBoard ? s : b).Length; left++)
                    {
                        var (nb, ns) = ((string?[])b.Clone(), (string?[])s.Clone());
                        var toBoard = across != onBoard;
                        var ok = across
                            ? Cross(id, left, onBoard ? nb : ns, onBoard ? openBoard : openStash, onBoard ? ns : nb, onBoard ? openStash : openBoard)
                            : Within(id, left, onBoard ? nb : ns, onBoard ? openBoard : openStash);
                        if (!ok || !seen.Add(Key(nb, ns)))
                            continue;
                        var next = new List<Step>(path) { new(id, toBoard, left) };
                        if (Done(nb))
                            return next;
                        queue.Enqueue((nb, ns, next));
                    }
        }
        return null;
    }

    private static int Width(string?[] row, string id) => row.Count(x => x == id);

    private static int FreeRun(string?[] row, bool[] open, int size)
    {
        for (var left = 0; left + size <= row.Length; left++)
            if (Enumerable.Range(left, size).All(k => open[k] && row[k] is null))
                return left;
        return -1;
    }

    private static void Clear(string?[] row, string id)
    {
        for (var k = 0; k < row.Length; k++)
            if (row[k] == id)
                row[k] = null;
    }

    private static void Put(string?[] row, string id, int left, int size)
    {
        for (var k = left; k < left + size; k++)
            row[k] = id;
    }

    /// <summary>다른 줄로 옮긴다. 받을 줄의 빈칸이 모자라면 놓는 칸에 걸친 것들과 맞바꾼다. 게임이 안 받거나 어디로 밀릴지 모르면 false.</summary>
    public static bool Cross(string id, int left, string?[] from, bool[] openFrom, string?[] to, bool[] openTo)
    {
        var size = Width(from, id);
        if (left + size > to.Length || !Enumerable.Range(left, size).All(k => openTo[k]))
            return false;
        var covered = Enumerable.Range(left, size).Select(k => to[k]).Where(x => x is not null).Select(x => x!).Distinct().ToList();
        if (Enumerable.Range(0, to.Length).Count(k => openTo[k] && to[k] is null) >= size)
        {
            // 빈칸이 넉넉하면 맞바꾸지 않고 이웃을 민다: 딱 빈 자리에 놓는 것만 쓴다.
            if (covered.Count > 0)
                return false;
            Clear(from, id);
            Put(to, id, left, size);
            return true;
        }
        var widths = covered.Select(x => Width(to, x)).ToList();
        covered.ForEach(x => Clear(to, x));
        Clear(from, id);
        for (var i = 0; i < covered.Count; i++)
        {
            var spot = FreeRun(from, openFrom, widths[i]);
            if (spot < 0)
                return false;
            Put(from, covered[i], spot, widths[i]);
        }
        Put(to, id, left, size);
        return true;
    }

    /// <summary>같은 줄 안에서 끼워 넣기(사이 아이템이 밀린다).</summary>
    public static bool Within(string id, int left, string?[] row, bool[] open)
    {
        var size = Width(row, id);
        var at = Array.IndexOf(row, id);
        if (left == at || left + size > row.Length || !Enumerable.Range(left, size).All(k => open[k]))
            return false;
        var back = left < at;
        Clear(row, id);
        // 칸을 아이템 · 빈칸 · 잠긴 칸 마디로 바꾸고, 옮길 아이템을 끼운 뒤 그 크기만큼 가까운 빈칸 마디를 지운다.
        var nodes = new List<(string? Id, int Left, int Size, bool Locked)>();
        for (var k = 0; k < row.Length; k++)
        {
            var width = row[k] is { } x ? Width(row, x) : 1;
            nodes.Add((row[k], k, width, !open[k]));
            k += width - 1;
        }
        var aim = back ? left : left + size - 1;
        var spot = nodes.FindIndex(n => n.Left <= aim && aim < n.Left + n.Size);
        var me = back ? spot : spot + 1;
        nodes.Insert(me, (id, left, size, false));
        var remove = size;
        void RemoveLeft()
        {
            for (var i = me - 1; i >= 0 && remove > 0; i--)
                if (nodes[i].Id is null && !nodes[i].Locked)
                {
                    nodes.RemoveAt(i);
                    me--;
                    remove--;
                }
        }
        void RemoveRight()
        {
            for (var i = me + 1; i < nodes.Count && remove > 0;)
                if (nodes[i].Id is null && !nodes[i].Locked)
                {
                    nodes.RemoveAt(i);
                    remove--;
                }
                else
                    i++;
        }
        if (back) { RemoveRight(); RemoveLeft(); }
        else { RemoveLeft(); RemoveRight(); }
        if (remove > 0 || nodes.Sum(n => n.Size) != row.Length)
            return false;
        var cell = 0;
        foreach (var node in nodes)
            for (var k = 0; k < node.Size; k++, cell++)
            {
                if (node.Id is not null && !open[cell] || node.Locked && open[cell])
                    return false; // 잠긴 칸이 밀렸다.
                row[cell] = node.Id;
            }
        return true;
    }
}
