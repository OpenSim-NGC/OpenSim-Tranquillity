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
        private volatile bool m_stepOnRead;
        public TestClock() => InWorldz.Phlox.Util.Clock.SetSourceForTesting(
            () => m_stepOnRead ? (ulong)Interlocked.Increment(ref m_now) : (ulong)Interlocked.Read(ref m_now));
        public void Advance(int ms) => Interlocked.Add(ref m_now, ms);
        /// <summary>While on, every read of the clock moves it on 1 ms, so two reads in one pass see different times.</summary>
        public bool StepOnRead { set => m_stepOnRead = value; }
        public long Now => Interlocked.Read(ref m_now);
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

    private const string TouchSequence = @"default {
        state_entry() { llMinEventDelay(1.0); llSay(0, ""armed""); }
        on_rez(integer p) { llSay(0, ""R""); }
        touch_start(integer n) { llSay(0, ""S""); }
        touch(integer n) { llSay(0, ""T""); }
        touch_end(integer n) { llSay(0, ""E""); }
    }";

    /// <summary>
    /// The scheduler reads the clock once to wake a script whose held event's floor has ended and again to decide
    /// whether a newly posted event may start. A touch_end posted while the floor holds a touch_start must still run
    /// after it when the floor ends between those two reads: the events keep the order they were posted in, and the
    /// touch() repeat (https://wiki.secondlife.com/wiki/Touch) ends with touch_end. The clock moves 1 ms on each read
    /// during the pass that takes the touch_end, started a few milliseconds before the floor ends, so for one of the
    /// offsets the floor ends between the two reads.
    /// </summary>
    [Fact]
    public void ATouchEndPostedAsTheFloorEndsRunsAfterTheHeldTouchStart()
    {
        var wrong = new List<string>();
        for (int before = 1; before <= 8; before++)
        {
            using var clock = new TestClock();
            using var h = NoChatSleep();
            var item = h.RezScript(TouchSequence);
            Assert.True(h.PumpUntil(() => h.Said.Contains("armed")), "the script never armed");
            h.PostEventOf(item, InWorldz.Phlox.Types.SupportedEventList.Events.ON_REZ);
            Assert.True(h.PumpUntil(() => h.Said.Contains("R")), "on_rez was not handled");
            long floorEnd = clock.Now + 1000;

            clock.Advance(10);
            h.PostTouch(item);                          // held by the floor on_rez started
            Settle(h);
            Assert.DoesNotContain("S", h.Said);

            long target = floorEnd - before;
            while (clock.Now + 10 <= target) { clock.Advance(10); Settle(h); }
            clock.Advance((int)(target - clock.Now));
            Settle(h);
            Assert.DoesNotContain("S", h.Said);

            h.PostEventOf(item, InWorldz.Phlox.Types.SupportedEventList.Events.TOUCH_END);
            clock.StepOnRead = true;
            h.ExeWakeUpTime();                          // one pass of the execution scheduler
            clock.StepOnRead = false;

            for (int ms = 0; ms < 7000; ms += 5) { clock.Advance(5); Settle(h); }

            var seq = h.Said.Where(s => s is "S" or "T" or "E").ToList();
            string line = $"{before} ms before the floor ends: " + string.Join(" ", seq);
            _out.WriteLine(line);
            int s = seq.IndexOf("S"), e = seq.IndexOf("E");
            if (s < 0 || e < 0 || s > e || seq.Count(x => x == "E") != 1 || seq.LastIndexOf("T") > e)
                wrong.Add(line);
        }
        Assert.True(wrong.Count == 0, "touch_start must run before touch_end and no touch() may follow touch_end; "
            + string.Join("; ", wrong));
    }

    private const string FullQueueScript = @"default {
        state_entry() { llMinEventDelay(0.2); llSay(0, ""armed""); }
        on_rez(integer p) { llSay(0, ""R""); }
        touch_start(integer n) { llSay(0, ""S""); }
        touch(integer n) { llSay(0, ""T""); }
        touch_end(integer n) { llSay(0, ""E""); }
        changed(integer c) { llSay(0, ""C""); }
    }";

    /// <summary>
    /// Rezzes the script, lets the clock pass any floor a start-up event began, then handles an on_rez, which starts a
    /// floor of its own. Returns the item.
    /// </summary>
    private static UUID RezzedWithAFloorRunning(SchedulerHarness h, TestClock clock, string source)
    {
        var item = h.RezScript(source);
        Assert.True(h.PumpUntil(() => h.Said.Contains("armed")), "the script never armed");
        for (int ms = 0; ms < 500; ms += 10) { clock.Advance(10); Settle(h); }   // past any floor a start-up event began
        h.PostEventOf(item, InWorldz.Phlox.Types.SupportedEventList.Events.ON_REZ);
        Assert.True(h.PumpUntil(() => h.Said.Contains("R")), "on_rez was not handled: " + string.Join(" ", h.Said));
        return item;
    }

    /// <summary>
    /// The touch() repeat (https://wiki.secondlife.com/wiki/Touch) ends with touch_end. A touch_end that arrives at a full
    /// queue (64 events) is dropped like any other event, but it has ended the touch when it arrived, so the touch_start
    /// the floor still holds in the queue must not start the repeat again when it runs. Here the floor holds a
    /// touch_start, 63 changed events fill the queue behind it, and a touch_end follows: no touch() may come after it,
    /// whether the touch_end itself was queued or not.
    /// </summary>
    [Fact]
    public void ATouchEndArrivingAtAFullQueueStillStopsTheTouchRepeat()
    {
        using var clock = new TestClock();
        using var h = NoChatSleep();
        var item = RezzedWithAFloorRunning(h, clock, FullQueueScript);
        int changedBefore = h.Said.Count(s => s == "C");

        clock.Advance(10);
        h.PostTouch(item);                              // held by the floor on_rez started
        for (int i = 0; i < 63; i++)
            h.PostEventOf(item, InWorldz.Phlox.Types.SupportedEventList.Events.CHANGED);
        h.PostEventOf(item, InWorldz.Phlox.Types.SupportedEventList.Events.TOUCH_END);
        Settle(h);
        Assert.DoesNotContain("S", h.Said);             // so everything said from here on came after the touch_end

        for (int ms = 0; ms < 20000; ms += 10) { clock.Advance(10); Settle(h); }

        var seq = h.Said.Where(s => s is "S" or "T" or "E" or "C").ToList();
        string line = string.Join(" ", seq.Where(s => s != "C")) + $" ({seq.Count(s => s == "C") - changedBefore} changed)";
        _out.WriteLine(line);
        int s = seq.IndexOf("S"), e = seq.IndexOf("E");
        Assert.True(s >= 0, "touch_start must run: " + line);
        Assert.True(e < 0 || e > s, "a touch_end that runs must run after touch_start: " + line);
        Assert.True(!seq.Contains("T"), "no touch() may follow the touch_end: " + line);
    }

    /// <summary>
    /// SL drops events past 64 in a script's queue, and a touch_end is no exception: touch_ends sent over and over at a
    /// full queue are dropped and the queue stays at its limit.
    /// </summary>
    [Fact]
    public void AFloodOfTouchEndsAtAFullQueueLeavesTheQueueAtItsLimit()
    {
        using var clock = new TestClock();
        using var h = NoChatSleep();
        var item = RezzedWithAFloorRunning(h, clock, FullQueueScript);

        clock.Advance(10);
        h.PostTouch(item);                              // held by the floor on_rez started
        for (int i = 0; i < 63; i++)
            h.PostEventOf(item, InWorldz.Phlox.Types.SupportedEventList.Events.CHANGED);
        for (int i = 0; i < 200; i++)
            h.PostEventOf(item, InWorldz.Phlox.Types.SupportedEventList.Events.TOUCH_END);
        Settle(h);

        var st = (InWorldz.Phlox.VM.RuntimeState)h.StateOf(item);
        int queued;
        lock (st.EventQueueLock) queued = st.EventQueue.Count;
        _out.WriteLine($"queued after the flood: {queued}");
        Assert.DoesNotContain("S", h.Said);             // the floor still holds the queue as it was filled
        Assert.Equal(64, queued);
    }

    /// <summary>
    /// A script with touch_start() and touch() but no touch_end(): the touch_end has no handler and is dropped, but it still
    /// ends the touch() repeat (https://wiki.secondlife.com/wiki/Touch), so the touch_start the floor held does not start
    /// the repeat again when it runs.
    /// </summary>
    [Fact]
    public void ATouchEndWithNoHandlerStillEndsTheRepeatOfAHeldTouchStart()
    {
        using var clock = new TestClock();
        using var h = NoChatSleep();
        var item = RezzedWithAFloorRunning(h, clock, @"default {
            state_entry() { llMinEventDelay(1.0); llSay(0, ""armed""); }
            on_rez(integer p) { llSay(0, ""R""); }
            touch_start(integer n) { llSay(0, ""S""); }
            touch(integer n) { llSay(0, ""T""); }
        }");

        clock.Advance(10);
        h.PostTouch(item);                              // held by the floor on_rez started
        clock.Advance(10);
        h.PostEventOf(item, InWorldz.Phlox.Types.SupportedEventList.Events.TOUCH_END);
        Settle(h);
        Assert.DoesNotContain("S", h.Said);

        for (int ms = 0; ms < 7000; ms += 10) { clock.Advance(10); Settle(h); }

        var seq = h.Said.Where(s => s is "S" or "T").ToList();
        string line = string.Join(" ", seq);
        _out.WriteLine(line);
        Assert.True(seq.Contains("S"), "touch_start must run: " + line);
        Assert.True(!seq.Contains("T"), "no touch() may follow the touch_end: " + line);
    }

    /// <summary>
    /// A touch_start that arrives while the script is held for a crossing is queued without changing the touch state, and
    /// changes it when it is taken. When the crossing fails while the script is busy (here asleep in llSleep) and the
    /// touch_end arrives before the script has taken that touch_start, the touch_end is the later event: the touch has
    /// ended, and the touch_start taken after it must not start the touch() repeat (https://wiki.secondlife.com/wiki/Touch).
    /// </summary>
    [Fact]
    public void ATouchEndAfterAFailedCrossingEndsATouchStartQueuedDuringTheHold()
    {
        using var clock = new TestClock();
        using var h = NoChatSleep();
        var item = h.RezScript(@"default {
            state_entry() { llSay(0, ""armed""); }
            on_rez(integer p) { llSay(0, ""R""); llSleep(2.0); llSay(0, ""W""); }
            touch_start(integer n) { llSay(0, ""S""); }
            touch(integer n) { llSay(0, ""T""); }
            touch_end(integer n) { llSay(0, ""E""); }
        }");
        Assert.True(h.PumpUntil(() => h.Said.Contains("armed")), "the script never armed");
        h.PostEventOf(item, InWorldz.Phlox.Types.SupportedEventList.Events.ON_REZ);
        Assert.True(h.PumpUntil(() => h.Said.Contains("R")), "on_rez was not handled: " + string.Join(" ", h.Said));
        Settle(h);                                      // asleep in llSleep, which the stopped clock does not end

        h.RequestCrossingHold(true);
        Settle(h);
        clock.Advance(10);
        h.PostTouch(item);                              // queued by the hold
        Settle(h);
        h.RequestCrossingHold(false);                   // the crossing failed; the script is still asleep
        Settle(h);
        clock.Advance(10);
        h.PostEventOf(item, InWorldz.Phlox.Types.SupportedEventList.Events.TOUCH_END);
        Settle(h);
        Assert.DoesNotContain("W", h.Said);             // still asleep: both touch events wait in its queue
        Assert.DoesNotContain("S", h.Said);

        for (int ms = 0; ms < 7000; ms += 10) { clock.Advance(10); Settle(h); }

        var seq = h.Said.Where(s => s is "S" or "T" or "E").ToList();
        string line = string.Join(" ", seq);
        _out.WriteLine(line);
        int s = seq.IndexOf("S"), e = seq.IndexOf("E");
        Assert.True(s >= 0 && e > s, "touch_start must run, then touch_end: " + line);
        Assert.True(seq.LastIndexOf("T") < e, "no touch() may follow touch_end: " + line);
    }

    /// <summary>
    /// A touch_end that arrives while the script is stopped is dropped, but it still ends the touch: when the script is
    /// started again the touch() repeat (https://wiki.secondlife.com/wiki/Touch) does not come back. A grab update after
    /// the start is then a new touch() of its own (FoldGrabUpdate), not data for a repeat that should have ended, so at
    /// most that one touch() follows.
    /// </summary>
    [Fact]
    public void ATouchEndThatArrivesWhileTheScriptIsStoppedEndsTheRepeat()
    {
        using var clock = new TestClock();
        using var h = NoChatSleep();
        var item = h.RezScript(@"default {
            state_entry() { llSay(0, ""armed""); }
            touch_start(integer n) { llSay(0, ""S""); }
            touch(integer n) { llSay(0, ""T""); }
            touch_end(integer n) { llSay(0, ""E""); }
        }");
        Assert.True(h.PumpUntil(() => h.Said.Contains("armed")), "the script never armed");
        h.PostTouch(item);
        Assert.True(h.PumpUntil(() => h.Said.Contains("S")), "touch_start was not handled");

        h.Scene.EventManager.TriggerStopScript(h.Prim.LocalId, item);   // the viewer's Running box unticked
        var st = (InWorldz.Phlox.VM.RuntimeState)h.StateOf(item);
        Assert.True(h.PumpUntil(() => !st.Enabled), "the script did not stop");
        h.PostEventOf(item, InWorldz.Phlox.Types.SupportedEventList.Events.TOUCH_END);
        Settle(h);
        h.Scene.EventManager.TriggerStartScript(h.Prim.LocalId, item);
        Assert.True(h.PumpUntil(() => st.Enabled), "the script did not start");
        Settle(h);
        int before = h.Said.Count(s => s == "T");

        h.PostGrabUpdate(item);
        for (int ms = 0; ms < 2000; ms += 10) { clock.Advance(10); Settle(h); }

        int after = h.Said.Count(s => s == "T") - before;
        _out.WriteLine($"touch() after the start: {after}; said: " + string.Join(" ", h.Said));
        Assert.DoesNotContain("E", h.Said);             // the touch_end was dropped: the script was stopped
        Assert.True(after <= 1, $"the touch() repeat came back after the start: {after} touch() in 2 s");
    }

    private const string TouchNoDelay = @"default {
        state_entry() { llSay(0, ""armed""); }
        touch_start(integer n) { llSay(0, ""S""); }
        touch(integer n) { llSay(0, ""T""); }
        touch_end(integer n) { llSay(0, ""E""); }
    }";

    /// <summary>The touch events said so far, and the check that none is a touch() after the last touch_end.</summary>
    private void AssertNoTouchAfterTouchEnd(SchedulerHarness h)
    {
        var seq = h.Said.Where(s => s is "S" or "T" or "E").ToList();
        string line = string.Join(" ", seq);
        _out.WriteLine(line);
        int s = seq.IndexOf("S"), e = seq.LastIndexOf("E");
        Assert.True(s >= 0 && e > s, "touch_start must run, then touch_end: " + line);
        Assert.True(seq.LastIndexOf("T") < e, "no touch() may follow touch_end: " + line);
    }

    /// <summary>
    /// The touch() repeat (https://wiki.secondlife.com/wiki/Touch) ends with touch_end. Each pass of the scheduler wakes
    /// the sleeping scripts before it takes the events posted since the last pass, so a repeat that falls due in the pass
    /// that takes the touch_end is posted while the touch is still on, and arrives behind the touch_end. It must not run.
    /// </summary>
    [Fact]
    public void ATouchRepeatDueInThePassThatTakesTheTouchEndDoesNotRunAfterIt()
    {
        using var clock = new TestClock();
        using var h = NoChatSleep();
        var item = h.RezScript(TouchNoDelay);
        Assert.True(h.PumpUntil(() => h.Said.Contains("armed")), "the script never armed");
        h.PostTouch(item);
        Settle(h);
        Assert.Contains("S", h.Said);
        Assert.DoesNotContain("T", h.Said);             // the clock is still, so the repeat is not due yet

        clock.Advance(100);                             // the repeat falls due...
        h.PostEventOf(item, InWorldz.Phlox.Types.SupportedEventList.Events.TOUCH_END);   // ...in the pass that takes this
        Settle(h);
        for (int ms = 0; ms < 2000; ms += 10) { clock.Advance(10); Settle(h); }

        AssertNoTouchAfterTouchEnd(h);
    }

    /// <summary>
    /// A grab update the region sends after the touch_end (the viewer's last ObjectGrabUpdate can arrive after its
    /// ObjectDeGrab) belongs to the touch that has ended: it is not a touch() of its own.
    /// </summary>
    [Fact]
    public void AGrabUpdateThatArrivesAfterTheTouchEndIsNotATouchOfItsOwn()
    {
        using var clock = new TestClock();
        using var h = NoChatSleep();
        var item = h.RezScript(TouchNoDelay);
        Assert.True(h.PumpUntil(() => h.Said.Contains("armed")), "the script never armed");
        h.PostTouch(item);
        Settle(h);
        Assert.Contains("S", h.Said);

        h.PostEventOf(item, InWorldz.Phlox.Types.SupportedEventList.Events.TOUCH_END);
        h.PostGrabUpdate(item);
        Settle(h);
        for (int ms = 0; ms < 2000; ms += 10) { clock.Advance(10); Settle(h); }

        AssertNoTouchAfterTouchEnd(h);
    }

    /// <summary>
    /// A touch() that arrived while the touch was on keeps its place in the queue: with llMinEventDelay holding every
    /// event, the touch_start, a repeat and the touch_end run in that order, the touch() before the touch_end.
    /// </summary>
    [Fact]
    public void ATouchQueuedBeforeItsTouchEndStillRunsBeforeIt()
    {
        using var clock = new TestClock();
        using var h = NoChatSleep();
        var item = RezzedWithAFloorRunning(h, clock, TouchSequence);

        clock.Advance(10);
        h.PostTouch(item);                              // held by the floor on_rez started; the touch is on
        Settle(h);
        clock.Advance(100);                             // the repeat falls due and is held behind the touch_start
        Settle(h);
        h.PostEventOf(item, InWorldz.Phlox.Types.SupportedEventList.Events.TOUCH_END);
        Settle(h);
        Assert.DoesNotContain("S", h.Said);

        for (int ms = 0; ms < 5000; ms += 10) { clock.Advance(10); Settle(h); }

        var seq = h.Said.Where(s => s is "S" or "T" or "E").ToList();
        string line = string.Join(" ", seq);
        _out.WriteLine(line);
        Assert.Equal("S T E", line);
    }

    /// <summary>
    /// Events that arrive while a script is held for a crossing are queued without the touch check, and are checked when
    /// they are taken. A grab update queued after the touch_end is then taken after the touch has ended and must not run;
    /// one queued between the touch_start and the touch_end still does.
    /// </summary>
    [Fact]
    public void AGrabUpdateQueuedDuringACrossingAfterItsTouchEndDoesNotRun()
    {
        using var clock = new TestClock();
        using var h = NoChatSleep();
        var item = h.RezScript(TouchNoDelay);
        Assert.True(h.PumpUntil(() => h.Said.Contains("armed")), "the script never armed");
        Settle(h);

        h.RequestCrossingHold(true);
        Settle(h);
        h.PostTouch(item);
        h.PostGrabUpdate(item);
        h.PostEventOf(item, InWorldz.Phlox.Types.SupportedEventList.Events.TOUCH_END);
        h.PostGrabUpdate(item);
        Settle(h);
        Assert.DoesNotContain("S", h.Said);             // all four wait in the script's queue
        h.RequestCrossingHold(false);                   // the crossing failed: the script takes them here
        Settle(h);
        for (int ms = 0; ms < 2000; ms += 10) { clock.Advance(10); Settle(h); }

        var seq = h.Said.Where(s => s is "S" or "T" or "E").ToList();
        string line = string.Join(" ", seq);
        _out.WriteLine(line);
        Assert.Equal("S T E", line);
    }

    /// <summary>
    /// A touch that starts while the script is stopped is a new touch: when the script is started again while it is still
    /// held, the region's grab updates reach it as touch() events, although the touch before ended with a touch_end.
    /// </summary>
    [Fact]
    public void ATouchStartedWhileTheScriptIsStoppedIsANewTouchWhenItStartsAgain()
    {
        using var clock = new TestClock();
        using var h = NoChatSleep();
        var item = h.RezScript(TouchNoDelay);
        Assert.True(h.PumpUntil(() => h.Said.Contains("armed")), "the script never armed");
        h.PostTouch(item);
        Settle(h);
        h.PostEventOf(item, InWorldz.Phlox.Types.SupportedEventList.Events.TOUCH_END);
        Settle(h);
        Assert.Contains("E", h.Said);                   // the first touch has ended

        h.Scene.EventManager.TriggerStopScript(h.Prim.LocalId, item);
        var st = (InWorldz.Phlox.VM.RuntimeState)h.StateOf(item);
        Assert.True(h.PumpUntil(() => !st.Enabled), "the script did not stop");
        h.PostTouch(item);                              // a second touch starts while it is stopped
        Settle(h);
        h.Scene.EventManager.TriggerStartScript(h.Prim.LocalId, item);
        Assert.True(h.PumpUntil(() => st.Enabled), "the script did not start");
        Settle(h);
        int before = h.Said.Count(s => s == "T");

        h.PostGrabUpdate(item);
        Settle(h);

        _out.WriteLine(string.Join(" ", h.Said));
        Assert.True(h.Said.Count(s => s == "T") > before, "the grab update of the touch still held was dropped");
    }

    /// <summary>
    /// A script whose touch was never started, because the state that took the touch_start had no touch() handler, still
    /// gets the region's grab updates as touch() events once it is in a state that has one (PhloxEngine.OnObjectGrabbing).
    /// </summary>
    [Fact]
    public void AScriptThatEntersAStateWithTouchWhileHeldGetsTheGrabUpdates()
    {
        using var clock = new TestClock();
        using var h = NoChatSleep();
        var item = h.RezScript(@"default {
            state_entry() { llSay(0, ""armed""); }
            touch_start(integer n) { llSay(0, ""S""); state held; }
        }
        state held {
            state_entry() { llSay(0, ""H""); }
            touch(integer n) { llSay(0, ""T""); }
        }");
        Assert.True(h.PumpUntil(() => h.Said.Contains("armed")), "the script never armed");
        h.PostTouch(item);
        Settle(h);
        Assert.Contains("H", h.Said);

        h.PostGrabUpdate(item);
        Settle(h);

        _out.WriteLine(string.Join(" ", h.Said));
        Assert.Contains("T", h.Said);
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
