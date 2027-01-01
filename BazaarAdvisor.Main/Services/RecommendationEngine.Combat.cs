using System.Text.Json;
using BazaarAdvisor.Main.Models;

namespace BazaarAdvisor.Main.Services;

/// <summary>
/// 전투 시뮬레이션(BattleSimulator)으로 "이기는 힘"을 점수에 더한다.
/// 목표는 빌드 완성이 아니라 이기는 것이므로, 선택지마다 "이걸 가지면 30초 전투에서 얼마나 세지는지"를 직접 돌려 본다.
///  - 스킬: 지금 보드 + 스킬 목록에 더해서.
///  - 아이템: 빈칸이 있으면 보드 끝에, 없으면 보드에서 1~2개를 빼 보고 가장 세지는 쪽으로.
/// 전투력 100 ≈ 점수 1(가이드 핵심 아이템 하나가 점수 10 안팎).
/// </summary>
public sealed partial class RecommendationEngine
{
    public const double PowerPerPoint = 100;

    /// <summary>앱이 효과를 계산하지 못한 선택지의 설명.</summary>
    public static string UnknownEffect => Lang.T("모름 — 앱이 효과를 계산하지 못한 선택지(0점은 낮다는 뜻이 아님)");

    /// <summary>배치 다듬기에서 가이드 가치 · 시너지 쌍에 주는 몫(전투력 대비 동점 가르기).</summary>
    private const double GuideTieBreak = 0.01;

    private readonly BattleSimulator? _simulator;

    /// <summary>전투 중 상대 보드가 들어왔을 때 승패 예측. 시뮬레이터가 없거나 상대 보드가 비었으면 null.</summary>
    public FightForecast? ForecastOpponent(GameSnapshot snapshot)
    {
        if (_simulator is null)
            return null;
        // PvP 전투(PVPCombat)인데 상대가 몬스터(영웅 "Common")면 직전 NPC 보드가 남은 것: 진짜 상대가 들어올 때까지 예측하지 않는다
        // (그대로 쓰면 "이길 예상"이 몬스터 상대로 나와 틀린다 — 12-19 PvP 패배 5판이 이렇게 기록됨).
        if (snapshot.State == "PVPCombat" && string.Equals(snapshot.Opponent?.Hero, "Common", StringComparison.OrdinalIgnoreCase))
            return null;
        try
        {
            return FightForecast.Predict(_simulator, snapshot, snapshot.Opponent);
        }
        catch when (!BattleSimulator.Stopped)
        {
            return null;
        }
    }

    public RecommendationEngine()
    {
    }

    public RecommendationEngine(BattleSimulator simulator)
    {
        _simulator = simulator;
    }

    private List<OptionAdvice> AddCombat(GameSnapshot snapshot, List<OptionAdvice> options, Func<string, string> cardName)
    {
        if (_simulator is null || options.Count == 0)
            return options;

        // 다음 선택(경험치 +1)에 레벨업하면 보드가 2칸 늘어난다(경험치 8마다 레벨, 칸은 양 끝에 열림).
        // 그러면 지금 사는 아이템은 무언가를 빼지 않고 새 칸에 들어간다 — 단, 보관함 아이템도 그 칸을 노리므로
        // 기준 보드는 "늘어난 칸을 보관함에서 가장 좋은 것으로 채운 보드"로 잡는다.
        var previousSlots = t_boardSlots;
        if (LevelUpSoon(snapshot) && BoardSlots < 10)
            t_boardSlots = Math.Min(10, BoardSlots + 2);
        try
        {
            // 같은 보드 · 보관함 · 스킬 · 선택지면 결과가 같다: 시각 · 골드만 바뀐 재분석에서 되풀이하지 않는다
            // (연산 시간: 9~10일차 재분석의 70%가 이 단계 — 조우마다 승패 예측 + 전리품 가치).
            var key = System.Text.Json.JsonSerializer.Serialize(new object[]
            {
                snapshot.Board.Select(c => new { c.TemplateId, c.Tier, c.Enchantment, c.Socket, c.Attributes }),
                snapshot.Stash.Select(c => new { c.TemplateId, c.Tier, c.Enchantment, c.Attributes }),
                snapshot.Skills.Select(c => new { c.TemplateId, c.Tier }),
                options.Select(o => new { o.Card.Id, o.Card.TemplateId, o.Card.Tier, o.Card.Enchantment, o.Card.Type, o.Score, o.Affordable }),
                snapshot.Gold, snapshot.RerollCost ?? -1,
                snapshot.Attributes, snapshot.Day, snapshot.Hour, snapshot.Hero ?? "", snapshot.State ?? "", t_boardSlots, BattleSimulator.FullLength,
                PowerWeights.Sustain, PowerWeights.Control,
            });
            lock (s_combatCache)
                if (s_combatCache.TryGetValue(key, out var cached))
                    return cached.Select(o => o.Copy()).ToList();
            var computed = AddCombatCore(snapshot, options, cardName, previousSlots != t_boardSlots);
            lock (s_combatCache)
            {
                if (s_combatCache.Count > 32)
                    s_combatCache.Clear();
                s_combatCache[key] = computed;
            }
            // 뒤 단계(산 뒤 배치 · 승률)가 점수를 고치므로 복사본을 준다: 예전엔 저장한 것이 고쳐져, 같은 화면을 다시 계산하면 보정이 또 더해졌다(12-25).
            return computed.Select(o => o.Copy()).ToList();
        }
        finally
        {
            t_boardSlots = previousSlots;
        }
    }

    private static readonly Dictionary<string, List<OptionAdvice>> s_combatCache = new();

    /// <summary>맨 앞(가장 좋은 전리품)을 뺀 것 중 나올 확률이 가장 높은 것. 같으면 맨 앞과 다른 종류(스킬이면 아이템), 그다음 전투력이 큰 것.</summary>
    internal static (CardInfo Card, double Value, double Chance)? NextLikely(IReadOnlyList<(CardInfo Card, double Value, double Chance)> loot) =>
        loot.Skip(1).OrderByDescending(l => Math.Round(l.Chance, 6)).ThenByDescending(l => l.Card.IsSkill != loot[0].Card.IsSkill).ThenByDescending(l => l.Value).Cast<(CardInfo, double, double)?>().FirstOrDefault();

    /// <summary>경험치가 한 칸만 남았다: 다음 조우 선택(경험치 +1)에 레벨업한다.</summary>
    internal static bool LevelUpSoon(GameSnapshot snapshot) =>
        snapshot.InRun && snapshot.Attribute("Experience") >= ExperiencePerLevel - 1;

    private const int ExperiencePerLevel = 8;

    /// <summary>아이템 이름 → (빌드 가능성으로 가중한 가이드 가치, 가장 크게 기여한 빌드). Analyze 가 정한다.</summary>
    private Func<string, (double Value, string? Build)>? _buildFit;
    private Func<CardInfo, (double Pull, string? Build)>? _targetPull;

    /// <summary>핵심 살 돈(이번 분석).</summary>
    private int _coreReserve;

    /// <summary>마지막 분석에서 정한 목표 빌드의 핵심인지.</summary>
    private Func<CardInfo, bool>? _targetCore;

    /// <summary>한 장뿐인 목표 빌드 핵심: 팔거나 촉매로 바꾸지 않는다(같은 것이 또 있으면 남는 쪽은 써도 된다).</summary>
    internal static HashSet<string> OnlyCores(IEnumerable<CardInfo> mine, Func<CardInfo, bool>? isCore) =>
        isCore is null ? new() : mine.Where(c => c.IsItem && isCore(c)).GroupBy(c => c.DisplayName).Where(g => g.Count() == 1).Select(g => g.Key).ToHashSet();

    private List<OptionAdvice> AddCombatCore(GameSnapshot snapshot, List<OptionAdvice> options, Func<string, string> cardName, bool levelUp)
    {
        var pulls = new Dictionary<CardInfo, double>(ReferenceEqualityComparer.Instance);
        // 보드에 놓지 않고 변화시켜 쓰는 값으로 매긴 것(촉매 · 시약).
        var transforms = new HashSet<CardInfo>();
        var freeWorth = new Dictionary<CardInfo, double>(ReferenceEqualityComparer.Instance);
        var stashWorth = new Dictionary<CardInfo, double>();
        var laters = new Dictionary<CardInfo, double>(ReferenceEqualityComparer.Instance);
        var board = snapshot.Board.Where(c => c.IsItem).OrderBy(c => c.Socket ?? 99).ToList();
        var skills = snapshot.Skills.ToList();
        var filledText = "";
        var rawBoard = board;
        var stashItems = snapshot.Stash.Where(c => c.IsItem).ToList();
        if (levelUp)
        {
            var before = board.ToList();
            board = FillFromStash(board, skills, stashItems);
            filledText = string.Join(" · ", board.Except(before).Select(c => cardName(c.Name ?? "?")));
        }
        var baseline = _simulator!.Run(board, skills);

        EventValuer? valuer = null;
        var quests = QuestOutlook(snapshot);
        // 상인 · 이벤트가 보여 줄 아이템에도 "사면 퀘스트가 오르는 몫"을 넣는다(사용자 "우상을 집었으면 퀘스트를 해야지").
        double QuestShare(CardInfo c) => quests.Where(q => q.Gain > 0 && PurchaseAdvances(q.Quest, c)).Sum(q => q.Gain / Math.Max(1, q.Quest.Target - q.Progress));
        var rescored = new List<(OptionAdvice Advice, double Score, double? Gain, string Text, List<CardInfo> Replaces)>();
        var details = new Dictionary<CardInfo, string>();
        var eventDetails = new Dictionary<CardInfo, string>();
        var rawGains = new Dictionary<CardInfo, double>();
        var loots = new Dictionary<CardInfo, (CardInfo Card, double Value, double Expected, int Kinds, double Chance)>();
        var nextLoots = new Dictionary<CardInfo, (CardInfo Card, double Value, double Chance)>();
        var fights = new Dictionary<CardInfo, FightForecast>();
        var offers = new Dictionary<CardInfo, List<LikelyItem>>();
        if (options.Any(o => !o.Card.IsItem && !o.Card.IsSkill))
            GauntletOpponents(_simulator); // 싸워 본 몬스터의 실제 체력을 읽어 둔다.
        var optionIndex = 0;
        foreach (var option in options)
        {
            var card = option.Card;
            AnalysisTimer.Note(Lang.F($"선택지 {++optionIndex}/{options.Count} · {cardName(card.Name ?? "?")}"));
            if (card.Type == "CombatEncounter" &&
                FightForecast.Predict(_simulator, _simulator.Database, snapshot, card) is { } fight)
            {
                fights[option.Card] = fight;
                var myHp = snapshot.HealthMax > 0 ? snapshot.HealthMax : snapshot.Health;
                // 이길 수 있는 싸움이 좋은 선택(보상), 질 싸움은 피한다. 빨리 이길수록 여유가 크다.
                // 이기면 상대 보드에서 전리품을 고른다: 지금 내게 가장 도움 되는 것의 전투력을 더한다.
                valuer ??= new EventValuer(_simulator, snapshot, board, skills, baseline) { QuestShare = QuestShare };
                // 이기면 상대 아이템·스킬 중 하나가 무작위로 들어온다(고르지 않는다). 같은 카드가 여러 장이면 그만큼 잘 나온다:
                // 몬스터별 확률은 게임 데이터에 없어 기록으로 봤다 — 겹친 카드가 있는 73판 중 그 카드가 43번(종류마다 고르게면 25, 장수대로면 37).
                var pool = fight.Monster.Items.Concat(fight.Monster.Skills).ToList();
                static string LootKey(CardInfo c) => c.TemplateId ?? c.DisplayName;
                var copies = pool.GroupBy(LootKey).ToDictionary(g => g.Key, g => g.Count() / (double)pool.Count);
                var loot = valuer.Loot(pool.GroupBy(LootKey).Select(g => g.First()));
                double LootChance(CardInfo c) => copies.GetValueOrDefault(LootKey(c));
                var bestLoot = loot.Count > 0 ? loot[0] : default;
                var lootExpected = loot.Sum(l => LootChance(l.Card) * Math.Max(0, l.Value));
                var encounter = _simulator.Database.FindById(card.TemplateId);
                int rewardGold = encounter?.RewardGold ?? 0, rewardXp = encounter?.RewardXp ?? 0;
                var rewardPower = valuer.CombatRewardPower(rewardGold, rewardXp, snapshot.Attribute("Experience"));
                // 여유가 적은 싸움을 확실한 승리로 치지 않게: 이겼을 때 점수와 졌을 때 점수를 이길 확률로 섞는다.
                var winScore = 3 + Math.Max(0, ((fight.TheirKill ?? FightForecast.Horizon) - (fight.MyKill ?? FightForecast.Horizon)) / 10) +
                               lootExpected / PowerPerPoint;
                var fightScore = fight.Win is null ? 0 : MonsterFightScore(fight.WinChance, winScore, rewardPower / PowerPerPoint, LossShare(fight.MyKill, fight.TheirKill));
                var lines = new List<string>
                {
                    fight.Headline(),
                    fight.EnemyLine(),
                    fight.MineLine(myHp),
                    Lang.T("상대 보드: ") + string.Join(", ", fight.Monster.Items.Select(i => cardName(i.DisplayName))) +
                    (fight.Monster.Skills.Count > 0 ? Lang.T(" · 스킬: ") + string.Join(", ", fight.Monster.Skills.Select(s => cardName(s.DisplayName))) : ""),
                };
                rescored.Add((new OptionAdvice
                {
                    Card = option.Card,
                    Score = option.Score,
                    BestBuild = option.BestBuild,
                    IsGuess = false,
                    Affordable = option.Affordable,
                    Reasons = Array.Empty<string>(),
                }, option.Score + fightScore, null,
                    fight.Short() + (fight.Win != false && rewardGold + rewardXp > 0 ? Lang.F($" · 보상 {rewardGold}G · 경험치 {rewardXp} (+{rewardPower:0})") : ""),
                    new List<CardInfo>()));
                // 전리품은 문장 대신 아이콘으로 보인다(마우스를 올리면 설명).
                if (fight.Win == true && bestLoot.Card is not null && bestLoot.Value > 0)
                {
                    loots[option.Card] = (bestLoot.Card, bestLoot.Value, lootExpected, loot.Count, LootChance(bestLoot.Card));
                    if (NextLikely(loot.Select(l => (l.Card, l.Value, Chance: LootChance(l.Card))).ToList()) is { } next)
                        nextLoots[option.Card] = next;
                }
                if (loot.Count > 0)
                    lines.Add(Lang.F($"전리품(이기면 {loot.Count}가지 중 하나 무작위, 기대 +{lootExpected:0}): ") + string.Join(", ", loot.Select(l =>
                        $"{cardName(l.Card.DisplayName)} {LootChance(l.Card):P0} {(l.Value >= 0 ? "+" : "−")}{Math.Abs(l.Value):0}")));
                details[option.Card] = string.Join("\n", lines);
                continue;
            }
            // 이벤트 선택지가 고르는 즉시 하는 일(아이템 지급 · 업그레이드 · 인챈트 · 변환 · 수치 변경). 카드를 나눠 주는 부분이 함께 있으면 더한다.
            if (!card.IsItem && !card.IsSkill &&
                (_simulator.Database.FindById(card.TemplateId) ?? _simulator.Database.Find(card.DisplayName)) is { } stepEntry &&
                stepEntry.Type is "EncounterStep" or "EventEncounter")
            {
                valuer ??= new EventValuer(_simulator, snapshot, board, skills, baseline) { QuestShare = QuestShare };
                // 카드를 보여 주는 부분이 있으면 아래 이벤트 계산에서 함께 더한다(그림 줄 · 기록 보정도 거기서).
                if (valuer.Immediate(stepEntry, card.Tier, cardName) is { } step && !valuer.Deals(stepEntry, card.Tier) && !(Math.Abs(step.Gain) < 0.5 && _simulator.IsUpgrade(card)))
                {
                    var stepGain = step.Gain;
                    var stepText = step.Text;
                    if (GumballShare(stepEntry.Name, snapshot) is var fits && fits < 1)
                    {
                        stepGain *= fits;
                        stepText += fits <= 0 ? Lang.T(" · 보관함이 꽉 차 못 받음") : Lang.T(" · 보관함 자리만큼만 받음");
                    }
                    var full = Lang.F($"전투력 {(stepGain >= 0 ? "+" : "−")}{Math.Abs(stepGain):0} ({stepText})");
                    rescored.Add((option, option.Score + PowerScore(stepGain), stepGain, full, new List<CardInfo>()));
                    continue;
                }
            }
            if (!card.IsItem && !card.IsSkill && _simulator.IsUpgrade(card))
            {
                var upgraded = _simulator.Run(board, skills, upgrade: card);
                var upGain = upgraded.Power - baseline.Power;
                var upText = Math.Abs(upGain) < 0.5
                    ? Lang.T("지금 보드에는 강화 받을 아이템이 없음")
                    : PowerText(baseline, upgraded, new List<CardInfo>(), cardName);
                rescored.Add((option, option.Score + PowerScore(upGain), upGain, upText, new List<CardInfo>()));
                continue;
            }
            if (!card.IsItem && !card.IsSkill &&
                (_simulator.Database.FindById(card.TemplateId) ?? _simulator.Database.Find(card.DisplayName)) is { } eventEntry &&
                (eventEntry.SelectionContext is not null || eventEntry.Abilities is not null || eventEntry.Behavior is not null))
            {
                valuer ??= new EventValuer(_simulator, snapshot, board, skills, baseline) { QuestShare = QuestShare };
                if ((valuer.Evaluate(eventEntry, card.Tier) ?? valuer.EvaluateDeal(eventEntry, card.Tier, 0)) is { } ev)
                {
                    var (multi, rerolls) = valuer.LastRules;
                    var offered = valuer.LastOffers.ToList(); // ResetRules 가 비우기 전에.
                    offers[option.Card] = valuer.LastOffers.Where(o => o.Value >= 1 && o.Entry.Type is "Item" or "Skill" && o.Entry.ArtKey is not null && !o.Entry.Name.StartsWith("[DEBUG]", StringComparison.OrdinalIgnoreCase))
                        .OrderByDescending(o => Math.Round(o.Chance, 3)).ThenByDescending(o => o.Value).Take(6)
                        .Select(o => new LikelyItem(o.Entry.Name, o.Entry.ArtKey, o.Entry.Size ?? "Small", o.Tier ?? o.Entry.StartingTier ?? "Bronze", o.Value, o.Chance))
                        .ToList();
                    valuer.ResetRules();
                    var how = ev.Pick > 1 && ev.Pick == ev.PoolSize && ev.Best.Count > 0
                        ? Lang.F($"선택지 {ev.PoolSize}개 중 가장 좋은 것: {cardName(ev.Best[0].Entry.Name ?? "?")}")
                        : ev.Pick <= 1
                        ? Lang.F($"후보 {ev.PoolSize}개 중 무작위 1개")
                        : Lang.F($"후보 {ev.PoolSize}개 중 {ev.Pick}개를 보고 골라서") +
                          (multi ? Lang.F($" · 여러 개 구매") : "") + (IsPaid(eventEntry) ? Lang.F($" · 가진 골드 {snapshot.Gold}G") : "") +
                          (rerolls > 0 ? Lang.F($" · 리롤 {rerolls}회") : "");
                    // 이 이벤트를 전에 골랐을 때 실제로 늘어난 전투력으로 예측을 고친다(높게만 잡던 것, 사용자 지적).
                    var (factor, feedback) = EventFeedback.Correction(card.TemplateId, IsShop, snapshot.Day, ev.Expected);
                    rawGains[option.Card] = ev.Expected;
                    var expected = ev.Expected > 0 ? ev.Expected * factor : ev.Expected;
                    var evText = Lang.F($"기대 전투력 {(expected >= 0 ? "+" : "−")}{Math.Abs(expected):0} ({how})") + (feedback is null ? "" : $" · {feedback}");
                    // 고르는 즉시 같이 받는 것(골드 · 경험치 · 아이템 …). 기록 보정은 카드 부분에만.
                    if (valuer.Immediate(eventEntry, card.Tier, cardName) is { } extra)
                    {
                        expected += extra.Gain;
                        if (extra.Text.Length > 0)
                            evText += Lang.F($" · 바로 받는 것 {(extra.Gain >= 0 ? "+" : "−")}{Math.Abs(extra.Gain):0}({extra.Text})");
                    }
                    // 이곳에 들르는 것이 퀘스트인 아이템(우상 3단계 "조시마 방문").
                    foreach (var q in quests.Where(q => q.Gain > 0 && VisitAdvances(q.Quest, eventEntry.Id)))
                    {
                        expected += q.Gain;
                        evText += Lang.F($" · {cardName(q.Card.DisplayName)} 퀘스트 완료(+{q.Gain:0})");
                    }
                    // 비싸게 사 주는 상인: 보관함에 노는(목표 빌드 재료가 아닌) 아이템을 팔면 더 받는 골드.
                    var sellable = snapshot.Stash.Where(c => c.IsItem && (_targetPull?.Invoke(c).Item1 ?? 0) <= 0)
                        .Select(c => (Card: c, Bonus: MerchantTrade.SellBonus(eventEntry, c))).Where(x => x.Bonus > 0).ToList();
                    if (sellable.Count > 0)
                    {
                        var bonus = sellable.Sum(x => x.Bonus);
                        expected += valuer.GoldValue(bonus);
                        evText += Lang.F($" · 여기서 팔면 +{bonus}G 더 받음({string.Join(", ", sellable.Take(3).Select(x => cardName(x.Card.DisplayName)))}{(sellable.Count > 3 ? " …" : "")})");
                    }
                    var bestText = "";
                    if (ev.Best.Count > 0)
                        bestText = (ev.Pick <= 1 ? Lang.T("운 좋으면: ") : Lang.T("나오면 좋은 것: ")) + string.Join(", ", ev.Best.Select(b =>
                            $"{cardName(b.Entry.Name)} {(b.Value >= 0 ? "+" : "−")}{Math.Abs(b.Value):0}"));
                    eventDetails[option.Card] = bestText;
                    // 빌드 맞춤: 나올 수 있는 아이템이 지금 가는 빌드의 핵심 · 지원 카드면 그 확률만큼 더한다(전투력만 보면 당장 약한 빌드 재료를 놓친다). 많아야: MerchantFit.
                    double fit = 0, fitChance = 0;
                    var fitBuilds = new Dictionary<string, double>();
                    if (_buildFit is not null)
                        foreach (var o in offered.Where(o => o.Entry.Type == "Item"))
                        {
                            // 살 골드가 없으면 빌드 재료가 나와도 소용없고 시간만 쓴다: 0골드에 미텔이 재료 확률만으로 +2.7점, 1순위였다
                            // (사용자 "돈 없는데 상점 추천 하는건 뭐냐" · "하루 날아가잖아").
                            if (IsPaid(eventEntry) && valuer.ShopPrice(eventEntry, o.Entry, o.Tier) > snapshot.Gold)
                                continue;
                            var (v, b) = _buildFit(o.Entry.Name);
                            if (v <= 0)
                                continue;
                            var chance = Math.Min(1, o.Chance);
                            fit += chance * v;
                            fitChance += chance;
                            if (b is not null)
                                fitBuilds[b] = fitBuilds.GetValueOrDefault(b) + chance * v;
                        }
                    // 확률(보일 확률, 보이는 개수까지 반영됨)은 겹치므로: 하나라도 나올 확률 × 나오면 평균 가치.
                    if (fitChance > 0)
                        fit = MerchantFit(snapshot.Day, Math.Min(1, fitChance), fit / fitChance, snapshot.Gold, IsPaid(eventEntry) ? _coreReserve : 0);
                    if (fit >= 0.05 && fitBuilds.Count > 0)
                        evText += Lang.F($" · 빌드 맞춤 +{fit:0.0} ({string.Join(", ", fitBuilds.OrderByDescending(k => k.Value).Take(2).Select(k => k.Key.Split(" (")[0]))} 재료 나올 확률 {Math.Min(1, fitChance):P0})");
                    // 빌드가 아직 애매하면 공짜 빙결 아이템으로 빙결 빌드가 열릴 수 있다(사용자 "애매 할 때는 냉동고로 템 받아보는 것도 괜찮은데").
                    if (OpensFreeze(eventEntry.Name, snapshot.Day, _planChance))
                    {
                        fit += 0.6;
                        evText += Lang.T(" · 빌드가 애매할 때 빙결 빌드가 열릴 수 있음 +0.6점");
                    }
                    var broke = IsPaid(eventEntry) && offered.Count > 0 && offered.All(o => valuer.ShopPrice(eventEntry, o.Entry, o.Tier) > snapshot.Gold);
                    if (broke)
                        evText += Lang.T(" · 살 골드가 없음 — 시간만 씀");
                    rescored.Add((option, option.Score + PowerScore(expected) + fit, expected, evText, new List<CardInfo>()));
                    continue;
                }
                if (valuer.Pedestal(eventEntry, cardName) is { } pedestal)
                {
                    var pedText = Lang.F($"전투력 {(pedestal.Gain >= 0 ? "+" : "−")}{Math.Abs(pedestal.Gain):0} ({pedestal.Text})");
                    rescored.Add((option, option.Score + PowerScore(pedestal.Gain), pedestal.Gain, pedText, new List<CardInfo>()));
                    continue;
                }
                if (valuer.StatChange(eventEntry) is { } stat)
                {
                    var statText = Lang.F($"전투력 {(stat.Gain >= 0 ? "+" : "−")}{Math.Abs(stat.Gain):0} ({stat.Text})");
                    rescored.Add((option, option.Score + PowerScore(stat.Gain), stat.Gain, statText, new List<CardInfo>()));
                    continue;
                }
            }
            if (!card.IsItem && !card.IsSkill)
            {
                // 하는 일이 없는 것(계속 · 떠나기)은 0, 할 줄 모르는 것은 "모름"으로 남긴다(0 과 섞이지 않게).
                var plain = _simulator.Database.FindById(card.TemplateId) is { } e0 && e0.SelectionContext is null && e0.Behavior is null &&
                            (e0.Abilities is not { ValueKind: JsonValueKind.Object } a0 || !a0.EnumerateObject().Any());
                rescored.Add((option, option.Score, plain ? 0 : null, plain ? Lang.T("바로 얻는 것 없음") : UnknownEffect, new List<CardInfo>()));
                continue;
            }

            // 가진 아이템과 같은 아이템 · 같은 등급이면 사서 합쳐 한 단계 올라간다(칸을 차지하지 않는다).
            if (card.IsItem && (valuer ??= new EventValuer(_simulator, snapshot, board, skills, baseline) { QuestShare = QuestShare }).TransformWorth(card) < 0.5 && MergeUpgrade(board, skills, snapshot.Stash, card, baseline, cardName) is { } merge)
            {
                rescored.Add((option, option.Score + PowerScore(merge.Gain), merge.Gain, merge.Text, new List<CardInfo>()));
                continue;
            }

            BattleResult best;
            var replaces = new List<CardInfo>();
            var spot = "";
            List<CardInfo>? boardWith = null;
            if (card.IsSkill)
            {
                best = _simulator.Run(board, WithSkill(skills, card));
            }
            else
            {
                (best, replaces, var bestBoard) = BestWithItem(board, skills, card);
                // 레벨업으로 늘어난 칸에 이 아이템을 먼저 넣고 남은 칸을 보관함으로 채우는 쪽이 나을 수도 있다.
                if (levelUp)
                {
                    var (_, rawOut, rawWith) = BestWithItem(rawBoard, skills, card);
                    var filled = FillFromStash(rawWith, skills, stashItems.Where(c => !rawWith.Contains(c)).ToList());
                    var alt = _simulator.Run(filled, skills);
                    if (alt.Power > best.Power + 0.5)
                    {
                        best = alt;
                        bestBoard = filled;
                        replaces = rawOut.Concat(board.Where(c => !rawBoard.Contains(c) && !filled.Contains(c))).ToList();
                    }
                }
                boardWith = bestBoard;
                spot = SpotText(bestBoard, card, cardName);
            }

            var gain = best.Power - baseline.Power;
            // 정해진 빌드에 없는 카드에 기댄 몫은 절반만: 물약 빌드에 덤으로 놓은 깨진 병 하나를 보고
            // "무기가 하나면 흡혈"(양보다 질)을 1등으로 추천했다(사용자 "지금 추천 내가 무기가 없는데").
            var leans = false;
            if (card.IsSkill && gain >= 0.5 && _planCard is { } inPlan && board.Where(inPlan).ToList() is { Count: > 0 } core && core.Count < board.Count)
            {
                var solid = Math.Clamp(_simulator.Run(core, WithSkill(skills, card)).Power - _simulator.Run(core, skills).Power, 0, gain);
                leans = solid < 0.5;
                gain = (gain + solid) / 2;
            }
            var inert = card.IsSkill && (_simulator?.Database.FindById(card.TemplateId) ?? _simulator?.Database.Find(card.DisplayName)) is { } skillEntry && EventValuer.Inert(skillEntry);
            // 지금 보드에서 아무 일도 안 하는 스킬(왼손잡이 → 보드에 무기 없음)은 기본 가치를 ⅓만(사용자 "지금 거랑 전혀 상관없는데 평가가 너무 높다").
            var idleSkill = card.IsSkill && best.Power - baseline.Power < 0.5;
            // 조금만 쓰이면 기본 가치도 그만큼만: 불을 안 쓰는 독 보드에서 무지개 물약 하나 때문에(전투력 +1%) 불 스킬이 +150 을 다 받아
            // 1순위였다(사용자 "스킬 고를 때 불 테크로 안가고 불템도 없는데 불 추천하냐").
            var floor = inert ? 0 : idleSkill || leans ? SkillFloor / 3 : SkillFloorFor(best.Power - baseline.Power, baseline.Power);
            if (card.IsSkill)
                gain = floor + Math.Max(0, gain);
            var text = PowerText(baseline, best, replaces, cardName) + spot;
            if (levelUp && !card.IsSkill)
                text += Lang.F($" · 곧 레벨업: {BoardSlots}칸 기준") + (filledText.Length > 0 ? Lang.F($"(늘어난 칸에 보관함 {filledText} 넣은 보드와 비교)") : "");
            if (card.IsSkill)
                text = (best.Power - baseline.Power >= 0.5 ? text : Lang.T("지금 보드에서는 바로 쓰이지 않음")) +
                       (leans ? Lang.T(" · 목표 빌드에 없는 카드에만 듣는 효과라 절반만") : "") + (inert ? Lang.T(" · 효과 없는 표시용 스킬") : Lang.F($" · 스킬 기본 가치 +{floor:0}"));
            // 지금 보드에선 못 써도 며칠 뒤 보드에서 쓰일 스킬(포수 "최대 탄약 +" → 물약 빌드)의 몫.
            if (card.IsSkill && !inert && SkillLater(snapshot, card) is { } later &&
                later.Share * baseline.Power - Math.Max(0, best.Power - baseline.Power) is var more && more >= 1)
            {
                laters[card] = more;
                gain += more;
                text += Lang.F($" · 지난 판 {later.From}~{later.To}일차 보드 {later.Count}개에서 전투력 +{later.Share:P1}({later.Used:P0}에서 쓰임) → 나중 몫 +{more:0}");
                idleSkill = false;
            }
            // 사면 내 아이템 퀘스트가 진행된다(예: 감속 아이템 → 영혼석 2/3 → 3/3). 완료 가치를 남은 개수로 나눠 더한다.
            foreach (var q in quests.Where(q => q.Gain > 0 && PurchaseAdvances(q.Quest, card)))
            {
                var left = Math.Max(1, q.Quest.Target - q.Progress);
                var share = q.Gain / left;
                gain += share;
                text += Lang.F($" · {cardName(q.Card.DisplayName)} 퀘스트 {q.Progress}/{q.Quest.Target}→{q.Progress + 1}/{q.Quest.Target}") +
                        (left == 1 ? Lang.F($" 완료(+{q.Gain:0})") : $" (+{share:0})");
            }
            // 새 퀘스트 아이템: 깨기 전엔 약하니, 깼을 때 세지는 만큼을 깰 가망만큼만 더한다(사용자 "우상은 퀘스트를 깨야 쎄져").
            if (card.IsItem && NewQuestWorth(snapshot, board, skills, card) is { } prospect && prospect.Worth >= 1)
            {
                gain += prospect.Worth;
                text += Lang.F($" · 퀘스트를 깨면 +{prospect.Gain:0}(깰 가망 {prospect.Chance:P0}) → +{prospect.Worth:0}");
            }
            if (card.IsSkill && (valuer ??= new EventValuer(_simulator!, snapshot, board, skills, baseline) { QuestShare = QuestShare }).DailyItemWorth(card) is var dailyItem && dailyItem >= 1)
            {
                gain += dailyItem;
                text += Lang.F($" · 날마다 아이템 하나(쓰거나 팔기) +{dailyItem:0}");
            }
            // 촉매 · 납을 주는 아이템(막자사발, 레토르트 …): 앞으로 받을 것의 몫.
            var gifts = (valuer ??= new EventValuer(_simulator!, snapshot, board, skills, baseline) { QuestShare = QuestShare }).GiverWorth(card);
            // 돈 내고 사는 것이면 매일 받는 몫이 되파는 값보다 커야 친다. 이미 가진 것과 합치면 매일 몫은 처음부터 0이다.
            if (card.IsItem && gifts > 0 && !snapshot.SelectionIsFree && snapshot.State != "Loot" &&
                !snapshot.Stash.Concat(board).Any(c => c.TemplateId == card.TemplateId))
                gifts = PaidGifts(gifts, valuer.GiverWorth(card, owned: true), valuer.SellWorth(card));
            if (gifts >= 1)
            {
                gain += gifts;
                text += Lang.F($" · 촉매 · 납을 줌 +{gifts:0}");
            }
            // 앞으로 들어올 아이템과의 시너지(예: 주입된 팔 보호구 + 나중에 독 아이템).
            if (boardWith is not null && FuturePotential(snapshot, board, skills, card, boardWith, best.Power - baseline.Power, cardName) is { } future)
            {
                gain += future.Value;
                text += future.Text;
            }
            // 솥처럼 종류 수만큼 세지는 카드가 보드에 있으면 새 종류를 가져오는 몫(사용자 "솥빌드는 타입이 여러가지여야 해").
            if (card.IsItem && boardWith is not null && TypeGrowth(board, skills, boardWith, best.Power - baseline.Power) is { } kindsLater)
            {
                gain += kindsLater.Value;
                text += Lang.F($" · 새 종류 {kindsLater.New}개, {cardName(kindsLater.Counter)} 등급이 오르면 +{kindsLater.Value:0}");
            }
            // 촉매 · 시약: 사서 바로 쓰는 값보다 바꿔서 얻는 값이 크면 그쪽으로 본다(사용자 "막은 촉매로 시약을 변화시킬 수 있는데").
            if (card.IsItem && (valuer ??= new EventValuer(_simulator!, snapshot, board, skills, baseline) { QuestShare = QuestShare }).TransformWorth(card) is var changed && changed > Math.Max(0, gain))
            {
                gain = changed;
                transforms.Add(card);
                text = Lang.F($"변화시켜 쓰면 기대 전투력 +{changed:0} (보드에 놓는 것보다 나음)");
            }
            // 안 쓸 물건(목표 재료도, 바꿔 쓸 시약도 아님)이 차지한 칸은 비울 수 있는 자리로 친다.
            bool Junk(CardInfo c) => (_targetPull?.Invoke(c).Item1 ?? 0) < 0.5 && valuer!.TransformWorth(c) < 50 && valuer.DailySkillWorth(c) < 50 && valuer.GiverWorth(c, owned: true) < 50;
            // 매일 스킬을 주는 것(비밀의 책): 보관함에 자리가 있으면 거기 두는 값으로. 전에는 보드에 끼운 값(-31점)만 봤다.
            if (card.IsItem && valuer.DailySkillWorth(card) is var daily && daily > Math.Max(0, gain) &&
                StashSlots - snapshot.Stash.Where(c => c.IsItem && !Junk(c)).Sum(c => Width(c.Size)) >= Width(card.Size))
            {
                gain = daily;
                transforms.Add(card);
                text = Lang.F($"보관함에 두면 매일 스킬 하나 → 기대 전투력 +{daily:0}");
            }
            // 촉매 · 납을 주는 것(증류기 …)도 보관함에 두면 된다(사용자 "공간을 확보 해놔야 증류기 같은 납 촉매 주는걸 사놓지").
            // 배치에 안 들어가면 납의 몫(+200)까지 0점이 되던 것은 StashWorth 로 남긴다.
            var giftsFit = card.IsItem && gifts >= 1 &&
                StashSlots - snapshot.Stash.Where(c => c.IsItem && !Junk(c)).Sum(c => Width(c.Size)) >= Width(card.Size);
            if (giftsFit)
                stashWorth[card] = gifts;
            if (giftsFit && gifts > Math.Max(0, gain))
            {
                gain = gifts;
                transforms.Add(card);
                text = Lang.F($"보관함에 두고 촉매 · 납을 받음 → 기대 전투력 +{gifts:0}");
            }
            // 공짜(전리품 · 이벤트 선물)면 보드에 못 써도 팔아서 골드로 남는다: 예전엔 금괴도 −1.4점 "사지 마세요"였다.
            if (card.IsItem && (snapshot.SelectionIsFree || snapshot.State == "Loot") && valuer.SellWorth(card) is var sold && sold > 0)
            {
                freeWorth[card] = sold;
                if (sold > gain)
                {
                    gain = sold;
                    transforms.Remove(card);
                    text = Lang.F($"공짜 — 보드엔 안 쓰고 팔면 골드로 전투력 +{sold:0} 몫");
                }
            }
            // 가이드 빌드 가산점: 지금 보드에서 안 쓰이는 스킬이면 그 빌드로 갈 때만 쓸모 있으니 30%만.
            var score = (idleSkill ? option.Score * 0.3 : option.Score) + PowerScore(gain);
            if (card.IsSkill && WantedSkillBonus(card, snapshot.Day, snapshot.Skills) is > 0 and var wanted)
            {
                score += wanted;
                text += Lang.F($" · 웬만하면 집는 스킬 +{wanted:0.0}");
            }
            var (pull, pullBuild) = _targetPull?.Invoke(card) ?? (0, null);
            var collect = snapshot.SelectionIsFree || snapshot.State == "Loot" || CollectNow(snapshot.Day, snapshot.Gold, card.BuyPrice ?? 0);
            if (!card.IsSkill && gain < -0.5 && pull >= 0.5 && collect)
            {
                // 지금은 약해져도 목표 빌드 재료: 보관함에 모아 두면 지금 전투력은 그대로(0)이고 빌드는 가까워진다.
                text += Lang.F($" · 지금 보드엔 안 맞지만 목표 빌드 {pullBuild} 재료 — 보관함에 모아 두기 (+{pull:0.0})");
                score = pull;
            }
            else if (!card.IsSkill && gain < -0.5)
            {
                text += Lang.T(" · 어디에 넣어도 지금 보드보다 약해짐 — 사지 마세요");
                // 가이드 빌드 가산점(핵심 · 초반 아이템 …)이 커도 지금 싸움에서 약해지면 추천하지 않는다(목표는 이기기).
                score = Math.Min(score, PowerScore(gain));
            }
            else if (!card.IsSkill && pull > 0)
            {
                text += Lang.F($" · 목표 빌드 {pullBuild} 재료 +{pull:0.0}");
                score += pull;
            }
            pulls[card] = collect ? pull : 0;
            rescored.Add((option, score, gain, text, replaces));
        }

        // 골드가 모자라 못 고르는 것(소원의 분수 22G · 가진 돈 12G)은 맨 뒤로: 예전엔 전투력만 보고 1순위로 추천했다(사용자 지적).
        var ordered = rescored.OrderByDescending(r => r.Advice.Affordable).ThenByDescending(r => r.Score).ToList();
        var top = ordered.Count > 0 ? ordered[0].Score : 0;
        return ordered
            .Select((r, i) => new OptionAdvice
            {
                Card = r.Advice.Card,
                Score = Math.Round(r.Score, 2),
                Rank = i + 1,
                // 건너뛸 수 없는 선택(이벤트처럼 나가기 없음)이면 "패스"는 없다: 1위는 추천, 나머지 낮은 것은 "낮음".
                Verdict = !r.Advice.Affordable ? OptionVerdict.Low
                    : !snapshot.CanExit
                    ? (i == 0 ? OptionVerdict.Best : Verdict(r.Score, false) is var v && v == OptionVerdict.Skip ? OptionVerdict.Low : v)
                    : Verdict(r.Score, i == 0 && top > 0),
                BestBuild = r.Advice.BestBuild,
                Affordable = r.Advice.Affordable,
                // 전투 이유를 맨 앞에. "가이드에 없는 카드"는 전투력이 있으면 뺀다(헷갈림).
                IsGuess = r.Gain is not null ? false : r.Advice.IsGuess,
                Reasons = (!r.Advice.Affordable ? new[] { Lang.F($"골드 부족 — {r.Advice.Card.BuyPrice}G 필요, 가진 돈 {snapshot.Gold}G") } : Array.Empty<string>())
                    .Concat(r.Text.Length > 0 ? new[] { r.Text } : Array.Empty<string>())
                    .Concat(r.Text.Length > 0
                        ? r.Advice.Reasons.Where(x => x != Lang.T("가이드에 없는 카드") && x != Lang.T("이름으로는 판단할 근거가 없음"))
                        : r.Advice.Reasons)
                    .ToList(),
                PowerGain = r.Gain,
                PredictedRaw = rawGains.TryGetValue(r.Advice.Card, out var raw) ? raw : null,
                TargetPull = pulls.TryGetValue(r.Advice.Card, out var tp) ? tp : 0,
                ForTransform = transforms.Contains(r.Advice.Card),
                FreeWorth = freeWorth.GetValueOrDefault(r.Advice.Card),
                StashWorth = stashWorth.GetValueOrDefault(r.Advice.Card),
                LaterGain = laters.GetValueOrDefault(r.Advice.Card),
                Details = details.TryGetValue(r.Advice.Card, out var d) ? d
                    : eventDetails.TryGetValue(r.Advice.Card, out var ed) ? ed : "",
                Replaces = r.Replaces,
                Offers = offers.TryGetValue(r.Advice.Card, out var of) ? of : Array.Empty<LikelyItem>(),
                Loot = loots.TryGetValue(r.Advice.Card, out var l) ? l.Card : null,
                LootValue = loots.TryGetValue(r.Advice.Card, out var lv) ? lv.Value : 0,
                LootExpected = loots.TryGetValue(r.Advice.Card, out var le) ? le.Expected : 0,
                LootChance = loots.TryGetValue(r.Advice.Card, out var lc) ? lc.Chance : 0,
                LootKinds = loots.TryGetValue(r.Advice.Card, out var lk) ? lk.Kinds : 0,
                NextLoot = nextLoots.TryGetValue(r.Advice.Card, out var nl) ? nl : null,
                Fight = fights.TryGetValue(r.Advice.Card, out var fg) ? fg : r.Advice.Fight,
            })
            .ToList();
    }

    /// <summary>
    /// 받침대(예술가 · 스털링 · 제단) 화면: 고를 카드가 없고 내 아이템 하나를 올려야 한다.
    /// 올릴 수 있는 아이템마다 전투력 변화를 계산해 선택지처럼 순위를 매긴다(게임 화면 배지도 내 카드 위에 뜬다).
    /// </summary>
    /// <summary>사야 하는 선택(상인): SelectionContext.Rules.SelectionIsFree 가 false.</summary>
    private static bool IsPaid(CardEntry entry) =>
        entry.SelectionContext is { ValueKind: JsonValueKind.Object } c && c.TryGetProperty("Rules", out var r) &&
        r.ValueKind == JsonValueKind.Object && r.TryGetProperty("SelectionIsFree", out var f) && f.ValueKind == JsonValueKind.False;

    /// <summary>앞으로 들어올 아이템이 상점에 나와 손에 들어올 확률(어림).</summary>
    private const double FutureChance = 0.5;

    /// <summary>
    /// 보드에 서로 다른 종류 수만큼 세지는 카드(솥 …)가 있고 새 보드에 없던 종류가 생기면, 그 카드가 한 등급 올랐을 때 더 벌어지는 이득 × FutureChance.
    /// 지금 등급에서의 이득은 시뮬이 이미 세므로 그보다 커지는 만큼만.
    /// </summary>
    private (double Value, int New, string Counter)? TypeGrowth(List<CardInfo> board, List<CardInfo> skills, List<CardInfo> boardWith, double gainNow)
    {
        var db = _simulator!.Database;
        CardEntry? Entry(CardInfo c) => db.FindById(c.TemplateId) ?? db.Find(c.DisplayName);
        var counter = board.FirstOrDefault(c => boardWith.Contains(c) && CountsTypes(c, db));
        if (counter is null || Entry(counter) is not { } entry)
            return null;
        var at = Array.IndexOf(CardEntry.TierOrder, counter.Tier ?? "Bronze");
        if (at < 0 || at + 1 >= CardEntry.TierOrder.Length || !entry.Tiers.ContainsKey(CardEntry.TierOrder[at + 1]))
            return null;
        HashSet<string> Types(List<CardInfo> cards) => cards.Where(c => c != counter).SelectMany(c => TypesOf(c, db)).ToHashSet();
        var added = Types(boardWith).Except(Types(board)).Count();
        if (added == 0)
            return null;
        var better = System.Text.Json.JsonSerializer.Deserialize<CardInfo>(System.Text.Json.JsonSerializer.Serialize(counter))!;
        better.LiveBonus = counter.LiveBonus is null ? null : new Dictionary<string, double>(counter.LiveBonus);
        better.Tier = CardEntry.TierOrder[at + 1];
        double Power(List<CardInfo> cards) => _simulator.Run(cards.Select(c => c == counter ? better : c), skills).Power;
        var before = Power(board);
        var value = Math.Clamp(Power(boardWith) - before - Math.Max(0, gainNow), 0, Math.Max(100, before * 0.25)) * FutureChance;
        return value < 1 ? null : (value, added, counter.DisplayName);
    }

    /// <summary>
    /// 이 아이템이 "~를 참조"하는 종류(숨은 태그 XReference: 독 · 화상 · 극대화 …)의 아이템이 나중에 들어오면 얼마나 더 세지는지.
    /// 내 영웅 상점에 나올 수 있는 그 종류 아이템 몇 개를 골라, (보드+이것+그것) − (보드+그것)이 지금 이득보다 큰 만큼을 평균한다.
    /// </summary>
    private (double Value, string Text)? FuturePotential(GameSnapshot snapshot, List<CardInfo> board, List<CardInfo> skills,
        CardInfo card, List<CardInfo> boardWith, double gainNow, Func<string, string> cardName)
    {
        var db = _simulator!.Database;
        var entry = db.FindById(card.TemplateId) ?? db.Find(card.DisplayName);
        if (entry is null)
            return null;
        var kinds = entry.AllTags.Where(t => t.EndsWith("Reference", StringComparison.Ordinal))
            .Select(t => t[..^"Reference".Length]).Where(k => k is not ("Damage" or "Weapon")).ToHashSet();
        if (kinds.Count == 0)
            return null;
        var hero = snapshot.Hero ?? "";
        var owned = board.Concat(snapshot.Stash).Select(c => c.TemplateId).ToHashSet();
        var pool = db.All
            .Where(e => e.Type == "Item" && e.StartingTier is "Bronze" or "Silver" or "Gold" && e.Id != entry.Id && !owned.Contains(e.Id) &&
                        (e.Heroes.Contains(hero) || e.Heroes.Contains("Common")) && e.AllTags.Any(kinds.Contains))
            .OrderBy(e => e.Id)
            .ToList();
        if (pool.Count == 0)
            return null;
        if (pool.Count > 8)
        {
            var step = pool.Count / 8.0;
            pool = Enumerable.Range(0, 8).Select(i => pool[(int)(i * step)]).ToList();
        }
        var extras = new List<(CardEntry Entry, double Extra)>();
        var basePower = _simulator.Run(board, skills).Power;
        foreach (var e in pool)
        {
            var future = new CardInfo { TemplateId = e.Id, Name = e.Name, InternalName = e.Name, Type = "Item", Tier = e.StartingTier, Size = e.Size };
            var without = BestWithItem(board, skills, future).Result.Power;
            var with = BestWithItem(boardWith, skills, future).Result.Power;
            // 지금 이득이 음수면 0으로 본다: 그것이 들어올 때 이 아이템이 밀려나면(with == without) 덤도 0이어야 한다.
            // 시뮬이 폭주하는 후보(자기 증폭 — 예: 힘 물약 + 에테르기 도관 +656744) 하나가 평균을 망치지 않게
            // 덤은 지금 보드 전투력의 25% 까지만.
            extras.Add((e, Math.Clamp(with - without - Math.Max(0, gainNow), 0, Math.Max(100, basePower * 0.25))));
        }
        var value = extras.Average(x => x.Extra) * FutureChance;
        if (value < 1)
            return null;
        var top = extras.MaxBy(x => x.Extra);
        var kindText = string.Join("·", kinds.Select(KindName));
        return (value, Lang.F($" · 나중에 {kindText} 아이템이 들어오면 +{value:0}(평균 × {FutureChance:P0}, 예: {cardName(top.Entry.Name)} +{top.Extra:0})"));
    }

    /// <summary>
    /// 전투력 변화를 점수로. 손해는 깎지 않고 그대로 반영한다(전엔 −5점에서 잘려서, 넣으면 −6928 인 아이템도
    /// 가이드 점수 덕에 "추천"으로 남았다). 이득도 손해도 전투력 100 = 1점.
    /// </summary>
    private static double PowerScore(double gain) => gain / PowerPerPoint;

    private static string KindName(string kind) => kind switch
    {
        "Poison" => Lang.T("독"), "Burn" => Lang.T("화상"), "Crit" => Lang.T("극대화"), "Freeze" => Lang.T("빙결"), "Slow" => Lang.T("감속"), "Haste" => Lang.T("가속"),
        "Shield" => Lang.T("보호막"), "Heal" => Lang.T("회복"), "Regen" => Lang.T("재생"), "Charge" => Lang.T("충전"), "Lifesteal" => Lang.T("흡혈"), "Ammo" => Lang.T("탄약"),
        "Flying" => Lang.T("비행"), "Multicast" => Lang.T("다중 발동"), "Weapon" => Lang.T("무기"), "Potion" => Lang.T("물약"), "Damage" => Lang.T("피해"), "Reagent" => Lang.T("시약"),
        "Tool" => Lang.T("도구"), "Relic" => Lang.T("유물"), "Friend" => Lang.T("친구"), "Property" => Lang.T("부동산"), "Aquatic" => Lang.T("수생"), "Rage" or "Enrage" => Lang.T("격노"),
        "Cooldown" => Lang.T("재사용 대기"), "Tempo" => Lang.T("템포"), _ => kind,
    };

    /// <summary>
    /// 상점 리롤 점수: 지금 상인이 새로 보여 줄 묶음의 기대 전투력(시뮬레이션) vs 지금 보이는 것 중 살 수 있는 가장 좋은 것.
    /// 예전엔 리롤을 따로 평가하지 않아 "패스"만 보이는 상점에서도 아무 말이 없었다(사용자 요청).
    /// </summary>
    private readonly HashSet<string> _shopSeen = new();
    private string? _shopVisit;

    /// <summary>껌볼 뽑기에서 실제로 받는 몫: 보관함이 꽉 차면 골드만 나가고 안 들어온다(53판 9일차, 다섯 번에 5골드. 51판 마지막 날에도).</summary>
    internal static double GumballShare(string name, GameSnapshot snapshot)
    {
        if (!name.StartsWith("Get ", StringComparison.Ordinal) || !name.Contains("Gumball", StringComparison.Ordinal))
            return 1;
        var free = StashSlots - snapshot.Stash.Where(c => c.IsItem).Sum(c => Width(c.Size));
        return Math.Clamp(free / (name.Contains('5') && name.Contains("Gumballs", StringComparison.Ordinal) ? 5.0 : 1.0), 0, 1);
    }

    /// <summary>몬스터 싸움 점수: 져도 명망은 안 깎이고 골드 · 경험치를 일부 받는다 → 이긴 몫은 확률로, 진 몫은 LossShare 만큼.
    /// 진 3번만 보고(12-23) 다 받는다고 쳐서, 53판 7일차에 진다고 본 폭력배(5골드 · 경험치 4)를 1순위로 골라 지고 경험치 1 을 받았다.</summary>
    internal static double MonsterFightScore(double winChance, double winScore, double reward, double lossShare) =>
        winChance * (reward + winScore) + (1 - winChance) * lossShare * reward;

    /// <summary>졌을 때 받는 보상의 몫: 상대를 많이 깎았을수록 크다. 진 31판(12-23~25)에서 골드 평균 62% · 경험치 55%, 폭력배에게 크게 진 다섯 번은 경험치 0~25%.
    /// 내가 이기는 데 드는 시각에 견줘 버티는 시각 × 0.7 이 기록과 가장 가까웠다(제곱 오차 0.28 → 0.06). 이긴 565판은 다 받았다.</summary>
    internal static double LossShare(double? myKill, double? theirKill) =>
        0.7 * Math.Clamp((theirKill ?? FightForecast.Horizon) / Math.Max(1, myKill ?? FightForecast.Horizon), 0, 1);

    /// <summary>리롤하면 버리게 되는 가장 좋은 것의 값(추천 점수를 전투력으로, 값은 뺀다).</summary>
    internal static double KeepFloor(IEnumerable<(double Score, double Price)> shown) =>
        shown.Select(o => o.Score * PowerPerPoint - o.Price).Append(0).Max();

    private const double SkillRerollShare = 0.7;

    /// <summary>리롤되는 상인인지(기록 보정에서 상인과 그 밖의 이벤트를 따로 본다).</summary>
    public bool IsShop(string id) => _isShop.TryGetValue(id, out var known) ? known : _isShop[id] =
        _simulator?.Database.FindById(id)?.SelectionContext is { ValueKind: System.Text.Json.JsonValueKind.Object } context &&
        System.Text.RegularExpressions.Regex.IsMatch(context.GetRawText(), "\"TotalAllowedRerolls\"\\s*:\\s*[1-9]");

    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, bool> _isShop = new();

    /// <summary>
    /// 사고 리롤해도 골드가 넉넉하면(가장 비싼 골드 등급 큰 아이템 24골드) 사는 것과 리롤은 둘 다 할 수 있다: 먼저 산다.
    /// 12-24 13판 13일차에 63 · 66골드를 쥐고 룬 단검(16골드, +2.4 · +7.4)을 두 번 두고 리롤해 빈손으로 나갔다.
    /// </summary>
    internal static bool RichEnoughToBuyFirst(double score, int gold, int price, int rerollCost) =>
        score >= 1.5 && gold - price - rerollCost >= 24;

    /// <summary>
    /// 이길 확률을 4%p 이상 올리는 것은, 사고도 리롤할 골드가 남으면 리롤보다 먼저 산다. 지난 자동 진행에서 그런 것을 두고 돌린 14번이
    /// 모두 그냥 산 것보다 못했다(1~3일차 평균 +8.4%p 를 두고 돌려 +2.4%p). 2~4%p 는 돌린 쪽이 오히려 나아 그대로 둔다(12-25).
    /// </summary>
    internal static bool OddsBeforeReroll(double oddsGain, double score, int gold, int price, int rerollCost) =>
        oddsGain >= OddsBuyFirst && score > 0.5 && gold - price >= rerollCost;
    internal const double OddsBuyFirst = 0.04;

    /// <summary>
    /// 리롤한 뒤 살 수 있는 것이 거의 안 나온다: 돈이 모자랄 때(리롤 뒤 12골드 미만)만 막는다. 골드가 넉넉하면 확률이 낮아도 기대 이득이 남으면 돌린다:
    /// 12-24 30판 11~13일차에 54~107골드를 쥐고 살 것 없는 상점 다섯 곳에서 2~3골드 리롤을 한 번도 안 하고 나갔다.
    /// 24골드로 두던 때는 23판에서 14번, 12~24골드가 남는데 2골드 남짓 리롤을 막았다. 리롤 891번 기록에서 15~24골드가 남은 리롤은
    /// 5일차부터 이길 확률을 평균 2%p 올렸다(24골드 넘게 남은 리롤보다 낮지 않다).
    /// </summary>
    internal static bool TooPoorToReroll(int gold, int cost, double buyChance) => gold - cost < 12 && buyChance < 0.25;

    /// <summary>스킬 기본 가치: 전투력을 3% 넘게 올리면 다(150), 그 아래는 올리는 만큼(최소 ⅓).</summary>
    internal static double SkillFloorFor(double gain, double power) => SkillFloor * (1 + 2 * Math.Clamp(gain / Math.Max(1, power * 0.03), 0, 1)) / 3;

    /// <summary>냉동고: 7일차까지, 목표 빌드 가능성이 70% 아래일 때.</summary>
    internal static bool OpensFreeze(string? name, int day, double planChance) =>
        name?.StartsWith("Freezer", StringComparison.Ordinal) == true && day <= 7 && planChance < 0.7;

    private RerollAdvice? AdviseReroll(GameSnapshot snapshot, IReadOnlyList<OptionAdvice> options)
    {
        if (_simulator is null || snapshot.InCombat || snapshot.RerollCost is not int cost || snapshot.RerollsRemaining is <= 0 ||
            snapshot.Selection.Count == 0 || _simulator.Database.FindById(snapshot.EncounterId) is not { SelectionContext: not null } merchant)
            return null;
        var gold = snapshot.Gold;
        if (gold < cost)
            return null;
        var tier = snapshot.Selection.Where(c => c.Tier is not null).GroupBy(c => c.Tier).OrderByDescending(g => g.Count()).Select(g => g.Key).FirstOrDefault();
        var board = snapshot.Board.Where(c => c.IsItem).OrderBy(c => c.Socket ?? 99).ToList();
        var baseline = _simulator.Run(board, snapshot.Skills);
        var valuer = new EventValuer(_simulator, snapshot, board, snapshot.Skills, baseline);
        // 이번 상점 방문(같은 날 · 시간 · 상인)에서 본 카드는 리롤해도 다시 안 나온다(사용자 "이미 나왔던 건 안 나오니까").
        var visit = $"{snapshot.Day}|{snapshot.Hour}|{snapshot.EncounterId}";
        lock (_shopSeen)
        {
            if (_shopVisit != visit)
            {
                _shopVisit = visit;
                _shopSeen.Clear();
            }
            foreach (var id in snapshot.Selection.Select(c => c.TemplateId).OfType<string>())
                _shopSeen.Add(id);
            valuer.Exclude = new HashSet<string>(_shopSeen);
        }
        var left = snapshot.RerollsRemaining;
        if (valuer.RerollExpected(merchant, tier, gold - cost, (left ?? 1) - 1, cost, snapshot.SelectionIsFree) is not { } expected)
            return null;
        // 양쪽을 같은 셈으로: 지금 것도 골드가 되는 만큼 여러 개 사고 가격의 값을 뺀다. 리롤 쪽은 리롤에 쓰는 골드의 값을 뺀다.
        var current = valuer.ShownValue(options.Where(o => o.PowerGain is not null).Select(o => (o.Card, o.PowerGain!.Value)), gold,
            snapshot.CanSelectMultiple, snapshot.SelectionIsFree);
        // 스킬 상점은 후보 평균이 실제보다 높게 나온다: 리롤 37번에서 예상 최고 507 → 실제 350(12-23). 좋은 스킬을 두고 자꾸 리롤했다.
        if (snapshot.Selection.All(c => c.IsSkill))
            expected *= SkillRerollShare;
        expected -= valuer.RerollPrice(cost);
        // 추천 점수(승률 · 퀘스트까지 친 값)가 전투력 변화보다 높으면 그 점수로 친다. 전투력만 보면 8점짜리 스킬을 5점으로 치고
        // 리롤해 1.2점짜리를 받았다(12-23). 기록 85번에서 3점 넘는 것을 버린 리롤 16번은 평균이 손해였다(6점 이상: 11.0 → 5.3).
        current = Math.Max(current, KeepFloor(options.Where(o => o.Affordable).Select(o => (o.Score, snapshot.SelectionIsFree || o.Card.IsSkill ? 0 : valuer.RerollPrice(o.Card.BuyPrice ?? 0)))));
        // 목표 빌드 재료는 지금 보드를 약하게 해도 모을 값이 있다. 예전엔 전투력 변화(−757)만 봐서 0 으로 치고,
        // 추천 1순위인 핵심(묘비석 · 물약 증류소 · 끓는 플라스크)을 두고 리롤해 날렸다(12-23, 7일 동안 핵심 2/11 그대로).
        var buyFirst = false;
        if (!snapshot.SelectionIsFree)
            foreach (var o in options.Where(o => o.Card.IsItem && o.Affordable && o.Score > 0))
            {
                buyFirst |= o.Card.BuyPrice is { } cardPrice && (RichEnoughToBuyFirst(o.Score, gold, cardPrice, cost) || OddsBeforeReroll(o.OddsGain, o.Score, gold, cardPrice, cost));
                var pull = _targetPull?.Invoke(o.Card).Pull ?? 0;
                if (pull <= 0)
                    continue;
                var price = o.Card.BuyPrice ?? 0;
                current = Math.Max(current, pull * PowerPerPoint - valuer.RerollPrice(price));
                // 사고도 리롤할 골드가 남으면 먼저 산다(리롤하면 사라진다).
                buyFirst |= pull >= 0.5 && gold - price >= cost;
            }
        // 돌리고 나면 살 수 있는 것이 거의 안 나오는 골드면 권하지 않는다.
        if (!snapshot.SelectionIsFree && TooPoorToReroll(gold, cost, valuer.RerollOdds.Buy))
            expected = Math.Min(expected, -1);
        // 리롤하면 나올 수 있는 것(볼 확률 순, 같으면 이득 순): 리롤 버튼 옆 그림 줄.
        var offers = valuer.RerollOffers
            .Where(o => snapshot.SelectionIsFree || valuer.ShopPrice(merchant, o.Entry, o.Tier) <= gold - cost) // 리롤하고 남은 골드로 못 사는 것은 보여 주지 않는다.
            .Where(o => o.Entry.Type is "Item" or "Skill" && o.Entry.ArtKey is not null && !o.Entry.Name.StartsWith("[DEBUG]", StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(o => Math.Round(o.Chance, 3)).ThenByDescending(o => o.Value).Take(8)
            .Select(o => new LikelyItem(o.Entry.Name, o.Entry.ArtKey, o.Entry.Size ?? "Small", o.Tier ?? o.Entry.StartingTier ?? "Bronze", o.Value, o.Chance))
            .ToList();
        return new RerollAdvice(cost, left, expected, Math.Max(0, current)) { BuyFirst = buyFirst, Offers = offers, PoolSize = valuer.RerollOffers.Count, GoldAfter = gold - cost, BuyChance = valuer.RerollOdds.Buy, MissChance = valuer.RerollOdds.Missed };
    }

    private List<OptionAdvice> PedestalOptions(GameSnapshot snapshot, Func<string, string> cardName)
    {
        var result = new List<OptionAdvice>();
        if (_simulator is null || snapshot.State != "Pedestal" || snapshot.Selection.Count > 0 ||
            _simulator.Database.FindById(snapshot.EncounterId) is not { } entry)
            return result;
        var board = snapshot.Board.Where(c => c.IsItem).OrderBy(c => c.Socket ?? 99).ToList();
        var baseline = _simulator.Run(board, snapshot.Skills);
        var valuer = new EventValuer(_simulator, snapshot, board, snapshot.Skills, baseline);
        if (valuer.PedestalAll(entry, cardName) is not { Count: > 0 } all)
            return result;
        // 과거 상대와 붙여 보기(보드 아이템 · 정해진 결과만): 평균 전투력은 받는 빙결 · 감속 · 파괴를 평균으로만 세서
        // 빛나는(면역) 인챈트처럼 "특정 상대에게 지지 않게 하는" 효과를 낮게 본다(사용자 "적들이 슬로우 얼음 파괴가 다 안 걸리는 게 승률이 올라갈 텐데").
        Action<CardInfo>? mutate = null;
        if (entry.Behavior is { ValueKind: System.Text.Json.JsonValueKind.Object } behavior)
        {
            var kind = behavior.TryGetProperty("$type", out var k) ? k.GetString() : null;
            if (kind == "TPedestalBehaviorEnchant" && behavior.TryGetProperty("Enchantment", out var en) && en.GetString() is { } enchant)
                mutate = c => c.Enchantment = enchant;
            else if (kind == "TPedestalBehaviorUpgrade")
                mutate = c =>
                {
                    var at = Array.IndexOf(CardEntry.TierOrder, c.Tier ?? "Bronze");
                    if (at >= 0 && at + 1 < CardEntry.TierOrder.Length)
                        c.Tier = CardEntry.TierOrder[at + 1];
                };
        }
        var wins = new Dictionary<CardInfo, int>();
        var keep = mutate is null ? null : AnalysisTimer.Measure(Lang.T("받침대 · 과거 상대와 붙여 보기"), () => GauntletWins(_simulator, snapshot, board, Lang.T("지금 보드")));
        if (keep is { } baseWins)
            foreach (var (item, _, _) in all.Where(x => board.Contains(x.Item)))
            {
                var changed = board.Select(c =>
                {
                    if (c != item)
                        return c;
                    var copy = System.Text.Json.JsonSerializer.Deserialize<CardInfo>(System.Text.Json.JsonSerializer.Serialize(c))!;
                    copy.Type ??= c.Type;
                    copy.LiveBonus = c.LiveBonus;
                    mutate!(copy);
                    return copy;
                }).ToList();
                if (AnalysisTimer.Measure(Lang.T("받침대 · 과거 상대와 붙여 보기"), () => GauntletWins(_simulator, snapshot, changed, cardName(item.DisplayName ?? "?"))) is { } w)
                    wins[item] = w.Wins;
            }
        var rank = 0;
        // 이긴 수가 있으면 그걸 먼저(같으면 전투력), 없으면 전투력 순.
        foreach (var (item, gain, text) in all.OrderByDescending(x => wins.TryGetValue(x.Item, out var w) ? w : keep?.Wins ?? 0).ThenByDescending(x => x.Gain))
        {
            rank++;
            var where = board.Contains(item) ? "" : Lang.T(" · 보관함 아이템(보드에 넣었을 때 기준)");
            var winText = keep is { } kw && wins.TryGetValue(item, out var iw) ? Lang.F($" · 과거 상대 {kw.Count}명: {kw.Wins}승 → {iw}승") : "";
            var winGain = keep is { } kw2 && wins.TryGetValue(item, out var iw2) ? iw2 - kw2.Wins : 0;
            result.Add(new OptionAdvice
            {
                Card = item,
                Rank = rank,
                Score = Math.Round(gain / PowerPerPoint + winGain * 2, 1),
                PowerGain = gain,
                Verdict = rank == 1 && (gain > 0.5 || winGain > 0) ? OptionVerdict.Best : gain > 0.5 || winGain > 0 ? OptionVerdict.Good : OptionVerdict.Low,
                Reasons = new[] { Lang.F($"전투력 {(gain >= 0 ? "+" : "−")}{Math.Abs(gain):0}{winText} · {text}{where}") },
            });
        }
        return result;
    }

    /// <summary>아직 안 끝난 아이템 퀘스트와, 끝냈을 때의 전투력 변화.</summary>
    internal sealed record QuestState(CardInfo Card, QuestEntry Quest, int Progress, double Gain);

    /// <summary>
    /// 내 아이템(보드·보관함)의 진행 중 퀘스트. 같은 그룹에서 이미 하나를 끝냈으면 그 그룹은 끝난 것으로 본다.
    /// 완료 가치: 보드 아이템은 그 자리에서, 보관함 아이템은 보드에 넣었을 때 기준.
    /// </summary>
    private List<QuestState> QuestOutlook(GameSnapshot snapshot)
    {
        var result = new List<QuestState>();
        if (_simulator is null)
            return result;
        var board = snapshot.Board.Where(c => c.IsItem).OrderBy(c => c.Socket ?? 99).ToList();
        BattleResult? baseline = null;
        foreach (var card in board.Concat(snapshot.Stash.Where(c => c.IsItem)))
        {
            var quests = ItemQuests.Of(_simulator.Database.FindById(card.TemplateId) ?? _simulator.Database.Find(card.DisplayName));
            if (quests.Count == 0)
                continue;
            baseline ??= _simulator.Run(board, snapshot.Skills);
            foreach (var group in quests.GroupBy(q => q.Group))
            {
                if (group.Any(q => q.Done(card)))
                    continue;
                foreach (var quest in group)
                {
                    var done = ItemQuests.Completed(card, quest);
                    double gain;
                    if (board.Contains(card))
                        gain = _simulator.Run(board.Select(c => c == card ? done : c), snapshot.Skills).Power - baseline.Power;
                    else
                        gain = BestWithItem(board, snapshot.Skills, done).Result.Power - BestWithItem(board, snapshot.Skills, card).Result.Power;
                    // 다음 단계가 전투 중에 저절로 깨지는 것(우상 "독 75 이상")이면 그 보상도 절반은 이어진다고 본다(어림).
                    if (gain > 0 && board.Contains(card) && quests.FirstOrDefault(q => q.Group == quest.Group + 1) is { } next && !next.Done(card) &&
                        next.Trigger.ValueKind == JsonValueKind.Object && Str(next.Trigger, "$type") == "TTriggerOnCardAttributeChanged")
                    {
                        var both = ItemQuests.Completed(done, next);
                        gain += 0.5 * Math.Max(0, _simulator.Run(board.Select(c => c == card ? both : c), snapshot.Skills).Power - baseline.Power - gain);
                    }
                    result.Add(new QuestState(card, quest, quest.Progress(card), gain));
                }
            }
            // 그룹은 순서대로 열린다: 첫 미완료 그룹만 본다.
            if (result.Count > 0 && result[^1].Card == card)
            {
                var first = result.Where(r => r.Card == card).Min(r => r.Quest.Group);
                result.RemoveAll(r => r.Card == card && r.Quest.Group != first);
            }
        }
        return result;
    }

    /// <summary>
    /// 이미 한 단계를 깼고 다음 단계가 남은 아이템은 9일차까지 지킨다. 19판 7일차, 고대인의 무덤이 첫 퀘스트(독)를 깨자마자
    /// 다음 단계(빙결)의 이득이 0 으로 나와 보호가 풀려 6골드에 팔았다(사용자 "고대인의 무덤 퀘스트 깨면 쎄질 가능성 있는데").
    /// </summary>
    internal static bool GrowingQuest(int day, CardInfo card, QuestEntry next) => day <= 9 && next.Group > 0 && !next.Done(card);

    /// <summary>
    /// 못 깬 퀘스트를 아직 지킬 만한지: 9일차까지, 그 뒤로는 한 걸음 남은 것만. 10일차 뒤 보관함의 퀘스트 아이템 88개 중 다시 보드에 오른 것은 10개뿐인데
    /// 평균 두 칸을 막았다(53판 12일차: 웨이스톤 · 우상이 네 칸을 차지해 공짜 전리품 16골드짜리를 두고 갔다).
    /// </summary>
    internal static bool QuestStillOpen(int day, int left) => day <= 9 || left <= 1;

    /// <summary>이 상인 · 이벤트를 고르면 끝나는 퀘스트인지.</summary>
    internal static bool VisitAdvances(QuestEntry quest, string? encounterId) =>
        encounterId is not null && quest.Trigger.ValueKind == JsonValueKind.Object && Str(quest.Trigger, "$type") == "TTriggerOnEncounterSelected" &&
        quest.Trigger.TryGetProperty("Conditions", out var c) && c.ValueKind == JsonValueKind.Object && string.Equals(Str(c, "Id"), encounterId, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// 퀘스트를 깰 가망: 하루에 아이템을 두 개쯤 사고, 그중 맞는 것의 비율은 지금 가진 아이템과 같다고 본다(적어도 15%). 8일차까지 채워야 쓸모가 있다(어림).
    /// </summary>
    internal static double QuestChance(int day, int left, double matchShare) =>
        left <= 0 ? 1 : Math.Clamp(2 * Math.Max(0.15, matchShare) * Math.Max(0, 8 - day) / left, 0, 1);

    /// <summary>새로 얻을 퀘스트 아이템의 앞으로의 몫(첫 단계, 사서 채우는 퀘스트만). 깬 뒤에만 세니 절반으로 친다.</summary>
    private (double Gain, double Chance, double Worth)? NewQuestWorth(GameSnapshot snapshot, List<CardInfo> board, List<CardInfo> skills, CardInfo card)
    {
        var mine = snapshot.Board.Concat(snapshot.Stash).Where(c => c.IsItem).ToList();
        if (_simulator is null || snapshot.Day >= 8 || mine.Any(c => c.TemplateId == card.TemplateId))
            return null;
        var quests = ItemQuests.Of(_simulator.Database.FindById(card.TemplateId) ?? _simulator.Database.Find(card.DisplayName));
        if (quests.Count == 0)
            return null;
        (double Gain, double Chance, double Worth)? best = null;
        double? now = null;
        foreach (var q in quests.Where(q => q.Group == quests[0].Group && !q.Done(card)))
        {
            if (q.Trigger.ValueKind != JsonValueKind.Object || Str(q.Trigger, "$type") != "TTriggerOnCardPurchased")
                continue;
            now ??= BestWithItem(board, skills, card).Result.Power;
            var gain = BestWithItem(board, skills, ItemQuests.Completed(card, q)).Result.Power - now.Value;
            var chance = QuestChance(snapshot.Day, q.Target - q.Progress(card), mine.Count == 0 ? 0 : mine.Count(c => PurchaseAdvances(q, c)) / (double)mine.Count);
            if (gain > 0 && (best is null || 0.5 * gain * chance > best.Value.Worth))
                best = (gain, chance, 0.5 * gain * chance);
        }
        return best;
    }

    /// <summary>이 카드를 사면 퀘스트가 1 오르는지: "아이템을 살 때" 트리거의 조건(종류 · 태그)만 본다.</summary>
    private bool PurchaseAdvances(QuestEntry quest, CardInfo bought)
    {
        if (quest.Trigger.ValueKind != JsonValueKind.Object || Str(quest.Trigger, "$type") != "TTriggerOnCardPurchased")
            return false;
        var entry = _simulator?.Database.FindById(bought.TemplateId) ?? _simulator?.Database.Find(bought.DisplayName);
        var tags = new HashSet<string>(bought.Tags.Concat(entry?.AllTags ?? Array.Empty<string>()), StringComparer.OrdinalIgnoreCase);
        if (!quest.Trigger.TryGetProperty("Subject", out var subject) || subject.ValueKind != JsonValueKind.Object ||
            !subject.TryGetProperty("Conditions", out var cond) || cond.ValueKind != JsonValueKind.Object)
            return bought.IsItem;
        return QuestCondition(cond, bought, tags);
    }

    private static string? Str(JsonElement e, string p) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(p, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private static bool QuestCondition(JsonElement c, CardInfo card, HashSet<string> tags)
    {
        var isNot = c.TryGetProperty("IsNot", out var n) && n.ValueKind == JsonValueKind.True;
        bool result;
        switch (Str(c, "$type"))
        {
            case "TCardConditionalAnd":
                result = c.TryGetProperty("Conditions", out var all) && all.ValueKind == JsonValueKind.Array &&
                         all.EnumerateArray().All(x => QuestCondition(x, card, tags));
                break;
            case "TCardConditionalOr":
                result = c.TryGetProperty("Conditions", out var any) && any.ValueKind == JsonValueKind.Array &&
                         any.EnumerateArray().Any(x => QuestCondition(x, card, tags));
                break;
            case "TCardConditionalType":
                result = Str(c, "CardType") == card.Type;
                break;
            case "TCardConditionalHiddenTag":
            case "TCardConditionalTag":
                result = c.TryGetProperty("Tags", out var t) && t.ValueKind == JsonValueKind.Array &&
                         t.EnumerateArray().Any(x => tags.Contains(x.GetString() ?? ""));
                break;
            case "TCardConditionalSize":
                result = c.TryGetProperty("Sizes", out var sz) && sz.ValueKind == JsonValueKind.Array &&
                         sz.EnumerateArray().Any(x => x.GetString() == card.Size);
                break;
            default:
                return false; // 모르는 조건은 진행 안 된다고 본다.
        }
        return isNot ? !result : result;
    }

    /// <summary>퀘스트 안내 문장: "영혼석 퀘스트 2/3 (감속 아이템 3개 사기) — 끝내면 전투력 +N".</summary>
    private List<string> QuestNotes(GameSnapshot snapshot, Func<string, string> cardName)
    {
        var notes = new List<string>();
        foreach (var byCard in QuestOutlook(snapshot).GroupBy(q => q.Card))
        {
            var parts = byCard.Select(q => Lang.F($"{QuestText(q.Quest.Text)} {q.Progress}/{q.Quest.Target} → 끝내면 전투력 {(q.Gain >= 0 ? "+" : "−")}{Math.Abs(q.Gain):0}"));
            notes.Add(Lang.F($"{cardName(byCard.Key.DisplayName)} 퀘스트: {string.Join(Lang.T(" 또는 "), parts)}"));
        }
        return notes;
    }

    private static readonly Dictionary<string, string> QuestWords = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Poison"] = Lang.T("독"), ["Burn"] = Lang.T("화상"), ["Slow"] = Lang.T("감속"), ["Freeze"] = Lang.T("빙결"), ["Haste"] = Lang.T("가속"),
        ["Shield"] = Lang.T("보호막"), ["Heal"] = Lang.T("치유"), ["Regen"] = Lang.T("재생"), ["Charge"] = Lang.T("충전"), ["Damage"] = Lang.T("피해"),
        ["Weapon"] = Lang.T("무기"), ["Tool"] = Lang.T("도구"), ["Potion"] = Lang.T("물약"), ["Food"] = Lang.T("음식"), ["Reagent"] = Lang.T("시약"),
    };

    /// <summary>"Buy 3 Slow items" → "감속 아이템 3개 사기". 모르는 문장은 그대로.</summary>
    private static string QuestText(string text)
    {
        var m = System.Text.RegularExpressions.Regex.Match(text, @"^Buy (\d+) (\w+) items?$");
        if (m.Success)
            return Lang.F($"{(QuestWords.TryGetValue(m.Groups[2].Value, out var w) ? w : m.Groups[2].Value)} 아이템 {m.Groups[1].Value}개 사기");
        return text;
    }

    /// <summary>
    /// 팔면 다른 아이템을 바꿔 주는 아이템(촉매 등)이 보드·보관함에 있으면, 무엇을 맨 왼쪽에 두고 팔지와 기대 전투력을 안내한다.
    /// </summary>
    private List<string> SellTransformNotes(GameSnapshot snapshot, Func<string, string> cardName) =>
        SellTransformPlans(snapshot, cardName).Select(p => p.Note).ToList();

    /// <summary>
    /// 바꾼 뒤 이길 확률(결과들의 평균). 보관함에서 노는 것(납 …)을 바꾸면 결과가 나빠도 보드에 안 쓰면 그만이라 지금보다 낮아지지 않는다:
    /// 예전엔 조금만 낮게 나와도 자동 팔기를 미뤘다(12-23 3일차, 납과 촉매를 네 시간 들고 있었음).
    /// </summary>
    internal static double AfterChange(double now, IEnumerable<double> outcomes, bool fromStash) =>
        outcomes.Average(x => fromStash ? Math.Max(now, x) : x);

    /// <summary>촉매가 둘 이상이고 대상이 보관함 물건이면 기대값이 조금 손해(−60)여도 좋아질 가망이 있을 때 써 본다.</summary>
    internal static bool TryOnStash(double expected, double chance, bool fromStash, int catalysts) =>
        catalysts >= 2 && fromStash && chance > 0 && expected is <= 0 and > -60;

    /// <summary>촉매를 아끼는 기준: 기대 전투력이 이보다 작으면 하나는 들고 있는다.</summary>
    private const double CatalystHoldPower = 50;

    /// <summary>촉매 하나는 들고 있을 만한지: 하나뿐이고 보관함에 두 칸 넘게 비어 있으며, 아직 쓸 날이 남았을 때(8일차 전).</summary>
    internal static bool HoldCatalyst(GameSnapshot snapshot, CardInfo seller) =>
        snapshot.Day < 8 && snapshot.Stash.Concat(snapshot.Board).Count(c => c.TemplateId == seller.TemplateId) <= 1 &&
        snapshot.Stash.Where(c => c.IsItem).Sum(c => Width(c.Size)) <= 7;

    /// <summary>팔아서 골드로 쓰는 것 말고는 쓸모가 없는 아이템.</summary>
    private static readonly HashSet<string> s_cashItems = new(StringComparer.OrdinalIgnoreCase) { "Chunk of Gold", "Bar of Gold", "Bag of Jewels", "Spare Change" };

    /// <summary>
    /// 맨 왼쪽 아이템과 상관없이 팔기만 하면 얻는 전리품: 빨리 팔수록 이득이다(사용자 "스킬 상품권도 바로 팔아야지").
    /// 맨 왼쪽을 강하게 하는 것(달빛 백합 · 추출물 …)은 <see cref="SellBuffPlans"/> 가 맞는 아이템이 있을 때 판다.
    /// </summary>
    private static readonly Dictionary<string, string> s_giftItems = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Skill Voucher"] = Lang.T("스킬 하나를 배움"), ["Learning Crystal"] = Lang.T("다른 영웅의 스킬 하나를 배움"), ["Vial of Blood"] = Lang.T("경험치를 얻음"),
        ["Raffle Ticket"] = Lang.T("강화된 소형 아이템을 얻음"), ["Mysterious Gift"] = Lang.T("강화된 소형 아이템을 얻음"), ["Gland"] = Lang.T("재생이 오름"),
    };

    /// <summary>바로 팔 돈 아이템(납을 바꿔 얻은 금 덩어리 …). 들고 있으면 핵심을 살 때 골드로 못 쓴다. 팔 때 맨 왼쪽은 그대로 둔다.</summary>
    public static SellPlan? CashPlan(GameSnapshot snapshot, Func<string, string> cardName)
    {
        var left = snapshot.Board.Where(c => c.IsItem).OrderBy(c => c.Socket ?? 99).FirstOrDefault();
        var cash = snapshot.Stash.Concat(snapshot.Board).FirstOrDefault(c => c.IsItem && c != left && c.Id is not null && s_cashItems.Contains(c.InternalName ?? c.Name ?? ""));
        cash ??= snapshot.Stash.Concat(snapshot.Board).FirstOrDefault(c => c.IsItem && c != left && c.Id is not null && s_giftItems.ContainsKey(c.InternalName ?? c.Name ?? ""));
        // 잔돈은 카드 자료에 판매가가 비어 있어 0으로 온다: 값이 0이어도 판다(사용자 "잔돈 들어오면 바로 팔아야돼").
        var gold = cash is null ? 0 : Math.Max(cash.Attributes.GetValueOrDefault("SellPrice"), cash.SellPrice ?? 0);
        return cash is null || left?.Id is null || snapshot.InCombat ? null
            : new SellPlan(Lang.F($"{cardName(cash.DisplayName)} 팔기 추천: {(s_giftItems.GetValueOrDefault(cash.InternalName ?? cash.Name ?? "") is { } gift ? Lang.F($"팔면 {gift}") : gold > 0 ? Lang.F($"팔면 {gold:0}골드") : Lang.T("바로 팔아 골드로"))}"), cash.Id, left.Id);
    }

    /// <summary>
    /// 이날부터 검 지팡이를 뺀 빌드로 갈아탄다(사용자 "지팡이는 6일되면 파는걸로 해 너무 오래들고 있는다" → "6일차에 빌드를 바꾸라는거지
    /// 질게 뻔한데 팔아버리라는게 아니고"). 무지개 · 독사 지팡이는 아니다("무지개 지팡이 말고 검지팡이").
    /// </summary>
    internal const int CaneSwitchDay = 6;

    /// <summary>검 지팡이를 뺀 보드의 이길 확률이 이만큼까지 낮은 것은 받아들이고 갈아탄다.</summary>
    internal const double CaneOddsSlack = 0.03;

    /// <summary>날이 지나 다른 것으로 바꿀 검 지팡이인지.</summary>
    internal static bool IsOldCane(int day, CardInfo card) =>
        day >= CaneSwitchDay && card.IsItem && string.Equals(card.InternalName ?? card.Name, "Sword Cane", StringComparison.OrdinalIgnoreCase);

    /// <summary>바꿀 검 지팡이를 뺀 스냅숏. 없거나 전투 중이거나 다른 아이템이 하나도 없으면 받은 것 그대로.</summary>
    internal static GameSnapshot WithoutOldCane(GameSnapshot snapshot)
    {
        if (snapshot.InCombat || !snapshot.Board.Concat(snapshot.Stash).Any(c => IsOldCane(snapshot.Day, c)) ||
            !snapshot.Board.Any(c => c.IsItem && !IsOldCane(snapshot.Day, c)))
            return snapshot;
        var copy = snapshot.WithOwnLists();
        copy.Board.RemoveAll(c => IsOldCane(snapshot.Day, c));
        copy.Stash.RemoveAll(c => IsOldCane(snapshot.Day, c));
        return copy;
    }

    /// <summary>검 지팡이를 빼고 가진 것으로 짠 보드가 지금 최선의 보드만큼 이기는지(이길 확률을 모르면 전투력 97%).</summary>
    private bool CaneReady(GameSnapshot real, PlacementPlan actual, PlacementPlan without)
    {
        if (!actual.Board.Any(p => IsOldCane(real.Day, p.Card)))
            return true;
        if (_simulator is null || without.Board.Count == 0)
            return false;
        double? Chance(PlacementPlan plan) => Rate(_simulator, real, plan.Board.Select(p => p.Card).ToList(), real.Skills)?.Chance;
        double Power(PlacementPlan plan) => (plan.Planned ?? plan.Current)?.Power ?? 0;
        return CanSwitch(Chance(actual), Chance(without), Power(actual), Power(without));
    }

    internal static bool CanSwitch(double? oddsNow, double? oddsThen, double powerNow, double powerThen) =>
        oddsNow is { } now && oddsThen is { } then ? then >= now - CaneOddsSlack : powerThen >= powerNow * 0.97;

    /// <summary>대신할 보드가 갖춰진 검 지팡이를 판다(<see cref="AdvisorResult.CaneReady"/>). 자리는 팔고 난 뒤의 배치 추천이 채운다.</summary>
    public static SellPlan? CanePlan(GameSnapshot snapshot, bool ready, Func<string, string> cardName)
    {
        var cane = snapshot.Stash.Concat(snapshot.Board).FirstOrDefault(c => c.Id is not null && IsOldCane(snapshot.Day, c));
        var left = snapshot.Board.Where(c => c.IsItem && c != cane).OrderBy(c => c.Socket ?? 99).FirstOrDefault();
        return !ready || cane is null || left?.Id is null || snapshot.InCombat ? null
            : new SellPlan(Lang.F($"{cardName(cane.DisplayName)} 팔기 추천: 대신할 보드가 갖춰짐 — 팔면 {cane.SellPrice ?? 0}골드"), cane.Id, left.Id);
    }

    /// <summary>갈아타는 날부터 검 지팡이는 사지 않는다. 갈아타는 중이면 살 것마다 그 점수가 무엇을 기준으로 한 것인지 알린다.</summary>
    internal static void SkipOldCane(int day, List<OptionAdvice> options, bool switching = false)
    {
        if (switching)
            foreach (var o in options.Where(o => o.Card.IsItem && o.Score > 0 && !IsOldCane(day, o.Card)))
                o.Reasons = o.Reasons.Append(Lang.T("검 지팡이를 뺀 다음 빌드 기준 점수")).ToList();
        var canes = options.Where(o => IsOldCane(day, o.Card)).ToList();
        if (canes.Count == 0)
            return;
        foreach (var o in canes)
        {
            o.Score = Math.Min(o.Score, -1);
            o.Reasons = o.Reasons.Prepend(Lang.F($"검 지팡이는 {CaneSwitchDay}일차부터 사지 않음")).ToList();
        }
        Rerank(options);
        foreach (var o in canes)
            o.Verdict = OptionVerdict.Skip;
    }

    /// <summary>
    /// 쓸 데 없다고 본 보관함 물건(보관 가치가 파는 값보다 낮은 것)을 바로 판다. 예전엔 자리가 모자랄 때만 팔아 골드를 못 썼다
    /// (사용자 "블랙 립스틱 이것도 당장 쓸 조합 없고 앞으로 빌드에 영향 없는거 같은데" · "자유낙하 시뮬레이터도").
    /// </summary>
    public static SellPlan? JunkPlan(GameSnapshot snapshot, IEnumerable<OwnedAdvice> owned, Func<string, string> cardName)
    {
        var left = snapshot.Board.Where(c => c.IsItem).OrderBy(c => c.Socket ?? 99).FirstOrDefault();
        var junk = owned.Where(o => o.InStash && o.SellCandidate && o.Card.IsItem && o.Card.Id is not null && (o.Card.SellPrice ?? 0) > 0)
            .OrderBy(o => o.KeepMargin).FirstOrDefault();
        return junk is null || left?.Id is null || snapshot.InCombat ? null
            : new SellPlan(Lang.F($"{cardName(junk.Card.DisplayName)} 팔기 추천: 지금 보드 · 목표 빌드에 안 쓰임, 빈칸 확보 — 팔면 {junk.Card.SellPrice}골드"), junk.Card.Id, left.Id);
    }

    /// <summary>팔아서 바꾸기 메모와, 추천이면 팔 카드 · 맨 왼쪽에 둘 카드(이 스냅숏의 InstanceId).</summary>
    /// <param name="WinNow">지금 보드로 과거 상대들을 이길 확률(모르면 null).</param>
    /// <param name="WinAfter">바꾼 뒤(결과 다섯 경우 평균) 이길 확률.</param>
    public sealed record SellPlan(string Note, string? SellerId, string? TargetId, double? WinNow = null, double? WinAfter = null)
    {
        private static string Changes => Lang.T("팔면 같은 크기 무작위 아이템으로 바뀜");

        private static string Forever => Lang.T("팔면 영구히 ");

        /// <summary>팔 때 맨 왼쪽 카드가 바뀌거나 강해진다(돈 · 안 쓰는 것 팔기는 맨 왼쪽과 상관없다).</summary>
        public bool TouchesTarget => Note.Contains(Changes) || Note.Contains(Forever);

        /// <summary>
        /// 게임 화면용 짧은 글: 카드는 그림으로 보이고 하는 방법은 다 아니까 결과만
        /// (사용자 "촉매, 향 대신 이미지로 나오게 보드 맨 왼쪽에~는 이미 아니까 지우고 촉매 팔면 무슨일 생기는지도 아니까 지우고").
        /// </summary>
        public string Short
        {
            get
            {
                string After(string mark) => Note[(Note.IndexOf(mark, StringComparison.Ordinal) + mark.Length)..];
                if (Note.Contains(Changes))
                {
                    var rest = After(Changes);
                    return rest.StartsWith(" — ", StringComparison.Ordinal) ? rest[3..] : rest.Trim();
                }
                return Note.Contains(Forever) ? After(Forever) : Note.Contains(Lang.T("팔기 추천: ")) ? After(Lang.T("팔기 추천: ")) : Note;
            }
        }
    }

    private List<SellPlan> SellTransformPlans(GameSnapshot snapshot, Func<string, string> cardName)
    {
        if (_simulator is null)
            return new List<SellPlan>();
        // 같은 보드 · 보관함 · 스킬이면 결과가 같다: 시각 · 골드만 바뀌어 다시 분석할 때 되풀이하지 않는다
        // (연산 시간: 9~10일차 분석의 60~70%가 이 메모 — 촉매 대상마다 바뀔 후보 40개를 시뮬).
        var key = System.Text.Json.JsonSerializer.Serialize(new object[]
        {
            snapshot.Board.Select(c => new { c.TemplateId, c.Tier, c.Enchantment, c.Socket, c.Attributes }),
            snapshot.Stash.Select(c => new { c.TemplateId, c.Tier, c.Enchantment, c.Attributes }),
            snapshot.Skills.Select(c => new { c.TemplateId, c.Tier }),
            snapshot.Day, snapshot.Hero ?? "",
            OnlyCores(snapshot.Board.Concat(snapshot.Stash), _targetCore).Order(),
        });
        List<(string Note, string? Seller, string? Target, double? WinNow, double? WinAfter)> computed;
        lock (s_sellTransformCache)
            s_sellTransformCache.TryGetValue(key, out computed!);
        if (computed is null)
        {
            computed = SellTransformNotesCore(snapshot, cardName);
            lock (s_sellTransformCache)
            {
                if (s_sellTransformCache.Count > 32)
                    s_sellTransformCache.Clear();
                s_sellTransformCache[key] = computed;
            }
        }
        // 저장은 카드 종류(TemplateId)로: 이 스냅숏의 카드(InstanceId)로 되돌린다.
        var cards = snapshot.Stash.Concat(snapshot.Board).Where(c => c.IsItem).ToList();
        string? Id(string? template) => template is null ? null : cards.FirstOrDefault(c => c.TemplateId == template)?.Id;
        return computed.Select(x => new SellPlan(x.Note, Id(x.Seller), Id(x.Target), x.WinNow, x.WinAfter)).Concat(SellBuffPlans(snapshot, cardName)).ToList();
    }

    private static readonly Dictionary<string, string> s_buffWords = new()
    {
        ["PoisonApplyAmount"] = Lang.T("독"), ["BurnApplyAmount"] = Lang.T("화상"), ["ShieldApplyAmount"] = Lang.T("보호막"), ["HealAmount"] = Lang.T("회복"), ["RegenApplyAmount"] = Lang.T("재생"),
        ["DamageAmount"] = Lang.T("피해"), ["AmmoMax"] = Lang.T("최대 탄약"), ["CritChance"] = Lang.T("극대화 확률"),
    };

    /// <summary>보관함에서 노는 "팔면 맨 왼쪽 아이템이 영구히 +N" 전리품(추출물 · 재 · 고철 · 화약 · 숫돌 …).</summary>
    private static bool IsSellBuff(CardInfo card, CardEntry? entry) =>
        card.IsItem && card.Id is not null && card.Tags.Contains("Loot", StringComparer.OrdinalIgnoreCase) &&
        entry?.Abilities is { ValueKind: System.Text.Json.JsonValueKind.Object } ab && ab.GetRawText() is { } raw && raw.Contains("TTriggerOnCardSold") && raw.Contains("TTargetCardXMost");

    /// <summary>파는 추천을 기다려야 하는지(자동 진행이 계산 전에 지나가지 않게).</summary>
    public bool HasSellBuff(GameSnapshot snapshot) =>
        _simulator is { } sim && !snapshot.InCombat && snapshot.Stash.Any(c => sim.Database.FindById(c.TemplateId) is var e && (IsSellBuff(c, e) || IsSellGift(c, e)));

    /// <summary>
    /// 팔기만 하면 내 아이템 전부 · 나에게 붙는 것(음식). 맨 왼쪽과 상관없다. 껌볼 · 초콜릿 바 · 코코넛은 영구히, 차 · 스무디 · 펀치 · 술은 그날 하루.
    /// 들고 있는 동안엔 아무 일도 안 한다: 12-23~25 에 받은 하루짜리 250장을 평균 하루 들고 있었고 98장은 끝까지 안 팔았다.
    /// </summary>
    internal static bool IsSellGift(CardInfo card, CardEntry? entry) =>
        card.IsItem && card.Id is not null && entry?.Abilities is { ValueKind: JsonValueKind.Object } abilities && abilities.EnumerateObject().Any() &&
        abilities.EnumerateObject().All(a => a.Value.ValueKind == JsonValueKind.Object &&
            a.Value.TryGetProperty("Trigger", out var t) && Str(t, "$type") == "TTriggerOnCardSold" &&
            t.TryGetProperty("Subject", out var s) && s.ValueKind == JsonValueKind.Object && Str(s, "$type") == "TTargetCardSelf" &&
            a.Value.TryGetProperty("Action", out var act) && act.TryGetProperty("Target", out var to) && to.ValueKind == JsonValueKind.Object &&
            (Str(act, "$type") == "TActionPlayerModifyAttribute" && Str(act, "AttributeType") is "HealthMax" or "HealthRegen" ||
             Str(act, "$type") == "TActionCardModifyAttribute" && Str(to, "$type") == "TTargetCardSection"));

    /// <summary>
    /// 영구히 오르는 것은 일찍 팔수록 이득인데 살 때만 값을 치고 판 적이 없었다: 추출물 17개를 평균 2.4일 들고 있었다
    /// (사용자 "추출물 왜 안파냐 이거 독템에 바르면 쎄지는데"). 대상은 조건에 맞는 보드 아이템 중 전투력이 가장 오르는 것.
    /// 같은 카드가 두 장일 수 있어(독성 투여제 둘) 종류가 아니라 InstanceId 로 가리킨다.
    /// </summary>
    internal List<SellPlan> SellBuffPlans(GameSnapshot snapshot, Func<string, string> cardName)
    {
        var plans = new List<(double Gain, SellPlan Plan)>();
        var board = snapshot.Board.Where(c => c.IsItem).OrderBy(c => c.Socket ?? 99).ToList();
        if (_simulator is null || board.Count == 0 || !HasSellBuff(snapshot))
            return new List<SellPlan>();
        var valuer = new EventValuer(_simulator, snapshot, board, snapshot.Skills, _simulator.Run(board, snapshot.Skills));
        foreach (var seller in snapshot.Stash)
        {
            if (IsSellGift(seller, _simulator.Database.FindById(seller.TemplateId)))
            {
                // 보드에 맞는 아이템이 없으면(화상이 없는데 차) 들고 있는다.
                if (valuer.SellWorth(seller) is var worth && worth >= 1)
                    plans.Add((worth, new SellPlan(Lang.F($"{cardName(seller.DisplayName)} 팔기 추천: 팔면 바로 효과가 붙음(들고 있으면 아무 일도 안 함) — 전투력 +{worth:0}"), seller.Id, board[0].Id)));
                continue;
            }
            if (_simulator.Database.FindById(seller.TemplateId) is not { } entry || !IsSellBuff(seller, entry) ||
                valuer.SellBuff(entry, seller.Tier, moveFirst: true) is not { } buff || buff.Target.Id is null)
                continue;
            var gain = buff.Gain;
            if (gain < 1)
                continue;
            var name = cardName(seller.DisplayName);
            var where = board[0] == buff.Target ? Lang.T("(이미 맨 왼쪽)") : Lang.T("맨 왼쪽으로 옮긴 뒤");
            plans.Add((gain, new SellPlan(Lang.F($"{name} 팔기 추천: {cardName(buff.Target.DisplayName)}을(를) {where} {name}을(를) 팔면 영구히 ") +
                Lang.F($"{s_buffWords.GetValueOrDefault(buff.Attribute, buff.Attribute)} +{buff.Amount:0.#} — 전투력 +{gain:0}"), seller.Id, buff.Target.Id)));
        }
        return plans.OrderByDescending(p => p.Gain).Select(p => p.Plan).ToList();
    }

    private static readonly Dictionary<string, List<(string Note, string? Seller, string? Target, double? WinNow, double? WinAfter)>> s_sellTransformCache = new();

    private List<(string Note, string? Seller, string? Target, double? WinNow, double? WinAfter)> SellTransformNotesCore(GameSnapshot snapshot, Func<string, string> cardName)
    {
        var notes = new List<(string Note, string? Seller, string? Target, double? WinNow, double? WinAfter)>();
        if (_simulator is null)
            return notes;
        var board = snapshot.Board.Where(c => c.IsItem).OrderBy(c => c.Socket ?? 99).ToList();
        if (board.Count == 0)
            return notes;
        var baseline = _simulator.Run(board, snapshot.Skills);
        // 촉매로 Refractor(목표 핵심)를 바꿔 버린 적이 있다(12-23 7일차): 한 장뿐인 핵심은 바꿀 대상에서 뺀다.
        var valuer = new EventValuer(_simulator, snapshot, board, snapshot.Skills, baseline) { Keep = OnlyCores(snapshot.Board.Concat(snapshot.Stash), _targetCore) };
        foreach (var seller in snapshot.Stash.Concat(snapshot.Board).Where(c => c.IsItem)
                     .DistinctBy(c => c.TemplateId ?? c.DisplayName))
        {
            if (valuer.SellTransform(seller) is not { } t)
                continue;
            // 촉매가 둘 이상이면 하나는 노는 창고 물건에 써 본다: 나빠져 봐야 안 쓰던 것이라 거의 잃을 게 없다
            // (사용자 "지금처럼 촉매가 많으면 창고템을 하나 바꿔봐 좋아질수도 있잖아").
            var tryIt = TryOnStash(t.Expected, t.Chance, !board.Contains(t.Target), snapshot.Stash.Concat(snapshot.Board).Count(c => c.TemplateId == seller.TemplateId));
            double? winNow = null, winAfter = null;
            if (t.Expected > 0 && valuer.LastOutcomes is { Count: > 0 } outcomes &&
                Gauntlet(_simulator, snapshot, board, snapshot.Skills, Lang.T("변화 전 승률"), playersOnly: true) is { } before)
            {
                winNow = before.Average(f => f?.WinChance ?? 0.5);
                var each = outcomes.Select(o => Gauntlet(_simulator, snapshot, o, snapshot.Skills, Lang.T("변화 뒤 승률"), playersOnly: true)!.Average(f => f?.WinChance ?? 0.5)).ToList();
                winAfter = AfterChange(winNow.Value, each, fromStash: !board.Contains(t.Target));
            }
            var name = cardName(seller.DisplayName);
            var target = cardName(t.Target.DisplayName);
            var leftmost = board.FirstOrDefault() == t.Target ? Lang.T("(이미 맨 왼쪽)")
                : board.Contains(t.Target) ? Lang.T("맨 왼쪽으로 옮긴 뒤")
                : Lang.T("보관함에서 보드 맨 왼쪽에 올린 뒤(자리가 없으면 잠깐 하나를 보관함으로)");
            var upside = t.BestEntry is null ? "" : Lang.F($", 최고 {cardName(t.BestEntry.Name)} {(t.Upside >= 0 ? "+" : "−")}{Math.Abs(t.Upside):0}");
            var bonus = t.Bonus is null ? "" : t.Bonus.Contains(Lang.T(" 획득")) ? $" + {cardName(t.Bonus.Split(Lang.T(" 획득"))[0])}{t.Bonus[t.Bonus.IndexOf(Lang.T(" 획득"), StringComparison.Ordinal)..]}" : $" + {t.Bonus}";
            // 촉매는 쓸 만한 대상(납 …)이 올 때까지 들고 있는다(사용자 "촉매주는것도 집어서 가지고 있는 편"). 두 개째부터, 또는 보관함이 차면 쓴다.
            if (t.Expected is > 0 and < CatalystHoldPower && HoldCatalyst(snapshot, seller))
            {
                notes.Add((Lang.F($"{name}: 납처럼 좋은 대상이 올 때까지 들고 있기 — 지금 가장 나은 대상 {target}은 기대 전투력 +{t.Expected:0}뿐"), null, null, null, null));
                continue;
            }
            notes.Add(t.Expected > 0 || tryIt
                ? (Lang.F($"{name} 팔기 추천: {target}을(를) {leftmost} {name}을(를) 팔면 같은 크기 무작위 아이템으로 바뀜{bonus} — {(tryIt ? Lang.T("촉매가 여러 개라 시도해 볼 만 · ") : "")}기대 전투력 {(t.Expected >= 0 ? "+" : "−")}{Math.Abs(t.Expected):0} (좋아질 확률 {t.Chance:P0}{upside}, 후보 {t.PoolSize}개)"),
                   seller.TemplateId, t.Target.TemplateId, winNow, winAfter)
                : (Lang.F($"{name}: 지금은 팔아서 바꿔도 손해 — 가장 나은 대상 {target}도 기대 전투력 −{Math.Abs(t.Expected):0} (좋아질 확률 {t.Chance:P0}{upside})"), null, null, null, null));
        }
        return notes;
    }

    /// <summary>
    /// 보관함 아이템을 지금 보드에 넣었을 때(빈칸에, 없으면 1~2개를 빼고) 전투력이 얼마나 바뀌는지. 판매 판단 근거로 보인다.
    /// 보드 아이템이면 그 아이템이 지금 전투력에 보태는 양.
    /// </summary>
    private Func<CardInfo, double?> StashGainFor(GameSnapshot snapshot)
    {
        if (_simulator is null)
            return _ => null;
        var board = snapshot.Board.Where(c => c.IsItem).OrderBy(c => c.Socket ?? 99).ToList();
        BattleResult? baseline = null;
        return card =>
        {
            baseline ??= _simulator.Run(board, snapshot.Skills);
            // 보드 아이템: 이 아이템이 지금 전투력에 보태는 양(빼면 줄어드는 만큼).
            if (board.Contains(card))
                return baseline.Power - _simulator.Run(board.Where(c => c != card), snapshot.Skills).Power;
            if (!snapshot.Stash.Contains(card))
                return null;
            return BestWithItem(board, snapshot.Skills, card).Result.Power - baseline.Power;
        };
    }

    /// <summary>
    /// 상점의 아이템이 가진 아이템(보드 · 보관함)과 같고 등급도 같으면 사서 합쳐 다음 등급이 된다:
    /// 보드에 있으면 그 자리에서 등급만 올려 보고, 보관함에 있으면 올린 것을 보드에 넣어 본다.
    /// </summary>
    private (double Gain, string Text)? MergeUpgrade(List<CardInfo> board, List<CardInfo> skills, IEnumerable<CardInfo> stash,
        CardInfo card, BattleResult baseline, Func<string, string> cardName)
    {
        if (MergeResult(board, stash, card) is not { } merged)
            return null;
        var (owned, copy) = merged;
        BattleResult after;
        var where = "";
        if (board.Contains(owned))
            after = _simulator!.Run(board.Select(c => c == owned ? copy : c).ToList(), skills);
        else
        {
            var (result, _, _) = BestWithItem(board, skills, copy);
            after = result;
            where = Lang.T(" · 보관함 것을 올려 보드에");
        }
        var gain = after.Power - baseline.Power;
        var label = copy.Tier switch { "Silver" => Lang.T("실버"), "Gold" => Lang.T("골드"), "Diamond" => Lang.T("다이아"), _ => copy.Tier };
        var text = Lang.F($"합치면 {cardName(owned.DisplayName)} {label} 업그레이드{where} · ") + PowerText(baseline, after, new List<CardInfo>(), cardName);
        return (gain, text);
    }

    /// <summary>사면 합쳐질 내 카드와, 합쳐서 한 단계 오른 모습. 합쳐지지 않으면 null.</summary>
    private (CardInfo Owned, CardInfo Merged)? MergeResult(IEnumerable<CardInfo> board, IEnumerable<CardInfo> stash, CardInfo card)
    {
        var tier = card.Tier ?? "Bronze";
        var owned = board.Concat(stash.Where(c => c.IsItem))
            .FirstOrDefault(c => c.TemplateId is not null && string.Equals(c.TemplateId, card.TemplateId, StringComparison.OrdinalIgnoreCase) &&
                                 (c.Tier ?? "Bronze") == tier);
        if (owned is null)
            return null;
        var at = Array.IndexOf(CardEntry.TierOrder, tier);
        var entry = _simulator!.Database.FindById(card.TemplateId);
        if (at < 0 || at + 1 >= CardEntry.TierOrder.Length || tier is "Diamond" or "Legendary" ||
            entry is null || !entry.Tiers.ContainsKey(CardEntry.TierOrder[at + 1]))
            return null;
        var next = CardEntry.TierOrder[at + 1];
        var copy = System.Text.Json.JsonSerializer.Deserialize<CardInfo>(System.Text.Json.JsonSerializer.Serialize(owned))!;
        copy.LiveBonus = owned.LiveBonus is null ? null : new Dictionary<string, double>(owned.LiveBonus);
        copy.Tier = next;
        return (owned, copy);
    }

    /// <summary>빈칸을 보관함 아이템 중 전투력을 가장 올리는 것부터 채운다(레벨업으로 칸이 늘어날 때의 기준 보드).</summary>
    private List<CardInfo> FillFromStash(List<CardInfo> board, List<CardInfo> skills, List<CardInfo> stash)
    {
        var rest = stash.ToList();
        while (rest.Count > 0)
        {
            var free = BoardSlots - board.Sum(c => Width(c.Size));
            var power = _simulator!.Run(board, skills).Power;
            (CardInfo Card, List<CardInfo> Board, double Power)? best = null;
            foreach (var card in rest.Where(c => Width(c.Size) <= free))
            {
                var (result, replaces, next) = BestWithItem(board, skills, card);
                if (replaces.Count == 0 && result.Power > power + 0.5 && (best is null || result.Power > best.Value.Power))
                    best = (card, next, result.Power);
            }
            if (best is null)
                break;
            board = best.Value.Board;
            rest.Remove(best.Value.Card);
        }
        return board;
    }

    /// <summary>아이템을 보드에 넣었을 때 가장 센 경우: 빈칸이 있으면 그냥 넣고, 없으면 1~2개를 빼 본다.</summary>
    private (BattleResult Result, List<CardInfo> Replaces, List<CardInfo> Board) BestWithItem(List<CardInfo> board, List<CardInfo> skills, CardInfo item)
    {
        var width = Width(item.Size);
        var used = board.Sum(c => Width(c.Size));
        BattleResult? best = null;
        var bestOut = new List<CardInfo>();
        var bestBoard = board;
        if (used + width <= BoardSlots)
        {
            // 빈칸이 있으면 모든 자리에 끼워 본다(인접 효과 때문에 자리마다 힘이 다르다). 코어 여러 개로 돌리고 고르기는 순서대로.
            var spots = Enumerable.Range(0, board.Count + 1).Select(at =>
            {
                var next = board.ToList();
                next.Insert(at, item);
                return next;
            }).ToList();
            var spotResults = BattleSimulator.Map(spots, next => _simulator!.Run(next, skills));
            for (var at = 0; at < spots.Count; at++)
            {
                var next = spots[at];
                var result = spotResults[at];
                if (best is null || result.Power > best.Power + 0.5)
                {
                    best = result;
                    bestBoard = next;
                }
            }
            return (best!, bestOut, bestBoard);
        }

        var swaps = new List<(CardInfo[] Removed, List<CardInfo> Next)>();
        for (var i = 0; i < board.Count; i++)
        {
            for (var j = i; j < board.Count; j++)
            {
                var removed = i == j ? new[] { board[i] } : new[] { board[i], board[j] };
                if (used - removed.Sum(c => Width(c.Size)) + width > BoardSlots)
                    continue;
                // 뺀 자리에 넣는다(위치 효과를 덜 흔들도록).
                var next = new List<CardInfo>();
                var inserted = false;
                foreach (var c in board)
                {
                    if (removed.Contains(c))
                    {
                        if (!inserted)
                        {
                            next.Add(item);
                            inserted = true;
                        }
                        continue;
                    }
                    next.Add(c);
                }
                swaps.Add((removed, next));
            }
        }
        var swapResults = BattleSimulator.Map(swaps, s => _simulator!.Run(s.Next, skills));
        for (var k = 0; k < swaps.Count; k++)
        {
            var result = swapResults[k];
            if (best is null || result.Power > best.Power)
            {
                best = result;
                bestOut = swaps[k].Removed.ToList();
                bestBoard = swaps[k].Next;
            }
        }
        return (best ?? _simulator!.Run(board, skills), bestOut, bestBoard);
    }

    /// <summary>" · 놓을 자리: 바실리스크 송곳니 ↔ 향 사이" 처럼 새 아이템의 이웃을 알려 준다.</summary>
    private static string SpotText(List<CardInfo> board, CardInfo item, Func<string, string> cardName)
    {
        var at = board.IndexOf(item);
        if (at < 0 || board.Count < 2)
            return "";
        var left = at > 0 ? cardName(board[at - 1].DisplayName) : null;
        var right = at + 1 < board.Count ? cardName(board[at + 1].DisplayName) : null;
        return (left, right) switch
        {
            ({ } l, { } r) => Lang.F($" · 놓을 자리: {l} ↔ {r} 사이"),
            ({ } l, null) => Lang.F($" · 놓을 자리: 맨 오른쪽({l} 옆)"),
            (null, { } r) => Lang.F($" · 놓을 자리: 맨 왼쪽({r} 옆)"),
            _ => "",
        };
    }

    private static string PowerText(BattleResult before, BattleResult after, List<CardInfo> replaces, Func<string, string> cardName)
    {
        var gain = after.Power - before.Power;
        var parts = new List<string>();
        void Part(string label, double delta)
        {
            if (Math.Abs(delta) >= 0.5)
                parts.Add($"{label} {(delta > 0 ? "+" : "−")}{Math.Abs(delta):0}");
        }
        Part(Lang.T("총 피해"), after.TotalDamage - before.TotalDamage);
        Part(Lang.T("버티기"), after.Sustain - before.Sustain);
        if (Math.Abs(after.Control - before.Control) >= 0.05)
            parts.Add(Lang.F($"묶기 {(after.Control > before.Control ? "+" : "−")}{Math.Abs(after.Control - before.Control):0.#}초"));

        var head = Math.Abs(gain) < 0.5
            ? Lang.F($"전투력 변화 없음 ({BattleSimulator.DefaultSeconds:0}초 시뮬레이션)")
            : Lang.F($"전투력 {(gain > 0 ? "+" : "−")}{Math.Abs(gain):0}") + (parts.Count > 0 ? $" ({string.Join(", ", parts)})" : "");
        if (replaces.Count > 0)
            head += Lang.F($" · {string.Join(", ", replaces.Select(c => cardName(c.DisplayName)))} 대신");
        return head;
    }

    // ───────────────────────── 배치: 시뮬레이션으로 다듬기 ─────────────────────────

    /// <summary>
    /// 가이드 점수로 고른 조합에서 출발해, 보관함 아이템 하나를 넣고 1~2개를 빼는 교환을 시뮬레이션으로 평가한다.
    /// (가이드 가치 + 시너지 쌍 + 전투력/100)이 오르면 바꾸고, 더 오르지 않을 때까지 몇 번 반복한다.
    /// </summary>
    private static List<Candidate> ImproveWithSimulation(
        List<Candidate> candidates, List<Candidate> chosen, Dictionary<(string, string), double> pairBonus,
        BattleSimulator simulator, IReadOnlyList<CardInfo> skills)
    {
        double Score((List<Candidate> Set, List<Candidate>? Order) t)
        {
            var set = t.Set;
            var mask = 0L;
            foreach (var c in set)
                mask |= 1L << candidates.IndexOf(c);
            var board = (t.Order ?? OrderByCurrent(set)).Select(c => c.Card);
            // 이기는 게 목표: 전투력이 본 점수, 가이드 가치 · 시너지 쌍은 동점 가르기 정도(1%)만.
            // 가이드 가치를 그대로 더하던 때 상점은 "칼날 갑옷 사면 +430"이라 해 놓고 배치는 가이드에 있는 신축성 바지를
            // 지키느라 사 온 칼날 갑옷(+345)을 보관함에 둠(카르녹 5일차).
            return (set.Sum(c => c.Value) + PairScore(candidates, mask, pairBonus)) * GuideTieBreak +
                   simulator.Run(board, skills).Power / PowerPerPoint;
        }

        var current = chosen.ToList();
        var currentScore = Score((current, null));
        // 보관함 카드는 맨 끝에 붙여 재는데, "맨 왼쪽 무기" 같은 자리 효과가 있으면 뺀 카드 자리에 그대로 넣은 것도 재 본다: 끝에서는 약해 보여
        // 나방밥 → 가시 발톱(끝 3464 · 그 자리 5858 · 지금 4546, 6일차 상대로 이길 확률 69% → 75%)을 견줘 보지도 않았다(12-24).
        var positional = !PositionalEffects.Of(candidates.Select(c => c.Card).Concat(skills), simulator.Database).IsEmpty;
        var order = OrderByCurrent(current);
        for (var round = 0; round < 8; round++)
        {
            List<Candidate>? bestSet = null;
            var bestScore = currentScore;
            var width = current.Sum(c => c.Width);
            // 바꿔 볼 조합을 먼저 다 모아 CPU 코어 여러 개로 점수를 내고, 고르기는 예전 순서 그대로 한다(결과 같음).
            var tries = new List<(List<Candidate> Set, List<Candidate>? Order)>();
            List<Candidate>? bestOrder = null;
            foreach (var incoming in candidates.Where(c => !current.Contains(c)))
            {
                // 빈칸에 그냥 넣기.
                if (width + incoming.Width <= BoardSlots)
                    tries.Add((current.Append(incoming).ToList(), null));
                // 하나 또는 두 개를 빼고 넣기.
                for (var i = 0; i < current.Count; i++)
                {
                    for (var j = i; j < current.Count; j++)
                    {
                        var removed = i == j ? new[] { current[i] } : new[] { current[i], current[j] };
                        if (width - removed.Sum(c => c.Width) + incoming.Width > BoardSlots)
                            continue;
                        var next = current.Except(removed).Append(incoming).ToList();
                        tries.Add((next, null));
                        if (positional)
                            tries.Add((next, order.Select(c => c == current[i] ? incoming : c).Where(c => c == incoming || !removed.Contains(c)).ToList()));
                    }
                }
            }
            var scores = BattleSimulator.Map(tries, Score);
            for (var k = 0; k < tries.Count; k++)
            {
                if (scores[k] > bestScore + 0.05)
                {
                    bestScore = scores[k];
                    (bestSet, bestOrder) = tries[k];
                }
            }
            if (bestSet is null)
                break;
            current = bestSet;
            order = bestOrder ?? OrderByCurrent(current);
            currentScore = bestScore;
        }

        return FillFree(candidates, current, simulator, skills);
    }

    /// <summary>빈칸이 남으면 남은 아이템 중 전투력을 가장 올리는 것으로 채운다(없는 것보다 있는 게 낫다).</summary>
    private static List<Candidate> FillFree(List<Candidate> candidates, List<Candidate> current, BattleSimulator simulator, IReadOnlyList<CardInfo> skills)
    {
        while (true)
        {
            var free = BoardSlots - current.Sum(c => c.Width);
            var bestGain = 0.5;
            Candidate? fill = null;
            var basePower = simulator.Run(OrderByCurrent(current).Select(c => c.Card), skills).Power;
            var fills = candidates.Where(c => !current.Contains(c) && c.Width <= free).ToList();
            var fillPower = BattleSimulator.Map(fills, c => simulator.Run(OrderByCurrent(current.Append(c).ToList()).Select(x => x.Card), skills).Power);
            for (var k = 0; k < fills.Count; k++)
            {
                var c = fills[k];
                var gain = fillPower[k] - basePower;
                if (gain > bestGain)
                {
                    bestGain = gain;
                    fill = c;
                }
            }
            if (fill is null)
                break;
            current = current.Append(fill).ToList();
        }
        return current;
    }
}
