using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using System.Text;

namespace ValheimJS.Utils;

internal static class LegacyRpcJson
{
    private static readonly JsonSerializerSettings Settings = new()
    {
        TypeNameHandling = TypeNameHandling.None,
        DateParseHandling = DateParseHandling.None,
        DateFormatHandling = DateFormatHandling.MicrosoftDateFormat,
        CheckAdditionalContent = true,
        MaxDepth = 64,
        Converters = { new LegacyRpcDictionaryConverter(), new LegacyByteArrayConverter() }
    };
    internal static byte[] Serialize(object? value, Type type) => Encoding.UTF8.GetBytes(JsonConvert.SerializeObject(value, type, Settings));
    internal static object? Deserialize(byte[] bytes, Type type) => JsonConvert.DeserializeObject(Encoding.UTF8.GetString(bytes), type, Settings);
}

/// <summary>Data-contract JSON represented byte arrays as numbers rather than base64.</summary>
internal sealed class LegacyByteArrayConverter : JsonConverter
{
    public override bool CanConvert(Type type) => type == typeof(byte[]);
    public override void WriteJson(JsonWriter writer, object? value, JsonSerializer serializer)
    {
        if (value == null) { writer.WriteNull(); return; }
        writer.WriteStartArray();
        foreach (var item in (byte[])value) writer.WriteValue(item);
        writer.WriteEndArray();
    }
    public override object? ReadJson(JsonReader reader, Type objectType, object? existingValue, JsonSerializer serializer)
    {
        if (reader.TokenType == JsonToken.Null) return null;
        return JArray.Load(reader).Select(item => item.Value<byte>()).ToArray();
    }
}

/// <summary>Preserves the existing RPC v1 array-of-Key/Value dictionary wire shape.</summary>
internal sealed class LegacyRpcDictionaryConverter : JsonConverter
{
    // RPC payload types are public and may be supplied by plugins. Match the dictionary
    // contract, not a list of the concrete implementations used by our own DTOs.
    public override bool CanConvert(Type type) => type.GetInterfaces().Concat(new[] { type })
        .Any(item => item.IsGenericType && item.GetGenericTypeDefinition() == typeof(IDictionary<,>));

    public override void WriteJson(JsonWriter writer, object? value, JsonSerializer serializer)
    {
        if (value == null) { writer.WriteNull(); return; }
        writer.WriteStartArray();
        foreach (var item in (IEnumerable)value)
        {
            var type = item.GetType();
            var key = item is DictionaryEntry entry ? entry.Key : type.GetProperty("Key")!.GetValue(item);
            var data = item is DictionaryEntry pair ? pair.Value : type.GetProperty("Value")!.GetValue(item);
            writer.WriteStartObject();
            writer.WritePropertyName("Key"); serializer.Serialize(writer, key);
            writer.WritePropertyName("Value"); serializer.Serialize(writer, data);
            writer.WriteEndObject();
        }
        writer.WriteEndArray();
    }

    public override object? ReadJson(JsonReader reader, Type objectType, object? existingValue, JsonSerializer serializer)
    {
        if (reader.TokenType == JsonToken.Null) return null;
        var contract = objectType.GetInterfaces().Concat(new[] { objectType }).First(item => item.IsGenericType && item.GetGenericTypeDefinition() == typeof(IDictionary<,>));
        var types = contract.GetGenericArguments();
        var concreteType = objectType.IsInterface || objectType.IsAbstract ? typeof(Dictionary<,>).MakeGenericType(types) : objectType;
        var dictionary = existingValue ?? Activator.CreateInstance(concreteType)!;
        var add = contract.GetMethod("Add", types)!;
        foreach (var entry in JArray.Load(reader))
        {
            if (entry is not JObject pair || !pair.TryGetValue("Key", out var key) || !pair.TryGetValue("Value", out var value))
                throw new JsonSerializationException("Invalid legacy RPC dictionary entry.");
            add.Invoke(dictionary, new[] { key.ToObject(types[0], serializer), value.ToObject(types[1], serializer) });
        }
        return dictionary;
    }
}
