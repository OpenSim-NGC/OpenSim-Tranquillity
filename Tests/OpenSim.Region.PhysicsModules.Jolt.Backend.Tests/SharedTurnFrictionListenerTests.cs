/* Copyright (c) 2026 Legion Builds
 *
 * This Source Code Form is subject to the terms of the Mozilla Public
 * License, v. 2.0. If a copy of the MPL was not distributed with this
 * file, You can obtain one at https://mozilla.org/MPL/2.0/.
 */

using System.Numerics;
using OpenSim.Region.PhysicsModules.Jolt.Backend;
using Xunit;

namespace OpenSim.Region.PhysicsModules.Jolt.Tests;

/// <summary>
/// The vehicle turn rule (SetBodySharedTurnFriction) needs the number of the collision step a contact is reported in. It
/// counts them in the backend's one step listener, which is registered only while a body has the rule on or a force
/// provider is attached. A registered listener makes every Update run Jolt's full pipeline even with nothing awake
/// (PhysicsSystem.cpp, the early-out tests that no step listener is registered), so a region with no such body has none.
///
/// Serial collection: a real backend steps on the process's shared job pool.
/// </summary>
[Collection(JoltNativeSerial.Name)]
public class SharedTurnFrictionListenerTests
{
    private const float Dt = 1f / 45f;

    private static PhysicsBackendSettings SettingsWith(int collisionSteps)
    {
        PhysicsBackendSettings s = JoltTestBackend.Settings();
        s.CollisionSteps = collisionSteps;
        return s;
    }

    private static BodyId Box(JoltTestBackend t, float x)
    {
        BodyId box = t.Dynamic(t.B.CreateBoxShape(new Vector3(0.5f, 0.5f, 0.5f)), new Vector3(x, 20f, 100f));
        t.B.SetBodyGravityFactor(box, 0f);
        t.B.SetBodyLinearVelocity(box, new Vector3(0f, 0f, 1f));   // moving, so it stays awake
        return box;
    }

    private static void Step(JoltPhysicsBackend b)
        => b.Step(Dt, new BodyState[16], new CharacterState[4], new ContactReport[64]);

    private sealed class Nothing : IStepForceProvider
    {
        public void OnStep(in StepBody body, in StepInfo step) { }
    }

    [Fact]
    public void SetBodySharedTurnFriction_OnAndOff_RegistersTheListenerOnlyWhileABodyHasTheRule()
    {
        using var t = new JoltTestBackend(SettingsWith(2));
        BodyId a = Box(t, 20f), b = Box(t, 30f);

        Assert.False(t.B.HasStepListener);   // nothing uses it: an idle region stays cheap
        t.B.SetBodySharedTurnFriction(a, true);
        Assert.True(t.B.HasStepListener);
        t.B.SetBodySharedTurnFriction(b, true);
        t.B.SetBodySharedTurnFriction(a, false);
        Assert.True(t.B.HasStepListener);    // b still has the rule
        t.B.SetBodySharedTurnFriction(b, false);
        t.B.SetBodySharedTurnFriction(b, false);   // a second "off" changes nothing
        Assert.False(t.B.HasStepListener);
    }

    [Fact]
    public void SetBodySharedTurnFriction_WithAProviderAttached_KeepsTheListenerUntilBothAreGone()
    {
        using var t = new JoltTestBackend(SettingsWith(2));
        BodyId a = Box(t, 20f);

        IDisposable provider = t.B.AttachStepForceProvider(a, new Nothing());
        t.B.SetBodySharedTurnFriction(a, true);
        provider.Dispose();
        Assert.True(t.B.HasStepListener);    // the rule still needs it
        provider = t.B.AttachStepForceProvider(a, new Nothing());
        t.B.SetBodySharedTurnFriction(a, false);
        Assert.True(t.B.HasStepListener);    // the provider still needs it
        provider.Dispose();
        Assert.False(t.B.HasStepListener);
    }

    [Fact]
    public void RemoveBody_UnderTheRule_DropsTheListener()
    {
        using var t = new JoltTestBackend(SettingsWith(2));
        BodyId a = Box(t, 20f);
        t.B.SetBodySharedTurnFriction(a, true);
        Assert.True(t.B.HasStepListener);

        t.B.RemoveBody(a);

        Assert.False(t.B.HasStepListener);
        Step(t.B);   // and the region steps on without it
    }

    // The rule keeps the vehicle's contact points of the collision step before. A body moved by a transform (a script's
    // llSetPos, a border crossing) no longer touches what those points touched.
    [Fact]
    public void SetBodyTransform_UnderTheRule_ForgetsTheContactsRecordedWhereTheBodyWas()
    {
        using var t = new JoltTestBackend(SettingsWith(2));
        t.Ground();
        BodyId car = t.Dynamic(t.B.CreateBoxShape(new Vector3(1f, 0.5f, 0.25f)), new Vector3(128f, 128f, 0.27f), wantsContacts: true);
        t.B.SetBodyFriction(car, 0.6f);
        t.B.SetBodySharedTurnFriction(car, true);
        t.B.SetBodyAngularVelocity(car, new Vector3(0f, 0f, 1f));
        for (int i = 0; i < 5; i++)
            Step(t.B);
        Assert.True(t.B.SharedTurnContactsForTest(car) > 0, "the box on the ground recorded no contact");

        t.B.SetBodyTransform(car, new Vector3(138f, 128f, 0.25f), Quaternion.Identity, activate: true);

        Assert.Equal(0, t.B.SharedTurnContactsForTest(car));
    }

    // A body given a pose and velocities at once (a region crossing's arrival, a script's teleport of a physical object)
    // no longer touches what the held points touched, as with a transform alone.
    [Fact]
    public void SetBodyPoseAndVelocity_UnderTheRule_ForgetsTheContactsRecordedWhereTheBodyWas()
    {
        using var t = new JoltTestBackend(SettingsWith(2));
        t.Ground();
        BodyId car = t.Dynamic(t.B.CreateBoxShape(new Vector3(1f, 0.5f, 0.25f)), new Vector3(128f, 128f, 0.27f), wantsContacts: true);
        t.B.SetBodyFriction(car, 0.6f);
        t.B.SetBodySharedTurnFriction(car, true);
        t.B.SetBodyAngularVelocity(car, new Vector3(0f, 0f, 1f));
        for (int i = 0; i < 5; i++)
            Step(t.B);
        Assert.True(t.B.SharedTurnContactsForTest(car) > 0, "the box on the ground recorded no contact");

        t.B.SetBodyPoseAndVelocity(car, new Vector3(138f, 128f, 0.25f), Quaternion.Identity, new Vector3(2f, 0f, 0f), Vector3.Zero);

        Assert.Equal(0, t.B.SharedTurnContactsForTest(car));
    }

    // A new shape (a resized prim, a changed linkset) moves the body's centre of mass and its surface, so the points of
    // the step before no longer lie on it. Jolt drops its own contact cache for the body then (BodyInterface::SetShape
    // invalidates it), and the rule forgets its points with it.
    [Fact]
    public void SetBodyShape_UnderTheRule_ForgetsTheContactsRecordedOnTheOldShape()
    {
        using var t = new JoltTestBackend(SettingsWith(2));
        t.Ground();
        BodyId car = t.Dynamic(t.B.CreateBoxShape(new Vector3(1f, 0.5f, 0.25f)), new Vector3(128f, 128f, 0.27f), wantsContacts: true);
        t.B.SetBodyFriction(car, 0.6f);
        t.B.SetBodySharedTurnFriction(car, true);
        t.B.SetBodyAngularVelocity(car, new Vector3(0f, 0f, 1f));
        for (int i = 0; i < 5; i++)
            Step(t.B);
        Assert.True(t.B.SharedTurnContactsForTest(car) > 0, "the box on the ground recorded no contact");

        t.B.SetBodyShape(car, t.B.CreateBoxShape(new Vector3(0.5f, 0.25f, 0.25f)), recomputeMass: true);

        Assert.Equal(0, t.B.SharedTurnContactsForTest(car));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(6)]
    public void Step_UnderTheRule_CountsEachCollisionStepInTheOneListener(int n)
    {
        using var t = new JoltTestBackend(SettingsWith(n));
        BodyId a = Box(t, 20f);
        t.B.SetBodySharedTurnFriction(a, true);
        t.B.TimeStepListenerForTest = true;
        long steps0 = t.B.CollisionStepForTest, calls0 = t.B.OnStepCallsForTest;

        for (int i = 0; i < 3; i++)
            Step(t.B);

        Assert.Equal(3 * n, t.B.OnStepCallsForTest - calls0);   // the backend's own listener ran each collision step
        Assert.Equal(3 * n, t.B.CollisionStepForTest - steps0);
    }
}
