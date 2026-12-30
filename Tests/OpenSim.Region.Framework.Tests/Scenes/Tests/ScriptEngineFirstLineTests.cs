/* Copyright (c) 2026 Legion Builds
 *
 * This Source Code Form is subject to the terms of the Mozilla Public
 * License, v. 2.0. If a copy of the MPL was not distributed with this
 * file, You can obtain one at https://mozilla.org/MPL/2.0/.
 */

using System.Reflection;
using OpenMetaverse;
using OpenSim.Framework;
using OpenSim.Region.Framework.Interfaces;
using OpenSim.Tests.Common;

namespace OpenSim.Region.Framework.Scenes.Tests;

/// <summary>
/// The engine a script's first line gets it on a region (Scene.ResolveScriptEngine), and what the region says when the
/// line names a script engine it has not loaded. In "process-logger": <see cref="LogCapture"/> swaps the logger factory.
/// </summary>
[Collection("process-logger")]
public class ScriptEngineFirstLineTests : OpenSimTestCase
{
    private const string Phlox = "InWorldz.Phlox", YEngine = "YEngine";

    private sealed class Selecting : MockScriptEngine, IScriptModule, IScriptEngineSelection, IScriptStateProvider
    {
        public new string ScriptEngineName => Phlox;
        public IReadOnlyList<string> HeaderAliases => new[] { "Phlox" };
        public bool ClaimsScript(string scriptSource) => false;
        public bool HasSavedScriptState(UUID itemID, UUID assetID) => false;
    }

    /// <summary>YEngine as the region sees it: no selection hooks. <see cref="HoldsState"/> stands for its saved state.</summary>
    private sealed class Plain : MockScriptEngine, IScriptModule, IScriptStateProvider
    {
        public new string ScriptEngineName => YEngine;
        public bool HoldsState { get; set; }
        public bool HasSavedScriptState(UUID itemID, UUID assetID) => HoldsState;
    }

    public class Alerts : DispatchProxy
    {
        public readonly List<(UUID User, string Text)> Sent = new();

        protected override object Invoke(MethodInfo method, object[] args)
        {
            if (method.Name == "SendAlertToUser" && args[0] is UUID user)
                Sent.Add((user, args.OfType<string>().Last()));
            Type result = method.ReturnType;
            return result == typeof(void) || !result.IsValueType ? null : Activator.CreateInstance(result);
        }
    }

    private static Scene Region(out Alerts alerts, params IScriptModule[] engines)
    {
        Scene scene = new SceneHelpers().SetupScene();
        foreach (IScriptModule engine in engines)
            scene.StackModuleInterface<IScriptModule>(engine);
        IDialogModule dialogs = DispatchProxy.Create<IDialogModule, Alerts>();
        alerts = (Alerts)(object)dialogs;
        scene.RegisterModuleInterface(dialogs);
        scene.SetModuleInterfaces();
        return scene;
    }

    private static TaskInventoryItem Item() =>
        new() { Name = "greeter", ItemID = UUID.Random(), AssetID = UUID.Random(), OwnerID = UUID.Random() };

    private static List<string> Reports(LogCapture log) =>
        log.Messages.Where(m => m.Contains("names the script engine", StringComparison.Ordinal)).ToList();

    [Theory]
    [InlineData("//phlox:\ndefault {}", Phlox)]
    [InlineData("//PHLOX:\ndefault {}", Phlox)]
    [InlineData("//inworldz.phlox:\ndefault {}", Phlox)]
    [InlineData("\uFEFF//Phlox:\ndefault {}", Phlox)]
    [InlineData("//YEngine:\ndefault {}", YEngine)]
    public void The_first_line_places_the_script(string source, string engine)
    {
        Scene scene = Region(out _, new Plain(), new Selecting());
        string other = engine == Phlox ? YEngine : Phlox;

        Assert.Equal(engine, scene.ResolveScriptEngine(other, source).ScriptEngineName);
    }

    [Theory]
    [InlineData("//yengine:\ndefault {}")]
    [InlineData("\uFEFF//YEngine:\ndefault {}")]
    public void YEngine_is_named_only_as_written_so_any_other_way_goes_to_the_default(string source)
    {
        using LogCapture log = new();
        Scene scene = Region(out Alerts alerts, new Plain(), new Selecting());

        Assert.Equal(Phlox, scene.ResolveScriptEngine(Phlox, source, Item()).ScriptEngineName);
        Assert.Empty(Reports(log));   // YEngine is loaded: nothing is missing
        Assert.Empty(alerts.Sent);
    }

    [Theory]
    [InlineData("//YEngine:\ndefault {}", "YEngine")]
    [InlineData("\uFEFF//slua:\nprint(1)", "slua")]
    public void An_engine_that_is_not_loaded_is_reported_once_per_item_and_asset(string source, string named)
    {
        using LogCapture log = new();
        Scene scene = Region(out Alerts alerts, new Selecting());
        TaskInventoryItem item = Item();

        Assert.Equal(Phlox, scene.ResolveScriptEngine(Phlox, source, item).ScriptEngineName);
        Assert.Equal(Phlox, scene.ResolveScriptEngine(Phlox, source, item).ScriptEngineName);

        string line = Assert.Single(Reports(log));
        Assert.Contains(named, line);
        Assert.Contains("greeter", line);
        var alert = Assert.Single(alerts.Sent);
        Assert.Equal(item.OwnerID, alert.User);
        Assert.Contains(named, alert.Text);
        Assert.Contains("greeter", alert.Text);

        item.AssetID = UUID.Random();   // an edit gives the item a new asset
        scene.ResolveScriptEngine(Phlox, source, item);

        Assert.Equal(2, Reports(log).Count);
        Assert.Equal(2, alerts.Sent.Count);
    }

    [Fact]
    public void The_report_does_not_claim_the_default_engine_when_saved_state_places_the_script_elsewhere()
    {
        using LogCapture log = new();
        var yengine = new Plain { HoldsState = true };
        Scene scene = Region(out Alerts alerts, yengine, new Selecting());

        Assert.Equal(YEngine, scene.ResolveScriptEngine(Phlox, "//SLua:\nprint(1)", Item()).ScriptEngineName);

        Assert.DoesNotContain("default engine", Assert.Single(Reports(log)));
        Assert.DoesNotContain(Phlox, Assert.Single(alerts.Sent).Text);
    }

    [Theory]
    [InlineData("//Bex:\ndefault {}")]
    [InlineData("// Note: an ordinary comment\ndefault {}")]
    [InlineData("// http://example.org\ndefault {}")]
    public void An_unknown_name_is_not_reported(string source)
    {
        using LogCapture log = new();
        Scene scene = Region(out Alerts alerts, new Selecting());

        Assert.Equal(Phlox, scene.ResolveScriptEngine(Phlox, source, Item()).ScriptEngineName);

        Assert.Empty(Reports(log));
        Assert.Empty(alerts.Sent);
    }
}
