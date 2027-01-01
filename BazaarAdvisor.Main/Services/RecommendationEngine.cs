using BazaarAdvisor.Main.Models;

namespace BazaarAdvisor.Main.Services;

/// <summary>
/// 가이드 기반 점수 룰. 학습 없이 빌드 가이드(BuildCatalog)만으로 계산한다.
///
/// 1) 빌드 점수: 보유 카드가 각 빌드에서 맡는 역할 점수(핵심 10, 초·중·후반 6~7, 보조 4, 필러 2,
///    핵심 스킬 8, 쓸만한 스킬 4) × 티어 배수 + 완성된 시너지 쌍 + 맞는 인챈트.
///    보드는 그대로, 스태시는 0.7배로 친다.
/// 2) 빌드 가능성: 빌드 점수를 소프트맥스로 바꾼다. 온도는 날이 갈수록 낮아져서
///    초반엔 여러 빌드를 열어 두고, 가이드의 결정 시점(commit_by_day)이 지나면 1위 빌드로 몰아 준다.
/// 3) 선택지 점수: 각 빌드에서 그 카드의 가치(역할 점수 + 보유 카드와의 시너지 + 업그레이드 + 인챈트)를
///    빌드 가능성으로 가중 평균한다. 상인/이벤트는 이름에 빌드 키워드가 있는지로만 추정한다.
/// </summary>
public sealed partial class RecommendationEngine
{
    private const double StashFactor = 0.7;

    /// <param name="cardName">카드 이름(영어)을 화면 언어로 바꾸는 함수. 점수 계산은 항상 영어 이름으로 한다.</param>
    /// <summary>
    /// 열린 보드 칸 수(레벨)를 이번 분석에 적용한다. 게임의 칸 번호는 가운데부터 열리므로(예: 3~6)
    /// 첫 열린 칸을 0으로 맞춘 복사본으로 계산한다.
    /// </summary>
    /// <summary>
    /// true 면 Analyze 가 "팔아서 바꾸기" 메모(촉매 등, 첫 분석에서 가장 오래 걸림)를 건너뛴다:
    /// 화면은 결과를 먼저 보이고 SellTransformNotesFor 로 따로 채운다.
    /// </summary>
    public bool DeferSellTransform { get; set; }

    /// <summary>"팔아서 바꾸기" 메모만(Analyze 와 같은 칸 · 상대 설정으로).</summary>
    public IReadOnlyList<string> SellTransformNotesFor(GameSnapshot snapshot, Func<string, string>? cardName = null) =>
        SellTransformPlansFor(snapshot, cardName).Select(p => p.Note).ToList();

    /// <summary>"팔아서 바꾸기" 메모 + 추천이면 팔 카드 · 맨 왼쪽에 둘 카드 id(게임 화면 "팔기" 버튼용).</summary>
    public IReadOnlyList<SellPlan> SellTransformPlansFor(GameSnapshot snapshot, Func<string, string>? cardName = null)
    {
        var previous = t_boardSlots;
        var previousPlayer = BattleSimulator.AmbientPlayer;
        var previousDay = BattleSimulator.AmbientDay;
        t_boardSlots = snapshot.BoardSlots;
        BattleSimulator.AmbientDay = snapshot.Day;
        BattleSimulator.AmbientPlayer = WithExpectedIncoming(snapshot);
        try
        {
            var offset = snapshot.EffectiveSockets.Min();
            var shifted = offset > 0 ? Shifted(snapshot, offset) : snapshot;
            BattleSimulator.AmbientStove = BattleSimulator.StoveSocket(shifted);
            if (_simulator is not null)
            {
                _simulator.Calibrate(shifted.Board, shifted.Skills, shifted.Attributes);
                foreach (var card in shifted.Stash.Where(c => c.IsItem))
                    _simulator.Calibrate(new[] { card }, shifted.Skills, shifted.Attributes);
            }
            return SellTransformPlans(shifted, cardName ?? (n => n));
        }
        finally
        {
            BattleSimulator.AmbientStove = null;
            BattleSimulator.AmbientPlayer = previousPlayer;
            BattleSimulator.AmbientDay = previousDay;
            t_boardSlots = previous;
        }
    }

    /// <param name="preview">배치 · 산 뒤 승률을 보기 전의 간단한 순위(선택지만). 계산 스레드에서 한 번 부른다.</param>
    public AdvisorResult Analyze(GameSnapshot snapshot, BuildCatalog catalog, Func<string, string>? cardName = null, Action<AdvisorResult>? preview = null)
    {
        var previous = t_boardSlots;
        var previousPlayer = BattleSimulator.AmbientPlayer;
        var previousDay = BattleSimulator.AmbientDay;
        t_boardSlots = snapshot.BoardSlots;
        AnalysisTimer.Begin();
        var total = System.Diagnostics.Stopwatch.StartNew();
        var totalRuns = BattleSimulator.RunCount;
        var totalHits = BattleSimulator.CacheHits;
        // 날짜를 먼저: 받을 피해도 이 날짜의 전투 길이(9일차부터 20초)로 잰다.
        BattleSimulator.AmbientDay = snapshot.Day;
        BattleSimulator.AmbientPlayer = AnalysisTimer.Measure(Lang.T("받을 피해(상대 보드)"), () => WithExpectedIncoming(snapshot));
        try
        {
            var offset = snapshot.EffectiveSockets.Min();
            var shiftedSnapshot = offset > 0 ? Shifted(snapshot, offset) : snapshot;
            BattleSimulator.AmbientStove = BattleSimulator.StoveSocket(shiftedSnapshot);
            var result = AnalyzeCore(shiftedSnapshot, catalog, cardName, preview);
            var timings = AnalysisTimer.End().ToList();
            timings.Insert(0, new PhaseTiming(Lang.T("전체"), total.ElapsedMilliseconds, BattleSimulator.RunCount - totalRuns, BattleSimulator.CacheHits - totalHits));
            if (!ReferenceEquals(result, AdvisorResult.Empty))
                result.Timings = timings;
            return result;
        }
        finally
        {
            AnalysisTimer.End();
            BattleSimulator.AmbientStove = null;
            BattleSimulator.AmbientPlayer = previousPlayer;
            BattleSimulator.AmbientDay = previousDay;
            t_boardSlots = previous;
        }
    }

    /// <summary>
    /// 버티기 상한에 쓸 "받을 피해"를 플레이어 능력치에 붙인다: 상대 보드가 보이면 그 보드의 30초 피해, 아니면 넣지 않는다(시뮬이 최대 체력으로 본다).
    /// </summary>
    private IReadOnlyDictionary<string, int> WithExpectedIncoming(GameSnapshot snapshot)
    {
        var items = snapshot.Opponent?.Board.Where(c => c.IsItem).OrderBy(c => c.Socket ?? 99).ToList();
        if (_simulator is null || snapshot.Opponent is null || items is not { Count: > 0 })
            return snapshot.Attributes;
        try
        {
            var me = new Dictionary<string, int>(snapshot.Attributes);
            var theirs = _simulator.Run(items, snapshot.Opponent.Skills, player: snapshot.Opponent.Attributes, opponent: me);
            var incoming = (int)Math.Round(theirs.TotalDamage);
            if (incoming <= 0)
                return snapshot.Attributes;
            me[BattleSimulator.ExpectedIncomingKey] = incoming;
            return me;
        }
        catch when (!BattleSimulator.Stopped)
        {
            return snapshot.Attributes;
        }
    }

    private static GameSnapshot Shifted(GameSnapshot snapshot, int offset)
    {
        var json = System.Text.Json.JsonSerializer.Serialize(snapshot);
        var copy = System.Text.Json.JsonSerializer.Deserialize<GameSnapshot>(json)!;
        foreach (var card in copy.Board)
            if (card.Socket is { } s)
                card.Socket = Math.Max(0, s - offset);
        return copy;
    }

    private AdvisorResult AnalyzeCore(GameSnapshot snapshot, BuildCatalog catalog, Func<string, string>? cardName, Action<AdvisorResult>? preview)
    {
        cardName ??= n => n;
        if (catalog.Builds.Count == 0)
            return AdvisorResult.Empty;

        // 게임 수치에서 런 중 영구 강화만 뽑아 둔다(자리 효과는 빼고). 보관함 아이템은 혼자 놓인 것으로 본다.
        if (_simulator is not null)
            AnalysisTimer.Measure(Lang.T("게임 수치 맞추기"), () =>
            {
                _simulator.Calibrate(snapshot.Board, snapshot.Skills, snapshot.Attributes);
                foreach (var card in snapshot.Stash.Where(c => c.IsItem))
                    _simulator.Calibrate(new[] { card }, snapshot.Skills, snapshot.Attributes);
            });

        var index = new CatalogIndex(catalog);
        // 6일차부터 검 지팡이가 있으면 살 것 · 목표 빌드는 그것이 없다고 치고 고른다(다음 빌드로 갈아타기). 실제 보드는 대신할 것이 갖춰질 때까지 그대로 둔다.
        var real = snapshot;
        snapshot = WithoutOldCane(snapshot);
        var switching = !ReferenceEquals(real, snapshot);
        var owned = OwnedCards(snapshot).ToList();
        var ownedKeys = new HashSet<string>(owned.Select(o => index.Key(o.Card.DisplayName)));

        var leanings = new BuildLeanings(catalog, _simulator?.Database);
        var buildScores = AnalysisTimer.Measure(Lang.T("빌드 점수"), () => ScoreBuilds(snapshot, catalog, index, owned, ownedKeys, leanings));
        var target = buildScores[0].RawScore > 0 ? buildScores[0] : null;
        // 이제 안 모으는 카드라 "찾아야 할 핵심"과 핵심 살 돈에서 뺀다.
        if (real.Day >= CaneSwitchDay)
            ownedKeys.Add(index.Key("Sword Cane"));
        var probability = buildScores.ToDictionary(b => b.Guide.Id, b => b.Probability);

        var scored = AnalysisTimer.Measure(Lang.T("선택지 점수"), () => ScoreOptions(snapshot, catalog, index, ownedKeys, probability, cardName, leanings, c => _simulator?.Database.FindById(c.TemplateId) is not null));
        // 이벤트 · 상인에서 나올 아이템의 빌드 맞춤(사용자 "빙결이나 물약 빌드를 가려면 미텔로 가야 하는데 추천은 다른 데"):
        // 이름 → 빌드 가능성으로 가중한 가이드 역할 가치(핵심 · 초반 …), 가장 크게 기여한 빌드.
        _buildFit = name =>
        {
            var info = new CardInfo { Name = name, Type = "Item" };
            double sum = 0, best = 0;
            string? bestBuild = null;
            foreach (var b in catalog.Builds)
            {
                // 이미 가진 핵심은 또 나와도 모으는 값이 없다.
                var v = ownedKeys.Contains(index.Key(name)) ? 0 : probability[b.Id] * index.RoleWeight(b, info);
                sum += v;
                if (v > best)
                {
                    best = v;
                    bestBuild = b.DisplayName;
                }
            }
            return (sum, bestBuild);
        };
        // 목표 빌드로 끌어당기는 힘(사용자 "목표 빌드가 있잖니, 10일차는 결국 그쪽으로 가야"):
        // 4일차부터 커져 9일차에 다 찬다(4일 ⅙ · 5일 ⅓ · 6일 ½ · 7일 ⅔ · 8일 ⅚). 목표 빌드에서의 역할(핵심 10 · 지원 …) × 가능성.
        // 예전엔 6일차부터라 5일차 자가 독 빌드 핵심(빠른 주입 시스템)이 "사지 마세요"로 나왔다(사용자 지적).
        // 지금 보드를 약하게 해도 보관함에 모아 두면 손해가 없으니, 이 값이 있으면 "사지 마세요"로 막지 않는다.
        // 1순위 빌드에 핵심이 하나도 없어도, 핵심을 이미 모으고 있는 유력한 빌드가 있으면 그쪽 핵심도 모은다.
        var collecting = Collecting(buildScores);
        var hasWeapon = snapshot.Board.Concat(snapshot.Stash).Any(c => c.IsItem && _simulator?.Database is { } wdb && (wdb.FindById(c.TemplateId) ?? wdb.Find(c.DisplayName))?.AllTags.Contains("Weapon") == true);
        (double, string?) Pull(BuildScore? build, CardInfo card)
        {
            if (build is null || !card.IsItem)
                return (0, null);
            var ramp = CollectRamp(snapshot.Day, build.CoreOwned, build.CoreTotal);
            // 무기에만 듣는 카드(룬 물약 "무기 하나에 흡혈")는 가진 무기가 없으면 재료로 거의 안 친다(사용자 "룬물약 무기 없는데 왜 추천하냐고").
            if (!hasWeapon && _simulator?.OnlyForWeapons(card) == true)
                ramp *= 0.2;
            return ramp <= 0 ? (0, null) : (ramp * index.RoleWeight(build.Guide, card) * 0.4 * (0.5 + build.Probability), build.Guide.DisplayName);
        }
        _coreReserve = CoreReserve(collecting, ownedKeys, index, snapshot.Day);
        _planNames = owned.Select(o => o.Card.DisplayName).Concat(target is null ? Enumerable.Empty<string>()
            : target.Guide.Core.Concat(target.Guide.Mid).Concat(target.Guide.Late)).Select(index.Key).ToHashSet();
        _planKey = index.Key;
        _planChance = target?.Probability ?? 0;
        _planCard = target is { Probability: >= 0.6 } && snapshot.Day >= CoreDay ? card => index.RoleWeight(target.Guide, card) > 0 : null;
        _targetCore = card => target is not null && index.GetRole(target.Guide, card) == Role.Core;
        _targetPull = card =>
        {
            var main = Pull(target, card);
            var other = ReferenceEquals(collecting, target) ? (0, null) : Pull(collecting, card);
            return other.Item1 > main.Item1 ? other : main;
        };
        var options = AnalysisTimer.Measure(Lang.T("선택지 전투 예측"), () => // 싸울 상대를 고르는 화면은 지금 실제 보드로 이길지를 본다.
            AddCombat(scored.All(o => o.Card.IsItem || o.Card.IsSkill) ? snapshot : real, scored, cardName));
        if (options.Count == 0)
            options = PedestalOptions(real, cardName);
        if (preview is not null && options.Count > 0)
            preview(new AdvisorResult { Builds = buildScores, Target = target, Options = options.Select(o => o.Copy()).ToList() });
        PlacementPlan placement;
        var oddsUsed = false;
        (List<CardInfo> Board, double Now, double Then)? ByOdds(List<CardInfo> board, List<CardInfo> stash)
        {
            if (OddsPick(snapshot, board, stash) is not { } pick)
                return null;
            oddsUsed = true;
            return (pick.Board, pick.Now, pick.Then);
        }
        BattleSimulator.PositionFreeRandom = true;
        try
        {
            placement = AnalysisTimer.Measure(Lang.T("배치 추천"), () => PlanPlacement(snapshot, catalog, index, probability, target, cardName, _simulator, ByOdds));
        }
        finally
        {
            BattleSimulator.PositionFreeRandom = false;
        }
        var actual = placement;
        var caneReady = false;
        if (switching)
        {
            BattleSimulator.PositionFreeRandom = true;
            try
            {
                actual = AnalysisTimer.Measure(Lang.T("배치 추천(검 지팡이 있는 채)"), () => PlanPlacement(real, catalog, index, probability, target, cardName, _simulator));
            }
            finally
            {
                BattleSimulator.PositionFreeRandom = false;
            }
            caneReady = AnalysisTimer.Measure(Lang.T("검 지팡이 대신할 보드"), () => CaneReady(real, actual, placement));
        }
        // 살 아이템 점수를 배치 추천과 맞춘다(사용자 "사라고 추천하는 거 배치도 안 할 건데 왜 추천하지"):
        // 사서 보관함에 넣었다고 치고 배치 추천을 다시 돌려, 그 아이템이 보드에 안 들어가면 사지 말라고 하고
        // 들어가면 배치 추천이 실제로 할 교체와 전투력 차이로 설명 · 점수를 바꾼다.
        if (_simulator is not null && snapshot.Board.Count > 0 && options.Count > 0)
            AnalysisTimer.Measure(Lang.T("선택지 · 산 뒤 배치"), () => CheckBuyPlacement(snapshot, catalog, index, probability, target, cardName, options, placement, oddsUsed));
        KeepGoldForCore(snapshot, collecting, target, ownedKeys, index, options);
        SkipOldCane(snapshot.Day, options, switching && !caneReady);
        var quests = AnalysisTimer.Measure(Lang.T("퀘스트 전망"), () => QuestOutlook(snapshot));
        var questKeep = quests.Where(q => q.Gain > 0 && QuestStillOpen(snapshot.Day, q.Quest.Target - q.Progress) || GrowingQuest(snapshot.Day, q.Card, q.Quest)).Select(q => (object)q.Card).ToHashSet(ReferenceEqualityComparer.Instance);
        // 원정 입장권(추락 지점 티켓 "6일째에 추락 지점 원정에 갈 수 있음" — 조우를 고르면 사라짐)은 전투력이 0 이어도 팔지 않는다:
        // 팔면 원정(무료로 고르는 전설 보상)을 잃는다. 예전엔 "팔아도 되는 것"에 올라갔다(사용자 지적).
        var questGain = new Dictionary<object, double>(ReferenceEqualityComparer.Instance); // 아직 한 단계도 못 깬 퀘스트의 이득
        if (_simulator is not null)
            foreach (var card in snapshot.Stash.Concat(snapshot.Board))
                if ((_simulator.Database.FindById(card.TemplateId) ?? _simulator.Database.Find(card.DisplayName)) is { Abilities: { } ab } &&
                    ab.ValueKind == System.Text.Json.JsonValueKind.Object && ab.GetRawText().Contains("\"TTriggerOnEncounterSelected\""))
                    questKeep.Add(card);
            else if (questKeep.Contains(card) && !quests.Any(q => q.Card == card && GrowingQuest(snapshot.Day, q.Card, q.Quest)))
                    questGain[card] = quests.Where(q => q.Card == card).Max(q => q.Gain);
        var stashGain = AnalysisTimer.Measure(Lang.T("보관함 아이템 가치"), () => StashGainFor(snapshot));
        var ownedAdvice = AnalysisTimer.Measure(Lang.T("팔 것 고르기"), () => AdviseOwned(owned, catalog, index, probability, target, placement, stashGain, questKeep));
        AnalysisTimer.Measure(Lang.T("보관함 남길 것"), () => { JudgeStash(snapshot, ownedAdvice, placement, stashGain, questKeep, questGain); return true; });
        FundBestBuy(real, options, ownedAdvice, cardName, target is { Probability: >= 0.6 } ? _targetCore : null);

        var missing = new List<string>();
        var missingItems = new List<string>();
        var missingSkills = new List<string>();
        if (target is not null)
        {
            missingItems.AddRange(target.Guide.Core.Where(n => !ownedKeys.Contains(index.Key(n))));
            missing.AddRange(missingItems.Select(cardName));
            missingSkills.AddRange(target.Guide.SkillsKey.Where(n => !ownedKeys.Contains(index.Key(n))));
            missing.AddRange(missingSkills.Select(n => Lang.F($"{cardName(n)} (스킬)")));
        }

        return new AdvisorResult
        {
            Builds = buildScores,
            Target = target,
            Options = options,
            Owned = ownedAdvice,
            MissingCore = missing,
            MissingCoreItems = missingItems,
            MissingCoreSkills = missingSkills,

            Placement = actual,
            CaneReady = caneReady,
            Reroll = AnalysisTimer.Measure(Lang.T("리롤 평가"), () => AdviseReroll(snapshot, options)),
            Notes = AnalysisTimer.Measure(Lang.T("메모(빌드 · 퀘스트)"), () => MakeNotes(snapshot, target, options, cardName)
                .Concat(PlanNote(target, leanings, snapshot, cardName)).Concat(QuestNotes(snapshot, cardName)).Concat(CurveNote(snapshot)).Concat(SellHereNote(snapshot, ownedAdvice, cardName)).ToList())
                .Concat(DeferSellTransform ? new List<string>() : AnalysisTimer.Measure(Lang.T("팔아서 바꾸기 메모"), () => SellTransformNotes(snapshot, cardName).ToList())).ToList(),
        };
    }

    /// <summary>지금 들어와 있는 상인이 비싸게 사 주는 것 중 팔아도 되는 카드.</summary>
    private IEnumerable<string> SellHereNote(GameSnapshot snapshot, IReadOnlyList<OwnedAdvice> owned, Func<string, string> cardName)
    {
        var merchant = _simulator?.Database.FindById(snapshot.EncounterId);
        var here = owned.Where(o => o.SellCandidate).Select(o => (o.Card, Bonus: MerchantTrade.SellBonus(merchant, o.Card))).Where(x => x.Bonus > 0).ToList();
        if (here.Count > 0)
            yield return Lang.F($"이 상인은 비싸게 사 줍니다 — 지금 팔기: {string.Join(", ", here.Select(x => $"{cardName(x.Card.DisplayName)}(+{x.Bonus}G)"))}");
    }

    /// <summary>
    /// 성장 곡선 메모: 지금 보드 전투력(혼자 돌린 시뮬)을 지난 기록의 같은 날 · 다음 날 중앙값과 견준다
    /// (사용자 "5일차까지는 좋았는데 7일차에 너무 약한데 … 이런 것도 피드백").
    /// </summary>
    private IEnumerable<string> CurveNote(GameSnapshot snapshot)
    {
        if (_simulator is null || !snapshot.InRun || PowerCurve.Day(snapshot.Day) is not { } today)
            yield break;
        var board = snapshot.Board.Where(c => c.IsItem).OrderBy(c => c.Socket ?? 99).ToList();
        if (board.Count == 0)
            yield break;
        double power;
        var previousDay = BattleSimulator.AmbientDay;
        var previousPlayer = BattleSimulator.AmbientPlayer;
        try
        {
            BattleSimulator.AmbientDay = snapshot.Day;
            BattleSimulator.AmbientPlayer = snapshot.Attributes;
            _simulator.Calibrate(board, snapshot.Skills, snapshot.Attributes);
            power = _simulator.Run(board, snapshot.Skills).Power;
        }
        finally
        {
            BattleSimulator.AmbientDay = previousDay;
            BattleSimulator.AmbientPlayer = previousPlayer;
        }
        var ratio = today.Mine > 0 ? power / today.Mine : 1;
        var next = PowerCurve.Day(snapshot.Day + 1);
        var text = Lang.F($"성장 곡선: 지금 전투력 {power:N0} — 지난 기록 {snapshot.Day}일차 내 보드 중앙값 {today.Mine:N0}의 {ratio:P0}") +
                   Lang.F($", 상대 중앙값 {today.Theirs:N0}") + (next is { } n ? Lang.F($" · {snapshot.Day + 1}일차 상대 중앙값 {n.Theirs:N0}") : "");
        if (ratio < 0.7)
            text += Lang.T(" — 뒤처짐: 이번 상점 · 이벤트는 지금 전투력을 크게 올리는 쪽(강화 · 큰 아이템)을 우선");
        yield return text;
    }

    // ───────────────────────── 빌드 점수 ─────────────────────────

    /// <summary>빌드를 정하는 카드를 가졌을 때 빌드 점수에 더하는 값(핵심 한 장이 10 안팎).</summary>
    private const double AnchorBonus = 25;

    private static List<BuildScore> ScoreBuilds(
        GameSnapshot snapshot, BuildCatalog catalog, CatalogIndex index,
        List<OwnedCard> owned, HashSet<string> ownedKeys, BuildLeanings leanings)
    {
        var raw = new List<(BuildGuide Guide, double Score, int CoreOwned, List<string> Contributors, List<string> CoreHave)>();
        foreach (var build in catalog.Builds)
        {
            double score = 0;
            var contributors = new List<string>();
            // 같은 카드를 여러 장 갖고 있어도 빌드 판단엔 한 번만 센다(가장 좋은 위치/티어 기준).
            foreach (var group in owned.GroupBy(o => index.Key(o.Card.DisplayName)))
            {
                var best = group
                    .Select(o => index.RoleWeight(build, o.Card) * TierMultiplier(o.Card.Tier) *
                                 (o.InStash ? StashFactor : 1.0) + EnchantBonus(build, o.Card, index))
                    .Max();
                if (best > 0)
                {
                    score += best;
                    contributors.Add(group.First().Card.DisplayName);
                }
            }

            foreach (var pair in build.Synergies.Where(p => p.Count == 2))
            {
                if (ownedKeys.Contains(index.Key(pair[0])) && ownedKeys.Contains(index.Key(pair[1])))
                    score += catalog.Weights.Synergy;
            }

            // 빌드를 정하는 카드(물약 증류소)를 가졌으면 그쪽으로(사용자 "물약증류소 집었는데 이거 쓰면 물약빌드로 가면 좋은데").
            if (build.Anchor.Any(n => ownedKeys.Contains(index.Key(n))))
                score += AnchorBonus;

            // 가이드에 이름이 없는 스킬도 성향(독 · 화상 · 감속 …)이 맞으면 그 빌드 쪽으로.
            foreach (var skill in snapshot.Skills.Where(k => index.GetRole(build, k) is null).DistinctBy(k => index.Key(k.DisplayName)))
                score += leanings.Skill(build, skill).Value;
            score = Math.Max(0, score) * build.Trust;

            var coreHave = build.Core.Where(n => ownedKeys.Contains(index.Key(n))).ToList();
            raw.Add((build, score, coreHave.Count, contributors, coreHave));
        }

        var probabilities = Softmax(raw.Select(r => r.Score).ToArray(), Temperature(snapshot.Day, raw.Max(r => r.Score)));
        return raw
            .Select((r, i) => new BuildScore
            {
                Guide = r.Guide,
                RawScore = Math.Round(r.Score, 1),
                Probability = probabilities[i],
                CoreOwned = r.CoreOwned,
                CoreTotal = r.Guide.Core.Count,
                CoreHave = r.CoreHave,
                Contributors = r.Contributors,
            })
            .OrderByDescending(b => b.Probability)
            .ThenByDescending(b => b.RawScore)
            .ToList();
    }

    /// <summary>
    /// 소프트맥스 온도. 초반(1~3일)은 12 정도로 넓게, 10일 이후엔 4까지 좁힌다.
    /// 아무 근거가 없으면(전부 0점) 모든 빌드를 같은 확률로 둔다.
    /// </summary>
    internal static double Temperature(int day, double maxScore)
    {
        if (maxScore <= 0)
            return double.PositiveInfinity;
        return Math.Max(4.0, 14.0 - day);
    }

    internal static double[] Softmax(double[] scores, double temperature)
    {
        if (scores.Length == 0)
            return scores;
        if (double.IsPositiveInfinity(temperature))
            return scores.Select(_ => 1.0 / scores.Length).ToArray();
        var max = scores.Max();
        var exp = scores.Select(s => Math.Exp((s - max) / temperature)).ToArray();
        var sum = exp.Sum();
        return exp.Select(e => e / sum).ToArray();
    }

    // ───────────────────────── 선택지 점수 ─────────────────────────

    private static List<OptionAdvice> ScoreOptions(
        GameSnapshot snapshot, BuildCatalog catalog, CatalogIndex index,
        HashSet<string> ownedKeys, Dictionary<string, double> probability, Func<string, string> cardName, BuildLeanings leanings, Func<CardInfo, bool> known)
    {
        var scored = new List<(CardInfo Card, double Score, string? BestBuild, bool Guess, List<string> Reasons)>();
        foreach (var card in snapshot.Selection)
        {
            double total = 0;
            double bestContribution = 0;
            string? bestBuild = null;
            var reasons = new List<string>();
            var guess = false;

            foreach (var build in catalog.Builds)
            {
                var p = probability[build.Id];
                double value;
                List<string> why;
                if (card.IsItem || card.IsSkill)
                {
                    (value, why) = ValueInBuild(snapshot, catalog, index, build, card, ownedKeys, cardName);
                    // 가이드에 없는 스킬: 가려는 빌드의 성향과 맞는 만큼.
                    if (card.IsSkill && index.GetRole(build, card) is null && leanings.Skill(build, card) is { Value: > 0, Mechanic: { } mechanic } fit)
                    {
                        value += fit.Value;
                        why.Add(Lang.F($"빌드 성향({KindName(mechanic)})에 맞는 스킬"));
                    }
                }
                else
                {
                    guess = true;
                    (value, why) = EncounterValue(build, card, known(card));
                }

                if (value <= 0)
                    continue;
                total += p * value;
                // 이유는 가능성이 어느 정도 되는 빌드 것만 보여 준다(희박한 빌드 얘기는 잡음).
                if (p >= 0.12)
                    reasons.AddRange(why.Select(w => $"[{build.DisplayName}] {w}"));
                if (p * value > bestContribution)
                {
                    bestContribution = p * value;
                    bestBuild = build.DisplayName;
                }
            }

            if (card.IsItem && card.Heroes.Count > 0 && snapshot.Hero is not null &&
                !card.Heroes.Contains(snapshot.Hero) && !card.Heroes.Contains("Common"))
            {
                reasons.Add(Lang.F($"다른 영웅 아이템({string.Join(", ", card.Heroes)})"));
            }

            if (reasons.Count == 0)
                reasons.Add(card.IsItem || card.IsSkill ? Lang.T("가이드에 없는 카드") : Lang.T("이름으로는 판단할 근거가 없음"));

            scored.Add((card, Math.Round(total, 2), bestBuild, guess, reasons.Distinct().ToList()));
        }

        var ordered = scored.OrderByDescending(s => s.Score).ToList();
        var top = ordered.Count > 0 ? ordered[0].Score : 0;
        return ordered
            .Select((s, i) => new OptionAdvice
            {
                Card = s.Card,
                Score = s.Score,
                Rank = i + 1,
                Verdict = Verdict(s.Score, i == 0 && top > 0),
                BestBuild = s.BestBuild,
                IsGuess = s.Guess,
                Affordable = snapshot.SelectionIsFree || s.Card.BuyPrice is null || s.Card.BuyPrice <= snapshot.Gold,
                Reasons = s.Reasons,
            })
            .ToList();
    }

    private static OptionVerdict Verdict(double score, bool isTop)
    {
        if (isTop && score >= 2.0)
            return OptionVerdict.Best;
        if (score >= 3.0)
            return OptionVerdict.Good;
        if (score > 0.5)
            return OptionVerdict.Okay;
        return OptionVerdict.Skip;
    }

    /// <summary>아이템/스킬 한 장이 빌드 하나에서 갖는 가치와 그 이유.</summary>
    private static (double Value, List<string> Reasons) ValueInBuild(
        GameSnapshot snapshot, BuildCatalog catalog, CatalogIndex index,
        BuildGuide build, CardInfo card, HashSet<string> ownedKeys, Func<string, string> cardName)
    {
        var reasons = new List<string>();
        var key = index.Key(card.DisplayName);
        var role = index.GetRole(build, card);
        double value = role is null ? 0 : index.RoleWeight(build, card);
        if (role is not null)
            reasons.Add(RoleLabel(role.Value));

        // 가이드의 단계와 지금 날짜가 맞으면 조금 더, 너무 늦은 초반 카드는 덜 쳐 준다.
        if (role == Role.Early && snapshot.Day <= 4) value *= 1.2;
        if (role == Role.Early && snapshot.Day >= 9) value *= 0.7;
        if (role == Role.Late && snapshot.Day >= 8) value *= 1.2;

        // 이미 가진 카드와의 시너지.
        foreach (var pair in build.Synergies.Concat(build.Adjacent).Where(p => p.Count == 2))
        {
            var a = index.Key(pair[0]);
            var b = index.Key(pair[1]);
            string? partner = a == key ? pair[1] : b == key ? pair[0] : null;
            if (partner is not null && ownedKeys.Contains(index.Key(partner)))
            {
                value += catalog.Weights.Synergy;
                var shown = cardName(partner);
                reasons.Add(Lang.F($"보유 중인 {shown}{Josa.WaGwa(shown)} 시너지"));
            }
        }

        // 같은 아이템을 또 사면 합쳐서 업그레이드된다.
        if (card.IsItem && ownedKeys.Contains(key) && role is not null)
        {
            var upgrade = build.UpgradePriority.Any(n => index.Key(n) == key) ? 6 : 3;
            value += upgrade;
            reasons.Add(upgrade > 3 ? Lang.T("업그레이드 최우선 아이템(보유 중)") : Lang.T("보유 중 → 업그레이드 재료"));
        }

        if (role is not null && EnchantBonus(build, card, index) > 0)
        {
            value += 2;
            reasons.Add(Lang.F($"가이드 추천 인챈트({card.Enchantment})"));
        }

        return (value, reasons);
    }

    /// <summary>
    /// 상인·이벤트·전투 선택지. 게임 자료에 있어 효과를 셀 수 있는 것은 이름으로 추정하지 않는다: 재생 팅크(재생 +레벨 × 3)가
    /// 이름에 'Regen' 이 있다고 자가 독 (재생) 빌드 몫을 약 2점 더 받아(견습생 Apprentice · Officer 는 'Ice' 로 빙결 몫까지) 초반에도 1순위였다(사용자 "초반에 덱 완성도 안됐는데 재생팅크 자꾸 가면 뒷심 부족한데").
    /// </summary>
    internal static (double Value, List<string> Reasons) EncounterValue(BuildGuide build, CardInfo card, bool known)
    {
        if (known)
            return (0, new List<string>());
        var name = card.DisplayName;
        var hit = build.Keywords.FirstOrDefault(k => name.Contains(k, StringComparison.OrdinalIgnoreCase));
        if (hit is null)
            return (0, new List<string>());
        return (3, new List<string> { Lang.F($"이름에 '{hit}' 포함 (추정)") });
    }

    // ───────────────────────── 보유 카드 ─────────────────────────

    private static List<OwnedAdvice> AdviseOwned(
        List<OwnedCard> owned, BuildCatalog catalog, CatalogIndex index,
        Dictionary<string, double> probability, BuildScore? target,
        PlacementPlan? placement = null, Func<CardInfo, double?>? boardGain = null, ISet<object>? questKeep = null)
    {
        var result = new List<OwnedAdvice>();
        var planned = placement is { Board.Count: > 0 }
            ? placement.Board.Select(p => p.Card).ToHashSet(ReferenceEqualityComparer.Instance)
            : null;
        foreach (var o in owned)
        {
            double value = 0;
            var usedByLikelyBuild = false;
            foreach (var build in catalog.Builds)
            {
                var w = index.RoleWeight(build, o.Card);
                value += probability[build.Id] * w;
                if (w > 0 && probability[build.Id] >= 0.2)
                    usedByLikelyBuild = true;
            }

            var role = target is null ? null : index.GetRole(target.Guide, o.Card);
            // 팔아도 되는 것: 아이템이고, 추천 배치(보드)에 안 들어가고, 목표 빌드의 필러 아닌 역할도 없고, 유력 빌드에도 안 쓰인다.
            // 스킬은 팔 수 없고, 아직 목표가 없으면 판단을 미룬다.
            var onPlannedBoard = planned is not null ? planned.Contains(o.Card) : !o.InStash;
            var keepForTarget = role is not null && role != Role.Filler;
            var useless = false;
            if (onPlannedBoard && !o.InStash && o.Card.IsItem)
            {
                // 보드에 남겨도 아무 일을 안 하면(전투력 기여 0, 시뮬레이터가 없으면 어느 빌드에도 안 쓰임) 팔아도 된다.
                var contribution = boardGain?.Invoke(o.Card);
                useless = contribution is double c ? c <= 0.5 : value <= 0;
            }
            // 진행 중 퀘스트를 끝내면 세지는 아이템은 남긴다(예: 영혼석).
            var questPending = questKeep?.Contains(o.Card) == true;
            var sell = target is not null && o.Card.IsItem && (!onPlannedBoard || useless) && !keepForTarget && !usedByLikelyBuild && !questPending;
            var reason = "";
            if (sell)
            {
                // 보드에 넣으면 지금보다 세지는 것은 남긴다(자리·가이드 때문에 배치에서 빠졌을 뿐).
                var gain = boardGain?.Invoke(o.Card);
                if (useless)
                    reason = Lang.T("보드에 있어도 전투력에 도움이 안 되고 목표 빌드에 안 쓰임");
                else if (gain is > 0)
                    sell = false;
                else
                {
                    reason = o.InStash ? Lang.T("목표 빌드에 안 쓰이고 보드에도 안 들어감") : Lang.T("추천 배치에서 빠지고 목표 빌드에 안 쓰임");
                    if (gain is double g)
                        reason += Lang.F($" · 보드에 넣으면 전투력 {(g >= 0 ? "+" : "−")}{Math.Abs(g):0}");
                }
            }
            result.Add(new OwnedAdvice
            {
                Card = o.Card,
                RoleInTarget = role is null ? null : RoleLabel(role.Value),
                Value = Math.Round(value, 2),
                SellCandidate = sell,
                SellReason = reason,
                InStash = o.InStash,
            });
        }
        return result.OrderByDescending(r => r.Value).ToList();
    }

    private static IReadOnlyList<string> MakeNotes(
        GameSnapshot snapshot, BuildScore? target, List<OptionAdvice> options, Func<string, string> cardName)
    {
        var notes = new List<string>();
        if (!snapshot.InRun)
        {
            notes.Add(Lang.T("진행 중인 런이 없습니다. 게임에서 런을 시작하면 자동으로 갱신됩니다."));
            return notes;
        }

        if (target is null)
        {
            notes.Add(Lang.T("아직 빌드 근거가 없습니다. 아래 추천은 모든 빌드를 같은 비중으로 본 결과입니다."));
        }
        // 빌드 근거(그 빌드의 핵심 아이템을 하나라도 가짐)가 없으면 결정 시점 안내를 띄우지 않는다
        // (사용자 "빌드 근거 없을 때는 안 나오게" — 2일차 핵심 0개인데 "마법 융단에 집중하세요").
        else if (target.CoreOwned > 0)
        {
            var commit = target.Guide.CommitByDay;
            if (snapshot.Day >= commit)
                notes.Add(Lang.F($"{snapshot.Day}일차: {target.Guide.DisplayName} 가이드의 결정 시점({commit}일)이 지났습니다. 이 빌드에 집중하세요."));
            else if (snapshot.Day >= commit - 1)
                notes.Add(Lang.F($"곧 {target.Guide.DisplayName} 빌드로 결정할 시점({commit}일)입니다."));
        }

        if (options.Count > 0 && options[0].Verdict == OptionVerdict.Best && !options[0].Affordable)
        {
            var shown = cardName(options[0].Card.DisplayName);
            notes.Add(Lang.F($"1순위 {shown}{Josa.EunNeun(shown)} 골드가 부족합니다."));
        }
        if (options.Count > 0 && options.All(o => o.Verdict == OptionVerdict.Skip) && snapshot.RerollCost is not null)
            notes.Add(Lang.F($"쓸 만한 선택지가 없습니다. 리롤({snapshot.RerollCost}골드)을 고려하세요."));
        return notes;
    }

    // ───────────────────────── 공통 ─────────────────────────

    private static IEnumerable<OwnedCard> OwnedCards(GameSnapshot snapshot)
    {
        foreach (var c in snapshot.Board) yield return new OwnedCard(c, false);
        foreach (var c in snapshot.Stash) yield return new OwnedCard(c, true);
        foreach (var c in snapshot.Skills) yield return new OwnedCard(c, false);
    }

    private static double TierMultiplier(string? tier) => tier switch
    {
        "Silver" => 1.15,
        "Gold" => 1.3,
        "Diamond" => 1.45,
        "Legendary" => 1.6,
        _ => 1.0,
    };

    private static double EnchantBonus(BuildGuide build, CardInfo card, CatalogIndex index)
    {
        if (string.IsNullOrEmpty(card.Enchantment))
            return 0;
        foreach (var (item, enchants) in build.Enchants)
        {
            if ((item == "*" || index.Key(item) == index.Key(card.DisplayName)) &&
                enchants.Any(e => string.Equals(e, card.Enchantment, StringComparison.OrdinalIgnoreCase)))
                return 2;
        }
        return 0;
    }

    internal static string RoleLabel(Role role) => role switch
    {
        Role.Core => Lang.T("핵심 아이템"),
        Role.Early => Lang.T("초반 아이템"),
        Role.Mid => Lang.T("중반 아이템"),
        Role.Late => Lang.T("후반 아이템"),
        Role.Support => Lang.T("보조 아이템"),
        Role.Filler => Lang.T("필러"),
        Role.SkillKey => Lang.T("핵심 스킬"),
        Role.SkillOk => Lang.T("쓸만한 스킬"),
        _ => "",
    };

    private readonly record struct OwnedCard(CardInfo Card, bool InStash);

    internal enum Role { Core, Early, Mid, Late, Support, Filler, SkillKey, SkillOk }

    /// <summary>빌드마다 이름 → 역할 표를 미리 만들어 둔다.</summary>
    private sealed class CatalogIndex
    {
        private readonly Dictionary<string, string> _aliases;
        private readonly Dictionary<string, Dictionary<string, Role>> _roles = new();
        private readonly RoleWeights _weights;

        public CatalogIndex(BuildCatalog catalog)
        {
            _weights = catalog.Weights;
            _aliases = catalog.Aliases.ToDictionary(a => NameKey.Of(a.Key), a => NameKey.Of(a.Value));
            foreach (var build in catalog.Builds)
            {
                var map = new Dictionary<string, Role>();
                // 앞에 둔 역할이 우선한다(핵심으로도, 보조로도 적혀 있으면 핵심).
                void Add(IEnumerable<string> names, Role role)
                {
                    foreach (var n in names)
                        map.TryAdd(Key(n), role);
                }
                Add(build.Core, Role.Core);
                Add(build.SkillsKey, Role.SkillKey);
                Add(build.Late, Role.Late);
                Add(build.Mid, Role.Mid);
                Add(build.Early, Role.Early);
                Add(build.SkillsOk, Role.SkillOk);
                Add(build.Support, Role.Support);
                Add(build.Filler, Role.Filler);
                _roles[build.Id] = map;
            }
        }

        public string Key(string? name)
        {
            var key = NameKey.Of(name);
            return _aliases.TryGetValue(key, out var alias) ? alias : key;
        }

        public Role? GetRole(BuildGuide build, CardInfo card)
        {
            if (!_roles[build.Id].TryGetValue(Key(card.DisplayName), out var role))
                return null;
            // 스킬 목록에 있는 이름이 아이템으로 나오거나 그 반대인 경우(같은 이름의 아이템·스킬)는 역할을 인정하지 않는다.
            var isSkillRole = role is Role.SkillKey or Role.SkillOk;
            if (card.IsSkill && !isSkillRole && card.Type is not null)
                return null;
            if (card.IsItem && isSkillRole)
                return null;
            return role;
        }

        public double RoleWeight(BuildGuide build, CardInfo card) => GetRole(build, card) switch
        {
            Role.Core => _weights.Core,
            Role.Early => _weights.Early,
            Role.Mid => _weights.Mid,
            Role.Late => _weights.Late,
            Role.Support => _weights.Support,
            Role.Filler => _weights.Filler,
            Role.SkillKey => _weights.SkillKey,
            Role.SkillOk => _weights.SkillOk,
            _ => 0,
        };
    }

    /// <summary>전투력 변화와 승률 변화를 반씩: 승률 1%p 는 전투력 2% 로 친다(전투력 비 → 승패 로지스틱 기울기 2 에서). 승률 몫은 보드 전투력의 절반까지.</summary>
    internal static double WinBlend(double gain, double winDelta, double power, int day = 3) =>
        gain * (1 - WinShare(day)) + Math.Clamp(winDelta * 2 * power, -0.5 * power, 0.5 * power) * WinShare(day);

    /// <summary>
    /// 승률 쪽 몫. 1일차는 전투력 숫자가 승패를 거의 못 맞힌다(37판 중 22, 과거 상대와 붙여 보는 예측은 29 — 12-23 사용자 "1일차 전투력 평가는 다시 되어야겠네"):
    /// 보드가 작아 독 대 보호막 같은 상성이 크다. 시간 폭 · 버티기 비중 · 독에 보호막 빼기를 바꿔 봐도 숫자 하나로는 나아지지 않았다.
    /// 12-24, 지난 플레이어 전투 683판: 1~5일차와 9일차부터는 승률 쪽을 더 볼수록 승패를 잘 가렸다(9일차~ AUC 반반 0.877 → 0.75 에서 0.883,
    /// 맞힘은 전투력만 137 · 예측만 155 / 188판). 6~8일차만 반반이 가장 나았다. 19판 13일차 룬 칼날: 승률 42% → 36% 인데 전투력 몫으로 41점.
    /// </summary>
    internal static double WinShare(int day) => day is >= 6 and <= 8 ? 0.5 : 0.75;

    private void CheckBuyPlacement(GameSnapshot snapshot, BuildCatalog catalog, CatalogIndex index,
        Dictionary<string, double> probability, BuildScore? target, Func<string, string> cardName,
        List<OptionAdvice> options, PlacementPlan placement, bool oddsUsed = false)
    {
        var before = (placement.Planned ?? placement.Current)?.Power;
        if (before is null)
            return;
        // 아래에서 산 것을 목록에 넣고 빼 본다. 보드 칸이 다 열리면(Lv3~) 이 스냅샷은 화면 · 조합 계산 · 다시 계산과 같은 객체라, 그 사이 읽던 쪽이
        // "Collection was modified"(12-23 5일차) · "Index was out of range"(12-24 6일차)로 끊겼다: 목록은 따로 갖는다.
        snapshot = snapshot.WithOwnLists();
        var changed = false;
        // 전투력만 보면 피해만 오르는 것을 늘 고른다. 실제 플레이어전 승패를 전투력 비는 76%, 과거 상대와 붙여 보는 예측은 86% 맞혔다(12-23, 351건):
        // 살 것마다 비슷한 날짜의 과거 플레이어 상대 승률이 얼마나 바뀌는지를 전투력과 반씩 본다.
        var skillsNow = snapshot.Skills;
        var boardNow = placement.Board.Select(p => p.Card).ToList();
        if (boardNow.Count == 0)
            boardNow = snapshot.Board.Where(c => c.IsItem).OrderBy(c => c.Socket ?? 99).ToList();
        double? winNow = options.Any(o => o.Fight is null && !o.ForTransform && o.PowerGain is > 0 && (o.Card.IsItem || o.Card.IsSkill))
            ? AnalysisTimer.Measure(Lang.T("살 것 · 지금 승률"), () => Rate(_simulator!, snapshot, boardNow, skillsNow)?.Chance) : null;
        double Blend(OptionAdvice o, double gain, IReadOnlyList<CardInfo> board, IReadOnlyList<CardInfo> skills)
        {
            if (winNow is not { } now || AnalysisTimer.Measure(Lang.T("살 것 · 산 뒤 승률"), () => Rate(_simulator!, snapshot, board, skills)?.Chance) is not { } then)
                return gain;
            var blended = WinBlend(gain, then - now, before.Value, snapshot.Day);
            o.Reasons = new[] { Lang.F($"비슷한 날 과거 상대 승률 {now:P0} → {then:P0}") }.Concat(o.Reasons).ToList();
            return blended;
        }
        foreach (var o in options.Where(o => o.Card.IsSkill && o.Fight is null && o.PowerGain is > 0).OrderByDescending(o => o.Score).Take(3).ToList())
        {
            // 며칠 뒤 몫은 지금 승률에 안 나타나니 섞지 않고 그대로 더한다.
            var gain = Blend(o, o.PowerGain!.Value - o.LaterGain, boardNow, WithSkill(skillsNow, o.Card)) + o.LaterGain;
            o.Score = Math.Round(o.Score + (gain - o.PowerGain.Value) / PowerPerPoint, 1);
            o.PowerGain = gain;
            changed = true;
        }
        foreach (var o in options.Where(o => o.Card.IsItem && !o.ForTransform && o.Fight is null && o.PowerGain is > 0).OrderByDescending(o => o.Score).Take(3).ToList())
        {
            PlacementPlan plan;
            // 가진 것과 합쳐지면 새 한 장이 아니라 등급이 오른 그 카드로 배치해 본다: 예전엔 꽉 찬 보드에 한 장 더 넣는 셈이라 "보드에 안 넣음"이 돼
            // 1~6일차에 합칠 수 있는 카드를 43번 안 샀고 그중 41번이 전투력 +0 이었다(독사 지팡이 골드 +621 을 0점으로, 12-24 셀프 점검).
            var merge = MergeResult(snapshot.Board.Where(c => c.IsItem), snapshot.Stash.Where(c => c.IsItem), o.Card);
            var bought = merge?.Merged ?? o.Card;
            var home = merge is { } m && snapshot.Board.Contains(m.Owned) ? snapshot.Board : snapshot.Stash;
            var at = merge is { } mm ? home.IndexOf(mm.Owned) : -1;
            if (at >= 0)
                home[at] = bought;
            else
                snapshot.Stash.Add(bought);
            BattleSimulator.PositionFreeRandom = true;
            try
            {
                // 지금 배치가 이길 확률로 뽑은 것이면 산 뒤 배치도 같은 방식으로 뽑아야 전투력 차이가 부풀지 않는다.
                plan = PlanPlacement(snapshot, catalog, index, probability, target, cardName, _simulator,
                    oddsUsed ? (b, s) => OddsPick(snapshot, b, s) is { } p ? (p.Board, p.Now, p.Then) : null : null);
            }
            finally
            {
                BattleSimulator.PositionFreeRandom = false;
                if (at >= 0)
                    home[at] = merge!.Value.Owned;
                else
                    snapshot.Stash.RemoveAt(snapshot.Stash.Count - 1);
            }
            var oldGain = o.PowerGain ?? 0;
            var extra = o.Score - oldGain / PowerPerPoint; // 과거 상대 승수 같은 덧점은 그대로 둔다.
            if (!plan.Board.Any(p => ReferenceEquals(p.Card, bought)) && o.TargetPull >= 0.5)
            {
                // 목표 빌드 재료면 배치엔 아직 안 들어가도 모아 둘 가치가 있다(사용자 "10일차는 결국 그쪽으로").
                o.PowerGain = 0;
                o.Score = Math.Round(o.TargetPull, 1);
                o.Reasons = new[] { Lang.F($"배치엔 아직 안 들어가지만 목표 빌드 재료 — 보관함에 모아 두기 (+{o.TargetPull:0.0})") }.Concat(o.Reasons).ToList();
                changed = true;
                continue;
            }
            if (!plan.Board.Any(p => ReferenceEquals(p.Card, bought)) && o.FreeWorth > 0)
            {
                o.PowerGain = o.FreeWorth;
                o.Score = Math.Round(o.FreeWorth / PowerPerPoint, 1);
                o.Reasons = new[] { Lang.F($"공짜 — 보드엔 안 쓰고 팔면 골드로 전투력 +{o.FreeWorth:0} 몫") }.Concat(o.Reasons).ToList();
                changed = true;
                continue;
            }
            if (!plan.Board.Any(p => ReferenceEquals(p.Card, bought)) && o.StashWorth > 0)
            {
                o.PowerGain = o.StashWorth;
                o.Score = Math.Round(o.StashWorth / PowerPerPoint, 1);
                o.Reasons = new[] { Lang.F($"보관함에 두고 촉매 · 납을 받음 → 기대 전투력 +{o.StashWorth:0}") }.Concat(o.Reasons).ToList();
                changed = true;
                continue;
            }
            if (!plan.Board.Any(p => ReferenceEquals(p.Card, bought)))
            {
                o.PowerGain = 0;
                o.Score = Math.Round(Math.Min(0, extra), 1);
                o.Reasons = new[] { Lang.T("사도 배치 추천이 보드에 안 넣음 — 지금 보드(다른 조합)가 더 셈 · 사지 마세요") }.Concat(o.Reasons).ToList();
                changed = true;
                continue;
            }
            var after = (plan.Planned ?? plan.Current)?.Power ?? before.Value;
            var gain = Blend(o, after - before.Value, plan.Board.Select(p => p.Card).ToList(), skillsNow);
            var outs = plan.ToStash.Where(c => !ReferenceEquals(c, bought)).Select(c => cardName(c.DisplayName)).ToList();
            var ins = plan.FromStash.Where(c => !ReferenceEquals(c, bought)).Select(c => cardName(c.DisplayName)).ToList();
            o.Displaced = plan.ToStash.Where(c => !ReferenceEquals(c, bought) && c.Id is not null).Select(c => c.Id!).ToList();
            o.Partners = plan.FromStash.Where(c => !ReferenceEquals(c, bought) && c.Id is not null).Select(c => c.Id!).ToList();
            if (Math.Abs(gain - oldGain) < 1 && outs.Count == 0 && ins.Count == 0)
                continue;
            var how = (outs.Count > 0 ? Lang.F($"{string.Join(", ", outs)} 빼고 ") : "") + (ins.Count > 0 ? Lang.F($"{string.Join(", ", ins)}와 함께 ") : "") + Lang.T("넣음");
            o.PowerGain = gain;
            o.Score = Math.Round(gain / PowerPerPoint + extra, 1);
            o.Reasons = new[] { Lang.F($"사면 배치 추천: {how} → 전투력 {(gain >= 0 ? "+" : "−")}{Math.Abs(gain):0}") }.Concat(o.Reasons).ToList();
            changed = true;
        }
        // 전투력 점수로는 살 만하지 않은 아이템도 이길 확률을 뚜렷이 올리면 산다(배치 추천도 같은 기준으로 보관함에서 꺼내 쓴다).
        var weak = options.Where(o => o.Card.IsItem && o.Affordable && !o.ForTransform && o.Fight is null && o.Score <= 2 &&
            MergeResult(snapshot.Board.Where(c => c.IsItem), snapshot.Stash.Where(c => c.IsItem), o.Card) is null).ToList();
        if (weak.Count > 0)
        {
            BattleSimulator.PositionFreeRandom = true;
            try
            {
                if (AnalysisTimer.Measure(Lang.T("살 것 · 이길 확률로 찾기"), () => OddsPick(snapshot, boardNow, weak.Select(o => o.Card))) is { } pick)
                {
                    var o = weak.First(x => ReferenceEquals(x.Card, pick.Card));
                    var gain = WinBlend(0, pick.Then - pick.Now, before.Value, snapshot.Day);
                    var outs = boardNow.Where(c => !pick.Board.Contains(c)).ToList();
                    o.PowerGain = gain;
                    o.OddsGain = pick.Then - pick.Now;
                    // 초반엔 보드 전투력이 작아 확률이 13%p 올라도 0.7점이라 살 것이 아닌 것처럼 나왔다.
                    o.Score = Math.Round(Math.Max(gain / PowerPerPoint, o.OddsGain >= OddsBuyFirst ? 1 : 0), 1);
                    o.Displaced = outs.Where(c => c.Id is not null).Select(c => c.Id!).ToList();
                    o.Reasons = new[] { Lang.F($"비슷한 날 과거 상대 승률 {pick.Now:P0} → {pick.Then:P0}") + (outs.Count > 0 ? Lang.F($" ({string.Join(", ", outs.Select(c => cardName(c.DisplayName)))} 빼고 넣음)") : "") }
                        .Concat(o.Reasons.Where(r => !r.Contains(Lang.T("사지 마세요")))).ToList();
                    changed = true;
                }
            }
            finally
            {
                BattleSimulator.PositionFreeRandom = false;
            }
        }
        if (!changed)
            return;
        Rerank(options);
    }
}
