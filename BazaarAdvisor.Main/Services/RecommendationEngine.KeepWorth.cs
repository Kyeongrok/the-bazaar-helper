using BazaarAdvisor.Main.Models;

namespace BazaarAdvisor.Main.Services;

/// <summary>
/// 보관함에 무엇을 남길지(사용자 "언젠가 쓸 물건으로 평가 하는 기준도 마련 해야겠네" · "인벤토리에 아이템을 뭘 남길지 결정하는 것도 매우 중요").
/// 보관 가치 = 목표 빌드 재료 가산점 + 변화시켜 얻는 몫 + 다시 쓰일 확률 × 쓰일 때의 몫. 팔아 받는 골드(+ 좁을 때 칸 값)보다 낮으면 판다.
/// 예전엔 가능성 20% 빌드에 조금이라도 쓰이면 무조건 남겨, 보관함이 꽉 차도 팔 것이 하나도 없었다.
/// </summary>
public sealed partial class RecommendationEngine
{
    /// <summary>
    /// 보드에서 빠진 지 며칠 된 아이템이 앞으로 다시 전투 보드에 오를 확률.
    /// 지난 29판(6일차 이상)에서 빠진 454개: 다시 쓰인 138개 가운데 93%가 이틀 안이었다.
    /// 다만 그 셈(30 · 19 · 8 · 3%)은 이미 판 것까지 "안 돌아옴"으로 세어 낮다. 보관함 기록이 있는 첫 판(12-23)은 40 · 31 · 25 · 14%(42 · 32 · 20 · 14개)라
    /// 둘의 가운데를 쓴다. 보관함 기록(offers.jsonl 의 stash)이 여러 판 쌓이면 다시 맞춘다.
    /// </summary>
    internal static double ReturnChance(int idleDays) => idleDays switch { <= 0 => 0.35, 1 => 0.25, 2 => 0.16, _ => 0.08 };

    /// <summary>보관함에 빈칸이 이보다 적으면 차지하는 칸에도 값을 매긴다(어림).</summary>
    private const int CrowdedSlots = 2;
    private const int StashSlots = 10;
    private const double CrowdedPointsPerSlot = 0.5;

    private static readonly object s_usedLock = new();
    private static readonly Dictionary<string, int> s_lastUsed = new();
    private static int s_lastUsedDay;

    /// <summary>아이템마다 마지막으로 보드에 있던 날(처음 보관함에서 보이면 그날). 앱을 다시 켜면 오늘부터 센다.</summary>
    private static Dictionary<string, int> TrackUse(GameSnapshot snapshot)
    {
        lock (s_usedLock)
        {
            if (snapshot.Day < s_lastUsedDay)
                s_lastUsed.Clear();
            s_lastUsedDay = snapshot.Day;
            foreach (var c in snapshot.Board.Where(c => c.IsItem && c.Id is not null))
                s_lastUsed[c.Id!] = snapshot.Day;
            foreach (var c in snapshot.Stash.Where(c => c.IsItem && c.Id is not null))
                s_lastUsed.TryAdd(c.Id!, snapshot.Day);
            return new Dictionary<string, int>(s_lastUsed);
        }
    }

    /// <summary>보관 가치(점수). boardGain 은 지금 보드에 넣었을 때의 전투력 변화.</summary>
    internal static double KeepPoints(double pull, double transform, double boardGain, double boardPower, int idleDays)
    {
        // 지금 보드의 것과 비슷할수록(차이가 보드 힘의 10% 안) 다시 쓰일 만하다. 쓰이면 보드 힘의 5% 몫으로 본다(어림).
        var close = boardPower <= 0 ? 0 : Math.Clamp(1 + boardGain / (0.1 * boardPower), 0, 1);
        return pull + Math.Max(0, transform) / PowerPerPoint + Math.Max(0, boardGain) / PowerPerPoint
               + ReturnChance(idleDays) * close * 0.05 * boardPower / PowerPerPoint;
    }

    /// <summary>새 1순위에 밀려 보드에서 빠질 아이템을 파는 값(점수): 보관함으로 가면 방금까지 쓰던 것의 보관 가치만큼.</summary>
    public static double DisplacedCost(double boardPower) => KeepPoints(0, 0, 0, boardPower, 0);

    /// <summary>목표 빌드의 핵심 역할인지(OwnedAdvice.RoleInTarget).</summary>
    public static bool IsCoreRole(string? role) => role is not null && role == RoleLabel(Role.Core);

    /// <summary>보관함 아이템마다 남길 값과 팔 값을 견줘 "팔아도 되는 것"과 비우는 순서를 다시 정한다.</summary>
    private void JudgeStash(GameSnapshot snapshot, List<OwnedAdvice> owned, PlacementPlan placement, Func<CardInfo, double?> gainOf, ISet<object> questKeep)
    {
        var used = TrackUse(snapshot);
        if (_simulator is null || snapshot.InCombat)
            return;
        var board = snapshot.Board.Where(c => c.IsItem).OrderBy(c => c.Socket ?? 99).ToList();
        var stash = owned.Where(o => o.InStash && o.Card.IsItem).ToList();
        if (board.Count == 0 || stash.Count == 0)
            return;
        var baseline = _simulator.Run(board, snapshot.Skills);
        var valuer = new EventValuer(_simulator, snapshot, board, snapshot.Skills, baseline);
        var planned = placement.Board.Select(p => p.Card).ToHashSet(ReferenceEqualityComparer.Instance);
        var crowded = StashSlots - stash.Sum(o => Width(o.Card.Size)) < CrowdedSlots;
        var spare = new List<(OwnedAdvice Item, double Keep, int Width)>();
        var guarded = board.Select(c => c.DisplayName).ToHashSet();
        foreach (var o in stash.OrderByDescending(o => Array.IndexOf(CardEntry.TierOrder, o.Card.Tier ?? "Bronze")))
        {
            // 추천 배치에 들어갈 것 · 퀘스트 중 · 원정 입장권은 견주지 않는다.
            // 촉매는 그냥 팔면 보드 맨 왼쪽 아이템이 바뀌어 버린다: 대상을 정해 파는 추천(SellTransformPlans)으로만 판다.
            if (planned.Contains(o.Card) || questKeep.Contains(o.Card) || ChangesBoardWhenSold(_simulator.Database.FindById(o.Card.TemplateId)))
            {
                o.SellCandidate = false;
                o.KeepMargin = double.PositiveInfinity;
                continue;
            }
            var idle = o.Card.Id is { } id && used.TryGetValue(id, out var last) ? Math.Max(0, snapshot.Day - last) : 0;
            var pull = _targetPull?.Invoke(o.Card).Item1 ?? 0;
            var transform = Math.Max(valuer.TransformWorth(o.Card), Math.Max(valuer.DailySkillWorth(o.Card), valuer.GiverWorth(o.Card, owned: true)));
            var gain = gainOf(o.Card) ?? 0;
            var keep = KeepPoints(pull, transform, gain, baseline.Power, idle);
            var sell = valuer.SellWorth(o.Card) / PowerPerPoint;
            var room = crowded ? CrowdedPointsPerSlot * Width(o.Card.Size) : 0;
            o.KeepMargin = keep - sell;
            o.KeepWorth = keep;
            // 목표 빌드의 핵심 · 보조는 초반(가산점이 아직 0)에도 남긴다.
            var core = o.RoleInTarget is not null && o.RoleInTarget != RoleLabel(Role.Filler);
            // 핵심은 자리를 내려고도 팔지 않는다: 초반엔 가산점이 작아 새 아이템 점수에 밀려, 5일차에 핵심(쇼 글로브)을 팔고 무지개 지팡이를 받았다(12-23).
            // 같은 핵심이 또 있으면 한 장만 지킨다.
            if (o.RoleInTarget == RoleLabel(Role.Core) && guarded.Add(o.Card.DisplayName))
                o.KeepMargin = o.KeepWorth = double.PositiveInfinity;
            o.SellCandidate = !core && gain <= 0 && keep < sell + room;
            if (!core && gain <= 0 && pull < 0.5 && transform < 50 && !double.IsInfinity(o.KeepWorth))
                spare.Add((o, keep, Width(o.Card.Size)));
            var why = new List<string>();
            if (pull > 0.05)
                why.Add($"빌드 재료 {pull:0.0}");
            if (transform > 0.5)
                why.Add($"변화 {transform / PowerPerPoint:0.0}");
            why.Add(idle == 0 ? $"다시 쓸 확률 {ReturnChance(0):P0}" : $"{idle}일째 안 씀 → 다시 쓸 확률 {ReturnChance(idle):P0}");
            if (Math.Abs(gain) >= 0.5)
                why.Add($"보드에 넣으면 {(gain >= 0 ? "+" : "−")}{Math.Abs(gain):0}");
            o.SellReason = $"보관 가치 {keep:0.0} · 팔면 {sell:0.0}{(room > 0 ? $" + 칸 {room:0.0}" : "")} ({string.Join(" · ", why)})";
        }
        // 촉매로 바뀐 것 · 밀려난 것이 쌓여 5일차부터 장면의 85~100%가 8칸 넘게 차 있었다(12-24, 밀려난 55개 중 34개는 다시 안 씀. 평균 2.7일 보관).
        // (사용자 "촉매를 팔고나서 나오는 템들을 안팔던데 그러면 인벤토리가 꽉차잖아"). 빌드 재료 · 바꿀 것 · 매일 주는 것은 두고, 덜 아까운 것부터 빈칸 둘(정말 쓸 데 없으면 셋)을 낸다.
        var free = StashSlots - stash.Where(o => !o.SellCandidate).Sum(o => Width(o.Card.Size));
        foreach (var i in ToClear(spare.Select(x => (x.Item.SellCandidate ? double.NaN : x.Keep, x.Width)).ToList(), free, ClearLimit(baseline.Power)))
        {
            spare[i].Item.SellCandidate = true;
            spare[i].Item.SellReason = "보관함 빈칸 내기 · " + spare[i].Item.SellReason;
        }
    }

    /// <summary>팔면 다른 아이템이 바뀌는 것(촉매 · 메아리 수정).</summary>
    internal static bool ChangesBoardWhenSold(CardEntry? entry) =>
        entry?.Abilities is { ValueKind: System.Text.Json.JsonValueKind.Object } abilities && abilities.EnumerateObject().Any(a =>
            a.Value.ValueKind == System.Text.Json.JsonValueKind.Object && a.Value.TryGetProperty("Trigger", out var t) && t.GetRawText().Contains("TTriggerOnCardSold") &&
            a.Value.TryGetProperty("Action", out var act) && act.GetRawText().Contains("Transform"));

    /// <summary>
    /// 늘 비워 둘 칸. 셋째 칸은 정말 쓸 데 없는 것(보관 가치 0.3점 아래)이 있을 때만
    /// (사용자 "인벤토리는 별일 없으면 2칸 남겨 3칸은 진짜 팔게 있으면 3칸까지 남기고").
    /// </summary>
    private const int WantFree = 2, MaxFree = 3;
    private const double RealJunk = 0.3;

    /// <summary>빈칸을 내려고 팔아도 되는 보관 가치의 위 끝: 1점, 또는 하루 안 쓴 것의 값. 오늘 막 밀려난 센 것은 남는다.</summary>
    internal static double ClearLimit(double boardPower) => Math.Max(1, ReturnChance(1) * 0.05 * boardPower / PowerPerPoint + 0.01);

    /// <summary>빈칸이 모자라면 칸마다 덜 아까운 것부터 고른다(NaN 은 이미 팔 것).</summary>
    internal static List<int> ToClear(IReadOnlyList<(double Keep, int Width)> items, int free, double limit)
    {
        var picked = new List<int>();
        foreach (var i in Enumerable.Range(0, items.Count).Where(i => items[i].Keep <= limit).OrderBy(i => items[i].Keep / items[i].Width))
        {
            if (free >= MaxFree || free >= WantFree && !(items[i].Keep < RealJunk))
                break;
            picked.Add(i);
            free += items[i].Width;
        }
        return picked;
    }
}
