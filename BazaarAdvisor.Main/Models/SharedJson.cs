using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace BazaarAdvisor.Main.Models;

/// <summary>기록 수만 장에 되풀이되는 이름(능력치 · 종류 · 카드 이름)을 한 벌만 두어 메모리를 아낀다.</summary>
internal static class SharedText
{
    private const int Max = 50_000;
    private static readonly ConcurrentDictionary<string, string> s_pool = new(StringComparer.Ordinal);

    public static string Of(string text) =>
        s_pool.TryGetValue(text, out var shared) ? shared : s_pool.Count >= Max ? text : s_pool.GetOrAdd(text, text);
}

/// <summary>되풀이되는 글자 값.</summary>
internal sealed class SharedStringConverter : JsonConverter<string>
{
    public override string? Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options) =>
        reader.GetString() is { } text ? SharedText.Of(text) : null;

    public override void Write(Utf8JsonWriter writer, string value, JsonSerializerOptions options) => writer.WriteStringValue(value);
}

/// <summary>종류 목록.</summary>
internal sealed class SharedListConverter : JsonConverter<List<string>>
{
    public override List<string>? Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options)
    {
        if (reader.TokenType != JsonTokenType.StartArray)
            throw new JsonException();
        var list = new List<string>();
        while (reader.Read() && reader.TokenType != JsonTokenType.EndArray)
            list.Add(reader.GetString() is { } text ? SharedText.Of(text) : null!);
        list.TrimExcess();
        return list;
    }

    public override void Write(Utf8JsonWriter writer, List<string> value, JsonSerializerOptions options)
    {
        writer.WriteStartArray();
        foreach (var text in value)
            writer.WriteStringValue(text);
        writer.WriteEndArray();
    }
}

/// <summary>능력치: 이름은 함께 쓰고, 사전은 담긴 만큼만 잡는다.</summary>
internal sealed class SharedAttributesConverter : JsonConverter<Dictionary<string, int>>
{
    public override Dictionary<string, int>? Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options)
    {
        if (reader.TokenType != JsonTokenType.StartObject)
            throw new JsonException();
        var values = new Dictionary<string, int>();
        while (reader.Read() && reader.TokenType != JsonTokenType.EndObject)
        {
            var key = SharedText.Of(reader.GetString()!);
            reader.Read();
            values[key] = reader.GetInt32();
        }
        values.TrimExcess();
        return values;
    }

    public override void Write(Utf8JsonWriter writer, Dictionary<string, int> value, JsonSerializerOptions options)
    {
        writer.WriteStartObject();
        foreach (var (key, number) in value)
            writer.WriteNumber(key, number);
        writer.WriteEndObject();
    }
}
