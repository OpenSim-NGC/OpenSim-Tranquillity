/* Copyright (c) 2026 Legion Builds
 *
 * This Source Code Form is subject to the terms of the Mozilla Public
 * License, v. 2.0. If a copy of the MPL was not distributed with this
 * file, You can obtain one at https://mozilla.org/MPL/2.0/.
 */

using OpenMetaverse;
using OpenSim.Region.PhysicsModules.Jolt.Backend;
using OpenSim.Region.PhysicsModules.Jolt.Harness;
using Xunit;

namespace OpenSim.Region.PhysicsModules.Jolt.Tests;

/// <summary>
/// A car turning while it drives, with the materials the region ships (no friction pin), under each vehicle behaviour and
/// at one physics step per heartbeat and at 45 Hz. Jolt 5.6 (Docs/APIChanges.md, 20260531) gives each contact manifold a
/// twist friction budget of its own beside the linear one; up to 5.5 every contact point had one budget for any way it
/// slid. Vehicle scripts were tuned against the old rule, so a vehicle's turn is braked by it. The figures these tests
/// compare with were measured on the same scenarios with Jolt 5.5 (JoltPhysicsSharp 2.19.1, the binding before the 5.6
/// update), on Windows, Release. Serial with the other native tests.
/// </summary>
[Collection(JoltNativeSerial.Name)]
public class VehicleTurnFrictionTests
{
    private readonly ITestOutputHelper _out;
    public VehicleTurnFrictionTests(ITestOutputHelper output) => _out = output;

    private const double Rad = 180.0 / Math.PI;

    private static RunResult Run(string scenario, string behaviour, double physicsRate, float hold, float duration)
    {
        var o = new HarnessOptions { RateHz = 11.0, PhysicsRateHz = physicsRate, Hold = hold, Duration = duration };
        o.Jolt["VehicleBehaviour"] = behaviour;
        return Harness.Harness.Run(Harness.Harness.Find(scenario), o);
    }

    private static double HeadingDegrees(Sample s) => Harness.Harness.Heading(s.Rotation) * Rad;

    // The heading at time t, unwrapped from the start (degrees, positive is a turn to the left).
    private static double HeadingAt(RunResult r, double t)
    {
        double turned = 0, prev = HeadingDegrees(r.Samples[0]);
        foreach (Sample s in r.Samples)
        {
            double h = HeadingDegrees(s), d = h - prev;
            while (d > 180) d -= 360;
            while (d < -180) d += 360;
            turned += d;
            prev = h;
            if (s.T >= t)
                break;
        }
        return HeadingDegrees(r.Samples[0]) + turned;
    }

    // "carturn": motor <8,0,0> and angular motor <0,0,1> held for 3 s. Headings at 1 s and 2 s with Jolt 5.5. Through 2 s
    // the heading agreed at both physics rates on 5.5; later it follows the yaw rate when the keys are released, which
    // jumps where the car runs onto a second piece of terrain, so the 8 s heading is written out and not judged.
    [Theory]
    [InlineData("InWorldz", 0.0, 39.75, 92.09)]
    [InlineData("InWorldz", 45.0, 40.53, 93.30)]
    [InlineData("SecondLife", 0.0, 7.42, 20.82)]
    [InlineData("SecondLife", 45.0, 7.53, 20.82)]
    public void CarTurn_FirstTwoSeconds_TurnsAsUnderTheSharedFrictionRule(string behaviour, double physicsRate, double at1, double at2)
    {
        RunResult r = Run("carturn", behaviour, physicsRate, 3f, 8f);

        double h1 = HeadingAt(r, 1.0), h2 = HeadingAt(r, 2.0), h8 = HeadingAt(r, 8.0);
        _out.WriteLine($"carturn {behaviour} physics {physicsRate} Hz: heading 1 s {h1:0.00} (5.5: {at1}), 2 s {h2:0.00} (5.5: {at2}), 8 s {h8:0.00}");

        Assert.True(Math.Abs(h1 - at1) <= 1.5, $"heading at 1 s {h1:0.00}, Jolt 5.5 {at1}");
        Assert.True(Math.Abs(h2 - at2) <= 1.5, $"heading at 2 s {h2:0.00}, Jolt 5.5 {at2}");
    }

    // "mouselook-turn": MOUSELOOK_STEER, the camera 90 degrees left, angular motor <0,0,1.5> held for 16 s. With Jolt 5.5 the
    // car came to rest 0.4 to 2.4 degrees short of the camera; with 5.6's rule it rests 4 to 6 short under InWorldz and
    // never turns under SecondLife.
    [Theory]
    [InlineData("InWorldz", 0.0)]
    [InlineData("InWorldz", 45.0)]
    [InlineData("SecondLife", 0.0)]
    [InlineData("SecondLife", 45.0)]
    public void MouselookTurn_After16Seconds_RestsWithinTwoDegreesOfTheCamera(string behaviour, double physicsRate)
    {
        RunResult r = Run("mouselook-turn", behaviour, physicsRate, 16f, 20f);

        Sample at16 = r.Samples.First(s => s.T >= 16.0);
        double err8 = HeadingDegrees(r.Samples.First(s => s.T >= 8.0)) - 90.0, err16 = HeadingDegrees(at16) - 90.0;
        _out.WriteLine($"mouselook {behaviour} physics {physicsRate} Hz: error at 8 s {err8:0.00}, at 16 s {err16:0.00}");

        Assert.True(Math.Abs(err16) < 2.0, $"heading error at 16 s {err16:0.00} deg");
    }
}
