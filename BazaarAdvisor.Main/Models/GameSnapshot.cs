using System.Text.Json.Serialization;

namespace BazaarAdvisor.Main.Models;

/// <summary>
/// 게임 안 플러그인(BazaarAdvisor.Plugin)이 state.json으로 내보낸 현재 런 상태.
/// 필드 이름은 플러그인의 StateSerializer와 맞춘다.
/// </summary>
public sealed class GameSnapshot
{
    [JsonPropertyName("schema")] public int Schema { get; set; }
    [JsonPropertyName("inRun")] public bool InRun { get; set; }
    [JsonPropertyName("hero")] public string? Hero { get; set; }

    /// <summary>런이 없는 첫 화면. 이때 Hero 는 고른 캐릭터다. 옛 플러그인이면 false.</summary>
    [JsonPropertyName("atMenu")] public bool AtMenu { get; set; }

    /// <summary>게임 화면의 캐릭터 이름(예: "마크"). 옛 플러그인이면 비어 있다.</summary>
    [JsonPropertyName("heroName")] public string? HeroName { get; set; }

    [JsonIgnore] public string HeroLabel => string.IsNullOrEmpty(HeroName) ? Hero ?? "" : HeroName!;

    [JsonPropertyName("day")] public int Day { get; set; }
    [JsonPropertyName("hour")] public int Hour { get; set; }
    [JsonPropertyName("victories")] public int Victories { get; set; }
    [JsonPropertyName("losses")] public int Losses { get; set; }
    [JsonPropertyName("attributes"), JsonConverter(typeof(SharedAttributesConverter))] public Dictionary<string, int> Attributes { get; set; } = new();
    [JsonPropertyName("board")] public List<CardInfo> Board { get; set; } = new();
    [JsonPropertyName("stash")] public List<CardInfo> Stash { get; set; } = new();

    /// <summary>열린 보드 칸 번호(레벨에 따라 늘어남). 옛 플러그인이면 비어 있다.</summary>
    [JsonPropertyName("unlockedSockets")] public List<int> UnlockedSockets { get; set; } = new();

    /// <summary>쓸 수 있는 보드 칸 수. 플러그인이 안 보내 주면 Lv1은 4칸(3~6번), 그 밖은 10칸으로 본다.</summary>
    [JsonIgnore] public int BoardSlots => EffectiveSockets.Count;

    /// <summary>열린 칸 번호. 모르면 레벨로 어림한다.</summary>
    [JsonIgnore]
    public IReadOnlyList<int> EffectiveSockets =>
        Unlocked() is { Count: > 0 } open ? open
        : InRun && Level <= 1 && Board.All(c => c.Socket is null or (>= 3 and <= 6)) ? new[] { 3, 4, 5, 6 }
        : InRun && Level == 2 && Board.All(c => c.Socket is null or (>= 2 and <= 7)) ? new[] { 2, 3, 4, 5, 6, 7 }
        : Enumerable.Range(0, 10).ToList();

    /// <summary>
    /// 플러그인은 칸마다 열림 여부(0/1) 10개를 보낸다(예: Lv2 = [0,0,1,1,1,1,1,1,0,0] → 2~7번 6칸).
    /// 칸 번호 목록으로 오는 경우도 받아 준다.
    /// </summary>
    private List<int> Unlocked() =>
        UnlockedSockets.Count == 10 && UnlockedSockets.All(v => v is 0 or 1)
            ? Enumerable.Range(0, 10).Where(i => UnlockedSockets[i] == 1).ToList()
            : UnlockedSockets.Where(v => v is >= 0 and <= 9).Distinct().OrderBy(v => v).ToList();
    [JsonPropertyName("skills")] public List<CardInfo> Skills { get; set; } = new();

    /// <summary>ERunState 이름: Choice, Combat, Encounter, EndRunDefeat, EndRunVictory, LevelUp, Loot, NewRun, Pedestal, PVPCombat, Shutdown.</summary>
    [JsonPropertyName("state")] public string? State { get; set; }
    [JsonPropertyName("encounterId")] public string? EncounterId { get; set; }
    [JsonPropertyName("rerollCost")] public int? RerollCost { get; set; }
    [JsonPropertyName("rerollsRemaining")] public int? RerollsRemaining { get; set; }
    [JsonPropertyName("canSelectMultiple")] public bool CanSelectMultiple { get; set; }
    [JsonPropertyName("selectionIsFree")] public bool SelectionIsFree { get; set; }
    [JsonPropertyName("canExit")] public bool CanExit { get; set; }

    /// <summary>지금 고를 수 있는 카드(상점 아이템, 레벨업 스킬, 이벤트/상인 선택지 등).</summary>
    [JsonPropertyName("selection")] public List<CardInfo> Selection { get; set; } = new();

    /// <summary>최근에 플러그인이 대신 고른 카드(InstanceId → auto · key). 여기 없으면 직접 고른 것, null 이면 옛 플러그인이라 모른다.</summary>
    [JsonPropertyName("pickedBy")] public Dictionary<string, string>? PickedBy { get; set; }

    /// <summary>자동 진행 중인지(옛 플러그인이면 null).</summary>
    [JsonPropertyName("autoOn")] public bool? AutoOn { get; set; }

    /// <summary>전투 중 / 전투 직후(결과 화면).</summary>
    [JsonPropertyName("inCombat")] public bool InCombat { get; set; }
    [JsonPropertyName("inPostCombat")] public bool InPostCombat { get; set; }

    /// <summary>지금(또는 방금) 싸운 상대. 옛 플러그인이면 null.</summary>
    [JsonPropertyName("opponent")] public OpponentInfo? Opponent { get; set; }

    public int Gold => Attribute("Gold");
    public int Level => Attribute("Level");
    public int Health => Attribute("Health");
    public int HealthMax => Attribute("HealthMax");
    public int Income => Attribute("Income");

    public int Attribute(string name) => Attributes.TryGetValue(name, out var v) ? v : 0;

    /// <summary>
    /// 보드 · 보관함 목록만 새로 만든 얕은 복사(카드는 같은 객체). 계산이 카드를 넣고 빼 볼 때 쓴다: 화면 · 다른 계산이 같은 스냅샷을 동시에 읽는다.
    /// </summary>
    public GameSnapshot WithOwnLists()
    {
        var copy = (GameSnapshot)MemberwiseClone();
        copy.Board = Board.ToList();
        copy.Stash = Stash.ToList();
        return copy;
    }
}

public sealed class OpponentInfo
{
    [JsonPropertyName("name"), JsonConverter(typeof(SharedStringConverter))] public string? Name { get; set; }
    [JsonPropertyName("level")] public int? Level { get; set; }
    [JsonPropertyName("hero")] public string? Hero { get; set; }
    [JsonPropertyName("attributes"), JsonConverter(typeof(SharedAttributesConverter))] public Dictionary<string, int> Attributes { get; set; } = new();
    [JsonPropertyName("board")] public List<CardInfo> Board { get; set; } = new();
    [JsonPropertyName("skills")] public List<CardInfo> Skills { get; set; } = new();

    [JsonIgnore] public int HealthMax => Attributes.TryGetValue("HealthMax", out var v) ? v : 0;
}

public sealed class CardInfo
{
    [JsonPropertyName("id")] public string? Id { get; set; }
    [JsonPropertyName("templateId"), JsonConverter(typeof(SharedStringConverter))] public string? TemplateId { get; set; }
    [JsonPropertyName("name"), JsonConverter(typeof(SharedStringConverter))] public string? Name { get; set; }
    [JsonPropertyName("internalName"), JsonConverter(typeof(SharedStringConverter))] public string? InternalName { get; set; }

    /// <summary>카드 그림 키(Addressables 주소). 플러그인이 images\&lt;ArtKey&gt;.png로 저장한다.</summary>
    [JsonPropertyName("artKey"), JsonConverter(typeof(SharedStringConverter))] public string? ArtKey { get; set; }

    /// <summary>ECardType 이름: Item, Skill, CombatEncounter, EncounterStep, EventEncounter, PedestalEncounter, PvpEncounter...</summary>
    [JsonPropertyName("type"), JsonConverter(typeof(SharedStringConverter))] public string? Type { get; set; }
    [JsonPropertyName("tier"), JsonConverter(typeof(SharedStringConverter))] public string? Tier { get; set; }
    [JsonPropertyName("size"), JsonConverter(typeof(SharedStringConverter))] public string? Size { get; set; }
    [JsonPropertyName("socket")] public int? Socket { get; set; }
    [JsonPropertyName("section"), JsonConverter(typeof(SharedStringConverter))] public string? Section { get; set; }
    [JsonPropertyName("enchantment"), JsonConverter(typeof(SharedStringConverter))] public string? Enchantment { get; set; }
    [JsonPropertyName("buyPrice")] public int? BuyPrice { get; set; }
    [JsonPropertyName("sellPrice")] public int? SellPrice { get; set; }
    [JsonPropertyName("heroes"), JsonConverter(typeof(SharedListConverter))] public List<string> Heroes { get; set; } = new();
    [JsonPropertyName("tags"), JsonConverter(typeof(SharedListConverter))] public List<string> Tags { get; set; } = new();

    /// <summary>카드의 지금 능력치(퀘스트 진행 Quest_1… 포함). 옛 플러그인이면 비어 있다.</summary>
    [JsonPropertyName("attributes"), JsonConverter(typeof(SharedAttributesConverter))] public Dictionary<string, int> Attributes { get; set; } = new();

    /// <summary>
    /// 런 중 얻은 영구 강화(게임 수치 − 지금 자리에서 시뮬레이터가 계산한 수치). BattleSimulator.Calibrate 가 채운다.
    /// 자리 때문에 받는 효과(옆 카드 오라)는 빠져 있어 카드를 옮겨도 그대로 쓸 수 있다.
    /// </summary>
    [JsonIgnore] public Dictionary<string, double>? LiveBonus { get; set; }

    /// <summary>
    /// 이 카드에 새로 붙여 보는 종류(셀카 · 신비한 수정 …). 솥처럼 보드의 종류를 베끼는 카드는 Tags 에 남의 종류가 섞여 있어
    /// 시뮬이 Tags 를 버리므로, 제 몫으로 붙은 것은 따로 알려 준다.
    /// </summary>
    [JsonIgnore] public List<string>? AddedTypes { get; set; }

    /// <summary>화면에 보여 줄 이름. 로컬라이즈 제목이 없으면 내부 이름.</summary>
    [JsonIgnore]
    public string DisplayName => !string.IsNullOrWhiteSpace(Name) ? Name! : InternalName ?? Lang.T("(이름 없음)");

    [JsonIgnore] public bool IsItem => Type == "Item";
    [JsonIgnore] public bool IsSkill => Type == "Skill";
    [JsonIgnore] public bool IsEncounter => Type is not null && Type.Contains("Encounter");
}
