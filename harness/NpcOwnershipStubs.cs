// Minimal deterministic game surfaces for testing the actual ownership coordinator and container storage outside Unity.
namespace UnityEngine
{
    public struct Vector3 { public float x, y, z; }
    public static class Time { public static float realtimeSinceStartup; }
    public sealed class Transform { public Vector3 position; }
    public sealed class GameObject
    {
        private readonly Dictionary<Type, object> _components = new();
        public readonly List<GameObject> Children = new();
        public Transform transform = new();
        public void Add<T>(T value) where T : class => _components[typeof(T)] = value;
        public T? GetComponent<T>() where T : class => _components.TryGetValue(typeof(T), out var value) ? (T)value : null;
        public T[] GetComponentsInChildren<T>(bool includeInactive = false) where T : class
        {
            var results = new List<T>();
            Collect(this, results);
            return results.ToArray();
        }
        private static void Collect<T>(GameObject node, List<T> results) where T : class
        {
            if (node._components.TryGetValue(typeof(T), out var value)) results.Add((T)value);
            foreach (var child in node.Children) Collect(child, results);
        }
    }
}

public readonly struct ZDOID
{
    public readonly long UserID; public readonly uint ID;
    public ZDOID(long user, uint id) { UserID = user; ID = id; }
    public override string ToString() => $"{UserID}:{ID}";
}
public sealed class ZDO
{
    public ZDOID m_uid; public uint DataRevision; public long Owner; public int InUse;
    public bool IsOwner() => Owner == 1;
    public long GetOwner() => Owner;
    public void SetOwner(long owner) => Owner = owner;
    public int GetInt(int key, int fallback) => key == ZDOVars.s_inUse ? InUse : fallback;
}
public sealed class ZNetView
{
    public ZDO Data = new();
    public UnityEngine.Transform transform = new();
    public bool IsValid() => true;
    public bool IsOwner() => Data.IsOwner();
    public bool HasOwner() => Data.Owner != 0;
    public ZDO GetZDO() => Data;
    public void ClaimOwnership() => Data.Owner = 1;
}
public sealed class ZDOMan
{
    public static ZDOMan? instance;
    public readonly Dictionary<string, ZDO> Objects = new();
    public ZDO? GetZDO(ZDOID id) => Objects.TryGetValue(id.ToString(), out var zdo) ? zdo : null;
    public void ForceSendZDO(ZDOID id) { }
    public void ForceSendZDO(long peer, ZDOID id) { }
}
public sealed class ZNetScene
{
    public static ZNetScene? instance;
    public readonly Dictionary<string, UnityEngine.GameObject> Objects = new();
    public UnityEngine.GameObject? FindInstance(ZDO zdo) => Objects.TryGetValue(zdo.m_uid.ToString(), out var go) ? go : null;
    public UnityEngine.GameObject? FindInstance(ZDOID id) => Objects.TryGetValue(id.ToString(), out var go) ? go : null;
}
public sealed class Vagon
{
    public bool IsInUse;
    public bool InUse() => IsInUse;
}
public sealed class Container
{
    public bool InUse;
    public ZNetView? m_rootObjectOverride;
    public Vagon? m_wagon;
    public ZNetView? View;
    public int LoadCount;
    public int SaveCount;
    public bool ThrowOnLoad;
    public bool IsInUse() => InUse;
    public ZNetView? GetComponent<T>() where T : class => typeof(T) == typeof(ZNetView) ? View : null;
    private void Load()
    {
        LoadCount++;
        if (ThrowOnLoad) throw new InvalidOperationException("Simulated container load failure.");
    }
    private void Save() { SaveCount++; if (View != null) View.Data.DataRevision++; }
}
public sealed class Pickable { }
public sealed class CookingStation { }
public static class ZDOVars { public static int s_inUse = 1; }
public sealed class PrivateArea
{
    private static readonly List<PrivateArea> m_allAreas = new();
    public static void Clear() => m_allAreas.Clear();
    public static void SetWard() => m_allAreas.Add(new PrivateArea());
    private bool IsEnabled() => true;
    private bool IsInside(UnityEngine.Vector3 position, float radius) => true;
}
namespace ValheimJS
{
    internal static class Plugin
    {
        internal static readonly Log Logger = new();
        internal sealed class Log { public void LogWarning(string message) { } }
    }
}
namespace ValheimJS.World
{
    internal sealed class WorldManager
    {
        internal static WorldManager? Instance;
        internal bool Authority;
        internal static ZDO? Zdo(string id) => TryParseHandle(id, out var parsed) ? ZDOMan.instance?.GetZDO(parsed) : null;
        internal static bool TryParseHandle(string id, out ZDOID parsed)
        {
            var parts = id.Split(':');
            if (parts.Length == 2 && long.TryParse(parts[0], out var user) && uint.TryParse(parts[1], out var index))
            { parsed = new ZDOID(user, index); return true; }
            parsed = default; return false;
        }
    }
}
