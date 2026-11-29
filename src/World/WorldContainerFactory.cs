using UnityEngine;

namespace ValheimJS.World;

/// <summary>
/// Instantiates and tags managed world containers independently of the JS binding layer.
/// </summary>
internal static class WorldContainerFactory
{
    private const string ContainerPluginKey = "vjs.container.plugin";
    private const string ContainerNameKey = "vjs.container.name";

    internal static bool TryCreate(
        string plugin,
        string prefabName,
        float x,
        float y,
        float z,
        string? name,
        out ZDOID id,
        out string? error)
    {
        id = default;
        error = null;

        var scene = ZNetScene.instance;
        if (scene == null || string.IsNullOrWhiteSpace(prefabName))
        {
            return false;
        }

        var prefab = scene.GetPrefab(prefabName);
        if (prefab == null)
        {
            error = $"unknown prefab '{prefabName}'";
            return false;
        }

        if (prefab.GetComponent<Container>() == null)
        {
            error = $"'{prefabName}' has no Container component; refusing to create non-container object";
            return false;
        }

        var instance = Object.Instantiate(prefab, new Vector3(x, y, z), Quaternion.identity);
        if (instance == null)
        {
            return false;
        }

        var view = instance.GetComponent<ZNetView>();
        var zdo = view != null ? view.GetZDO() : null;
        if (view == null || zdo == null)
        {
            Object.Destroy(instance);
            error = $"'{prefabName}' has no ZNetView; refusing to create a local-only container";
            return false;
        }

        if (!view.IsOwner())
        {
            Object.Destroy(instance);
            error = $"[{plugin}] createContainer '{prefabName}' without ZDO ownership; discarded so writes cannot silently drop";
            return false;
        }

        // Tag under container-specific keys rather than WorldKeys.Plugin so NPC orphan cleanup
        // does not treat managed containers as simulated NPCs.
        zdo.Set(ContainerPluginKey, plugin);
        if (!string.IsNullOrWhiteSpace(name))
        {
            zdo.Set(ContainerNameKey, name);
            var container = instance.GetComponent<Container>();
            if (container != null)
            {
                container.m_name = name;
            }
        }

        id = zdo.m_uid;
        return true;
    }
}
