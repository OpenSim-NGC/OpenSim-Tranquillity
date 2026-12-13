/* Copyright (c) 2026 Legion Builds
 *
 * This Source Code Form is subject to the terms of the Mozilla Public
 * License, v. 2.0. If a copy of the MPL was not distributed with this
 * file, You can obtain one at https://mozilla.org/MPL/2.0/.
 */

using Xunit;
using Omv = OpenMetaverse;
using JVehicle = OpenSim.Region.PhysicsModules.Jolt.Vehicles.Vehicle;

namespace OpenSim.Region.PhysicsModules.Jolt.Tests;

/// <summary>
/// An ordinary physical box (not a vehicle) resting on the terrain, set sliding at 3 m/s and spinning at 3 rad/s about the
/// vertical at once, then left to friction. Its turn is braked by Jolt's own friction rule: since Jolt 5.6
/// (Docs/APIChanges.md, 20260531) a manifold's twist friction has its own budget beside the linear one, and the box turns
/// 11.4 degrees before its spin stops (51.5 degrees with Jolt 5.5's shared per-point budget). The rule kept for vehicles
/// (VehicleTurnFrictionTests) must not reach it, under either vehicle behaviour. Serial with the other native tests.
/// </summary>
[Collection(JoltNativeSerial.Name)]
public class BoxTurnFrictionTests
{
    private readonly ITestOutputHelper _out;
    public BoxTurnFrictionTests(ITestOutputHelper output) => _out = output;

    [Theory]
    [InlineData("InWorldz")]
    [InlineData("SecondLife")]
    public void SlidingBox_SpunAboutTheVertical_TurnsAsJoltBrakesIt(string behaviour)
        => SlideAndSpin(behaviour, wasVehicle: false);

    // A box that was a car and is no longer one (VEHICLE_TYPE_NONE) is an ordinary body again: Jolt's rule.
    [Theory]
    [InlineData("InWorldz")]
    [InlineData("SecondLife")]
    public void BoxNoLongerAVehicle_SpunAboutTheVertical_TurnsAsJoltBrakesIt(string behaviour)
        => SlideAndSpin(behaviour, wasVehicle: true);

    private void SlideAndSpin(string behaviour, bool wasVehicle)
    {
        using var p = new SpikeProbe(45.0, 1, c => c.Set("VehicleBehaviour", behaviour));
        JoltPrim box = p.Box(new Omv.Vector3(1f, 1f, 1f), new Omv.Vector3(128f, 128f, 25.5f));
        if (wasVehicle)
        {
            box.VehicleType = (int)JVehicle.TYPE_CAR;
            p.RunTo(0.5);
            box.VehicleType = (int)JVehicle.TYPE_NONE;
        }
        StepTrace trace = p.Trace(box);
        p.RunTo(1.0);
        double t0 = p.Time;

        box.Velocity = new Omv.Vector3(3f, 0f, 0f);
        box.RotationalVelocity = new Omv.Vector3(0f, 0f, 3f);
        p.RunTo(t0 + 4.0);

        var rows = trace.Rows.Where(r => r.T >= t0).ToList();
        double turned = 0;
        for (int i = 1; i < rows.Count; i++)
            turned += rows[i].W.Z * rows[i].Dt;
        turned *= 180.0 / Math.PI;
        _out.WriteLine($"{behaviour}{(wasVehicle ? ", no longer a vehicle" : "")}: friction {box.Friction:0.000}, turned {turned:0.00} deg");
        Assert.InRange(turned, 10.9, 11.9);
    }
}
