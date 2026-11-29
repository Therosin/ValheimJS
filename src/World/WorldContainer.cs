using System.Reflection;
using UnityEngine;

namespace ValheimJS.World;

/// <summary>
/// Technical container helpers shared across generic storage providers and gameplay systems:
/// view resolution, concurrent-use checks, ZDO synchronization (<c>Load</c>/<c>Save</c>), and
/// ownership-fenced write transactions.
/// </summary>
internal static class WorldContainer
{
    private static readonly MethodInfo? LoadMethod =
        typeof(Container).GetMethod("Load", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);

    private static readonly MethodInfo? SaveMethod =
        typeof(Container).GetMethod("Save", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);

    internal static ZNetView? ResolveView(Container? container)
    {
        if (container == null)
        {
            return null;
        }

        return container.m_rootObjectOverride != null
            ? container.m_rootObjectOverride
            : container.GetComponent<ZNetView>();
    }

    internal static Container? FindForView(GameObject? instance, ZNetView? view)
    {
        if (instance == null || view == null)
        {
            return null;
        }

        var direct = instance.GetComponent<Container>();
        if (direct != null && ReferenceEquals(ResolveView(direct), view))
        {
            return direct;
        }

        foreach (var candidate in instance.GetComponentsInChildren<Container>(true))
        {
            if (candidate != null && ReferenceEquals(ResolveView(candidate), view))
            {
                return candidate;
            }
        }

        return direct;
    }

    internal static bool IsInUse(Container? container, ZDO? zdo = null)
    {
        if (container == null)
        {
            return false;
        }

        if (container.IsInUse())
        {
            return true;
        }

        if (container.m_wagon != null && container.m_wagon.InUse())
        {
            return true;
        }

        return zdo != null && zdo.GetInt(ZDOVars.s_inUse, 0) != 0;
    }

    internal static bool Load(Container? container)
    {
        if (container == null || LoadMethod == null)
        {
            return false;
        }

        try
        {
            LoadMethod.Invoke(container, null);
            return true;
        }
        catch
        {
            return false;
        }
    }

    internal static bool Save(Container? container)
    {
        if (container == null || SaveMethod == null)
        {
            return false;
        }

        try
        {
            SaveMethod.Invoke(container, null);
            return true;
        }
        catch
        {
            return false;
        }
    }

    internal static bool TryBeginWrite(
        Container? container,
        string requester,
        out ZNetView? view,
        out string? reason)
    {
        view = null;
        reason = null;
        if (WorldManager.Instance?.Authority != true)
        {
            reason = "not-authority";
            return false;
        }

        if (container == null)
        {
            reason = "not-loaded";
            return false;
        }

        view = ResolveView(container);
        var zdo = view != null && view.IsValid() ? view.GetZDO() : null;
        if (view == null || zdo == null)
        {
            view = null;
            reason = "not-loaded";
            return false;
        }

        if (IsInUse(container, zdo))
        {
            view = null;
            reason = "in-use";
            return false;
        }

        if (!ZdoOwnership.TryAcquire(view, requester, out var ownershipReason))
        {
            view = null;
            reason = ownershipReason;
            return false;
        }

        if (IsInUse(container, zdo))
        {
            ZdoOwnership.Release(view, requester);
            view = null;
            reason = "in-use";
            return false;
        }

        if (!Load(container))
        {
            ZdoOwnership.Release(view, requester);
            view = null;
            reason = "not-loaded";
            return false;
        }

        return true;
    }

    internal static void EndWrite(ZNetView? view, string requester) =>
        ZdoOwnership.Release(view, requester);
}
