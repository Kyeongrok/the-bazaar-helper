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
Console.WriteLine($"{passed} passed, {failures} failed");
return failures == 0 ? 0 : 1;

/// <summary>테스트용 번역 DB(해시 → 번역문).</summary>
internal sealed class DictionarySource(Dictionary<string, string> pairs) : ITranslationSource
{
    public string? Find(string hash) => pairs.TryGetValue(hash, out var text) ? text : null;
    public void Dispose() { }
}
