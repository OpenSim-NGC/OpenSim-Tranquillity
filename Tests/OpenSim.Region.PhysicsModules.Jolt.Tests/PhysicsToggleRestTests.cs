/* Copyright (c) 2026 Legion Builds
 *
 * This Source Code Form is subject to the terms of the Mozilla Public
 * License, v. 2.0. If a copy of the MPL was not distributed with this
 * file, You can obtain one at https://mozilla.org/MPL/2.0/.
 */

using OpenMetaverse;
using OpenSim.Framework;
using OpenSim.Region.PhysicsModules.Jolt.Backend;
using OpenSim.Region.PhysicsModules.SharedBase;
using Xunit;

namespace OpenSim.Region.PhysicsModules.Jolt.Tests;

/// <summary>
/// An object switched non-physical stops, and switched physical again starts at rest (llSetStatus, STATUS_PHYSICS); ubODE
/// does the same: making a prim non-physical runs its Stop, which zeroes the velocities (ODEPrim.changePhysicsStatus and
/// ODEPrim.Stop), and making it physical again gives the new body those zeroed velocities (ODEPrim.MakeBody).
///
/// The calls follow core's order for a script's llSetStatus (SceneObjectPart.DoPhysicsPropertyUpdate): Stop() (velocity and
/// angular velocity set to zero), then IsPhysical = false and delink() for the root, then for each child; switched on, the
/// root then each child is made physical and linked to the root.
///
/// The step runs on the heartbeat thread and a script's llSetStatus on its own thread, so the step's drain (each moving
/// body's state handed to its prim) can land after the object was made non-physical. The tests make that interleaving
/// deterministic: they take the body's state as the step reports it, switch physics off, and then hand that state to the
/// prim as the drain would.
///
/// Serial with the other native tests.
/// </summary>
[Collection(JoltNativeSerial.Name)]
[DeleteScratchFolders]
public class PhysicsToggleRestTests
{
    private readonly ITestOutputHelper _out;
    public PhysicsToggleRestTests(ITestOutputHelper output) { _out = output; }

    private static uint _id = 61000;
    private const float Dt = MeshShapesTodayTests.Heartbeat;
    private static readonly Vector3 Home = new Vector3(40f, 128f, 200f);
    private static readonly Vector3 Flight = new Vector3(30f, 0f, 0f);
    private static readonly Vector3 Spin = new Vector3(0f, 0f, 2f);

    private sealed class Obj
    {
        public JoltPrim Root;
        public JoltPrim[] Children = new JoltPrim[0];
    }

    private static Obj Make(JoltScene scene, bool linkset)
    {
        var o = new Obj();
        o.Root = (JoltPrim)scene.AddPrimShape("root", PrimitiveBaseShape.CreateBox(), Home, new Vector3(0.5f, 0.5f, 0.5f),
                                              Quaternion.Identity, true, false, (byte)PhysShapeType.prim, _id++);
        if (linkset)
        {
            var child = (JoltPrim)scene.AddPrimShape("child", PrimitiveBaseShape.CreateBox(), Home + new Vector3(0f, 1.5f, 0f), new Vector3(0.5f, 0.5f, 0.5f),
                                                     Quaternion.Identity, true, false, (byte)PhysShapeType.prim, _id++);
            child.link(o.Root);
            o.Children = new[] { child };
        }
        scene.Simulate(Dt);   // the weld and the deferred activation
        return o;
    }

    // Moving at Flight and spinning at Spin, as a thrown object is, for a few heartbeats.
    private static void Throw(JoltScene scene, Obj o)
    {
        o.Root.Velocity = Flight;
        o.Root.RotationalVelocity = Spin;
        for (int i = 0; i < 3; i++)
            scene.Simulate(Dt);
        Assert.True(o.Root.Velocity.X > 25f, $"the object is not moving: {o.Root.Velocity}");
    }

    // SceneObjectPart.Stop: what core does to each part before it makes it non-physical.
    private static void CoreStop(JoltPrim p)
    {
        p.Velocity = Vector3.Zero;
        p.RotationalVelocity = Vector3.Zero;
    }

    private static void CoreOff(Obj o)
    {
        CoreStop(o.Root);
        o.Root.IsPhysical = false;
        o.Root.delink();
        foreach (JoltPrim c in o.Children)
        {
            CoreStop(c);
            c.IsPhysical = false;
            c.delink();
        }
    }

    private static void CoreOn(Obj o)
    {
        o.Root.IsPhysical = true;
        foreach (JoltPrim c in o.Children)
        {
            c.IsPhysical = true;
            c.link(o.Root);
        }
    }

    // The root body's state as the step reported it, before the object is switched off.
    private static BodyState StepState(JoltScene scene, Obj o)
    {
        Assert.True(scene.Backend.TryGetBodyState(o.Root.BodyHandle, out BodyState s), "no state for the root body");
        Assert.True(s.LinearVelocity.X > 25f, $"the step state is not moving: {s.LinearVelocity.X}");
        return s;
    }

    private void Say(string what, Obj o) =>
        _out.WriteLine($"{what}: v={o.Root.Velocity} w={o.Root.RotationalVelocity} pos={o.Root.Position}");

    private static void AssertAtRest(Obj o, string when)
    {
        Assert.True(o.Root.Velocity == Vector3.Zero, $"{when}: linear velocity {o.Root.Velocity}, expected zero");
        Assert.True(o.Root.RotationalVelocity == Vector3.Zero, $"{when}: angular velocity {o.Root.RotationalVelocity}, expected zero");
    }

    // After one heartbeat a body that started at rest has only gravity's share: nothing sideways and no spin.
    private static void AssertStartedAtRest(Obj o, string when)
    {
        Vector3 v = o.Root.Velocity, w = o.Root.RotationalVelocity;
        Assert.True(MathF.Abs(v.X) < 0.01f && MathF.Abs(v.Y) < 0.01f, $"{when}: sideways velocity {v}, expected none");
        Assert.True(w.Length() < 0.01f, $"{when}: angular velocity {w}, expected none");
    }

    // (a) Moving, physics off, then on in a later frame: at rest.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Physics_off_then_on_in_a_later_frame_starts_at_rest(bool linkset)
    {
        JoltScene scene = MeshShapesTodayTests.NewScene(MeshShapesTodayTests.Scratch());
        try
        {
            Obj o = Make(scene, linkset);
            Throw(scene, o);
            CoreOff(o);
            scene.Simulate(Dt);
            CoreOn(o);
            Say("on", o);
            AssertAtRest(o, "just made physical");
            scene.Simulate(Dt);
            Say("one heartbeat later", o);
            AssertStartedAtRest(o, "one heartbeat after it was made physical");
        }
        finally { scene.Dispose(); }
    }

    // (a) with the step's drain landing after the object was made non-physical, then on in a later frame.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_step_state_drained_after_physics_off_does_not_come_back_when_physics_is_on_again(bool linkset)
    {
        JoltScene scene = MeshShapesTodayTests.NewScene(MeshShapesTodayTests.Scratch());
        try
        {
            Obj o = Make(scene, linkset);
            Throw(scene, o);
            BodyState late = StepState(scene, o);
            CoreOff(o);
            o.Root.ApplyStepState(in late, Dt);   // the drain of the step that was running as physics went off
            Say("off, after the late drain", o);
            AssertAtRest(o, "non-physical after the late drain");
            scene.Simulate(Dt);
            o.Root.Position = Home;               // llSetRegionPos home while non-physical
            CoreOn(o);
            Say("on", o);
            AssertAtRest(o, "just made physical");
            scene.Simulate(Dt);
            Say("one heartbeat later", o);
            AssertStartedAtRest(o, "one heartbeat after it was made physical");
        }
        finally { scene.Dispose(); }
    }

    // (a) with the drain landing between core's Stop() and IsPhysical = false.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_step_state_drained_between_stop_and_physics_off_does_not_come_back(bool linkset)
    {
        JoltScene scene = MeshShapesTodayTests.NewScene(MeshShapesTodayTests.Scratch());
        try
        {
            Obj o = Make(scene, linkset);
            Throw(scene, o);
            BodyState late = StepState(scene, o);
            CoreStop(o.Root);
            o.Root.ApplyStepState(in late, Dt);
            o.Root.IsPhysical = false;
            o.Root.delink();
            foreach (JoltPrim c in o.Children)
            {
                CoreStop(c);
                c.IsPhysical = false;
                c.delink();
            }
            Say("off", o);
            AssertAtRest(o, "non-physical");
            scene.Simulate(Dt);
            CoreOn(o);
            AssertAtRest(o, "just made physical");
            scene.Simulate(Dt);
            Say("one heartbeat later", o);
            AssertStartedAtRest(o, "one heartbeat after it was made physical");
        }
        finally { scene.Dispose(); }
    }

    // (b) Off and on again before the next physics step, with the late drain between them.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Physics_off_and_on_before_the_next_step_starts_at_rest(bool linkset)
    {
        JoltScene scene = MeshShapesTodayTests.NewScene(MeshShapesTodayTests.Scratch());
        try
        {
            Obj o = Make(scene, linkset);
            Throw(scene, o);
            BodyState late = StepState(scene, o);
            CoreOff(o);
            o.Root.ApplyStepState(in late, Dt);
            CoreOn(o);
            Say("off and on, no step between", o);
            AssertAtRest(o, "just made physical");
            scene.Simulate(Dt);
            Say("one heartbeat later", o);
            AssertStartedAtRest(o, "one heartbeat after it was made physical");
        }
        finally { scene.Dispose(); }
    }

    // (b) Off and on again before the next physics step, with the late drain landing after it is physical again: the state
    // is the old body's and is not taken.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_step_state_drained_after_physics_is_on_again_is_not_taken(bool linkset)
    {
        JoltScene scene = MeshShapesTodayTests.NewScene(MeshShapesTodayTests.Scratch());
        try
        {
            Obj o = Make(scene, linkset);
            Throw(scene, o);
            BodyState late = StepState(scene, o);
            CoreOff(o);
            o.Root.Position = Home;
            CoreOn(o);
            o.Root.ApplyStepState(in late, Dt);
            Say("off and on, then the late drain", o);
            AssertAtRest(o, "physical again after the late drain");
            Assert.True(Vector3.Distance(o.Root.Position, Home) < 0.01f, $"the late drain moved it back to {o.Root.Position}");
            scene.Simulate(Dt);
            Say("one heartbeat later", o);
            AssertStartedAtRest(o, "one heartbeat after it was made physical");
        }
        finally { scene.Dispose(); }
    }

    // (c) Physics on, then a velocity in the same frame: it moves at exactly that velocity, not that plus the old one.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Physics_on_then_a_velocity_in_the_same_frame_moves_at_that_velocity(bool linkset)
    {
        JoltScene scene = MeshShapesTodayTests.NewScene(MeshShapesTodayTests.Scratch());
        try
        {
            Obj o = Make(scene, linkset);
            Throw(scene, o);
            BodyState late = StepState(scene, o);
            CoreOff(o);
            o.Root.ApplyStepState(in late, Dt);
            scene.Simulate(Dt);
            CoreOn(o);
            o.Root.Velocity = new Vector3(0f, 12f, 0f);
            scene.Simulate(Dt);
            Say("velocity set as it went physical, one heartbeat later", o);
            Vector3 v = o.Root.Velocity;
            Assert.True(MathF.Abs(v.X) < 0.01f, $"x velocity {v.X}: the old flight came back");
            Assert.InRange(v.Y, 11.9f, 12.01f);
        }
        finally { scene.Dispose(); }
    }

    // (c) Physics on, then an impulse in the same frame: it moves at the impulse's velocity (impulse / mass).
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Physics_on_then_an_impulse_in_the_same_frame_moves_at_the_impulse_velocity(bool linkset)
    {
        JoltScene scene = MeshShapesTodayTests.NewScene(MeshShapesTodayTests.Scratch());
        try
        {
            Obj o = Make(scene, linkset);
            Throw(scene, o);
            BodyState late = StepState(scene, o);
            CoreOff(o);
            o.Root.ApplyStepState(in late, Dt);
            scene.Simulate(Dt);
            CoreOn(o);
            float mass = o.Root.Mass;
            foreach (JoltPrim c in o.Children)
                mass += c.Mass;
            o.Root.AddForce(new Vector3(20f, 0f, 0f) * mass, false);   // llApplyImpulse(<20,0,0> * llGetMass(), FALSE)
            scene.Simulate(Dt);
            Say($"impulse as it went physical (mass {mass:0.000}), one heartbeat later", o);
            Assert.InRange(o.Root.Velocity.X, 19.8f, 20.05f);
        }
        finally { scene.Dispose(); }
    }

    // (b) An impulse given to a linkset as it goes physical, then physics off and on again, all before the next step: the
    // impulse belonged to the object before it was switched off, so it starts at rest.
    [Fact]
    public void An_impulse_given_before_physics_off_and_on_in_the_same_frame_does_not_reach_the_new_body()
    {
        JoltScene scene = MeshShapesTodayTests.NewScene(MeshShapesTodayTests.Scratch());
        try
        {
            Obj o = Make(scene, true);
            Throw(scene, o);
            CoreOff(o);
            scene.Simulate(Dt);
            CoreOn(o);                                                  // the relink asks for a rebuild
            o.Root.AddForce(new Vector3(20f, 0f, 0f) * 250f, false);    // given while the rebuild is pending
            o.Root.AddAngularForce(new Vector3(0f, 0f, 50f), false);
            CoreOff(o);
            o.Root.Position = Home;
            CoreOn(o);
            scene.Simulate(Dt);
            Say("impulse, off and on in one frame, one heartbeat later", o);
            AssertStartedAtRest(o, "one heartbeat after it was made physical again");
        }
        finally { scene.Dispose(); }
    }

    // (c) A torque given to a linkset as it goes physical reaches the rebuilt body too.
    [Fact]
    public void Physics_on_then_a_rotational_impulse_in_the_same_frame_turns_the_linkset()
    {
        JoltScene scene = MeshShapesTodayTests.NewScene(MeshShapesTodayTests.Scratch());
        try
        {
            Obj o = Make(scene, true);
            Throw(scene, o);
            CoreOff(o);
            scene.Simulate(Dt);
            CoreOn(o);
            o.Root.AddAngularForce(new Vector3(0f, 0f, 50f), false);   // llApplyRotationalImpulse
            scene.Simulate(Dt);
            Say("rotational impulse as it went physical, one heartbeat later", o);
            Assert.True(o.Root.RotationalVelocity.Z > 0.1f, $"the linkset did not turn: {o.Root.RotationalVelocity}");
        }
        finally { scene.Dispose(); }
    }

    // (d) Control: resized while physical and moving, it keeps its velocity (the reshape keeps the body).
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Resized_while_physical_and_moving_keeps_its_velocity(bool linkset)
    {
        JoltScene scene = MeshShapesTodayTests.NewScene(MeshShapesTodayTests.Scratch());
        try
        {
            Obj o = Make(scene, linkset);
            Throw(scene, o);
            Vector3 before = o.Root.Velocity;
            o.Root.Size = new Vector3(0.8f, 0.8f, 0.8f);
            scene.Simulate(Dt);
            Say($"resized (was {before})", o);
            Assert.InRange(o.Root.Velocity.X, before.X - 0.5f, before.X + 0.01f);
            Assert.True(o.Root.RotationalVelocity.Length() > 1f, $"the spin was lost: {o.Root.RotationalVelocity}");
        }
        finally { scene.Dispose(); }
    }
}
