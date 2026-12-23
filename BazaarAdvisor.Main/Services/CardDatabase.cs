using BazaarAdvisor.Main.Models;
using System.IO;
using System.Text.Json;

namespace BazaarAdvisor.Main.Services;

/// <summary>카드 이름으로 찾은 카드 정보(그림 키, 티어·인챈트별 수치 등).</summary>
public sealed record CardEntry(string Name, string Type, string? ArtKey, string? StartingTier, string? Size)
{
    /// <summary>티어 → 수치(CooldownMax, DamageAmount, PoisonApplyAmount …). 낮은 티어 값을 이어받아 누적해 둔다.</summary>
    /// <summary>
    /// 등급마다 실제로 쓰는 능력 · 오라 번호(Tiers.&lt;등급&gt;.AbilityIds · AuraIds, 없으면 아래 등급 것을 이어받음).
    /// 사냥용 소총은 "격노하면 피해 ×2/×3/×4" 를 등급마다 하나씩만 쓰는데, 예전엔 셋 다 걸어 격노마다 ×9.
    /// </summary>
    public IReadOnlyDictionary<string, (IReadOnlySet<string>? Abilities, IReadOnlySet<string>? Auras)> TierIds { get; init; } =
        new Dictionary<string, (IReadOnlySet<string>?, IReadOnlySet<string>?)>();

    public IReadOnlyDictionary<string, IReadOnlyDictionary<string, double>> Tiers { get; init; } =
        new Dictionary<string, IReadOnlyDictionary<string, double>>();

    /// <summary>인챈트 → 더해지는 수치(Heavy → SlowAmount 등).</summary>
    public IReadOnlyDictionary<string, IReadOnlyDictionary<string, double>> Enchantments { get; init; } =
        new Dictionary<string, IReadOnlyDictionary<string, double>>();

    /// <summary>그 티어(없으면 가장 가까운 아래 티어)와 인챈트를 합친 수치.</summary>
    public Dictionary<string, double> Attributes(string? tier, string? enchantment)
    {
        var result = new Dictionary<string, double>();
        IReadOnlyDictionary<string, double>? found = null;
        foreach (var name in TierOrder)
        {
            if (Tiers.TryGetValue(name, out var attrs))
                found = attrs;
            if (name == tier)
                break;
        }
        if (found is not null)
        {
            foreach (var (k, v) in found)
                result[k] = v;
        }
        if (enchantment is not null && Enchantments.TryGetValue(enchantment, out var extra))
        {
            foreach (var (k, v) in extra)
                result[k] = v;
        }
        return result;
    }

    internal static readonly string[] TierOrder = { "Bronze", "Silver", "Gold", "Diamond", "Legendary" };

    /// <summary>카드 설명 문장(영어 원문, "Deal {ability.0} Damage" 처럼 자리표시자 포함).</summary>
    public IReadOnlyList<string> Tooltips { get; init; } = Array.Empty<string>();

    /// <summary>게임 데이터 원본: 능력(Abilities)·지속 효과(Auras)·태그. 전투 시뮬레이션(BattleSimulator)이 읽는다.</summary>
    public System.Text.Json.JsonElement? Abilities { get; init; }
    public System.Text.Json.JsonElement? Auras { get; init; }
    public System.Text.Json.JsonElement? EnchantmentData { get; init; }
    public IReadOnlyList<string> AllTags { get; init; } = Array.Empty<string>();

    /// <summary>보이는 종류 태그만(숨은 태그 빼고). "다른 아이템의 서로 다른 종류 수"(지게차 …)에 쓴다.</summary>
    public IReadOnlyList<string> Tags { get; init; } = Array.Empty<string>();

    /// <summary>게임 카드 Id(조건 "이 카드가 아닌 것" 등에 쓰인다).</summary>
    public string? Id { get; init; }

    /// <summary>이벤트·상인이 내놓을 수 있는 것(SelectionContext 원본).</summary>
    public JsonElement? SelectionContext { get; init; }

    /// <summary>받침대(Pedestal) 조우: 하는 일(업그레이드·인챈트)과 고를 수 있는 아이템 조건 원본.</summary>
    public JsonElement? Behavior { get; init; }

    /// <summary>아이템 퀘스트(Quests 원본): 그룹마다 고를 수 있는 항목들, 항목마다 진행 속성(Quest_N)·목표·보상.</summary>
    public JsonElement? Quests { get; init; }
    public JsonElement? SelectionCriteria { get; init; }

    /// <summary>이 카드를 쓸 수 있는 영웅(Common = 모두).</summary>
    public IReadOnlyList<string> Heroes { get; init; } = Array.Empty<string>();

    /// <summary>전투 조우 카드면 그 상대(몬스터) 데이터 Id.</summary>
    public string? MonsterId { get; init; }

    /// <summary>NPC 전투 조우의 보상(RewardCombatGold · RewardCombatXp): 다이아몬드 5G · 경험치 4, 브론즈 2G · 경험치 3 …</summary>
    public int RewardGold { get; init; }
    public int RewardXp { get; init; }

    /// <summary>고르기만 해도 받는 경험치 중 보통(1)보다 많은 몫(ExperienceAwardUponSelection: Study 2 → 1).</summary>
    public int ExtraSelectXp { get; init; }

    /// <summary>"ability.0" / "aura.2" → 그 능력이 쓰는 수치와 발동 조건.</summary>
    public IReadOnlyDictionary<string, CardEffect> Effects { get; init; } = new Dictionary<string, CardEffect>();
}

/// <summary>
/// 카드 능력 하나. 설명 문장의 {ability.N} 자리에 들어갈 값을 찾는 데 쓴다.
/// </summary>
/// <param name="Attribute">값이 들어 있는 카드 속성(DamageAmount, Custom_0 …). 없으면 Fixed를 쓴다.</param>
/// <param name="Fixed">고정 값(속성 대신).</param>
/// <param name="TargetsAttribute">{ability.N.targets}에 들어갈 대상 수 속성.</param>
/// <param name="IsTime">값이 밀리초(빙결·감속·가속·충전)라서 초로 바꿔 보여야 하는지.</param>
/// <param name="PerformedTrigger">"내가 독/빙결/…을 할 때" 발동하면 그 종류(Poison, Freeze …), 아니면 null.</param>
/// <param name="ModifiesAttribute">자기 카드의 어떤 속성을 올리는지(DamageAmount 등). 아니면 null.</param>
public sealed record CardEffect(
    string? Attribute, double? Fixed, string? TargetsAttribute, bool IsTime,
    string? PerformedTrigger, string? ModifiesAttribute, bool OnFire = false)
{
    /// <summary>{aura.N.mod}: 값에 곱하는 계수(예: "무기 하나당 +5%"의 5)가 든 속성 또는 고정 값.</summary>
    public string? ModAttribute { get; init; }
    public double? ModFixed { get; init; }

    /// <summary>값이 카드 개수에 따라 달라짐(예: 무기 수 × 계수). 보드 없이는 정확한 값을 모른다.</summary>
    public bool PerCount { get; init; }
}

/// <summary>NPC 상대: 체력, 레벨, 보드 아이템과 스킬(게임 카드 Id·티어·인챈트).</summary>
public sealed record Monster(string Name, int HealthMax, int Level, IReadOnlyList<CardInfo> Items, IReadOnlyList<CardInfo> Skills);

public interface ICardDatabase
{
    /// <summary>영어 카드 이름(가이드에 적힌 이름)으로 찾는다. 대소문자·기호는 무시.</summary>
    CardEntry? Find(string? name);

    /// <summary>카드 템플릿 Id로 찾는다.</summary>
    CardEntry? FindById(string? id) => null;

    /// <summary>모든 카드(Id가 있는 것).</summary>
    IEnumerable<CardEntry> All => Array.Empty<CardEntry>();

    /// <summary>몬스터(NPC 상대) 데이터. 전투 조우 카드의 MonsterId로 찾는다.</summary>
    Monster? FindMonster(string? id) => null;

    int Count { get; }
}

/// <summary>
/// 게임이 받아 둔 전체 카드 DB(LocalLow\...\prod\cache\cards.json, 약 20MB)에서
/// 이름 → ArtKey 표를 만든다. 빌드 가이드 화면처럼 아직 게임에서 본 적 없는 카드의 그림을 요청할 때 쓴다.
/// </summary>
public sealed partial class CardDatabase : ICardDatabase
{
    private readonly Dictionary<string, CardEntry> _byName = new();
    private readonly Dictionary<string, CardEntry> _byId = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, Monster> _monsters = new(StringComparer.OrdinalIgnoreCase);

    public IEnumerable<CardEntry> All => _byId.Values;

    public CardEntry? FindById(string? id) => id is not null && _byId.TryGetValue(id, out var e) ? e : null;

    public Monster? FindMonster(string? id) => id is not null && _monsters.TryGetValue(id, out var m) ? m : null;

    /// <summary>게임의 현재 카드 데이터(GameData.db)를 먼저 읽고, 없으면 옛 cards.json을 읽는다.
    /// cards.json은 게임이 더 이상 갱신하지 않아 오래된 카드만 들어 있을 수 있다.</summary>
    public CardDatabase()
    {
        try
        {
            var loaded = false;
            if (File.Exists(GamePaths.GameDataDb))
                LoadDatabase(GamePaths.GameDataDb, ref loaded);
            if (loaded)
                return;
        }
        catch
        {
            _byName.Clear();
        }
        try
        {
            if (File.Exists(GamePaths.CardsJson))
            {
                using var stream = File.OpenRead(GamePaths.CardsJson);
                Load(stream);
            }
        }
        catch
        {
        }
    }


    public CardDatabase(string cardsJsonPath)
    {
        try
        {
            if (File.Exists(cardsJsonPath))
            {
                using var stream = File.OpenRead(cardsJsonPath);
                Load(stream);
            }
        }
        catch
        {
            // 게임을 한 번도 안 켰거나 파일 형식이 바뀌었으면 그림 없이 동작한다.
        }
    }

    /// <summary>GameData.db 읽기(SQLite). 테스트 빌드에는 없다.</summary>
    partial void LoadDatabase(string path, ref bool loaded);

    public int Count => _byName.Count;

    public CardEntry? Find(string? name)
    {
        var key = NameKey.Of(name);
        return key.Length > 0 && _byName.TryGetValue(key, out var entry) ? entry : null;
    }

    /// <summary>{"&lt;버전&gt;": [ 카드, ... ]} 형식. 가장 마지막 버전의 목록을 쓴다.</summary>
    internal void Load(Stream stream)
    {
        using var doc = JsonDocument.Parse(stream);
        JsonElement cards = default;
        if (doc.RootElement.ValueKind == JsonValueKind.Object)
        {
            foreach (var version in doc.RootElement.EnumerateObject())
                cards = version.Value;
        }
        else if (doc.RootElement.ValueKind == JsonValueKind.Array)
        {
            cards = doc.RootElement;
        }

        if (cards.ValueKind != JsonValueKind.Array)
            return;

        foreach (var card in cards.EnumerateArray())
            AddCard(card);
    }

    private void AddCard(JsonElement card)
    {
        {
            var internalName = String(card, "InternalName");
            var title = card.TryGetProperty("Localization", out var loc) && loc.ValueKind == JsonValueKind.Object &&
                        loc.TryGetProperty("Title", out var t) && t.ValueKind == JsonValueKind.Object
                ? String(t, "Text")
                : null;
            var entry = new CardEntry(
                title ?? internalName ?? "",
                String(card, "Type") ?? "",
                String(card, "ArtKey"),
                String(card, "StartingTier"),
                String(card, "Size"))
            {
                Tiers = ReadTiers(card),
                TierIds = ReadTierIds(card),
                Enchantments = ReadEnchantments(card),
                Tooltips = ReadTooltips(card),
                Effects = ReadEffects(card),
                Abilities = Raw(card, "Abilities"),
                Auras = Raw(card, "Auras"),
                EnchantmentData = Raw(card, "Enchantments"),
                AllTags = Strings(card, "Tags").Concat(Strings(card, "HiddenTags")).Distinct().ToList(),
                Tags = Strings(card, "Tags").Distinct().ToList(),
                Id = String(card, "Id"),
                SelectionContext = Raw(card, "SelectionContext"),
                Behavior = Raw(card, "Behavior"),
                Quests = card.TryGetProperty("Quests", out var quests) && quests.ValueKind == JsonValueKind.Array ? quests.Clone() : null,
                SelectionCriteria = Raw(card, "SelectionCriteria"),
                Heroes = Strings(card, "Heroes").ToList(),
                MonsterId = card.TryGetProperty("CombatantType", out var ct) && ct.ValueKind == JsonValueKind.Object
                    ? String(ct, "MonsterTemplateId")
                    : null,
                RewardGold = card.TryGetProperty("RewardCombatGold", out var rg) && rg.ValueKind == JsonValueKind.Number ? rg.GetInt32() : 0,
                RewardXp = card.TryGetProperty("RewardCombatXp", out var rx) && rx.ValueKind == JsonValueKind.Number ? rx.GetInt32() : 0,
                ExtraSelectXp = card.TryGetProperty("ExperienceAwardUponSelection", out var sx) && sx.ValueKind == JsonValueKind.Number ? Math.Max(0, sx.GetInt32() - 1) : 0,
            };
            if (entry.Id is not null)
                _byId[entry.Id] = entry;

            // 아이템·스킬을 이벤트 단계 카드보다 우선한다(같은 이름이 여러 종류로 있을 수 있음).
            foreach (var name in new[] { title, internalName })
            {
                var key = NameKey.Of(name);
                if (key.Length == 0)
                    continue;
                if (!_byName.TryGetValue(key, out var existing) || Rank(entry.Type) < Rank(existing.Type))
                    _byName[key] = entry;
            }
        }
    }

    private void AddMonster(JsonElement monster)
    {
        var id = String(monster, "Id");
        if (id is null || !monster.TryGetProperty("Player", out var player) || player.ValueKind != JsonValueKind.Object)
            return;
        var attributes = player.TryGetProperty("Attributes", out var a) && a.ValueKind == JsonValueKind.Object ? a : default;
        int Attr(string name) => attributes.ValueKind == JsonValueKind.Object && attributes.TryGetProperty(name, out var v) &&
                                 v.ValueKind == JsonValueKind.Number ? (int)v.GetDouble() : 0;

        CardInfo Card(JsonElement item, string type)
        {
            var templateId = String(item, "TemplateId");
            var entry = FindById(templateId);
            var socket = String(item, "SocketId");
            return new CardInfo
            {
                TemplateId = templateId,
                Name = entry?.Name,
                InternalName = entry?.Name,
                Type = type,
                Tier = String(item, "Tier"),
                Enchantment = String(item, "EnchantmentType"),
                Size = entry?.Size,
                Socket = socket is not null && int.TryParse(socket.Replace("Socket_", ""), out var s) ? s : null,
            };
        }

        var items = new List<CardInfo>();
        if (player.TryGetProperty("Hand", out var hand) && hand.ValueKind == JsonValueKind.Object &&
            hand.TryGetProperty("Items", out var list) && list.ValueKind == JsonValueKind.Array)
            items.AddRange(list.EnumerateArray().Select(i => Card(i, "Item")).Where(c => c.Name is not null).OrderBy(c => c.Socket ?? 99));
        var skills = new List<CardInfo>();
        if (player.TryGetProperty("Skills", out var sk) && sk.ValueKind == JsonValueKind.Array)
            skills.AddRange(sk.EnumerateArray().Select(i => Card(i, "Skill")).Where(c => c.Name is not null));
        _monsters[id] = new Monster(String(monster, "InternalName") ?? "", Attr("HealthMax"), Attr("Level"), items, skills);
    }

    /// <summary>게임 데이터는 윗 티어에 바뀐 값만 적어 두므로 아래 티어 값을 이어받아 채운다.</summary>
    private static Dictionary<string, IReadOnlyDictionary<string, double>> ReadTiers(JsonElement card)
    {
        var result = new Dictionary<string, IReadOnlyDictionary<string, double>>();
        if (!card.TryGetProperty("Tiers", out var tiers) || tiers.ValueKind != JsonValueKind.Object)
        {
            // 이벤트 단계 카드는 등급표 없이 카드에 바로 수치를 둔다("치유의 샘": 재생 10). 시작 등급 값으로 읽는다.
            if (card.TryGetProperty("Attributes", out var flat) && flat.ValueKind == JsonValueKind.Object && Numbers(card).Any())
                result[card.TryGetProperty("StartingTier", out var st) && st.ValueKind == JsonValueKind.String ? st.GetString()! : "Bronze"] =
                    new Dictionary<string, double>(Numbers(card));
            return result;
        }
        var running = new Dictionary<string, double>();
        foreach (var name in CardEntry.TierOrder)
        {
            if (!tiers.TryGetProperty(name, out var tier) || tier.ValueKind != JsonValueKind.Object)
                continue;
            foreach (var (k, v) in Numbers(tier))
                running[k] = v;
            result[name] = new Dictionary<string, double>(running);
        }
        return result;
    }

    private static Dictionary<string, (IReadOnlySet<string>?, IReadOnlySet<string>?)> ReadTierIds(JsonElement card)
    {
        var result = new Dictionary<string, (IReadOnlySet<string>?, IReadOnlySet<string>?)>();
        if (!card.TryGetProperty("Tiers", out var tiers) || tiers.ValueKind != JsonValueKind.Object)
            return result;
        IReadOnlySet<string>? abilities = null, auras = null;
        static IReadOnlySet<string>? Ids(JsonElement tier, string key) =>
            tier.TryGetProperty(key, out var ids) && ids.ValueKind == JsonValueKind.Array
                ? ids.EnumerateArray().Select(x => x.ValueKind == JsonValueKind.String ? x.GetString()! : x.ToString()).ToHashSet()
                : null;
        foreach (var name in CardEntry.TierOrder)
        {
            if (!tiers.TryGetProperty(name, out var tier) || tier.ValueKind != JsonValueKind.Object)
                continue;
            abilities = Ids(tier, "AbilityIds") ?? abilities;
            auras = Ids(tier, "AuraIds") ?? auras;
            result[name] = (abilities, auras);
        }
        return result;
    }

    private static Dictionary<string, IReadOnlyDictionary<string, double>> ReadEnchantments(JsonElement card)
    {
        var result = new Dictionary<string, IReadOnlyDictionary<string, double>>();
        if (!card.TryGetProperty("Enchantments", out var enchants) || enchants.ValueKind != JsonValueKind.Object)
            return result;
        foreach (var e in enchants.EnumerateObject())
        {
            var numbers = Numbers(e.Value);
            if (numbers.Count > 0)
                result[e.Name] = numbers;
        }
        return result;
    }

    private static JsonElement? Raw(JsonElement card, string property) =>
        card.TryGetProperty(property, out var v) && v.ValueKind == JsonValueKind.Object ? v.Clone() : null;

    private static IEnumerable<string> Strings(JsonElement card, string property) =>
        card.TryGetProperty(property, out var v) && v.ValueKind == JsonValueKind.Array
            ? v.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String).Select(x => x.GetString()!)
            : Enumerable.Empty<string>();

    private static List<string> ReadTooltips(JsonElement card)
    {
        var result = new List<string>();
        if (card.TryGetProperty("Localization", out var loc) && loc.ValueKind == JsonValueKind.Object &&
            loc.TryGetProperty("Tooltips", out var tips) && tips.ValueKind == JsonValueKind.Array)
        {
            foreach (var tip in tips.EnumerateArray())
            {
                if (tip.TryGetProperty("Content", out var content) && content.ValueKind == JsonValueKind.Object &&
                    String(content, "Text") is { Length: > 0 } text)
                    result.Add(text);
            }
        }
        return result;
    }

    private static Dictionary<string, CardEffect> ReadEffects(JsonElement card)
    {
        var result = new Dictionary<string, CardEffect>();
        foreach (var (group, prefix) in new[] { ("Abilities", "ability"), ("Auras", "aura") })
        {
            if (!card.TryGetProperty(group, out var items) || items.ValueKind != JsonValueKind.Object)
                continue;
            foreach (var item in items.EnumerateObject())
            {
                if (item.Value.ValueKind != JsonValueKind.Object ||
                    !item.Value.TryGetProperty("Action", out var action) || action.ValueKind != JsonValueKind.Object)
                    continue;
                result[$"{prefix}.{item.Name}"] = ReadEffect(item.Value, action);
            }
        }
        return result;
    }

    // 행동 종류 → 값이 들어 있는 속성, 대상 수 속성, 시간 값인지.
    private static readonly Dictionary<string, (string Attr, string? Targets, bool Time)> ActionAttributes = new()
    {
        ["TActionPlayerDamage"] = ("DamageAmount", null, false),
        ["TActionPlayerHeal"] = ("HealAmount", null, false),
        ["TActionPlayerShieldApply"] = ("ShieldApplyAmount", null, false),
        ["TActionPlayerPoisonApply"] = ("PoisonApplyAmount", null, false),
        ["TActionPlayerBurnApply"] = ("BurnApplyAmount", null, false),
        ["TActionPlayerRegenApply"] = ("RegenApplyAmount", null, false),
        ["TActionPlayerRageApply"] = ("RageApplyAmount", null, false),
        ["TActionCardFreeze"] = ("FreezeAmount", "FreezeTargets", true),
        ["TActionCardSlow"] = ("SlowAmount", "SlowTargets", true),
        ["TActionCardHaste"] = ("HasteAmount", "HasteTargets", true),
        ["TActionCardCharge"] = ("ChargeAmount", "ChargeTargets", true),
        ["TActionCardReload"] = ("ReloadAmount", "ReloadTargets", false),
    };

    private static CardEffect ReadEffect(JsonElement owner, JsonElement action)
    {
        var type = String(action, "$type") ?? "";
        string? attr = null;
        double? fixedValue = null;
        string? targets = null;
        var time = false;
        if (ActionAttributes.TryGetValue(type, out var known))
            (attr, targets, time) = known;

        // 값이 직접 적혀 있으면(다른 속성 참조 또는 고정 값) 그쪽이 우선.
        string? modAttr = null;
        double? modFixed = null;
        var perCount = false;
        foreach (var prop in new[] { "Value", "ReferenceValue" })
        {
            if (!action.TryGetProperty(prop, out var value) || value.ValueKind != JsonValueKind.Object)
                continue;
            var valueType = String(value, "$type");
            if (value.TryGetProperty("Modifier", out var modifier) && modifier.ValueKind == JsonValueKind.Object &&
                modifier.TryGetProperty("Value", out var mv) && mv.ValueKind == JsonValueKind.Object)
            {
                if (String(mv, "$type") == "TFixedValue" && mv.TryGetProperty("Value", out var mf) && mf.ValueKind == JsonValueKind.Number)
                    modFixed = mf.GetDouble();
                else
                    modAttr = String(mv, "AttributeType");
            }
            if (valueType is not null && valueType.StartsWith("TReferenceValueCardCount", StringComparison.Ordinal))
            {
                attr = null;
                perCount = true;
                break;
            }
            if (valueType == "TReferenceValueCardAttribute" && String(value, "AttributeType") is { } refAttr)
            {
                attr = refAttr;
                break;
            }
            if (valueType == "TFixedValue" && value.TryGetProperty("Value", out var v) && v.ValueKind == JsonValueKind.Number)
            {
                attr = null;
                fixedValue = v.GetDouble();
                break;
            }
        }

        string? performed = null;
        if (owner.TryGetProperty("Trigger", out var trigger) && trigger.ValueKind == JsonValueKind.Object &&
            String(trigger, "$type") is { } triggerType && triggerType.StartsWith("TTriggerOnCardPerformed", StringComparison.Ordinal))
        {
            performed = triggerType["TTriggerOnCardPerformed".Length..];
        }
        var modifies = type == "TActionCardModifyAttribute" ? String(action, "AttributeType") : null;
        var onFire = owner.TryGetProperty("Trigger", out var t2) && t2.ValueKind == JsonValueKind.Object &&
                     String(t2, "$type") == "TTriggerOnCardFired";
        return new CardEffect(attr, fixedValue, targets, time, performed, modifies, onFire)
        {
            ModAttribute = modAttr,
            ModFixed = modFixed,
            PerCount = perCount,
        };
    }

    private static Dictionary<string, double> Numbers(JsonElement owner)
    {
        var result = new Dictionary<string, double>();
        if (owner.ValueKind != JsonValueKind.Object ||
            !owner.TryGetProperty("Attributes", out var attrs) || attrs.ValueKind != JsonValueKind.Object)
            return result;
        foreach (var a in attrs.EnumerateObject())
        {
            if (a.Value.ValueKind == JsonValueKind.Number && a.Value.TryGetDouble(out var v))
                result[a.Name] = v;
        }
        return result;
    }

    private static int Rank(string type) => type switch
    {
        "Item" => 0,
        "Skill" => 1,
        _ => 2,
    };

    private static string? String(JsonElement e, string property) =>
        e.TryGetProperty(property, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
}
