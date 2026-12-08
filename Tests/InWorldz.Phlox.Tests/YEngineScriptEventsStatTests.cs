/*
 * Copyright (c) 2026, Tranquillity - OpenSimulator NGC
 * Utopia Skye LLC
 *
 * This Source Code Form is subject to the terms of the
 * Mozilla Public License, v. 2.0. If a copy of the MPL was not distributed
 * with this file, You can obtain one at http://mozilla.org/MPL/2.0/.
 */

using System.Linq;
using System.Reflection;
using OpenMetaverse;
using OpenSim.Region.Framework.Scenes;
using Xunit;

namespace InWorldz.Phlox.Tests;

/// <summary>
/// YEngine counts one region script event (the ScriptEps statistic, fed by Scene.AddScriptEvents) for each event
/// handler a script runs. It used to count each time a script went idle, so events that were queued together counted
/// once.
/// </summary>
[Collection("phlox-yengine")]
public class YEngineScriptEventsStatTests
{
    private const string Toucher =
        "integer c; default { state_entry() { llSay(0, \"ready\"); } " +
        "touch_start(integer n) { c++; llSay(0, \"touch \" + (string)c); } }";

    private static readonly FieldInfo s_events =
        typeof(SimStatsReporter).GetField("m_scriptEventsPerSecond", BindingFlags.Instance | BindingFlags.NonPublic)!;

    private static int Events(Scene scene) => (int)s_events.GetValue(scene.StatsReporter)!;

    [Fact]
    public void RunOne_FiveQueuedEvents_CountsFiveRegionScriptEvents()
    {
        using var h = new SchedulerHarness(withYEngine: true);
        // keep the reporter's own heartbeat from reading and clearing the event count during the test
        h.Scene.StatsReporter.SetUpdateMS(int.MaxValue);
        UUID item = SchedulerHarnessYEngine.Rez(h, h.Prim, Toucher);
        Assert.True(h.PumpUntil(() => h.Said.Contains("ready") && Events(h.Scene) >= 1), "state_entry never ran");
        s_events.SetValue(h.Scene.StatsReporter, 0);

        // queue all five before the script may run any of them
        Assert.True(h.YEngine.SuspendScript(item));
        for (int i = 0; i < 5; i++)
            Assert.True(h.YEngine.PostScriptEvent(item, "touch_start", new object[] { 1 }));
        Assert.True(h.YEngine.ResumeScript(item));
        Assert.True(h.PumpUntil(() => h.Said.Contains("touch 5")), "the five touches never ran");
        h.PumpUntil(() => Events(h.Scene) >= 5, TimeSpan.FromSeconds(2));

        Assert.Equal(5, h.Said.Count(s => s.StartsWith("touch ")));
        Assert.Equal(5, Events(h.Scene));
    }
}
