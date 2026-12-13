/*
 * Copyright (c) 2026, Tranquillity - OpenSimulator NGC
 * Utopia Skye LLC
 *
 * This Source Code Form is subject to the terms of the
 * Mozilla Public License, v. 2.0. If a copy of the MPL was not distributed
 * with this file, You can obtain one at http://mozilla.org/MPL/2.0/.
 */

using System;
using System.Linq;
using System.Reflection;
using OpenMetaverse;
using OpenSim.Region.Framework.Scenes;
using OpenSim.Tests.Common;
using Xunit;

namespace InWorldz.Phlox.Tests;

/// <summary>
/// A running script moves the region's script statistics: the time scripts ran (ScriptMS, from
/// Scene.AddScriptExecutionTime) and the events they finished (ScriptEps, from Scene.AddScriptEvents). Both engines
/// feed them.
/// </summary>
[Collection("phlox-yengine")]
public class RegionScriptStatsTests
{
    private const string Phlox = "Phlox", YEngine = "YEngine";

    private const string Busy =
        "default { state_entry() { integer i; integer n; for (i = 0; i < 20000; i++) n += i; llSay(0, \"done\"); } }";

    private static readonly FieldInfo s_events =
        typeof(SimStatsReporter).GetField("m_scriptEventsPerSecond", BindingFlags.Instance | BindingFlags.NonPublic)!;

    private static int Events(Scene scene) => (int)s_events.GetValue(scene.StatsReporter)!;

    private static void Rez(SchedulerHarness h, string engine, string source)
    {
        if (engine == Phlox)
        {
            h.RezScript(source);
            return;
        }
        var item = TaskInventoryHelpers.AddScript(
            h.Scene.AssetService, h.Prim, UUID.Random(), UUID.Random(), "ystats", source);
        Assert.True(h.Prim.Inventory.CreateScriptInstance(item.ItemID, 0, false, h.YEngine.ScriptEngineName, 1));
        Assert.Empty(h.YEngine.GetScriptErrors(item.ItemID));
        // YEngine holds a new script suspended until the region resumes the object's scripts, as it does after a rez.
        h.Prim.ParentGroup.ResumeScripts();
    }

    [Theory]
    [InlineData(Phlox)]
    [InlineData(YEngine)]
    public void AScriptThatRan_MovesTheRegionScriptTimeAndEvents(string engine)
    {
        using var h = new SchedulerHarness(withYEngine: engine == YEngine);
        // keep the reporter's own heartbeat from reading and clearing the event count during the test
        h.Scene.StatsReporter.SetUpdateMS(int.MaxValue);
        h.Scene.GetAndResetScriptExecutionTime();
        s_events.SetValue(h.Scene.StatsReporter, 0);

        Rez(h, engine, Busy);
        // the engine reports a slice's time when the slice ends, after the script has said "done"
        float ms = 0f;
        var until = DateTime.UtcNow.AddSeconds(TestWait.Cap(30));
        while (DateTime.UtcNow < until && !(h.Said.Contains("done") && Events(h.Scene) > 0 && ms > 0f))
        {
            h.PumpOnce();
            ms += h.Scene.GetAndResetScriptExecutionTime();
        }

        Assert.True(h.Said.Contains("done"), SavedStateRig.SaidText(h));
        Assert.True(Events(h.Scene) > 0, $"{engine}: no finished event reached the region's script events");
        Assert.True(ms > 0f, $"{engine}: the region's script time is {ms} ms after the script ran");
    }
}
