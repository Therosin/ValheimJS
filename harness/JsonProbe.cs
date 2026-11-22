using System.Text;
using Newtonsoft.Json.Linq;
using ValheimJS.Networking;
using ValheimJS.Services;
using ValheimJS.Storage;
using ValheimJS.Utils;

internal static class JsonProbe
{
    internal static int Run()
    {
        var root = Path.Combine(Path.GetTempPath(), "valheimjs-json-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            const string accountJson = "{\"id\":\"a\",\"platformId\":\"steam:123\",\"knownName\":\"name\",\"createdAt\":1,\"lastSeenAt\":2,\"profile\":{\"displayName\":\"Display\",\"locale\":\"en\"}}";
            var account = NetworkJson.Read<Account>(accountJson);
            Assert(account.Id == "a" && account.Profile.DisplayName == "Display", "legacy account fixture failed");
            Assert(JToken.DeepEquals(JToken.Parse(accountJson), JToken.Parse(NetworkJson.Write(account))), "account JSON shape changed");
            const string mapJson = "[{\"Key\":\"one\",\"Value\":1},{\"Key\":\"two\",\"Value\":2}]";
            var map = (Dictionary<string, int>)LegacyRpcJson.Deserialize(Encoding.UTF8.GetBytes(mapJson), typeof(Dictionary<string, int>))!;
            Assert(map["one"] == 1 && map["two"] == 2, "legacy RPC dictionary read failed");
            Assert(JToken.DeepEquals(JToken.Parse(mapJson), JToken.Parse(Encoding.UTF8.GetString(LegacyRpcJson.Serialize(map, map.GetType())))), "legacy RPC dictionary shape changed");
            var interfaceMap = (IDictionary<string, int>)LegacyRpcJson.Deserialize(Encoding.UTF8.GetBytes(mapJson), typeof(IDictionary<string, int>))!;
            Assert(interfaceMap["two"] == 2 && JToken.DeepEquals(JToken.Parse(mapJson), JToken.Parse(Encoding.UTF8.GetString(LegacyRpcJson.Serialize(interfaceMap, typeof(IDictionary<string, int>))))), "interface RPC dictionary changed");
            var bytes = new byte[] { 1, 2, 255 };
            Assert(Encoding.UTF8.GetString(LegacyRpcJson.Serialize(bytes, typeof(byte[]))) == "[1,2,255]", "legacy RPC bytes changed");
            Assert(((byte[])LegacyRpcJson.Deserialize(Encoding.UTF8.GetBytes("[1,2,255]"), typeof(byte[]))!).SequenceEqual(bytes), "legacy RPC bytes unreadable");
            Assert(NetworkJson.Write(bytes) == "[1,2,255]" && NetworkJson.Read<byte[]>("[1,2,255]").SequenceEqual(bytes), "native JSON bytes changed");
            var date = new DateTime(2024, 1, 2, 3, 4, 5, DateTimeKind.Utc);
            var dateJson = Encoding.UTF8.GetString(LegacyRpcJson.Serialize(date, typeof(DateTime)));
            Assert(dateJson.Contains("Date(1704164645000)") && (DateTime)LegacyRpcJson.Deserialize(Encoding.UTF8.GetBytes("\"\\/Date(1704164645000)\\/\""), typeof(DateTime))! == date, "legacy RPC date changed");
            var path = Path.Combine(root, "storage.json");
            File.WriteAllText(path, "{\"eA==\":\"dmFsdWU=\"}");
            var values = StringStore.Read(path);
            Assert(values["x"] == "value", "legacy storage JSON unreadable");
            values["unicode"] = "hello\n😀";
            StringStore.Write(path, values);
            Assert(StringStore.Read(path)["unicode"] == "hello\n😀", "storage round trip failed");
            File.WriteAllText(path, "legacy\tvalue\n");
            Assert(StringStore.Read(path)["legacy"] == "value", "legacy tab storage unreadable");
            Console.WriteLine("PASS: JsonDotNET account, RPC dictionary/date/bytes and legacy storage compatibility");
            return 0;
        }
        catch (Exception error) { Console.Error.WriteLine("FAIL: JSON compatibility probe: " + error); return 1; }
        finally { Directory.Delete(root, true); }
    }
    private static void Assert(bool condition, string message) { if (!condition) throw new Exception(message); }
}
