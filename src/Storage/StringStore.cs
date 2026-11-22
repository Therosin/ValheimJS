using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace ValheimJS.Storage;

/// <summary>Base64 JSON string storage, with read support for the legacy tab-separated format.</summary>
internal static class StringStore
{
    internal static Dictionary<string, string> Read(string path)
    {
        if (!File.Exists(path)) return new Dictionary<string, string>(StringComparer.Ordinal);
        var text = File.ReadAllText(path);
        if (!text.TrimStart().StartsWith("{", StringComparison.Ordinal)) return ParseLegacy(text);
        using var reader = new JsonTextReader(new StringReader(text)) { DateParseHandling = DateParseHandling.None, MaxDepth = 32 };
        var root = JObject.Load(reader);
        if (reader.Read()) throw new FormatException("storage has trailing content");
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var property in root.Properties())
        {
            if (property.Value.Type != JTokenType.String) throw new FormatException("storage values must be strings");
            values[Decode(property.Name)] = Decode(property.Value.Value<string>()!);
        }
        return values;
    }

    internal static void Write(string path, IReadOnlyDictionary<string, string> values)
    {
        var data = new Dictionary<string, string>();
        foreach (var pair in values.OrderBy(entry => entry.Key, StringComparer.Ordinal)) data[Encode(pair.Key)] = Encode(pair.Value);
        var directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);
        var temporary = path + ".tmp";
        File.WriteAllText(temporary, JsonConvert.SerializeObject(data), new UTF8Encoding(false));
        try
        {
            if (File.Exists(path)) File.Replace(temporary, path, null);
            else File.Move(temporary, path);
        }
        catch (PlatformNotSupportedException)
        {
            File.Copy(temporary, path, overwrite: true);
            File.Delete(temporary);
        }
    }

    private static Dictionary<string, string> ParseLegacy(string text)
    {
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var line in text.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
        {
            var separator = line.IndexOf('\t');
            if (separator > 0) values[line.Substring(0, separator)] = line.Substring(separator + 1);
        }
        return values;
    }
    private static string Encode(string value) => Convert.ToBase64String(Encoding.UTF8.GetBytes(value));
    private static string Decode(string value)
    {
        try { return Encoding.UTF8.GetString(Convert.FromBase64String(value)); }
        catch (FormatException exception) { throw new FormatException("storage value is not valid base64", exception); }
    }
}
