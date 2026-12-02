using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ValheimJS.Bindings;
using ValheimJS.Commands;
using ValheimJS.Scripting;

internal static class InspectProbe
{
    internal static int Run()
    {
        var root = Path.Combine(Path.GetTempPath(), "valheimjs-inspect-" + Guid.NewGuid().ToString("N"));
        var directory = Path.Combine(root, "plugins", "inspect-me");
        Directory.CreateDirectory(directory);
        var log = new ProbeLog();
        var host = new JsHost(root, ProcessSide.Server, log, bindingFilter: type => type == typeof(ValheimJS.Bindings.SignalBindings));
        try
        {
            File.WriteAllText(Path.Combine(directory, "manifest.ini"), "name=inspect-me\nversion=2.1.0\napiVersion=1\n");
            File.WriteAllText(Path.Combine(directory, "shared.js"), """
                (function(){
                 globalThis.__vjs_plugin={__vjsPlugin:'object',value:{
                  exports:{alpha:function(){}, beta:2},
                  setup:function(){
                   globalThis.__vjs_context.state.marker='x';
                   setTimeout(function(){},60000);
                  }}};
                })();
                """);
            host.Load();
            Assert(!host.HasErrors, string.Join(" | ", host.Errors));

            var roster = host.Plugins.Select(plugin => (plugin.Name, plugin.Manifest.Version, plugin.Failed)).ToList();
            Assert(roster.Count == 1 && roster[0].Name == "inspect-me", "roster missing the plugin");
            Assert(roster[0].Version == "2.1.0", "roster version lost");
            Assert(!roster[0].Failed, "roster reports failure");

            var report = host.InspectPlugin("inspect-me")
                ?? throw new Exception("inspect returned null for a loaded plugin");
            Assert(report.Contains("\"timers\":1"), "live timer count missing: " + report);
            Assert(report.Contains("\"alpha\"") && report.Contains("\"beta\""), "exports missing: " + report);
            Assert(report.Contains("\"marker\":\"x\""), "ctx.state missing: " + report);

            Assert(host.InspectPlugin("no-such-plugin") == null, "unknown plugin inspected");

            var gate = new ValheimJS.Commands.InspectCommand(
                () => roster, name => report,
                user => true);
            var user = new CommandUser(7, "Op", "Steam_7", text => { }, accountId: "acc-1");
            Assert(gate.CanAccess(user), "game admin denied access");
            var denied = new ValheimJS.Commands.InspectCommand(
                () => roster, name => report,
                user => false);
            Assert(!denied.CanAccess(user), "unpermitted user allowed access");
        }
        finally
        {
            host.Dispose();
            if (Path.GetFullPath(root).StartsWith(Path.GetFullPath(Path.GetTempPath()), StringComparison.OrdinalIgnoreCase))
            {
                Directory.Delete(root, true);
            }
        }

        Console.WriteLine("PASS: inspect roster, live state/timers/exports and access gating");
        return 0;
    }

    private static void Assert(bool condition, string message)
    {
        if (!condition)
        {
            throw new Exception(message);
        }
    }

    private sealed class ProbeLog : IJsLog
    {
        public void Write(string level, string plugin, string message)
        {
        }
    }
}
