/* Copyright (c) 2026 Legion Builds
 *
 * This Source Code Form is subject to the terms of the Mozilla Public
 * License, v. 2.0. If a copy of the MPL was not distributed with this
 * file, You can obtain one at https://mozilla.org/MPL/2.0/.
 */

using OpenMetaverse;
using OpenSim.Region.PhysicsModules.Jolt.Harness;
using OpenSim.Region.PhysicsModules.SharedBase;
using Xunit;

namespace OpenSim.Region.PhysicsModules.Jolt.Tests;

/// <summary>
/// Under [Jolt] VehicleBehaviour = InWorldz the linear motor leaves an axis on which the vehicle hit something and bounced
/// alone for one motor step (the harness's Summary.ImpactAxes counts those axes). Halcyon's rule that the motor's target
/// replaces a lower velocity is still what carries a car over a seam or an edge that catches it ("The target ensures forward
/// progress", VehicleDynamics.cs); these runs check that a car crossing seams gets over, and that a
/// car the host reverses (llSetVelocity, llApplyImpulse) is not taken as hit either. Serial with the other native tests:
/// every run steps a real backend on the shared job pool.
/// </summary>
[Collection(JoltNativeSerial.Name)]
public class VehicleInWorldzImpactTests
{
    private readonly ITestOutputHelper _out;
    public VehicleInWorldzImpactTests(ITestOutputHelper output) => _out = output;

    private static readonly Vector3 CarSize = new(2f, 1f, 0.5f);

    private static HarnessOptions InWorldz(double rate, int collisionSteps = 1)
    {
        var o = new HarnessOptions { RateHz = rate };
        o.Jolt["VehicleBehaviour"] = "InWorldz";
        if (collisionSteps > 1)
            o.Jolt["CollisionSteps"] = collisionSteps.ToString(System.Globalization.CultureInfo.InvariantCulture);
        return o;
    }

    // The test car down the 5 degree ramp with its key held: at its crest seam it loses about 10 m/s in one step against an
    // internal edge (22.5 Hz x 3), and Halcyon's rule is what gets it going again. It must reach the steady speed of the model
    // on the lower ramp (as VehicleInWorldzMotorHarnessTests checks). The edge can throw the car back against its motor for a
    // moment, and then the linear motor takes that axis as hit for a step (at 22.5 Hz x 3 and at 45 Hz it does, on x); the
    // car gets over all the same. The count is printed, not checked.
    [Theory]
    [InlineData(11.0, 1)]
    [InlineData(22.5, 3)]
    [InlineData(45.0, 1)]
    public void A_car_caught_on_the_ramps_crest_seam_gets_over(double rate, int n)
    {
        HarnessOptions o = InWorldz(rate, n);
        o.SlopeDeg = 5f;

        RunResult r = Harness.Harness.Run(Harness.Harness.Find("testcar-down"), o);

        var model = VehicleInWorldzMotorTests.RunModel(1400, 1000.0, 5f, true, 0.5f);
        double terminal = (VehicleInWorldzMotorTests.At(model, 19) + VehicleInWorldzMotorTests.At(model, 19.5) + VehicleInWorldzMotorTests.At(model, 20)) / 3;
        _out.WriteLine($"testcar-down-5 at {rate} Hz x {n}: steady {r.Summary.SteadySpeed:0.000} against {terminal:0.000}, impact axes {r.Summary.ImpactAxes}");
        Assert.True(Math.Abs(r.Summary.SteadySpeed - terminal) <= 0.05 * terminal, $"steady {r.Summary.SteadySpeed:0.000} against {terminal:0.000}");
    }

    // The car preset with its key held (motor <10,0,0>) for 3 s across the seam scenarios' mesh floor, a slab whose top is a
    // grid of 0.5 m cells: it crosses about 40 shared edges, stays on the floor and gets across, with no axis taken as hit.
    private static readonly Scenario MeshFloorDrive = new()
    {
        Name = "iw-car-mesh-floor",
        Description = "VEHICLE_TYPE_CAR, motor <10,0,0> held, across the seam scenarios' 0.5 m cell mesh floor for 3 s.",
        DefaultDuration = _ => 3f, DefaultHold = _ => 1000f,
        Setup = r =>
        {
            float top = SeamScenarios.AddFloor(r);
            r.AddBox(CarSize, new Vector3(SeamScenarios.StartX, SeamScenarios.FloorY, top + CarSize.Z * 0.5f + 0.01f), Quaternion.Identity);
            r.MakeVehicle(Vehicle.TYPE_CAR);
            r.ApplyVehicleOverrides();
            r.ReleaseAt = r.Hold;
        },
        Input = r => r.HoldMotor(new Vector3(10f, 0f, 0f)),
    };

    [Theory]
    [InlineData(11.0)]
    [InlineData(45.0)]
    public void A_car_driven_across_a_mesh_floors_seams_gets_across_and_is_not_taken_as_hit(double rate)
    {
        RunResult r = Harness.Harness.Run(MeshFloorDrive, InWorldz(rate));

        Sample first = r.Samples[0], last = r.Samples[^1];
        float covered = last.Position.X - first.Position.X;
        float lowest = r.Samples.Min(s => s.Position.Z);
        _out.WriteLine($"mesh floor at {rate} Hz: covered {covered:0.00} m, lowest centre {lowest:0.000} (start {first.Position.Z:0.000}), impact axes {r.Summary.ImpactAxes}");
        Assert.True(covered >= 15f, $"covered {covered:0.00} m");
        Assert.True(lowest >= first.Position.Z - 0.1f, $"fell to {lowest:0.000} from {first.Position.Z:0.000}");
        Assert.Equal(0, r.Summary.ImpactAxes);
    }

    // The car preset driven along x with its key held (motor <20,0,0>); at 4 s, moving at about 18 m/s, the host reverses it
    // once: by llSetVelocity (the velocity written), or by llApplyImpulse (twice its momentum, handed to the engine for its next
    // step). The car is turned back by the host, not by a contact, so no axis is taken as hit. With the key still down the
    // motor's target puts the speed back at its next step, as Halcyon's rule does for any lower velocity.
    // seen[0] is the velocity along x the actor holds right after the write.
    private static Scenario Reversed(string how, float[] seen) => new()
    {
        Name = "iw-car-reversed-" + how,
        Description = "VEHICLE_TYPE_CAR, motor <20,0,0> held, reversed by the host at 4 s (" + how + ").",
        DefaultDuration = _ => 6f, DefaultHold = _ => 1000f,
        Setup = r =>
        {
            r.AddBoxOnGround(CarSize, 60f, 85f, Quaternion.Identity);
            r.MakeVehicle(Vehicle.TYPE_CAR);
            r.ApplyVehicleOverrides();
            r.ReleaseAt = r.Hold;
        },
        Input = r =>
        {
            r.HoldMotor(new Vector3(20f, 0f, 0f));
            if (r.Stage == 0 && r.Now >= 4.0 - 1e-9)
            {
                r.Stage = 1;
                Vector3 v = r.Actor.Velocity;
                if (how == "velocity")
                    r.Actor.Velocity = -v;
                else
                    r.Actor.AddForce(v * (-2f * r.Actor.Mass), false);
                seen[0] = r.Actor.Velocity.X;
            }
        },
    };

    [Theory]
    [InlineData("velocity", 11.0)]
    [InlineData("velocity", 45.0)]
    [InlineData("impulse", 11.0)]
    [InlineData("impulse", 45.0)]
    public void A_car_the_host_reverses_is_not_taken_as_hit(string how, double rate)
    {
        float[] seen = { float.NaN };
        RunResult r = Harness.Harness.Run(Reversed(how, seen), InWorldz(rate));

        Sample before = r.Samples.Last(s => s.T <= 4.0 + 1e-9);
        Sample after = r.Samples.First(s => s.T > 4.0 + 1e-9);
        _out.WriteLine($"{how} at {rate} Hz: vx {before.Velocity.X:0.000} at {before.T:0.000} s, {seen[0]:0.000} after the write, {after.Velocity.X:0.000} at {after.T:0.000} s, impact axes {r.Summary.ImpactAxes}");
        Assert.True(before.Velocity.X > 10f, $"the car was at {before.Velocity.X:0.000} m/s");
        // The write landed: llSetVelocity's velocity is the actor's at once; an impulse acts in the engine's next step, and with
        // the key still down the motor's target takes back only part of it by the next sample (the next motor step puts the
        // reversed velocity back to the target, Halcyon's rule, so a velocity write does not show in the samples).
        if (how == "velocity")
            Assert.True(seen[0] < -10f, $"the velocity write did not land: {seen[0]:0.000}");
        else
            Assert.True(after.Velocity.X < before.Velocity.X - 4f, $"the impulse did not land: {before.Velocity.X:0.000} then {after.Velocity.X:0.000}");
        Assert.Equal(0, r.Summary.ImpactAxes);
    }

    // The car preset driven along x with its key held (motor <20,0,0>); at 4 s, moving at about 18 m/s, it is selected in the
    // build tool for 0.5 s (held still, the controller not stepped: less than the second after which the motors reset), then
    // let go from rest with the key still down. Nothing hit it, so no axis is taken as hit. seen[0] is the speed it was
    // selected at, seen[1] the fastest it moved while selected.
    private static Scenario SelectedMidDrive(float[] seen) => new()
    {
        Name = "iw-car-selected",
        Description = "VEHICLE_TYPE_CAR, motor <20,0,0> held, selected at 4 s and let go at 4.5 s.",
        DefaultDuration = _ => 6f, DefaultHold = _ => 1000f,
        Setup = r =>
        {
            r.AddBoxOnGround(CarSize, 60f, 85f, Quaternion.Identity);
            r.MakeVehicle(Vehicle.TYPE_CAR);
            r.ApplyVehicleOverrides();
            r.ReleaseAt = r.Hold;
        },
        Input = r =>
        {
            r.HoldMotor(new Vector3(20f, 0f, 0f));
            if (r.Stage == 0 && r.Now >= 4.0 - 1e-9)
            {
                r.Stage = 1;
                seen[0] = r.Actor.Velocity.X;
                r.Actor.Selected = true;
            }
            else if (r.Stage == 1 && r.Now < 4.5 - 1e-9)
                seen[1] = Math.Max(seen[1], r.Actor.Velocity.Length());
            else if (r.Stage == 1)
            {
                r.Stage = 2;
                r.Actor.Selected = false;
            }
        },
    };

    [Theory]
    [InlineData(11.0)]
    [InlineData(45.0)]
    public void A_car_selected_mid_drive_and_let_go_is_not_taken_as_hit(double rate)
    {
        float[] seen = { float.NaN, 0f };
        RunResult r = Harness.Harness.Run(SelectedMidDrive(seen), InWorldz(rate));

        Sample last = r.Samples[^1];
        _out.WriteLine($"selected at {rate} Hz: vx {seen[0]:0.000} when selected, fastest while selected {seen[1]:0.000}, vx {last.Velocity.X:0.000} at {last.T:0.000} s, impact axes {r.Summary.ImpactAxes}");
        Assert.True(seen[0] > 10f, $"the car was at {seen[0]:0.000} m/s");
        Assert.True(seen[1] < 0.01f, $"the selection did not hold the car: {seen[1]:0.000} m/s");
        Assert.True(last.Velocity.X > 10f, $"the car did not drive on after it was let go: {last.Velocity.X:0.000} m/s");
        Assert.Equal(0, r.Summary.ImpactAxes);
    }

    // ---- crashes the head-on fix was not aimed at: measured against the crash rows' limits ----

    // A car with its key held (motor <20,0,0>) from rest 30 m behind what it hits: a stopped car (VEHICLE_TYPE_CAR, no
    // motor) facing the same way, or a fixed wall (1 m thick, 20 m long, 3 m high) turned so its face meets the car's path at
    // 30 degrees.
    private const float CrashMotor = 20f;

    private static Scenario Crash(string what) => new()
    {
        Name = "iw-crash-" + what,
        Description = "VEHICLE_TYPE_CAR, motor <20,0,0> held, into " + (what == "rear" ? "a stopped car ahead of it." : "a fixed wall at 30 degrees to its path."),
        DefaultDuration = _ => 8f, DefaultHold = _ => 1000f,
        Setup = r =>
        {
            r.AddBoxOnGround(CarSize, 100f, 85f, Quaternion.Identity);
            r.MakeVehicle(Vehicle.TYPE_CAR);
            r.ApplyVehicleOverrides();
            r.ReleaseAt = r.Hold;
            if (what == "rear")
            {
                r.AddOtherBox(CarSize, new Vector3(130f, 85f, r.GroundAt(130f, 85f) + CarSize.Z * 0.5f + 0.02f), Quaternion.Identity, true);
                r.Other.VehicleType = (int)Vehicle.TYPE_CAR;
            }
            else
            {
                // The wall's face is its local x side; turned 60 degrees about z, it meets a path along x at 30 degrees.
                r.AddOtherBox(new Vector3(1f, 20f, 3f), new Vector3(130f, 85f, r.GroundAt(130f, 85f) + 1.5f),
                    Quaternion.CreateFromEulers(0f, 0f, 60f * MathF.PI / 180f), false);
            }
        },
        Input = r => r.HoldMotor(new Vector3(CrashMotor, 0f, 0f)),
        Gap = Harness.Harness.GapToOther,
        PassedThrough = (r, s) => s.Position.X >= s.Other.X && Harness.Harness.GapToOther(r, s) < -0.1f,
    };

    // The limits of VehicleRestAndCrashTests.A_crash_stays_finite_and_adds_no_speed (finite, an impact, nothing passes
    // through, no more than 0.5 m into what it hit), but the speed out is judged against the motor's target speed, 5 % over
    // it, not against the arrival speed. The key stays down: after a rear-end, or along the wall it glanced off, the motor
    // takes the car back to the speed it holds, which is close to the arrival speed, so an arrival limit would turn on
    // hundredths of a m/s. What is checked is that the crash adds no speed of its own above what the motor holds (the
    // head-on crashes under Halcyon's replace rule left at up to 1.9 times it).
    [Theory]
    [InlineData("rear", 11.0)]
    [InlineData("rear", 45.0)]
    [InlineData("wall30", 11.0)]
    [InlineData("wall30", 45.0)]
    public void A_rear_end_or_angled_crash_adds_no_speed_and_passes_through_nothing(string what, double rate)
    {
        RunResult r = Harness.Harness.Run(Crash(what), InWorldz(rate));
        Summary m = r.Summary;
        float limit = CrashMotor * 1.05f;
        _out.WriteLine($"InWorldz {what} {rate} Hz: impact at {m.ImpactT:0.000} s, penetration {m.Penetration:0.000}, leaving {m.LeavingSpeed:0.000} (arrival {m.ArrivalSpeed:0.000}, motor target {CrashMotor:0.000}, limit {limit:0.000}, margin {limit - m.LeavingSpeed:0.000}), passed through {m.Tunneled}, impact axes {m.ImpactAxes}");

        Assert.Equal(0, m.NonFinite);
        Assert.False(double.IsNaN(m.ImpactT), $"{r.Name}: no impact");
        var broken = new List<string>();
        if (m.Tunneled != 0)
            broken.Add("passed through what it hit");
        if (!(m.Penetration >= 0f && m.Penetration <= 0.5f))
            broken.Add($"{m.Penetration:0.000} m into what it hit");
        if (!(m.LeavingSpeed >= 0f && m.LeavingSpeed <= limit))
            broken.Add($"left at {m.LeavingSpeed:0.000} m/s, over {limit:0.000} (the motor's target {CrashMotor:0.000} and 5 %)");
        Assert.True(broken.Count == 0, $"{r.Name}: {string.Join("; ", broken)}");
    }
}
