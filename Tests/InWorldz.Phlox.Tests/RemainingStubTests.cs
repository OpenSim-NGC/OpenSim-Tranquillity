/* Copyright (c) 2026 Legion Builds
 *
 * This Source Code Form is subject to the terms of the Mozilla Public
 * License, v. 2.0. If a copy of the MPL was not distributed with this
 * file, You can obtain one at https://mozilla.org/MPL/2.0/.
 */

using OpenMetaverse;
using Xunit;

namespace InWorldz.Phlox.Tests;

/// <summary>
/// The remaining stubs: sit flags, llMinEventDelay, the memory profiler, and
/// llRequestSimulatorData beyond the local region. Same method as 7a - wiki page first, upstream
/// body where one exists, Phlox conventions kept - and every test here is red on the tree before
/// the port.
/// </summary>
[Collection("phlox-state")]
public class RemainingStubTests
{
    private readonly ITestOutputHelper _out;
    public RemainingStubTests(ITestOutputHelper o) => _out = o;

    private static string Only(IReadOnlyList<string> said, string prefix)
        => said.FirstOrDefault(s => s.StartsWith(prefix)) ?? "(not said)";

    // ------------------------------------------------------------------ sit flags

    /// <summary>
    /// wiki (https://wiki.secondlife.com/wiki/LlSetLinkSitFlags): llSetLinkSitFlags applies flags to the sit target of a
    /// link, llGetLinkSitFlags reads them. ALLOW_UNSIT and SCRIPTED_ONLY land on the part properties the sit path honours;
    /// NO_COLLIDE and NO_DAMAGE are stored and read back; SIT_TARGET is read-only and comes from the sit target.
    /// </summary>
    [Fact]
    public void SitFlagsSetOnTheLinkReadBackAndReachThePart()
    {
        using var h = new SchedulerHarness();
        h.RezScript(@"default { state_entry() {
            llSetLinkSitFlags(LINK_THIS, SIT_FLAG_ALLOW_UNSIT | SIT_FLAG_NO_DAMAGE);
            llSay(0, ""flags="" + (string)llGetLinkSitFlags(LINK_THIS));
            llSitTarget(<0,0,0.5>, ZERO_ROTATION);
            llSay(0, ""withtarget="" + (string)llGetLinkSitFlags(LINK_THIS));
        } }");
        h.PumpUntil(() => h.Said.Any(s => s.StartsWith("withtarget=")));
        _out.WriteLine("said=[" + string.Join(" | ", h.Said) + "]");

        Assert.Contains("flags=34", h.Said);             // 0x02 | 0x20
        Assert.Contains("withtarget=35", h.Said);         // ... | 0x01 once a sit target exists
        // The bits the region honours today went where the sit path looks for them.
        Assert.True(h.Prim.AllowUnsit);
        Assert.False(h.Prim.ScriptedSitOnly);
    }

    // ------------------------------------------------------------------ llMinEventDelay

    /// <summary>
    /// The engine clock, moved only by the test. The scheduler's floor and llGetTime
    /// (RuntimeState.TotalRuntime) both read it, so how busy the machine is does not change a measured gap.
    /// </summary>
    private sealed class TestClock : IDisposable
    {
        private long m_now = 1_000_000;
        public TestClock() => InWorldz.Phlox.Util.Clock.SetSourceForTesting(() => (ulong)Interlocked.Read(ref m_now));
        public void Advance(int ms) => Interlocked.Add(ref m_now, ms);
        public void Dispose() => InWorldz.Phlox.Util.Clock.SetSourceForTesting(null);
    }

    private const string TouchTimes = @"default {
        state_entry() { llMinEventDelay(1.0); llResetTime(); llSay(0, ""armed""); }
        touch_start(integer n) { llSay(0, ""t="" + (string)llGetTime()); }
    }";

    private static List<float> Starts(SchedulerHarness h)
        => h.Said.Where(s => s.StartsWith("t=")).Select(s => float.Parse(s[2..], System.Globalization.CultureInfo.InvariantCulture)).ToList();

    /// <summary>Runs what the schedulers have to do now, with the clock held still.</summary>
    private static void Settle(SchedulerHarness h)
    {
        for (int i = 0; i < 1000 && h.PumpOnceBusy(); i++) { }
        h.PumpOnce();
    }

    /// <summary>
    /// A harness without llSay's 15 ms chat sleep, which would never end while the test holds the clock still.
    /// </summary>
    private static SchedulerHarness NoChatSleep() => new(cfg => cfg.Configs["InWorldz.Phlox"].Set("ChatThrottle", "false"));

    /// <summary>Rezzes the script and handles one touch at once, which starts the floor.</summary>
    private static UUID ArmedAndTouchedOnce(SchedulerHarness h)
    {
        var item = h.RezScript(TouchTimes);
        Assert.True(h.PumpUntil(() => h.Said.Contains("armed")), "the script never armed");
        h.PostTouch(item);
        Assert.True(h.PumpUntil(() => Starts(h).Count == 1), "the first touch was not handled");
        return item;
    }

    /// <summary>Moves the clock on a millisecond at a time until that many handlers have started, 5 s at most.</summary>
    private List<float> StepUntilStarts(SchedulerHarness h, TestClock clock, int count)
    {
        for (int ms = 0; ms < 5000 && Starts(h).Count < count; ms++)
        {
            clock.Advance(1);
            Settle(h);
        }
        var times = Starts(h);
        _out.WriteLine("touch handler starts at: " + string.Join(", ", times));
        Assert.Equal(count, times.Count);                     // queued, not dropped
        return times;
    }

    private static void AssertFloorBetween(List<float> times)
    {
        for (int i = 1; i < times.Count; i++)
            Assert.True(times[i] - times[i - 1] >= 0.99f, $"handled {times[i] - times[i - 1]:F3}s apart; the floor is 1.0s");
    }

    /// <summary>
    /// wiki (https://wiki.secondlife.com/wiki/LlMinEventDelay): the call fixes the shortest allowed gap between handled
    /// events - a floor between handler starts, events inside the window queued. Two touch_starts posted 10 ms apart with
    /// delay=1.0 must be handled at least 1 s apart, and BOTH must be handled - nothing is dropped.
    /// </summary>
    [Fact]
    public void TwoTouchesTenMillisecondsApartAreHandledAtLeastOneSecondApart()
    {
        using var clock = new TestClock();
        using var h = NoChatSleep();
        var item = ArmedAndTouchedOnce(h);

        clock.Advance(10);
        h.PostTouch(item);
        Settle(h);

        AssertFloorBetween(StepUntilStarts(h, clock, 2));
    }

    /// <summary>An event the floor held back starts a floor of its own, so the one behind it waits too.</summary>
    [Fact]
    public void AHandlerStartedForAHeldTouchStartsTheFloorAgain()
    {
        using var clock = new TestClock();
        using var h = NoChatSleep();
        var item = ArmedAndTouchedOnce(h);

        for (int i = 0; i < 2; i++)
        {
            clock.Advance(10);
            h.PostTouch(item);
            Settle(h);
        }

        AssertFloorBetween(StepUntilStarts(h, clock, 3));
    }

    /// <summary>The floor also holds for an event that waited while the script was suspended.</summary>
    [Fact]
    public void ATouchQueuedWhileSuspendedStillWaitsForTheFloorOnResume()
    {
        using var clock = new TestClock();
        using var h = NoChatSleep();
        var item = ArmedAndTouchedOnce(h);
        Settle(h);

        Assert.True(h.Engine.SuspendScript(item));
        Settle(h);
        clock.Advance(10);
        h.PostTouch(item);
        Settle(h);
        Assert.True(h.Engine.ResumeScript(item));
        Settle(h);

        AssertFloorBetween(StepUntilStarts(h, clock, 2));
    }

    /// <summary>
    /// The end of the floor can come while the script is suspended. The held event must not be started then: it
    /// starts at resume, and that start is the one the next event's floor is counted from.
    /// </summary>
    [Fact]
    public void AFloorThatEndsWhileSuspendedCountsTheNextFloorFromTheResume()
    {
        using var clock = new TestClock();
        using var h = NoChatSleep();
        var item = ArmedAndTouchedOnce(h);

        clock.Advance(10);
        h.PostTouch(item);                  // held by the floor
        Settle(h);
        Assert.True(h.Engine.SuspendScript(item));
        Settle(h);

        clock.Advance(1500);                // the floor ends while suspended
        Settle(h);
        h.PostTouch(item);
        Settle(h);
        clock.Advance(1500);
        Settle(h);
        Assert.Single(Starts(h));           // nothing ran while suspended

        Assert.True(h.Engine.ResumeScript(item));
        Settle(h);

        AssertFloorBetween(StepUntilStarts(h, clock, 3));
    }

    /// <summary>
    /// llMinEventDelay is called from a handler, so a new floor counts from the next handler start on: the gap after
    /// the handler that shortened it is the old floor, the gap after that the new one, and a held event is started
    /// when the new floor ends rather than at a wake left from the old one.
    /// </summary>
    [Fact]
    public void AShorterFloorCountsFromTheNextHandlerStart()
    {
        using var clock = new TestClock();
        using var h = NoChatSleep();
        var item = h.RezScript(@"default {
            state_entry() { llMinEventDelay(1.0); llResetTime(); llSay(0, ""armed""); }
            touch_start(integer n) { llSay(0, ""t="" + (string)llGetTime()); llMinEventDelay(0.2); }
        }");
        Assert.True(h.PumpUntil(() => h.Said.Contains("armed")), "the script never armed");
        h.PostTouch(item);
        Assert.True(h.PumpUntil(() => Starts(h).Count == 1), "the first touch was not handled");

        for (int i = 0; i < 2; i++)
        {
            clock.Advance(10);
            h.PostTouch(item);
            Settle(h);
        }

        var times = StepUntilStarts(h, clock, 3);
        Assert.True(times[1] - times[0] >= 0.99f, $"handled {times[1] - times[0]:F3}s apart; the floor in force was 1.0s");
        Assert.True(times[2] - times[1] >= 0.19f, $"handled {times[2] - times[1]:F3}s apart; the floor is 0.2s");
        Assert.True(times[2] - times[1] < 0.3f, $"handled {times[2] - times[1]:F3}s apart; the held touch waited past the 0.2s floor");
    }

    // ------------------------------------------------------------------ profiler

    /// <summary>
    /// wiki (https://wiki.secondlife.com/wiki/LlGetSPMaxMemory): PROFILE_SCRIPT_MEMORY starts recording; after
    /// PROFILE_NONE, llGetSPMaxMemory gives the highest memory use reached at any moment. Allocating a large list inside
    /// the window must raise the peak above what was used before it; before this the answer was a constant 16384.
    /// </summary>
    [Fact]
    public void TheProfilerReportsThePeakOfMemoryUsedInsideTheWindow()
    {
        using var h = new SchedulerHarness();
        h.RezScript(@"default { state_entry() {
            llSay(0, ""before="" + (string)llGetSPMaxMemory());
            llScriptProfiler(PROFILE_SCRIPT_MEMORY);
            integer base = llGetSPMaxMemory();
            list big; integer i;
            for (i = 0; i < 400; i++) big += [""0123456789abcdef0123456789abcdef""];
            llScriptProfiler(PROFILE_NONE);
            integer peak = llGetSPMaxMemory();
            llSay(0, ""base="" + (string)base);
            llSay(0, ""peak="" + (string)peak);
            llSay(0, ""grew="" + (string)(peak > base + 4000));
        } }");
        h.PumpUntil(() => h.Said.Any(s => s.StartsWith("grew=")));
        _out.WriteLine("said=[" + string.Join(" | ", h.Said) + "]");

        Assert.Contains("before=0", h.Said);              // never profiled: no peak, not 16384
        Assert.Contains("grew=1", h.Said);
    }

    // ------------------------------------------------------------------ llRequestSimulatorData

    /// <summary>wiki: the local region answers "up", a rating string, and a global-position vector.</summary>
    [Fact]
    public void TheLocalRegionAnswersWithTheWikisStrings()
    {
        using var h = new SchedulerHarness();
        h.RezScript(@"default {
            state_entry() {
                llRequestSimulatorData(llGetRegionName(), DATA_SIM_STATUS);
                llRequestSimulatorData(llGetRegionName(), DATA_SIM_RATING);
                llRequestSimulatorData(llGetRegionName(), DATA_SIM_POS);
            }
            dataserver(key q, string d) { llSay(0, ""ds="" + d); }
        }");
        h.PumpUntil(() => h.Said.Count(s => s.StartsWith("ds=")) >= 3);   // three calls, 1 s sleep each
        _out.WriteLine("said=[" + string.Join(" | ", h.Said) + "]");

        Assert.Contains("ds=up", h.Said);
        Assert.Contains(h.Said, s => s == "ds=PG" || s == "ds=MATURE" || s == "ds=ADULT" || s == "ds=UNKNOWN");
        // A vector, in metres: the test region sits at 1000,1000 region units.
        Assert.Contains(h.Said, s => s.StartsWith("ds=<256000") );
    }

    /// <summary>
    /// wiki: an unknown region answers DATA_SIM_STATUS "unknown" and DATA_SIM_RATING "UNKNOWN", the values in the
    /// wiki's tables (as YEngine answers). Before this the call returned NULL_KEY and raised nothing at all.
    /// </summary>
    [Fact]
    public void AnUnknownRegionStillRaisesTheDataserverEvent()
    {
        using var h = new SchedulerHarness();
        h.RezScript(@"default {
            state_entry() {
                key q = llRequestSimulatorData(""No Such Region"", DATA_SIM_STATUS);
                llSay(0, ""key="" + (string)(q != NULL_KEY));
                llRequestSimulatorData(""No Such Region"", DATA_SIM_RATING);
            }
            dataserver(key q, string d) { llSay(0, ""ds="" + d); }
        }");
        h.PumpUntil(() => h.Said.Contains("key=1") && h.Said.Contains("ds=unknown") && h.Said.Contains("ds=UNKNOWN"));
        _out.WriteLine("said=[" + string.Join(" | ", h.Said) + "]");

        Assert.Contains("key=1", h.Said);
        Assert.Contains("ds=unknown", h.Said);
        Assert.Contains("ds=UNKNOWN", h.Said);
    }
}
