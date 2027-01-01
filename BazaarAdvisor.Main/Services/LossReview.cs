using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using BazaarAdvisor.Main.Models;

namespace BazaarAdvisor.Main.Services;

/// <summary>런 중에 선택지(상점 · 보상)에 나왔던 아이템 하나. choices.jsonl 한 줄.</summary>
public sealed class SeenCard
{
    [JsonPropertyName("time")] public DateTime Time { get; set; }
    [JsonPropertyName("hero")] public string? Hero { get; set; }
    [JsonPropertyName("day")] public int Day { get; set; }
    [JsonPropertyName("hour")] public int Hour { get; set; }
    [JsonPropertyName("gold")] public int Gold { get; set; }
    [JsonPropertyName("card")] public CardInfo Card { get; set; } = new();
}

/// <summary>패배 회고 결과: 그 상대를 이길 수 있던 보드가 있었는지.</summary>
public sealed class LossReviewResult
{
    public string Opponent { get; init; } = "";
    public int Day { get; init; }
    /// <summary>찾은 보드로 이기는지(예측).</summary>
    public bool Found { get; init; }
    /// <summary>실제 보드도 이긴다고 예측했는지(그럼 진 이유는 운 · 시뮬 오차 쪽).</summary>
    public bool PredictedWin { get; init; }
    public string Headline { get; init; } = "";
    public List<string> Lines { get; init; } = new();
    /// <summary>그때 보드와 찾은 보드(추천 가중치 맞추기용).</summary>
    public List<CardInfo> Board { get; init; } = new();
    public List<CardInfo> Better { get; init; } = new();
}

/// <summary>
/// 패배 회고: 이번 런에서 가졌던 카드 + 선택지에 나왔던 아이템으로, 진 상대를 이길 수 있는 보드가 있었는지 찾는다.
/// 실제 보드에서 시작해 "넣기 · 바꾸기 · 빼기"를 한 번에 하나씩, 승패 예측(서로 죽이는 시각 차)이 가장 좋아지는 쪽으로 몇 번 고친다.
/// 골드 · 등급 올리기는 따지지 않는다(그때 살 수 있었는지는 본 날 · 가격으로 같이 보여 준다).
/// </summary>
public static class LossReview
{
    private const int MaxRounds = 4;
    private const int MaxPool = 40;

    private static readonly JsonSerializerOptions Json = new()
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    public static LossReviewResult? Review(BattleSimulator simulator, GameSnapshot start, OpponentInfo opponent,
        IReadOnlyList<SeenCard> seen, Func<string, string>? cardName = null)
    {
        cardName ??= n => n;
        var slots = Math.Max(1, start.BoardSlots);
        var board = start.Board.Where(c => c.IsItem).OrderBy(c => c.Socket ?? 99).ToList();
        if (board.Count == 0)
            return null;

        // 후보: 보관함 아이템 + 선택지에 나왔던 아이템(같은 카드 · 등급은 하나만). 보드에 이미 있는 것과 같은 인스턴스는 뺀다.
        var onBoard = board.Select(c => c.Id).Where(id => id is not null).ToHashSet();
        var pool = new List<(CardInfo Card, SeenCard? From)>();
        var keys = new HashSet<string>();
        string Key(CardInfo c) => $"{c.TemplateId ?? c.Name}/{c.Tier}/{c.Enchantment}";
        foreach (var c in board)
            keys.Add(Key(c));
        foreach (var c in start.Stash.Where(c => c.IsItem && !onBoard.Contains(c.Id)))
            if (keys.Add(Key(c)))
                pool.Add((c, null));
        foreach (var s in seen.Where(s => s.Card.IsItem && s.Day <= start.Day).OrderByDescending(s => s.Time))
            if (keys.Add(Key(s.Card)))
                pool.Add((s.Card, s));
        if (pool.Count > MaxPool)
            pool = pool.Take(MaxPool).ToList();

        var previousDay = BattleSimulator.AmbientDay;
        var previousPlayer = BattleSimulator.AmbientPlayer;
        BattleSimulator.AmbientDay = start.Day;
        BattleSimulator.AmbientPlayer = start.Attributes;
        try
        {
            // 실제 보드로 한 번 맞춘다(런 중 영구 강화 → LiveBonus). 가상 보드는 다시 맞추지 않는다.
            simulator.Calibrate(opponent.Board.Where(c => c.IsItem).OrderBy(c => c.Socket ?? 99), opponent.Skills, opponent.Attributes);
            simulator.Calibrate(board, start.Skills, start.Attributes);

            double Score(FightForecast? f) =>
                f is null ? double.NegativeInfinity : (f.TheirKill ?? 200) - (f.MyKill ?? 200);
            FightForecast? Eval(IReadOnlyList<CardInfo> cards) =>
                FightForecast.Predict(simulator, With(start, cards), opponent, calibrate: false, winOnly: true);

            var baseline = Eval(board);
            var best = board;
            var bestForecast = baseline;
            var bestScore = Score(baseline);

            // 이긴다고 본 보드여도 더 여유 있게 이기는 쪽을 찾는다(진 이유가 운이면 여유가 클수록 덜 진다).
            for (var round = 0; round < MaxRounds; round++)
            {
                var candidates = Moves(best, pool.Select(p => p.Card).ToList(), slots).ToList();
                if (candidates.Count == 0)
                    break;
                var results = BattleSimulator.Map(candidates, c => (Cards: c, Forecast: Eval(c)));
                var top = results.OrderByDescending(r => Score(r.Forecast)).First();
                if (Score(top.Forecast) <= bestScore + 0.05)
                    break;
                best = top.Cards;
                bestForecast = top.Forecast;
                bestScore = Score(top.Forecast);
            }

            var name = opponent.Name ?? opponent.Hero ?? Lang.T("상대");
            var lines = new List<string>();
            static string Sec(double? s) => s is { } v ? Lang.F($"{v:0.#}초") : Lang.T("못 잡음");
            if (baseline is not null)
                lines.Add(Lang.F($"그때 보드 예측: 내가 {Sec(baseline.MyKill)} · 상대가 {Sec(baseline.TheirKill)}") +
                          (baseline.Close ? Lang.F($" (접전 — 이길 확률 약 {baseline.WinChance * 100:0}%)") : baseline.Win == true ? Lang.T(" (이긴다고 봤음 — 운 · 시뮬 오차)") : ""));
            var added = best.Where(c => !board.Contains(c)).ToList();
            var removed = board.Where(c => !best.Contains(c)).ToList();
            var found = bestForecast?.Win == true && baseline?.Win != true;
            if (added.Count > 0 || removed.Count > 0)
            {
                lines.Add(Lang.T("바꿀 보드: ") + string.Join(" · ", best.Select(c => cardName(c.DisplayName))));
                foreach (var c in added)
                {
                    var from = pool.FirstOrDefault(p => ReferenceEquals(p.Card, c)).From;
                    lines.Add($"+ {cardName(c.DisplayName)} {Tier(c.Tier)}" +
                              (from is null ? Lang.T(" (보관함에 있었음)") : Lang.F($" ({from.Day}일차 {from.Hour}시에 나옴, 가격 {c.BuyPrice ?? 0} · 그때 골드 {from.Gold})")));
                }
                foreach (var c in removed)
                    lines.Add($"− {cardName(c.DisplayName)}");
                if (bestForecast is not null)
                    lines.Add(Lang.F($"바꾼 보드 예측: 내가 {Sec(bestForecast.MyKill)} · 상대가 {Sec(bestForecast.TheirKill)}"));
            }
            var headline = found
                ? Lang.F($"{name}: 이길 수 있는 조합이 있었음")
                : baseline?.Win == true
                    ? added.Count + removed.Count > 0
                        ? Lang.F($"{name}: 그 보드로도 이긴다고 봤음(운 · 시뮬 오차) — 더 여유 있는 조합은 있었음")
                        : Lang.F($"{name}: 그 보드로도 이긴다고 봤음 — 운이나 시뮬 오차")
                    : added.Count + removed.Count > 0
                        ? Lang.F($"{name}: 본 카드로는 이기는 조합 없음(덜 지는 쪽만)")
                        : Lang.F($"{name}: 본 카드로는 더 나은 조합 없음");
            if (seen.Count == 0)
                lines.Add(Lang.T("이번 런 선택지 기록이 아직 없어 보관함 카드만 봤음(다음 런부터 선택지를 기록함)"));
            return new LossReviewResult
            {
                Opponent = name,
                Day = start.Day,
                Found = found,
                PredictedWin = baseline?.Win == true,
                Headline = headline,
                Lines = lines,
                Board = board,
                Better = best.ToList(),
            };
        }
        finally
        {
            BattleSimulator.AmbientDay = previousDay;
            BattleSimulator.AmbientPlayer = previousPlayer;
        }
    }

    private static string Tier(string? tier) => tier switch
    {
        "Bronze" => Lang.T("(동)"),
        "Silver" => Lang.T("(은)"),
        "Gold" => Lang.T("(금)"),
        "Diamond" => Lang.T("(다이아)"),
        "Legendary" => Lang.T("(전설)"),
        _ => "",
    };

    private static int Width(IEnumerable<CardInfo> cards) => cards.Sum(c => RecommendationEngine.Width(c.Size));

    /// <summary>한 번 고친 보드들: 빼기, 바꾸기(같은 자리), 넣기(맨 왼쪽 · 맨 오른쪽), 이웃 둘을 하나로 바꾸기.</summary>
    private static IEnumerable<List<CardInfo>> Moves(List<CardInfo> board, List<CardInfo> pool, int slots)
    {
        var free = pool.Where(c => !board.Contains(c)).ToList();
        for (var i = 0; i < board.Count && board.Count > 1; i++)
            yield return board.Where((_, k) => k != i).ToList();
        foreach (var c in free)
        {
            for (var i = 0; i < board.Count; i++)
            {
                var swap = board.ToList();
                swap[i] = c;
                if (Width(swap) <= slots)
                    yield return swap;
                else if (i + 1 < board.Count)
                {
                    var two = board.ToList();
                    two[i] = c;
                    two.RemoveAt(i + 1);
                    if (Width(two) <= slots)
                        yield return two;
                }
            }
            if (Width(board) + RecommendationEngine.Width(c.Size) <= slots)
            {
                yield return new[] { c }.Concat(board).ToList();
                yield return board.Append(c).ToList();
            }
        }
    }

    /// <summary>보드만 바꾼 상태: 카드는 복사해 자리(Socket)를 왼쪽부터 다시 매긴다(LiveBonus 는 그대로).</summary>
    private static GameSnapshot With(GameSnapshot start, IReadOnlyList<CardInfo> cards)
    {
        var socket = 0;
        var placed = new List<CardInfo>();
        foreach (var c in cards)
        {
            var copy = JsonSerializer.Deserialize<CardInfo>(JsonSerializer.Serialize(c, Json), Json)!;
            copy.LiveBonus = c.LiveBonus;
            copy.Socket = socket;
            socket += RecommendationEngine.Width(c.Size);
            placed.Add(copy);
        }
        return new GameSnapshot
        {
            InRun = true, Hero = start.Hero, Day = start.Day, Hour = start.Hour, State = start.State,
            Attributes = start.Attributes, Board = placed, Skills = start.Skills, UnlockedSockets = start.UnlockedSockets,
        };
    }
}
