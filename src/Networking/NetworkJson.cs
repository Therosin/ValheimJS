using Newtonsoft.Json;

namespace ValheimJS.Networking;

/// <summary>JSON DTO conversion for native event consumers and binding adapters.</summary>
internal static class NetworkJson
{
    private static readonly JsonSerializerSettings Settings = new()
    {
        TypeNameHandling = TypeNameHandling.None,
        DateParseHandling = DateParseHandling.None,
        DateFormatHandling = DateFormatHandling.MicrosoftDateFormat,
        CheckAdditionalContent = true,
        MaxDepth = 64,
        Converters = { new ValheimJS.Utils.LegacyByteArrayConverter() }
    };
    internal static string Write<T>(T value) => JsonConvert.SerializeObject(value, Settings);
    internal static T Read<T>(string json) => JsonConvert.DeserializeObject<T>(json, Settings)!;
}
