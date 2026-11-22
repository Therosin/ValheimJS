using System.Globalization;
using Newtonsoft.Json;

namespace ValheimJS.Utils;

/// <summary>Tiny JSON emitters. The host builds small documents by hand; parsing lives in JS.</summary>
internal static class Json
{
    internal static string Quote(string? value)
    {
        return value == null ? "null" : JsonConvert.ToString(value);
    }

    internal static string Number(float value) => value.ToString("0.###", CultureInfo.InvariantCulture);

    internal static string Number(double value) => value.ToString("0.###", CultureInfo.InvariantCulture);
}
