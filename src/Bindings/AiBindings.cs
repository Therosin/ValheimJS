using Jint.Native;
using ValheimJS.Scripting.Binding;

namespace ValheimJS.Bindings;

/// <summary>
/// YAML behaviour trees for scripts. Trees are compiled once; every instance keeps independent
/// state and forwards actions/conditions/scripts to the JS callbacks supplied at creation time.
/// <para>
/// The engine ticks only when the script calls <c>tick</c>, so NPC AI stays on the NPC host cadence
/// (<c>onTick</c>) while pure logic can run anywhere. When <c>this</c> has a string <c>id</c>, the
/// NPC's perception store is injected as <c>ctx.state.senses</c> before each tick. NPCs are driven
/// through the existing <c>npc</c> surface: an action calls <c>moveTo</c>/<c>idle</c> and returns
/// <c>running</c> until the intent settles.
/// </para>
/// </summary>
[JsBinder("ai", Phase = JsBindPhase.Gameplay, Order = 145,
    Description = "YAML behaviour trees: compile, run per-entity instances, and bridge JS actions/conditions.")]
internal sealed class AiBindings : JsBindings
{
    public AiBindings(JsBindingContext context) : base(context)
    {
    }

    [JsBinding(Scoped = true, Description = "Enables host-side AI tracing for this plugin (tree nodes, actions, conditions and imports).")]
    public bool Debug(string plugin, bool enabled) => Context.Behaviours.Debug(plugin, enabled);

    [JsBinding(Scoped = true, Description = "Compiles YAML into a tree id. Imports come from options.imports keyed by alias.")]
    public string Compile(string plugin, string yaml, JsValue options) =>
        Context.Behaviours.Compile(plugin, yaml, options);

    [JsBinding(Scoped = true, Description = "Creates an independent instance of a compiled tree; returns its id.")]
    public string Instantiate(string plugin, string treeId, JsValue options) =>
        Context.Behaviours.Instantiate(plugin, treeId, options);

    [JsBinding(Scoped = true, ReturnKind = JsReturnKind.Native, Returns = "AiTickResult",
        Description = "Advances one instance; status is success, failure, running or cancelled.")]
    public JsValue Tick(string plugin, string instanceId, double deltaTime) =>
        Context.Behaviours.Tick(plugin, instanceId, deltaTime);

    [JsBinding(Scoped = true, ReturnKind = JsReturnKind.Native, Returns = "Record<string, unknown>",
        Description = "Deep copy of the instance state.")]
    public JsValue State(string plugin, string instanceId) =>
        Context.Behaviours.State(plugin, instanceId);

    [JsBinding(Scoped = true, Description = "Replaces one top-level state value.")]
    public void Set(string plugin, string instanceId, string key, JsValue value) =>
        Context.Behaviours.Set(plugin, instanceId, key, value);

    [JsBinding(Scoped = true, Description = "Current status of the last tick, or cancelled.")]
    public string Status(string plugin, string instanceId) =>
        Context.Behaviours.Status(plugin, instanceId);

    [JsBinding(Scoped = true, Description = "Stops the instance and runs active execAfter hooks as interrupted.")]
    public void Cancel(string plugin, string instanceId) =>
        Context.Behaviours.Cancel(plugin, instanceId);

    [JsBinding(Scoped = true, Description = "Clears execution progress; optionally restores declared state defaults.")]
    public void Reset(string plugin, string instanceId, bool resetState) =>
        Context.Behaviours.Reset(plugin, instanceId, resetState);

    [JsBinding(Scoped = true, Description = "Drops one instance without running hooks.")]
    public bool Release(string plugin, string instanceId) =>
        Context.Behaviours.Release(plugin, instanceId);

    [JsBinding(Scoped = true, Description = "Drops a compiled tree and every instance using it.")]
    public bool Unload(string plugin, string treeId) =>
        Context.Behaviours.Unload(plugin, treeId);

    public override void Release(string plugin)
    {
        Context.Behaviours.ReleasePlugin(plugin);
    }
}
