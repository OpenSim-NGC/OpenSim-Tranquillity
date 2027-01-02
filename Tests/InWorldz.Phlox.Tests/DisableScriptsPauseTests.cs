/* Copyright (c) 2026 Legion Builds
 *
 * This Source Code Form is subject to the terms of the Mozilla Public
 * License, v. 2.0. If a copy of the MPL was not distributed with this
 * file, You can obtain one at https://mozilla.org/MPL/2.0/.
 */

using System;
using System.Linq;
using OpenMetaverse;
using Xunit;

namespace InWorldz.Phlox.Tests;

/// <summary>
/// The region's "disable scripts" switch (the Region/Estate debug tab and the "debug scene set scripting" console
/// command) stops scripts without removing them: each engine keeps the script and its state, and the script goes on
/// from its state when scripts are allowed again. Each engine runs a script that counts with a timer and says the count.
/// No process-wide state: classes using it run in parallel.
/// </summary>
public class DisableScriptsPauseTests
{
    private const string Counter =
        "integer n; default { state_entry() { llSetTimerEvent(0.1); } timer() { n++; llSay(0, \"n=\" + (string)n); } }";

    private static int[] Counts(SchedulerHarness h)
        => h.Said.Where(s => s.StartsWith("n=")).Select(s => int.Parse(s[2..])).ToArray();

    private static void Disable(SchedulerHarness h)
    {
        // as the viewer's debug request does: the setting first, then the switch
        h.Scene.RegionInfo.RegionSettings.DisableScripts = true;
        h.Scene.ScriptsEnabled = false;
    }

    private static void Enable(SchedulerHarness h)
    {
        h.Scene.RegionInfo.RegionSettings.DisableScripts = false;
        h.Scene.ScriptsEnabled = true;
    }

    private static void StopsKeepsAndGoesOn(SchedulerHarness h, UUID item, Func<bool> pump)
    {
        Assert.True(pump(), "the script never counted to 3");
        h.Scene.ScriptsEnabled = true;

        Disable(h);
        // the engine still has the script: it was paused, not removed
        h.PumpFor(TimeSpan.FromMilliseconds(200));
        Assert.True(HasScript(h, item), "the script was removed");
        int[] before = Counts(h);
        int last = before.Last();

        // a window in which nothing may happen
        h.PumpFor(TimeSpan.FromSeconds(1));
        Assert.Equal(last, Counts(h).Last());
        Assert.True(HasScript(h, item), "the script was removed while disabled");

        Enable(h);
        Assert.True(h.PumpUntil(() => Counts(h).Last() > last, TestWait.Default), "the script never counted again");
        int[] after = Counts(h);
        // it carried on from its count: the next count follows the last one, it did not start again from 1
        Assert.Equal(last + 1, after[before.Length]);
    }

    private static bool HasScript(SchedulerHarness h, UUID item)
    {
        foreach (var engine in h.Scene.RequestModuleInterfaces<OpenSim.Region.Framework.Interfaces.IScriptModule>())
            if (engine.HasScript(item, out _))
                return true;
        return false;
    }

    [Fact]
    public void PhloxStopsScriptsKeepsTheirCountAndGoesOnFromIt()
    {
        using var h = new SchedulerHarness();
        UUID item = h.RezScript(Counter);
        StopsKeepsAndGoesOn(h, item, () => h.PumpUntil(() => Counts(h).Length >= 3, TimeSpan.FromSeconds(30)));
    }

    [Fact]
    public void YEngineStopsScriptsKeepsTheirCountAndGoesOnFromIt()
    {
        using var h = new SchedulerHarness(withYEngine: true);
        UUID item = SchedulerHarnessYEngine.Rez(h, h.Prim, Counter);
        StopsKeepsAndGoesOn(h, item, () => h.PumpUntil(() => Counts(h).Length >= 3, TimeSpan.FromSeconds(30)));
    }

    private const string Other =
        "integer m; default { state_entry() { llSetTimerEvent(0.1); } timer() { m++; llSay(0, \"m=\" + (string)m); } }";

    private static int[] OtherCounts(SchedulerHarness h)
        => h.Said.Where(s => s.StartsWith("m=")).Select(s => int.Parse(s[2..])).ToArray();

    /// <summary>
    /// A script its engine had suspended before scripts were disabled (as a crossing does) is still suspended after
    /// scripts are allowed again, while the other script, which only the switch paused, counts again.
    /// </summary>
    private static void HeldStaysSuspended(SchedulerHarness h, OpenSim.Region.Framework.Interfaces.IScriptModule engine, UUID held, UUID other)
    {
        Assert.True(h.PumpUntil(() => Counts(h).Length >= 3 && OtherCounts(h).Length >= 3, TestWait.Default),
            "the scripts never counted to 3");
        Assert.True(engine.SuspendScript(held));
        h.PumpFor(TimeSpan.FromMilliseconds(200));
        int heldLast = Counts(h).Last();

        Disable(h);
        h.PumpFor(TimeSpan.FromMilliseconds(200));
        int otherLast = OtherCounts(h).Last();
        Enable(h);

        Assert.True(h.PumpUntil(() => OtherCounts(h).Last() > otherLast, TestWait.Default), "the other script never counted again");
        // a window in which the held script must not count
        h.PumpFor(TimeSpan.FromSeconds(1));
        Assert.Equal(heldLast, Counts(h).Last());
        Assert.True(HasScript(h, held));

        // its own resume still lets it go on from its count
        Assert.True(engine.ResumeScript(held));
        Assert.True(h.PumpUntil(() => Counts(h).Last() > heldLast, TestWait.Default), "the held script never counted again");
        Assert.Equal(heldLast + 1, Counts(h).First(c => c > heldLast));
    }

    [Fact]
    public void PhloxLeavesAScriptSuspendedForAnotherReasonSuspendedWhenScriptsAreAllowedAgain()
    {
        using var h = new SchedulerHarness();
        UUID held = h.RezScript(Counter);
        UUID other = h.RezScript(Other);
        HeldStaysSuspended(h, h.Engine, held, other);
    }

    [Fact]
    public void YEngineLeavesAScriptSuspendedForAnotherReasonSuspendedWhenScriptsAreAllowedAgain()
    {
        using var h = new SchedulerHarness(withYEngine: true);
        UUID held = SchedulerHarnessYEngine.Rez(h, h.Prim, Counter);
        UUID other = SchedulerHarnessYEngine.Rez(h, h.Prim, Other);
        HeldStaysSuspended(h, h.YEngine, held, other);
    }

    // One handler that never ends: each count follows a pause, or a long stretch of work.
    private const string Sleeper =
        "integer n; default { state_entry() { while (TRUE) { llSleep(0.1); n++; llSay(0, \"n=\" + (string)n); } } }";
    private const string Worker =
        "integer n; default { state_entry() { while (TRUE) { integer i; for (i = 0; i < 20000; i++); n++; llSay(0, \"n=\" + (string)n); } } }";

    // Always has its next event waiting, so it is never idle.
    private const string Busy =
        "integer e; integer n; default { state_entry() { llMessageLinked(LINK_THIS, 0, \"\", \"\"); } " +
        "link_message(integer a, integer b, string c, key d) { if (++e % 200 == 0) { n++; llSay(0, \"n=\" + (string)n); } " +
        "llMessageLinked(LINK_THIS, 0, \"\", \"\"); } }";

    /// <summary>
    /// A YEngine script whose turn to run came while it was suspended goes on when it is resumed. It was left in a state
    /// that nothing took it out of.
    /// </summary>
    [Theory]
    [InlineData(Sleeper)]
    [InlineData(Worker)]
    [InlineData(Busy)]
    public void YEngineScriptSuspendedWhenItsTurnComesGoesOnWhenResumed(string script)
    {
        using var h = new SchedulerHarness(withYEngine: true);
        UUID item = SchedulerHarnessYEngine.Rez(h, h.Prim, script);
        Assert.True(h.PumpUntil(() => Counts(h).Length >= 3, TestWait.Default), "the script never counted to 3");

        Assert.True(h.YEngine.SuspendScript(item));
        h.PumpFor(TimeSpan.FromMilliseconds(500));
        int last = Counts(h).Last();
        h.PumpFor(TimeSpan.FromMilliseconds(300));
        Assert.Equal(last, Counts(h).Last());

        Assert.True(h.YEngine.ResumeScript(item));
        Assert.True(h.PumpUntil(() => Counts(h).Last() > last, TimeSpan.FromSeconds(20)), "the script never went on");
        Assert.Equal(last + 1, Counts(h).First(c => c > last));
    }

    /// <summary>The same when the resume follows at once, while the engine may still be marking it suspended.</summary>
    [Fact]
    public void YEngineScriptResumedAtOnceGoesOnEveryTime()
    {
        using var h = new SchedulerHarness(withYEngine: true);
        UUID item = SchedulerHarnessYEngine.Rez(h, h.Prim, Busy);
        Assert.True(h.PumpUntil(() => Counts(h).Length >= 1, TestWait.Default), "the script never counted");

        for (int i = 0; i < 50; i++)
        {
            Assert.True(h.YEngine.SuspendScript(item));
            if (i % 3 != 0)
                Thread.Sleep(i % 3);
            Assert.True(h.YEngine.ResumeScript(item));
            int last = Counts(h).Last();
            Assert.True(h.PumpUntil(() => Counts(h).Last() > last, TimeSpan.FromSeconds(20)), $"the script never went on after pause {i + 1}");
        }
    }

    [Fact]
    public void TheViewersDebugRequestAndTheConsoleSwitchDoTheSame()
    {
        // The console command changes only the switch, not the saved setting; the scripts are paused just the same.
        using var h = new SchedulerHarness();
        UUID item = h.RezScript(Counter);
        Assert.True(h.PumpUntil(() => Counts(h).Length >= 3, TestWait.Default));

        h.Scene.ScriptsEnabled = false;
        h.PumpFor(TimeSpan.FromMilliseconds(200));
        int last = Counts(h).Last();
        h.PumpFor(TimeSpan.FromSeconds(1));
        Assert.Equal(last, Counts(h).Last());
        Assert.True(HasScript(h, item));

        h.Scene.ScriptsEnabled = true;
        Assert.True(h.PumpUntil(() => Counts(h).Last() > last, TestWait.Default));
        Assert.Equal(last + 1, Counts(h).First(c => c > last));
    }

    [Fact]
    public void ASwitchSetToTheValueItHasChangesNothing()
    {
        using var h = new SchedulerHarness();
        UUID item = h.RezScript(Counter);
        Assert.True(h.PumpUntil(() => Counts(h).Length >= 3, TestWait.Default));

        h.Scene.ScriptsEnabled = true;
        Assert.True(h.PumpUntil(() => Counts(h).Length >= 5, TestWait.Default));
        Assert.True(HasScript(h, item));
        // never started again from 1
        Assert.Equal(Counts(h).OrderBy(c => c).ToArray(), Counts(h));
    }
}
