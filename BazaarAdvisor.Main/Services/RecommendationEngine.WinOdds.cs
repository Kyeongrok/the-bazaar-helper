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
                var (next, skills) = card.IsSkill ? (board, snapshot.Skills.Append(card).ToList())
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

    internal static (double Chance, int Count)? Rate(BattleSimulator simulator, GameSnapshot snapshot, IReadOnlyList<CardInfo> board, IReadOnlyList<CardInfo> skills) =>
        Gauntlet(simulator, snapshot, board, skills, "승률", playersOnly: true) is { } fights ? (fights.Average(f => f?.WinChance ?? 0.5), fights.Length) : null;
}
