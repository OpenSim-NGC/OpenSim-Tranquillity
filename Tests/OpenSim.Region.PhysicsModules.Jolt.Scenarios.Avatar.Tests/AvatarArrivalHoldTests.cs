/* Copyright (c) 2026 Legion Builds
 *
 * This Source Code Form is subject to the terms of the Mozilla Public
 * License, v. 2.0. If a copy of the MPL was not distributed with this
 * file, You can obtain one at https://mozilla.org/MPL/2.0/.
 */

using System.Globalization;
using System.Runtime.CompilerServices;
using Nini.Config;
using OpenMetaverse;
using OpenSim.Region.PhysicsModules.Jolt.Harness;
using OpenSim.Region.PhysicsModules.SharedBase;
using Xunit;

namespace OpenSim.Region.PhysicsModules.Jolt.Tests;

/// <summary>
/// A held movement key reaches the region an avatar crosses into a moment after the avatar does: the viewer's first
/// AgentUpdate there carries no key, and the held key comes about a round trip and a frame or two later. The avatar keeps
/// the velocity it arrived with through that moment (SetArrivalMomentum), for a time set by the viewer's round trip, and
/// one with no key stops within a stated distance. With a short round trip that is no further than a key let go inside a
/// region takes it, where the region keeps the movement request for 250 ms after the release. Each step here is one
/// 1/45 s physics step. Serial with the other native tests: every scene steps a real backend on the shared job pool.
/// </summary>
[Collection(JoltNativeSerial.Name)]
public class AvatarArrivalHoldTests
{
    private readonly ITestOutputHelper _out;
    public AvatarArrivalHoldTests(ITestOutputHelper output) { _out = output; }

    private void Say(string line) { _out.WriteLine(line); Console.WriteLine(line); }
    private static string F(double v) => v.ToString("0.000", CultureInfo.InvariantCulture);

    private const float Step = 1f / 45f;
    private const int Size = 256;
    private const float Ground = 25f;
    private const float Altitude = 40f;
    private const float Request = 4.096f;              // the request core makes for a held forward key
    private const int ReleaseDelaySteps = 11;          // steps (0.244 s) inside the 250 ms core keeps a released request

    private static readonly float StandHalf = JoltCharacter.StandHalfFor(Run.AvatarSize);

    // The time the region holds an arrival for at each round trip these cases use: the round trip and 0.1 s, between
    // 0.15 and 0.5 s (RiderArrivalVelocityTests checks that the region hands the engine these).
    private static float HoldFor(int roundTripMs) => roundTripMs switch
    {
        0 or 20 => 0.15f,
        120 => 0.22f,
        350 => 0.45f,
        2000 => 0.5f,
        _ => throw new ArgumentOutOfRangeException(nameof(roundTripMs)),
    };

    // The time the engine measures an arrival's hold on. It moves only as a test moves it.
    private sealed class Clock : TimeProvider
    {
        public double Seconds;
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
        public override long GetTimestamp() => (long)Math.Round(Seconds * TimeSpan.TicksPerSecond);
    }

    private static readonly ConditionalWeakTable<JoltScene, Clock> Clocks = new();

    private static Clock ClockOf(JoltScene scene)
    {
        Assert.True(Clocks.TryGetValue(scene, out Clock? clock));
        return clock!;
    }

    private static JoltScene NewScene(int physicsStepRate = 0, float heartbeat = Step)
    {
        var config = new IniConfigSource();
        IConfig startup = config.AddConfig("Startup");
        startup.Set("physics", "Jolt");
        startup.Set("meshing", "Meshmerizer");
        config.AddConfig("Jolt").Set("PhysicsStepRate", physicsStepRate.ToString(CultureInfo.InvariantCulture));
        var scene = new JoltScene();
        scene.Initialise(config);
        var heights = new float[Size * Size];
        Array.Fill(heights, Ground);
        var clock = new Clock();
        Clocks.Add(scene, clock);
        scene.AvatarArrivalClock = clock;
        scene.InitialiseWithoutScene("Test Region", Size, Size, heights, 20f, heartbeat);
        return scene;
    }

    private static JoltCharacter NewAvatar(JoltScene scene, bool flying)
    {
        float z = Ground + StandHalf + (flying ? Altitude : 0.01f);
        PhysicsActor pa = scene.AddAvatar(99u, "Test User", new Vector3(50f, 128f, z), Run.AvatarSize, 0f, flying);
        pa.SubscribeEvents(100);
        var av = Assert.IsType<JoltCharacter>(pa);
        av.Flying = flying;
        return av;
    }

    // The crossing hand-over, at time 0 on the test's clock.
    private static void Arrive(JoltScene scene, JoltCharacter av, Vector3 momentum, float holdSeconds)
    {
        ClockOf(scene).Seconds = 0;
        av.SetArrivalMomentum(momentum, holdSeconds);
    }

    // Steps the scene once and returns the avatar's horizontal speed over that step (m/s).
    private static double Advance(JoltScene scene, JoltCharacter av)
    {
        Vector3 a = av.Position;
        ClockOf(scene).Seconds += Step;
        scene.Simulate(Step);
        return new Vector2(av.Position.X - a.X, av.Position.Y - a.Y).Length() / Step;
    }

    private static double HoldForwardToSteady(JoltScene scene, JoltCharacter av)
    {
        for (int i = 0; i < 20; i++)
            Advance(scene, av);
        av.TargetVelocity = new Vector3(Request, 0f, 0f);
        for (int i = 0; i < 90; i++)
            Advance(scene, av);
        return Advance(scene, av);
    }

    private static double SteadySpeed(bool flying)
    {
        JoltScene scene = NewScene();
        try { return HoldForwardToSteady(scene, NewAvatar(scene, flying)); }
        finally { scene.Dispose(); }
    }

    // How far a key let go inside a region takes an avatar: the request stays for core's release delay, then goes.
    private static double ReleaseDistance(bool flying)
    {
        JoltScene scene = NewScene();
        try
        {
            JoltCharacter av = NewAvatar(scene, flying);
            HoldForwardToSteady(scene, av);
            float from = av.Position.X;
            for (int i = 0; i < ReleaseDelaySteps; i++)
                Advance(scene, av);
            av.TargetVelocity = Vector3.Zero;
            for (int i = 0; i < 135; i++)
                Advance(scene, av);
            return av.Position.X - from;
        }
        finally { scene.Dispose(); }
    }

    // The key arrives after 6, 9, 16 and 19 steps: 0.133, 0.200, 0.356 and 0.422 s. For round trips of 120 and 350 ms
    // that is the round trip itself, and the round trip with two 30 fps frames on top. A round trip of 0 gets the
    // shortest wait.
    [Theory]
    [InlineData(false, 0, 6)]
    [InlineData(true, 0, 6)]
    [InlineData(false, 120, 6)]
    [InlineData(true, 120, 6)]
    [InlineData(false, 120, 9)]
    [InlineData(true, 120, 9)]
    [InlineData(false, 350, 16)]
    [InlineData(true, 350, 16)]
    [InlineData(false, 350, 19)]
    [InlineData(true, 350, 19)]
    public void An_arriving_avatar_keeps_its_speed_until_its_held_key_reaches_the_region(bool flying, int roundTripMs, int keyArrivesAfter)
    {
        double speed = SteadySpeed(flying);
        JoltScene scene = NewScene();
        try
        {
            JoltCharacter av = NewAvatar(scene, flying);
            // a crossing arrival: the avatar is made, then given the velocity it crossed with; the first AgentUpdate
            // has no key, which sends the engine no new movement request
            Arrive(scene, av, new Vector3((float)speed, 0f, 0f), HoldFor(roundTripMs));
            double lowest = double.MaxValue;
            for (int i = 0; i < 30; i++)
            {
                if (i == keyArrivesAfter)
                    av.TargetVelocity = new Vector3(Request, 0f, 0f);
                lowest = Math.Min(lowest, Advance(scene, av));
            }
            Say($"HOLD round trip {roundTripMs} ms, key after {keyArrivesAfter} steps, flying {flying}: lowest {F(lowest)} m/s, steady {F(speed)} m/s");
            Assert.True(lowest >= speed - 0.15, $"it slowed to {F(lowest)} m/s from {F(speed)} m/s");
        }
        finally { scene.Dispose(); }
    }

    // As a region runs with 45 Hz physics steps: heartbeats of 0.0908 s, four or five steps at a time. The first heartbeat
    // after an arrival comes 0.009 s after it, and its steps mostly cover time from before it. The hold counts from the
    // arrival, so a key 0.44 s after it, inside the 0.45 s of a 350 ms round trip, still finds the avatar at speed.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_key_just_inside_the_hold_keeps_the_speed_when_steps_run_in_heartbeats(bool flying)
    {
        const float Heartbeat = 0.0908f;
        const double FirstBeat = 0.009;   // from the arrival to the first heartbeat after it
        const double KeyAt = 0.44;
        double speed = SteadySpeed(flying);
        JoltScene scene = NewScene(45, Heartbeat);
        try
        {
            JoltCharacter av = NewAvatar(scene, flying);
            Assert.True(scene.Substepping);
            for (int i = 0; i < 10; i++)
                scene.Simulate(Heartbeat);   // on the ground, or in the air, before it is given the velocity
            Arrive(scene, av, new Vector3((float)speed, 0f, 0f), HoldFor(350));
            double lowest = double.MaxValue;
            bool keyed = false;
            for (int beat = 0; beat < 10; beat++)
            {
                double now = FirstBeat + beat * Heartbeat;
                if (!keyed && now >= KeyAt)
                {
                    av.TargetVelocity = new Vector3(Request, 0f, 0f);   // it reached the region at KeyAt, before this heartbeat
                    keyed = true;
                }
                ClockOf(scene).Seconds = now;
                long stepsBefore = scene.Substeps.Steps;
                float from = av.Position.X;
                scene.Simulate(Heartbeat);
                long steps = scene.Substeps.Steps - stepsBefore;
                Assert.InRange(steps, 4, 5);
                lowest = Math.Min(lowest, (av.Position.X - from) / (steps / 45.0));
            }
            Say($"HOLD heartbeats, key at {F(KeyAt)} s, hold {F(HoldFor(350))} s, flying {flying}: lowest {F(lowest)} m/s, steady {F(speed)} m/s");
            Assert.True(lowest >= speed - 0.15, $"it slowed to {F(lowest)} m/s from {F(speed)} m/s");
        }
        finally { scene.Dispose(); }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void An_arriving_avatar_whose_key_was_let_go_stops_within_the_distance_of_a_release(bool flying)
    {
        double speed = SteadySpeed(flying);
        double release = ReleaseDistance(flying);
        JoltScene scene = NewScene();
        try
        {
            JoltCharacter av = NewAvatar(scene, flying);
            float from = av.Position.X;
            Arrive(scene, av, new Vector3((float)speed, 0f, 0f), HoldFor(20));
            for (int i = 0; i < 135; i++)
                Advance(scene, av);
            double travelled = av.Position.X - from;
            double last = Advance(scene, av);
            Say($"HOLD no key ever, flying {flying}: travelled {F(travelled)} m, a release inside a region {F(release)} m, at {F(speed)} m/s");
            Assert.True(last < 0.1, $"it is still moving at {F(last)} m/s");
            Assert.True(travelled <= release, $"it went {F(travelled)} m against {F(release)} m for a release inside a region");
        }
        finally { scene.Dispose(); }
    }

    // With no key the avatar goes about as far as its arrival speed takes it in the wait and the fade's 0.1 s: 0.55 s at
    // a 350 ms round trip, and no more than 0.6 s however long the round trip is.
    [Theory]
    [InlineData(false, 350, 0.55)]
    [InlineData(true, 350, 0.55)]
    [InlineData(false, 2000, 0.6)]
    [InlineData(true, 2000, 0.6)]
    public void An_arriving_avatar_with_no_key_stops_within_the_distance_its_round_trip_allows(bool flying, int roundTripMs, double seconds)
    {
        double speed = SteadySpeed(flying);
        JoltScene scene = NewScene();
        try
        {
            JoltCharacter av = NewAvatar(scene, flying);
            float from = av.Position.X;
            Arrive(scene, av, new Vector3((float)speed, 0f, 0f), HoldFor(roundTripMs));
            for (int i = 0; i < 135; i++)
                Advance(scene, av);
            double travelled = av.Position.X - from;
            double last = Advance(scene, av);
            Say($"HOLD no key, round trip {roundTripMs} ms, flying {flying}: travelled {F(travelled)} m, {F(seconds)} s at {F(speed)} m/s is {F(speed * seconds)} m");
            Assert.True(last < 0.1, $"it is still moving at {F(last)} m/s");
            Assert.InRange(travelled, speed * (seconds - 0.06), speed * (seconds + 0.01));
        }
        finally { scene.Dispose(); }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Once_a_key_has_reached_the_region_letting_it_go_stops_the_avatar_with_no_hold(bool flying)
    {
        double speed = SteadySpeed(flying);
        JoltScene scene = NewScene();
        try
        {
            JoltCharacter av = NewAvatar(scene, flying);
            Arrive(scene, av, new Vector3((float)speed, 0f, 0f), HoldFor(350));
            av.TargetVelocity = new Vector3(Request, 0f, 0f);
            Advance(scene, av);
            av.TargetVelocity = Vector3.Zero;
            Advance(scene, av);
            double next = Advance(scene, av);
            Say($"HOLD key then release, flying {flying}: two steps after the release {F(next)} m/s of {F(speed)} m/s");
            Assert.True(next < speed * 0.85, $"it still ran at {F(next)} m/s of {F(speed)} m/s two steps after the release");
        }
        finally { scene.Dispose(); }
    }

    // An avatar that arrives slower than its key asks for is still picking up speed when the key is let go: the wait,
    // which the key ended, must not come back and hold what is left of the arrival velocity.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_key_that_asks_for_another_speed_ends_the_wait_too(bool flying)
    {
        double speed = SteadySpeed(flying);
        JoltScene scene = NewScene();
        try
        {
            JoltCharacter av = NewAvatar(scene, flying);
            for (int i = 0; i < 20; i++)
                Advance(scene, av);   // on the ground, where the arrival velocity fades
            Arrive(scene, av, new Vector3((float)speed * 0.5f, 0f, 0f), HoldFor(350));
            av.TargetVelocity = new Vector3(Request, 0f, 0f);
            double keyed = Advance(scene, av);
            av.TargetVelocity = Vector3.Zero;
            Advance(scene, av);
            double next = Advance(scene, av);
            Say($"HOLD key at another speed then release, flying {flying}: two steps after the release {F(next)} m/s of {F(keyed)} m/s");
            Assert.True(next < keyed * 0.85, $"it still ran at {F(next)} m/s of {F(keyed)} m/s two steps after the release");
        }
        finally { scene.Dispose(); }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_momentum_that_is_not_an_arrival_is_not_held(bool flying)
    {
        double speed = SteadySpeed(flying);
        JoltScene scene = NewScene();
        try
        {
            JoltCharacter av = NewAvatar(scene, flying);
            for (int i = 0; i < 20; i++)
                Advance(scene, av);   // standing on the ground before it is given the momentum
            // a teleport with momentum inside the region (TeleportWithMomentum)
            av.SetMomentum(new Vector3((float)speed, 0f, 0f));
            Advance(scene, av);
            double second = Advance(scene, av);
            Say($"HOLD teleport momentum, flying {flying}: second step {F(second)} m/s of {F(speed)} m/s");
            Assert.True(second < speed * 0.85, $"it still ran at {F(second)} m/s of {F(speed)} m/s");
        }
        finally { scene.Dispose(); }
    }
}
