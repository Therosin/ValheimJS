using System.Text;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using Newtonsoft.Json.Linq;
using ValheimJS.Networking;
using ValheimJS.Services;
using ValheimJS.Storage;
using ValheimJS.Utils;
using ValheimJS.World;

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
            var message = new WorldRelevanceMessage { Add = new[] { new WorldEntityInfo { Id = "1", Kind = "npc", Plugin = "probe", Name = "test" } }, Remove = new[] { "2" } };
            var rpcBytes = LegacyRpcJson.Serialize(message, typeof(WorldRelevanceMessage));
            var rpcCopy = (WorldRelevanceMessage)LegacyRpcJson.Deserialize(rpcBytes, typeof(WorldRelevanceMessage))!;
            Assert(rpcCopy.Add.Length == 1 && rpcCopy.Add[0].Id == "1" && rpcCopy.Remove.SequenceEqual(new[] { "2" }), "world RPC DTO round trip failed");
            var nested = new Dictionary<string, Dictionary<string, int>> { ["outer"] = new() { ["inner"] = 7 } };
            var nestedBytes = LegacyRpcJson.Serialize(nested, nested.GetType());
            var nestedCopy = (Dictionary<string, Dictionary<string, int>>)LegacyRpcJson.Deserialize(nestedBytes, nested.GetType())!;
            Assert(nestedCopy["outer"]["inner"] == 7, "nested RPC dictionary round trip failed");
            VerifyDictionaryCompatibility(new SortedDictionary<string, int> { ["one"] = 1, ["two"] = 2 }, value => value["two"] == 2);
            VerifyDictionaryCompatibility(new PluginDictionary { ["one"] = 1, ["two"] = 2 }, value => value["two"] == 2);
            VerifyDictionaryCompatibility<IDictionary<string, int>>(new Dictionary<string, int> { ["one"] = 1, ["two"] = 2 }, value => value["two"] == 2);
            VerifyDictionaryCompatibility(new PluginPayload
            {
                Values = new PluginDictionary { ["one"] = 1 },
                Nested = new SortedDictionary<string, Dictionary<string, int>> { ["outer"] = new() { ["inner"] = 7 } }
            }, value => value.Values["one"] == 1 && value.Nested["outer"]["inner"] == 7);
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

    // Compare with the actual serializer used before the RPC JSON migration in both directions.
    private static void VerifyDictionaryCompatibility<T>(T value, Func<T, bool> valid)
    {
        var oldSerializer = new DataContractJsonSerializer(typeof(T));
        using var oldStream = new MemoryStream();
        oldSerializer.WriteObject(oldStream, value);
        var oldBytes = oldStream.ToArray();
        var newBytes = LegacyRpcJson.Serialize(value, typeof(T));
        Assert(JToken.DeepEquals(JToken.Parse(Encoding.UTF8.GetString(oldBytes)), JToken.Parse(Encoding.UTF8.GetString(newBytes))),
            $"RPC wire shape differs from the legacy serializer for {typeof(T)}");
        Assert(valid((T)LegacyRpcJson.Deserialize(oldBytes, typeof(T))!), $"new RPC reader rejected legacy {typeof(T)}");
        using var newStream = new MemoryStream(newBytes);
        Assert(valid((T)oldSerializer.ReadObject(newStream)!), $"legacy RPC reader rejected new {typeof(T)}");
    }

    public sealed class PluginDictionary : Dictionary<string, int> { }

    [DataContract]
    public sealed class PluginPayload
    {
        [DataMember]
        public PluginDictionary Values { get; set; } = new();
        [DataMember]
        public SortedDictionary<string, Dictionary<string, int>> Nested { get; set; } = new();
    }

    private static void Assert(bool condition, string message) { if (!condition) throw new Exception(message); }
}
