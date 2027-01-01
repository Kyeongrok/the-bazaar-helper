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
Check("전투가 이어질 확률: 뒤 날짜일수록 빨리 끝난다", BattleResult.StillFighting(12, 1) > 0.85 && Math.Abs(BattleResult.StillFighting(12, 10) - 0.35) < 1e-9
    && Math.Abs(BattleResult.StillFighting(13, 10) - 0.28) < 1e-9 && BattleResult.StillFighting(3, 10) > 0.98 && BattleResult.StillFighting(40, 10) == 0.01 && BattleResult.StillFighting(12, 0) == BattleResult.StillFighting(12));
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
Check("찾아야 할 스킬(그림용)은 글 목록의 스킬과 수가 같음", r5.MissingCoreSkills.Count == r5.MissingCore.Count(m => m.EndsWith(" (스킬)")) && r5.MissingCoreItems.Count + r5.MissingCoreSkills.Count == r5.MissingCore.Count);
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
{
    var at = new DateTime(2026, 12, 24, 18, 0, 0);
    BattleRecord B(int minute, int day, int hour, string record, string hero = "Mak") => new() { Time = at.AddMinutes(minute), Day = day, Hour = hour, Record = record, Hero = hero };
    IReadOnlyList<BattleRuns.Run> Runs(params BattleRecord[] oldFirst) => BattleRuns.Of(oldFirst.Reverse().ToList());
    var runs = Runs(B(0, 1, 3, "0승 0패"), B(2, 1, 6, "1승 0패"), B(5, 2, 3, "1승 0패"), B(8, 2, 6, "1승 1패"), B(20, 1, 3, "0승 0패"), B(22, 1, 6, "0승 1패"));
    Check("전투 기록: 런별로 묶고 최신 런이 먼저", runs.Count == 2 && runs[0].Start == at.AddMinutes(20) && runs[0].Losses == 1 &&
        runs[1] is { Wins: 1, Losses: 1, LastDay: 2, Battles.Count: 4 } && runs[1].Battles[0].Time == at.AddMinutes(8));
    Check("전투 기록: 1일차에 그만둔 런 · 다른 영웅은 나누고, 겹쳐 적힌 전투는 같은 런", Runs(B(0, 1, 3, "0승 0패"), B(9, 1, 3, "0승 0패")).Count == 2 &&
        Runs(B(0, 1, 3, "0승 0패"), B(2, 1, 6, "1승 0패", "Vanessa")).Count == 2 && Runs(B(0, 8, 6, "5승 3패"), B(0, 8, 6, "5승 3패")).Count == 1);
    BattleRuns.Run R(int wins, int losses, int day) => new(new DateTime(2026, 12, day), "Mak", 10, wins, losses, Array.Empty<BattleRecord>());
    Check("전투 기록: 승수 많은 런부터, 같으면 덜 진 런 · 최신 런", BattleRuns.ByWins(new[] { R(4, 5, 9), R(9, 5, 8), R(10, 2, 3), R(10, 0, 1), R(10, 2, 7) })
        .Select(r => (r.Wins, r.Losses, r.Start.Day)).SequenceEqual(new[] { (10, 0, 1), (10, 2, 7), (10, 2, 3), (9, 5, 8), (4, 5, 9) }));
    Check("전투 기록: 잘라 읽으면 앞이 빈 런은 뺀다", BattleRuns.Of(new[] { B(9, 1, 3, "0승 0패"), B(0, 5, 6, "3승 2패") }, cut: true).Count == 1);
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
 {"Id":"terror","Type":"Item","InternalName":"Terror","StartingTier":"Bronze","Size":"Small","Localization":{"Title":{"Text":"Terror"}},
  "Tiers":{"Bronze":{"Attributes":{"CooldownMax":4000,"DamageAmount":10,"Multicast":1}}},
  "Abilities":{"0":{"Trigger":{"$type":"TTriggerOnCardFired"},"Action":{"$type":"TActionPlayerDamage","Target":{"$type":"TTargetPlayerRelative","TargetMode":"Opponent"}}}},
  "Auras":{"3":{"Action":{"$type":"TAuraActionCardModifyAttribute","AttributeType":"RageApplyAmount","Operation":"Multiply","Value":{"$type":"TFixedValue","Value":2},"Target":{"$type":"TTargetCardSection","TargetSection":"SelfBoard","ExcludeSelf":false}}}}},
 {"Id":"wrath","Type":"Skill","InternalName":"Wrath","StartingTier":"Bronze","Size":"Medium","Localization":{"Title":{"Text":"Wrath"}},
  "Tiers":{"Bronze":{"Attributes":{"RageApplyAmount":10}}},
  "Abilities":{"0":{"Trigger":{"$type":"TTriggerOnFightStarted"},"Action":{"$type":"TActionPlayerRageApply","Target":{"$type":"TTargetPlayerRelative","TargetMode":"Self"}}}}},
 {"Id":"pipes","Type":"Item","InternalName":"Pipes","StartingTier":"Bronze","Size":"Medium","Localization":{"Title":{"Text":"Pipes"}},
  "Abilities":{"0":{"Id":"0","Trigger":{"$type":"TTriggerOnCardFired"},"Action":{"$type":"TActionPlayerHeal","Target":{"$type":"TTargetPlayerRelative","TargetMode":"Self"}}}},"Auras":{},
  "Tiers":{"Bronze":{"Attributes":{"CooldownMax":5000,"HealAmount":30},"AbilityIds":["0"]},"Diamond":{"Attributes":{"HealAmount":240},"AbilityIds":["0"]}}},
 {"Id":"mirror","Type":"Item","InternalName":"Mirror","StartingTier":"Gold","Size":"Medium","Localization":{"Title":{"Text":"Mirror"}},
  "Abilities":{"0":{"Id":"0","Trigger":{"$type":"TTriggerOnCardFired"},"Action":{"$type":"TActionCardMirrorTransform","SpawnContext":{"$type":"TSpawnContextQuery","Groups":[{"$type":"TSpawnGroup","Filters":[{"$type":"TSpawnFilterTarget","Target":{"$type":"TTargetCardPositional","Origin":"Self","TargetMode":"LeftCard","IncludeOrigin":false}}]}],"Limit":{"$type":"TFixedValue","Value":1.0}},"Target":{"$type":"TTargetCardSelf"}},
   "Prerequisites":[{"$type":"TPrerequisiteCardCount","Subject":{"$type":"TTargetCardPositional","Origin":"Self","TargetMode":"LeftCard","IncludeOrigin":false,"Conditions":{"$type":"TCardConditionalSize","Sizes":["Medium"],"IsNot":false}},"Comparison":"GreaterThanOrEqual","Amount":1}]}},"Auras":{},
  "Tiers":{"Gold":{"Attributes":{"CooldownMax":3000},"AbilityIds":["0"]},"Diamond":{"Attributes":{},"AbilityIds":["0"]}}},
 {"Id":"quick","Type":"Item","InternalName":"Quick","StartingTier":"Silver","Size":"Small","Localization":{"Title":{"Text":"Quick"}},
  "Abilities":{"0":{"Id":"0","Trigger":{"$type":"TTriggerOnCardFired"},"Action":{"$type":"TActionCardMirrorTransform","SpawnContext":{"$type":"TSpawnContextQuery","Groups":[{"$type":"TSpawnGroup","Filters":[{"$type":"TSpawnFilterTarget","Target":{"$type":"TTargetCardRandom","ExcludeSelf":false,"TargetSection":"SelfHand","Conditions":{"$type":"TCardConditionalAnd","Conditions":[{"$type":"TCardConditionalId","Id":"quick","IsNot":true},{"$type":"TCardConditionalSize","Sizes":["Medium"],"IsNot":false}]}}}]}],"Limit":{"$type":"TFixedValue","Value":1.0}},"Target":{"$type":"TTargetCardSelf"}}}},"Auras":{},
  "Tiers":{"Silver":{"Attributes":{"CooldownMax":3000},"AbilityIds":["0"]},"Diamond":{"Attributes":{},"AbilityIds":["0"]}}},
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
 {"Id":"gust","Type":"Skill","InternalName":"Gust","StartingTier":"Bronze","Localization":{"Title":{"Text":"Gust"}},"Tiers":{"Bronze":{"Attributes":{"HasteAmount":1000,"HasteTargets":2}}},
  "Abilities":{"0":{"Id":"0","Trigger":{"$type":"TTriggerOnFightStarted"},"Action":{"$type":"TActionCardHaste","Target":{"$type":"TTargetCardSection","TargetSection":"SelfHand"}}}}},
 {"Id":"chill","Type":"Skill","InternalName":"Chill","StartingTier":"Bronze","Localization":{"Title":{"Text":"Chill"}},"Tiers":{"Bronze":{"Attributes":{"FreezeAmount":2000,"FreezeTargets":1,"Custom_0":0}}},
  "Abilities":{"0":{"Id":"0","Trigger":{"$type":"TTriggerOnCardPerformedHaste","Subject":{"$type":"TTargetCardSection","TargetSection":"SelfBoard"}},"Action":{"$type":"TActionCardFreeze","Target":{"$type":"TTargetCardRandom","TargetSection":"OpponentHand"}},"Prerequisites":[{"$type":"TPrerequisiteCardCount","Subject":{"$type":"TTargetCardSelf","Conditions":{"$type":"TCardConditionalAttribute","Attribute":"Custom_0","ComparisonOperator":"Equal","ComparisonValue":{"$type":"TFixedValue","Value":0}}},"Comparison":"Equal","Amount":1}],"Priority":"Medium"},
    "1":{"Id":"1","Trigger":{"$type":"TTriggerOnCardPerformedHaste","Subject":{"$type":"TTargetCardSection","TargetSection":"SelfBoard"}},"Action":{"$type":"TActionCardModifyAttribute","AttributeType":"Custom_0","Operation":"Add","Value":{"$type":"TFixedValue","Value":1},"Target":{"$type":"TTargetCardSelf"}},"Priority":"Immediate"}}},
 {"Id":"dash","Type":"Item","InternalName":"Dash","StartingTier":"Bronze","Size":"Small","Localization":{"Title":{"Text":"Dash"}},
  "Tiers":{"Bronze":{"Attributes":{"CooldownMax":2000,"HasteAmount":1000,"HasteTargets":2,"Multicast":1}}},
  "Abilities":{"0":{"Trigger":{"$type":"TTriggerOnCardFired"},"Action":{"$type":"TActionCardHaste","Target":{"$type":"TTargetCardSection","TargetSection":"SelfHand"}}}}},
 {"Id":"clam","Type":"Item","InternalName":"Clam","StartingTier":"Bronze","Size":"Small","Localization":{"Title":{"Text":"Clam"}},
  "Tiers":{"Bronze":{"Attributes":{"CooldownMax":7000,"DamageAmount":10,"Multicast":1,"Custom_0":0,"Custom_1":2}}},
  "Abilities":{"0":{"Id":"0","Trigger":{"$type":"TTriggerOnCardFired"},"Action":{"$type":"TActionPlayerDamage","Target":{"$type":"TTargetPlayerRelative","TargetMode":"Opponent"}}},
    "1":{"Id":"1","Trigger":{"$type":"TTriggerOnItemUsed","Subject":{"$type":"TTargetCardSection","TargetSection":"OpponentHand","ExcludeSelf":true}},"Action":{"$type":"TActionCardForceUse","Target":{"$type":"TTargetCardSelf"}},"Priority":"Medium","Prerequisites":[{"$type":"TPrerequisiteCardCount","Subject":{"$type":"TTargetCardSelf","Conditions":{"$type":"TCardConditionalAttribute","Attribute":"Custom_0","ComparisonOperator":"LessThan","ComparisonValue":{"$type":"TReferenceValueCardAttribute","AttributeType":"Custom_1","Target":{"$type":"TTargetCardSelf"}}}},"Comparison":"Equal","Amount":1}]},
    "3":{"Id":"3","Trigger":{"$type":"TTriggerOnItemUsed","Subject":{"$type":"TTargetCardSection","TargetSection":"OpponentHand","ExcludeSelf":true}},"Action":{"$type":"TActionCardModifyAttribute","AttributeType":"Custom_0","Operation":"Add","Value":{"$type":"TFixedValue","Value":1},"Target":{"$type":"TTargetCardSelf"}},"Priority":"Immediate"}}},
 {"Id":"snare","Type":"Item","InternalName":"Snare","StartingTier":"Bronze","Size":"Small","Localization":{"Title":{"Text":"Snare"}},
  "Tiers":{"Bronze":{"Attributes":{"CooldownMax":30000,"AmmoMax":1,"DamageAmount":10,"Multicast":1}}},
  "Abilities":{"0":{"Id":"0","Trigger":{"$type":"TTriggerOnCardFired"},"Action":{"$type":"TActionPlayerDamage","Target":{"$type":"TTargetPlayerRelative","TargetMode":"Opponent"}}},
    "2":{"Id":"2","Trigger":{"$type":"TTriggerOnItemUsed","Subject":{"$type":"TTargetCardSection","TargetSection":"OpponentHand","ExcludeSelf":true}},"Action":{"$type":"TActionCardForceUse","Target":{"$type":"TTargetCardSelf"}},"Priority":"Medium"}}},
 {"Id":"liner","Type":"Item","InternalName":"Liner","StartingTier":"Bronze","Size":"Small","Localization":{"Title":{"Text":"Liner"}},
  "Tiers":{"Bronze":{"Attributes":{"CooldownMax":4000,"DamageAmount":10,"Multicast":1,"FlyingTargets":1}}},
  "Abilities":{"0":{"Id":"0","Trigger":{"$type":"TTriggerOnCardFired"},"Action":{"$type":"TActionPlayerDamage","Target":{"$type":"TTargetPlayerRelative","TargetMode":"Opponent"}}},
    "1":{"Id":"1","Trigger":{"$type":"TTriggerOnCardFired"},"Action":{"$type":"TActionCardFlyingStart","Target":{"$type":"TTargetCardSelf"}}}},
  "Auras":{"2":{"Action":{"$type":"TAuraActionCardModifyAttribute","AttributeType":"Multicast","Operation":"Add","Value":{"$type":"TReferenceValueCardCount","Target":{"$type":"TTargetCardSection","TargetSection":"SelfHand","ExcludeSelf":false,"Conditions":{"$type":"TCardConditionalAttribute","Attribute":"Flying","ComparisonOperator":"Equal","ComparisonValue":{"$type":"TFixedValue","Value":1}}},"DefaultValue":0},"Target":{"$type":"TTargetCardSelf"}}}}},
 {"Id":"balloon","Type":"Item","InternalName":"Balloon","StartingTier":"Bronze","Size":"Small","Localization":{"Title":{"Text":"Balloon"}},
  "Tiers":{"Bronze":{"Attributes":{"CooldownMax":4000,"ShieldApplyAmount":10,"Multicast":1}}},
  "Abilities":{"0":{"Id":"0","Trigger":{"$type":"TTriggerOnCardFired"},"Action":{"$type":"TActionPlayerShieldApply","Target":{"$type":"TTargetPlayerRelative","TargetMode":"Self"}}}},
  "Auras":{"2":{"Action":{"$type":"TAuraActionCardModifyAttribute","AttributeType":"FlatCooldownReduction","Operation":"Add","Value":{"$type":"TFixedValue","Value":2000},"Target":{"$type":"TTargetCardSelf"}},"Prerequisites":[{"$type":"TPrerequisitePlayer","Subject":{"$type":"TTargetPlayerRelative","TargetMode":"Self","Conditions":{"$type":"TPlayerConditionalAttribute","Attribute":"Shield","ComparisonOperator":"GreaterThan","ComparisonValue":{"$type":"TFixedValue","Value":0}}}}]}}},
 {"Id":"obsid","Type":"Item","InternalName":"Obsid","StartingTier":"Bronze","Size":"Small","Localization":{"Title":{"Text":"Obsid"}},
  "Tiers":{"Bronze":{"Attributes":{"CooldownMax":4000,"DamageAmount":10,"Custom_0":10,"Multicast":1}}},
  "Abilities":{"0":{"Id":"0","Trigger":{"$type":"TTriggerOnCardFired"},"Action":{"$type":"TActionPlayerDamage","Target":{"$type":"TTargetPlayerRelative","TargetMode":"Opponent"}}},
    "1":{"Id":"1","Priority":"Low","Trigger":{"$type":"TTriggerOnCardFired"},"Action":{"$type":"TActionCardModifyAttribute","AttributeType":"DamageAmount","Operation":"Add","Value":{"$type":"TReferenceValueCardAttribute","AttributeType":"Custom_0","Target":{"$type":"TTargetCardSelf"}},"Target":{"$type":"TTargetCardSelf"}}}},
  "Auras":{"2":{"Action":{"$type":"TAuraActionCardModifyAttribute","AttributeType":"DamageAmount","Operation":"Multiply","Value":{"$type":"TFixedValue","Value":2},"Target":{"$type":"TTargetCardSelf"}}}}},
 {"Id":"quill","Type":"Item","InternalName":"Quill","StartingTier":"Bronze","Size":"Small","Localization":{"Title":{"Text":"Quill"}},
  "Tiers":{"Bronze":{"Attributes":{"PoisonApplyAmount":2,"Multicast":1}}},
  "Abilities":{"0":{"Id":"0","Trigger":{"$type":"TTriggerOnItemUsed","Subject":{"$type":"TTargetCardSection","TargetSection":"OpponentHand","Conditions":{"$type":"TCardConditionalTag","Tags":["Weapon"],"Operator":"Any"}}},"Action":{"$type":"TActionPlayerPoisonApply","Target":{"$type":"TTargetPlayerRelative","TargetMode":"Opponent"}}}}},
 {"Id":"venom","Type":"Item","InternalName":"Venom","StartingTier":"Bronze","Size":"Small","Localization":{"Title":{"Text":"Venom"}},
  "Tiers":{"Bronze":{"Attributes":{"CooldownMax":3000,"PoisonApplyAmount":10},"AbilityIds":["0"],"AuraIds":[]}},"Auras":{},
  "Abilities":{"0":{"Id":"0","Trigger":{"$type":"TTriggerOnCardFired"},"ActiveIn":"HandOnly","Action":{"$type":"TActionPlayerPoisonApply","ReferenceValue":null,
    "Target":{"$type":"TTargetPlayerRelative","TargetMode":"Opponent","Conditions":null}}}}},
 {"Id":"brew","Type":"Item","InternalName":"Brew","StartingTier":"Bronze","Size":"Small","Localization":{"Title":{"Text":"Brew"}},
  "Tiers":{"Bronze":{"Attributes":{"CooldownMax":1000,"AmmoMax":1,"Custom_0":100},"AbilityIds":["0"],"AuraIds":[]}},"Auras":{},
  "Abilities":{"0":{"Id":"0","Trigger":{"$type":"TTriggerOnCardFired"},"ActiveIn":"HandOnly","Action":{"$type":"TActionCardModifyAttribute","AttributeType":"CritChance","Operation":"Add",
    "Value":{"$type":"TReferenceValueCardAttribute","AttributeType":"Custom_0","Target":{"$type":"TTargetCardSelf","Conditions":null},"DefaultValue":0},
    "Duration":{"$type":"TCombatDuration","DurationInMs":2500},"Target":{"$type":"TTargetCardSection","TargetSection":"SelfHand","ExcludeSelf":false,"Conditions":null}}}}},
 {"Id":"regenring","Type":"Item","InternalName":"Regen Ring","StartingTier":"Bronze","Size":"Small","Localization":{"Title":{"Text":"Regen Ring"}},
  "Tiers":{"Bronze":{"Attributes":{"RegenApplyAmount":10},"AbilityIds":[],"AuraIds":["1"]}},"Abilities":{},
  "Auras":{"1":{"Id":"1","ActiveIn":"HandOnly","Action":{"$type":"TAuraActionPlayerModifyAttribute","AttributeType":"HealthRegen","Operation":"Add",
    "Value":{"$type":"TReferenceValueCardAttribute","AttributeType":"RegenApplyAmount","Target":{"$type":"TTargetCardSelf","Conditions":null},"DefaultValue":0},
    "Target":{"$type":"TTargetPlayerRelative","TargetMode":"Self","Conditions":null}}}}},
 {"Id":"aminor","Type":"Skill","InternalName":"A Minor","StartingTier":"Bronze","Size":"Medium","Localization":{"Title":{"Text":"A Minor"}},
  "Tiers":{"Bronze":{"Attributes":{"Custom_0":3}}}},
 {"Id":"racer","Type":"Item","InternalName":"Racer","StartingTier":"Bronze","Size":"Small","Localization":{"Title":{"Text":"Racer"}},
  "Tiers":{"Bronze":{"Attributes":{"CooldownMax":4000,"DamageAmount":10,"Multicast":1}}},
  "Abilities":{"0":{"Id":"0","Trigger":{"$type":"TTriggerOnCardFired"},"Action":{"$type":"TActionPlayerDamage","Target":{"$type":"TTargetPlayerRelative","TargetMode":"Opponent"}}},
    "1":{"Id":"1","Priority":"Low","Trigger":{"$type":"TTriggerOnCardFired"},"Action":{"$type":"TActionCardModifyAttribute","AttributeType":"DamageAmount","Operation":"Add","Value":{"$type":"TReferenceValueCardAttributeUnscaled","AttributeType":"DamageAmount","Target":{"$type":"TTargetCardSelf"}},"Target":{"$type":"TTargetCardSelf"}}}},
  "Auras":{"2":{"Action":{"$type":"TAuraActionCardModifyAttribute","AttributeType":"DamageAmount","Operation":"Multiply","Value":{"$type":"TFixedValue","Value":2},"Target":{"$type":"TTargetCardSelf"}}}}},
 {"Id":"stream","Type":"Item","InternalName":"Stream","StartingTier":"Bronze","Size":"Small","Localization":{"Title":{"Text":"Stream"}},
  "Tiers":{"Bronze":{"Attributes":{"Custom_0":10}}},
  "Abilities":{"3":{"Id":"3","Priority":"Highest","Trigger":{"$type":"TTriggerOnItemUsed","Subject":{"$type":"TTargetCardSection","TargetSection":"SelfHand","ExcludeSelf":true}},"Action":{"$type":"TActionCardModifyAttribute","AttributeType":"SellPrice","Operation":"Add","Value":{"$type":"TReferenceValueCardAttribute","AttributeType":"Custom_0","Target":{"$type":"TTargetCardSelf"}},"Target":{"$type":"TTargetCardTriggerSource"}}}},
  "Auras":{"0":{"Action":{"$type":"TAuraActionCardModifyAttribute","AttributeType":"DamageAmount","Operation":"Add","Value":{"$type":"TReferenceValueCardAttribute","AttributeType":"SellPrice","Target":null},"Target":{"$type":"TTargetCardSection","TargetSection":"SelfHand","ExcludeSelf":true}}}}},
 {"Id":"allslow","Type":"Item","InternalName":"AllSlow","StartingTier":"Bronze","Size":"Small","Localization":{"Title":{"Text":"AllSlow"}},
  "Tiers":{"Bronze":{"Attributes":{"CooldownMax":4000,"SlowAmount":1000,"DamageAmount":10,"Multicast":1}}},
  "Abilities":{"0":{"Id":"0","Trigger":{"$type":"TTriggerOnCardFired"},"Action":{"$type":"TActionCardSlow","Target":{"$type":"TTargetCardRandom","ExcludeSelf":false,"TargetSection":"AllHands"}}},
    "1":{"Id":"1","Trigger":{"$type":"TTriggerOnCardPerformedSlow","Subject":{"$type":"TTargetCardSection","TargetSection":"SelfBoard","ExcludeSelf":false}},"Action":{"$type":"TActionPlayerDamage","Target":{"$type":"TTargetPlayerRelative","TargetMode":"Opponent"}}}}},
 {"Id":"oneslow","Type":"Item","InternalName":"OneSlow","StartingTier":"Bronze","Size":"Small","Localization":{"Title":{"Text":"OneSlow"}},
  "Tiers":{"Bronze":{"Attributes":{"CooldownMax":4000,"SlowAmount":1000,"SlowTargets":10,"DamageAmount":10,"Multicast":1}}},
  "Abilities":{"0":{"Id":"0","Trigger":{"$type":"TTriggerOnCardFired"},"Action":{"$type":"TActionCardSlow","TargetCount":{"$type":"TFixedValue","Value":1.0},"Target":{"$type":"TTargetCardRandom","ExcludeSelf":false,"TargetSection":"OpponentHand"}}},
    "1":{"Id":"1","Trigger":{"$type":"TTriggerOnCardPerformedSlow","Subject":{"$type":"TTargetCardSection","TargetSection":"SelfBoard","ExcludeSelf":false}},"Action":{"$type":"TActionPlayerDamage","Target":{"$type":"TTargetPlayerRelative","TargetMode":"Opponent"}}}}},
 {"Id":"tenslow","Type":"Item","InternalName":"TenSlow","StartingTier":"Bronze","Size":"Small","Localization":{"Title":{"Text":"TenSlow"}},
  "Tiers":{"Bronze":{"Attributes":{"CooldownMax":4000,"SlowAmount":1000,"SlowTargets":10,"DamageAmount":10,"Multicast":1}}},
  "Abilities":{"0":{"Id":"0","Trigger":{"$type":"TTriggerOnCardFired"},"Action":{"$type":"TActionCardSlow","Target":{"$type":"TTargetCardRandom","ExcludeSelf":false,"TargetSection":"OpponentHand"}}},
    "1":{"Id":"1","Trigger":{"$type":"TTriggerOnCardPerformedSlow","Subject":{"$type":"TTargetCardSection","TargetSection":"SelfBoard","ExcludeSelf":false}},"Action":{"$type":"TActionPlayerDamage","Target":{"$type":"TTargetPlayerRelative","TargetMode":"Opponent"}}}}},
 {"Id":"claws","Type":"Item","InternalName":"Claws","StartingTier":"Bronze","Size":"Small","Localization":{"Title":{"Text":"Claws"}},
  "Tiers":{"Bronze":{"Attributes":{"CooldownMax":4000,"DamageAmount":10,"Multicast":1}}},
  "Abilities":{"0":{"Id":"0","Trigger":{"$type":"TTriggerOnCardFired"},"Action":{"$type":"TActionPlayerDamage","Target":{"$type":"TTargetPlayerRelative","TargetMode":"Opponent"}}}},
  "Auras":{"1":{"Action":{"$type":"TAuraActionCardModifyAttribute","AttributeType":"Multicast","Operation":"Add","Value":{"$type":"TFixedValue","Value":1.0},"Target":{"$type":"TTargetCardSelf"}},"Prerequisites":[{"$type":"TPrerequisitePlayer","Subject":{"$type":"TTargetPlayerRelative","TargetMode":"Opponent","Conditions":{"$type":"TPlayerConditionalAttribute","Attribute":"Poison","ComparisonOperator":"GreaterThan","ComparisonValue":{"$type":"TFixedValue","Value":0.0}}}}]},"2":{"Action":{"$type":"TAuraActionCardModifyAttribute","AttributeType":"Multicast","Operation":"Add","Value":{"$type":"TFixedValue","Value":1.0},"Target":{"$type":"TTargetCardSelf"}},"Prerequisites":[{"$type":"TPrerequisitePlayer","Subject":{"$type":"TTargetPlayerRelative","TargetMode":"Self","Conditions":{"$type":"TPlayerConditionalAttribute","Attribute":"Poison","ComparisonOperator":"GreaterThan","ComparisonValue":{"$type":"TFixedValue","Value":0.0}}}}]}}},
 {"Id":"selfbite","Type":"Item","InternalName":"SelfBite","StartingTier":"Bronze","Size":"Small","Localization":{"Title":{"Text":"SelfBite"}},
  "Tiers":{"Bronze":{"Attributes":{"PoisonApplyAmount":2}}},
  "Abilities":{"0":{"Id":"0","Trigger":{"$type":"TTriggerOnFightStarted"},"Action":{"$type":"TActionPlayerPoisonApply","Target":{"$type":"TTargetPlayerRelative","TargetMode":"Self"}}}}},
 {"Id":"mender","Type":"Item","InternalName":"Mender","StartingTier":"Bronze","Size":"Small","Localization":{"Title":{"Text":"Mender"}},
  "Tiers":{"Bronze":{"Attributes":{"CooldownMax":1000,"HealAmount":20,"Multicast":1}}},
  "Abilities":{"0":{"Id":"0","Trigger":{"$type":"TTriggerOnCardFired"},"Action":{"$type":"TActionPlayerHeal","Target":{"$type":"TTargetPlayerRelative","TargetMode":"Self"}}}}},
 {"Id":"tenth","Type":"Item","InternalName":"Tenth","StartingTier":"Bronze","Size":"Small","Localization":{"Title":{"Text":"Tenth"}},
  "Tiers":{"Bronze":{"Attributes":{"CooldownMax":4000,"DamageAmount":10,"Multicast":1,"Custom_2":9}}},
  "Abilities":{"0":{"Id":"0","Trigger":{"$type":"TTriggerOnCardFired"},"Action":{"$type":"TActionPlayerDamage","Target":{"$type":"TTargetPlayerRelative","TargetMode":"Opponent"}}}},
  "Auras":{"2":{"Action":{"$type":"TAuraActionCardModifyAttribute","AttributeType":"Multicast","Operation":"Add","Value":{"$type":"TReferenceValueCardAttribute","AttributeType":"Custom_2","Target":{"$type":"TTargetCardSelf"},"DefaultValue":0,"Modifier":{"ModifyMode":"Multiply","Value":{"$type":"TFixedValue","Value":0.1},"ShouldRound":false}},"Target":{"$type":"TTargetCardSelf"}}}}},
 {"Id":"volley","Type":"Item","InternalName":"Volley","StartingTier":"Bronze","Size":"Small","Localization":{"Title":{"Text":"Volley"}},
  "Tiers":{"Bronze":{"Attributes":{"CooldownMax":1000,"DamageAmount":1,"Multicast":20}}},
  "Abilities":{"0":{"Id":"0","Trigger":{"$type":"TTriggerOnCardFired"},"Action":{"$type":"TActionPlayerDamage","Target":{"$type":"TTargetPlayerRelative","TargetMode":"Opponent"}}}}},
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
 {"Id":"razor","Type":"Item","InternalName":"Razor","StartingTier":"Bronze","Size":"Small","Localization":{"Title":{"Text":"Razor"}},
  "Tiers":{"Bronze":{"Attributes":{"Custom_2":10}}},
  "Abilities":{"3":{"Id":"3","Trigger":{"$type":"TTriggerOnPlayerAttributeChanged","Subject":{"$type":"TTargetPlayerRelative","TargetMode":"Self"},"AttributeType":"Tempo","ChangeType":"Loss"},"Action":{"$type":"TActionCardModifyAttribute","AttributeType":"DamageAmount","Operation":"Add",
   "Value":{"$type":"TReferenceValueCardAttribute","AttributeType":"Custom_2","Target":{"$type":"TTargetCardSelf"}},"Target":{"$type":"TTargetCardPositional","Origin":"Self","TargetMode":"Neighbor","IncludeOrigin":false}}}}},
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
 {"Id":"lost","Type":"Item","InternalName":"Lost","StartingTier":"Bronze","Size":"Small","Localization":{"Title":{"Text":"Lost"}},
  "Tiers":{"Bronze":{"Attributes":{"CooldownMax":4000},"AbilityIds":["0","1"]}},
  "Abilities":{"0":{"Id":"0","Trigger":{"$type":"TTriggerOnCardFired"},"Action":{"$type":"TActionPlayerHeal","ReferenceValue":{"$type":"TFixedValue","Value":10.0},"Target":{"$type":"TTargetPlayerRelative","TargetMode":"Self"}}},
    "1":{"Id":"1","Trigger":{"$type":"TTriggerOnCardPerformedHeal","Subject":{"$type":"TTargetCardSection","TargetSection":"SelfBoard","ExcludeSelf":false}},"Action":{"$type":"TActionPlayerModifyAttribute","AttributeType":"HealthMax","Operation":"Add","Value":{"$type":"TFixedValue","Value":100.0},"Target":{"$type":"TTargetPlayerRelative","TargetMode":"Self"}}}}},
 {"Id":"saw","Type":"Item","InternalName":"Saw","StartingTier":"Bronze","Size":"Small","Localization":{"Title":{"Text":"Saw"}},
  "Tiers":{"Bronze":{"Attributes":{"CooldownMax":4000,"TransformTargets":1},"AbilityIds":["0"]}},
  "Abilities":{"0":{"Id":"0","Trigger":{"$type":"TTriggerOnCardFired"},"Action":{"$type":"TActionCardTransform","Target":{"$type":"TTargetCardRandom","ExcludeSelf":false,"TargetSection":"OpponentHand",
    "Conditions":{"$type":"TCardConditionalAnd","Conditions":[{"$type":"TCardConditionalSize","Sizes":["Medium"],"IsNot":false}]}}}}}},
 {"Id":"glider","Type":"Item","InternalName":"Glider","StartingTier":"Bronze","Size":"Small","Localization":{"Title":{"Text":"Glider"}},
  "Tiers":{"Bronze":{"Attributes":{"CooldownMax":4000,"DamageAmount":10}}},
  "Abilities":{"0":{"Id":"0","Trigger":{"$type":"TTriggerOnCardFired"},"Priority":"Medium","Action":{"$type":"TActionCardFlyingStart","Target":{"$type":"TTargetCardSelf"}}},
   "1":{"Id":"1","Trigger":{"$type":"TTriggerOnItemUsed","Subject":{"$type":"TTargetCardSection","TargetSection":"SelfHand","ExcludeSelf":false,"Conditions":{"$type":"TCardConditionalAttribute","Attribute":"Flying","ComparisonOperator":"Equal","ComparisonValue":{"$type":"TFixedValue","Value":1.0}}}},"Priority":"Low","Action":{"$type":"TActionPlayerDamage","Target":{"$type":"TTargetPlayerRelative","TargetMode":"Opponent"}}}}},
 {"Id":"fan","Type":"Item","InternalName":"Fan","StartingTier":"Bronze","Size":"Small","Localization":{"Title":{"Text":"Fan"}},
  "Tiers":{"Bronze":{"Attributes":{"CooldownMax":2000,"HasteAmount":2000,"HasteTargets":2}}},
  "Abilities":{"0":{"Id":"0","Trigger":{"$type":"TTriggerOnCardFired"},"Priority":"Medium","Action":{"$type":"TActionCardHaste","Target":{"$type":"TTargetCardRandom","ExcludeSelf":true,"TargetSection":"SelfHand"}}}}},
 {"Id":"embers","Type":"Item","InternalName":"Embers","StartingTier":"Bronze","Size":"Small","Localization":{"Title":{"Text":"Embers"}},
  "Tiers":{"Bronze":{"Attributes":{"PoisonApplyAmount":3},"AbilityIds":["0"]}},
  "Abilities":{"0":{"Id":"0","Trigger":{"$type":"TTriggerOnFightStarted"},"Action":{"$type":"TActionPlayerPoisonApply","Target":{"$type":"TTargetPlayerRelative","TargetMode":"Opponent"}}}}},
 {"Id":"tower","Type":"Item","InternalName":"Tower","StartingTier":"Bronze","Size":"Small","Localization":{"Title":{"Text":"Tower"}},
  "Tiers":{"Bronze":{"Attributes":{"CooldownMax":4000,"SellPrice":10},"AbilityIds":["0"],"AuraIds":["1","2"]}},
  "Auras":{"1":{"Id":"1","ActiveIn":"HandOnly","Action":{"$type":"TAuraActionCardModifyAttribute","AttributeType":"SellPrice","Operation":"Multiply","Value":{"$type":"TFixedValue","Value":2.0},"Target":{"$type":"TTargetCardSelf"}}},
    "2":{"Id":"2","ActiveIn":"HandOnly","Action":{"$type":"TAuraActionCardModifyAttribute","AttributeType":"DamageAmount","Operation":"Add","Value":{"$type":"TReferenceValueCardAttribute","AttributeType":"SellPrice","Target":{"$type":"TTargetCardSelf"},"DefaultValue":0.0},"Target":{"$type":"TTargetCardSelf"}}}},
  "Abilities":{"0":{"Id":"0","Trigger":{"$type":"TTriggerOnCardFired"},"Action":{"$type":"TActionPlayerDamage","Target":{"$type":"TTargetPlayerRelative","TargetMode":"Opponent"}}}}},
 {"Id":"goldtower","Type":"Item","InternalName":"Gold Tower","StartingTier":"Bronze","Size":"Small","Localization":{"Title":{"Text":"Gold Tower"}},
  "Tiers":{"Bronze":{"Attributes":{"CooldownMax":4000,"SellPrice":10},"AbilityIds":["0"],"AuraIds":["1","2"]}},
  "Auras":{"1":{"Id":"1","ActiveIn":"HandAndStash","Action":{"$type":"TAuraActionCardModifyAttribute","AttributeType":"SellPrice","Operation":"Multiply","Value":{"$type":"TFixedValue","Value":2.0},"Target":{"$type":"TTargetCardSelf"}}},
    "2":{"Id":"2","ActiveIn":"HandOnly","Action":{"$type":"TAuraActionCardModifyAttribute","AttributeType":"DamageAmount","Operation":"Add","Value":{"$type":"TReferenceValueCardAttribute","AttributeType":"SellPrice","Target":{"$type":"TTargetCardSelf"},"DefaultValue":0.0},"Target":{"$type":"TTargetCardSelf"}}}},
  "Abilities":{"0":{"Id":"0","Trigger":{"$type":"TTriggerOnCardFired"},"Action":{"$type":"TActionPlayerDamage","Target":{"$type":"TTargetPlayerRelative","TargetMode":"Opponent"}}}}},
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
 {"Id":"reloader","Type":"Item","InternalName":"Reloader","StartingTier":"Bronze","Size":"Small","Localization":{"Title":{"Text":"Reloader"}},
  "Tiers":{"Bronze":{"Attributes":{"CooldownMax":2000,"ReloadAmount":1,"ReloadTargets":1,"Multicast":1}}},
  "Abilities":{"0":{"Trigger":{"$type":"TTriggerOnCardFired"},"Action":{"$type":"TActionCardReload","Target":{"$type":"TTargetCardPositional","Origin":"Self","TargetMode":"LeftCard","IncludeOrigin":false}}}}},
 {"Id":"vials","Type":"Item","InternalName":"Vials","StartingTier":"Bronze","Size":"Small","Localization":{"Title":{"Text":"Vials"}},
  "Tiers":{"Bronze":{"Attributes":{"ChargeAmount":1000}}},
  "Abilities":{"0":{"Trigger":{"$type":"TTriggerOnCardPerformedReload","Subject":{"$type":"TTargetCardSection","TargetSection":"SelfBoard","ExcludeSelf":false}},"Action":{"$type":"TActionCardCharge","Target":{"$type":"TTargetCardTriggerTarget","ExcludeSelf":false}}}}},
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
// 몬스터전: 이긴다고 나와도 체력이 바닥까지 내려가면 이길 확률을 낮춘다(넉넉하면 그대로).
Check("몬스터전 최저 체력 12%면 반반 근처", FightForecast.MonsterOdds(0.95, 0.12) is > 0.5 and < 0.6, $"{FightForecast.MonsterOdds(0.95, 0.12)}");
Check("몬스터전 체력이 넉넉하면 거의 확실", FightForecast.MonsterOdds(0.95, 0.8) > 0.97, $"{FightForecast.MonsterOdds(0.95, 0.8)}");
// 보관함에서도 켜진 "가치 2배"(황금 부여)는 게임이 보낸 가치에 이미 들어 있어 또 곱하지 않는다. 전투 중에만 켜지는 것(HandOnly)은 곱한다.
CardInfo Priced(string id, string name) { var c = Piece(id, name, 0); c.Attributes = new() { ["SellPrice"] = 40 }; return c; }
var goldRun = gameSim.Run(new[] { Priced("goldtower", "Gold Tower") }, Array.Empty<CardInfo>(), 10);
Check("황금 부여 가치를 두 번 곱하지 않음(40 × 2회)", Math.Abs(goldRun.TotalDamage - 80) < 0.5, $"{goldRun.TotalDamage}");
var towerRun = gameSim.Run(new[] { Priced("tower", "Tower") }, Array.Empty<CardInfo>(), 10);
Check("전투 중에만 켜지는 가치 2배는 곱함(80 × 2회)", Math.Abs(towerRun.TotalDamage - 160) < 0.5, $"{towerRun.TotalDamage}");
Check("흡혈 받은 무기도 극대화 오라 받음(10초 2회 × 10 × 2)", Math.Abs(auraRun.TotalDamage - 40) < 0.5, $"{auraRun.TotalDamage}");
// "무기 수 × 7" 피해(필멸의 고리 꼴): 무기 Blade 1장 + 자신(무기 아님) → 회당 7, 10초 2회 → 14 (Blade 자체 피해 10×2 따로).
var countRun = gameSim.Run(new[] { Piece("counter", "Counter", 0), Piece("blade", "Blade", 1) }, Array.Empty<CardInfo>(), 10);
Check("카드 수 비례 피해(무기 1장 × 7 × 2회)", Math.Abs(countRun.DamageByCard.GetValueOrDefault("Counter") - 14) < 0.5, string.Join(",", countRun.DamageByCard));
// "재장전하면 그것을 충전"(약병 발사기 꼴): 재장전한 카드만 충전한다. 전부 충전하던 때 물약 12회를 62회로 봤다(12-31).
var vialRun = gameSim.Run(new[] { Piece("slow", "Slow Gun", 0), Piece("fast", "Fast Gun", 1), Piece("reloader", "Reloader", 2), Piece("vials", "Vials", 3) }, Array.Empty<CardInfo>(), 10);
Check("재장전하지 않은 카드는 충전되지 않음(4초 대기 10초 2회)", vialRun.UsesByCard.GetValueOrDefault("Slow Gun") == 2, string.Join(",", vialRun.UsesByCard));
var vialNear = gameSim.Run(new[] { Piece("slow", "Slow Gun", 0), Piece("reloader", "Reloader", 1), Piece("vials", "Vials", 2) }, Array.Empty<CardInfo>(), 10);
Check("재장전한 카드는 충전됨(2회보다 많음)", vialNear.UsesByCard.GetValueOrDefault("Slow Gun") > 2, string.Join(",", vialNear.UsesByCard));
// "쓸 때마다 이 아이템 대기 +3초"(바다그림자 꼴, Subtract): 2초 → 5초 → 8초, 10초에 2회(2초, 7초).
var growRun = gameSim.Run(new[] { Piece("grow", "Grow", 0) }, Array.Empty<CardInfo>(), 10);
// 쓰면서 늘린 대기는 바로 다음 대기부터 걸린다(12-24 드래곤의 혀 · 바다그림자 기록). 예전엔 한 번 늦게 걸어 3회(2 · 4 · 9초)로 봤다.
Check("Subtract 는 빼기(대기 늘어남, 2 · 7초 2회)", growRun.UsesByCard.GetValueOrDefault("Grow") == 2, string.Join(",", growRun.UsesByCard));
// "이것을 가속하면 피해 +100"(열 창 꼴): 가속은 무기(Blade)에만 → Lance 는 안 커짐(10 × 2회).
var lanceRun = gameSim.Run(new[] { Piece("hasten", "Hasten", 0), Piece("blade", "Blade", 1), Piece("lance", "Lance", 2) }, Array.Empty<CardInfo>(), 10);
Check("다른 카드가 가속받으면 '이것을 가속하면' 안 걸림", Math.Abs(lanceRun.DamageByCard.GetValueOrDefault("Lance") - 20) < 0.5, string.Join(",", lanceRun.DamageByCard));
// "다른 아이템의 서로 다른 종류마다 피해 100"(지게차 꼴): Blade(무기) 2장 → 종류 1 → 회당 100, 10초 2회.
var forkRun = gameSim.Run(new[] { Piece("fork", "Fork", 0), Piece("blade", "Blade", 1), Piece("blade", "Blade", 2) }, Array.Empty<CardInfo>(), 10);
Check("서로 다른 종류 수 × 100", Math.Abs(forkRun.DamageByCard.GetValueOrDefault("Fork") - 200) < 0.5, string.Join(",", forkRun.DamageByCard));
// 최대 체력을 얻는 건 "회복할 때"가 아니다(잃어버린 검 꼴): 10초에 두 번 회복하면 최대 체력도 두 번만 얻는다(12-26 13:53 실제 14번, 예전 계산 39번).
var lostGain = gameSim.Run(new[] { Piece("lost", "Lost", 0) }, Array.Empty<CardInfo>(), 10).Totals.GetValueOrDefault("회복");
Check("최대 체력 증가는 회복 발동을 다시 부르지 않는다", lostGain >= 200 && lostGain <= 220.5, $"{lostGain}");
// "적 중형 아이템을 소형 2개로"(쇠톱 꼴): 상대 시뮬에서 중형만 꺼지고 소형은 그대로다(12-26 Surly Mechanic: 10판 모두 95%로 봤지만 2패).
var sawRun = gameSim.Run(new[] { Piece("saw", "Saw", 0) }, Array.Empty<CardInfo>(), 10);
double Sawed(string size, bool saw) => gameSim.Run(new[] { new CardInfo { TemplateId = "turret", Name = "Turret", InternalName = "Turret", Type = "Item", Tier = "Bronze", Size = size } },
    Array.Empty<CardInfo>(), 10, incoming: saw ? sawRun.ControlEvents : null).TotalDamage;
Check("상대의 변신(쇠톱)은 내 중형 아이템만 끈다", Sawed("Medium", true) < Sawed("Medium", false) && Sawed("Small", true) == Sawed("Small", false) && Sawed("Small", false) > 0,
    $"중형 {Sawed("Medium", false)} → {Sawed("Medium", true)}, 소형 {Sawed("Small", false)} → {Sawed("Small", true)}");
// 시작할 때 건 독 3은 0초부터 깎는다(기록 0프레임에 300 → 297): 4.5초 동안 0 · 1 · 2 · 3 · 4초 다섯 번.
var emberDamage = gameSim.Run(new[] { Piece("embers", "Embers", 0) }, Array.Empty<CardInfo>(), 4.5).TotalDamage;
Check("독은 전투가 시작하자마자 첫 피해를 준다", Math.Abs(emberDamage - 15) < 0.01, $"{emberDamage}");
// "비행 중인 아이템을 쓰면"은 쓰면서 날기 시작한 것도 친다(12-26 프로펠러 모자 10전: 실제 가속 108 · 계산 59).
var gliderDamage = gameSim.Run(new[] { Piece("glider", "Glider", 0) }, Array.Empty<CardInfo>(), 5).TotalDamage;
Check("쓰면서 날기 시작한 아이템도 비행 중에 쓴 것으로 친다", Math.Abs(gliderDamage - 10) < 0.5, $"{gliderDamage}");
// 무작위 여럿은 돌아가며 모두에게 간다(12-26 비치 볼이 늘 같은 세 개만 가속). 바람개비가 넷 중 둘을 2초마다 가속: 가속이 없으면 4초마다 5번.
var fanned = gameSim.Run(new[] { Piece("fan", "Fan", 0), Piece("glider", "G1", 1), Piece("glider", "G2", 2), Piece("glider", "G3", 3), Piece("glider", "G4", 4) }, Array.Empty<CardInfo>(), 20.5);
Check("무작위 여러 대상은 빠지는 아이템 없이 돌아간다", new[] { "G1", "G2", "G3", "G4" }.All(n => fanned.CastsByCard.GetValueOrDefault(n) > 5), string.Join(" ", fanned.CastsByCard.Select(x => $"{x.Key}:{x.Value}")));
// 무작위 가속은 자리와 상관없이 고르게(12-28: 늘 왼쪽부터 골라 오른쪽 끝 멧돼지가 실제 81번 · 계산 68번). 셋이면 돌아가며 고를 때 맨 왼쪽만 한 번 더 받았다.
var uneven = Enumerable.Range(4, 20).Where(s => gameSim.Run(new[] { Piece("fan", "Fan", 0), Piece("glider", "G1", 1), Piece("glider", "G2", 2), Piece("glider", "G3", 3) }, Array.Empty<CardInfo>(), s + 0.3) is var run
    && new[] { "G1", "G2", "G3" }.Select(n => run.CastsByCard.GetValueOrDefault(n)).Distinct().Count() != 1).ToList();
Check("무작위 가속은 자리와 상관없이 고르게 나눈다", uneven.Count == 0, "다른 길이(초): " + string.Join(" ", uneven));
// "전투 중 가치 2배 · 가치만큼 피해"(마천루 꼴): 4 · 8초 두 번, 한 번에 20(12-26 Property Baron: 실제 한 방 1,739 · 계산 425).
var towerDamage = gameSim.Run(new[] { Piece("tower", "Tower", 0) }, Array.Empty<CardInfo>(), 10).TotalDamage;
Check("전투 중 가치를 곱하는 오라가 가치만큼 피해에 들어간다", Math.Abs(towerDamage - 40) < 0.5, $"{towerDamage}");
// 승률은 필요한 만큼만(30 → 60 → 120초) 돌려도 끝까지 돌린 것과 같다(12-26 "뒷날 계산이 너무 느린데").
double Odds(int mine, int theirs, bool full)
{
    FightForecast.FullHorizon = full;
    try
    {
        var me = new GameSnapshot { Day = 9, State = "PVPCombat", Board = new List<CardInfo> { Piece("tower", "Tower", 0) }, Attributes = new Dictionary<string, int> { ["HealthMax"] = mine, ["Health"] = mine } };
        var foe = new OpponentInfo { Name = "foe", Board = new List<CardInfo> { Piece("tower", "Tower", 0) }, Attributes = new Dictionary<string, int> { ["HealthMax"] = theirs } };
        return FightForecast.Predict(gameSim, me, foe, calibrate: false, winOnly: true, oddsOnly: true)!.WinChance;
    }
    finally
    {
        FightForecast.FullHorizon = false;
    }
}
var oddsCases = new[] { (100, 60), (60, 100), (100, 100), (400, 900), (3000, 2500), (40, 5000) };
Check("승률 계산을 짧게 끊어도 답이 같다", oddsCases.All(c => Math.Abs(Odds(c.Item1, c.Item2, true) - Odds(c.Item1, c.Item2, false)) < 1e-9),
    string.Join(" ", oddsCases.Select(c => $"{Odds(c.Item1, c.Item2, true):0.00}/{Odds(c.Item1, c.Item2, false):0.00}")));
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
// "대기 1초마다 10, 쓸 때마다 대기 +2초"(용의 혀 꼴): 2초 20 · 6초 40 · 12초 60.
// 늘어난 대기는 바로 다음 대기부터(실제 기록 12-24 12:10: 40프레임에 쓰고 대기 4000 → 120프레임에 다음 사용). 예전 기대값은 2 · 4 · 8초였다.
var swellRun = gameSim.Run(new[] { Piece("swell", "Swell", 0) }, Array.Empty<CardInfo>(), 13);
// "장난감은 제 가치만큼 피해 +, 쓸 때마다 가치 +10"(스트리밍 장비): 쓰는 카드의 가치가 피해로 붙어 두 번째가 첫 번째보다 10 크다.
var streamRun = gameSim.Run(new[] { Piece("stream", "Stream", 0), Piece("tenth", "Tenth", 1) }, Array.Empty<CardInfo>(), 9);
Check("받는 카드 자신의 가치만큼 피해 +", Math.Abs(streamRun.TotalDamage - 2 * streamRun.DamageAt(5) - 10) < 0.5, $"{streamRun.DamageAt(5)} {streamRun.TotalDamage}");
// 날씨 기계 "모든 아이템 감속": 걸린 아이템마다 한 번(제 것 1 + 상대 보드 어림).
var allSlowRun = gameSim.Run(new[] { Piece("allslow", "AllSlow", 0) }, Array.Empty<CardInfo>(), 4.9);
Check("양쪽 모두 감속하면 걸린 아이템마다 반응", allSlowRun.TotalDamage > 30, $"{allSlowRun.TotalDamage}");
// 페퍼 스프레이 "아이템 하나 감속": 카드 수치(10)가 아니라 행동에 적힌 수(1)만큼만 반응한다.
double SlowHits(string id, string name) => gameSim.Run(new[] { Piece(id, name, 0) }, Array.Empty<CardInfo>(), 4.9).TotalDamage;
Check("감속 대상 수는 행동에 적힌 수가 먼저", Math.Abs(SlowHits("oneslow", "OneSlow") - 10) < 0.5 && SlowHits("tenslow", "TenSlow") > 30, $"{SlowHits("oneslow", "OneSlow")} {SlowHits("tenslow", "TenSlow")}");
// 가시 발톱 + 벌레 물림(자신에게 독 2): "내가 중독이면"만 켜진다(다중 2). 회복이 독을 지우면 도로 다중 1.
var bitten = gameSim.Run(new[] { Piece("claws", "Claws", 0), Piece("selfbite", "SelfBite", 1) }, Array.Empty<CardInfo>(), 4.9).TotalDamage;
var mended = gameSim.Run(new[] { Piece("claws", "Claws", 0), Piece("selfbite", "SelfBite", 1), Piece("mender", "Mender", 2) }, Array.Empty<CardInfo>(), 4.9).TotalDamage;
Check("자해 독은 상대 중독이 아니다", Math.Abs(bitten - 20) < 0.5, $"{bitten}");
Check("회복이 자해 독을 지우면 '내가 중독이면'도 꺼진다", Math.Abs(mended - 10) < 0.5, $"{mended}");
// 흑요석 "피해 2배"는 전투 중 늘어난 피해에도 곱해진다: 20 + 40. "피해를 두 배로"(배율 뺀 값만큼 더하기)는 네 배가 아니라 두 배: 20 + 40.
var obsidRun = gameSim.Run(new[] { Piece("obsid", "Obsid", 0) }, Array.Empty<CardInfo>(), 9);
Check("2배 오라는 전투 중 늘어난 피해에도", Math.Abs(obsidRun.TotalDamage - 60) < 0.5, $"{obsidRun.TotalDamage}");
var racerRun = gameSim.Run(new[] { Piece("racer", "Racer", 0) }, Array.Empty<CardInfo>(), 9);
Check("2배 오라가 있어도 '피해 두 배로'는 두 배", Math.Abs(racerRun.TotalDamage - 60) < 0.5, $"{racerRun.TotalDamage}");
Check("늘어난 대기는 바로 다음 대기부터(11초까지 두 번)", Math.Abs(swellRun.DamageAt(11) - 60) < 0.5, $"{swellRun.DamageAt(11)}");
Check("늘어난 대기만큼 효과도 커짐(20 + 40 + 60)", Math.Abs(swellRun.TotalDamage - 120) < 0.5, $"{swellRun.TotalDamage}");
// 파괴(붐붐 봇 · 트랙터 빔 꼴): 부서지는 카드의 "파괴될 때" 효과가 들어가고, "이 아이템이 파괴하면"은 자기가 부순 하나에만 걸린다.
var bombRun = gameSim.Run(new[] { Piece("bomb", "Bomb", 0) }, Array.Empty<CardInfo>(), 5);
Check("파괴될 때 피해 30이 한 번", Math.Abs(bombRun.TotalDamage - 30) < 0.5, $"{bombRun.TotalDamage}");
var beamRun = gameSim.Run(new[] { Piece("beam", "Beam", 0), Piece("axe", "Axe", 1), Piece("axe", "Axe", 2), Piece("axe", "Axe", 3) }, Array.Empty<CardInfo>(), 3);
Check("한 번 쓰면 오른쪽 하나만 부순다", Math.Abs(beamRun.TotalDamage - 10) < 0.5, $"{beamRun.TotalDamage}");
var otherRun = gameSim.Run(new[] { Piece("bomb", "Bomb", 0), Piece("beam", "Beam", 1) }, Array.Empty<CardInfo>(), 5);
Check("남이 부순 것에는 안 걸린다", Math.Abs(otherRun.TotalDamage - 30) < 0.5, $"{otherRun.TotalDamage}");
// 템포 카드가 있으면 1초에 1씩 저절로 찬다: 2초마다 쓰는 "템포 4: 피해 10"은 4 · 8초에만 나간다.
CardInfo SkillOf(string id, string name) => new() { TemplateId = id, Name = name, InternalName = name, Type = "Skill", Tier = "Bronze" };
var startChill = gameSim.Run(new[] { Piece("blade", "Blade", 0), Piece("lance", "Lance", 1) }, new[] { SkillOf("gust", "Gust"), SkillOf("chill", "Chill") }, 10);
Check("처음 가속할 때 빙결: 전투 시작 때 가속해도 한 번 걸린다", startChill.ControlEvents.Count(c => c.Freeze) == 1, startChill.ControlEvents.Count.ToString());
var useChill = gameSim.Run(new[] { Piece("dash", "Dash", 0), Piece("blade", "Blade", 1), Piece("lance", "Lance", 2) }, new[] { SkillOf("chill", "Chill") }, 10);
Check("처음 가속할 때 빙결: 한 번에 둘을 가속해도 한 번만", useChill.ControlEvents.Count(c => c.Freeze) == 1, useChill.ControlEvents.Count.ToString());
var volleyRun = gameSim.Run(new[] { Piece("volley", "Volley", 0) }, Array.Empty<CardInfo>(), 10);
var volleys = volleyRun.CastsByCard.GetValueOrDefault("Volley");
Check("다중 시전: 앞 줄이 남았으면 이어 서서 겹쳐 쏘지 않는다", volleys is > 20 and <= 50, volleys.ToString());
// "적이 아이템을 쓰는 첫 2번, 이것을 사용"(클라메라 꼴): 2번 + 7초에 한 번.
var foeUses = new double[] { 1, 2, 3, 4, 5 };
int Uses(string id, string name, double seconds, IReadOnlyList<double>? enemy = null) =>
    gameSim.Run(new[] { Piece(id, name, 0) }, Array.Empty<CardInfo>(), seconds, enemyUses: enemy).CastsByCard.GetValueOrDefault(name);
Check("적이 쓸 때 이것을 사용: 처음 2번만", Uses("clam", "Clam", 8, foeUses) == 3, Uses("clam", "Clam", 8, foeUses).ToString());
Check("적이 쓸 때 이것을 사용: 탄약이 떨어지면 못 쓴다", Uses("snare", "Snare", 8, foeUses) == 1, Uses("snare", "Snare", 8, foeUses).ToString());
// "비행 중인 아이템마다 다중 +1"(스카이라이너 꼴): 4초에 날아올라 8초에는 두 번.
Check("비행 중인 아이템마다 다중 +1 은 전투 중에 따라 바뀐다", Uses("liner", "Liner", 9) == 3, Uses("liner", "Liner", 9).ToString());
// "보호막이 있는 동안 대기 −2초"(풍선 봇 꼴): 4초에 첫 보호막, 그 뒤 2초마다.
Check("보호막이 있는 동안 대기 감소", Uses("balloon", "Balloon", 9) == 3, Uses("balloon", "Balloon", 9).ToString());
Check("다중 횟수의 소수는 버린다(1.9 → 1)", Uses("tenth", "Tenth", 5) == 1, Uses("tenth", "Tenth", 5).ToString());
bool Wrong(string json) { using var d = System.Text.Json.JsonDocument.Parse(json); return RecommendationEngine.WrongOpponent(d.RootElement); }
Check("과거 상대: 대인전에 몬스터 보드가 붙은 기록만 뺀다", Wrong("""{"kind":"pvp","opponent":{"hero":"Common"}}""") &&
    !Wrong("""{"kind":"npc","opponent":{"hero":"Common"}}""") && !Wrong("""{"kind":"pvp","opponent":{"hero":"Mak"}}""") && !Wrong("""{"kind":"pvp","opponent":null}"""));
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
var razorRun = gameSim.Run(new[] { Piece("gong", "Gong", 0), Piece("razor", "Razor", 1) }, Array.Empty<CardInfo>(), 9);
Check("템포를 쓸 때 걸리는 효과", razorRun.Totals.GetValueOrDefault("피해") > 29, string.Join(",", razorRun.Totals));
// 무작위 갈래 평균에도 초별 화상 · 독 · 회복이 남는다(네온사인 보드에서 0 이 되던 것).
var mixed = BattleResult.Average(new[]
{
    new BattleResult { StatusBySecond = new (double, double, double, double, double)[] { default, (2, 4, 6, 8, 10) } },
    new BattleResult { StatusBySecond = new (double, double, double, double, double)[] { default, (4, 0, 2, 0, 0) } },
});
Check("무작위 갈래의 평균: 초별 화상 · 독 · 회복", mixed.StatusDuring(1) == (3, 2, 4, 4, 5), $"{mixed.StatusDuring(1)}");
// "상대가 무기를 쓰면 독 2"(야생 퀼백 · 반격 꼴): 상대가 쓴 것이 무기일 때만. 다섯 번 중 무기 두 번 → 독 4.
var quillRun = gameSim.Run(new[] { Piece("quill", "Quill", 0) }, Array.Empty<CardInfo>(), 8, enemyUses: foeUses,
    enemyUseTags: new IReadOnlyCollection<string>[] { new[] { "Weapon" }, new[] { "Food" }, new[] { "Tool" }, new[] { "Weapon", "Tool" }, new[] { "Food" } });
Check("상대가 무기를 쓸 때만 걸리는 효과", Math.Abs(quillRun.Totals.GetValueOrDefault("독") - 4) < 0.01, string.Join(",", quillRun.Totals));
// 독도 치명타가 터진다: 치명 50% 면 평균 1.5배.
double PoisonPerCast(int crit)
{
    var venom = Piece("venom", "Venom", 0);
    venom.Attributes["CritChance"] = crit;
    gameSim.Calibrate(new[] { venom }, Array.Empty<CardInfo>());
    var run = gameSim.Run(new[] { venom }, Array.Empty<CardInfo>(), 10);
    return run.Totals.GetValueOrDefault("독") / run.CastsByCard.GetValueOrDefault("Venom");
}
Check("치명 없는 독", Math.Abs(PoisonPerCast(0) - 10) < 0.01, $"{PoisonPerCast(0)}");
Check("치명 50% 독은 1.5배", Math.Abs(PoisonPerCast(50) - 15) < 0.01, $"{PoisonPerCast(50)}");
// "2.5초 동안 치명 +100%"(힘의 물약 꼴)를 1초에 쓰면 3초의 독만 두 배, 6 · 9초는 그대로: 20 + 10 + 10.
var brewCards = new[] { Piece("brew", "Brew", 0), Piece("venom", "Venom", 1) };
var brewRun = gameSim.Run(brewCards, Array.Empty<CardInfo>(), 10);
Check("몇 초 동안의 효과는 그 시간만", Math.Abs(brewRun.Totals.GetValueOrDefault("독") - 40) < 0.01, string.Join(",", brewRun.Totals));
// 게임이 보낸 재생 15 에는 반지 몫 10 이 이미 들어 있다: 끼고 있으면 초당 15, 빼면 5(전에는 25 · 15).
double RegenPerSecond(bool worn, bool calibrate)
{
    var ring = Piece("regenring", "Regen Ring", 0);
    ring.Attributes["RegenApplyAmount"] = 10;
    var me = new Dictionary<string, int> { ["HealthRegen"] = 15 };
    if (calibrate)
        gameSim.Calibrate(new[] { ring }, Array.Empty<CardInfo>(), me);
    var board = new List<CardInfo> { Piece("blade", "Blade", 1) };
    if (worn)
        board.Insert(0, ring);
    return gameSim.Run(board, Array.Empty<CardInfo>(), 10, player: me).Totals.GetValueOrDefault("재생 회복") / 10;
}
Check("낀 반지의 재생을 두 번 더하지 않는다", Math.Abs(RegenPerSecond(true, true) - 15) < 1.6, $"{RegenPerSecond(true, true)}");
Check("반지를 빼면 그 몫의 재생이 빠진다", Math.Abs(RegenPerSecond(false, true) - 5) < 0.6, $"{RegenPerSecond(false, true)}");
Check("새로 낄 반지의 재생은 더한다", Math.Abs(RegenPerSecond(true, false) - 25) < 2.6, $"{RegenPerSecond(true, false)}");
// 단조 스킬: 음 위의 무기(재사용이 10% 짧아져 있음)를 쓸 때마다 템포 +3. 음 위가 아니면(감소 0) 없다.
double NoteTempo(int cut)
{
    var blade = Piece("blade", "Blade", 0);
    blade.Attributes["PercentCooldownReduction"] = cut;
    var run = gameSim.Run(new[] { blade }, new[] { SkillOf("aminor", "A Minor") }, 10);
    return run.Totals.GetValueOrDefault("템포") - 3 * run.CastsByCard.GetValueOrDefault("Blade");
}
Check("음 위의 무기를 쓰면 템포", Math.Abs(NoteTempo(10)) < 0.01, $"{NoteTempo(10)}");
Check("음 위가 아니면 템포 없음", NoteTempo(0) < -1, $"{NoteTempo(0)}");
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
{
    // 접전 확률: 비기면 반반쯤, 조금 앞서거나 뒤지면 가파르게 갈리고, 여유가 클수록 늘 오른다.
    double ByKill(double mine, double theirs) => new FightForecast { MyKill = mine, TheirKill = theirs, Monster = null!, Mine = null!, Theirs = null!, Theirs30 = null! }.WinChance;
    // 몬스터전: 체력이 넉넉하면 95% → 99% 가까이, 죽을 뻔하면 95% 아래로. 플레이어전과 진다고 나온 몬스터전은 그대로.
    double Beast(double mine, double theirs, double life, bool monster = true) => new FightForecast { MyKill = mine, TheirKill = theirs, AgainstMonster = monster, MyLife = new[] { 1, life, life }, Monster = null!, Mine = null!, Theirs = null!, Theirs30 = null! }.WinChance;
    Check("몬스터전 확률은 남는 체력도 본다", Beast(10, 40, 0.9) > 0.98 && Beast(10, 40, 0.05) < 0.95 && Beast(10, 40, 0.05, monster: false) == Beast(10, 40, 0.9, monster: false) && Beast(20, 10, 0.05) == Beast(20, 10, 0.9),
        $"넉넉 {Beast(10, 40, 0.9):0.000} · 아슬 {Beast(10, 40, 0.05):0.000}");
    var ladder = new[] { ByKill(30, 10), ByKill(12, 10), ByKill(10.8, 10), ByKill(10, 10), ByKill(10, 10.8), ByKill(10, 12), ByKill(10, 30) };
    Check("접전 확률은 0 근처에서 가파르고 늘 오른다", ladder.Zip(ladder.Skip(1)).All(x => x.First < x.Second) && ladder[2] < 0.3 && ladder[3] is > 0.4 and < 0.55 && ladder[4] > 0.65, string.Join(" ", ladder.Select(x => x.ToString("0.00"))));
}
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
        // 계산하는 동안에도 화면 · 다른 계산이 읽는 원래 목록은 그대로여야 한다(산 것을 잠깐 넣고 빼다가 동시에 읽던 쪽이 끊겼다, 12-24).
        var original = full.ToArray();
        // 간단한 추천이 먼저 오고, 뒤 계산이 그 점수를 고치지 않으며, 같은 화면을 다시 계산해도 점수가 같다.
        List<(string?, double)> shownFirst = new();
        List<OptionAdvice> quickOptions = new();
        AdvisorResult Again() => new RecommendationEngine(ssim).Analyze(snap, new BuildCatalogService().Get("Mak")!, preview: q =>
        {
            quickOptions = q.Options.ToList();
            shownFirst = q.Options.Select(o => (o.Card.Name, o.Score)).ToList();
        });
        string Scores(AdvisorResult r) => string.Join(",", r.Options.Select(o => $"{o.Card.Name}={o.Score}"));
        var firstScores = Scores(Again());
        Check("간단한 추천: 먼저 오고 뒤에 안 바뀐다", shownFirst.Count > 0 && shownFirst.SequenceEqual(quickOptions.Select(o => (o.Card.Name, o.Score))));
        var againScores = Scores(Again());
        Check("같은 화면을 다시 계산해도 점수가 같다", firstScores == againScores, $"{firstScores} / {againScores}");
        var analysis = Task.Run(() => new RecommendationEngine(ssim).Analyze(snap, new BuildCatalogService().Get("Mak")!).Options[0]);
        var touched = false;
        while (!analysis.IsCompleted)
            touched |= snap.Stash.Count != 0 || Enumerable.Range(0, original.Length).Any(i => !ReferenceEquals(full[i], original[i]));
        Check("계산 중에 스냅샷의 보드 · 보관함 목록을 건드리지 않는다", !touched);
        var got = analysis.Result;
        Check($"꽉 찬 보드({x}칸)에서 합치기도 값을 친다", x >= 9 && got.PowerGain > 5 && !got.Reasons.Any(r => r.Contains("안 넣음")), $"{got.PowerGain} {string.Join(" | ", got.Reasons)}");
    }
    // "적이 중독인 동안" 극대화는 상대가 실제로 중독된 구간에서만: 독 카드만 있으면 내내 켜 두던 때 진 싸움을 이긴다고 했다(12-25 Eridann).
    {
        var fang = new[] { Of("Basilisk Fang", "Item", "Gold"), Of("Venomander", "Item", "Bronze") };
        double Fang(params (double, double)[] spans) => ssim.Run(fang, Array.Empty<CardInfo>(), 20, enemyPoisoned: spans).DamageByCard["Basilisk Fang"];
        var (never, late, always) = (Fang(), Fang((10, 999)), Fang((0, 999)));
        Check("바실리스크 송곳니는 상대가 중독된 동안만 극대화", never < late && late < always, $"{never:0} {late:0} {always:0}");
        var run = ssim.Run(fang, Array.Empty<CardInfo>(), 20);
        Check("독을 건 순간과 양을 알려 준다", run.ReactsToEnemyPoison && run.PoisonChanges.Count > 0 && run.PoisonChanges.All(c => c.Enemy > 0 && c.Self == 0));
    }
    // 쓰면 붙이는 전투 중 인챈트(실험실 "다른 아이템 인챈트"): 종류마다 돌려 평균한다. 예전엔 통째로 빠져 스프레이 캔 · 미러볼 블래스터를 든 상대를 약하게 봤다.
    {
        var alone = ssim.Run(new[] { Of("Basilisk Fang", "Item", "Silver") }, Array.Empty<CardInfo>(), 25).Totals;
        var lab = ssim.Run(new[] { Of("Laboratory", "Item", "Gold"), Of("Basilisk Fang", "Item", "Silver") }, Array.Empty<CardInfo>(), 25).Totals;
        var kinds = new[] { "화상", "독", "보호막", "회복", "감속", "빙결", "가속", "재생" }.Where(k => alone.GetValueOrDefault(k) == 0 && lab.GetValueOrDefault(k) > 0).ToList();
        Check("전투 중 붙는 무작위 인챈트는 여러 종류를 평균한다", kinds.Count >= 3, string.Join(" ", lab.Select(x => $"{x.Key}:{x.Value:0}")));
    }
    // 53판 4일차: 안 쓰는 부패의 우상(2골드)을 "퀘스트가 남았다"고 지켜, 2골드 모자란 룬 쌍궁(12.8점)을 두고 나왔다.
    {
        double Keep(int quest)
        {
            CardInfo At(string name, string tier, int socket) { var c = Of(name, "Item", tier); c.Id = name; c.Socket = socket; return c; }
            var idol = Of("Idol of Decay", "Item", "Bronze"); idol.Id = "idol"; idol.Attributes["Quest_1"] = quest;
            var s = new GameSnapshot { InRun = true, Hero = "Mak", Day = 4, State = "Encounter", Board = { At("Basilisk Fang", "Gold", 0), At("Runic Potion", "Gold", 1) }, Stash = { idol }, UnlockedSockets = new() { 0, 1 } };
            return new RecommendationEngine(ssim).Analyze(s, new BuildCatalogService().Get("Mak")!).Owned.First(o => o.Card.Id == "idol").KeepWorth;
        }
        var (fresh, grown) = (Keep(0), Keep(8));
        Check("퀘스트 첫 단계도 못 깬 보관함 아이템은 모자란 골드를 채우려 팔 수 있다", !double.IsInfinity(fresh) && fresh > 0, $"{fresh:0.00}");
        Check("한 단계를 깬 퀘스트 아이템은 그래도 지킨다", double.IsInfinity(grown), $"{grown:0.00}");
    }
    // 팔 때만 효과가 있는 음식은 바로 판다(껌볼 · 초콜릿 바 …). 맞는 아이템이 없으면 둔다.
    {
        CardInfo Food(string name, string tier) { var c = Of(name, "Item", tier); c.Id = name; return c; }
        var fang = Of("Basilisk Fang", "Item", "Gold"); fang.Id = "fang"; fang.Socket = 0;
        var s = new GameSnapshot { InRun = true, Day = 5, State = "Choice", Board = { fang }, Stash = { Food("Green Gumball", "Gold"), Food("Blue Gumball", "Gold"), Food("Yellow Gumball", "Gold"), Food("Laboratory", "Gold") } };
        s.Attributes["HealthMax"] = 1000;
        var foodEngine = new RecommendationEngine(ssim);
        var sold = foodEngine.SellBuffPlans(s, n => n).Select(p => p.SellerId).ToList();
        Check("팔 때만 효과가 있는 음식은 바로 판다(맞는 아이템이 없으면 둔다)", foodEngine.HasSellBuff(s) && sold.Contains("Green Gumball") && sold.Contains("Blue Gumball")
            && !sold.Contains("Yellow Gumball") && !sold.Contains("Laboratory"), string.Join(",", sold));
        Check("보관함이 꽉 차면 껌볼을 사지 않는다", RecommendationEngine.GumballShare("Get a Gumball (9)", s) == 1 && RecommendationEngine.GumballShare("Get 5 Gumballs (10)", new GameSnapshot { Stash = Enumerable.Range(0, 7).Select(_ => Food("Green Gumball", "Gold")).ToList() }) == 0.6
            && RecommendationEngine.GumballShare("Get a Gumball (5)", new GameSnapshot { Stash = Enumerable.Range(0, 10).Select(_ => Food("Green Gumball", "Gold")).ToList() }) == 0);
    }
    var potion = new[] { Of("Potion Potion", "Item", "Silver") };
    var drawn = Enumerable.Range(0, 11).SelectMany(v => Enumerable.Range(0, 2).Select(t => BattleSimulator.OneShotIndex(v, 2, t, 22))).ToList();
    Check("물약 물약은 순서 11개로 물약 22개를 한 번씩 본다(예전엔 늘 같은 8개)", drawn.Distinct().Count() == 22, string.Join(",", drawn));
    // 격노가 끝나 대기가 4 → 8초로 돌아오면 남은 대기도 그만큼 는다(12-26 10:14 실제: 37초에 도끼 10회, 고치기 전 계산 14).
    var axeBoard = new[] { Of("Security Blanket", "Item", "Silver"), Of("Rope", "Item", "Bronze"), Of("Battle Axe", "Item", "Silver") };
    var axes = ssim.Run(axeBoard, new[] { Of("Karnok's Rage", "Skill", "Diamond") }, 60, player: new Dictionary<string, int> { ["HealthMax"] = 1000, ["RageMax"] = 30, ["EnragedDurationMax"] = 5000 }).CastsByCard.GetValueOrDefault("Battle Axe");
    Check("격노가 끝나면 줄었던 대기도 돌아온다", axes is > 0 and <= 10, $"도끼 {axes}회");
    // "격노 중 충전 두 배"(곱하기 오라): 격노하는 쪽이 부싯깃통을 더 자주 쓴다.
    var tinder = new[] { Of("Tinderbox", "Item", "Silver"), Of("Rope", "Item", "Bronze"), Of("Security Blanket", "Item", "Silver") };
    int Sparks(int rageMax) => ssim.Run(tinder, new[] { Of("Karnok's Rage", "Skill", "Diamond") }, 120, player: new Dictionary<string, int> { ["HealthMax"] = 1000, ["RageMax"] = rageMax, ["EnragedDurationMax"] = 5000 }).CastsByCard.GetValueOrDefault("Tinderbox");
    Check("격노 중에는 부싯깃통 충전이 두 배", Sparks(4) > Sparks(100000), $"격노 {Sparks(4)} · 격노 없음 {Sparks(100000)}");
    // "보호막만큼 피해"는 상대가 깎고 남은 보호막으로 때린다(12-26 12:04 지구의 영혼: 실제 4,023 을 두 배 넘게 봤다).
    double ShieldHit(double perSecond) => ssim.Run(new[] { Of("Spiky Shield", "Item", "Silver") }, Array.Empty<CardInfo>(), 30, player: new Dictionary<string, int> { ["HealthMax"] = 1000 },
        shieldDamage: Enumerable.Range(0, 61).Select(s => s * perSecond).ToList()).Totals.GetValueOrDefault("피해");
    Check("보호막만큼 피해는 상대가 깎은 만큼 준다", ShieldHit(0) > ShieldHit(1000) && ShieldHit(1000) > 0, $"안 맞음 {ShieldHit(0):0} · 계속 맞음 {ShieldHit(1000):0}");
    {
        // 게임 데이터에서 옮긴 세 카드(검사용 카드 자료에는 없는 새 카드).
        var newTmp = Path.GetTempFileName();
        File.WriteAllText(newTmp, """
{"1":[
{"Id":"3358ca56-8efc-4ace-89de-bea24a684a4e","Type":"Item","InternalName":"Death Metal Drum Kit","StartingTier":"Gold","Size":"Large","Localization":{"Title":{"Text":"Death Metal Drum Kit"}},"Tags":["Weapon","Instrument"],"HiddenTags":["Burn","Damage","DamageReference","TempoReference"],"Abilities":{"0":{"Id":"0","Trigger":{"$type":"TTriggerOnCardFired"},"ActiveIn":"HandOnly","Action":{"$type":"TActionPlayerDamage","Target":{"$type":"TTargetPlayerRelative","TargetMode":"Opponent"}},"Priority":"Medium","InternalName":"Death Metal Drum Kit 1","VFXConfig":{"VFXOverrideKey":"Assets/TheBazaar/Projectiles/MusicDamage/Projectile_MusicDamage_PV.prefab","VFXShouldPlay":true}},"1":{"Id":"1","Trigger":{"$type":"TTriggerOnCardFired"},"ActiveIn":"HandOnly","Action":{"$type":"TActionPlayerBurnApply","Target":{"$type":"TTargetPlayerRelative","TargetMode":"Opponent"}},"Priority":"Medium","InternalName":"Death Metal Drum Kit Burn","VFXConfig":{"VFXOverrideKey":"Assets/TheBazaar/Projectiles/FlamethrowerMusic/Projectile_FlamethrowerMusic_PV.prefab"}},"2":{"Id":"2","Trigger":{"$type":"TTriggerOnCardFired"},"ActiveIn":"HandOnly","Action":{"$type":"TActionCardForceUse","Target":{"$type":"TTargetCardSelf"},"Cost":{"$type":"TActionCostPlayerAttribute","PlayerAttributeType":"Tempo","Value":{"$type":"TReferenceValueCardAttribute","AttributeType":"TempoCost","Target":{"$type":"TTargetCardSelf"}}}},"Priority":"Low","InternalName":"Blunderbuss 2","VFXConfig":{"VFXShouldPlay":true}}},"Auras":{"3":{"Id":"3","ActiveIn":"HandAndStash","Action":{"$type":"TAuraActionCardModifyAttribute","AttributeType":"BurnApplyAmount","Operation":"Add","Value":{"$type":"TReferenceValueCardAttribute","AttributeType":"DamageAmount","Target":{"$type":"TTargetCardSelf"},"Modifier":{"ModifyMode":"Multiply","Value":{"$type":"TFixedValue","Value":0.1},"ShouldRound":true}},"Target":{"$type":"TTargetCardSelf"}},"InternalName":"Death Metal Drum Kit Burn Value","VFXConfig":{"VFXShouldPlay":true}}},"Tiers":{"Gold":{"Attributes":{"CooldownMax":6000,"Multicast":1,"DamageAmount":100,"TempoCost":4},"AbilityIds":["0","1","2"],"AuraIds":["3"]},"Diamond":{"Attributes":{"DamageAmount":150},"AbilityIds":["0","1","2"],"AuraIds":["3"]}}},
{"Id":"3d7961f0-62fa-4b20-94a0-9034ccda129c","Type":"Item","InternalName":"Silver Stake","StartingTier":"Bronze","Size":"Small","Localization":{"Title":{"Text":"Silver Stake"}},"Tags":["Weapon","Relic"],"HiddenTags":["Damage","DamageReference"],"Abilities":{"0":{"Id":"0","Trigger":{"$type":"TTriggerOnCardFired"},"ActiveIn":"HandOnly","Action":{"$type":"TActionPlayerDamage","Target":{"$type":"TTargetPlayerRelative","TargetMode":"Opponent"}},"Priority":"Medium","InternalName":"Silver Stake","VFXConfig":{"VFXOverrideKey":"Assets/TheBazaar/Projectiles/Pierce/Projectile_Pierce_PV.prefab","VFXShouldPlay":true}},"1":{"Id":"1","Trigger":{"$type":"TTriggerOnFightStarted","CombatType":"PVE"},"ActiveIn":"HandOnly","Action":{"$type":"TActionCardModifyAttribute","Value":{"$type":"TFixedValue","Value":1.0},"AttributeType":"Custom_1","Operation":"Add","Duration":{"$type":"TDeterminantDuration","DurationType":"UntilEndOfCombat"},"Target":{"$type":"TTargetCardSelf"}},"Priority":"Immediate","InternalName":"Counter Increment","VFXConfig":{"VFXShouldPlay":true}},"2":{"Id":"2","Trigger":{"$type":"TTriggerOnFightEnded","CombatType":"PVE","CombatOutcome":"Win"},"ActiveIn":"HandOnly","Action":{"$type":"TActionCardModifyAttribute","Value":{"$type":"TReferenceValueCardAttribute","AttributeType":"Custom_2","Target":{"$type":"TTargetCardSelf"},"Modifier":{"ModifyMode":"Multiply","Value":{"$type":"TFixedValue","Value":1.0},"ShouldRound":true}},"AttributeType":"DamageAmount","Operation":"Add","Target":{"$type":"TTargetCardSelf"}},"Prerequisites":[{"$type":"TPrerequisitePlayer","Subject":{"$type":"TTargetPlayerRelative","TargetMode":"Opponent"}}],"Priority":"Low","InternalName":"Langxian 2","VFXConfig":{"VFXShouldPlay":true}}},"Auras":{"3":{"Id":"3","ActiveIn":"HandOnly","Action":{"$type":"TAuraActionCardModifyAttribute","AttributeType":"DamageAmount","Operation":"Multiply","Value":{"$type":"TReferenceValueCardAttribute","AttributeType":"Custom_0","Target":{"$type":"TTargetCardSelf"}},"Target":{"$type":"TTargetCardSelf"}},"Prerequisites":[{"$type":"TPrerequisiteCardCount","Subject":{"$type":"TTargetCardSelf","Conditions":{"$type":"TCardConditionalAttribute","Attribute":"Custom_1","ComparisonOperator":"Equal","ComparisonValue":{"$type":"TFixedValue","Value":1.0}}},"Comparison":"Equal","Amount":1}],"InternalName":"Silver Stake 2","VFXConfig":{"VFXShouldPlay":true}}},"Tiers":{"Bronze":{"Attributes":{"CooldownMax":4000,"Multicast":1,"DamageAmount":10,"Custom_0":3,"Custom_2":10},"AbilityIds":["0","1","2"],"AuraIds":["3"]},"Silver":{"Attributes":{"Custom_2":20},"AbilityIds":["0","1","2"],"AuraIds":["3"]},"Gold":{"Attributes":{"Custom_2":30},"AbilityIds":["0","1","2"],"AuraIds":["3"]},"Diamond":{"Attributes":{"Custom_2":40},"AbilityIds":["0","1","2"],"AuraIds":["3"]}}},
{"Id":"5d8ccff4-3244-4b52-a90c-43a159680680","Type":"Item","InternalName":"Laurel's Bouncy Ball","StartingTier":"Gold","Size":"Small","Localization":{"Title":{"Text":"Laurel's Bouncy Ball"}},"Tags":["Toy"],"HiddenTags":["Haste","HasteReference"],"Abilities":{"0":{"Id":"0","Trigger":{"$type":"TTriggerOnCardFired"},"ActiveIn":"HandOnly","Action":{"$type":"TActionCardHaste","Target":{"$type":"TTargetCardRandom","ExcludeSelf":true,"TargetSection":"SelfHand","Conditions":{"$type":"TCardConditionalAttribute","Attribute":"CooldownMax","ComparisonOperator":"GreaterThan","ComparisonValue":{"$type":"TFixedValue"}}}},"Priority":"Medium","InternalName":"Laurel's Bouncy Ball","VFXConfig":{"VFXShouldPlay":true}},"1":{"Id":"1","Trigger":{"$type":"TTriggerOnCardPerformedHaste","Subject":{"$type":"TTargetCardSelf"},"Target":{"$type":"TTargetCardPositional","Origin":"Self","TargetMode":"Neighbor"}},"ActiveIn":"HandOnly","Action":{"$type":"TActionCardCharge","Target":{"$type":"TTargetCardSelf"}},"Priority":"Immediate","InternalName":"","VFXConfig":{"VFXShouldPlay":true}}},"Auras":{},"Tiers":{"Gold":{"Attributes":{"CooldownMax":3000,"Multicast":1,"HasteAmount":1000,"HasteTargets":2,"ChargeAmount":1000,"ChargeTargets":1},"AbilityIds":["0","1"]},"Diamond":{"Attributes":{"HasteAmount":2000},"AbilityIds":["0","1"]}}},
{"Id":"axe","Type":"Item","InternalName":"Axe","StartingTier":"Bronze","Size":"Small","Localization":{"Title":{"Text":"Axe"}},"Tags":[],"HiddenTags":[],"Abilities":{"0":{"Id":"0","Trigger":{"$type":"TTriggerOnCardFired"},"ActiveIn":"HandOnly","Action":{"$type":"TActionPlayerDamage","Target":{"$type":"TTargetPlayerRelative","TargetMode":"Opponent"}},"Priority":"Medium"}},"Auras":{},"Tiers":{"Bronze":{"Attributes":{"CooldownMax":4000,"Multicast":1,"DamageAmount":10},"AbilityIds":["0"]}}},
{"Id":"721fa7ca-3451-4bbd-ac17-ffcff4a31ac6","Type":"Skill","InternalName":"Healthy Jolt","StartingTier":"Silver","Size":"Medium","Localization":{"Title":{"Text":"Healthy Jolt"}},"Tags":[],"HiddenTags":[],"Abilities":{"0":{"Id":"0","Trigger":{"$type":"TTriggerOnCardPerformedOverHeal","Subject":{"$type":"TTargetCardSection","TargetSection":"SelfBoard"}},"ActiveIn":"HandOnly","Action":{"$type":"TActionCardHaste","Target":{"$type":"TTargetCardRandom","TargetSection":"SelfHand","Conditions":{"$type":"TCardConditionalAttribute","Attribute":"CooldownMax","ComparisonOperator":"GreaterThan","ComparisonValue":{"$type":"TFixedValue"}}}},"Prerequisites":[{"$type":"TPrerequisiteCardCount","Subject":{"$type":"TTargetCardSelf","Conditions":{"$type":"TCardConditionalAttribute","Attribute":"Custom_0","ComparisonOperator":"Equal","ComparisonValue":{"$type":"TFixedValue"}}},"Comparison":"Equal","Amount":1}],"Priority":"Medium","InternalName":"Healthy Jolt 1","VFXConfig":{"VFXShouldPlay":true}},"1":{"Id":"1","Trigger":{"$type":"TTriggerOnCardPerformedOverHeal","Subject":{"$type":"TTargetCardSection","TargetSection":"SelfBoard"}},"ActiveIn":"HandOnly","Action":{"$type":"TActionCardModifyAttribute","Value":{"$type":"TFixedValue","Value":1.0},"AttributeType":"Custom_0","Operation":"Add","Duration":{"$type":"TDeterminantDuration","DurationType":"UntilEndOfCombat"},"Target":{"$type":"TTargetCardSelf"}},"Priority":"Immediate","InternalName":"Counter Increment","VFXConfig":{"VFXShouldPlay":true}}},"Auras":{},"Tiers":{"Silver":{"Attributes":{"HasteTargets":10,"HasteAmount":1000},"AbilityIds":["0","1"]},"Gold":{"Attributes":{"HasteTargets":10,"HasteAmount":2000},"AbilityIds":["0","1"]},"Diamond":{"Attributes":{"HasteAmount":3000},"AbilityIds":["0","1"]}}},
{"Id":"salve","Type":"Item","InternalName":"Salve","StartingTier":"Bronze","Size":"Small","Localization":{"Title":{"Text":"Salve"}},"Tags":[],"HiddenTags":[],"Abilities":{"0":{"Id":"0","Trigger":{"$type":"TTriggerOnCardFired"},"ActiveIn":"HandOnly","Action":{"$type":"TActionPlayerHeal","Target":{"$type":"TTargetPlayerRelative","TargetMode":"Self"}},"Priority":"Medium"}},"Auras":{},"Tiers":{"Bronze":{"Attributes":{"CooldownMax":4000,"Multicast":1,"HealAmount":10},"AbilityIds":["0"]}}},
{"Id":"0f96e2e4-2bd8-4fcf-aaaf-e4e0ee5cb627","Type":"Item","InternalName":"Boosted Saucer","StartingTier":"Silver","Size":"Large","Localization":{"Title":{"Text":"Boosted Saucer"}},"Tags":[],"HiddenTags":[],"Abilities":{"0":{"Id":"0","Trigger":{"$type":"TTriggerOnCardFired"},"ActiveIn":"HandOnly","Action":{"$type":"TActionPlayerDamage","Target":{"$type":"TTargetPlayerRelative","TargetMode":"Opponent"}},"Priority":"Medium","InternalName":"Boosted Saucer 1"},"1":{"Id":"1","Trigger":{"$type":"TTriggerOnCardFired"},"ActiveIn":"HandOnly","Action":{"$type":"TActionCardRepair","TargetCount":{"$type":"TFixedValue","Value":1.0},"Target":{"$type":"TTargetCardRandom","ExcludeSelf":true,"TargetSection":"SelfHand","Conditions":{"$type":"TCardConditionalAnd","Conditions":[{"$type":"TCardConditionalId","Id":"03f90f0b-088f-453d-bbf7-ebb5e777afe2","IsNot":true},{"$type":"TCardConditionalId","Id":"6f65b541-ec4e-4475-8ca1-fa8546aa2477","IsNot":true}]}}},"Priority":"Lowest","InternalName":"Boosted Saucer 2"},"2":{"Id":"2","Trigger":{"$type":"TTriggerOnCardRepaired","Subject":{"$type":"TTargetCardSection","TargetSection":"SelfHand"},"Source":{"$type":"TTargetCardSection","TargetSection":"SelfBoard"}},"ActiveIn":"HandOnly","Action":{"$type":"TActionCardModifyAttribute","Value":{"$type":"TReferenceValueCardAttribute","AttributeType":"Custom_0","Target":{"$type":"TTargetCardSelf"}},"AttributeType":"DamageAmount","Operation":"Add","Duration":{"$type":"TDeterminantDuration","DurationType":"UntilEndOfCombat"},"Target":{"$type":"TTargetCardSelf"}},"Priority":"Low","InternalName":"Boosted Saucer 2"},"3":{"Id":"3","Trigger":{"$type":"TTriggerOnCardPerformedDestruction","Subject":{"$type":"TTargetCardSection","TargetSection":"SelfBoard"}},"ActiveIn":"HandOnly","Action":{"$type":"TActionCardCharge","Target":{"$type":"TTargetCardSelf"}},"Priority":"Low","InternalName":"Boosted Saucer 2"}},"Auras":{},"Tiers":{"Silver":{"Attributes":{"CooldownMax":9000,"Multicast":1,"DamageAmount":200,"ChargeAmount":3000,"ChargeTargets":1,"Custom_0":150},"AbilityIds":["0","1","2","3"]},"Gold":{"Attributes":{"Custom_0":300},"AbilityIds":["0","1","2","3"]},"Diamond":{"Attributes":{"Custom_0":450},"AbilityIds":["0","1","2","3"]}}},
{"Id":"6f65b541-ec4e-4475-8ca1-fa8546aa2477","Type":"Item","InternalName":"Box of Fireworks","StartingTier":"Silver","Size":"Medium","Localization":{"Title":{"Text":"Box of Fireworks"}},"Tags":[],"HiddenTags":[],"Abilities":{"0":{"Id":"0","Trigger":{"$type":"TTriggerOnCardFired"},"ActiveIn":"HandOnly","Action":{"$type":"TActionCardDisable","Target":{"$type":"TTargetCardSelf"}},"Priority":"Low","InternalName":"Box of Fireworks 1"},"1":{"Id":"1","Trigger":{"$type":"TTriggerOnBeforeCardDestroyed","Subject":{"$type":"TTargetCardSelf"}},"ActiveIn":"HandOnly","Action":{"$type":"TActionPlayerBurnApply","Target":{"$type":"TTargetPlayerRelative","TargetMode":"Opponent"}},"Priority":"Medium","InternalName":"Box of Fireworks 2"},"2":{"Id":"2","Trigger":{"$type":"TTriggerOnBeforeCardDestroyed","Subject":{"$type":"TTargetCardSelf"}},"ActiveIn":"HandOnly","Action":{"$type":"TActionCardTransformDestroyed","SpawnContext":{"$type":"TSpawnContextQuery","Groups":[{"$type":"TSpawnGroup","Filters":[{"$type":"TSpawnFilterIdList","Ids":["aadb8722-9ff1-46cc-95e1-893f7180e191"]}],"SelectionMethod":"Random"}],"SelectionMethod":"Sequential","Limit":{"$type":"TFixedValue","Value":2.0},"Behaviors":[{"$type":"TSpawnBehaviorAllowDuplicates","AllowDuplicates":true},{"$type":"TSpawnBehaviorIgnoreHero","IgnoreHero":true},{"$type":"TSpawnBehaviorInheritEnchantment"},{"$type":"TSpawnBehaviorInheritTier","Inherits":true}]},"Duration":{"$type":"TDeterminantDuration","DurationType":"UntilEndOfCombat"},"Target":{"$type":"TTargetCardSelf"}},"Prerequisites":[{"$type":"TPrerequisiteCardCount","Subject":{"$type":"TTargetCardSelf","Conditions":{"$type":"TCardConditionalAttribute","Attribute":"Tiny","ComparisonOperator":"Equal","ComparisonValue":{"$type":"TFixedValue"}}},"Comparison":"Equal","Amount":1}],"Priority":"Highest","InternalName":"Box of Fireworks 3"},"3":{"Id":"3","Trigger":{"$type":"TTriggerOnBeforeCardDestroyed","Subject":{"$type":"TTargetCardSelf"}},"ActiveIn":"HandOnly","Action":{"$type":"TActionCardTransformDestroyed","SpawnContext":{"$type":"TSpawnContextQuery","Groups":[{"$type":"TSpawnGroup","Filters":[{"$type":"TSpawnFilterIdList","Ids":["aadb8722-9ff1-46cc-95e1-893f7180e191"]}],"SelectionMethod":"Random"}],"SelectionMethod":"Sequential","Limit":{"$type":"TFixedValue","Value":1.0},"Behaviors":[{"$type":"TSpawnBehaviorAllowDuplicates","AllowDuplicates":true},{"$type":"TSpawnBehaviorIgnoreHero","IgnoreHero":true},{"$type":"TSpawnBehaviorInheritEnchantment"},{"$type":"TSpawnBehaviorInheritTier","Inherits":true}]},"Duration":{"$type":"TDeterminantDuration","DurationType":"UntilEndOfCombat"},"Target":{"$type":"TTargetCardSelf"}},"Prerequisites":[{"$type":"TPrerequisiteCardCount","Subject":{"$type":"TTargetCardSelf","Conditions":{"$type":"TCardConditionalAttribute","Attribute":"Tiny","ComparisonOperator":"GreaterThan","ComparisonValue":{"$type":"TFixedValue"}}},"Comparison":"Equal","Amount":1}],"Priority":"Highest","InternalName":"Box of Fireworks 3 (Tiny)"}},"Auras":{"4":{"Id":"4","ActiveIn":"HandOnly","Action":{"$type":"TAuraActionCardModifyAttribute","AttributeType":"Custom_0","Operation":"Subtract","Value":{"$type":"TFixedValue","Value":1.0},"Target":{"$type":"TTargetCardSelf"}},"Prerequisites":[{"$type":"TPrerequisiteCardCount","Subject":{"$type":"TTargetCardSelf","Conditions":{"$type":"TCardConditionalAttribute","Attribute":"Tiny","ComparisonOperator":"Equal","ComparisonValue":{"$type":"TFixedValue","Value":1.0}}},"Comparison":"Equal","Amount":1}],"InternalName":"Box of Fireworks (Tiny)"},"9":{"Id":"9","ActiveIn":"HandOnly","Action":{"$type":"TAuraActionCardModifyAttribute","AttributeType":"Custom_1","Operation":"Add","Value":{"$type":"TReferenceValueCardAttribute","AttributeType":"Custom_0","Target":{"$type":"TTargetCardSelf"}},"Target":{"$type":"TTargetCardSelf"}},"InternalName":"Tooltip Handling"}},"Tiers":{"Silver":{"Attributes":{"CooldownMax":2000,"Multicast":1,"BurnApplyAmount":12,"Custom_0":2},"AbilityIds":["0","1","2","3"],"AuraIds":["4"]},"Gold":{"Attributes":{"BurnApplyAmount":24},"AbilityIds":["0","1","2","3"],"AuraIds":["4"]},"Diamond":{"Attributes":{"BurnApplyAmount":36},"AbilityIds":["0","1","2","3"],"AuraIds":["4"]}}},
{"Id":"aadb8722-9ff1-46cc-95e1-893f7180e191","Type":"Item","InternalName":"Firecrackers","StartingTier":"Bronze","Size":"Small","Localization":{"Title":{"Text":"Firecrackers"}},"Tags":[],"HiddenTags":[],"Abilities":{"0":{"Id":"0","Trigger":{"$type":"TTriggerOnBeforeCardDestroyed","Subject":{"$type":"TTargetCardSelf"}},"ActiveIn":"HandOnly","Action":{"$type":"TActionPlayerDamage","Target":{"$type":"TTargetPlayerRelative","TargetMode":"Opponent"}},"Priority":"Immediate","InternalName":"Firecrackers 1"},"1":{"Id":"1","Trigger":{"$type":"TTriggerOnCardFired"},"ActiveIn":"HandOnly","Action":{"$type":"TActionCardDisable","Target":{"$type":"TTargetCardSelf"}},"Priority":"Low","InternalName":"Self Destroy"},"2":{"Id":"2","Trigger":{"$type":"TTriggerOnCardFired"},"ActiveIn":"HandOnly","Action":{"$type":"TActionCardModifyAttribute","Value":{"$type":"TFixedValue","Value":1.0},"AttributeType":"Custom_8","Operation":"Add","Duration":{"$type":"TDeterminantDuration","DurationType":"UntilEndOfCombat"},"Target":{"$type":"TTargetCardSelf"}},"Priority":"Medium","InternalName":"Dummy Ability to ensure item is used"}},"Auras":{},"Tiers":{"Bronze":{"Attributes":{"CooldownMax":4000,"DamageAmount":25,"DisableTargets":1},"AbilityIds":["0","1","2"]},"Silver":{"Attributes":{"DamageAmount":50},"AbilityIds":["0","1","2"]},"Gold":{"Attributes":{"DamageAmount":100},"AbilityIds":["0","1","2"]},"Diamond":{"Attributes":{"DamageAmount":200},"AbilityIds":["0","1","2"]}}},
{"Id":"clove","Type":"Item","InternalName":"Clove","StartingTier":"Bronze","Size":"Small","Localization":{"Title":{"Text":"Clove"}},"Tags":[],"HiddenTags":[],"Abilities":{"0":{"Id":"0","Trigger":{"$type":"TTriggerOnCardFired"},"ActiveIn":"HandOnly","Action":{"$type":"TActionPlayerDamage","Target":{"$type":"TTargetPlayerRelative","TargetMode":"Opponent"}},"Priority":"Medium"},"1":{"Id":"1","Trigger":{"$type":"TTriggerOnCardAttributeChanged","Subject":{"$type":"TTargetCardSection","TargetSection":"SelfHand","ExcludeSelf":true,"Conditions":{"$type":"TCardConditionalTag","Tags":["Food"],"Operator":"Any"}},"AttributeChanged":"CritChance","ChangeType":"Gain"},"ActiveIn":"HandOnly","Action":{"$type":"TActionCardCharge","Target":{"$type":"TTargetCardSelf"}},"Priority":"Low"}},"Auras":{},"Tiers":{"Bronze":{"Attributes":{"CooldownMax":6000,"Multicast":1,"DamageAmount":1,"ChargeAmount":1000,"ChargeTargets":1},"AbilityIds":["0","1"]}}},
{"Id":"sauce","Type":"Item","InternalName":"Sauce","StartingTier":"Bronze","Size":"Small","Localization":{"Title":{"Text":"Sauce"}},"Tags":[],"HiddenTags":[],"Abilities":{"0":{"Id":"0","Trigger":{"$type":"TTriggerOnCardFired"},"ActiveIn":"HandOnly","Action":{"$type":"TActionCardModifyAttribute","Value":{"$type":"TFixedValue","Value":5.0},"AttributeType":"CritChance","Operation":"Add","Duration":{"$type":"TDeterminantDuration","DurationType":"UntilEndOfCombat"},"Target":{"$type":"TTargetCardSection","TargetSection":"SelfHand","ExcludeSelf":true,"Conditions":{"$type":"TCardConditionalTag","Tags":["Food"],"Operator":"Any"}}},"Priority":"High"}},"Auras":{},"Tiers":{"Bronze":{"Attributes":{"CooldownMax":3000,"Multicast":1},"AbilityIds":["0"]}}},
{"Id":"bun","Type":"Item","InternalName":"Bun","StartingTier":"Bronze","Size":"Small","Localization":{"Title":{"Text":"Bun"}},"Tags":["Food"],"HiddenTags":[],"Abilities":{"0":{"Id":"0","Trigger":{"$type":"TTriggerOnCardFired"},"ActiveIn":"HandOnly","Action":{"$type":"TActionPlayerDamage","Target":{"$type":"TTargetPlayerRelative","TargetMode":"Opponent"}},"Priority":"Medium"}},"Auras":{},"Tiers":{"Bronze":{"Attributes":{"CooldownMax":5000,"Multicast":1,"DamageAmount":10},"AbilityIds":["0"]}}},
{"Id":"nail","Type":"Item","InternalName":"Nail","StartingTier":"Bronze","Size":"Small","Localization":{"Title":{"Text":"Nail"}},"Tags":["Tool"],"HiddenTags":[],"Abilities":{"0":{"Id":"0","Trigger":{"$type":"TTriggerOnCardFired"},"ActiveIn":"HandOnly","Action":{"$type":"TActionPlayerDamage","Target":{"$type":"TTargetPlayerRelative","TargetMode":"Opponent"}},"Priority":"Medium"}},"Auras":{},"Tiers":{"Bronze":{"Attributes":{"CooldownMax":5000,"Multicast":1,"DamageAmount":10},"AbilityIds":["0"]}}},
{"Id":"3af3c836-7224-47bc-bc27-dade6f9d210c","Type":"Item","InternalName":"Shuriken","StartingTier":"Bronze","Size":"Small","Localization":{"Title":{"Text":"Shuriken"}},"Tags":["Weapon"],"HiddenTags":[],"Abilities":{"0":{"Id":"0","Trigger":{"$type":"TTriggerOnCardFired"},"ActiveIn":"HandAndStash","Action":{"$type":"TActionCardModifyAttribute","Value":{"$type":"TReferenceValueCardAttribute","AttributeType":"AmmoMax","Target":{"$type":"TTargetCardSelf"}},"AttributeType":"Ammo","Operation":"Subtract","Target":{"$type":"TTargetCardSelf"}},"Priority":"Immediate","InternalName":"Shuriken 2"},"1":{"Id":"1","Trigger":{"$type":"TTriggerOnCardFired"},"ActiveIn":"HandOnly","Action":{"$type":"TActionPlayerDamage","Target":{"$type":"TTargetPlayerRelative","TargetMode":"Opponent"}},"Priority":"Medium","InternalName":"Shuriken 1"}},"Auras":{"2":{"Id":"2","ActiveIn":"HandAndStash","Action":{"$type":"TAuraActionCardModifyAttribute","AttributeType":"Multicast","Operation":"Add","Value":{"$type":"TReferenceValueCardAttribute","AttributeType":"Ammo","Target":{"$type":"TTargetCardSelf"},"Modifier":{"ModifyMode":"Subtract","Value":{"$type":"TFixedValue","Value":1.0},"ShouldRound":true}},"Target":{"$type":"TTargetCardSelf"}},"InternalName":"Shuriken 3"}},"Tiers":{"Bronze":{"Attributes":{"CooldownMax":8000,"Multicast":1,"AmmoMax":3,"DamageAmount":15},"AbilityIds":["0","1"],"AuraIds":["2"]},"Silver":{"Attributes":{"AmmoMax":4,"DamageAmount":30},"AbilityIds":["0","1"],"AuraIds":["2"]},"Gold":{"Attributes":{"AmmoMax":5,"DamageAmount":45},"AbilityIds":["0","1"],"AuraIds":["2"]},"Diamond":{"Attributes":{"AmmoMax":6,"DamageAmount":60},"AbilityIds":["0","1"],"AuraIds":["2"]}}},
{"Id":"04fdd7b3-71a6-498b-908b-6b62d73c9c61","Type":"Item","InternalName":"Isolation Chamber","StartingTier":"Gold","Size":"Small","Localization":{"Title":{"Text":"Isolation Chamber"}},"Tags":[],"HiddenTags":[],"Abilities":{"0":{"Id":"0","Trigger":{"$type":"TTriggerOnCardFired"},"ActiveIn":"HandOnly","Action":{"$type":"TActionCardDisable","Target":{"$type":"TTargetCardSelf"}},"Priority":"Low","InternalName":"Self Destroy"},"1":{"Id":"1","Trigger":{"$type":"TTriggerOnBeforeCardDestroyed","Subject":{"$type":"TTargetCardSelf"}},"ActiveIn":"HandOnly","Action":{"$type":"TActionCardModifyAttribute","Value":{"$type":"TReferenceValueCardAttribute","AttributeType":"Custom_0","Target":{"$type":"TTargetCardSelf"},"Modifier":{"ModifyMode":"Multiply","Value":{"$type":"TFixedValue","Value":1.0},"ShouldRound":true}},"AttributeType":"Multicast","Operation":"Add","Duration":{"$type":"TDeterminantDuration","DurationType":"UntilEndOfCombat"},"Target":{"$type":"TTargetCardPositional","Origin":"Self","TargetMode":"LeftCard","Conditions":{"$type":"TCardConditionalAnd","Conditions":[{"$type":"TCardConditionalSize","Sizes":["Small"]},{"$type":"TCardConditionalAttribute","Attribute":"CooldownMax","ComparisonOperator":"GreaterThan","ComparisonValue":{"$type":"TFixedValue"}}]}}},"Priority":"Immediate","InternalName":"Isolation Chamber Left Multicast"},"2":{"Id":"2","Trigger":{"$type":"TTriggerOnCardFired"},"ActiveIn":"HandOnly","Action":{"$type":"TActionCardModifyAttribute","Value":{"$type":"TFixedValue","Value":1.0},"AttributeType":"Custom_8","Operation":"Add","Duration":{"$type":"TDeterminantDuration","DurationType":"UntilEndOfCombat"},"Target":{"$type":"TTargetCardSelf"}},"Priority":"Medium","InternalName":"Dummy Ability to ensure item is used"}},"Auras":{"3":{"Id":"3","ActiveIn":"HandOnly","Action":{"$type":"TAuraActionCardModifyAttribute","AttributeType":"CooldownDisabled","Operation":"Add","Value":{"$type":"TFixedValue","Value":1.0},"Target":{"$type":"TTargetCardPositional","Origin":"Self","TargetMode":"LeftCard","Conditions":{"$type":"TCardConditionalSize","Sizes":["Small"]}}},"InternalName":"Isolation Chamber Left No Charge"}},"Tiers":{"Gold":{"Attributes":{"CooldownMax":5000,"Multicast":1,"Custom_0":1},"AbilityIds":["0","1","2"],"AuraIds":["3"]},"Diamond":{"Attributes":{"CooldownMax":4000},"AbilityIds":["0","1","2"],"AuraIds":["3"]}}},
{"Id":"08adc2fd-986c-4e8f-914e-fda9703ace3d","Type":"Skill","InternalName":"Assault Focus","StartingTier":"Silver","Size":"Medium","Localization":{"Title":{"Text":"Assault Focus"}},"Tags":[],"HiddenTags":["Slow"],"Abilities":{"0":{"Id":"0","Trigger":{"$type":"TTriggerOnItemUsed","Subject":{"$type":"TTargetCardTriggerSource","ExcludeSelf":false,"Conditions":{"$type":"TCardConditionalTag","Tags":["Weapon"],"Operator":"None"}}},"ActiveIn":"HandOnly","Action":{"$type":"TActionCardSlow","Value":null,"TargetCount":null,"Target":{"$type":"TTargetCardTriggerSource","ExcludeSelf":false,"Conditions":{"$type":"TCardConditionalAttribute","Attribute":"CooldownMax","ComparisonOperator":"GreaterThan","ComparisonValue":{"$type":"TFixedValue","Value":0.0}}},"Cost":null},"Prerequisites":null,"Priority":"Medium","InternalName":"Assault Focus","InternalDescription":"When any non-Weapon item is used, Slow it for [--/1/2/3] second(s)","MigrationData":"","VFXConfig":{"VFXOverrideKey":null,"VFXShouldPlay":true,"VFXIsTakeover":false},"TranslationKey":"6984b48c70b3f5deaabdf6fe2269d5ab","WorksIn":"Anywhere"}},"Auras":{},"Tiers":{"Silver":{"Attributes":{"SlowAmount":1000,"SlowTargets":1},"AbilityIds":["0"],"AuraIds":[],"TooltipIds":[0]},"Gold":{"Attributes":{"SlowAmount":2000},"AbilityIds":["0"],"AuraIds":[],"TooltipIds":[0]},"Diamond":{"Attributes":{"SlowAmount":3000},"AbilityIds":["0"],"AuraIds":[],"TooltipIds":[0]}}},
{"Id":"64727f7e-adfd-4f25-aa4e-1f127b9d5b70","Type":"Skill","InternalName":"All Talk","StartingTier":"Silver","Size":"Medium","Localization":{"Title":{"Text":"All Talk"}},"Tags":["Weapon"],"HiddenTags":["DamageReference","HealthReference"],"Abilities":{},"Auras":{"0":{"Id":"0","ActiveIn":"HandOnly","Action":{"$type":"TAuraActionCardModifyAttribute","AttributeType":"DamageAmount","Operation":"Add","Value":{"$type":"TReferenceValueCardAttribute","AttributeType":"Custom_0","Target":{"$type":"TTargetCardSelf","Conditions":null},"DefaultValue":0.0,"Modifier":null},"Target":{"$type":"TTargetCardSection","TargetSection":"SelfHand","ExcludeSelf":false,"Conditions":null}},"Prerequisites":[{"$type":"TPrerequisitePlayer","Subject":{"$type":"TTargetPlayerRelative","TargetMode":"Self","Conditions":{"$type":"TPlayerConditionalAttribute","Attribute":"Health","ComparisonOperator":"GreaterThanOrEqual","ComparisonValue":{"$type":"TReferenceValuePlayerAttribute","AttributeType":"HealthMax","Target":{"$type":"TTargetPlayerRelative","TargetMode":"Self","Conditions":null},"DefaultValue":0.0,"Modifier":{"ModifyMode":"Multiply","Value":{"$type":"TFixedValue","Value":0.5},"ShouldRound":true}}}}}],"InternalName":"All Talk","InternalDescription":"While you have more than half Health, your items have +{aura.0}","MigrationData":"","VFXConfig":{"VFXOverrideKey":null,"VFXShouldPlay":true,"VFXIsTakeover":false},"TranslationKey":"30cab73c74bc19413b12bd02fd03ed35","WorksIn":"Anywhere"}},"Tiers":{"Silver":{"Attributes":{"Custom_0":30},"AbilityIds":[],"AuraIds":["0"],"TooltipIds":[0]},"Gold":{"Attributes":{"Custom_0":60},"AbilityIds":[],"AuraIds":["0"],"TooltipIds":[0]},"Diamond":{"Attributes":{"Custom_0":90},"AbilityIds":[],"AuraIds":["0"],"TooltipIds":[0]}}},
{"Id":"eda078df-abe9-47d5-91e1-5fdb31190a5a","Type":"Item","InternalName":"Executioner's Cleaver","StartingTier":"Silver","Size":"Large","Localization":{"Title":{"Text":"Executioner's Cleaver"}},"Tags":["Weapon"],"HiddenTags":["Damage","Crit","RageReference","CritReference","DamageReference","HealthReference"],"Abilities":{"0":{"Id":"0","Trigger":{"$type":"TTriggerOnCardFired"},"ActiveIn":"HandOnly","Action":{"$type":"TActionPlayerDamage","ReferenceValue":null,"Target":{"$type":"TTargetPlayerRelative","TargetMode":"Opponent","Conditions":null},"Cost":null},"Prerequisites":null,"Priority":"Medium","InternalName":"Executioner's Cleaver","InternalDescription":"Deal {ability.0} Damage","MigrationData":"","VFXConfig":{"VFXOverrideKey":"Assets/TheBazaar/Projectiles/Karnok_Slashes/Projectile_ExecutionerCleaver_PV.prefab","VFXShouldPlay":true,"VFXIsTakeover":false},"TranslationKey":"1f1cda7a9139b1191ef6c8cfee3db4bd","WorksIn":"Anywhere"},"1":{"Id":"1","Trigger":{"$type":"TTriggerOnPlayerAttributeChanged","Subject":{"$type":"TTargetPlayerRelative","TargetMode":"Self","Conditions":null},"AttributeType":"Rage","ChangeType":"Gain","Source":null},"ActiveIn":"HandOnly","Action":{"$type":"TActionCardModifyAttribute","Value":{"$type":"TReferenceValueAttributeChange","DefaultValue":0.0,"Modifier":{"ModifyMode":"Multiply","Value":{"$type":"TFixedValue","Value":1.0},"ShouldRound":true}},"AttributeType":"CritChance","Operation":"Add","Duration":{"$type":"TDeterminantDuration","DurationType":"UntilEndOfCombat"},"TargetCount":null,"Target":{"$type":"TTargetCardSection","TargetSection":"SelfHand","ExcludeSelf":false,"Conditions":{"$type":"TCardConditionalCanCrit","IsNot":false}},"Cost":null},"Prerequisites":null,"Priority":"Immediate","InternalName":"","InternalDescription":"","MigrationData":"","VFXConfig":{"VFXOverrideKey":null,"VFXShouldPlay":true,"VFXIsTakeover":false},"TranslationKey":"d149d6ad387a086f529598c243a01248","WorksIn":"CombatOnly"}},"Auras":{"2":{"Id":"2","ActiveIn":"HandAndStash","Action":{"$type":"TAuraActionCardModifyAttribute","AttributeType":"DamageAmount","Operation":"Multiply","Value":{"$type":"TFixedValue","Value":2.0},"Target":{"$type":"TTargetCardSelf","Conditions":null}},"Prerequisites":[{"$type":"TPrerequisitePlayer","Subject":{"$type":"TTargetPlayerRelative","TargetMode":"Opponent","Conditions":{"$type":"TPlayerConditionalAttribute","Attribute":"Health","ComparisonOperator":"LessThan","ComparisonValue":{"$type":"TReferenceValuePlayerAttribute","AttributeType":"HealthMax","Target":{"$type":"TTargetPlayerRelative","TargetMode":"Opponent","Conditions":null},"DefaultValue":0.0,"Modifier":{"ModifyMode":"Multiply","Value":{"$type":"TFixedValue","Value":0.5},"ShouldRound":true}}}}}],"InternalName":"Executioner 2","InternalDescription":"This has {aura.1}% Damage while enemy below half","MigrationData":"","VFXConfig":{"VFXOverrideKey":null,"VFXShouldPlay":true,"VFXIsTakeover":false},"TranslationKey":"300721d125d0a418658c169947235577","WorksIn":"Anywhere"}},"Tiers":{"Silver":{"Attributes":{"CooldownMax":6000,"Multicast":1,"DamageAmount":100},"AbilityIds":["0","1"],"AuraIds":["2"],"TooltipIds":[0,1,2]},"Gold":{"Attributes":{"DamageAmount":200,"CooldownMax":5000},"AbilityIds":["0","1"],"AuraIds":["2"],"TooltipIds":[0,1,2]},"Diamond":{"Attributes":{"DamageAmount":300,"CooldownMax":4000},"AbilityIds":["0","1"],"AuraIds":["2"],"TooltipIds":[0,1,2]}}},
{"Id":"fc2f0122-129b-41e8-942e-a6a10a1c5962","Type":"Item","InternalName":"Weakpoint Detector","StartingTier":"Bronze","Size":"Medium","Localization":{"Title":{"Text":"Weakpoint Detector"}},"Tags":["Tool"],"HiddenTags":["DamageReference","SlowReference"],"Abilities":{"0":{"Id":"0","Trigger":{"$type":"TTriggerOnCardFired"},"ActiveIn":"HandOnly","Action":{"$type":"TActionCardModifyAttribute","Value":{"$type":"TReferenceValueCardAttribute","AttributeType":"Custom_0","Target":{"$type":"TTargetCardSelf","Conditions":null},"DefaultValue":0.0,"Modifier":null},"AttributeType":"DamageAmount","Operation":"Add","Duration":{"$type":"TDeterminantDuration","DurationType":"UntilEndOfCombat"},"TargetCount":null,"Target":{"$type":"TTargetCardSection","TargetSection":"SelfHand","ExcludeSelf":false,"Conditions":{"$type":"TCardConditionalTag","Tags":["Weapon"],"Operator":"Any"}},"Cost":null},"Prerequisites":null,"Priority":"High","InternalName":"Weakpoint Detector 1","InternalDescription":"Your items gain {ability.0}","MigrationData":"","VFXConfig":{"VFXOverrideKey":null,"VFXShouldPlay":true,"VFXIsTakeover":false},"TranslationKey":"333cbf596ec10b8e4864fd6720c34a5f","WorksIn":"Anywhere"},"1":{"Id":"1","Trigger":{"$type":"TTriggerOnCardPerformedSlow","Subject":{"$type":"TTargetCardSection","TargetSection":"SelfBoard","ExcludeSelf":false,"Conditions":null},"Target":null},"ActiveIn":"HandOnly","Action":{"$type":"TActionCardCharge","Value":null,"TargetCount":null,"Target":{"$type":"TTargetCardSelf","Conditions":null},"Cost":null},"Prerequisites":null,"Priority":"Low","InternalName":"Weakpoint Detector 2","InternalDescription":"When you Slow, Charge this {ability.1} second(s)","MigrationData":"","VFXConfig":{"VFXOverrideKey":null,"VFXShouldPlay":true,"VFXIsTakeover":false},"TranslationKey":"bdc71e5e36e0574e1f58013e23caed91","WorksIn":"Anywhere"}},"Auras":{},"Tiers":{"Bronze":{"Attributes":{"CooldownMax":6000,"Multicast":1,"ChargeAmount":2000,"ChargeTargets":1,"Custom_0":8},"AbilityIds":["0","1"],"AuraIds":[],"TooltipIds":[0,1]},"Silver":{"Attributes":{"Custom_0":16},"AbilityIds":["0","1"],"AuraIds":[],"TooltipIds":[0,1]},"Gold":{"Attributes":{"Custom_0":24},"AbilityIds":["0","1"],"AuraIds":[],"TooltipIds":[0,1]},"Diamond":{"Attributes":{"Custom_0":32},"AbilityIds":["0","1"],"AuraIds":[],"TooltipIds":[0,1]}}},
{"Id":"cf3a7956-f400-42e1-bae1-d3678d76fd01","Type":"Item","StartingTier":"Bronze","Size":"Small","InternalName":"Fire Potion","Localization":{"Title":{"Text":"Fire Potion"}},"Tags":["Potion"],"HiddenTags":["Burn","Ammo"],"Abilities":{"0":{"Id":"0","Trigger":{"$type":"TTriggerOnCardFired"},"ActiveIn":"HandOnly","Action":{"$type":"TActionPlayerBurnApply","ReferenceValue":null,"Target":{"$type":"TTargetPlayerRelative","TargetMode":"Opponent","Conditions":null},"Cost":null},"Prerequisites":null,"Priority":"Medium","InternalName":"Fire Potion","InternalDescription":"Burn opponent","MigrationData":"","VFXConfig":{"VFXOverrideKey":"Assets/TheBazaar/Projectiles/PotionsThrowing/Burn/Projectile_PotionsThrowing_Burn_PV.prefab","VFXShouldPlay":true,"VFXIsTakeover":false},"TranslationKey":"2d0afb9d6c67d6d00951ac80a42680d6","WorksIn":"Anywhere"}},"Auras":{},"Tiers":{"Bronze":{"Attributes":{"CooldownMax":4000,"Multicast":1,"AmmoMax":1,"BurnApplyAmount":6},"AbilityIds":["0"],"AuraIds":[],"TooltipIds":[0]},"Silver":{"Attributes":{"BurnApplyAmount":12},"AbilityIds":["0"],"AuraIds":[],"TooltipIds":[0]},"Gold":{"Attributes":{"BurnApplyAmount":18},"AbilityIds":["0"],"AuraIds":[],"TooltipIds":[0]},"Diamond":{"Attributes":{"BurnApplyAmount":24},"AbilityIds":["0"],"AuraIds":[],"TooltipIds":[0]}}},
{"Id":"eea71cd9-2688-4c4d-99e7-6eee44cf47a2","Type":"Skill","StartingTier":"Bronze","Size":"Medium","InternalName":"Panic","Localization":{"Title":{"Text":"Panic"}},"Tags":[],"HiddenTags":["Ammo","Charge"],"Abilities":{"0":{"Id":"0","Trigger":{"$type":"TTriggerOnPlayerAttributeChanged","Subject":{"$type":"TTargetPlayerRelative","TargetMode":"Self","Conditions":null},"AttributeType":"Health","ChangeType":"Loss","Source":null},"ActiveIn":"HandOnly","Action":{"$type":"TActionCardReload","Value":null,"TargetCount":null,"Target":{"$type":"TTargetCardSection","TargetSection":"SelfHand","ExcludeSelf":false,"Conditions":{"$type":"TCardConditionalAttribute","Attribute":"AmmoMax","ComparisonOperator":"GreaterThan","ComparisonValue":{"$type":"TFixedValue","Value":0.0}}},"Cost":null},"Prerequisites":[{"$type":"TPrerequisiteCardCount","Subject":{"$type":"TTargetCardSelf","Conditions":{"$type":"TCardConditionalAttribute","Attribute":"Custom_0","ComparisonOperator":"Equal","ComparisonValue":{"$type":"TFixedValue","Value":0.0}}},"Comparison":"Equal","Amount":1},{"$type":"TPrerequisitePlayer","Subject":{"$type":"TTargetPlayerRelative","TargetMode":"Self","Conditions":{"$type":"TPlayerConditionalAttribute","Attribute":"Health","ComparisonOperator":"LessThan","ComparisonValue":{"$type":"TReferenceValuePlayerAttribute","AttributeType":"HealthMax","Target":{"$type":"TTargetPlayerRelative","TargetMode":"Self","Conditions":null},"DefaultValue":0.0,"Modifier":{"ModifyMode":"Multiply","Value":{"$type":"TFixedValue","Value":0.5},"ShouldRound":true}}}}}],"Priority":"Medium","InternalName":"Panic","InternalDescription":"The first time you fall below 50% Health each fight, Reload [1/2/3/4] items and Charge [1/2/3/4] Ammo items 1 second","MigrationData":"","VFXConfig":{"VFXOverrideKey":null,"VFXShouldPlay":true,"VFXIsTakeover":false},"TranslationKey":"c4a3cefba5b57321b3a48c1fd0b237ec","WorksIn":"Anywhere"},"1":{"Id":"1","Trigger":{"$type":"TTriggerOnPlayerAttributeChanged","Subject":{"$type":"TTargetPlayerRelative","TargetMode":"Self","Conditions":null},"AttributeType":"Health","ChangeType":"Loss","Source":null},"ActiveIn":"HandOnly","Action":{"$type":"TActionCardCharge","Value":null,"TargetCount":null,"Target":{"$type":"TTargetCardSection","TargetSection":"SelfHand","ExcludeSelf":false,"Conditions":{"$type":"TCardConditionalAttribute","Attribute":"AmmoMax","ComparisonOperator":"GreaterThan","ComparisonValue":{"$type":"TFixedValue","Value":0.0}}},"Cost":null},"Prerequisites":[{"$type":"TPrerequisiteCardCount","Subject":{"$type":"TTargetCardSelf","Conditions":{"$type":"TCardConditionalAttribute","Attribute":"Custom_0","ComparisonOperator":"Equal","ComparisonValue":{"$type":"TFixedValue","Value":0.0}}},"Comparison":"Equal","Amount":1},{"$type":"TPrerequisitePlayer","Subject":{"$type":"TTargetPlayerRelative","TargetMode":"Self","Conditions":{"$type":"TPlayerConditionalAttribute","Attribute":"Health","ComparisonOperator":"LessThan","ComparisonValue":{"$type":"TReferenceValuePlayerAttribute","AttributeType":"HealthMax","Target":{"$type":"TTargetPlayerRelative","TargetMode":"Self","Conditions":null},"DefaultValue":0.0,"Modifier":{"ModifyMode":"Multiply","Value":{"$type":"TFixedValue","Value":0.5},"ShouldRound":true}}}}}],"Priority":"Medium","InternalName":"Panic 2","InternalDescription":"Charge ammo items 1 second","MigrationData":"","VFXConfig":{"VFXOverrideKey":null,"VFXShouldPlay":true,"VFXIsTakeover":false},"TranslationKey":"cab0033d160b0156f8f25f6953d72b2b","WorksIn":"Anywhere"},"2":{"Id":"2","Trigger":{"$type":"TTriggerOnPlayerAttributeChanged","Subject":{"$type":"TTargetPlayerRelative","TargetMode":"Self","Conditions":null},"AttributeType":"Health","ChangeType":"Loss","Source":null},"ActiveIn":"HandOnly","Action":{"$type":"TActionCardModifyAttribute","Value":{"$type":"TFixedValue","Value":1.0},"AttributeType":"Custom_0","Operation":"Add","Duration":{"$type":"TDeterminantDuration","DurationType":"UntilEndOfCombat"},"TargetCount":null,"Target":{"$type":"TTargetCardSelf","Conditions":null},"Cost":null},"Prerequisites":[{"$type":"TPrerequisitePlayer","Subject":{"$type":"TTargetPlayerRelative","TargetMode":"Self","Conditions":{"$type":"TPlayerConditionalAttribute","Attribute":"Health","ComparisonOperator":"LessThan","ComparisonValue":{"$type":"TReferenceValuePlayerAttribute","AttributeType":"HealthMax","Target":{"$type":"TTargetPlayerRelative","TargetMode":"Self","Conditions":null},"DefaultValue":0.0,"Modifier":{"ModifyMode":"Multiply","Value":{"$type":"TFixedValue","Value":0.5},"ShouldRound":true}}}}}],"Priority":"Immediate","InternalName":"Counter Increment","InternalDescription":"","MigrationData":"","VFXConfig":{"VFXOverrideKey":null,"VFXShouldPlay":true,"VFXIsTakeover":false},"TranslationKey":"1765d39b625142ba0ad0f322f5e114ca","WorksIn":"Anywhere"}},"Auras":{},"Tiers":{"Bronze":{"Attributes":{"ReloadAmount":99,"ReloadTargets":1,"Custom_0":0,"ChargeAmount":1000,"ChargeTargets":1},"AbilityIds":["0","1","2"],"AuraIds":[],"TooltipIds":[0]},"Silver":{"Attributes":{"ReloadTargets":2,"ChargeTargets":2},"AbilityIds":["0","1","2"],"AuraIds":[],"TooltipIds":[0]},"Gold":{"Attributes":{"ReloadTargets":3,"ChargeTargets":3},"AbilityIds":["0","1","2"],"AuraIds":[],"TooltipIds":[0]},"Diamond":{"Attributes":{"ReloadTargets":4,"ChargeTargets":4},"AbilityIds":["0","1","2"],"AuraIds":[],"TooltipIds":[0]}}},
{"Id":"selffever","Type":"Item","InternalName":"Self Fever","StartingTier":"Bronze","Size":"Small","Heroes":["Mak"],"Tags":[],"HiddenTags":[],"Tiers":{"Bronze":{"Attributes":{"BurnApplyAmount":20},"AbilityIds":["0"]}},"Abilities":{"0":{"Trigger":{"$type":"TTriggerOnFightStarted"},"ActiveIn":"HandOnly","Action":{"$type":"TActionPlayerBurnApply","Target":{"$type":"TTargetPlayerRelative","TargetMode":"Self"}}}}},{"Id":"bothfever","Type":"Item","InternalName":"Both Fever","StartingTier":"Bronze","Size":"Small","Heroes":["Mak"],"Tags":[],"HiddenTags":[],"Tiers":{"Bronze":{"Attributes":{"BurnApplyAmount":20},"AbilityIds":["0"]}},"Abilities":{"0":{"Trigger":{"$type":"TTriggerOnFightStarted"},"ActiveIn":"HandOnly","Action":{"$type":"TActionPlayerBurnApply","Target":{"$type":"TTargetPlayerRelative","TargetMode":"Both"}}}}},{"Id":"stone","Type":"Item","InternalName":"Stone","StartingTier":"Bronze","Size":"Small","Localization":{"Title":{"Text":"Stone"}},"Tags":[],"HiddenTags":[],"Abilities":{},"Auras":{},"Tiers":{"Bronze":{"Attributes":{}}}}
]}
""");
        var nsim = new BattleSimulator(new CardDatabase(newTmp));
        File.Delete(newTmp);
        CardInfo OnSlot(string n, string tier, int socket) => new() { TemplateId = nsim.Database.Find(n)!.Id, Name = n, InternalName = n, Type = "Item", Tier = tier, Size = "Small", Socket = socket };
        // 탱탱볼: 가속을 받는 것이 옆에 있을 때만 충전된다(사이에 대기 없는 카드를 두면 충전이 없다).
        int Ball(params CardInfo[] board) => nsim.Run(board, Array.Empty<CardInfo>(), 30).CastsByCard.GetValueOrDefault("Laurel's Bouncy Ball");
        var beside = Ball(OnSlot("Laurel's Bouncy Ball", "Gold", 0), OnSlot("Axe", "Bronze", 1));
        var apart = Ball(OnSlot("Laurel's Bouncy Ball", "Gold", 0), OnSlot("Stone", "Bronze", 1), OnSlot("Axe", "Bronze", 2));
        Check("탱탱볼은 옆 아이템을 가속할 때만 충전", beside > apart && apart is > 0 and <= 10, $"옆 {beside} · 떨어짐 {apart}");
        double Stake(bool monster) => nsim.Run(new[] { OnSlot("Silver Stake", "Bronze", 0) }, Array.Empty<CardInfo>(), 13,
            opponent: monster ? new Dictionary<string, int> { ["HealthMax"] = 1000, [BattleSimulator.MonsterFightKey] = 1 } : new Dictionary<string, int> { ["HealthMax"] = 1000 }).DamageByCard.GetValueOrDefault("Silver Stake");
        Check("은 말뚝은 몬스터에게만 피해 3배", Stake(false) > 0 && Math.Abs(Stake(true) - 3 * Stake(false)) < 1e-6, $"{Stake(false)} · {Stake(true)}");
        // 건강한 충격: 최대 체력을 넘게 회복하는 첫 번째에 모두 가속. 체력이 낮으면(넘치지 않으면) 안 걸린다.
        double Jolt(double life) => nsim.Run(new[] { OnSlot("Salve", "Bronze", 0) }, new[] { new CardInfo { TemplateId = nsim.Database.Find("Healthy Jolt")!.Id, Name = "Healthy Jolt", InternalName = "Healthy Jolt", Type = "Skill", Tier = "Silver" } }, 20,
            player: new Dictionary<string, int> { ["HealthMax"] = 1000 }, selfHealth: Enumerable.Repeat(life, 21).ToList()).Totals.GetValueOrDefault("가속");
        Check("건강한 충격은 처음 넘치게 회복할 때 한 번 가속", Jolt(1) == 1 && Jolt(0.5) == 0, $"가득 {Jolt(1)} · 절반 {Jolt(0.5)}");
        // 폭죽 상자: 부서지며 폭죽 2개로 바뀌고(상자는 돌아오지 않음) 폭죽이 터질 때마다 부스트 접시가 충전된다.
        var box = nsim.Run(new[] { OnSlot("Box of Fireworks", "Silver", 0), OnSlot("Boosted Saucer", "Silver", 2) }, Array.Empty<CardInfo>(), 20).CastsByCard;
        var lone = nsim.Run(new[] { OnSlot("Boosted Saucer", "Silver", 0) }, Array.Empty<CardInfo>(), 20).CastsByCard.GetValueOrDefault("Boosted Saucer");
        Check("폭죽 상자는 한 번 쓰고 폭죽 2개로 바뀐다", box.GetValueOrDefault("Box of Fireworks") == 1 && box.GetValueOrDefault("Firecrackers") >= 2 && box.GetValueOrDefault("Boosted Saucer") > lone,
            $"상자 {box.GetValueOrDefault("Box of Fireworks")} · 폭죽 {box.GetValueOrDefault("Firecrackers")} · 접시 {box.GetValueOrDefault("Boosted Saucer")} (혼자 {lone})");
        // 잘릭: 음식의 극대화 확률이 오를 때마다 충전. 음식이 아니면 안 걸린다.
        int Clove(string other) => nsim.Run(new[] { OnSlot("Clove", "Bronze", 0), OnSlot(other, "Bronze", 1), OnSlot("Sauce", "Bronze", 2) }, Array.Empty<CardInfo>(), 30).CastsByCard.GetValueOrDefault("Clove");
        Check("음식의 극대화 확률이 오르면 충전", Clove("Bun") > Clove("Nail") && Clove("Nail") <= 5, $"음식 {Clove("Bun")} · 도구 {Clove("Nail")}");
        // 수리검: 탄약 수만큼 한꺼번에 던지고 탄약을 모두 쓴다(다시 던지지 못한다).
        int Stars(string tier) => nsim.Run(new[] { OnSlot("Shuriken", tier, 0) }, Array.Empty<CardInfo>(), 30).CastsByCard.GetValueOrDefault("Shuriken");
        Check("수리검은 탄약 수만큼 한 번만 던진다", Stars("Bronze") == 3 && Stars("Gold") == 5, $"브론즈 {Stars("Bronze")} · 골드 {Stars("Gold")}");
        // 격리실: 왼쪽 아이템을 멈춰 두었다가 5초에 부서지며 풀어 주고 다중 +1.
        int Freed(double seconds) => nsim.Run(new[] { OnSlot("Axe", "Bronze", 0), OnSlot("Isolation Chamber", "Gold", 1) }, Array.Empty<CardInfo>(), seconds).CastsByCard.GetValueOrDefault("Axe");
        Check("격리실이 부서지면 왼쪽 아이템이 풀린다", Freed(4.5) == 0 && Freed(20) >= 4, $"4.5초 {Freed(4.5)} · 20초 {Freed(20)}");
        // 체력 기준 오라는 전투 중에 켜고 꺼진다: 식칼은 상대 체력이 절반 아래면 피해 2배, 올 토크는 내 체력이 절반 아래면 무기 피해 +30 이 사라진다.
        CardInfo Talent(string n, string tier) => new() { TemplateId = nsim.Database.Find(n)!.Id, Name = n, InternalName = n, Type = "Skill", Tier = tier };
        var falls = Enumerable.Range(0, 21).Select(i => i < 10 ? 1.0 : 0.3).ToList();
        double Chop(IReadOnlyList<double>? foe) => nsim.Run(new[] { OnSlot("Executioner's Cleaver", "Silver", 0) }, Array.Empty<CardInfo>(), 20, opponent: new Dictionary<string, int> { ["HealthMax"] = 5000 }, enemyHealth: foe).DamageByCard.GetValueOrDefault("Executioner's Cleaver");
        Check("식칼은 상대 체력이 절반 아래일 때만 피해 2배", Chop(null) == 300 && Chop(falls) == 500, $"가득 {Chop(null)} · 10초부터 낮음 {Chop(falls)}");
        double Talk(IReadOnlyList<double>? me) => nsim.Run(new[] { OnSlot("Executioner's Cleaver", "Silver", 0) }, new[] { Talent("All Talk", "Silver") }, 20, selfHealth: me).DamageByCard.GetValueOrDefault("Executioner's Cleaver");
        Check("올 토크는 내 체력이 절반 아래면 꺼진다", Talk(null) == 390 && Talk(falls) == 330, $"가득 {Talk(null)} · 10초부터 낮음 {Talk(falls)}");
        // 공격 집중: 상대가 무기 아닌 것을 쓰면 그것을 감속 → 약점 탐지기 충전. 상대 무기에는 안 걸린다.
        int Probe(string tag) => nsim.Run(new[] { OnSlot("Weakpoint Detector", "Gold", 0) }, new[] { Talent("Assault Focus", "Gold") }, 20,
            enemyUses: new[] { 1.0, 2, 3, 4, 5, 6 }, enemyUseTags: Enumerable.Repeat((IReadOnlyCollection<string>)new[] { tag }, 6).ToList()).CastsByCard.GetValueOrDefault("Weakpoint Detector");
        Check("공격 집중은 상대가 쓴 무기 아닌 아이템에도 걸린다", Probe("Tool") > Probe("Weapon"), $"도구 {Probe("Tool")} · 무기 {Probe("Weapon")}");
        // 패닉: 체력이 처음 절반 아래로 떨어지면 탄약 아이템 한 장만(왼쪽) 재장전한다. 두 장이면 2 + 1 번.
        int Panicked(IReadOnlyList<double>? me) => nsim.Run(new[] { OnSlot("Fire Potion", "Silver", 0), OnSlot("Fire Potion", "Silver", 1) }, new[] { Talent("Panic", "Bronze") }, 20, selfHealth: me).CastsByCard.GetValueOrDefault("Fire Potion");
        Check("패닉은 탄약 아이템 한 장만 재장전한다", Panicked(null) == 2 && Panicked(falls) == 3, $"가득 {Panicked(null)} · 떨어짐 {Panicked(falls)}");
        // 밧줄 "가장 큰 아이템 감속" · 수면 물약 "가장 느린 아이템 감속": 다른 카드는 안 묶인다.
        int Held(string? pick, string size, string name) => nsim.Run(new[] { OnSlot("Axe", "Bronze", 0), Sized("Executioner's Cleaver", "Silver", 1, size) }, Array.Empty<CardInfo>(), 30,
            incoming: Enumerable.Range(0, 10).Select(i => new ControlEvent(i * 3, false, 3, 1, Pick: pick)).ToList()).CastsByCard.GetValueOrDefault(name);
        CardInfo Sized(string n, string tier, int socket, string size) { var c = OnSlot(n, tier, socket); c.Size = size; return c; }
        Check("가장 큰 아이템 감속은 큰 것만 묶는다", Held("Largest", "Large", "Axe") > Held(null, "Large", "Axe") && Held("Largest", "Large", "Executioner's Cleaver") < Held(null, "Large", "Executioner's Cleaver"),
            $"{Held("Largest", "Large", "Axe")} {Held(null, "Large", "Axe")} · {Held("Largest", "Large", "Executioner's Cleaver")} {Held(null, "Large", "Executioner's Cleaver")}");
        // 나에게 거는 화상은 상대 피해가 아니라 내 버티기에서 빠진다(계곡열), 둘 다에게 거는 것은 양쪽(니트로).
        IReadOnlyDictionary<string, double> Fever(string n) => nsim.Run(new[] { OnSlot(n, "Bronze", 0) }, Array.Empty<CardInfo>(), 10).Totals;
        double Took(string n, string k) => Fever(n).GetValueOrDefault(k);
        Check("자신에게 거는 화상은 상대가 안 받는다", Took("Self Fever", "화상 피해") == 0 && Took("Self Fever", "자해 화상") > 50, $"{Took("Self Fever", "화상 피해")} {Took("Self Fever", "자해 화상")}");
        Check("둘 다에게 거는 화상은 양쪽이 받는다", Took("Both Fever", "화상 피해") > 50 && Took("Both Fever", "자해 화상") == Took("Both Fever", "화상 피해"), $"{Took("Both Fever", "화상 피해")} {Took("Both Fever", "자해 화상")}");
        var drum = nsim.Run(new[] { OnSlot("Death Metal Drum Kit", "Gold", 0) }, Array.Empty<CardInfo>(), 13);
        var beats = drum.CastsByCard.GetValueOrDefault("Death Metal Drum Kit");
        Check("데스 메탈 드럼은 템포가 있는 만큼 다시 쓰고 멎는다", beats is > 2 and < 8 && drum.Totals.GetValueOrDefault("템포 씀") == 4 * (beats - 2), $"{beats}번 · 템포 {drum.Totals.GetValueOrDefault("템포 씀")}");
    }
    var few = ssim.Run(potion, Array.Empty<CardInfo>()).CastsByCard.Values.Sum();
    var more = ssim.Run(potion, new[] { Of("Gunner", "Skill", "Silver") }).CastsByCard.Values.Sum();
    Check("포수(최대 탄약 +1)는 변신으로 나온 물약에도 붙는다", more > few, $"{few} → {more}");
}
Check("모래폭풍은 계속 세짐", FightForecast.SandstormBySecond[60] > FightForecast.SandstormBySecond[50] * 2);
var wrath = new CardInfo { TemplateId = "wrath", Name = "Wrath", InternalName = "Wrath", Type = "Skill", Tier = "Bronze" };
var calm = gameSim.Run(new[] { Gun("slow", "Slow Gun") }, new[] { wrath }, 5).Totals.GetValueOrDefault("분노");
var doubled = gameSim.Run(new[] { Piece("terror", "Terror", 0) }, new[] { wrath }, 5).Totals.GetValueOrDefault("분노");
Check("얻는 분노 두 배(SelfBoard 오라)는 스킬이 주는 분노에도 걸린다", calm == 10 && doubled == 20, $"{calm} → {doubled}");
// 거울은 3초에 왼쪽 중형 아이템을 자기 등급으로 복사한다: 브론즈 백파이프(회복 30) 옆 다이아 거울은 240씩 회복한다(12-25 Rhaeka 전 3,120).
CardInfo Mid(string id, string name, string tier) => new() { TemplateId = id, Name = name, InternalName = name, Type = "Item", Tier = tier, Size = "Medium" };
double Healed(params CardInfo[] board) => gameSim.Run(board, Array.Empty<CardInfo>(), 19).Totals.GetValueOrDefault("회복");
var (pipesOnly, mirrored, wrongSide) = (Healed(Mid("pipes", "Pipes", "Bronze")), Healed(Mid("pipes", "Pipes", "Bronze"), Mid("mirror", "Mirror", "Diamond")), Healed(Mid("mirror", "Mirror", "Diamond"), Mid("pipes", "Pipes", "Bronze")));
Check("거울은 왼쪽 중형 아이템을 자기 등급으로 복사한다", pipesOnly == 90 && mirrored == 90 + 3 * 240 && wrongSide == 90, $"{pipesOnly} → {mirrored}, 거울이 왼쪽이면 {wrongSide}");
// 수은은 왼쪽이 아니라 조건에 맞는 카드(여기선 중형)를 복사한다: 바로 왼쪽의 소형 칼은 건너뛰고 백파이프가 된다.
var copiesFar = Healed(Mid("pipes", "Pipes", "Bronze"), Piece("blade", "Blade", 1), new CardInfo { TemplateId = "quick", Name = "Quick", InternalName = "Quick", Type = "Item", Tier = "Diamond", Size = "Small" });
Check("수은은 조건에 맞는 내 카드를 복사한다", Math.Abs(copiesFar - (90 + 3 * 240)) < 1e-6, $"{copiesFar}");
Check("거울 · 수은은 변신 카드로 친다(기록에서 복사본의 주인을 가림)", gameSim.TransformsInCombat("Mirror") && gameSim.TransformsInCombat("Quick") && !gameSim.TransformsInCombat("Pipes"));
// 과잉 피해: 한 타는 상대 최대 체력까지만 센다(룬 칼날 "극대화마다 피해 2배"가 수십억이 되지 않게).
var hugeRun = gameSim.Run(new[] { Piece("huge", "Huge", 0) }, Array.Empty<CardInfo>(), 10,
    player: new Dictionary<string, int> { ["HealthMax"] = 1000 }, opponent: new Dictionary<string, int> { ["HealthMax"] = 3000 });
Check("한 타 피해는 상대 최대 체력까지(10초 2회 × 3000)", Math.Abs(hugeRun.TotalDamage - 6000) < 1, hugeRun.TotalDamage.ToString());
// 상대 보드와 붙여 볼 때는 최대 체력 × 3 까지: 보호막 · 회복이 있으면 넘치는 피해도 쓸모 있다(룬 클레이모어 6600 · 체력 4700, 12-25 02:29).
double HugeHit(IReadOnlyList<CardInfo>? them) => gameSim.Run(new[] { Piece("huge", "Huge", 0) }, Array.Empty<CardInfo>(), 10, opponent: new Dictionary<string, int> { ["HealthMax"] = 1000 }, enemyCards: them).TotalDamage;
var (hugeAlone, hugeFight) = (HugeHit(null), HugeHit(new[] { Piece("coil", "Coil", 0) }));
Check("전투에서는 한 타를 상대 최대 체력의 3배까지 센다", hugeAlone > 0 && Math.Abs(hugeFight - hugeAlone * 3) < 1e-6, $"{hugeAlone} → {hugeFight}");

Check("목표 빌드 재료 모으기: 7일차부터는 골드가 넉넉할 때만", RecommendationEngine.CollectNow(6, 10, 8) && !RecommendationEngine.CollectNow(7, 18, 16) && RecommendationEngine.CollectNow(9, 60, 16));

Check("이길 확률을 4%p 이상 올리면 리롤보다 먼저 산다", RecommendationEngine.OddsBeforeReroll(0.067, 1, 9, 4, 2) &&
    !RecommendationEngine.OddsBeforeReroll(0.03, 1, 9, 4, 2) && !RecommendationEngine.OddsBeforeReroll(0.067, 1, 5, 4, 2) && !RecommendationEngine.OddsBeforeReroll(0.067, 0.4, 9, 4, 2));
Console.WriteLine("이길 확률로 고르기");
{
    // 같은 날 플레이어 상대 10명(체력 100 · 칼 하나): 칼 하나로는 오래 걸리고, 큰 한 방(huge)을 넣으면 5초에 이긴다. 이미 큰 한 방이 있으면 칼을 더해도 그대로라 고르지 않는다.
    var foes = Path.Combine(Path.GetTempPath(), $"bazaar-odds-{Guid.NewGuid():N}.jsonl");
    var foe = """{"day":3,"kind":"pvp","opponent":{"name":"A","hero":"Mak","healthMax":100,"board":[{"templateId":"blade","name":"Blade","type":"Item","tier":"Bronze","size":"Small","socket":0}],"skills":[],"attributes":{"HealthMax":100}}}""";
    File.WriteAllLines(foes, Enumerable.Repeat(foe, 10));
    var savedPath = RecommendationEngine.GauntletPath;
    try
    {
        RecommendationEngine.GauntletPath = foes;
        var oddsEngine = new RecommendationEngine(gameSim);
        var scene = new GameSnapshot { Day = 3, State = "Encounter", Board = new List<CardInfo> { Piece("blade", "Blade", 0) }, Attributes = new Dictionary<string, int> { ["HealthMax"] = 100, ["Health"] = 100 } };
        var odd = oddsEngine.OddsPick(scene, scene.Board, new[] { Piece("coil", "Coil", 0), Piece("huge", "Huge", 0) });
        Check("이길 확률을 뚜렷이 올리는 카드를 고른다", odd is { } pick && pick.Card.TemplateId == "huge" && pick.Board.Count == 2 && pick.Then - pick.Now >= RecommendationEngine.OddsWorth, $"{odd?.Card.Name} {odd?.Now:P0} → {odd?.Then:P0}");
        BattleResult strong = gameSim.Run(new[] { Piece("huge", "Huge", 0) }, Array.Empty<CardInfo>()), slight = gameSim.Run(new[] { Piece("blade", "Blade", 0) }, Array.Empty<CardInfo>());
        PlacementPlan Moving(BattleResult now, BattleResult next, double? win) => new() { Board = Array.Empty<PlacedCard>(), Current = now, Planned = next, WinGain = win };
        Check("전투력이 낮아도 이길 확률이 오르는 배치는 옮긴다", Moving(strong, slight, 0.05).WorthMoving && Moving(slight, strong, null).WorthMoving && !Moving(strong, slight, null).WorthMoving && !Moving(strong, slight, 0.01).WorthMoving);
        Check("이길 확률이 안 오르면 고르지 않는다", oddsEngine.OddsPick(scene, new List<CardInfo> { Piece("huge", "Huge", 0) }, new[] { Piece("blade", "Blade", 0) }) is null);
    }
    finally
    {
        RecommendationEngine.GauntletPath = savedPath;
        File.Delete(foes);
    }
}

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
using (var who = new ChoiceLog(offerPath, null))
{
    var before = Screen(1, 20, "Encounter", "t-shop", 1, new[] { sa, sb, sc }, own);
    before.PickedBy = new(); before.AutoOn = false;
    who.Observe(before);
    var one = Screen(1, 16, "Encounter", "t-shop", 1, new[] { sb, sc }, own, sa);
    one.PickedBy = new() { ["a"] = "auto" }; one.AutoOn = true;
    who.Observe(one);
    var two = Screen(1, 12, "Encounter", "t-shop", 1, new[] { sc }, own, sa, sb);
    two.PickedBy = one.PickedBy; two.AutoOn = false;
    who.Observe(two);
    var next = Screen(2, 12, "Encounter", "t-shop", 1, new[] { sd }, own, sa, sb, sc);
    next.PickedBy = new() { ["c"] = "auto" }; next.AutoOn = false;
    var settling = Screen(1, 12, "Encounter", "t-shop", 1, new[] { sc }, own, sa, sb, sc);
    settling.PickedBy = one.PickedBy; settling.AutoOn = false;
    who.Observe(settling);
    who.Observe(next);
}
var whoPicked = Offers()[0];
Check("누가 골랐는지: 자동 · 직접", whoPicked.Cards[0].PickedBy == "auto" && whoPicked.Cards[1].PickedBy == "manual" && whoPicked.Cards[2].PickedBy == "auto" && whoPicked.Auto == false);
// 들어가지 않고 바로 효과를 받는 방(재생 팅크): 조우는 그대로고 다음 화면에 "자동이 골랐다" 표시만 온다.
var instantPath = Path.Combine(Path.GetTempPath(), $"offers-instant-{Guid.NewGuid():N}.jsonl");
CardInfo Room(string id) => new() { Id = id, TemplateId = "t-" + id, Name = id, Type = "EventEncounter" };
using (var instant = new ChoiceLog(instantPath, null))
{
    instant.Observe(new GameSnapshot { InRun = true, Hero = "Mak", Day = 6, Hour = 3, State = "Choice", Selection = { Room("tincture"), Room("kina") } });
    instant.Observe(new GameSnapshot { InRun = true, Hero = "Mak", Day = 6, Hour = 4, State = "Choice", Selection = { Room("herma") }, PickedBy = new() { ["tincture"] = "auto" } });
}
var instantRow = System.Text.Json.JsonSerializer.Deserialize<OfferRecord>(File.ReadAllLines(instantPath)[0])!;
Check("바로 효과를 받는 방도 고른 것으로", instantRow.Cards[0].Picked == 1 && instantRow.Cards[0].PickedBy == "auto" && instantRow.Cards[1].Picked is null);
File.Delete(instantPath);
File.Delete(offerPath);
{
    OfferedCard Seen(string n, double? score, int? price = null, int? pick = null) => new() { Id = n, Name = n, Score = score, Price = price, Picked = pick, PickedBy = pick is null ? null : "manual" };
    OfferRecord Page(int gold, params OfferedCard[] shown) => new() { Run = "r", Day = 10, Gold = gold, State = "Encounter", Auto = false, Cards = shown.ToList() };
    var other = ChoiceReview.Compare(Page(3, Seen("x", 3.6, pick: 1), Seen("y", 18.2))).Single();
    Check("비교: 다른 것을 고름", other is { Kind: ChoiceReview.Kind.Other, Best.Name: "y", By: "manual" } && Math.Abs(other.Gap - 14.6) < 1e-9);
    Check("비교: 추천과 같음", ChoiceReview.Compare(Page(3, Seen("x", 5, pick: 1), Seen("y", 2))).Single().Kind == ChoiceReview.Kind.Agree);
    var instead = ChoiceReview.Compare(Page(23, Seen("bad", -1.6, 20, 1), Seen("good", 13.6, 20), Seen("dear", 30, 90))).Single();
    Check("비교: 골드가 하나 살 만큼일 때 더 좋은 것", instead is { Kind: ChoiceReview.Kind.Other, Best.Name: "good" });
    Check("비교: 점수가 낮은데 삼", ChoiceReview.Compare(Page(5, Seen("bad", -4, 4, 1), Seen("dear", 9, 90))).Single() is { Kind: ChoiceReview.Kind.LowBought, Gap: 4 });
    Check("비교: 살 수 있었는데 안 삼", ChoiceReview.Compare(Page(30, Seen("good", 6, 16), Seen("so", 1, 4))).Single() is { Kind: ChoiceReview.Kind.HighSkipped, Best.Name: "good", By: "manual" });
    Check("비교: 못 사는 것은 세지 않는다", !ChoiceReview.Compare(Page(3, Seen("good", 6, 16))).Any());
    var page = Page(3, Seen("x", 5, pick: 1), Seen("y", 2)); page.Time = new DateTime(2026, 12, 24, 9, 0, 0); page.Wins = 6; page.Losses = 4;
    var ranOut = ChoiceReview.Of(new[] { page }, new[] { new BattleRecord { Time = page.Time.AddMinutes(1), Kind = "pvp", Win = false } }).Single();
    Check("비교: 마지막 전투까지 센 전적", ranOut is { Wins: 6, Losses: 5 });
}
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
    Check("기록 보정: 보통보다 큰 예측은 줄이되 순서는 지킨다", EventFeedback.Tame(100, 250) == 100 && EventFeedback.Tame(2500, 250) is > 780 and < 800 && EventFeedback.Tame(5000, 250) > EventFeedback.Tame(2500, 250)
        && EventFeedback.Tame(2500, 0) == 2500 && EventFeedback.Usual(seen, 8) == 100 && EventFeedback.Usual(seen, 3) == 0);
    GameSnapshot Has(string? skillTier, string item = "itm_1") => new()
    {
        Board = new List<CardInfo> { new() { Id = item, Type = "Item", Tier = "Gold" } },
        Skills = skillTier is null ? new List<CardInfo>() : new List<CardInfo> { new() { Id = "skl_1", Type = "Skill", Tier = skillTier } },
    };
    Check("기록 보정: 스킬만 산 방문도 산 것으로 본다", EventFeedback.Owned(Has(null)) != EventFeedback.Owned(Has("Silver")) && EventFeedback.Owned(Has("Silver")) != EventFeedback.Owned(Has("Gold")));
    Check("기록 보정: 달라진 것이 없으면 안 산 것", EventFeedback.Owned(Has("Silver")) == EventFeedback.Owned(Has("Silver")) && EventFeedback.Owned(Has("Silver")) != EventFeedback.Owned(Has("Silver", "itm_2")));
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
    snap.Stash.RemoveAt(snap.Stash.Count - 1);
    snap.Board.Add(new CardInfo { Id = "cane", TemplateId = "cane", Name = "Sword Cane", InternalName = "Sword Cane", Type = "Item", Tier = "Silver", Size = "Medium", Socket = -1, SellPrice = 4, Tags = new() });
    var dayWas = snap.Day;
    snap.Day = 5;
    Check("검 지팡이는 5일차엔 들고 있다", RecommendationEngine.CanePlan(snap, true, n => n) is null && ReferenceEquals(RecommendationEngine.WithoutOldCane(snap), snap));
    snap.Day = 6;
    Check("6일차라도 대신할 보드가 없으면 검 지팡이를 안 판다", RecommendationEngine.CanePlan(snap, false, n => n) is null);
    Check("6일차부터 살 것은 검 지팡이를 뺀 보드로 고른다(원본은 그대로)", RecommendationEngine.WithoutOldCane(snap) is var bare && bare.Board.Count == snap.Board.Count - 1 && snap.Board.Any(c => c.Id == "cane"));
    Check("이길 확률이 뚝 떨어지면 안 갈아탄다", !RecommendationEngine.CanSwitch(0.6, 0.41, 100, 100) && RecommendationEngine.CanSwitch(0.6, 0.59, 100, 80) && !RecommendationEngine.CanSwitch(null, null, 100, 80));
    Check("대신할 보드가 갖춰지면 6일차부터 검 지팡이를 판다(맨 왼쪽이면 다음 것을 왼쪽에)", RecommendationEngine.CanePlan(snap, true, n => n) is { SellerId: "cane", TargetId: "a", TouchesTarget: false });
    var caneOptions = new List<OptionAdvice> { new() { Card = snap.Board[^1], Score = 9, Rank = 1, PowerGain = 100 }, new() { Card = snap.Board[0], Score = 1, Rank = 2, PowerGain = 10 } };
    RecommendationEngine.SkipOldCane(5, caneOptions);
    Check("5일차엔 검 지팡이도 산다", caneOptions[0].Score == 9);
    RecommendationEngine.SkipOldCane(6, caneOptions);
    Check("6일차부터 검 지팡이는 안 산다", caneOptions[0].Card.Id == "a" && caneOptions[1] is { Score: < 0, Verdict: OptionVerdict.Skip });
    snap.Day = dayWas;
    snap.Board.RemoveAt(snap.Board.Count - 1);
    snap.Stash.Add(new CardInfo { Id = "v", TemplateId = "voucher", Name = "Skill Voucher", InternalName = "Skill Voucher", Type = "Item", Tier = "Bronze", Size = "Small", Tags = new() { "Loot" } });
    Check("스킬 상품권은 바로 판다", RecommendationEngine.CashPlan(snap, n => n) is { SellerId: "v", TargetId: "a", TouchesTarget: false } vp && vp.Note.Contains("스킬 하나를 배움"));
    // 테스트는 예전 cards.json 을 읽어 우상이 2단계까지뿐이라 직접 만든다.
    var visit = new QuestEntry(2, "Quest_3", 1, "Visit Zosima", System.Text.Json.JsonDocument.Parse("""{"$type":"TTriggerOnEncounterSelected","Conditions":{"$type":"TCardConditionalId","Id":"054e937d-553e-41a5-951b-62550f870f93"}}""").RootElement, default);
    Check("우상 3단계: 조시마 방문이 퀘스트", RecommendationEngine.VisitAdvances(visit, "054e937d-553e-41a5-951b-62550f870f93") && !RecommendationEngine.VisitAdvances(visit, "x"));
}
Check("보관함의 납을 바꾸면 승률이 지금보다 낮아지지 않는다", Math.Abs(RecommendationEngine.AfterChange(0.4, new[] { 0.3, 0.5 }, true) - 0.45) < 1e-9
    && Math.Abs(RecommendationEngine.AfterChange(0.4, new[] { 0.3, 0.4 }, false) - 0.35) < 1e-9);
Check("상점 등급은 날짜를 따른다: 몫의 합 1, 7일차엔 브론즈 없음", Enumerable.Range(1, 14).All(d => Math.Abs(RecommendationEngine.ShopTiersOn(d).Sum(x => x.Share) - 1) < 1e-9)
    && RecommendationEngine.ShopTiersOn(1) is [("Bronze", _)] && RecommendationEngine.ShopTiersOn(7).All(x => x.Tier != "Bronze"));
Check("골드가 남아돌면 쓰는 골드를 덜 아깝게", RecommendationEngine.ShopCostShare(10) == 0.5 && RecommendationEngine.ShopCostShare(30) == 0.25 && RecommendationEngine.ShopCostShare(58) == 0);
Check("골드가 남아돌면 받는 골드도 덜 친다(5일차까지는 그대로)", RecommendationEngine.ReceivedGoldShare(84, 11) == 0.1 && RecommendationEngine.ReceivedGoldShare(30, 8) == 0.5 && RecommendationEngine.ReceivedGoldShare(10, 11) == 1 && RecommendationEngine.ReceivedGoldShare(60, 4) == 1);
Check("골드가 넉넉하면 좋은 것을 사고 나서 리롤", RecommendationEngine.RichEnoughToBuyFirst(2.4, 63, 16, 2)
    && !RecommendationEngine.RichEnoughToBuyFirst(2.4, 30, 16, 2) && !RecommendationEngine.RichEnoughToBuyFirst(0.5, 63, 16, 2));
Check("리롤로 버리는 값은 추천 점수로 친다", RecommendationEngine.KeepFloor(new[] { (0.3, 0.0), (8.0, 0.0) }) == 800
    && RecommendationEngine.KeepFloor(new[] { (3.0, 100.0), (-5.0, 0.0) }) == 200 && RecommendationEngine.KeepFloor(new[] { (-5.0, 0.0) }) == 0);
Check("경험치 값은 레벨 9부터 크다(10레벨부터 보상이 좋다)", RecommendationEngine.XpPowerAt(8) == 40 && RecommendationEngine.XpPowerAt(9) == 150);
Check("싸워 본 몬스터는 가장 최근에 본 실제 체력을 쓴다", RecommendationEngine.RealMonsterHealth(new[]
{
    (7, new OpponentInfo { Name = "Thug", Attributes = new() { ["HealthMax"] = 2550 } }, false), (7, new OpponentInfo { Name = "Thug", Attributes = new() { ["HealthMax"] = 5760 } }, false),
    (7, new OpponentInfo { Name = "Player1", Attributes = new() { ["HealthMax"] = 900 } }, true),
}) is { Count: 1 } seenHp && seenHp["Thug"] == 5760);
{
    BattleRecord Fight(int minute, int day, int wins, int losses, params string[] board) => new()
    {
        Time = new DateTime(2026, 12, 25).AddMinutes(minute), Hero = "Mak", Day = day, Hour = 6, Record = $"{wins}승 {losses}패",
        Board = board.Select((n, i) => new BattleCard { Name = n, Socket = i }).ToList(),
    };
    var finished = BuildCatalogService.OwnDecks(new[]
    {
        Fight(90, 9, 5, 3, "J", "K", "L"),                                     // 지금 하는 판
        Fight(80, 1, 1, 0, "A", "B", "C"),
        Fight(70, 12, 7, 5, "D", "E", "F"), Fight(60, 1, 1, 0, "A", "B", "C"), // 마지막에 진 판
        Fight(50, 5, 1, 4, "X", "Y", "Z"), Fight(45, 1, 0, 1, "A", "B", "C"),   // 일찍 끝난 판
        Fight(40, 11, 10, 1, "G", "H", "I"), Fight(30, 1, 1, 0, "A", "B", "C"), // 10승
    });
    Check("목표 빌드에 내 10승 덱과 마지막에 진 덱(지금 판 · 일찍 끝난 판은 빼고, 진 덱은 덜 믿음)",
        finished.Count == 2 && finished[0].Guide.Core.SequenceEqual(new[] { "D", "E", "F" }) && finished[0].Guide.Trust < 1 &&
        finished[1].Guide.Core.SequenceEqual(new[] { "G", "H", "I" }) && finished[1].Guide.Trust == 1);

    Func<int, bool> open = _ => true;
    var plan = BazaarAdvisor.Plugin.SwapPlan.Find(new string?[] { "a", "k", "b" }, open, new string?[] { "m", "m", "z" }, open, new[] { "k", "m" });
    Check("보관함이 꽉 차도 한 칸짜리 둘 ↔ 두 칸짜리 하나: 모은 뒤 맞바꾼다", plan is { Count: 2 });
    Check("붙어 있으면 한 번에 맞바꾼다", BazaarAdvisor.Plugin.SwapPlan.Find(new string?[] { "a", "b", "k" }, open, new string?[] { "m", "m", "z" }, open, new[] { "k", "m" }) is { Count: 1 });
}
Check("매일 받는 것: 7승 2패면 10일차에도 사흘 넘게, 막판(9승)이나 4패면 짧게", RecommendationEngine.MorningsLeft(10, 7, 2) is > 3 and < 4
    && RecommendationEngine.MorningsLeft(13, 9, 3) < 1 && RecommendationEngine.MorningsLeft(12, 6, 4) < 1.5 && RecommendationEngine.MorningsLeft(1, 0, 0) == 8);
Check("못 깬 퀘스트 아이템은 9일차까지만 지킨다(한 걸음 남았으면 계속)", RecommendationEngine.QuestStillOpen(9, 6) && !RecommendationEngine.QuestStillOpen(10, 6) && RecommendationEngine.QuestStillOpen(12, 1));
Check("몬스터에게 지면 골드 · 경험치는 깎은 만큼만 받는다", RecommendationEngine.MonsterFightScore(0, 5, 2, 0.5) == 1 && RecommendationEngine.MonsterFightScore(1, 5, 2, 0.5) == 7
    && RecommendationEngine.LossShare(21, 12) is > 0.35 and < 0.45 && Math.Abs(RecommendationEngine.LossShare(10, 30) - 0.7) < 1e-9 && RecommendationEngine.LossShare(null, 6) < 0.2);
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
Check("자리 마련: 전투력이 5% 넘게 오를 때만 보드 아이템을 판다", !RecommendationEngine.WorthDisplacing(151, 9000)
    && !RecommendationEngine.WorthDisplacing(null, 9000) && RecommendationEngine.WorthDisplacing(500, 9000));
Check("자리 마련: 이길 확률이 오르는 배치도 예산이 있다", Math.Abs(RecommendationEngine.RoomBudget(1.5, -200, 0.1) - 8) < 1e-9
    && RecommendationEngine.RoomBudget(1.5, -200, null) == 1.5 && RecommendationEngine.RoomBudget(0, 300, null) == 3);
Check("자리 마련: 이득이 뚜렷한 배치만 빠질 아이템을 판다", RecommendationEngine.LeaveIsWorth(1060, 1280, null) && RecommendationEngine.LeaveIsWorth(1000, 990, 0.09)
    && !RecommendationEngine.LeaveIsWorth(1000, 1010, 0.01) && !RecommendationEngine.LeaveIsWorth(null, null, null));
Check("자리 마련: 빠질 것이 목표 빌드 핵심이면 이득이 커야 판다", RecommendationEngine.LeaveCost(1060, 0, false) < 0.5 && RecommendationEngine.LeaveCost(1060, 0, true) == 3);
Check("자리 마련: 보관함에서 못 비우거나 더 아까울 때 빠질 아이템을 판다", BazaarAdvisor.Plugin.RoomPlan.SellLeaving(0.2, null, 7) && BazaarAdvisor.Plugin.RoomPlan.SellLeaving(0.2, 1, 7)
    && !BazaarAdvisor.Plugin.RoomPlan.SellLeaving(0.5, 0.2, 7) && !BazaarAdvisor.Plugin.RoomPlan.SellLeaving(3, null, 2) && !BazaarAdvisor.Plugin.RoomPlan.SellLeaving(null, null, 7));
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
 {"Id":"grow","Type":"EncounterStep","InternalName":"Grow","Localization":{"Title":{"Text":"Grow"}},
  "Abilities":{"0":{"Trigger":{"$type":"TTriggerOnCardSelected"},"Action":{"$type":"TActionPlayerModifyAttribute","AttributeType":"HealthMax","Operation":"Add","Value":{"$type":"TFixedValue","Value":1000},
   "Target":{"$type":"TTargetPlayerAbsolute","TargetMode":"Player"}}}}},
 {"Id":"nap","Type":"EncounterStep","InternalName":"Nap","Localization":{"Title":{"Text":"Nap"}},
  "Abilities":{"0":{"Trigger":{"$type":"TTriggerOnCardSelected"},"Action":{"$type":"TActionPlayerModifyAttribute","AttributeType":"HealthMax","Operation":"Add","Value":{"$type":"TFixedValue","Value":1000},"Duration":{"$type":"TDeterminantDuration","DurationType":"UntilEndOfDay"},
   "Target":{"$type":"TTargetPlayerAbsolute","TargetMode":"Player"}}}}},
 {"Id":"spear","Type":"Item","InternalName":"Spear","StartingTier":"Bronze","Size":"Small","Localization":{"Title":{"Text":"Spear"}},
  "Tiers":{"Bronze":{"Attributes":{"CooldownMax":4000,"DamageAmount":20,"Multicast":1}},"Silver":{"Attributes":{"DamageAmount":200}}},
  "Abilities":{"0":{"Trigger":{"$type":"TTriggerOnCardFired"},"Action":{"$type":"TActionPlayerDamage","Target":{"$type":"TTargetPlayerRelative","TargetMode":"Opponent"}}}}},
 {"Id":"toll","Type":"EncounterStep","InternalName":"Toll","Localization":{"Title":{"Text":"Toll"}},
  "Abilities":{"0":{"Trigger":{"$type":"TTriggerOnCardSelected"},"Action":{"$type":"TActionCardTransform","SpawnContext":{"Groups":[{"Filters":[{"$type":"TSpawnFilterIdList","Ids":["coin"]}]}]},
    "Target":{"$type":"TTargetCardSection","TargetSection":"AbsolutePlayerHandAndStash"}}},
   "3":{"Trigger":{"$type":"TTriggerOnCardSelected"},"Action":{"$type":"TActionCardUpgrade","Target":{"$type":"TTargetCardSection","TargetSection":"AbsolutePlayerHandAndStash"}}}}},
 {"Id":"leave","Type":"EncounterStep","InternalName":"Leave","Localization":{"Title":{"Text":"Leave"}}},
 {"Id":"cult","Type":"EncounterStep","InternalName":"Cult","Localization":{"Title":{"Text":"Cult"}},
  "Abilities":{"0":{"Trigger":{"$type":"TTriggerOnCardSelected"},"Action":{"$type":"TActionAnd","Actions":[
    {"$type":"TActionPlayerModifyAttribute","AttributeType":"Gold","Operation":"Add","Value":{"$type":"TFixedValue","Value":2},"Target":{"$type":"TTargetPlayerAbsolute","TargetMode":"Player"}},
    {"$type":"TActionCardDestroy","TargetCount":null,"Target":{"$type":"TTargetCardSection","TargetSection":"AbsolutePlayerHandAndStash","Conditions":{"$type":"TCardConditionalTier","Tiers":["Legendary"],"IsNot":true}}}]}}}},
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
        Selection = new() { Pick("stash", "EventEncounter"), Pick("candy", "EventEncounter"), Pick("forge", "EncounterStep"), Pick("leave", "EncounterStep"), Pick("riddle", "EncounterStep"), Pick("grow", "EncounterStep"), Pick("nap", "EncounterStep"), Pick("cult", "EncounterStep") },
    };
    var seen = rewards.Analyze(at, new BuildCatalogService().Get("Mak")!).Options.ToDictionary(o => o.Card.TemplateId!);
    Check("이벤트: 전투에 못 쓰는 선물은 팔아 받는 골드로(3개)", seen["stash"].PowerGain is > 0, $"{seen["stash"].PowerGain}");
    Check("이벤트: 팔면 최대 체력 +100 인 것 2개 = 그 체력 값", seen["candy"].PowerGain is >= 100, $"{seen["candy"].PowerGain}");
    Check("이벤트: 하루짜리 최대 체력은 영구의 0.35배(쥘의 카페 휴식)", seen["grow"].PowerGain > 0 && Math.Abs((seen["nap"].PowerGain ?? 0) / (seen["grow"].PowerGain ?? 1) - 0.35) < 0.02, $"{seen["grow"].PowerGain} · {seen["nap"].PowerGain}");
    Check("이벤트: 가진 아이템 1개 × 2골드", seen["forge"].PowerGain is > 0 && string.Join("", seen["forge"].Reasons).Contains("골드 +2"), string.Join("/", seen["forge"].Reasons));
    // "모두 바꾸고 모두 업그레이드"(윙크의 통행료): 업그레이드는 사라질 창이 아니라 바뀐 동전이 받는다 → 보드를 통째로 잃는 손해.
    CardInfo Spear(string id, int socket) => new() { Id = id, TemplateId = "spear", Name = "Spear", InternalName = "Spear", Type = "Item", Tier = "Bronze", Size = "Small", Socket = socket };
    var tolled = rewards.Analyze(new GameSnapshot
    {
        InRun = true, Hero = "Mak", Day = 3, State = "Encounter", Attributes = at.Attributes, Board = new() { Spear("s1", 0), Spear("s2", 1) },
        Selection = new() { Pick("toll", "EncounterStep"), Pick("leave", "EncounterStep") },
    }, new BuildCatalogService().Get("Mak")!).Options.ToDictionary(o => o.Card.TemplateId!);
    Check("이벤트: 보드를 모두 무작위로 바꾸면 업그레이드가 붙어도 손해", tolled["toll"].Score < 0 && tolled["toll"].Rank > tolled["leave"].Rank, $"{tolled["toll"].PowerGain} {string.Join("/", tolled["toll"].Reasons)}");
    at.State = "Loot"; at.SelectionIsFree = true;
    at.Selection = new() { new() { Id = "o-coin", TemplateId = "coin", Name = "Coin", InternalName = "Coin", Type = "Item", Tier = "Bronze", Size = "Small" } };
    var loot = rewards.Analyze(at, new BuildCatalogService().Get("Mak")!).Options.Single();
    Check("전리품: 공짜면 못 쓰는 것도 판 골드만큼 +", loot.PowerGain is > 0 && loot.Score > 0, $"{loot.PowerGain} {string.Join("/", loot.Reasons)}");
    Check("이벤트: 하는 일이 없으면 0", seen["leave"].PowerGain == 0);
    Check("이벤트: 내 아이템을 모두 없애면 골드를 줘도 손해(컬트 가입)", seen["cult"].Score < 0 && seen["cult"].Rank > seen["leave"].Rank && string.Join("", seen["cult"].Reasons).Contains("1개 잃음"), $"{seen["cult"].PowerGain} {string.Join("/", seen["cult"].Reasons)}");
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
Check("구매: 1일차는 승률 쪽을 더 본다", RecommendationEngine.WinBlend(300, -0.1, 1000, 1) < 0 && RecommendationEngine.WinBlend(300, -0.1, 1000, 7) > 0);
Check("구매: 뒤 날짜는 승률이 떨어지는 카드를 전투력만 보고 권하지 않는다", RecommendationEngine.WinBlend(3000, -0.06, 26000, 13) < 0 && RecommendationEngine.WinBlend(4000, -0.06, 26000, 7) > 0);
Check("구매: 전투력은 그대로여도 승률이 오르면 +", RecommendationEngine.WinBlend(0, 0.05, 5000) is > 370 and < 380);
{
    Check("팔아서 사기: 보관 가치 합이 가장 낮은 묶음", RecommendationEngine.FundingPlan(5, new[] { ("a", 4, 0.5), ("b", 2, 0.1), ("c", 8, 3.0), ("d", 4, 0.3) }) is { } fund
        && fund.Sell.OrderBy(x => x).SequenceEqual(new[] { "b", "d" }) && Math.Abs(fund.Cost - 0.4) < 1e-9);
    bool Funds(double score, bool core)
    {
        var bin = new OptionAdvice { Card = new CardInfo { Id = "bin", Name = "Bin", Type = "Item", BuyPrice = 8 }, Score = score, Affordable = false };
        var breath = new OwnedAdvice { Card = new CardInfo { Id = "breath", Name = "Breath", Type = "Item", SellPrice = 4 }, InStash = true, KeepWorth = 0.3 };
        RecommendationEngine.FundBestBuy(new GameSnapshot { Day = 5, State = "Encounter", Attributes = new() { ["Gold"] = 5 } }, new List<OptionAdvice> { bin }, new[] { breath }, n => n, _ => core);
        return bin.SellToBuy.SequenceEqual(new[] { "breath" });
    }
    Check("팔아서 사기: 가는 빌드의 핵심은 3점이 안 돼도 판다", Funds(2.3, true) && !Funds(2.3, false) && !Funds(1.1, true) && Funds(5, false));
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
    // 22판 8일차: 팝 스내퍼 | 철학자의 돌(핵심) | 막자사발 둘 | 하소로(핵심) 둘 | 생명 도관(핵심) 둘 | 납 | 납. 막자사발을 판 돈으로 세 칸짜리를 산다.
    var spread = new string?[] { "pop", "stone", "bowl", "bowl", "calc", "calc", "life", "life", "lead1", "lead2" };
    var looseCost = new Dictionary<string, double> { ["pop"] = 3.9, ["bowl"] = 3, ["lead1"] = 0.7, ["lead2"] = 0.7 };
    Check("팔아서 사기: 흩어진 자리도 몰아서", BazaarAdvisor.Plugin.RoomPlan.WithRoom(spread, _ => true, 3, new[] { "bowl" }, looseCost, 23) is null
        && BazaarAdvisor.Plugin.RoomPlan.WithLooseRoom(spread, _ => true, 3, new[] { "bowl" }, looseCost, 23) is { Count: 2 } gather && gather[0] == "bowl" && gather[1].StartsWith("lead"));
    Check("팔아서 사기: 몰아도 한도를 넘으면 안 판다", BazaarAdvisor.Plugin.RoomPlan.WithLooseRoom(spread, _ => true, 3, new[] { "bowl" }, looseCost, 0.5) is null);
    OptionAdvice Pick(string id, int rank, double score, bool pay = true) => new() { Card = new CardInfo { Id = id, Name = id }, Rank = rank, Score = score, Affordable = pay };
    Check("리롤: 살 확률이 낮아도 골드가 넉넉하면 막지 않는다", !RecommendationEngine.TooPoorToReroll(107, 3, 0.1) && RecommendationEngine.TooPoorToReroll(12, 2, 0.1) && !RecommendationEngine.TooPoorToReroll(23, 2, 0.1) && !RecommendationEngine.TooPoorToReroll(12, 2, 0.4));
    Check("막자사발: 매일 받을 몫이 되파는 값보다 작으면 안 친다", RecommendationEngine.PaidGifts(146, 146, 240) == 0);
    Check("매일 받을 몫이 더 크면 그대로", RecommendationEngine.PaidGifts(400, 400, 240) == 400);
    Check("살 때 한 번 받는 납은 되팔아도 남는다", RecommendationEngine.PaidGifts(200, 0, 60) == 200);
    var fallback = RecommendationEngine.FallbackPicks(new[] { Pick("reg", 3, 2), Pick("bin", 1, 5.7), Pick("wisp", 2, 4.9), Pick("rich", 4, 9, false), Pick("bad", 5, -1) });
    Check("1순위 자리가 없으면 다음 순위: 살 수 있고 점수 있는 것만 순위순", string.Join(",", fallback.Select(f => f.Id)) == "wisp,reg", string.Join(",", fallback));
    Check("자리 마련: 잠긴 칸은 못 쓴다", BazaarAdvisor.Plugin.RoomPlan.Cheapest(new string?[] { "a", null }, i => i == 0, 2, cost, 9) is null);
}
{
    // 원문이 "this gains {ability.1}"처럼 무엇이 오르는지 빼먹은 문장엔 이름을 채우고, 이미 있는 문장은 그대로(거머리 "이 아이템이 25 획득합니다").
    var gainTmp = Path.Combine(Path.GetTempPath(), "advisor-gain.json");
    File.WriteAllText(gainTmp, """
{"5.0.0":[{"Type":"Item","InternalName":"Leeches","StartingTier":"Silver","Size":"Small",
 "Tiers":{"Silver":{"Attributes":{"Custom_0":25},"AbilityIds":["1"],"TooltipIds":[0]}},
 "Abilities":{"1":{"Id":"1","Trigger":{"$type":"TTriggerOnCardPerformedPoison"},"Action":{"$type":"TActionCardModifyAttribute","AttributeType":"DamageAmount","Value":{"$type":"TReferenceValueCardAttribute","AttributeType":"Custom_0"}}}},
 "Localization":{"Title":{"Text":"Leeches"},"Tooltips":[{"Content":{"Text":"When you Poison or Freeze, this gains {ability.1}"}}]}}]}
""");
    var gainDb = new CardDatabase(gainTmp);
    string Leech(string ko) => string.Join(" / ", CardText.Lines(new CardInfo { Name = "Leeches", Type = "Item", Tier = "Silver" }, gainDb, _ => ko));
    Check("효과 문장: 빠진 이름을 채운다", Leech("이 아이템이 {ability.1} 획득합니다") == "이 아이템이 피해 25 획득합니다", Leech("이 아이템이 {ability.1} 획득합니다"));
    Check("효과 문장: 부호 앞에 이름", Leech("이 아이템이 +{ability.1} 획득") == "이 아이템이 피해 +25 획득", Leech("이 아이템이 +{ability.1} 획득"));
    Check("효과 문장: 이름이 있으면 그대로", Leech("이 아이템이 {ability.1} 피해 획득") == "이 아이템이 25 피해 획득", Leech("이 아이템이 {ability.1} 피해 획득"));
}
{
    // 화면이 바뀌면 지난 화면의 계산은 멈춘다(나눠 돌리는 일꾼까지). 안 바뀌면 결과는 그대로.
    var stop = false;
    var ran = 0;
    string Try(Func<int> work)
    {
        try { return BattleSimulator.StopWhen(() => Volatile.Read(ref stop), work).ToString(); }
        catch (OperationCanceledException) { return "멈춤"; }
    }
    BattleResult Empty() => gameSim.Run(Array.Empty<CardInfo>(), Array.Empty<CardInfo>());
    Check("계산 멈춤: 필요한 계산은 끝까지", Try(() => BattleSimulator.Map(Enumerable.Range(0, 50).ToList(), i => { Empty(); return i; }).Sum()) == "1225");
    var halted = Try(() => BattleSimulator.Map(Enumerable.Range(0, 5000).ToList(), i => { Empty(); if (Interlocked.Increment(ref ran) == 20) Volatile.Write(ref stop, true); return i; }).Sum());
    Check("계산 멈춤: 화면이 바뀌면 일꾼도 멈춘다", halted == "멈춤" && ran < 200, $"{halted} {ran}");
    Check("계산 멈춤: 다른 계산엔 번지지 않는다", !BattleSimulator.Stopped && Empty() is not null);
}
{
    // 축소 물약 "적의 최대 체력 10% 감소": 쓸 때마다 줄어든 최대 체력에서 다시 깎고, 다치지 않은 상대는 그만큼 빨리 쓰러진다.
    var cutTmp = Path.Combine(Path.GetTempPath(), "advisor-shrink.json");
    File.WriteAllText(cutTmp, """
{"5.0.0":[{"Type":"Item","InternalName":"Shrinker","StartingTier":"Silver","Size":"Small",
 "Tiers":{"Silver":{"Attributes":{"CooldownMax":5000,"Multicast":1},"AbilityIds":["0"],"TooltipIds":[]}},
 "Abilities":{"0":{"Id":"0","Trigger":{"$type":"TTriggerOnCardFired"},"Action":{"$type":"TActionPlayerModifyAttribute","AttributeType":"HealthMax","Operation":"Subtract",
  "Value":{"$type":"TReferenceValuePlayerAttributeUnscaled","AttributeType":"HealthMax","Target":{"$type":"TTargetPlayerRelative","TargetMode":"Opponent"},"DefaultValue":0.0,"Modifier":{"ModifyMode":"Multiply","Value":{"$type":"TFixedValue","Value":0.1},"ShouldRound":true}},
  "Target":{"$type":"TTargetPlayerRelative","TargetMode":"Opponent"}}}},
 "Localization":{"Title":{"Text":"Shrinker"},"Tooltips":[]}}]}
""");
    var cutSim = new BattleSimulator(new CardDatabase(cutTmp));
    var shrunk = cutSim.Run(new[] { new CardInfo { Name = "Shrinker", Type = "Item", Tier = "Silver", Size = "Small" } }, Array.Empty<CardInfo>(), 12, opponent: new Dictionary<string, int> { ["HealthMax"] = 1000 });
    Check("축소 물약: 줄어든 최대 체력에서 다시 깎는다", shrunk.MaxCuts.Select(c => Math.Round(c.Amount)).SequenceEqual(new[] { 100.0, 90.0 }), string.Join(",", shrunk.MaxCuts));
    Check("축소 물약: 전투력에 친다", shrunk.Power > 100, shrunk.Power.ToString());
}
{
    // 악어의 눈물 "적이 피해를 입을 때마다 피해 증가": 체력 곡선(초 단위)이 있어도 때린 횟수만큼 커진다.
    var tearTmp = Path.Combine(Path.GetTempPath(), "advisor-tears.json");
    File.WriteAllText(tearTmp, """
{"5.0.0":[{"Type":"Item","InternalName":"Tears","StartingTier":"Silver","Size":"Small",
 "Tiers":{"Silver":{"Attributes":{"CooldownMax":5000,"Multicast":1,"DamageAmount":1,"Custom_0":10},"AbilityIds":["0","1"],"TooltipIds":[]}},
 "Abilities":{"0":{"Id":"0","Trigger":{"$type":"TTriggerOnCardFired"},"Action":{"$type":"TActionPlayerDamage","ReferenceValue":null,"Target":{"$type":"TTargetPlayerRelative","TargetMode":"Opponent"}}},
  "1":{"Id":"1","Trigger":{"$type":"TTriggerOnPlayerAttributeChanged","Subject":{"$type":"TTargetPlayerRelative","TargetMode":"Opponent"},"AttributeType":"Health","ChangeType":"Loss"},
   "Action":{"$type":"TActionCardModifyAttribute","Value":{"$type":"TReferenceValueCardAttribute","Target":{"$type":"TTargetCardSelf"},"AttributeType":"Custom_0","DefaultValue":0.0},"AttributeType":"DamageAmount","Operation":"Add","Target":{"$type":"TTargetCardSelf"}}}},
 "Localization":{"Title":{"Text":"Tears"},"Tooltips":[]}},
 {"Type":"Item","InternalName":"Pin","StartingTier":"Silver","Size":"Small",
 "Tiers":{"Silver":{"Attributes":{"CooldownMax":250,"Multicast":1,"DamageAmount":1},"AbilityIds":["0"],"TooltipIds":[]}},
 "Abilities":{"0":{"Id":"0","Trigger":{"$type":"TTriggerOnCardFired"},"Action":{"$type":"TActionPlayerDamage","ReferenceValue":null,"Target":{"$type":"TTargetPlayerRelative","TargetMode":"Opponent"}}}},
 "Localization":{"Title":{"Text":"Pin"},"Tooltips":[]}}]}
""");
    var tearSim = new BattleSimulator(new CardDatabase(tearTmp));
    CardInfo Small(string n) => new() { Name = n, Type = "Item", Tier = "Silver", Size = "Small" };
    double Tears(IReadOnlyList<double>? curve) => tearSim.Run(new[] { Small("Tears"), Small("Pin") }, Array.Empty<CardInfo>(), 6, enemyHealth: curve).DamageByCard.GetValueOrDefault("Tears");
    var (bare, curved) = (Tears(null), Tears(new[] { 1.0, 1.0, 1.0, 1.0, 1.0, 1.0, 1.0 }));
    Check("악어의 눈물: 체력 곡선이 있어도 때린 만큼 커진다", bare > 30 && Math.Abs(bare - curved) < 1e-6, $"{bare} {curved}");
}
{
    // 최대 체력을 늘리는 상대(해먹 …): 상한도 올라야 하고, "최대 체력을 얻을 때"(찻잔 세트) 반응도 걸린다.
    var growTmp = Path.Combine(Path.GetTempPath(), "advisor-grow.json");
    File.WriteAllText(growTmp, """
{"5.0.0":[{"Type":"Item","InternalName":"Grower","StartingTier":"Silver","Size":"Small",
 "Tiers":{"Silver":{"Attributes":{"CooldownMax":2000,"Multicast":1,"Custom_0":30},"AbilityIds":["0"],"TooltipIds":[]}},
 "Abilities":{"0":{"Id":"0","Trigger":{"$type":"TTriggerOnCardFired"},"Action":{"$type":"TActionPlayerModifyAttribute","AttributeType":"HealthMax","Operation":"Add",
  "Value":{"$type":"TReferenceValueCardAttribute","Target":{"$type":"TTargetCardSelf"},"AttributeType":"Custom_0","DefaultValue":0.0},"Target":{"$type":"TTargetPlayerRelative","TargetMode":"Self"}}}},
 "Localization":{"Title":{"Text":"Grower"},"Tooltips":[]}},
 {"Type":"Item","InternalName":"Cup","StartingTier":"Silver","Size":"Small",
 "Tiers":{"Silver":{"Attributes":{"CooldownMax":9000,"Multicast":1,"DamageAmount":1},"AbilityIds":["0","1"],"TooltipIds":[]}},
 "Abilities":{"0":{"Id":"0","Trigger":{"$type":"TTriggerOnCardFired"},"Action":{"$type":"TActionPlayerDamage","ReferenceValue":null,"Target":{"$type":"TTargetPlayerRelative","TargetMode":"Opponent"}}},
  "1":{"Id":"1","Trigger":{"$type":"TTriggerOnPlayerAttributeChanged","Subject":{"$type":"TTargetPlayerRelative","TargetMode":"Self"},"AttributeType":"HealthMax","ChangeType":"Gain"},
   "Action":{"$type":"TActionCardModifyAttribute","Value":{"$type":"TFixedValue","Value":10.0},"AttributeType":"DamageAmount","Operation":"Add","Target":{"$type":"TTargetCardSelf"}}}},
 "Localization":{"Title":{"Text":"Cup"},"Tooltips":[]}},
 {"Type":"Item","InternalName":"Mallet","StartingTier":"Silver","Size":"Small",
 "Tiers":{"Silver":{"Attributes":{"CooldownMax":10000,"Multicast":1,"DamageAmount":150},"AbilityIds":["0"],"TooltipIds":[]}},
 "Abilities":{"0":{"Id":"0","Trigger":{"$type":"TTriggerOnCardFired"},"Action":{"$type":"TActionPlayerDamage","ReferenceValue":null,"Target":{"$type":"TTargetPlayerRelative","TargetMode":"Opponent"}}}},
 "Localization":{"Title":{"Text":"Mallet"},"Tooltips":[]}}]}
""");
    var growSim = new BattleSimulator(new CardDatabase(growTmp));
    CardInfo Grow(string n) => new() { Name = n, Type = "Item", Tier = "Silver", Size = "Small" };
    var cup = growSim.Run(new[] { Grow("Grower"), Grow("Cup") }, Array.Empty<CardInfo>(), 9.5).DamageByCard.GetValueOrDefault("Cup");
    Check("최대 체력을 얻을 때 반응", Math.Abs(cup - 41) < 1e-6, cup.ToString());
    var meGrow = new GameSnapshot { State = "PVPCombat", Day = 3, Attributes = new() { ["HealthMax"] = 1000, ["Health"] = 1000 } };
    meGrow.Board.Add(Grow("Mallet"));
    var foeGrow = new OpponentInfo { Name = "x", Attributes = new() { ["HealthMax"] = 100, ["Health"] = 100 } };
    foeGrow.Board.Add(Grow("Grower"));
    var slow = FightForecast.Predict(growSim, meGrow, foeGrow)?.MyKill;
    Check("늘어난 최대 체력만큼 더 버틴다", slow is > 11, slow?.ToString());
    // 같은 초에 끝나는 접전도 누가 먼저인지 가른다: 체력 100 과 140 은 둘 다 10초째 한 방(150)에 쓰러지지만 시각이 다르다.
    double? Fell(int hp)
    {
        var foe = new OpponentInfo { Name = "y", Attributes = new() { ["HealthMax"] = hp, ["Health"] = hp } };
        foe.Board.Add(Grow("Cup"));
        return FightForecast.Predict(growSim, meGrow, foe)?.MyKill;
    }
    Check("쓰러지는 시각을 1초보다 잘게", Fell(100) < Fell(140) && Fell(140) <= 10, $"{Fell(100)} {Fell(140)}");
}
{
    (CardInfo, double, double) L(string n, double v, double p) => (new CardInfo { Name = n }, v, p);
    Check("전리품 둘째: 가장 좋은 것 빼고 확률 높은 것, 같으면 전투력", RecommendationEngine.NextLikely(new[] { L("best", 90, 0.1), L("a", 50, 0.1), L("b", 5, 0.3), L("c", 9, 0.3) })?.Card.Name == "c"
        && RecommendationEngine.NextLikely(new[] { L("only", 9, 1) }) is null);
    (CardInfo, double, double) K(string n, string type, double v) => (new CardInfo { Name = n, Type = type }, v, 0.1);
    Check("전리품 둘째: 확률이 같으면 첫째와 다른 종류", RecommendationEngine.NextLikely(new[] { K("s1", "Skill", 150), K("s2", "Skill", 150), K("item", "Item", 40) })?.Card.Name == "item");
}
{
    OptionAdvice Opt(string n, int rank, double score, bool can = true) => new() { Card = new CardInfo { Name = n, Type = "Item" }, Rank = rank, Score = score, Affordable = can };
    string Order(OptionAdvice[] all, params double?[] chance)
    {
        var by = new Dictionary<CardInfo, double>(ReferenceEqualityComparer.Instance);
        for (var i = 0; i < chance.Length; i++)
            if (chance[i] is { } c)
                by[all[i].Card] = c;
        RecommendationEngine.PreferByOdds(all, new WinOdds(0.5, 40, by));
        return string.Concat(all.OrderBy(o => o.Rank).Select(o => o.Card.Name));
    }
    OptionAdvice[] Abc() => new[] { Opt("a", 1, 9), Opt("b", 2, 5), Opt("c", 3, 3) };
    Check("승률 1위를 1순위로, 나머지는 한 칸씩", Order(Abc(), 0.60, 0.61, 0.70) == "cab", Order(Abc(), 0.60, 0.61, 0.70));
    var moved = Abc();
    moved[0].Verdict = OptionVerdict.Best;
    moved[2].Verdict = OptionVerdict.Good;
    Order(moved, 0.60, 0.61, 0.70);
    Check("승률로 바뀌면 추천 표시도 옮긴다", moved[2].Verdict == OptionVerdict.Best && moved[0].Verdict == OptionVerdict.Good);
    Check("승률 차이가 작으면 그대로", Order(Abc(), 0.60, 0.604, 0.60) == "abc");
    Check("1순위 승률을 모르면 그대로", Order(Abc(), null, 0.9, 0.9) == "abc");
    Check("못 사거나 0점이면 안 올린다", Order(new[] { Opt("a", 1, 9), Opt("b", 2, 5, false), Opt("c", 3, 0) }, 0.6, 0.9, 0.9) == "abc");
}
{
    var pick = System.Text.Json.JsonSerializer.Deserialize<GameSnapshot>("{\"inRun\":false,\"atMenu\":true,\"hero\":\"Karnok\",\"heroName\":\"카르녹\"}")!;
    Check("첫 화면에서 고른 캐릭터", pick is { AtMenu: true, InRun: false, Hero: "Karnok", HeroLabel: "카르녹" });
    var old = System.Text.Json.JsonSerializer.Deserialize<GameSnapshot>("{\"inRun\":true,\"hero\":\"Mak\"}")!;
    Check("옛 플러그인은 영어 이름으로", old is { AtMenu: false, HeroLabel: "Mak" });
}
{
    // 판 이어 하기: 메뉴에서 시작 → 판 → 메뉴를 정한 수만큼.
    var none = BazaarAdvisor.Plugin.RunLoop.Act.None;
    var press = BazaarAdvisor.Plugin.RunLoop.Act.PressPlay;
    var auto = BazaarAdvisor.Plugin.RunLoop.Act.BeginAuto;
    var loop = new BazaarAdvisor.Plugin.RunLoop();
    BazaarAdvisor.Plugin.RunLoop.Act Menu(float t, int errors = 0, bool tournament = false) => loop.Tick(t, true, false, false, false, tournament, errors);
    BazaarAdvisor.Plugin.RunLoop.Act InRun(float t, bool on) => loop.Tick(t, false, true, true, on, false, 0);
    Check("판 이어 하기: 요청이 없으면 아무것도 안 누른다", Menu(0) == none && Menu(100) == none && InRun(200, false) == none);
    loop.Request(2, 0, 0);
    Check("판 이어 하기: 메뉴가 뜨고 잠시 뒤 시작, 판에 들어가면 자동 진행", Menu(1) == none && Menu(7) == press && Menu(8) == none && InRun(15, false) == auto && InRun(16, true) == none);
    Check("판 이어 하기: 끝나면 다음 판, 정한 수를 채우면 끝", Menu(900) == none && loop is { Done: 1, Active: true } && Menu(901) == none && Menu(907) == press && InRun(920, false) == auto
        && Menu(1800) == none && loop is { Done: 2, Active: false } && Menu(1900) == none);
    loop.Request(3, 0, 0);
    Check("판 이어 하기: 하던 판이 첫 판, 자동 진행을 멈추면 남은 판도 취소", InRun(1, false) == auto && InRun(2, true) == none && InRun(3, false) == none && !loop.Active && Menu(50) == none);
    loop.Request(1, 0, 0);
    var presses = Enumerable.Range(0, 170).Count(t => Menu(t) == press);
    Check("판 이어 하기: 시작은 많아야 세 번", presses == 3 && !loop.Active);
    loop.Request(1, 0, 4);
    Check("판 이어 하기: 서버가 거절하면 멈춘다", Menu(1, 4) == none && Menu(7, 4) == press && Menu(9, 5) == none && !loop.Active);
    loop.Request(1, 0, 0);
    Check("판 이어 하기: 토너먼트는 시작하지 않는다", Menu(1, 0, true) == none && Menu(7, 0, true) == none && !loop.Active);
}
Console.WriteLine("화면 언어");
{
    var english = BazaarAdvisor.Lang.Load("en")!;
    static string[] Holes(string s) => System.Text.RegularExpressions.Regex.Matches(s, @"\{\d+[^}]*\}").Select(m => m.Value).Distinct().ToArray();
    var wrong = english.Where(p => p.Value.Length == 0 || Holes(p.Value).Except(Holes(p.Key)).Any()).Select(p => p.Key).ToList();
    Check("영어: 끼워 넣는 값이 원문과 맞음", english.Count > 900 && wrong.Count == 0, string.Join(" | ", wrong.Take(5)));
    // 코드가 글을 견주는 곳: 원문에 이 말이 있는 글은 번역에도 그 번역이 있고, 없는 글에는 없어야 추천 · 버튼이 언어와 상관없이 같다.
    var marks = new[] { "팔기 추천: ", "사지 마세요", "팔면 같은 크기 무작위 아이템으로 바뀜", "팔면 영구히 ", " 획득(" };
    var english2 = new Dictionary<string, string> { [" 획득("] = " gained (" };
    var broken = marks.SelectMany(m => english.Where(p => p.Key.Length < 200 && p.Key.Contains(m, StringComparison.Ordinal) != p.Value.Contains(english2.GetValueOrDefault(m) ?? english[m], StringComparison.Ordinal)).Select(p => m + "→" + p.Key)).ToList();
    Check("영어: 견주는 말이 번역에서도 통함", broken.Count == 0, string.Join(" | ", broken.Take(8)));
    Check("영어: 첫머리로 가리는 말", english.Where(p => p.Key.StartsWith("배치 · ")).All(p => p.Value.StartsWith(english["배치 · "]))
        && english.Where(p => p.Key.StartsWith("골드 부족")).All(p => p.Value.StartsWith(english["골드 부족"]))
        && english.Where(p => p.Key.StartsWith("이김")).All(p => p.Value.StartsWith(english["이김"]))
        && english.Where(p => p.Key.StartsWith("질 위험")).All(p => p.Value.StartsWith(english["질"]))
        && english["↓ 보관함으로"].Contains(english["보관함"]) && english["보관함 → {0}번째"].Contains(english["보관함"]) && !english["→ {0}번째"].Contains(english["보관함"]));
    BazaarAdvisor.Lang.Use("en");
    Check("영어로 바꾸면 값을 끼워 넣는다", BazaarAdvisor.Lang.F($"{3}승 {1}패") == "3W 1L" && BazaarAdvisor.Lang.T("일반§설정 탭") == "General" && BazaarAdvisor.Lang.T("번역 없는 글") == "번역 없는 글");
    BazaarAdvisor.Lang.Use("ko-KR");
    Check("한국어는 원문 그대로", BazaarAdvisor.Lang.F($"{3}승 {1}패") == "3승 1패" && BazaarAdvisor.Lang.T("일반§설정 탭") == "일반");
}
Console.WriteLine($"{passed} passed, {failures} failed");
return failures == 0 ? 0 : 1;

/// <summary>테스트용 번역 DB(해시 → 번역문).</summary>
internal sealed class DictionarySource(Dictionary<string, string> pairs) : ITranslationSource
{
    public string? Find(string hash) => pairs.TryGetValue(hash, out var text) ? text : null;
    public void Dispose() { }
}
