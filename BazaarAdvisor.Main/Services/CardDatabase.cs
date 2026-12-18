using System.IO;
using System.Text.Json;

namespace BazaarAdvisor.Main.Services;

/// <summary>카드 이름으로 찾은 카드 정보(그림 키, 티어·인챈트별 수치 등).</summary>
public sealed record CardEntry(string Name, string Type, string? ArtKey, string? StartingTier, string? Size)
{
    /// <summary>티어 → 수치(CooldownMax, DamageAmount, PoisonApplyAmount …). 낮은 티어 값을 이어받아 누적해 둔다.</summary>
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
}

public interface ICardDatabase
{
    /// <summary>영어 카드 이름(가이드에 적힌 이름)으로 찾는다. 대소문자·기호는 무시.</summary>
    CardEntry? Find(string? name);

    int Count { get; }
}

/// <summary>
/// 게임이 받아 둔 전체 카드 DB(LocalLow\...\prod\cache\cards.json, 약 20MB)에서
/// 이름 → ArtKey 표를 만든다. 빌드 가이드 화면처럼 아직 게임에서 본 적 없는 카드의 그림을 요청할 때 쓴다.
/// </summary>
public sealed class CardDatabase : ICardDatabase
{
    private readonly Dictionary<string, CardEntry> _byName = new();

    public CardDatabase()
        : this(GamePaths.CardsJson)
    {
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
                Enchantments = ReadEnchantments(card),
            };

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

    /// <summary>게임 데이터는 윗 티어에 바뀐 값만 적어 두므로 아래 티어 값을 이어받아 채운다.</summary>
    private static Dictionary<string, IReadOnlyDictionary<string, double>> ReadTiers(JsonElement card)
    {
        var result = new Dictionary<string, IReadOnlyDictionary<string, double>>();
        if (!card.TryGetProperty("Tiers", out var tiers) || tiers.ValueKind != JsonValueKind.Object)
            return result;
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
