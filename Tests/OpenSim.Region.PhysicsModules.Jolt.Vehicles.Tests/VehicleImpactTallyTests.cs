/* Copyright (c) 2026 Legion Builds
 *
 * This Source Code Form is subject to the terms of the Mozilla Public
 * License, v. 2.0. If a copy of the MPL was not distributed with this
 * file, You can obtain one at https://mozilla.org/MPL/2.0/.
 */

using OpenMetaverse;
using OpenSim.Region.PhysicsModules.Jolt.Vehicles;
using Xunit;

namespace OpenSim.Region.PhysicsModules.Jolt.Tests;

/// <summary>
/// Under [Jolt] VehicleBehaviour = InWorldz the linear motor leaves an axis on which the vehicle hit something and bounced
/// alone for one motor step, instead of putting the motor's target in its place (VehicleController.ImpactAxesTaken counts
/// those axes). What counts as a hit is speed the engine's contacts take off the vehicle. These tests check that a velocity
/// the host writes (llSetVelocity), an impulse it hands the engine (llApplyImpulse) and the spike cut's own change are not
/// counted, and that the same reversal made by the engine is. Pure: a body with no engine, whose contacts are stood in for
/// by changes to its velocity before a collision step. Parallel.
/// </summary>
public class VehicleImpactTallyTests
{
    private const double H = 1.0 / 90;

    // A car driven along x at 10 m/s (motor timescale 0.5 s, decay 1000 s), gravity off, 3 s at 90 Hz with one collision step
    // per update, so it is at its speed. Its y and z motor timescales are 1000 s, so a sideways velocity it starts with stays.
    private static BehaviourRig DrivenCar(Vector3 start = default)
    {
        var rig = new BehaviourRig(new VehicleSettings { Behaviour = VehicleBehaviour.InWorldz }, Vehicle.TYPE_CAR, gravity: false);
        rig.Car.ProcessVectorVehicleParam(Vehicle.LINEAR_MOTOR_TIMESCALE, new Vector3(0.5f, 1000f, 1000f));
        rig.Car.ProcessFloatVehicleParam(Vehicle.LINEAR_MOTOR_DECAY_TIMESCALE, 1000f);
        rig.Car.ProcessVectorVehicleParam(Vehicle.LINEAR_MOTOR_DIRECTION, new Vector3(10f, 0f, 0f));
        rig.Body.LinearVelocity = start;
        for (int i = 0; i < 270; i++)
            rig.StepUpdate(H, 1);
        Assert.True(rig.Body.LinearVelocity.X > 9f, $"the car is at {rig.Body.LinearVelocity.X} m/s");
        Assert.Equal(0, rig.Car.ImpactAxesTaken);
        return rig;
    }

    private static void Drive(BehaviourRig rig, int updates)
    {
        for (int i = 0; i < updates; i++)
            rig.StepUpdate(H, 1);
    }

    [Fact]
    public void A_velocity_the_host_writes_is_not_an_impact()
    {
        var rig = DrivenCar();

        // llSetVelocity(<-10, 0, 0>, FALSE) between two updates: the car is reversed by the host, not by a contact.
        rig.Body.LinearVelocity = new Vector3(-10f, 0f, 0f);
        rig.Car.NoteHostMotionWrite();
        Drive(rig, 45);

        Assert.Equal(0, rig.Car.ImpactAxesTaken);
    }

    [Fact]
    public void The_same_reversal_made_by_the_engines_contacts_is_an_impact()
    {
        var rig = DrivenCar();

        rig.StepUpdate(H, 1, _ => rig.Body.LinearVelocity = new Vector3(-10f, 0f, 0f));
        Drive(rig, 45);

        Assert.True(rig.Car.ImpactAxesTaken > 0, "the reversal was not taken as an impact");
    }

    // llApplyImpulse(<-20 m/s of the car's mass, 0, 0>): the host hands the engine a force for its next step. The engine adds
    // a force after the step listeners of each collision step, so the controller first sees it in the collision step after the
    // one it acted in. "before": the call comes between two updates and the engine applies it in that update's one collision
    // step; the controller sees it at the next update. "split": the same with two collision steps, half after each, so the
    // second half shows at the next update. "during": the call comes while the engine steps, after the first collision step.
    [Theory]
    [InlineData("before")]
    [InlineData("split")]
    [InlineData("during")]
    public void An_impulse_the_host_hands_the_engine_is_not_an_impact(string when)
    {
        var rig = DrivenCar();
        // The slowest the car is right after the stand-in adds the impulse (the motor's target puts it back at its next step).
        float lowest = float.MaxValue;

        // The stand-in for the engine: it adds the velocity change and notes the slowest the car then is.
        void Add(float dv)
        {
            rig.Body.LinearVelocity += new Vector3(dv, 0f, 0f);
            lowest = Math.Min(lowest, rig.Body.LinearVelocity.X);
        }

        if (when == "before")
        {
            rig.Car.NoteHostMotionWrite();
            rig.StepUpdate(H, 1);
            rig.StepUpdate(H, 1, _ => Add(-20f));
        }
        else if (when == "split")
        {
            rig.Car.NoteHostMotionWrite();
            rig.StepUpdate(H, 2, i =>
            {
                if (i == 1)
                    Add(-10f);
            });
            rig.StepUpdate(H, 2, i =>
            {
                if (i == 0)
                    Add(-10f);
            });
        }
        else
        {
            rig.StepUpdate(H, 2, i =>
            {
                if (i == 1)
                {
                    rig.Car.NoteHostMotionWrite();
                    Add(-20f);
                }
            });
        }
        Assert.True(lowest < 0f, $"the impulse did not reverse the car: {lowest}");
        Drive(rig, 45);

        Assert.Equal(0, rig.Car.ImpactAxesTaken);
    }

    // Each way the running state starts again restarts the tally and its baseline: a type change (ResetRunningState), the
    // motors reset after a gap of over a second in the controller's stepping (ResetDynamics), the motors stopped (StopMotors)
    // and the vehicle let go after a hold (ResumeAfterHold). In the same gap the body is turned back to -0.5 m/s by something
    // that is not a contact and does not tell the controller (as a hold or a selection stops the body), and the script sets
    // the motor again. Against the stale baseline of 10 m/s that reads as a hit and a bounce (the control row "none").
    [Theory]
    [InlineData("type")]
    [InlineData("idle")]
    [InlineData("stop")]
    [InlineData("resume")]
    [InlineData("none")]
    public void A_restart_of_the_running_state_restarts_the_impact_tally(string how)
    {
        var rig = DrivenCar();

        rig.Body.LinearVelocity = new Vector3(-0.5f, 0f, 0f);
        switch (how)
        {
            case "type":
                rig.Car.ProcessTypeChange(Vehicle.TYPE_CAR);
                rig.Car.ProcessVectorVehicleParam(Vehicle.LINEAR_MOTOR_TIMESCALE, new Vector3(0.5f, 1000f, 1000f));
                rig.Car.ProcessFloatVehicleParam(Vehicle.LINEAR_MOTOR_DECAY_TIMESCALE, 1000f);
                break;
            case "idle":
                Func<DateTime> clock = rig.Car.Clock;
                rig.Car.Clock = () => clock().AddSeconds(2);
                rig.StepUpdate(H, 1);
                break;
            case "stop":
                rig.Car.StopMotors();
                break;
            case "resume":
                rig.Car.ResumeAfterHold();
                break;
        }
        rig.Car.ProcessVectorVehicleParam(Vehicle.LINEAR_MOTOR_DIRECTION, new Vector3(10f, 0f, 0f));
        Drive(rig, 45);

        if (how == "none")
            Assert.True(rig.Car.ImpactAxesTaken > 0, "without a restart the stale baseline was not read as a hit");
        else
            Assert.Equal(0, rig.Car.ImpactAxesTaken);
    }

    // The spike cut (an upward kick over 50 m/s^2) takes off the vertical velocity and half the sideways one. A car moving
    // sideways at 1 m/s is kicked up 2 m/s in one collision step (180 m/s^2): the cut halves its sideways speed to 0.5 m/s. In
    // the next step a contact takes the sideways speed to -0.05 m/s: 0.55 m/s, less than 4 g takes in a motor step of 15 ms
    // (0.59 m/s). Counted with the cut's 0.5, the two would read as a hit and a bounce on the y axis, an axis the motor does
    // not drive. Each offset puts the kick at another place in the 15 ms motor clock.
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void The_spike_cuts_halving_of_a_sideways_velocity_is_not_counted_as_a_hit(int offset)
    {
        var rig = DrivenCar(new Vector3(0f, 1f, 0f));
        Assert.InRange(rig.Body.LinearVelocity.Y, 0.95f, 1.05f);
        Drive(rig, offset);
        int cuts = rig.Car.SpikeLinearCuts;

        rig.StepUpdate(H, 1, _ => rig.Body.LinearVelocity += new Vector3(0f, 0f, 2f));
        Assert.Equal(cuts + 1, rig.Car.SpikeLinearCuts);
        Assert.InRange(rig.Body.LinearVelocity.Y, 0.45f, 0.55f);
        rig.StepUpdate(H, 1, _ => rig.Body.LinearVelocity = new Vector3(rig.Body.LinearVelocity.X, -0.05f, rig.Body.LinearVelocity.Z));
        Drive(rig, 5);

        Assert.Equal(0, rig.Car.ImpactAxesTaken);
    }
}
