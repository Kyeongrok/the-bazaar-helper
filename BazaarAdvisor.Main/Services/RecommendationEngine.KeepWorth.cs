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

    /// <summary>판이 대개 끝나는 날(어림).</summary>
    private const int LastDay = 12;

    /// <summary>
    /// 앞으로 맞을 아침 수(매일 받는 것이 몇 번 더 오나): 12일차까지 남은 날과, 10승이나 5패까지 남은 대인전(이길 확률 약 65%로 어림) 중 큰 쪽.
    /// 12일차까지만 세어 54판 10일차 7승 2패에 비밀의 책이 이틀 치 값(1.9점)뿐이라 팔렸다(사용자 "공간 많은데 스킬주는 책은 왜파냐").
    /// </summary>
    internal static double MorningsLeft(int day, int wins, int losses) =>
        Math.Clamp(Math.Max(LastDay - day, Math.Min((10 - wins) / 0.65, (5 - losses) / 0.45) - 1), 0, 8);

    /// <summary>보관 가치(점수). boardGain 은 지금 보드에 넣었을 때의 전투력 변화.</summary>
    internal static double KeepPoints(double pull, double transform, double boardGain, double boardPower, int idleDays)
    {
        // 지금 보드의 것과 비슷할수록(차이가 보드 힘의 10% 안) 다시 쓰일 만하다. 쓰이면 보드 힘의 5% 몫으로 본다(어림).
        var close = boardPower <= 0 ? 0 : Math.Clamp(1 + boardGain / (0.1 * boardPower), 0, 1);
        return pull + Math.Max(0, transform) / PowerPerPoint + Math.Max(0, boardGain) / PowerPerPoint
               + ReturnChance(idleDays) * close * 0.05 * boardPower / PowerPerPoint;
    }

    /// <summary>
    /// 사서 받는 촉매 · 납의 값: 매일 받는 몫이 되파는 값 이하면 사자마자 "팔 것"이 되어 그 몫은 못 받는다. 살 때 한 번 받는 몫은 그대로.
    /// (26판 9일차: 막자사발을 32골드에 사서 8초 뒤 16골드에 팔았다.)
    /// </summary>
    internal static double PaidGifts(double gifts, double daily, double resale) => daily <= resale ? Math.Max(0, gifts - daily) : gifts;

    /// <summary>새 1순위에 밀려 보드에서 빠질 아이템을 파는 값(점수): 보관함으로 가면 방금까지 쓰던 것의 보관 가치만큼.</summary>
    public static double DisplacedCost(double boardPower) => KeepPoints(0, 0, 0, boardPower, 0);

    /// <summary>
    /// 1순위 때문에 밀려나는 보드 아이템을 팔아서까지 받을 만한지: 전투력이 보드의 5% 넘게 오를 때만.
    /// 42판 9일차에 전투력 +151(약 1%)인 저격 소총을 받으려고 네온사인을 팔아 이길 확률이 67% → 45%가 됐다. 판 것은 되돌릴 수 없다.
    /// </summary>
    public static bool WorthDisplacing(double? powerGain, double boardPower) => powerGain is { } gain && gain > 0 && gain >= 0.05 * boardPower;

    /// <summary>
    /// 자리를 내려고 팔 때의 예산(점수): 받을 1순위의 점수 · 추천 배치로 세지는 전투력 · 이길 확률이 오르는 몫(1%p = 0.8점, 승급대와 같은 셈) 중 가장 큰 것.
    /// 예전엔 전투력만 봐서, 이길 확률 때문에 권한 배치는 예산이 0에 가까워 꽉 찬 보관함에서 케이크 하나 못 팔고 옛 배치로 싸웠다(42판 9~10일차).
    /// </summary>
    public static double RoomBudget(double bestScore, double placementPower, double? placementWin) =>
        Math.Max(bestScore, Math.Max(placementPower / PowerPerPoint, (placementWin ?? 0) * 80));

    /// <summary>빠지는 보드 아이템을 팔아서까지 옮길 만한 배치인지: 이길 확률 +2%p, 또는 전투력이 5% 넘게 오를 때.</summary>
    internal static bool LeaveIsWorth(double? now, double? planned, double? winGain) =>
        winGain >= 0.02 || now is { } a && planned is { } b && WorthDisplacing(b - a, a);

    /// <summary>빠지는 보드 아이템을 파는 값: 방금까지 쓰던 것의 보관 가치 + 빌드 재료 몫. 목표 빌드 핵심은 3점 이상(이길 확률 약 4%p)으로 친다.</summary>
    internal static double LeaveCost(double boardPower, double pull, bool core) =>
        Math.Max(core ? 3 : 0, KeepPoints(pull, 0, 0, boardPower, 0));

    /// <summary>1순위를 놓을 자리가 끝내 없을 때 대신 고를 것(순위순): 지금 골드로 되고 점수가 있는 것만.
    /// 예전엔 1순위 자리가 없으면 상점을 통째로 나갔다: 24판 8일차 재활용 쓰레기통(두 칸) 때문에 한 칸짜리 4.9점도 두고 나갔다.</summary>
    public static IReadOnlyList<(string Id, double Score)> FallbackPicks(IEnumerable<OptionAdvice> options) =>
        options.Where(o => o.Rank > 1 && o.Affordable && o.SellToBuy.Count == 0 && o.Score > 0 && !string.IsNullOrEmpty(o.Card.Id))
            .OrderBy(o => o.Rank).Select(o => (o.Card.Id!, o.Score)).ToList();

    /// <summary>목표 빌드의 핵심 역할인지(OwnedAdvice.RoleInTarget).</summary>
    public static bool IsCoreRole(string? role) => role is not null && role == RoleLabel(Role.Core);

    /// <summary>보관함 아이템마다 남길 값과 팔 값을 견줘 "팔아도 되는 것"과 비우는 순서를 다시 정한다.</summary>
    private void JudgeStash(GameSnapshot snapshot, List<OwnedAdvice> owned, PlacementPlan placement, Func<CardInfo, double?> gainOf, ISet<object> questKeep, IReadOnlyDictionary<object, double>? questGain = null)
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
        // 추천 배치에서 빠지는 보드 아이템: 보관함이 꽉 차 둘 데가 없으면 이것을 판다. 보관함이 "팔지 않는 핵심"으로만 차 있으면
        // 배치를 통째로 포기해, 52판 3~4일차에 12골드 주고 산 스카이테러를 보관함에 둔 채 싸웠다(이길 확률 28% 대 37%).
        if (LeaveIsWorth(placement.Current?.Power, placement.Planned?.Power, placement.WinGain))
            foreach (var o in owned.Where(o => !o.InStash && o.Card.IsItem && !planned.Contains(o.Card) && !questKeep.Contains(o.Card) &&
                                               !ChangesBoardWhenSold(_simulator.Database.FindById(o.Card.TemplateId))))
                o.LeaveCost = LeaveCost(baseline.Power, _targetPull?.Invoke(o.Card).Item1 ?? 0, IsCoreRole(o.RoleInTarget));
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
                // 퀘스트를 끝내면 조금이라도 세진다고 무조건 지켜, 53판 4일차에 웨이스톤 · 부패의 우상을 안 쓰면서도 2골드가 모자라
                // 룬 쌍궁(12.8점)을 두고 나왔다. 더 좋은 것을 살 골드가 모자랄 때만, 퀘스트 이득을 통째로 더한 값으로 견줘 판다.
                if (questGain?.TryGetValue(o.Card, out var questWorth) == true && !planned.Contains(o.Card) && o.RoleInTarget != RoleLabel(Role.Core) &&
                    !ChangesBoardWhenSold(_simulator.Database.FindById(o.Card.TemplateId)))
                    o.KeepWorth = KeepPoints(_targetPull?.Invoke(o.Card).Item1 ?? 0, 0, gainOf(o.Card) ?? 0, baseline.Power, 0) + Math.Max(0, questWorth) / PowerPerPoint;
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
            // 매일 스킬을 주는 것(비밀의 책)은 자리가 남으면 골드 몇 개와 견주지 않고 둔다. 살 것의 골드가 모자라면 KeepWorth 로 견준다.
            var gives = !crowded && valuer.DailySkillWorth(o.Card) > 0;
            o.SellCandidate = !core && !gives && gain <= 0 && keep < sell + room;
            if (!core && !gives && gain <= 0 && pull < 0.5 && transform < 50 && !double.IsInfinity(o.KeepWorth))
                spare.Add((o, keep, Width(o.Card.Size)));
            var why = new List<string>();
            if (pull > 0.05)
                why.Add(Lang.F($"빌드 재료 {pull:0.0}"));
            if (transform > 0.5)
                why.Add(Lang.F($"변화 {transform / PowerPerPoint:0.0}"));
            why.Add(idle == 0 ? Lang.F($"다시 쓸 확률 {ReturnChance(0):P0}") : Lang.F($"{idle}일째 안 씀 → 다시 쓸 확률 {ReturnChance(idle):P0}"));
            if (Math.Abs(gain) >= 0.5)
                why.Add(Lang.F($"보드에 넣으면 {(gain >= 0 ? "+" : "−")}{Math.Abs(gain):0}"));
            o.SellReason = Lang.F($"보관 가치 {keep:0.0} · 팔면 {sell:0.0}{(room > 0 ? Lang.F($" + 칸 {room:0.0}") : "")} ({string.Join(" · ", why)})");
        }
        // 촉매로 바뀐 것 · 밀려난 것이 쌓여 5일차부터 장면의 85~100%가 8칸 넘게 차 있었다(12-24, 밀려난 55개 중 34개는 다시 안 씀. 평균 2.7일 보관).
        // (사용자 "촉매를 팔고나서 나오는 템들을 안팔던데 그러면 인벤토리가 꽉차잖아"). 빌드 재료 · 바꿀 것 · 매일 주는 것은 두고, 덜 아까운 것부터 빈칸 둘(정말 쓸 데 없으면 셋)을 낸다.
        var free = StashSlots - stash.Where(o => !o.SellCandidate).Sum(o => Width(o.Card.Size));
        foreach (var i in ToClear(spare.Select(x => (x.Item.SellCandidate ? double.NaN : x.Keep, x.Width)).ToList(), free, ClearLimit(baseline.Power)))
        {
            spare[i].Item.SellCandidate = true;
            spare[i].Item.SellReason = Lang.T("보관함 빈칸 내기 · ") + spare[i].Item.SellReason;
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
