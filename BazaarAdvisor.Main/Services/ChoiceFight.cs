using System.Text.Json;
using BazaarAdvisor.Main.Models;

namespace BazaarAdvisor.Main.Services;

/// <summary>
/// "그때 이걸 골랐다면 그날 대인전이 어땠을까": 기록된 그날 전투를 실제 보드와 바꾼 보드로 다시 붙여 본다.
/// 선택이 바뀌면 그 뒤에 나올 것도 달라져(사용자 지적) 그날 전투 너머는 보지 않는다. 그날 고른 나머지는 그대로라고 본다.
/// </summary>
public static class ChoiceFight
{
    /// <param name="Before">실제 보드의 이길 확률(0~1).</param>
    /// <param name="After">바꾼 보드의 이길 확률.</param>
    /// <param name="Removed">바꾼 보드에서 빠진 카드 이름(영어).</param>
    /// <param name="Unused">넣어서 나아지는 자리가 없어 안 넣는 쪽이 가장 좋았다.</param>
    public sealed record Result(double Before, double After, IReadOnlyList<string> Removed, bool Unused);

    /// <param name="Why">견줄 수 없는 까닭(견줄 수 있으면 null).</param>
    /// <param name="Drop">그 대신 안 골랐을 카드(더 사는 것이면 null).</param>
    public sealed record Plan(OfferedCard? Add, OfferedCard? Drop, string? Why);

    private static readonly JsonSerializerOptions Json = new() { PropertyNameCaseInsensitive = true };

    /// <summary>이 화면에서 card 를 골랐다면: 하나만 고르는 화면이면 고른 것 대신, 상점이면 골드가 남았으면 더 사고 모자라면 산 것 대신.</summary>
    public static Plan PlanFor(OfferRecord offer, OfferedCard card, BattleRecord? fight)
    {
        if (card.Type is not ("Item" or "Skill"))
            return new Plan(null, null, Lang.T("상인 · 이벤트 · 상대는 골랐다면 무엇이 나왔을지 기록에 없어 견줄 수 없습니다."));
        if (fight?.Opponent is not { Board.Count: > 0 })
            return new Plan(null, null, Lang.T("그날 대인전 기록이 없어 견줄 수 없습니다."));
        if (fight.Board.Concat(fight.Skills).Any(c => c.TemplateId == card.TemplateId))
            return new Plan(null, null, Lang.T("이미 가진 카드라 합쳐져 등급이 올랐을 수 있어 견주지 않습니다."));
        var picked = offer.Cards.Where(c => c.Picked is not null).ToList();
        var shop = !offer.Free && offer.State != "Loot" && offer.Cards.Any(c => c.Price is > 0);
        if (!shop)
            return new Plan(card, picked.Count == 1 ? picked[0] : null, null);
        var left = offer.Gold - picked.Sum(c => c.Price ?? 0);
        if (card.Price <= left)
            return new Plan(card, null, null);
        var instead = picked.Where(c => card.Price <= left + (c.Price ?? 0)).OrderBy(c => c.Score ?? 0).FirstOrDefault();
        return instead is null ? new Plan(null, null, Lang.T("그때 골드로는 살 수 없었습니다.")) : new Plan(card, instead, null);
    }

    /// <summary>실제 보드와 바꾼 보드를 그날 상대와 붙인다. add 가 null 이면 drop 을 뺀 보드만 본다.</summary>
    public static Result? Compare(BattleSimulator simulator, BattleRecord fight, OfferedCard? add, OfferedCard? drop)
    {
        if (fight.Opponent is not { Board.Count: > 0 } opp)
            return null;
        var attributes = new Dictionary<string, int>(fight.Attributes ?? new()) { ["HealthMax"] = fight.HealthMax, ["Health"] = fight.HealthMax };
        var board = Cards(fight.Board, "Item");
        var skills = Cards(fight.Skills, "Skill");
        var them = new OpponentInfo
        {
            Name = opp.Name, Hero = opp.Hero, Level = opp.Level, Board = Cards(opp.Board, "Item"), Skills = Cards(opp.Skills, "Skill"),
            Attributes = new Dictionary<string, int>(opp.Attributes ?? new()) { ["HealthMax"] = opp.HealthMax },
        };
        var (day, player, luck) = (BattleSimulator.AmbientDay, BattleSimulator.AmbientPlayer, BattleSimulator.Luck);
        (BattleSimulator.AmbientDay, BattleSimulator.AmbientPlayer) = (fight.Day, attributes);
        try
        {
            // 실제 보드로 한 번만 맞춘다(런 중 영구 강화 → LiveBonus). 바꾼 보드는 그대로 쓴다.
            simulator.Calibrate(them.Board, them.Skills, them.Attributes);
            simulator.Calibrate(board, skills, attributes);

            double Odds(IReadOnlyList<CardInfo> cards, IReadOnlyList<CardInfo> with, int lucks)
            {
                var me = new GameSnapshot { InRun = true, Hero = fight.Hero, Day = fight.Day, Hour = fight.Hour, State = "PVPCombat", Attributes = attributes, Board = Place(cards), Skills = with.ToList() };
                var sum = 0.0;
                for (var i = 0; i < lucks; i++)
                {
                    BattleSimulator.Luck = i;
                    sum += FightForecast.Predict(simulator, me, them, calibrate: false, winOnly: true, oddsOnly: true)?.WinChance ?? 0;
                }
                return sum / lucks;
            }

            const int all = BattleSimulator.LuckCount;
            var before = Odds(board, skills, all);
            var kept = board.Where(c => drop?.Id is null || c.Id != drop.Id).ToList();
            var keptSkills = skills.Where(c => drop?.Id is null || c.Id != drop.Id).ToList();
            IReadOnlyList<string> Gone(IReadOnlyList<CardInfo> now) => board.Where(c => !now.Contains(c)).Select(c => c.DisplayName)
                .Concat(skills.Where(c => !keptSkills.Contains(c)).Select(c => c.DisplayName)).ToList();
            if (add is null)
                return new Result(before, Odds(kept, keptSkills, all), Gone(kept), false);

            var card = JsonSerializer.Deserialize<CardInfo>(JsonSerializer.Serialize(add), Json)!;
            card.Tags ??= new();
            card.Attributes ??= new();
            if (card.IsSkill)
                return new Result(before, Odds(kept, keptSkills.Append(card).ToList(), all), Gone(kept), false);

            simulator.Calibrate(new[] { card }, keptSkills, attributes);
            // 넣을 자리는 모두 한 번씩 보고, 좋은 셋만 운을 바꿔 가며 다시 잰다.
            var slots = Math.Max(board.Sum(Width), attributes.GetValueOrDefault("Level") switch { 1 => 4, 2 => 6, 3 => 8, _ => 10 });
            var best = Ways(kept, card, slots).Select(b => (Board: b, Odds: Odds(b, keptSkills, 1))).OrderByDescending(x => x.Odds).Take(3)
                .Select(x => (x.Board, Odds: Odds(x.Board, keptSkills, all))).OrderByDescending(x => x.Odds).ToList();
            var without = Odds(kept, keptSkills, all);
            return best.Count == 0 || without >= best[0].Odds
                ? new Result(before, without, Gone(kept), true)
                : new Result(before, best[0].Odds, Gone(best[0].Board), false);
        }
        finally
        {
            (BattleSimulator.AmbientDay, BattleSimulator.AmbientPlayer, BattleSimulator.Luck) = (day, player, luck);
        }
    }

    private static int Width(CardInfo c) => RecommendationEngine.Width(c.Size);

    /// <summary>카드를 넣는 방법: 빈칸이 되면 사이사이에, 모자라면 이어진 카드를 되는 만큼만 빼고 그 자리에.</summary>
    private static IEnumerable<List<CardInfo>> Ways(List<CardInfo> board, CardInfo card, int slots)
    {
        var free = slots - board.Sum(Width);
        var need = Width(card);
        for (var i = 0; i <= board.Count; i++)
        {
            var (room, end) = (free, i);
            while (room < need && end < board.Count)
                room += Width(board[end++]);
            if (room < need)
                yield break;
            var next = board.ToList();
            next.RemoveRange(i, end - i);
            next.Insert(i, card);
            yield return next;
        }
    }

    private static List<CardInfo> Place(IReadOnlyList<CardInfo> cards)
    {
        var socket = 0;
        var placed = new List<CardInfo>();
        foreach (var c in cards)
        {
            var copy = JsonSerializer.Deserialize<CardInfo>(JsonSerializer.Serialize(c), Json)!;
            copy.LiveBonus = c.LiveBonus;
            copy.Socket = socket;
            socket += Width(c);
            placed.Add(copy);
        }
        return placed;
    }

    private static List<CardInfo> Cards(IEnumerable<BattleCard> cards, string type) =>
        (JsonSerializer.Deserialize<List<CardInfo>>(JsonSerializer.Serialize(cards), Json) ?? new())
        .Select(c => { c.Type ??= type; c.Tags ??= new(); c.Attributes ??= new(); return c; }).OrderBy(c => c.Socket ?? 99).ToList();
}
