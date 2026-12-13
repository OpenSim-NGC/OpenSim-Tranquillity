/* Copyright (c) 2026 Legion Builds
 *
 * This Source Code Form is subject to the terms of the Mozilla Public
 * License, v. 2.0. If a copy of the MPL was not distributed with this
 * file, You can obtain one at https://mozilla.org/MPL/2.0/.
 */

using System.Collections.Concurrent;
using OpenMetaverse;
using OpenSim.Framework;
using OpenSim.Region.PhysicsModules.Jolt.Backend;
using OpenSim.Region.PhysicsModules.Jolt.Harness;
using Xunit;

namespace OpenSim.Region.PhysicsModules.Jolt.Tests;

/// <summary>
/// A car turning over rough ground comes out the same, to the bit, every time it is run from the same start. Jolt itself is
/// deterministic with several worker threads, but it reports contacts to the module's callbacks from those threads in no
/// fixed order, so anything the module works out from a body's contacts must not depend on that order. The harness keeps the
/// module's own thread count ([Jolt] ThreadCount unset), as a region runs it. Serial with the other native tests.
/// </summary>
[Collection(JoltNativeSerial.Name)]
public class VehicleTurnDeterminismTests
{
    private readonly ITestOutputHelper _out;
    public VehicleTurnDeterminismTests(ITestOutputHelper output) => _out = output;

    // Rough ground: level terrain with a little noise, strewn with flat static stones the car drives over. A car on it
    // touches the terrain and one or more stones in the same step. Each touching pair of bodies is a separate piece of
    // the engine's narrow phase, run on whichever worker thread picks it up, so the order in which the car's contacts
    // reach the module changes from step to step and from run to run.
    private static float Height(int x, int y) => Course.Ground + 0.05f * Noise(x, y);

    // A fixed hash of the cell, in [-1, 1].
    private static float Noise(int x, int y)
    {
        uint h = (uint)x * 374761393u + (uint)y * 668265263u;
        h = (h ^ (h >> 13)) * 1274126177u;
        h ^= h >> 16;
        return h / (float)uint.MaxValue * 2f - 1f;
    }

    private static float[] RoughGround()
    {
        var h = new float[Course.Size * Course.Size];
        for (int y = 0; y < Course.Size; y++)
            for (int x = 0; x < Course.Size; x++)
                h[y * Course.Size + x] = Height(x, y);
        return h;
    }

    // Stones 1.2 m square and 0.3 m thick, standing 0.1 m proud of the ground and tipped a few degrees, every 1.5 m over
    // the patch the car drives across, none under the car where it starts (2 m by 1 m, centred on 165, 85).
    private const uint StoneIds = 7000;
    private static void AddStones(Run r)
    {
        uint id = StoneIds;
        for (float x = 158f; x <= 182f; x += 1.5f)
            for (float y = 78f; y <= 102f; y += 1.5f)
            {
                if (MathF.Abs(x - 165f) < 1.7f && MathF.Abs(y - 85f) < 1.2f)
                    continue;
                float tipX = 4f * Noise((int)(x * 2f), (int)(y * 2f)), tipY = 4f * Noise((int)(y * 2f) + 11, (int)(x * 2f));
                Quaternion tip = Quaternion.CreateFromEulers(tipX * MathF.PI / 180f, tipY * MathF.PI / 180f, 0f);
                var at = new Vector3(x, y, r.GroundAt(x, y) - 0.05f);
                r.AddPart(PrimitiveBaseShape.CreateBox(), new Vector3(1.2f, 1.2f, 0.3f), at, tip, false, id++);
            }
    }

    private static RunResult Run(string behaviour, double physicsRate)
    {
        Scenario sc = Harness.Harness.Find("carturn");
        var rough = new Scenario
        {
            Name = sc.Name, Description = sc.Description, DefaultDuration = sc.DefaultDuration, DefaultHold = sc.DefaultHold,
            World = _ => (RoughGround(), Course.Water), Input = sc.Input, Steady = sc.Steady,
            Setup = r =>
            {
                AddStones(r);
                sc.Setup(r);
            },
        };
        var o = new HarnessOptions { RateHz = 11.0, PhysicsRateHz = physicsRate, Hold = 3f, Duration = 8f };
        o.Jolt["VehicleBehaviour"] = behaviour;
        return Harness.Harness.Run(rough, o);
    }

    // "carturn" (motor <8,0,0>, angular motor <0,0,1> for 3 s, then coasting) on the rough ground, twice: every heartbeat's
    // position, rotation and velocities are equal.
    [Theory]
    [InlineData("InWorldz", 0.0)]
    [InlineData("InWorldz", 45.0)]
    [InlineData("SecondLife", 0.0)]
    [InlineData("SecondLife", 45.0)]
    public void CarTurn_OverRoughGround_RunTwice_GivesTheSameTrace(string behaviour, double physicsRate)
    {
        // The steps of the first run in which the car touched two or more static bodies at once (the terrain and a stone,
        // or two stones): the steps in which the order of its contacts can differ.
        var touched = new ConcurrentDictionary<long, ConcurrentDictionary<uint, byte>>();
        JoltPhysicsBackend.ManifoldSeenForTests = m =>
        {
            if (m.Dynamic1 != m.Dynamic2)
                touched.GetOrAdd(m.Step, _ => new()).TryAdd(m.Dynamic1 ? m.Body2 : m.Body1, 0);
        };
        RunResult a, b;
        try
        {
            a = Run(behaviour, physicsRate);
        }
        finally
        {
            JoltPhysicsBackend.ManifoldSeenForTests = null;
        }
        b = Run(behaviour, physicsRate);
        int several = touched.Values.Count(t => t.Count >= 2);

        Assert.True(a.Samples.Count > 0, "no samples");
        int first = -1;
        float worst = 0f;
        int count = Math.Min(a.Samples.Count, b.Samples.Count);
        for (int i = 0; i < count; i++)
        {
            Sample x = a.Samples[i], y = b.Samples[i];
            bool same = x.Position == y.Position && x.Rotation == y.Rotation && x.Velocity == y.Velocity
                        && x.AngularVelocity == y.AngularVelocity;
            if (!same && first < 0)
                first = i;
            worst = MathF.Max(worst, (x.Position - y.Position).Length());
        }
        if (first < 0 && a.Samples.Count != b.Samples.Count)
            first = count;          // one run came to rest and ended before the other
        Sample end = a.Samples[^1];
        _out.WriteLine($"carturn rough {behaviour} physics {physicsRate} Hz: {a.Samples.Count} and {b.Samples.Count} samples, end {end.Position}, " +
                       $"first difference at {(first < 0 ? "none" : $"sample {first} (t {a.Samples[Math.Min(first, a.Samples.Count - 1)].T:0.000} s)")}, " +
                       $"largest position difference {worst:0.000000} m; steps on two or more static bodies {several} of {touched.Count}; " +
                       $"processors {Environment.ProcessorCount}");

        Assert.True(several > 0, "the car never touched two static bodies in one step");

        Assert.True(first < 0, $"the two runs part at sample {first} (t {(first < 0 ? 0 : a.Samples[Math.Min(first, a.Samples.Count - 1)].T):0.000} s); " +
                               $"largest position difference {worst:0.000000} m");
    }
}
