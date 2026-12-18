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
    [JsonPropertyName("day")] public int Day { get; set; }
    [JsonPropertyName("hour")] public int Hour { get; set; }
    [JsonPropertyName("victories")] public int Victories { get; set; }
    [JsonPropertyName("losses")] public int Losses { get; set; }
    [JsonPropertyName("attributes")] public Dictionary<string, int> Attributes { get; set; } = new();
    [JsonPropertyName("board")] public List<CardInfo> Board { get; set; } = new();
    [JsonPropertyName("stash")] public List<CardInfo> Stash { get; set; } = new();

    /// <summary>열린 보드 칸 번호(레벨에 따라 늘어남). 옛 플러그인이면 비어 있다.</summary>
    [JsonPropertyName("unlockedSockets")] public List<int> UnlockedSockets { get; set; } = new();

    /// <summary>쓸 수 있는 보드 칸 수. 플러그인이 안 보내 주면 Lv1은 4칸(3~6번), 그 밖은 10칸으로 본다.</summary>
    [JsonIgnore] public int BoardSlots => EffectiveSockets.Count;

    /// <summary>열린 칸 번호. 모르면 레벨로 어림한다.</summary>
    [JsonIgnore]
    public IReadOnlyList<int> EffectiveSockets =>
        UnlockedSockets.Count > 0 ? UnlockedSockets
        : InRun && Level <= 1 && Board.All(c => c.Socket is null or (>= 3 and <= 6)) ? new[] { 3, 4, 5, 6 }
        : Enumerable.Range(0, 10).ToList();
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
}

public sealed class OpponentInfo
{
    [JsonPropertyName("name")] public string? Name { get; set; }
    [JsonPropertyName("level")] public int? Level { get; set; }
    [JsonPropertyName("hero")] public string? Hero { get; set; }
    [JsonPropertyName("attributes")] public Dictionary<string, int> Attributes { get; set; } = new();
    [JsonPropertyName("board")] public List<CardInfo> Board { get; set; } = new();
    [JsonPropertyName("skills")] public List<CardInfo> Skills { get; set; } = new();

    [JsonIgnore] public int HealthMax => Attributes.TryGetValue("HealthMax", out var v) ? v : 0;
}

public sealed class CardInfo
{
    [JsonPropertyName("id")] public string? Id { get; set; }
    [JsonPropertyName("templateId")] public string? TemplateId { get; set; }
    [JsonPropertyName("name")] public string? Name { get; set; }
    [JsonPropertyName("internalName")] public string? InternalName { get; set; }

    /// <summary>카드 그림 키(Addressables 주소). 플러그인이 images\&lt;ArtKey&gt;.png로 저장한다.</summary>
    [JsonPropertyName("artKey")] public string? ArtKey { get; set; }

    /// <summary>ECardType 이름: Item, Skill, CombatEncounter, EncounterStep, EventEncounter, PedestalEncounter, PvpEncounter...</summary>
    [JsonPropertyName("type")] public string? Type { get; set; }
    [JsonPropertyName("tier")] public string? Tier { get; set; }
    [JsonPropertyName("size")] public string? Size { get; set; }
    [JsonPropertyName("socket")] public int? Socket { get; set; }
    [JsonPropertyName("section")] public string? Section { get; set; }
    [JsonPropertyName("enchantment")] public string? Enchantment { get; set; }
    [JsonPropertyName("buyPrice")] public int? BuyPrice { get; set; }
    [JsonPropertyName("sellPrice")] public int? SellPrice { get; set; }
    [JsonPropertyName("heroes")] public List<string> Heroes { get; set; } = new();
    [JsonPropertyName("tags")] public List<string> Tags { get; set; } = new();

    /// <summary>화면에 보여 줄 이름. 로컬라이즈 제목이 없으면 내부 이름.</summary>
    [JsonIgnore]
    public string DisplayName => !string.IsNullOrWhiteSpace(Name) ? Name! : InternalName ?? "(이름 없음)";

    [JsonIgnore] public bool IsItem => Type == "Item";
    [JsonIgnore] public bool IsSkill => Type == "Skill";
    [JsonIgnore] public bool IsEncounter => Type is not null && Type.Contains("Encounter");
}
