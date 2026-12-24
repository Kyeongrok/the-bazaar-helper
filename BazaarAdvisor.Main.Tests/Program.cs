using BazaarAdvisor.Main.Models;
using BazaarAdvisor.Main.Services;

// 추천 엔진·상태 파싱·가이드 로딩을 검증하는 작은 테스트 러너.
// 실패하면 종료 코드 1을 돌려준다.

var catalog = BuildCatalogService.TryLoad(Path.Combine(AppContext.BaseDirectory, "Data", "mak_builds.json"))
              ?? throw new InvalidOperationException("mak_builds.json을 읽지 못했습니다.");
var engine = new RecommendationEngine();
var failures = 0;
var passed = 0;

void Check(string name, bool condition, string? detail = null)
{
    if (condition)
    {
        passed++;
        Console.WriteLine($"  ok   {name}");
    }
    else
    {
        failures++;
        Console.WriteLine($"  FAIL {name}{(detail is null ? "" : " — " + detail)}");
    }
}

CardInfo Item(string name, string tier = "Bronze", int? price = null, string? enchant = null) =>
    new() { Name = name, Type = "Item", Tier = tier, BuyPrice = price, Enchantment = enchant, Heroes = { "Mak" } };
CardInfo Skill(string name) => new() { Name = name, Type = "Skill", Tier = "Bronze" };

GameSnapshot Run(int day, int gold = 20) => new()
{
    InRun = true, Hero = "Mak", Day = day, State = "Choice",
    Attributes = { ["Gold"] = gold, ["Level"] = 3, ["Health"] = 300, ["HealthMax"] = 300 },
};

Console.WriteLine("가이드 데이터");
Check("빌드 5개", catalog.Builds.Count == 5, $"{catalog.Builds.Count}");
Check("모든 빌드에 핵심 아이템", catalog.Builds.All(b => b.Core.Count > 0));

Console.WriteLine("이름 키");
Check("따옴표/대소문자 무시", NameKey.Of("Magnus’ Femur") == NameKey.Of("magnus femur"));
Check("& = and", NameKey.Of("Mortar & Pestle") == NameKey.Of("Mortar and Pestle"));

Console.WriteLine("소프트맥스");
var sm = RecommendationEngine.Softmax(new[] { 10.0, 0, 0 }, 4);
Check("합이 1", Math.Abs(sm.Sum() - 1) < 1e-9);
Check("근거 없으면 균등",
    RecommendationEngine.Softmax(new[] { 0.0, 0, 0 }, RecommendationEngine.Temperature(3, 0)).All(p => Math.Abs(p - 1 / 3.0) < 1e-9));
Check("날이 갈수록 온도가 낮아짐", RecommendationEngine.Temperature(2, 5) > RecommendationEngine.Temperature(10, 5));

Console.WriteLine("런 밖");
var idle = engine.Analyze(new GameSnapshot { InRun = false }, catalog);
Check("런이 없다는 안내", idle.Notes.Any(n => n.Contains("진행 중인 런이 없습니다")));
Check("목표 빌드 없음", idle.Target is null);

Console.WriteLine("Magic Carpet 초반 상점");
var carpet = Run(day: 2);
carpet.Board.Add(Item("Magic Carpet"));
carpet.Board.Add(Item("Bottled Lightning"));
carpet.Selection.Add(Item("Incense", price: 6));
carpet.Selection.Add(Item("Letter Opener", price: 4));
carpet.Selection.Add(Item("Some Random Rock", price: 3));
var r1 = engine.Analyze(carpet, catalog);
Check("목표 = Magic Carpet", r1.Target?.Guide.Id == "magic_carpet", r1.Target?.Guide.Id);
Check("1순위 = Letter Opener", r1.Options[0].Card.Name == "Letter Opener", r1.Options[0].Card.Name);
Check("1순위 판정 Best", r1.Options[0].Verdict == OptionVerdict.Best);
Check("시너지 이유 표시", r1.Options[0].Reasons.Any(x => x.Contains("Magic Carpet와 시너지")), string.Join(" | ", r1.Options[0].Reasons));
Check("가이드에 없는 카드는 Skip", r1.Options.Single(o => o.Card.Name == "Some Random Rock").Verdict == OptionVerdict.Skip);
Check("빠진 핵심 아이템에 Letter Opener", r1.MissingCore.Contains("Letter Opener"));

Console.WriteLine("Femur 레벨업 스킬 선택");
var femur = Run(day: 6);
femur.Board.Add(Item("Fossilized Femur", "Silver")); // 옛 이름(별칭)
femur.Board.Add(Item("Incense"));
femur.Board.Add(Item("Amber"));
femur.Skills.Add(Skill("Chilling Touch"));
femur.State = "LevelUp";
femur.Selection.Add(Skill("Crimson Dash"));
femur.Selection.Add(Skill("Knife Tricks"));
femur.Selection.Add(Skill("Vital Renewal"));
var r2 = engine.Analyze(femur, catalog);
Check("별칭으로 Femur 빌드 인식", r2.Target?.Guide.Id == "femur", r2.Target?.Guide.Id);
Check("1순위 = Knife Tricks", r2.Options[0].Card.Name == "Knife Tricks", r2.Options[0].Card.Name);
Check("핵심 진행도 3/6", r2.Target?.CoreOwned == 3 && r2.Target.CoreTotal == 6, $"{r2.Target?.CoreOwned}/{r2.Target?.CoreTotal}");

Console.WriteLine("업그레이드·인챈트·골드");
var up = Run(day: 5, gold: 5);
up.Board.Add(Item("Magnus' Femur"));
up.Board.Add(Item("Incense"));
up.Board.Add(Item("Hourglass"));
up.Board.Add(Item("Shiny Rock Nobody Uses"));
up.Selection.Add(Item("Magnus' Femur", price: 4));
up.Selection.Add(Item("Energy Potion", price: 4, enchant: "Heavy"));
up.Selection.Add(Item("Runic Potion", price: 9));
var r3 = engine.Analyze(up, catalog);
var femurOffer = r3.Options.Single(o => o.Card.Name == "Magnus' Femur");
Check("중복 Femur → 업그레이드 최우선", femurOffer.Reasons.Any(x => x.Contains("업그레이드 최우선")), string.Join(" | ", femurOffer.Reasons));
var energy = r3.Options.Single(o => o.Card.Name == "Energy Potion");
Check("Heavy Energy Potion → 추천 인챈트", energy.Reasons.Any(x => x.Contains("추천 인챈트")), string.Join(" | ", energy.Reasons));
Check("9골드 Runic Potion은 골드 부족", !r3.Options.Single(o => o.Card.Name == "Runic Potion").Affordable);
Check("Femur 빌드 쓸모없는 아이템은 판매 후보",
    r3.Owned.Single(o => o.Card.Name == "Shiny Rock Nobody Uses").SellCandidate);
Check("Femur 자체는 판매 후보 아님", !r3.Owned.Single(o => o.Card.Name == "Magnus' Femur").SellCandidate);

Console.WriteLine("상인/이벤트 추정");
var enc = Run(day: 4);
enc.Board.Add(Item("Potion Distillery"));
enc.Board.Add(Item("Show Globe"));
enc.Board.Add(Item("Refractor"));
enc.State = "Encounter";
enc.Selection.Add(new CardInfo { Name = "Weapon Merchant", Type = "EventEncounter" });
enc.Selection.Add(new CardInfo { Name = "Potion Shop", Type = "EventEncounter" });
enc.Selection.Add(new CardInfo { Name = "Big Monster", Type = "CombatEncounter" });
var r4 = engine.Analyze(enc, catalog);
Check("목표 = Potion", r4.Target?.Guide.Id == "potion", r4.Target?.Guide.Id);
Check("Potion 상점이 1순위", r4.Options[0].Card.Name == "Potion Shop", r4.Options[0].Card.Name);
Check("추정 표시", r4.Options[0].IsGuess);

Console.WriteLine("플러그인 JSON 파싱");
const string pluginJson = """
{"schema":1,"inRun":true,"hero":"Mak","day":3,"hour":2,"victories":2,"losses":1,
 "attributes":{"Gold":14,"Level":4,"Health":350,"HealthMax":400},
 "board":[{"id":"itm_1","templateId":"00000000-0000-0000-0000-000000000000","name":"Magic Carpet","internalName":"Magic Carpet","type":"Item","tier":"Silver","size":"Medium","socket":0,"section":"Hand","enchantment":"Turbo","sellPrice":3,"heroes":["Mak"],"tags":["Weapon"]}],
 "stash":[],"skills":[],
 "state":"Choice","encounterId":null,"rerollCost":2,"rerollsRemaining":5,"canSelectMultiple":false,"selectionIsFree":false,"canExit":true,
 "selection":[{"id":"itm_2","name":"Letter Opener","type":"Item","tier":"Bronze","size":"Small","buyPrice":4,"heroes":["Mak"],"tags":[]}]}
""";
var parsed = GameStateWatcher.Parse(pluginJson);
Check("파싱 성공", parsed is not null);
Check("골드 14", parsed?.Gold == 14);
Check("보드 인챈트 Turbo", parsed?.Board[0].Enchantment == "Turbo");
Check("리롤 비용 2", parsed?.RerollCost == 2);
Check("조금 쓰이는 스킬은 기본 가치도 조금", RecommendationEngine.SkillFloorFor(39, 3200) is > 50 and < 100 && RecommendationEngine.SkillFloorFor(300, 3200) == 150 && RecommendationEngine.SkillFloorFor(0, 3200) == 50);
Check("촉매가 많으면 창고 물건에 써 본다", RecommendationEngine.TryOnStash(-20, 0.1, true, 2) && !RecommendationEngine.TryOnStash(-20, 0.1, true, 1) && !RecommendationEngine.TryOnStash(-20, 0.1, false, 3) && !RecommendationEngine.TryOnStash(-200, 0.1, true, 3));
Check("효과를 아는 이벤트는 이름으로 추정하지 않는다", RecommendationEngine.EncounterValue(new BuildGuide { Keywords = { "Regen" } }, new CardInfo { Name = "Regenerative Tincture" }, true).Value == 0
    && RecommendationEngine.EncounterValue(new BuildGuide { Keywords = { "Regen" } }, new CardInfo { Name = "Regenerative Tincture" }, false).Value > 0);
{
    var tombDb = new CardDatabase(); var tombQuests = ItemQuests.Of(tombDb.Find("Tomb of the Ancients")!);
    var tomb = new CardInfo { Name = "Tomb of the Ancients", Type = "Item", Attributes = new() { ["Quest_1"] = 1 } };
    Check("한 단계 깬 퀘스트 아이템은 지킨다", RecommendationEngine.GrowingQuest(7, tomb, tombQuests.First(q => q.Attribute == "Quest_2")) && !RecommendationEngine.GrowingQuest(12, tomb, tombQuests.First(q => q.Attribute == "Quest_2"))
        && !RecommendationEngine.GrowingQuest(7, tomb, tombQuests.First(q => q.Attribute == "Quest_1")));
}
Check("냉동고는 빌드가 애매할 때만", RecommendationEngine.OpensFreeze("Freezer (Silver)", 4, 0.63) && !RecommendationEngine.OpensFreeze("Freezer (Silver)", 4, 0.9) && !RecommendationEngine.OpensFreeze("Freezer (Gold)", 9, 0.3));
// 팔기 추천 창 짧은 글: 하는 방법은 빼고 결과만(사용자 "이미 아니까 지우고").
var sellShort = new RecommendationEngine.SellPlan("촉매 팔기 추천: 향을(를) (이미 맨 왼쪽) 촉매을(를) 팔면 같은 크기 무작위 아이템으로 바뀜 — 기대 전투력 +25 (좋아질 확률 12%)", "a", "b");
var sellCash = new RecommendationEngine.SellPlan("금 덩어리 팔기 추천: 팔면 8골드", "a", "b");
var sellHone = new RecommendationEngine.SellPlan("추출물 팔기 추천: 독템을(를) 맨 왼쪽으로 옮긴 뒤 추출물을(를) 팔면 영구히 중독 +2 — 전투력 +90", "a", "b");
Check("팔기 짧은 글", sellShort.Short == "기대 전투력 +25 (좋아질 확률 12%)" && sellShort.TouchesTarget && sellCash.Short == "팔면 8골드" && !sellCash.TouchesTarget && sellHone.Short == "중독 +2 — 전투력 +90" && sellHone.TouchesTarget);
Check("Turbo Carpet은 추천 인챈트 보너스",
    engine.Analyze(parsed!, catalog).Builds.First(b => b.Guide.Id == "magic_carpet").RawScore > 10);
Check("깨진 JSON은 null", GameStateWatcher.Parse("{not json") is null);

Console.WriteLine("가이드 로딩 우선순위");
var tmp = Directory.CreateTempSubdirectory("advisor-test");
var bundled = Directory.CreateDirectory(Path.Combine(tmp.FullName, "bundled"));
var user = Directory.CreateDirectory(Path.Combine(tmp.FullName, "user"));
File.Copy(Path.Combine(AppContext.BaseDirectory, "Data", "mak_builds.json"), Path.Combine(bundled.FullName, "mak_builds.json"));
File.WriteAllText(Path.Combine(user.FullName, "mak_builds.json"), """{"hero":"Mak","builds":[{"id":"mine","name":"My Build","core":["Rock"]}]}""");
File.WriteAllText(Path.Combine(user.FullName, "broken_builds.json"), "{oops");
var service = new BuildCatalogService(bundled.FullName, user.FullName);
Check("사용자 폴더 파일이 우선", service.Get("mak")?.Builds.Single().Id == "mine");
Check("깨진 파일은 무시", service.All.Count == 1);

Console.WriteLine("상태 파일 감시");
var statePath = Path.Combine(tmp.FullName, "state", "state.json");
using (var watcher = new GameStateWatcher(statePath))
{
    var got = new TaskCompletionSource<GameSnapshot>();
    watcher.SnapshotChanged += s => got.TrySetResult(s);
    watcher.Start();
    File.WriteAllText(statePath, pluginJson);
    var finished = await Task.WhenAny(got.Task, Task.Delay(5000));
    Check("파일이 생기면 이벤트", finished == got.Task && got.Task.Result.Day == 3);
}
tmp.Delete(recursive: true);

Console.WriteLine("번역 (게임 ko-KR.bytes에서 뽑은 실제 해시)");
var koPairs = new Dictionary<string, string>
{
    ["7091e1f4f4fcdbda79cb586a4f7a2a16"] = "마그누스의 대퇴골",
    ["e5295e64cc453ae9f830d17399a4dc31"] = "마법 융단",
    ["d11f4931331c200ca5cb419e0ff12e08"] = "편지 칼",
    ["3447203808dae9043e6e15df1cc1faa3"] = "칼 묘기",
};
var translator = new Translator(locale => locale == "ko-KR" ? new DictionarySource(koPairs) : null);
Check("기본은 영어", translator.IsEnglish && translator.Translate("Magic Carpet") == "Magic Carpet");
Check("ko-KR 켜기", translator.SetLocale("ko-KR") && !translator.IsEnglish);
Check("해시가 게임과 같음", Translator.Hash("Magnus' Femur") == "7091e1f4f4fcdbda79cb586a4f7a2a16");
Check("Magic Carpet → 마법 융단", translator.Translate("Magic Carpet") == "마법 융단");
Check("번역 없으면 원문", translator.Translate("Some Random Rock") == "Some Random Rock");
Check("없는 언어는 실패하고 영어로", !translator.SetLocale("xx-XX") && translator.IsEnglish);
translator.SetLocale("ko-KR");

Console.WriteLine("조사");
Check("융단 → 과", Josa.WaGwa("마법 융단") == "과");
Check("증류소 → 와", Josa.WaGwa("물약 증류소") == "와");
Check("영어 → 와", Josa.WaGwa("Incense") == "와");
Check("칼 → 은", Josa.EunNeun("편지 칼") == "은");

Console.WriteLine("한글 이유 문구");
var r5 = engine.Analyze(carpet, catalog, translator.Translate);
Check("시너지 이유가 한글", r5.Options[0].Reasons.Any(x => x.Contains("보유 중인 마법 융단과 시너지")), string.Join(" | ", r5.Options[0].Reasons));
Check("빌드 이름도 한글", r5.Options[0].BestBuild == "마법 융단 (극대화 무기)", r5.Options[0].BestBuild);
Check("빠진 핵심 아이템 한글", r5.MissingCore.Contains("편지 칼"), string.Join(", ", r5.MissingCore));
Check("점수는 영어/한글 같음", Math.Abs(r5.Options[0].Score - r1.Options[0].Score) < 1e-9);

Console.WriteLine("카드 DB");
var cardsTmp = Path.Combine(Path.GetTempPath(), "advisor-cards.json");
File.WriteAllText(cardsTmp, """
{"5.0.0":[
 {"Type":"Item","InternalName":"Magnus' Femur","ArtKey":"art-femur","StartingTier":"Silver","Size":"Medium","Localization":{"Title":{"Key":"k","Text":"Magnus' Femur"}}},
 {"Type":"EncounterStep","InternalName":"Incense","ArtKey":"art-step","Localization":{"Title":{"Text":"Incense"}}},
 {"Type":"Item","InternalName":"Incense","ArtKey":"art-incense","Localization":{"Title":{"Text":"Incense"}}}
]}
""");
var cardDb = new CardDatabase(cardsTmp);
Check("3장 중 이름 2개", cardDb.Count == 2, $"{cardDb.Count}");
Check("따옴표 무시하고 찾기", cardDb.Find("magnus femur")?.ArtKey == "art-femur");
Check("같은 이름이면 아이템 우선", cardDb.Find("Incense")?.ArtKey == "art-incense");
Check("없는 파일이면 빈 DB", new CardDatabase("/no/such/cards.json").Count == 0);
File.Delete(cardsTmp);

Console.WriteLine("그림 요청");
var imgTmp = Directory.CreateTempSubdirectory("advisor-img");
using (var store = new ImageStore(imgTmp.FullName))
{
    store.Start();
    Check("없는 그림은 null", store.PathFor("art-femur") is null);
    store.PathFor("art-femur");
    Check("wanted.txt에 한 번만 적힘",
        File.ReadAllLines(Path.Combine(imgTmp.FullName, "wanted.txt")).Count(l => l == "art-femur") == 1);
    File.WriteAllBytes(Path.Combine(imgTmp.FullName, "cards2", "art-femur.png"), new byte[] { 1 });
    Check("파일이 생기면 경로", store.PathFor("art-femur")?.EndsWith("art-femur.png") == true);
    Check("이상한 키는 거부", store.PathFor("../evil") is null);
}
imgTmp.Delete(recursive: true);

CardInfo At(CardInfo card, int socket, string size = "Small", string section = "Hand")
{
    card.Socket = socket;
    card.Size = size;
    card.Section = section;
    return card;
}

Console.WriteLine("배치 추천: 붙여 둘 쌍");
var place1 = Run(day: 8);
place1.Board.Add(At(Item("Fossilized Femur", "Silver"), 0, "Medium"));
place1.Board.Add(At(Item("Amber"), 2));
place1.Board.Add(At(Item("Incense"), 3));
place1.Stash.Add(At(Item("Hourglass"), 0, section: "Stash"));
var p1 = engine.Analyze(place1, catalog).Placement;
var order1 = p1.Board.Select(p => p.Card.Name).ToList();
Check("보관함의 Hourglass를 올림", p1.FromStash.Any(c => c.Name == "Hourglass"), string.Join(",", order1));
var hg = order1.IndexOf("Hourglass");
Check("Hourglass가 Femur·Incense 사이",
    hg > 0 && hg < order1.Count - 1 &&
    new[] { order1[hg - 1], order1[hg + 1] }.OrderBy(x => x).SequenceEqual(new[] { "Fossilized Femur", "Incense" }),
    string.Join(",", order1));
Check("칸이 겹치지 않음", p1.Board.Zip(p1.Board.Skip(1)).All(z => z.First.Socket + z.First.Width <= z.Second.Socket));

Console.WriteLine("배치 추천: 꽉 찬 보드 교체");
var place2 = Run(day: 8);
for (var i = 0; i < 10; i++)
    place2.Board.Add(At(Item($"Rock {i}"), i));
place2.Stash.Add(At(Item("Potion Distillery"), 0, "Medium", "Stash"));
place2.Stash.Add(At(new CardInfo { Name = "Crash Site Ticket", InternalName = "[Crash] Ticket", Type = "Item", Tier = "Legendary" }, 2, section: "Stash"));
var p2 = engine.Analyze(place2, catalog).Placement;
Check("Distillery를 올림", p2.FromStash.Any(c => c.Name == "Potion Distillery"));
Check("돌 2개를 내림", p2.ToStash.Count == 2, p2.ToStash.Count.ToString());
Check("티켓은 올리지 않음", p2.Board.All(p => p.Card.Name != "Crash Site Ticket"));
Check("10칸 안", p2.Board.Sum(p => p.Width) <= 10);
Check("남는 돌은 제자리", p2.Board.Where(p => !p.FromStash).All(p => !p.Moved));

Console.WriteLine("배치 추천: 이미 좋은 배치");
var place3 = Run(day: 8);
place3.Board.Add(At(Item("Incense"), 0));
place3.Board.Add(At(Item("Hourglass"), 1));
place3.Board.Add(At(Item("Fossilized Femur", "Silver"), 2, "Medium"));
var p3 = engine.Analyze(place3, catalog).Placement;
Check("그대로 둠", p3.Unchanged, string.Join(",", p3.Board.Select(p => $"{p.Card.Name}@{p.Socket}")));

Console.WriteLine();
Console.WriteLine("전투 기록");
{
    var logPath = Path.Combine(Path.GetTempPath(), $"battles-test-{Guid.NewGuid():N}.jsonl");
    var log = new BattleLog(logPath, null);
    var recorded = 0;
    log.Recorded += _ => recorded++;
    GameSnapshot Snap(int wins, int losses, bool combat, OpponentInfo? opp = null) => new()
    {
        InRun = true, Hero = "Mak", Day = 3, Hour = 2, Victories = wins, Losses = losses, InCombat = combat, Opponent = opp,
        Board = { new CardInfo { Name = "Refractor", Type = "Item", Tier = "Silver", Socket = 0 } },
    };
    var enemy = new OpponentInfo { Name = "Slumcee", Hero = "Common", Board = { new CardInfo { Name = "Keytar", Type = "Item", Tier = "Gold" } } };
    log.Observe(Snap(1, 0, false));
    log.Observe(Snap(1, 0, true, enemy));
    log.Observe(Snap(2, 0, false));
    log.Observe(Snap(2, 0, false));
    log.Observe(Snap(2, 1, false));
    var recent = log.Recent();
    Check("승/패가 바뀔 때만 기록", recorded == 2, $"{recorded}");
    Check("최신이 먼저, 패", recent.Count == 2 && !recent[0].Win && recent[1].Win);
    Check("상대 보드 기록", recent[1].Opponent?.Board.FirstOrDefault()?.Name == "Keytar" && recent[1].Board[0].Name == "Refractor");
    Check("상대 없으면 비움", recent[0].Opponent is null);
    File.Delete(logPath);
}
// 게임 대기시간 규칙(BazaarCardDealer): 50ms 프레임마다 최대 CooldownMax/20 → 대기시간이 짧아도 1초에 한 번까지만.
var simTmp = Path.Combine(Path.GetTempPath(), "advisor-sim-cards.json");
File.WriteAllText(simTmp, """
{"5.0.0":[
 {"Id":"fast","Type":"Item","InternalName":"Fast Gun","StartingTier":"Bronze","Size":"Small","Localization":{"Title":{"Text":"Fast Gun"}},
  "Tiers":{"Bronze":{"Attributes":{"CooldownMax":600,"DamageAmount":10,"Multicast":1}}},
  "Abilities":{"0":{"Trigger":{"$type":"TTriggerOnCardFired"},"Action":{"$type":"TActionPlayerDamage","Target":{"$type":"TTargetPlayerRelative","TargetMode":"Opponent"}}}}},
 {"Id":"blade","Type":"Item","InternalName":"Blade","StartingTier":"Bronze","Size":"Small","Tags":["Weapon"],"Localization":{"Title":{"Text":"Blade"}},
  "Tiers":{"Bronze":{"Attributes":{"CooldownMax":5000,"DamageAmount":10,"Multicast":1}}},
  "Abilities":{"0":{"Trigger":{"$type":"TTriggerOnCardFired"},"Action":{"$type":"TActionPlayerDamage","Target":{"$type":"TTargetPlayerRelative","TargetMode":"Opponent"}}}}},
 {"Id":"coil","Type":"Item","InternalName":"Coil","StartingTier":"Bronze","Size":"Small","Localization":{"Title":{"Text":"Coil"}},
  "Tiers":{"Bronze":{"Attributes":{}}},
  "Auras":{"0":{"Action":{"$type":"TAuraActionCardModifyAttribute","AttributeType":"Lifesteal","Operation":"Add","Value":{"$type":"TFixedValue","Value":100},
    "Target":{"$type":"TTargetCardPositional","Origin":"Self","TargetMode":"LeftCard","IncludeOrigin":false}}}}},
 {"Id":"axe","Type":"Item","InternalName":"Axe","StartingTier":"Bronze","Size":"Small","Localization":{"Title":{"Text":"Axe"}},
  "Tiers":{"Bronze":{"Attributes":{}}},
  "Auras":{"0":{"Action":{"$type":"TAuraActionCardModifyAttribute","AttributeType":"CritChance","Operation":"Add","Value":{"$type":"TFixedValue","Value":100},
    "Target":{"$type":"TTargetCardSection","TargetSection":"SelfHand","Conditions":{"$type":"TCardConditionalAttribute","Attribute":"Lifesteal","ComparisonOperator":"GreaterThan","ComparisonValue":{"$type":"TFixedValue","Value":0}}}}}}},
 {"Id":"counter","Type":"Item","InternalName":"Counter","StartingTier":"Bronze","Size":"Small","Localization":{"Title":{"Text":"Counter"}},
  "Tiers":{"Bronze":{"Attributes":{"CooldownMax":5000,"DamageAmount":0,"Multicast":1}}},
  "Abilities":{"0":{"Trigger":{"$type":"TTriggerOnCardFired"},"Action":{"$type":"TActionPlayerDamage","Target":{"$type":"TTargetPlayerRelative","TargetMode":"Opponent"}}}},
  "Auras":{"0":{"Action":{"$type":"TAuraActionCardModifyAttribute","AttributeType":"DamageAmount","Operation":"Add",
    "Value":{"$type":"TReferenceValueCardCount","Target":{"$type":"TTargetCardSection","TargetSection":"SelfHand","Conditions":{"$type":"TCardConditionalTag","Tags":["Weapon"],"Operator":"Any"}},"DefaultValue":0,
      "Modifier":{"ModifyMode":"Multiply","Value":{"$type":"TFixedValue","Value":7}}},
    "Target":{"$type":"TTargetCardSelf"}}}}},
 {"Id":"huge","Type":"Item","InternalName":"Huge","StartingTier":"Bronze","Size":"Small","Localization":{"Title":{"Text":"Huge"}},
  "Tiers":{"Bronze":{"Attributes":{"CooldownMax":5000,"DamageAmount":1000000,"Multicast":1}}},
  "Abilities":{"0":{"Trigger":{"$type":"TTriggerOnCardFired"},"Action":{"$type":"TActionPlayerDamage","Target":{"$type":"TTargetPlayerRelative","TargetMode":"Opponent"}}}}},
 {"Id":"grow","Type":"Item","InternalName":"Grow","StartingTier":"Bronze","Size":"Small","Localization":{"Title":{"Text":"Grow"}},
  "Tiers":{"Bronze":{"Attributes":{"CooldownMax":2000,"DamageAmount":10,"Multicast":1}}},
  "Abilities":{"0":{"Trigger":{"$type":"TTriggerOnCardFired"},"Action":{"$type":"TActionPlayerDamage","Target":{"$type":"TTargetPlayerRelative","TargetMode":"Opponent"}}},
    "1":{"Trigger":{"$type":"TTriggerOnCardFired"},"Action":{"$type":"TActionCardModifyAttribute","AttributeType":"FlatCooldownReduction","Operation":"Subtract","Value":{"$type":"TFixedValue","Value":3000},"Target":{"$type":"TTargetCardSelf"}}}}},
 {"Id":"lance","Type":"Item","InternalName":"Lance","StartingTier":"Bronze","Size":"Small","Localization":{"Title":{"Text":"Lance"}},
  "Tiers":{"Bronze":{"Attributes":{"CooldownMax":5000,"DamageAmount":10,"Multicast":1}}},
  "Abilities":{"0":{"Trigger":{"$type":"TTriggerOnCardFired"},"Action":{"$type":"TActionPlayerDamage","Target":{"$type":"TTargetPlayerRelative","TargetMode":"Opponent"}}},
    "1":{"Trigger":{"$type":"TTriggerOnCardPerformedHaste","Subject":{"$type":"TTargetCardSection","TargetSection":"SelfBoard"},"Target":{"$type":"TTargetCardSelf"}},
      "Action":{"$type":"TActionCardModifyAttribute","AttributeType":"DamageAmount","Operation":"Add","Value":{"$type":"TFixedValue","Value":100},"Target":{"$type":"TTargetCardSelf"}}}}},
 {"Id":"hasten","Type":"Item","InternalName":"Hasten","StartingTier":"Bronze","Size":"Small","Localization":{"Title":{"Text":"Hasten"}},
  "Tiers":{"Bronze":{"Attributes":{"CooldownMax":2000,"HasteAmount":1000,"HasteTargets":1,"Multicast":1}}},
  "Abilities":{"0":{"Trigger":{"$type":"TTriggerOnCardFired"},"Action":{"$type":"TActionCardHaste",
    "Target":{"$type":"TTargetCardSection","TargetSection":"SelfHand","Conditions":{"$type":"TCardConditionalTag","Tags":["Weapon"],"Operator":"Any"}}}}}},
 {"Id":"fork","Type":"Item","InternalName":"Fork","StartingTier":"Bronze","Size":"Small","Localization":{"Title":{"Text":"Fork"}},
  "Tiers":{"Bronze":{"Attributes":{"CooldownMax":5000,"DamageAmount":0,"Multicast":1}}},
  "Abilities":{"0":{"Trigger":{"$type":"TTriggerOnCardFired"},"Action":{"$type":"TActionPlayerDamage","Target":{"$type":"TTargetPlayerRelative","TargetMode":"Opponent"}}}},
  "Auras":{"0":{"Action":{"$type":"TAuraActionCardModifyAttribute","AttributeType":"DamageAmount","Operation":"Add",
    "Value":{"$type":"TReferenceValueCardTagCount","Distinct":true,"Target":{"$type":"TTargetCardSection","TargetSection":"SelfHand","ExcludeSelf":true},"DefaultValue":0,
      "Modifier":{"ModifyMode":"Multiply","Value":{"$type":"TFixedValue","Value":100}}},
    "Target":{"$type":"TTargetCardSelf"}}}}},
 {"Id":"daily","Type":"Item","InternalName":"Daily","StartingTier":"Bronze","Size":"Small","Localization":{"Title":{"Text":"Daily"}},
  "Tiers":{"Bronze":{"Attributes":{"CooldownMax":5000,"DamageAmount":0,"Multicast":1}}},
  "Abilities":{"0":{"Trigger":{"$type":"TTriggerOnCardFired"},"Action":{"$type":"TActionPlayerDamage","Target":{"$type":"TTargetPlayerRelative","TargetMode":"Opponent"}}}},
  "Auras":{"1":{"Action":{"$type":"TAuraActionCardModifyAttribute","AttributeType":"DamageAmount","Operation":"Add","Value":{"$type":"TFixedValue","Value":10},"Target":{"$type":"TTargetCardSelf"}},
      "Prerequisites":[{"$type":"TPrerequisiteRun","Conditions":{"$type":"TRunConditionalCurrentDay","CurrentDay":1,"ComparisonOperator":"GreaterThanOrEqual"}}]},
    "3":{"Action":{"$type":"TAuraActionCardModifyAttribute","AttributeType":"DamageAmount","Operation":"Add","Value":{"$type":"TFixedValue","Value":10},"Target":{"$type":"TTargetCardSelf"}},
      "Prerequisites":[{"$type":"TPrerequisiteRun","Conditions":{"$type":"TRunConditionalCurrentDay","CurrentDay":3,"ComparisonOperator":"GreaterThanOrEqual"}}]}}},
 {"Id":"underdog","Type":"Item","InternalName":"Underdog","StartingTier":"Bronze","Size":"Small","Localization":{"Title":{"Text":"Underdog"}},
  "Tiers":{"Bronze":{"Attributes":{"CooldownMax":5000,"DamageAmount":10,"Multicast":1}}},
  "Abilities":{"0":{"Trigger":{"$type":"TTriggerOnCardFired"},"Action":{"$type":"TActionPlayerDamage","Target":{"$type":"TTargetPlayerRelative","TargetMode":"Opponent"}}}},
  "Auras":{"1":{"Action":{"$type":"TAuraActionCardModifyAttribute","AttributeType":"DamageAmount","Operation":"Add","Value":{"$type":"TFixedValue","Value":10},"Target":{"$type":"TTargetCardSelf"}},
      "Prerequisites":[{"$type":"TPrerequisitePlayer","Subject":{"$type":"TTargetPlayerRelative","TargetMode":"Self","Conditions":{"$type":"TPlayerConditionalAttribute","Attribute":"Health","ComparisonOperator":"LessThan",
        "ComparisonValue":{"$type":"TReferenceValuePlayerAttribute","AttributeType":"Health","Target":{"$type":"TTargetPlayerRelative","TargetMode":"Opponent"}}}}}]}}},
 {"Id":"ride","Type":"Skill","InternalName":"Ride","StartingTier":"Bronze","Localization":{"Title":{"Text":"Ride"}},"Tiers":{"Bronze":{"Attributes":{}}},
  "Auras":{"0":{"Action":{"$type":"TAuraActionCardAddTagsList","Tags":["Vehicle"],"Target":{"$type":"TTargetCardXMost","TargetSection":"SelfHand","TargetMode":"RightMostCard"}}},
    "1":{"Action":{"$type":"TAuraActionCardModifyAttribute","AttributeType":"PercentCooldownReduction","Operation":"Add","Value":{"$type":"TFixedValue","Value":50},
      "Target":{"$type":"TTargetCardSection","TargetSection":"SelfHand","Conditions":{"$type":"TCardConditionalTag","Tags":["Vehicle"],"Operator":"Any"}}}}}},
 {"Id":"trio","Type":"Item","InternalName":"Trio","StartingTier":"Bronze","Size":"Small","Localization":{"Title":{"Text":"Trio"}},
  "Tiers":{"Bronze":{"Attributes":{"CooldownMax":5000,"DamageAmount":1,"Multicast":3}}},
  "Abilities":{"0":{"Id":"0","Trigger":{"$type":"TTriggerOnCardFired"},"Action":{"$type":"TActionPlayerDamage","Target":{"$type":"TTargetPlayerRelative","TargetMode":"Opponent"}}}}},
 {"Id":"pond","Type":"Item","InternalName":"Pond","StartingTier":"Bronze","Size":"Small","Localization":{"Title":{"Text":"Pond"}},
  "Tiers":{"Bronze":{"Attributes":{"PoisonApplyAmount":8,"Multicast":1}}},
  "Abilities":{"0":{"Id":"0","Trigger":{"$type":"TTriggerOnBeforeItemUsed","Subject":{"$type":"TTargetCardSection","TargetSection":"SelfHand","ExcludeSelf":false}},"Action":{"$type":"TActionPlayerPoisonApply","Target":{"$type":"TTargetPlayerRelative","TargetMode":"Opponent"}}}}},
 {"Id":"brute","Type":"Item","InternalName":"Brute","StartingTier":"Bronze","Size":"Small","Localization":{"Title":{"Text":"Brute"}},
  "Tiers":{"Bronze":{"Attributes":{"CooldownMax":2000,"DamageAmount":0,"Multicast":1}}},
  "Abilities":{"0":{"Id":"0","Trigger":{"$type":"TTriggerOnCardFired"},"Action":{"$type":"TActionPlayerDamage","Target":{"$type":"TTargetPlayerRelative","TargetMode":"Opponent"}}},
   "1":{"Id":"1","Priority":"Low","Trigger":{"$type":"TTriggerOnCardFired"},"Action":{"$type":"TActionPlayerModifyAttribute","AttributeType":"HealthMax","Operation":"Add","Value":{"$type":"TFixedValue","Value":1000},"Target":{"$type":"TTargetPlayerRelative","TargetMode":"Self"}}}},
  "Auras":{"2":{"Action":{"$type":"TAuraActionCardModifyAttribute","AttributeType":"DamageAmount","Operation":"Add",
   "Value":{"$type":"TReferenceValuePlayerAttribute","AttributeType":"HealthMax","Target":{"$type":"TTargetPlayerRelative","TargetMode":"Self"},"Modifier":{"ModifyMode":"Multiply","Value":{"$type":"TFixedValue","Value":0.1}}},"Target":{"$type":"TTargetCardSelf"}}}}},
 {"Id":"dose","Type":"Item","InternalName":"Dose","StartingTier":"Bronze","Size":"Small","HiddenTags":["Poison"],"Localization":{"Title":{"Text":"Dose"}},
  "Tiers":{"Bronze":{"Attributes":{"CooldownMax":2000,"PoisonApplyAmount":2,"Multicast":1}}},
  "Abilities":{"0":{"Id":"0","Trigger":{"$type":"TTriggerOnCardFired"},"Action":{"$type":"TActionPlayerPoisonApply","Target":{"$type":"TTargetPlayerRelative","TargetMode":"Opponent"}}}}},
 {"Id":"sap","Type":"Item","InternalName":"Sap","StartingTier":"Bronze","Size":"Small","Tags":["Loot"],"Localization":{"Title":{"Text":"Sap"}},
  "Tiers":{"Bronze":{"Attributes":{"Custom_0":1}}},
  "Abilities":{"0":{"Id":"0","Trigger":{"$type":"TTriggerOnCardSold","Subject":{"$type":"TTargetCardSelf"}},"Action":{"$type":"TActionCardModifyAttribute","AttributeType":"PoisonApplyAmount","Operation":"Add",
   "Value":{"$type":"TReferenceValueCardAttribute","AttributeType":"Custom_0","Target":{"$type":"TTargetCardSelf"}},
   "Target":{"$type":"TTargetCardXMost","TargetSection":"SelfHand","TargetMode":"LeftMostCard","Conditions":{"$type":"TCardConditionalHiddenTag","Tags":["Poison"],"Operator":"Any"}}}}}},
 {"Id":"gong","Type":"Item","InternalName":"Gong","StartingTier":"Bronze","Size":"Small","Localization":{"Title":{"Text":"Gong"}},
  "Tiers":{"Bronze":{"Attributes":{"CooldownMax":2000,"DamageAmount":10,"Multicast":1,"TempoCost":4}}},
  "Abilities":{"0":{"Id":"0","Trigger":{"$type":"TTriggerOnCardFired"},"Action":{"$type":"TActionPlayerDamage","Target":{"$type":"TTargetPlayerRelative","TargetMode":"Opponent"},
    "Cost":{"$type":"TActionCostPlayerAttribute","PlayerAttributeType":"Tempo","Value":{"$type":"TReferenceValueCardAttribute","AttributeType":"TempoCost","Target":{"$type":"TTargetCardSelf"}}}}}}},
 {"Id":"bomb","Type":"Item","InternalName":"Bomb","StartingTier":"Bronze","Size":"Small","Localization":{"Title":{"Text":"Bomb"}},
  "Tiers":{"Bronze":{"Attributes":{"CooldownMax":1000,"DamageAmount":30,"Multicast":1}}},
  "Abilities":{"0":{"Id":"0","Trigger":{"$type":"TTriggerOnCardFired"},"Action":{"$type":"TActionCardDisable","Target":{"$type":"TTargetCardSelf"}}},
   "1":{"Id":"1","Trigger":{"$type":"TTriggerOnBeforeCardDestroyed","Subject":{"$type":"TTargetCardSelf"}},"Action":{"$type":"TActionPlayerDamage","Target":{"$type":"TTargetPlayerRelative","TargetMode":"Opponent"}}}}},
 {"Id":"beam","Type":"Item","InternalName":"Beam","StartingTier":"Bronze","Size":"Small","Localization":{"Title":{"Text":"Beam"}},
  "Tiers":{"Bronze":{"Attributes":{"CooldownMax":2000,"DamageAmount":10,"Multicast":1,"DisableTargets":1}}},
  "Abilities":{"0":{"Id":"0","Trigger":{"$type":"TTriggerOnCardFired"},"Action":{"$type":"TActionCardDisable","Target":{"$type":"TTargetCardPositional","Origin":"Self","TargetMode":"AllRightCards","IncludeOrigin":false}}},
   "1":{"Id":"1","Trigger":{"$type":"TTriggerOnBeforeCardDestroyed","Subject":{"$type":"TTargetCardSection","TargetSection":"SelfHand","ExcludeSelf":false},"Source":{"$type":"TTargetCardSelf"}},"Action":{"$type":"TActionPlayerDamage","Target":{"$type":"TTargetPlayerRelative","TargetMode":"Opponent"}}}}},
 {"Id":"swell","Type":"Item","InternalName":"Swell","StartingTier":"Bronze","Size":"Small","Localization":{"Title":{"Text":"Swell"}},
  "Tiers":{"Bronze":{"Attributes":{"CooldownMax":2000,"DamageAmount":0,"Multicast":1}}},
  "Abilities":{"0":{"Trigger":{"$type":"TTriggerOnCardFired"},"Action":{"$type":"TActionPlayerDamage","Target":{"$type":"TTargetPlayerRelative","TargetMode":"Opponent"}}},
    "1":{"Priority":"Low","Trigger":{"$type":"TTriggerOnCardFired"},"Action":{"$type":"TActionCardModifyAttribute","AttributeType":"FlatCooldownReduction","Operation":"Subtract","Value":{"$type":"TFixedValue","Value":2000},"Target":{"$type":"TTargetCardSelf"}}}},
  "Auras":{"1":{"Action":{"$type":"TAuraActionCardModifyAttribute","AttributeType":"DamageAmount","Operation":"Add",
    "Value":{"$type":"TReferenceValueCardAttribute","AttributeType":"CooldownMax","Target":{"$type":"TTargetCardSelf"},"Modifier":{"ModifyMode":"Divide","Value":{"$type":"TFixedValue","Value":100}}},"Target":{"$type":"TTargetCardSelf"}}}}},
 {"Id":"jacket","Type":"Item","InternalName":"Jacket","StartingTier":"Bronze","Size":"Small","Localization":{"Title":{"Text":"Jacket"}},
  "Tiers":{"Bronze":{"Attributes":{"CooldownMax":4000,"DamageAmount":0,"ShieldApplyAmount":50,"Multicast":1}}},
  "Abilities":{"0":{"Trigger":{"$type":"TTriggerOnCardFired"},"Action":{"$type":"TActionPlayerDamage","Target":{"$type":"TTargetPlayerRelative","TargetMode":"Opponent"}}}},
  "Auras":{"2":{"Action":{"$type":"TAuraActionCardModifyAttribute","AttributeType":"DamageAmount","Operation":"Add",
    "Value":{"$type":"TReferenceValueCardAttributeAggregate","AttributeType":"ShieldApplyAmount","Target":{"$type":"TTargetCardSection","TargetSection":"SelfHand"}},"Target":{"$type":"TTargetCardSelf"}}}}},
 {"Id":"plate","Type":"Item","InternalName":"Plate","StartingTier":"Bronze","Size":"Small","Localization":{"Title":{"Text":"Plate"}},
  "Tiers":{"Bronze":{"Attributes":{"CooldownMax":4000,"ShieldApplyAmount":50,"Multicast":1}}},
  "Abilities":{"0":{"Trigger":{"$type":"TTriggerOnCardFired"},"Action":{"$type":"TActionPlayerShieldApply","Target":{"$type":"TTargetPlayerRelative","TargetMode":"Self"}}}}},
 {"Id":"spiky","Type":"Item","InternalName":"Spiky","StartingTier":"Bronze","Size":"Small","Localization":{"Title":{"Text":"Spiky"}},
  "Tiers":{"Bronze":{"Attributes":{"CooldownMax":4000,"DamageAmount":0,"ShieldApplyAmount":20,"Multicast":1}}},
  "Abilities":{"0":{"Trigger":{"$type":"TTriggerOnCardFired"},"Action":{"$type":"TActionPlayerShieldApply","Target":{"$type":"TTargetPlayerRelative","TargetMode":"Self"}}},
    "1":{"Trigger":{"$type":"TTriggerOnCardFired"},"Action":{"$type":"TActionPlayerDamage","Target":{"$type":"TTargetPlayerRelative","TargetMode":"Opponent"}}}},
  "Auras":{"2":{"Action":{"$type":"TAuraActionCardModifyAttribute","AttributeType":"DamageAmount","Operation":"Add",
    "Value":{"$type":"TReferenceValuePlayerAttribute","AttributeType":"Shield","Target":{"$type":"TTargetPlayerRelative","TargetMode":"Self"}},"Target":{"$type":"TTargetCardSelf"}}}}},
 {"Id":"turret","Type":"Item","InternalName":"Turret","StartingTier":"Bronze","Size":"Small","Localization":{"Title":{"Text":"Turret"}},
  "Tiers":{"Bronze":{"Attributes":{"CooldownMax":4000,"DamageAmount":10,"Multicast":1}}},
  "Abilities":{"0":{"Trigger":{"$type":"TTriggerOnCardFired"},"Action":{"$type":"TActionPlayerDamage","Target":{"$type":"TTargetPlayerRelative","TargetMode":"Opponent"}}},
    "1":{"Trigger":{"$type":"TTriggerOnCardFired"},"Action":{"$type":"TActionCardFlyingStart","Target":{"$type":"TTargetCardSelf"}}}},
  "Auras":{"2":{"Action":{"$type":"TAuraActionCardModifyAttribute","AttributeType":"Multicast","Operation":"Add","Value":{"$type":"TFixedValue","Value":1},"Target":{"$type":"TTargetCardSelf"}},
    "Prerequisites":[{"$type":"TPrerequisiteCardCount","Subject":{"$type":"TTargetCardSelf","Conditions":{"$type":"TCardConditionalAttribute","Attribute":"Flying","ComparisonOperator":"Equal","ComparisonValue":{"$type":"TFixedValue","Value":1}}},"Comparison":"Equal","Amount":1}]}}},
 {"Id":"slow","Type":"Item","InternalName":"Slow Gun","StartingTier":"Bronze","Size":"Small","Localization":{"Title":{"Text":"Slow Gun"}},
  "Tiers":{"Bronze":{"Attributes":{"CooldownMax":4000,"DamageAmount":10,"Multicast":1}}},
  "Abilities":{"0":{"Trigger":{"$type":"TTriggerOnCardFired"},"Action":{"$type":"TActionPlayerDamage","Target":{"$type":"TTargetPlayerRelative","TargetMode":"Opponent"}}}}}
]}
""");
var simDb = new CardDatabase(simTmp);
var gameSim = new BattleSimulator(simDb);
CardInfo Gun(string id, string name) => new() { TemplateId = id, Name = name, InternalName = name, Type = "Item", Tier = "Bronze", Size = "Small", Socket = 0 };
var fastRun = gameSim.Run(new[] { Gun("fast", "Fast Gun") }, Array.Empty<CardInfo>(), 10);
var slowRun = gameSim.Run(new[] { Gun("slow", "Slow Gun") }, Array.Empty<CardInfo>(), 10);
Check("대기 0.6초라도 1초에 한 번(10초 10회)", fastRun.UsesByCard.GetValueOrDefault("Fast Gun") == 10, string.Join(",", fastRun.UsesByCard));
Check("대기 4초면 10초 2회", slowRun.UsesByCard.GetValueOrDefault("Slow Gun") == 2, string.Join(",", slowRun.UsesByCard));
Check("피해 10 × 2회", Math.Abs(slowRun.TotalDamage - 20) < 0.5, $"{slowRun.TotalDamage}");
// 다른 오라가 붙인 속성을 조건으로 보는 오라: Axe(앞) "흡혈 있는 카드 극대화 +100" ← Coil "왼쪽 카드 흡혈". 순서와 상관없이 붙어야 한다.
CardInfo Piece(string id, string name, int socket) => new() { TemplateId = id, Name = name, InternalName = name, Type = "Item", Tier = "Bronze", Size = "Small", Socket = socket };
var auraRun = gameSim.Run(new[] { Piece("axe", "Axe", 0), Piece("blade", "Blade", 1), Piece("coil", "Coil", 2) }, Array.Empty<CardInfo>(), 10);
Check("흡혈 받은 무기도 극대화 오라 받음(10초 2회 × 10 × 2)", Math.Abs(auraRun.TotalDamage - 40) < 0.5, $"{auraRun.TotalDamage}");
// "무기 수 × 7" 피해(필멸의 고리 꼴): 무기 Blade 1장 + 자신(무기 아님) → 회당 7, 10초 2회 → 14 (Blade 자체 피해 10×2 따로).
var countRun = gameSim.Run(new[] { Piece("counter", "Counter", 0), Piece("blade", "Blade", 1) }, Array.Empty<CardInfo>(), 10);
Check("카드 수 비례 피해(무기 1장 × 7 × 2회)", Math.Abs(countRun.DamageByCard.GetValueOrDefault("Counter") - 14) < 0.5, string.Join(",", countRun.DamageByCard));
// "쓸 때마다 이 아이템 대기 +3초"(바다그림자 꼴, Subtract): 2초 → 5초 → 8초, 10초에 2회(2초, 7초).
var growRun = gameSim.Run(new[] { Piece("grow", "Grow", 0) }, Array.Empty<CardInfo>(), 10);
// 게임 순서: 쓰면 남은 대기를 그때 최대치(2초)로 되돌린 뒤 "대기 +3초"가 걸린다 → 2초 · 4초(남은 2초) · 9초(남은 5초) = 3회.
Check("Subtract 는 빼기(대기 늘어남, 10초 3회)", growRun.UsesByCard.GetValueOrDefault("Grow") == 3, string.Join(",", growRun.UsesByCard));
// "이것을 가속하면 피해 +100"(열 창 꼴): 가속은 무기(Blade)에만 → Lance 는 안 커짐(10 × 2회).
var lanceRun = gameSim.Run(new[] { Piece("hasten", "Hasten", 0), Piece("blade", "Blade", 1), Piece("lance", "Lance", 2) }, Array.Empty<CardInfo>(), 10);
Check("다른 카드가 가속받으면 '이것을 가속하면' 안 걸림", Math.Abs(lanceRun.DamageByCard.GetValueOrDefault("Lance") - 20) < 0.5, string.Join(",", lanceRun.DamageByCard));
// "다른 아이템의 서로 다른 종류마다 피해 100"(지게차 꼴): Blade(무기) 2장 → 종류 1 → 회당 100, 10초 2회.
var forkRun = gameSim.Run(new[] { Piece("fork", "Fork", 0), Piece("blade", "Blade", 1), Piece("blade", "Blade", 2) }, Array.Empty<CardInfo>(), 10);
Check("서로 다른 종류 수 × 100", Math.Abs(forkRun.DamageByCard.GetValueOrDefault("Fork") - 200) < 0.5, string.Join(",", forkRun.DamageByCard));
// "내 보호막만큼 피해"(스파이크 방패 꼴): 4초 20, 8초 남은 13.1 + 20 → 53.1.
var spikyRun = gameSim.Run(new[] { Piece("spiky", "Spiky", 0) }, Array.Empty<CardInfo>(), 10);
Check("보호막만큼 피해는 전투 중 쌓인 보호막으로", Math.Abs(spikyRun.DamageByCard.GetValueOrDefault("Spiky") - 53.1) < 1, string.Join(",", spikyRun.DamageByCard));
// 보호막 합만큼 피해(가시 재킷 꼴): 갑옷이 런 중 250 으로 컸으면 회당 300(50 + 250), 강화를 두 번 세지 않는다 → 10초 2회 600.
{
    CardInfo jacket = Piece("jacket", "Jacket", 0), plate = Piece("plate", "Plate", 1);
    jacket.Attributes = new() { ["DamageAmount"] = 300, ["ShieldApplyAmount"] = 50 };
    plate.Attributes = new() { ["ShieldApplyAmount"] = 250 };
    var pair = new[] { jacket, plate };
    gameSim.Calibrate(pair, Array.Empty<CardInfo>());
    var jacketRun = gameSim.Run(pair, Array.Empty<CardInfo>(), 10);
    Check("다른 카드의 커진 값은 한 번만 더한다", Math.Abs(jacketRun.DamageByCard.GetValueOrDefault("Jacket") - 600) < 1, string.Join(",", jacketRun.DamageByCard));
}
// "비행 중이면 다중 +1"(공중 포탑 꼴): 첫 사용(4초)에 날아올라 8초에는 두 번 → 10 + 20.
var turretRun = gameSim.Run(new[] { Piece("turret", "Turret", 0) }, Array.Empty<CardInfo>(), 10);
Check("비행 중이면 다중 +1 은 전투 중 날아올라도 붙는다", Math.Abs(turretRun.DamageByCard.GetValueOrDefault("Turret") - 30) < 0.5, string.Join(",", turretRun.DamageByCard));
// "N일째 이후" 오라(산호 갑옷 꼴): 2일째면 1일 오라만 → 회당 10, 10초 2회.
var dayBefore = BattleSimulator.AmbientDay;
BattleSimulator.AmbientDay = 2;
var dailyRun = gameSim.Run(new[] { Piece("daily", "Daily", 0) }, Array.Empty<CardInfo>(), 10);
BattleSimulator.AmbientDay = dayBefore;
Check("날짜 조건 오라는 그날까지만", Math.Abs(dailyRun.TotalDamage - 20) < 0.5, $"{dailyRun.TotalDamage}");
// "내 체력이 상대보다 적은 동안 +10"(필사적인 타격 꼴), 10초 2회: 모르는 상대 · 내가 더 많으면 꺼짐, 적으면 켜짐, 전투 중 뒤집히면 그때부터.
double Underdog(int? foe, double[]? mine = null) => gameSim.Run(new[] { Piece("underdog", "Underdog", 0) }, Array.Empty<CardInfo>(), 10,
    player: new Dictionary<string, int> { ["HealthMax"] = 1000 }, opponent: foe is { } f ? new Dictionary<string, int> { ["HealthMax"] = f } : null, selfHealth: mine).TotalDamage;
Check("체력 비교 조건: 상대를 모르면 꺼짐", Math.Abs(Underdog(null) - 20) < 0.5, $"{Underdog(null)}");
Check("체력 비교 조건: 내가 더 많으면 꺼짐", Math.Abs(Underdog(900) - 20) < 0.5, $"{Underdog(900)}");
Check("체력 비교 조건: 내가 더 적으면 켜짐", Math.Abs(Underdog(1100) - 40) < 0.5, $"{Underdog(1100)}");
var flip = new[] { 1, 1, 1, 1, 1, 1, 1, 0.5, 0.5, 0.5, 0.5 };
Check("체력 비교 조건: 전투 중 뒤집히면 그때부터", Math.Abs(Underdog(900, flip) - 30) < 0.5, $"{Underdog(900, flip)}");
// "대기 1초마다 10, 쓸 때마다 대기 +2초"(용의 혀 꼴): 2초 20 · 4초 40 · 8초 60.
var swellRun = gameSim.Run(new[] { Piece("swell", "Swell", 0) }, Array.Empty<CardInfo>(), 10);
Check("늘어난 대기만큼 효과도 커짐(20 + 40 + 60)", Math.Abs(swellRun.TotalDamage - 120) < 0.5, $"{swellRun.TotalDamage}");
// 파괴(붐붐 봇 · 트랙터 빔 꼴): 부서지는 카드의 "파괴될 때" 효과가 들어가고, "이 아이템이 파괴하면"은 자기가 부순 하나에만 걸린다.
var bombRun = gameSim.Run(new[] { Piece("bomb", "Bomb", 0) }, Array.Empty<CardInfo>(), 5);
Check("파괴될 때 피해 30이 한 번", Math.Abs(bombRun.TotalDamage - 30) < 0.5, $"{bombRun.TotalDamage}");
var beamRun = gameSim.Run(new[] { Piece("beam", "Beam", 0), Piece("axe", "Axe", 1), Piece("axe", "Axe", 2), Piece("axe", "Axe", 3) }, Array.Empty<CardInfo>(), 3);
Check("한 번 쓰면 오른쪽 하나만 부순다", Math.Abs(beamRun.TotalDamage - 10) < 0.5, $"{beamRun.TotalDamage}");
var otherRun = gameSim.Run(new[] { Piece("bomb", "Bomb", 0), Piece("beam", "Beam", 1) }, Array.Empty<CardInfo>(), 5);
Check("남이 부순 것에는 안 걸린다", Math.Abs(otherRun.TotalDamage - 30) < 0.5, $"{otherRun.TotalDamage}");
// 템포 카드가 있으면 1초에 1씩 저절로 찬다: 2초마다 쓰는 "템포 4: 피해 10"은 4 · 8초에만 나간다.
var pondRun = gameSim.Run(new[] { Piece("trio", "Trio", 0), Piece("pond", "Pond", 1) }, Array.Empty<CardInfo>(), 9);
Check("아이템을 쓰기 전 효과도 다중 시전마다 걸린다", Math.Abs(pondRun.Totals.GetValueOrDefault("독") - 24) < 0.01, string.Join(",", pondRun.Totals));
var bruteRun = gameSim.Run(new[] { Piece("brute", "Brute", 0) }, Array.Empty<CardInfo>(), 5, player: new Dictionary<string, int> { ["HealthMax"] = 1000 });
Check("전투 중 늘어난 최대 체력에 기대는 피해", Math.Abs(bruteRun.Totals.GetValueOrDefault("피해") - 300) < 0.01, string.Join(",", bruteRun.Totals));
{
    CardInfo Own(string id, string name, string own, int at, params string[] tags)
    {
        var c = Piece(id, name, at);
        return new CardInfo { Id = own, TemplateId = c.TemplateId, Name = name, InternalName = name, Type = "Item", Tier = "Bronze", Size = "Small", Socket = at, Tags = tags.ToList(), SellPrice = 1 };
    }
    var sapSnap = new GameSnapshot { Day = 4 };
    sapSnap.Board.Add(Own("gong", "Gong", "g", 0));
    sapSnap.Stash.Add(Own("sap", "Sap", "s", 0, "Loot"));
    var sapEngine = new RecommendationEngine(gameSim);
    Check("추출물: 독 아이템이 없으면 안 판다", sapEngine.SellBuffPlans(sapSnap, n => n).Count == 0);
    sapSnap.Board.Add(Own("dose", "Dose", "d", 1));
    Check("추출물: 독 아이템을 맨 왼쪽에 두고 판다", sapEngine.SellBuffPlans(sapSnap, n => n) is [{ SellerId: "s", TargetId: "d" }], string.Join(" / ", sapEngine.SellBuffPlans(sapSnap, n => n).Select(p => p.Note)));
    var loose = new OwnedAdvice { Card = sapSnap.Stash[0], InStash = true, SellCandidate = true };
    Check("쓸 데 없는 보관함 물건은 바로 판다", RecommendationEngine.JunkPlan(sapSnap, new[] { loose }, n => n) is { SellerId: "s", TargetId: "g" });
    loose.SellCandidate = false;
    Check("남길 물건은 안 판다", RecommendationEngine.JunkPlan(sapSnap, new[] { loose }, n => n) is null);
}
var gongRun = gameSim.Run(new[] { Piece("gong", "Gong", 0) }, Array.Empty<CardInfo>(), 9);
Check("템포는 1초에 1씩 저절로 찬다", Math.Abs(gongRun.Totals.GetValueOrDefault("피해") - 20) < 0.01, string.Join(",", gongRun.Totals));
Check("템포 카드가 없으면 차지 않는다", !fastRun.Totals.ContainsKey("템포"), string.Join(",", fastRun.Totals));
// 자리 덕분에 스킬이 붙여 준 태그 · 대기 감소는 카드를 옮기면 따라오지 않는다(12-24: 두 배치를 끝없이 맞바꿈).
{
    var ride = new[] { new CardInfo { TemplateId = "ride", Name = "Ride", InternalName = "Ride", Type = "Skill", Tier = "Bronze" } };
    CardInfo left = Piece("turret", "Turret", 0), right = Piece("slow", "Slow Gun", 1);
    left.Attributes = new() { ["CooldownMax"] = 4000, ["DamageAmount"] = 10, ["Multicast"] = 1 };
    right.Attributes = new() { ["CooldownMax"] = 1999, ["DamageAmount"] = 10, ["Multicast"] = 1 };
    right.Tags = new() { "Vehicle", "Relic" };
    gameSim.Calibrate(new[] { left, right }, ride);
    var stayed = gameSim.Run(new[] { left, right }, ride, 12.5).UsesByCard;
    var swapped = gameSim.Run(new[] { right, left }, ride, 12.5).UsesByCard;
    Check("맨 오른쪽 카드가 받은 태그 · 대기 감소는 옮기면 없어진다", !right.Tags.Contains("Vehicle") && right.Tags.Contains("Relic") &&
        stayed.GetValueOrDefault("Slow Gun") == 6 && stayed.GetValueOrDefault("Turret") == 3 &&
        swapped.GetValueOrDefault("Slow Gun") == 3 && swapped.GetValueOrDefault("Turret") == 6, $"{string.Join(",", stayed)} / {string.Join(",", swapped)} / {string.Join(",", right.Tags)}");
}
File.Delete(simTmp);

// 게임 모래폭풍 규칙(30초 시작, 틱 250ms → 150ms, 바닥부터 피해 +2): 누적 피해.
Check("모래폭풍 30초 전엔 없음", FightForecast.SandstormBySecond[30] == 0);
Check("모래폭풍 35초 누적 450", Math.Abs(FightForecast.SandstormBySecond[35] - 450) < 0.5, $"{FightForecast.SandstormBySecond[35]}");
Check("일찍 연 모래폭풍도 같은 세기로 시작", Math.Abs(FightForecast.SandstormAt(9.5, 4.5) - 450) < 0.5 && FightForecast.SandstormAt(4, 4.5) == 0, $"{FightForecast.SandstormAt(9.5, 4.5)}");
{
    // 전투 중 변신: 물약 21개가 한 바퀴에 모두 한 번씩(예전엔 7칸씩 건너 3개만).
    var seen = Enumerable.Range(0, 21).Select(t => BattleSimulator.SpawnIndex(t, 21, 0)).Distinct().Count();
    Check("변신 후보를 고르게 뽑음", seen == 21, $"{seen}");
    var sdb = new CardDatabase();
    var ssim = new BattleSimulator(sdb);
    CardInfo Of(string name, string type, string tier) { var e = sdb.Find(name)!; return new CardInfo { TemplateId = e.Id, Name = e.Name, InternalName = e.Name, Type = type, Tier = tier, Size = e.Size }; }
    var storm = ssim.Run(new[] { Of("Bottled Tornado", "Item", "Silver") }, Array.Empty<CardInfo>());
    Check("병에 담긴 토네이도는 첫 사용에 모래폭풍을 연다", Math.Abs(storm.StormAt - 5) < 0.2, $"{storm.StormAt}");
    Check("교체는 이길 확률이 오를 때만", RecommendationEngine.WorthSwapping(0.03, 0.95) && RecommendationEngine.WorthSwapping(0.012, 1.1)
        && !RecommendationEngine.WorthSwapping(0.012, 1.0) && !RecommendationEngine.WorthSwapping(-0.01, 1.5));
    Check("무기에만 듣는 카드", ssim.OnlyForWeapons(Of("Runic Potion", "Item", "Silver")) && !ssim.OnlyForWeapons(Of("Fire Potion", "Item", "Silver")));
    var twice = RecommendationEngine.WithSkill(new[] { Of("Gunner", "Skill", "Silver") }, Of("Gunner", "Skill", "Silver"));
    Check("같은 스킬 · 같은 등급은 합쳐져 한 등급 오름", twice.Count == 1 && twice[0].Tier == "Gold", $"{twice.Count} {twice[0].Tier}");
    // 꽉 찬 보드에서도 가진 것과 합쳐지는 카드는 오른 등급으로 평가한다(예전엔 "보드에 안 넣음" 0점).
    {
        var names = new[] { "Scalpel", "Letter Opener", "Basilisk Fang", "Broken Bottle", "Bottled Lightning", "Fire Potion", "Quill and Ink", "Magic Carpet", "Sleeping Potion", "Noxious Potion", "Energy Potion", "Vitality Potion", "Flying Potion" }
            .Where(n => sdb.Find(n)?.Tiers.ContainsKey("Gold") == true).ToArray();
        var x = 0;
        var full = names.Select(n => Of(n, "Item", "Silver")).TakeWhile(c => (x += c.Size == "Large" ? 3 : c.Size == "Medium" ? 2 : 1) <= 10).ToList(); x = 0;
        full = full.Select((c, i) => { c.Id = "b" + i; c.Socket = x; x += c.Size == "Large" ? 3 : c.Size == "Medium" ? 2 : 1; return c; }).ToList();
        var offer = Of(names[0], "Item", "Silver"); offer.Id = "o"; offer.BuyPrice = 4;
        var snap = new GameSnapshot { InRun = true, Hero = "Mak", Day = 5, State = "Encounter", Board = full, Selection = new List<CardInfo> { offer },
            Attributes = new Dictionary<string, int> { ["HealthMax"] = 1000, ["Health"] = 1000, ["Gold"] = 20, ["Level"] = 6 } };
        var got = new RecommendationEngine(ssim).Analyze(snap, new BuildCatalogService().Get("Mak")!).Options[0];
        Check($"꽉 찬 보드({x}칸)에서 합치기도 값을 친다", x >= 9 && got.PowerGain > 5 && !got.Reasons.Any(r => r.Contains("안 넣음")), $"{got.PowerGain} {string.Join(" | ", got.Reasons)}");
    }
    var potion = new[] { Of("Potion Potion", "Item", "Silver") };
    var few = ssim.Run(potion, Array.Empty<CardInfo>()).CastsByCard.Values.Sum();
    var more = ssim.Run(potion, new[] { Of("Gunner", "Skill", "Silver") }).CastsByCard.Values.Sum();
    Check("포수(최대 탄약 +1)는 변신으로 나온 물약에도 붙는다", more > few, $"{few} → {more}");
}
Check("모래폭풍은 계속 세짐", FightForecast.SandstormBySecond[60] > FightForecast.SandstormBySecond[50] * 2);
// 과잉 피해: 한 타는 상대 최대 체력까지만 센다(룬 칼날 "극대화마다 피해 2배"가 수십억이 되지 않게).
var hugeRun = gameSim.Run(new[] { Piece("huge", "Huge", 0) }, Array.Empty<CardInfo>(), 10,
    player: new Dictionary<string, int> { ["HealthMax"] = 1000 }, opponent: new Dictionary<string, int> { ["HealthMax"] = 3000 });
Check("한 타 피해는 상대 최대 체력까지(10초 2회 × 3000)", Math.Abs(hugeRun.TotalDamage - 6000) < 1, hugeRun.TotalDamage.ToString());

Console.WriteLine("리롤 셈");
var shelf = new (double Value, int Price, int Width)[] { (900, 16, 1), (300, 4, 1), (200, 4, 1), (-50, 2, 1) };
Check("골드가 되면 좋은 것부터", ShopMath.Buy(shelf, 24, 3, 10) is { Value: 1400, Count: 3, Missed: false });
Check("골드가 모자라면 싼 것만", ShopMath.Buy(shelf, 5, 3, 10) is { Value: 300, Count: 1, Missed: true });
Check("한 푼도 없으면 못 산다", ShopMath.Buy(shelf, 0, 3, 10) is { Value: 0, Count: 0, Missed: true });
Check("칸이 꽉 차면 둘째부터 깎는다", Math.Abs(ShopMath.Buy(shelf, 24, 3, 0).Value - (900 + 180 + 70)) < 1e-9);
// 반반으로 0 · 100: 한 번 50, 리롤 한 번이면 0 일 때만 돌려 75. 리롤 값 30 이면 (100 + 20) / 2 = 60.
var coinRng = new Random(1);
double Coin(int money) => money < 4 ? 0 : coinRng.Next(2) * 100;
Check("나쁠 때만 돌린다", Math.Abs(ShopMath.Expected(Coin, 20, 1, 2, 0, 20000) - 75) < 2);
Check("리롤 값을 뺀다", Math.Abs(ShopMath.Expected(Coin, 20, 1, 2, 30, 20000) - 60) < 2);
Check("돌리면 못 사면 안 돌린다", Math.Abs(ShopMath.Expected(Coin, 5, 1, 2, 0, 20000) - 50) < 2);

Console.WriteLine("상인 거래");
System.Text.Json.JsonElement J(string s) => System.Text.Json.JsonDocument.Parse(s).RootElement.Clone();
var quixel = new CardEntry("Quixel", "EventEncounter", null, null, null) { Auras = J("""{"3":{"Action":{"AttributeType":"SellPrice","Operation":"Add","Value":{"$type":"TFixedValue","Value":3},"Target":{"Conditions":{"$type":"TCardConditionalSize","Sizes":["Large"],"IsNot":false}}}}}""") };
var valpak = new CardEntry("Valpak", "EventEncounter", null, null, null) { Abilities = J("""{"0":{"Action":{"AttributeType":"BuyPrice","Operation":"Subtract","Value":{"$type":"TFixedValue","Value":1},"Target":{"$type":"TTargetCardSection","TargetSection":"SelectionSet","Conditions":{"$type":"TCardConditionalAttribute","Attribute":"BuyPrice","ComparisonOperator":"LessThanOrEqual","ComparisonValue":{"Value":3}}}}},"1":{"Action":{"AttributeType":"BuyPrice","Operation":"Multiply","Value":{"$type":"TFixedValue","Value":0.75},"Target":{"$type":"TTargetCardSection","TargetSection":"SelectionSet","Conditions":{"$type":"TCardConditionalAttribute","Attribute":"BuyPrice","ComparisonOperator":"GreaterThan","ComparisonValue":{"Value":3}}}}}}""") };
Check("퀵셀은 대형만 +3G", MerchantTrade.SellBonus(quixel, new CardInfo { Size = "Large" }) == 3 && MerchantTrade.SellBonus(quixel, new CardInfo { Size = "Small" }) == 0);
Check("발파크 할인(2→1, 4→3, 16→12)", MerchantTrade.Price(valpak, 2) == 1 && MerchantTrade.Price(valpak, 4) == 3 && MerchantTrade.Price(valpak, 16) == 12);
Check("할인 없는 상인", MerchantTrade.Price(quixel, 16) == 16);

Console.WriteLine("선택지 기록");
var offerPath = Path.Combine(Path.GetTempPath(), $"offers-{Guid.NewGuid():N}.jsonl");
CardInfo Card(string id, string type = "Item", int price = 4, string tier = "Bronze") =>
    new() { Id = id, TemplateId = "t-" + id, Name = id, Type = type, Tier = tier, BuyPrice = price };
GameSnapshot Screen(int hour, int gold, string state, string? at, int? rerolls, CardInfo[] shown, params CardInfo[] board)
{
    var s = Run(2, gold);
    s.Hour = hour; s.State = state; s.EncounterId = at; s.RerollsRemaining = rerolls;
    s.Selection.AddRange(shown); s.Board.AddRange(board);
    return s;
}
List<OfferRecord> Offers() => File.ReadAllLines(offerPath).Select(l => System.Text.Json.JsonSerializer.Deserialize<OfferRecord>(l)!).ToList();
CardInfo own = Card("own"), sa = Card("a"), sb = Card("b"), sc = Card("c"), sd = Card("d"), dup = Card("dup", price: 5);
dup.TemplateId = own.TemplateId;
CardInfo shop = Card("shop", "EventEncounter"), fightCard = Card("wolf", "CombatEncounter"), sk1 = Card("s1", "Skill"), sk2 = Card("s2", "Skill");
using (var log = new ChoiceLog(offerPath, null))
{
    log.Observe(Screen(1, 20, "Choice", null, null, new[] { shop }, own));
    log.Observe(Screen(1, 20, "Choice", null, null, new[] { shop, fightCard }, own));                          // 늦게 들어온 카드
    log.Score(new AdvisorResult { Options = new[] { new OptionAdvice { Card = shop, Score = 7, Rank = 1 }, new OptionAdvice { Card = fightCard, Score = 3, Rank = 2 } } });
    log.Observe(Screen(1, 20, "Encounter", "t-shop", 2, new[] { sa, sb, dup }, own));                          // 상인으로 들어감
    log.Observe(Screen(1, 16, "Encounter", "t-shop", 2, new[] { sb, dup }, own, sa));                          // a 를 삼
    log.Observe(Screen(1, 11, "Encounter", "t-shop", 2, new[] { sb }, own, sa));                               // dup 을 사서 own 과 합침(골드만 줆)
    log.Observe(Screen(1, 9, "Encounter", "t-shop", 1, new[] { sc, sd }, own, sa));                            // 리롤
    log.Observe(Screen(2, 9, "LevelUp", null, null, new[] { sk1, sk2 }, own, sa));                             // 안 사고 나감 → 레벨업
    var learned = Screen(2, 9, "Choice", null, null, new[] { fightCard }, own, sa);
    learned.Skills.Add(sk2);
    log.Observe(learned);
    var fighting = Screen(2, 9, "Combat", "t-wolf", null, Array.Empty<CardInfo>(), own, sa);
    fighting.InCombat = true;
    log.Observe(fighting);
    log.Observe(Screen(3, 9, "Encounter", "t-shop", 1, new[] { sc, sd }, own, sa));
}
var offers = Offers();
Check("화면마다 한 줄", offers.Count == 6, $"{offers.Count}");
Check("늦게 온 카드도 같은 화면", offers[0].Cards.Count == 2);
Check("고른 상인", offers[0].Cards[0].Picked == 1 && offers[0].Cards[1].Picked is null);
Check("추천 점수", offers[0].Cards[0].Score == 7 && offers[0].Cards[1].Rank == 2);
Check("그때 가진 카드", offers[0].Board.Single().Id == "own");
Check("산 순서(합친 것 포함)", offers[1].Cards.Select(c => c.Picked).SequenceEqual(new int?[] { 1, null, 2 }), string.Join(",", offers[1].Cards.Select(c => c.Picked)));
Check("리롤로 끝남 · 다음 묶음은 리롤 1", offers[1].End == "reroll" && offers[2].Reroll == 1);
Check("리롤 뒤 안 산 것", offers[2].Cards.All(c => c.Picked is null) && offers[2].End == "next");
Check("고른 스킬", offers[3].Cards[0].Picked is null && offers[3].Cards[1].Picked == 1);
Check("고른 전투", offers[4].Cards[0].Picked == 1 && offers[4].End == "combat");
Check("앱 끌 때 열린 화면", offers[5].End == "appExit");
using (var again = new ChoiceLog(offerPath, null))
{
    again.Observe(Screen(3, 9, "Encounter", "t-shop", 1, new[] { sc, sd }, own, sa));
    again.Observe(new GameSnapshot { InRun = false });
}
offers = Offers();
Check("앱을 다시 켜면 같은 런 · 이어진 화면 표시", offers.Count == 7 && offers[6].Resumed && offers[6].Run == offers[0].Run && offers[6].End == "runEnd");
File.Delete(offerPath);
// ── 10승 확률 ──
var sure = TenWinOdds.For(10, 9, 20, false, 0.98);
var last = TenWinOdds.For(12, 9, 1, true, 0.5);
Check("10승: 한 판 남고 지면 끝이면 그 판 승률", Math.Abs(last.Chance - 0.5) < 0.01 && last.LossesLeft == 1, $"{last.Chance:0.000}");
Check("10승: 폭이 값을 감싼다", last.Low < last.Chance && last.Chance < last.High && sure.Chance > 0.95);
Check("10승: 덱 승률이 높을수록 · 프레스티지가 많을수록 높다",
    TenWinOdds.For(6, 4, 15, false, 0.7).Chance > TenWinOdds.For(6, 4, 15, false, 0.4).Chance
    && TenWinOdds.For(6, 4, 15, false, 0.6).Chance > TenWinOdds.For(6, 4, 5, false, 0.6).Chance);
Check("10승: 버티기가 남으면 패배 한 번 더", TenWinOdds.For(12, 9, 1, false, 0.5) is { LossesLeft: 2 } spare && spare.Chance > last.Chance);
GameSnapshot RunAt(int day, int w, int l, int prestige) => new() { InRun = true, Hero = "Mak", Day = day, Victories = w, Losses = l, Attributes = new() { ["Prestige"] = prestige } };
BattleRecord Fought(int day, bool win, int prestige) => new() { Hero = "Mak", Day = day, Win = win, Kind = "pvp", Attributes = new() { ["Prestige"] = prestige } };
Check("10승: 오늘 이미 싸웠으면 다음은 내일", TenWinOdds.For(RunAt(5, 3, 2, 12), 0.6, false) == TenWinOdds.For(6, 3, 12, false, 0.6));
Check("10승: 프레스티지를 모르면 안 낸다", TenWinOdds.For(RunAt(5, 3, 1, 0), 0.6, false) is null);
Check("버티기 씀(9 − 11일차)", TenWinOdds.LastStandUsed(RunAt(12, 9, 2, 1), new[] { Fought(11, false, 9), Fought(10, true, 9), Fought(8, false, 17), Fought(14, false, 1) }));
Check("버티기 남음(정확히 1)", !TenWinOdds.LastStandUsed(RunAt(11, 7, 3, 1), new[] { Fought(10, false, 11), Fought(9, true, 11), Fought(8, false, 19), Fought(1, false, 20), Fought(13, false, 1) }));
// ── 계획(핵심 모으기 · 골드 남기기) ──
Check("핵심 모으기: 근거 없으면 3일차까지 0", RecommendationEngine.CollectRamp(3, 1, 7) == 0 && RecommendationEngine.CollectRamp(1, 4, 7) == 0);
Check("핵심 모으기: 핵심 2장이면 2일차부터", RecommendationEngine.CollectRamp(2, 2, 7) > 0.25 && RecommendationEngine.CollectRamp(9, 2, 7) == 1);
Check("6일차: 핵심 모으기가 크게 켜진다", RecommendationEngine.CollectRamp(5, 0, 7) < 0.4 && RecommendationEngine.CollectRamp(6, 0, 7) == 0.8 && RecommendationEngine.CollectRamp(8, 0, 7) == 1);
Check("6일차: 핵심 파는 상인 점수가 3을 넘고, 돈이 없으면 준다", RecommendationEngine.MerchantFit(5, 1, 5, 20, 8) == 3 && RecommendationEngine.MerchantFit(6, 0.6, 5, 20, 8) == 6
    && RecommendationEngine.MerchantFit(6, 0.6, 5, 2, 8) == 1.5);
Check("보관함 정리: 빈칸이 둘이 될 때까지 덜 아까운 것부터", RecommendationEngine.ToClear(new[] { (0.9, 1), (0.35, 1), (double.NaN, 1), (0.8, 1), (5.0, 1) }, 0, 1).SequenceEqual(new[] { 1, 3 }));
Check("보관함 정리: 셋째 칸은 정말 쓸 데 없는 것만", RecommendationEngine.ToClear(new[] { (0.1, 1), (0.2, 1) }, 2, 1).SequenceEqual(new[] { 0 }) && RecommendationEngine.ToClear(new[] { (0.5, 1) }, 2, 1).Count == 0);
Check("보관함 정리: 빈칸이 셋이면 안 판다", RecommendationEngine.ToClear(new[] { (0.1, 1) }, 3, 1).Count == 0);
Check("보관함 정리: 아까운 것은 꽉 차도 남긴다", RecommendationEngine.ToClear(new[] { (1.5, 1) }, 0, 1).Count == 0);
{
    EventFeedback.Entry Seen(string key, double predicted, double actual) => new(DateTime.Now, 8, key, key, predicted, actual);
    var seen = Enumerable.Repeat(Seen("shop1", 100, 200), 60).Concat(Enumerable.Repeat(Seen("event1", 100, 0), 60)).ToList();
    bool Shop(string id) => id.StartsWith("shop");
    var fresh = EventFeedback.Correct(seen, "shop2", Shop).Factor;
    Check("기록 보정: 처음 보는 상인도 상인들 배율로", fresh > 1.6 && fresh < 2, fresh.ToString());
    Check("기록 보정: 실속 없던 이벤트는 깎는다", EventFeedback.Correct(seen, "event2", Shop).Factor < 0.4 && EventFeedback.Correct(seen, "event1", Shop).Factor == 0.2);
    Check("기록 보정: 한 번 크게 뛴 것에 끌려가지 않는다", EventFeedback.Correct(seen.Append(Seen("event3", 10, 99999)).ToList(), "event3", Shop).Factor < 1.6);
    Check("기록 보정: 기록이 없으면 그대로", EventFeedback.Correct(Array.Empty<EventFeedback.Entry>(), "shop3", Shop).Factor == 1);
}
{
    var gunner = new CardInfo { TemplateId = "gun", Name = "Gunner", InternalName = "Gunner", Type = "Skill" };
    Check("사격수는 웬만하면 집는다", RecommendationEngine.WantedSkillBonus(gunner, 3, Array.Empty<CardInfo>()) > 0 && RecommendationEngine.WantedSkillBonus(gunner, 3, new[] { gunner }) == 0
        && RecommendationEngine.WantedSkillBonus(gunner, 11, Array.Empty<CardInfo>()) == 0);
    Check("빌드가 안 정해졌으면 안 닮은 보드도 친다", RecommendationEngine.LaterWeight(0.1, 0.3) > 0.35 && Math.Abs(RecommendationEngine.LaterWeight(0.1, 1) - 0.1) < 1e-9);
}
Check("퀘스트 가망: 맞는 아이템이 많을수록 · 이를수록 높다", RecommendationEngine.QuestChance(1, 8, 0.6) == 1 && Math.Abs(RecommendationEngine.QuestChance(6, 8, 0.5) - 0.25) < 1e-9
    && RecommendationEngine.QuestChance(8, 8, 1) == 0 && RecommendationEngine.QuestChance(8, 0, 0) == 1);
{
    var holdDb = new CardDatabase();
    CardInfo Made(string name, string id, int sell = 0) { var e = holdDb.Find(name)!; return new CardInfo { Id = id, TemplateId = e.Id, Name = name, InternalName = name, Type = "Item", Tier = "Bronze", Size = e.Size, Attributes = new() { ["SellPrice"] = sell } }; }
    var snap = new GameSnapshot { Day = 3 };
    snap.Board.Add(Made("Aludel", "a")); snap.Stash.Add(Made("Catalyst", "c1"));
    Check("촉매 하나는 들고 있고, 두 개면 쓴다", RecommendationEngine.HoldCatalyst(snap, snap.Stash[0]));
    snap.Stash.Add(Made("Catalyst", "c2"));
    Check("촉매 두 개면 아끼지 않는다", !RecommendationEngine.HoldCatalyst(snap, snap.Stash[0]));
    Check("촉매는 정리할 때 팔지 않는다", RecommendationEngine.ChangesBoardWhenSold(holdDb.Find("Catalyst")) && !RecommendationEngine.ChangesBoardWhenSold(holdDb.Find("Aludel")) && !RecommendationEngine.ChangesBoardWhenSold(holdDb.Find("Extract")));
    Check("돈 아이템이 없으면 팔 것 없음", RecommendationEngine.CashPlan(snap, n => n) is null);
    snap.Stash.Add(Made("Spare Change", "coin"));
    Check("잔돈은 판매가가 0으로 와도 바로 판다", RecommendationEngine.CashPlan(snap, n => n) is { SellerId: "coin", TargetId: "a" });
    snap.Stash.RemoveAt(snap.Stash.Count - 1);
    snap.Stash.Add(Made("Chunk of Gold", "g", 2));
    Check("금 덩어리는 바로 판다", RecommendationEngine.CashPlan(snap, n => n) is { SellerId: "g", TargetId: "a" });
    // 테스트는 예전 cards.json 을 읽어 우상이 2단계까지뿐이라 직접 만든다.
    var visit = new QuestEntry(2, "Quest_3", 1, "Visit Zosima", System.Text.Json.JsonDocument.Parse("""{"$type":"TTriggerOnEncounterSelected","Conditions":{"$type":"TCardConditionalId","Id":"054e937d-553e-41a5-951b-62550f870f93"}}""").RootElement, default);
    Check("우상 3단계: 조시마 방문이 퀘스트", RecommendationEngine.VisitAdvances(visit, "054e937d-553e-41a5-951b-62550f870f93") && !RecommendationEngine.VisitAdvances(visit, "x"));
}
Check("보관함의 납을 바꾸면 승률이 지금보다 낮아지지 않는다", Math.Abs(RecommendationEngine.AfterChange(0.4, new[] { 0.3, 0.5 }, true) - 0.45) < 1e-9
    && Math.Abs(RecommendationEngine.AfterChange(0.4, new[] { 0.3, 0.4 }, false) - 0.35) < 1e-9);
Check("상점 등급은 날짜를 따른다: 몫의 합 1, 7일차엔 브론즈 없음", Enumerable.Range(1, 14).All(d => Math.Abs(RecommendationEngine.ShopTiersOn(d).Sum(x => x.Share) - 1) < 1e-9)
    && RecommendationEngine.ShopTiersOn(1) is [("Bronze", _)] && RecommendationEngine.ShopTiersOn(7).All(x => x.Tier != "Bronze"));
Check("골드가 남아돌면 쓰는 골드를 덜 아깝게", RecommendationEngine.ShopCostShare(10) == 0.5 && RecommendationEngine.ShopCostShare(30) == 0.25 && RecommendationEngine.ShopCostShare(58) == 0);
Check("골드가 넉넉하면 좋은 것을 사고 나서 리롤", RecommendationEngine.RichEnoughToBuyFirst(2.4, 63, 16, 2)
    && !RecommendationEngine.RichEnoughToBuyFirst(2.4, 30, 16, 2) && !RecommendationEngine.RichEnoughToBuyFirst(0.5, 63, 16, 2));
Check("리롤로 버리는 값은 추천 점수로 친다", RecommendationEngine.KeepFloor(new[] { (0.3, 0.0), (8.0, 0.0) }) == 800
    && RecommendationEngine.KeepFloor(new[] { (3.0, 100.0), (-5.0, 0.0) }) == 200 && RecommendationEngine.KeepFloor(new[] { (-5.0, 0.0) }) == 0);
Check("경험치 값은 레벨 9부터 크다(10레벨부터 보상이 좋다)", RecommendationEngine.XpPowerAt(8) == 40 && RecommendationEngine.XpPowerAt(9) == 150);
Check("몬스터에게 져도 골드 · 경험치는 받는다", RecommendationEngine.MonsterFightScore(0, 5, 2) == 2 && RecommendationEngine.MonsterFightScore(1, 5, 2) == 7);
Check("5일차부터 핵심 값은 실버로 본다", RecommendationEngine.ShopTier("Bronze", 4) == "Bronze" && RecommendationEngine.ShopTier("Bronze", 5) == "Silver" && RecommendationEngine.ShopTier("Diamond", 9) == "Diamond");
Check("골드 남기기: 넉넉하면 0, 축내면 깎임", RecommendationEngine.ReservePenalty(12, 4, 6) == 0 && RecommendationEngine.ReservePenalty(6, 4, 6) > RecommendationEngine.ReservePenalty(8, 4, 6)
    && RecommendationEngine.ReservePenalty(2, 2, 6) > 0);
List<(int Day, OpponentInfo Opponent, bool Player)> Past(int same, int next) =>
    Enumerable.Range(0, same + next).Select(i => (i < same ? 4 : 5, new OpponentInfo { Name = i < same ? "same" : "next" }, true)).ToList();
Check("승률 상대: 같은 날이 20명이면 그날만", RecommendationEngine.PickOpponents(Past(20, 15), 4, true) is { Count: 20 } only && only.All(o => o.Name == "same"));
Check("승률 상대: 모자라면 앞뒤 하루도", RecommendationEngine.PickOpponents(Past(19, 15), 4, true).Count == 34);
Check("배치 확인은 늘 앞뒤 하루", RecommendationEngine.PickOpponents(Past(20, 15), 4, false).Count == 35);
// ── 보관함에 남길 것 ──
Check("보관 가치: 오래 안 쓸수록 낮다", RecommendationEngine.KeepPoints(0, 0, -100, 10000, 0) > RecommendationEngine.KeepPoints(0, 0, -100, 10000, 2)
    && RecommendationEngine.KeepPoints(0, 0, -100, 10000, 2) > RecommendationEngine.KeepPoints(0, 0, -100, 10000, 5));
Check("보관 가치: 보드 힘의 10% 넘게 약해지면 다시 쓸 몫 0", RecommendationEngine.KeepPoints(0, 0, -1500, 10000, 0) == 0);
Check("보관 가치: 빌드 재료 · 변화 몫은 날이 지나도 남는다", RecommendationEngine.KeepPoints(2, 150, -5000, 10000, 9) == 3.5);
// ── 이벤트 보상 · 촉매(앱이 모르던 선택지) ──
var rewardTmp = Path.GetTempFileName();
File.WriteAllText(rewardTmp, """
[{"Id":"gun","Type":"Item","InternalName":"Gun","StartingTier":"Bronze","Size":"Small","Localization":{"Title":{"Text":"Gun"}},
  "Tiers":{"Bronze":{"Attributes":{"CooldownMax":4000,"DamageAmount":20,"Multicast":1}}},
  "Abilities":{"0":{"Trigger":{"$type":"TTriggerOnCardFired"},"Action":{"$type":"TActionPlayerDamage","Target":{"$type":"TTargetPlayerRelative","TargetMode":"Opponent"}}}}},
 {"Id":"coin","Type":"Item","InternalName":"Coin","StartingTier":"Bronze","Size":"Small","Localization":{"Title":{"Text":"Coin"}},"Tiers":{"Bronze":{"Attributes":{"BuyPrice":4}}}},
 {"Id":"bar","Type":"Item","InternalName":"Bar","StartingTier":"Bronze","Size":"Small","Localization":{"Title":{"Text":"Bar"}},"Tiers":{"Bronze":{"Attributes":{"SellPrice":0,"Custom_0":100}}},
  "Abilities":{"0":{"Trigger":{"$type":"TTriggerOnCardSold"},"Action":{"$type":"TActionPlayerModifyAttribute","AttributeType":"HealthMax","Operation":"Add",
    "Value":{"$type":"TReferenceValueCardAttribute","AttributeType":"Custom_0","Target":{"$type":"TTargetCardSelf"}}}}}},
 {"Id":"stash","Type":"EventEncounter","InternalName":"Stash","Localization":{"Title":{"Text":"Stash"}},
  "Abilities":{"0":{"Trigger":{"$type":"TTriggerOnCardSelected"},"Action":{"$type":"TActionGameSpawnCards","SpawnContext":{"Groups":[{"Filters":[{"$type":"TSpawnFilterIdList","Ids":["coin"]}]}],"Limit":{"$type":"TFixedValue","Value":3}}}}}},
 {"Id":"candy","Type":"EventEncounter","InternalName":"Candy","Localization":{"Title":{"Text":"Candy"}},
  "Abilities":{"0":{"Trigger":{"$type":"TTriggerOnCardSelected"},"Action":{"$type":"TActionGameSpawnCards","SpawnContext":{"Groups":[{"Filters":[{"$type":"TSpawnFilterIdList","Ids":["bar"]}]}],"Limit":{"$type":"TFixedValue","Value":2}}}}}},
 {"Id":"forge","Type":"EncounterStep","InternalName":"Forge","Localization":{"Title":{"Text":"Forge"}},
  "Abilities":{"0":{"Trigger":{"$type":"TTriggerOnCardSelected"},"Action":{"$type":"TActionPlayerModifyAttribute","AttributeType":"Gold","Operation":"Add",
    "Value":{"$type":"TReferenceValueCardCount","Target":{"$type":"TTargetCardSection","TargetSection":"AbsolutePlayerHandAndStash"},"Modifier":{"ModifyMode":"Multiply","Value":{"$type":"TFixedValue","Value":2}}}}}}},
 {"Id":"leave","Type":"EncounterStep","InternalName":"Leave","Localization":{"Title":{"Text":"Leave"}}},
 {"Id":"riddle","Type":"EncounterStep","InternalName":"Riddle","Localization":{"Title":{"Text":"Riddle"}},
  "Abilities":{"0":{"Trigger":{"$type":"TTriggerOnCardSelected"},"Action":{"$type":"TActionSomethingNew"}}}}]
""");
{
    var rewards = new RecommendationEngine(new BattleSimulator(new CardDatabase(rewardTmp))) { DeferSellTransform = true };
    CardInfo Pick(string id, string type) => new() { Id = "o-" + id, TemplateId = id, Name = id, Type = type };
    var at = new GameSnapshot
    {
        InRun = true, Hero = "Mak", Day = 3, State = "Encounter", Attributes = new() { ["Gold"] = 5, ["HealthMax"] = 500, ["Health"] = 500, ["Level"] = 5 },
        Board = new() { new() { Id = "g", TemplateId = "gun", Name = "Gun", InternalName = "Gun", Type = "Item", Tier = "Bronze", Size = "Small", Socket = 0 } },
        Selection = new() { Pick("stash", "EventEncounter"), Pick("candy", "EventEncounter"), Pick("forge", "EncounterStep"), Pick("leave", "EncounterStep"), Pick("riddle", "EncounterStep") },
    };
    var seen = rewards.Analyze(at, new BuildCatalogService().Get("Mak")!).Options.ToDictionary(o => o.Card.TemplateId!);
    Check("이벤트: 전투에 못 쓰는 선물은 팔아 받는 골드로(3개)", seen["stash"].PowerGain is > 0, $"{seen["stash"].PowerGain}");
    Check("이벤트: 팔면 최대 체력 +100 인 것 2개 = 그 체력 값", seen["candy"].PowerGain is >= 100, $"{seen["candy"].PowerGain}");
    Check("이벤트: 가진 아이템 1개 × 2골드", seen["forge"].PowerGain is > 0 && string.Join("", seen["forge"].Reasons).Contains("골드 +2"), string.Join("/", seen["forge"].Reasons));
    at.State = "Loot"; at.SelectionIsFree = true;
    at.Selection = new() { new() { Id = "o-coin", TemplateId = "coin", Name = "Coin", InternalName = "Coin", Type = "Item", Tier = "Bronze", Size = "Small" } };
    var loot = rewards.Analyze(at, new BuildCatalogService().Get("Mak")!).Options.Single();
    Check("전리품: 공짜면 못 쓰는 것도 판 골드만큼 +", loot.PowerGain is > 0 && loot.Score > 0, $"{loot.PowerGain} {string.Join("/", loot.Reasons)}");
    Check("이벤트: 하는 일이 없으면 0", seen["leave"].PowerGain == 0);
    Check("이벤트: 모르는 효과는 0 이 아니라 모름", seen["riddle"].PowerGain is null && string.Join("", seen["riddle"].Reasons).Contains("모름"));
}
File.WriteAllText(rewardTmp, """
[{"Id":"pot","Type":"Item","InternalName":"Pot","StartingTier":"Silver","Size":"Small","Tags":["Tool"],"Localization":{"Title":{"Text":"Pot"}},
  "Tiers":{"Silver":{"Attributes":{"CooldownMax":4000,"Multicast":1,"DamageAmount":0,"Custom_0":100}},"Gold":{"Attributes":{"Custom_0":300}}},
  "Abilities":{"0":{"Trigger":{"$type":"TTriggerOnCardFired"},"Action":{"$type":"TActionPlayerDamage","Target":{"$type":"TTargetPlayerRelative","TargetMode":"Opponent"}}}},
  "Auras":{"2":{"ActiveIn":"HandAndStash","Action":{"$type":"TAuraActionCardModifyAttribute","AttributeType":"DamageAmount","Operation":"Add",
     "Value":{"$type":"TReferenceValueCardTagCount","Distinct":true,"Target":{"$type":"TTargetCardSection","TargetSection":"SelfHand","ExcludeSelf":false},"DefaultValue":0,
       "Modifier":{"ModifyMode":"Multiply","Value":{"$type":"TReferenceValueCardAttribute","AttributeType":"Custom_0","Target":{"$type":"TTargetCardSelf"}}}},"Target":{"$type":"TTargetCardSelf"}}},
   "4":{"ActiveIn":"HandAndStash","Action":{"$type":"TAuraActionCardAddTagsBySource","Source":{"$type":"TTargetCardSection","TargetSection":"SelfHand","ExcludeSelf":true},"Target":{"$type":"TTargetCardSelf"}}}}},
 {"Id":"rock","Type":"Item","InternalName":"Rock","StartingTier":"Bronze","Size":"Small","Tags":["Tool"],"Localization":{"Title":{"Text":"Rock"}},"Tiers":{"Bronze":{"Attributes":{"BuyPrice":2}}}},
 {"Id":"duck","Type":"Item","InternalName":"Duck","StartingTier":"Bronze","Size":"Small","Tags":["Toy"],"Localization":{"Title":{"Text":"Duck"}},"Tiers":{"Bronze":{"Attributes":{"BuyPrice":2}}}},
 {"Id":"one","Type":"EncounterStep","InternalName":"one","Localization":{"Title":{"Text":"one"}},
  "Abilities":{"0":{"Trigger":{"$type":"TTriggerOnCardSelected"},"Action":{"$type":"TActionCardAddTagsRandom","Tags":["Toy","Food","Core","Ray","Trap","Tech","Dragon","Relic"],"Value":{"$type":"TFixedValue","Value":1},"Target":{"$type":"TTargetCardSection","TargetSection":"AbsolutePlayerHandAndStash"}}}}},
 {"Id":"two","Type":"EncounterStep","InternalName":"two","Localization":{"Title":{"Text":"two"}},
  "Abilities":{"0":{"Trigger":{"$type":"TTriggerOnCardSelected"},"Action":{"$type":"TActionCardAddTagsRandom","Tags":["Toy","Food","Core","Ray","Trap","Tech","Dragon","Relic"],"Value":{"$type":"TFixedValue","Value":2},"Target":{"$type":"TTargetCardSection","TargetSection":"AbsolutePlayerHandAndStash"}}}}},
 {"Id":"selfie","Type":"EncounterStep","InternalName":"selfie","Localization":{"Title":{"Text":"selfie"}},
  "Abilities":{"0":{"Trigger":{"$type":"TTriggerOnCardSelected"},"Action":{"$type":"TActionCardAddTagsRandom","Tags":["Toy","Food","Core","Ray","Trap","Tech","Dragon","Relic"],"Value":{"$type":"TFixedValue","Value":3},"Target":{"$type":"TTargetCardXMost","TargetSection":"AbsolutePlayerHand","TargetMode":"LeftMostCard"}}}}}]
""");
{
    var rewards = new RecommendationEngine(new BattleSimulator(new CardDatabase(rewardTmp))) { DeferSellTransform = true };
    CardInfo Own(string id, int socket, string tier = "Bronze") => new() { Id = id + socket, TemplateId = id, Name = id, InternalName = id, Type = "Item", Tier = tier, Size = "Small", Socket = socket, Tags = new() { "Tool" } };
    CardInfo Step(string id) => new() { Id = "o-" + id, TemplateId = id, Name = id, Type = "EncounterStep" };
    var at = new GameSnapshot
    {
        InRun = true, Hero = "Mak", Day = 5, State = "Encounter", Attributes = new() { ["Gold"] = 9, ["HealthMax"] = 500, ["Health"] = 500, ["Level"] = 5 },
        Board = new() { Own("pot", 0, "Silver"), Own("rock", 1) }, Selection = new() { Step("one"), Step("two"), Step("selfie") },
    };
    double Gain(string id) => rewards.Analyze(at, new BuildCatalogService().Get("Mak")!).Options.Single(o => o.Card.TemplateId == id).PowerGain ?? 0;
    var (one, two, selfie) = (Gain("one"), Gain("two"), Gain("selfie"));
    Check("종류 붙이기: 모두에 2개가 1개보다 낫고, 겹치는 종류는 한 번만 셈", one > 0 && two > one * 1.2 && two < one * 2.5, $"{one} {two}");
    Check("종류 붙이기: 맨 왼쪽에 3개", selfie > 0 && selfie > one, $"{one} {selfie}");
    at.Selection = new() { Own("duck", 5), Own("rock", 6) };
    at.Selection[0].Tags = new() { "Toy" };
    var options = rewards.Analyze(at, new BuildCatalogService().Get("Mak")!).Options.ToDictionary(o => o.Card.TemplateId!);
    Check("솥: 새 종류를 가져오는 아이템은 등급이 오른 뒤 몫까지", string.Join("", options["duck"].Reasons).Contains("새 종류 1개") && options["duck"].PowerGain > options["rock"].PowerGain,
        $"{options["duck"].PowerGain} {options["rock"].PowerGain} {string.Join("/", options["duck"].Reasons)}");
}
File.Delete(rewardTmp);
{
    CardInfo Named(string n) => new() { Name = n, Type = "Item" };
    var cores = RecommendationEngine.OnlyCores(new[] { Named("A"), Named("B"), Named("B"), Named("C") }, c => c.DisplayName != "C");
    Check("촉매: 한 장뿐인 목표 핵심만 지킨다", cores.SetEquals(new[] { "A" }));
}
Check("구매: 전투력은 올라도 승률이 떨어지면 점수가 준다", RecommendationEngine.WinBlend(300, -0.1, 5000) < 0);
Check("구매: 1일차는 승률 쪽을 더 본다", RecommendationEngine.WinBlend(300, -0.1, 1000, 1) < 0 && RecommendationEngine.WinBlend(300, -0.1, 1000, 5) > 0);
Check("구매: 전투력은 그대로여도 승률이 오르면 +", RecommendationEngine.WinBlend(0, 0.05, 5000) is > 200 and < 300);
{
    Check("팔아서 사기: 보관 가치 합이 가장 낮은 묶음", RecommendationEngine.FundingPlan(5, new[] { ("a", 4, 0.5), ("b", 2, 0.1), ("c", 8, 3.0), ("d", 4, 0.3) }) is { } fund
        && fund.Sell.OrderBy(x => x).SequenceEqual(new[] { "b", "d" }) && Math.Abs(fund.Cost - 0.4) < 1e-9);
    Check("팔아서 사기: 지킬 것은 안 팔고, 못 채우면 없음", RecommendationEngine.FundingPlan(5, new[] { ("a", 9, double.PositiveInfinity), ("b", 2, 0.1) }) is null);
    Check("팔아서 사기: 치우면 이어진 칸이 나는지", BazaarAdvisor.Plugin.RoomPlan.Fits(new string?[] { "a", "b", "c" }, _ => true, 2, new[] { "a", "b" })
        && !BazaarAdvisor.Plugin.RoomPlan.Fits(new string?[] { "a", "b", "c" }, _ => true, 2, new[] { "a", "c" }));
    // 자리 마련: 한 칸짜리로 꽉 찬 보관함에 두 칸짜리를 받는다.
    var full = new string?[] { "a", "b", "c", "d", "big", "big" };
    var cost = new Dictionary<string, double> { ["a"] = 0.2, ["b"] = 1.5, ["c"] = 0.3, ["d"] = 0.4, ["big"] = 2 };
    var two = BazaarAdvisor.Plugin.RoomPlan.Cheapest(full, _ => true, 2, cost, 3);
    Check("자리 마련: 두 칸은 값이 가장 낮은 이웃 둘", two is { } t && string.Join(",", t.Sell) == "c,d", string.Join(",", two?.Sell ?? new()));
    Check("자리 마련: 값의 합이 새 아이템 점수를 넘으면 안 판다", BazaarAdvisor.Plugin.RoomPlan.Cheapest(full, _ => true, 2, cost, 0.5) is null);
    cost.Remove("c");
    Check("자리 마련: 팔면 안 되는 것은 건너뛴다", BazaarAdvisor.Plugin.RoomPlan.Cheapest(full, _ => true, 2, cost, 3) is { } k && !k.Sell.Contains("c"));
    Check("팔아서 사기: 자리까지 나게 더 판다", BazaarAdvisor.Plugin.RoomPlan.WithRoom(new string?[] { "a", "b", "big", "big" }, _ => true, 2, new[] { "a" },
        new Dictionary<string, double> { ["b"] = 1 }, 3) is { } both && string.Join(",", both) == "a,b");
    // 실제 장면(14판 7일차): 엔진(0-1) · 프로펠러(6-7)를 빼면 네 칸인데 떨어져 있어 세 칸짜리를 못 받았다.
    var moose = new string?[] { "engine", "engine", "mortar", "mortar", "dragon", "dragon", "prop", "prop", "dose", "claws" };
    var movable = new Dictionary<string, double> { ["engine"] = 0.9, ["prop"] = 0.9 };
    Check("자리 마련: 떨어진 칸도 몰아서", BazaarAdvisor.Plugin.RoomPlan.Cheapest(moose, _ => true, 3, movable, 10) is null
        && BazaarAdvisor.Plugin.RoomPlan.CheapestLoose(moose, _ => true, 3, movable, 10) is { Sell.Count: 2 }
        && BazaarAdvisor.Plugin.RoomPlan.CheapestLoose(moose, _ => true, 3, movable, 1) is null);
    var sold = moose.Select(x => x is "engine" or "prop" ? null : x).ToArray();
    var shifts = 0;
    while (BazaarAdvisor.Plugin.RoomPlan.NextShift(sold, _ => true) is { } shift && shifts++ < 9)
    {
        var wide = sold.Count(x => x == shift.Id);
        sold = sold.Select(x => x == shift.Id ? null : x).ToArray();
        for (var step = 0; step < wide; step++)
            sold[shift.To + step] = shift.Id;
    }
    Check("자리 마련: 왼쪽으로 당기면 빈칸이 오른쪽에 모인다", string.Join(",", sold.Select(x => x ?? "-")) == "mortar,mortar,dragon,dragon,dose,claws,-,-,-,-", string.Join(",", sold.Select(x => x ?? "-")));
    var gaps = new string?[] { "a", null, "b", "b", null, "c", null, null, "d", null };
    var none = new Dictionary<string, double>();
    var pack = BazaarAdvisor.Plugin.RoomPlan.CheapestLoose(gaps, _ => true, 3, none, 5);
    Check("자리 마련: 보관함 빈칸이 떨어져 있으면 안 팔고 몰아서", BazaarAdvisor.Plugin.RoomPlan.Cheapest(gaps, _ => true, 3, none, 5) is null && pack is { Sell.Count: 0 }
        && BazaarAdvisor.Plugin.RoomPlan.PreferStash(pack, null) && !BazaarAdvisor.Plugin.RoomPlan.PreferStash(null, pack));
    Check("자리 마련: 잠긴 칸은 못 쓴다", BazaarAdvisor.Plugin.RoomPlan.Cheapest(new string?[] { "a", null }, i => i == 0, 2, cost, 9) is null);
}
Console.WriteLine($"{passed} passed, {failures} failed");
return failures == 0 ? 0 : 1;

/// <summary>테스트용 번역 DB(해시 → 번역문).</summary>
internal sealed class DictionarySource(Dictionary<string, string> pairs) : ITranslationSource
{
    public string? Find(string hash) => pairs.TryGetValue(hash, out var text) ? text : null;
    public void Dispose() { }
}
