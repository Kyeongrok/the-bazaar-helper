using System.Runtime.CompilerServices;
using System.Text.Json;

namespace BazaarAdvisor.Main.Services;

/// <summary>
/// 한 번만 해석해 두는 읽기 전용 JSON(시뮬 전용). System.Text.Json.JsonElement 는 속성을 볼 때마다 원문을 다시 훑고 문자열을 새로 만들어
/// 시뮬 한 번에 수만 번 부르면 시간의 큰 몫이 된다(사용자 "좀 느린 것 같은데"). 쓰는 법은 JsonElement 와 같다.
/// 바뀌지 않으므로 여러 스레드가 함께 읽어도 된다.
/// </summary>
internal readonly struct FastJson
{
    internal readonly record struct Property(string Name, FastJson Value);

    private sealed class Node
    {
        public JsonValueKind Kind;
        public string? Text;
        public double Number;
        public string[] Names = Array.Empty<string>();
        public Property[] Properties = Array.Empty<Property>();
        public FastJson[] Elements = Array.Empty<FastJson>();
        public string? Raw;
        public JsonElement Source;
        /// <summary>"$type" 글자. 가장 자주 보는 값이라 미리 꺼내 둔다.</summary>
        public string? Type;
        /// <summary>능력의 Trigger 안 "$type". 처음 볼 때 채운다(없음은 빈 글자).</summary>
        public string? Trigger;
        /// <summary>"A 또는 B" 능력을 나눈 결과(시뮬이 카드를 만들 때마다 다시 나누지 않게).</summary>
        public FastJson[]? Split;
    }

    private readonly Node? _node;

    private FastJson(Node node) => _node = node;

    public static implicit operator FastJson(JsonElement e) => e.ValueKind == JsonValueKind.Undefined ? default : new FastJson(Build(e));

    /// <summary>
    /// 시뮬이 안 보는 항목(시각 효과 · 번역 키 · 설명문)은 해석하지 않는다. 카드 3천 장을 다 풀면 노드가 107만 개(100MB 남짓)였다(12-24 앱 메모리 1.8GB).
    /// </summary>
    private static readonly HashSet<string> s_unused = new() { "VFXConfig", "TranslationKey", "MigrationData", "InternalDescription" };

    private static Node Build(JsonElement e)
    {
        var node = new Node { Kind = e.ValueKind, Source = e };
        switch (e.ValueKind)
        {
            case JsonValueKind.Object:
                SetProperties(node, e.EnumerateObject().Where(p => !s_unused.Contains(p.Name)).Select(p => new Property(string.Intern(p.Name), p.Value)).ToArray());
                break;
            case JsonValueKind.Array:
                node.Elements = e.EnumerateArray().Select(x => (FastJson)x).ToArray();
                break;
            case JsonValueKind.String:
                node.Text = string.Intern(e.GetString()!);
                break;
            case JsonValueKind.Number:
                node.Number = e.GetDouble();
                break;
        }
        return node;
    }

    private static void SetProperties(Node node, Property[] properties)
    {
        node.Properties = properties;
        node.Names = Array.ConvertAll(properties, p => p.Name);
        foreach (var p in properties)
            if (p.Name == "$type")
                node.Type = p.Value.ValueKind == JsonValueKind.String ? p.Value.GetString() : null;
    }

    /// <summary>속성들로 새 객체를 만든다(능력 복사본에서 Trigger 만 바꿀 때).</summary>
    public static FastJson Object(IEnumerable<Property> properties)
    {
        var node = new Node { Kind = JsonValueKind.Object };
        SetProperties(node, properties.ToArray());
        node.Raw = "{" + string.Join(",", node.Properties.Select(p => JsonSerializer.Serialize(p.Name) + ":" + p.Value.GetRawText())) + "}";
        return new FastJson(node);
    }

    /// <summary>객체의 "$type"(객체가 아니거나 없으면 null).</summary>
    public string? Type => _node?.Type;

    /// <summary>능력의 Trigger "$type"(없으면 null).</summary>
    public string? TriggerType
    {
        get
        {
            if (_node is not { } node)
                return null;
            var t = node.Trigger ??= TryProp("Trigger", out var trigger) && trigger.ValueKind == JsonValueKind.Object ? trigger.Type ?? "" : "";
            return t.Length == 0 ? null : t;
        }
    }

    public JsonValueKind ValueKind => _node?.Kind ?? JsonValueKind.Undefined;

    public bool TryProp(string name, out FastJson value)
    {
        if (_node is not { Kind: JsonValueKind.Object } node)
            throw new InvalidOperationException($"객체가 아님: {ValueKind}");
        var names = node.Names;
        // 같은 이름이 둘이면 마지막 것(JsonElement 와 같게).
        for (var i = names.Length - 1; i >= 0; i--)
            if (names[i] == name)
            {
                value = node.Properties[i].Value;
                return true;
            }
        value = default;
        return false;
    }

    public bool TryGetProperty(string name, out FastJson value) => TryProp(name, out value);

    public FastJson GetProperty(string name) => TryProp(name, out var v) ? v : throw new KeyNotFoundException(name);

    public string? GetString() => ValueKind switch
    {
        JsonValueKind.String => _node!.Text,
        JsonValueKind.Null => null,
        _ => throw new InvalidOperationException($"문자열이 아님: {ValueKind}"),
    };

    public double GetDouble() => ValueKind == JsonValueKind.Number ? _node!.Number : throw new InvalidOperationException($"숫자가 아님: {ValueKind}");

    public Property[] EnumerateObject() => ValueKind == JsonValueKind.Object ? _node!.Properties : throw new InvalidOperationException($"객체가 아님: {ValueKind}");

    public FastJson[] EnumerateArray() => ValueKind == JsonValueKind.Array ? _node!.Elements : throw new InvalidOperationException($"배열이 아님: {ValueKind}");

    public int GetArrayLength() => EnumerateArray().Length;

    public string GetRawText() => _node is null ? throw new InvalidOperationException("빈 값") : _node.Raw ??= _node.Source.GetRawText();

    public FastJson[] Split(Func<FastJson, FastJson[]> make) => _node is null ? make(this) : _node.Split ??= make(this);

    // ───────── 카드마다 한 번만 바꾼다 ─────────

    internal sealed record Card(FastJson? Abilities, FastJson? Auras, FastJson? Enchantments);

    private static readonly ConditionalWeakTable<CardEntry, Card> s_cards = new();

    public static Card Of(CardEntry entry) => s_cards.GetValue(entry, static e => new Card(e.Abilities, e.Auras, e.EnchantmentData));
}
