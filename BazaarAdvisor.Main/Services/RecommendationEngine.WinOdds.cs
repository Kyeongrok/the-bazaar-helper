using BazaarAdvisor.Main.Models;

namespace BazaarAdvisor.Main.Services;

/// <summary>지금 보드의 승률과 선택지마다 골랐을 때의 승률(0~1). Opponents = 붙여 본 과거 상대 수.</summary>
public sealed record WinOdds(double Now, int Opponents, IReadOnlyDictionary<CardInfo, double> ByOption);

/// <summary>
/// 선택지마다 승률(사용자 "현 상태의 승리기대값 … 매 선택지마다 있으면 고려 할텐데"): 비슷한 날짜의 과거 상대들과 붙여
/// 이길 확률(<see cref="FightForecast.WinChance"/>)을 평균낸다. 추천을 먼저 보인 뒤 따로 계산한다.
/// </summary>
public sealed partial class RecommendationEngine
{
    private const int WinOddsOptions = 6;

    /// <param name="stillWanted">false 가 되면(상태가 바뀜) 그만둔다.</param>
    public WinOdds? WinOddsFor(GameSnapshot original, AdvisorResult result, Func<bool>? stillWanted = null)
    {
        if (_simulator is not { } sim || !original.InRun || original.InCombat)
            return null;
        var previous = t_boardSlots;
        var previousPlayer = BattleSimulator.AmbientPlayer;
        var previousDay = BattleSimulator.AmbientDay;
        t_boardSlots = original.BoardSlots;
        BattleSimulator.AmbientDay = original.Day;
        BattleSimulator.AmbientPlayer = WithExpectedIncoming(original);
        try
        {
            var offset = original.EffectiveSockets.Min();
            var snapshot = offset > 0 ? Shifted(original, offset) : original;
            BattleSimulator.AmbientStove = BattleSimulator.StoveSocket(snapshot);
            sim.Calibrate(snapshot.Board, snapshot.Skills, snapshot.Attributes);
            var board = snapshot.Board.Where(c => c.IsItem).OrderBy(c => c.Socket ?? 99).ToList();
            if (Rate(sim, snapshot, board, snapshot.Skills) is not { } now)
                return null;
            var by = new Dictionary<CardInfo, double>(ReferenceEqualityComparer.Instance);
            // 살 수 있는 아이템 · 스킬만, 순위 순으로. 이벤트 · 상인은 무엇이 나올지 몰라 승률을 내지 않는다.
            foreach (var option in result.Options.Where(o => o.Affordable && (o.Card.IsItem || o.Card.IsSkill) && !Owns(snapshot, o.Card)).OrderBy(o => o.Rank).Take(WinOddsOptions))
            {
                if (stillWanted?.Invoke() == false)
                    return null;
                var card = option.Card;
                // 전투에서 하는 일이 없는 아이템(상인에게 파는 꾸러미 …)은 보관함에 두니 승률이 그대로다. 보드에 올린 셈으로 치던 때
                // 10일차 Silvia's Package 가 77% → 6% 로 깎여 점수 13.1 인데도 2.2 짜리에 밀렸다(12-26).
                if (card.IsItem && NoCombatRole(card, sim.Database))
                {
                    by[card] = now.Chance;
                    continue;
                }
                var (next, skills) = card.IsSkill ? (board, WithSkill(snapshot.Skills, card))
                    : Merged(board, card) is { } merged ? (merged, snapshot.Skills)
                    : (BestWithItem(board, snapshot.Skills, card).Board, snapshot.Skills);
                if (Rate(sim, snapshot, next, skills) is { } then)
                    by[card] = then.Chance;
            }
            return new WinOdds(now.Chance, now.Count, by);
        }
        finally
        {
            BattleSimulator.AmbientStove = null;
            BattleSimulator.AmbientPlayer = previousPlayer;
            BattleSimulator.AmbientDay = previousDay;
            t_boardSlots = previous;
        }
    }

    /// <summary>1순위보다 이길 확률이 이만큼 높아야 순위를 바꾼다(모의 판에서 시험한 문턱).</summary>
    internal const double OddsLead = 0.005;

    /// <summary>
    /// 살 만한 것(점수 0 초과) 가운데 과거 상대에게 이길 확률이 가장 높은 것을 1순위로 올린다. 나머지 순서는 그대로 한 칸씩 밀린다.
    /// 1순위의 확률을 모르면(이벤트 · 상인) 그대로 둔다. 바꿨으면 true.
    /// </summary>
    public static bool PreferByOdds(IReadOnlyList<OptionAdvice> options, WinOdds odds)
    {
        var can = options.Where(o => o.Affordable && o.Score > 0).OrderBy(o => o.Rank).ToList();
        if (can.Count < 2 || !odds.ByOption.TryGetValue(can[0].Card, out var first))
            return false;
        var best = can.Where(o => odds.ByOption.ContainsKey(o.Card)).MaxBy(o => odds.ByOption[o.Card])!;
        if (odds.ByOption[best.Card] <= first + OddsLead)
            return false;
        var (from, to) = (best.Rank, can[0].Rank);
        foreach (var o in options.Where(o => o.Rank >= to && o.Rank < from))
            o.Rank++;
        best.Rank = to;
        // "추천" 표시도 새 1순위로 옮긴다.
        (best.Verdict, can[0].Verdict) = (can[0].Verdict, best.Verdict);
        return true;
    }

    /// <summary>전투력이 안 올라도 이만큼 이길 확률이 오르면 쓴다(상대 40명 평균). 배치 교체 기준(WorthSwapping)과 같은 2%p.</summary>
    internal const double OddsWorth = 0.02;
    /// <summary>12명으로 거를 때의 문턱: 12명 평균은 들쭉날쭉해, 여기서도 3%p 를 요구하면 40명으로는 넘을 것이 떨어졌다(22장면 중 1건). 
    /// 0 으로 두던 때 51판 4일차에 4골드 물약(최근 12명 ±0 · 40명 +7%p)을 놓쳤다. 최근 94장: 0 이면 +2%p 이상인 59장 중 3장을 놓치고, −2%p 면 하나도 안 놓치며 40명까지 가는 것은 76 → 85장.</summary>
    internal const double OddsGate = -0.02;
    private const int OddsFirst = 12;
    private const int OddsTries = 4;

    /// <summary>
    /// 카드 하나씩을 보드에 넣어(전투력이 가장 덜 떨어지는 자리) 이길 확률이 가장 많이 오르는 것. <see cref="OddsWorth"/> 에 못 미치면 null.
    /// 전투력만 보면 이길 확률이 43% → 54% 인 4골드 발톱도 0점이었다(12-25 43판 10일차, 그날 상점에서 아이템을 하나도 안 삼). 과거 대인전 182판 중 37판에 그런 카드가 있었고,
    /// 상대를 반으로 나눠 반에서 +3%p 이상이면 나머지 반에서도 평균 +5.5%p · 손해 8%. 한 장에 40명은 1.7초라 12명으로 먼저 거른다.
    /// </summary>
    internal (CardInfo Card, List<CardInfo> Board, double Now, double Then)? OddsPick(GameSnapshot snapshot, List<CardInfo> board, IEnumerable<CardInfo> cards)
    {
        if (_simulator is not { } sim || board.Count == 0)
            return null;
        var tries = cards.Where(c => !NoCombatRole(c, sim.Database)).Select(c => (Card: c, Best: BestWithItem(board, snapshot.Skills, c)))
            .Where(x => x.Best.Board.Contains(x.Card)).OrderByDescending(x => x.Best.Result.Power).Take(OddsTries).ToList();
        if (tries.Count == 0 || Rate(sim, snapshot, board, snapshot.Skills, OddsFirst) is not { } quick)
            return null;
        (CardInfo, List<CardInfo>, double, double)? pick = null;
        double? now = null;
        foreach (var (card, best) in tries)
        {
            if (Rate(sim, snapshot, best.Board, snapshot.Skills, OddsFirst) is not { } first || first.Chance - quick.Chance < OddsGate)
                continue;
            now ??= Rate(sim, snapshot, board, snapshot.Skills)?.Chance;
            if (now is not { } n || Rate(sim, snapshot, best.Board, snapshot.Skills) is not { } then || then.Chance - n < OddsWorth)
                continue;
            if (pick is not { } p || then.Chance > p.Item4)
                pick = (card, best.Board, n, then.Chance);
        }
        return pick;
    }

    private static bool Owns(GameSnapshot s, CardInfo card) =>
        card.Id is not null && s.Board.Concat(s.Stash).Concat(s.Skills).Any(c => c.Id == card.Id);

    /// <summary>보드에 같은 카드 · 같은 등급이 있으면 사서 합친 보드(한 단계 위). 없으면 null.</summary>
    private static List<CardInfo>? Merged(List<CardInfo> board, CardInfo card)
    {
        var at = board.FindIndex(c => c.TemplateId is not null && c.TemplateId == card.TemplateId && (c.Tier ?? "Bronze") == (card.Tier ?? "Bronze"));
        var tier = Array.IndexOf(CardEntry.TierOrder, card.Tier ?? "Bronze");
        if (at < 0 || tier < 0 || card.Tier is "Diamond" or "Legendary" || tier + 1 >= CardEntry.TierOrder.Length)
            return null;
        var next = board.ToList();
        next[at] = AtSocket(board[at], at);
        next[at].Tier = CardEntry.TierOrder[tier + 1];
        return next;
    }

    internal static (double Chance, int Count)? Rate(BattleSimulator simulator, GameSnapshot snapshot, IReadOnlyList<CardInfo> board, IReadOnlyList<CardInfo> skills, int most = GauntletMax) =>
        Gauntlet(simulator, snapshot, board, skills, Lang.T("승률"), playersOnly: true, most) is { } fights ? (fights.Average(f => f?.WinChance ?? 0.5), fights.Length) : null;
}
