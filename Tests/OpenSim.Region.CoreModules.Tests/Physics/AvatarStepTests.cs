/*
 * Copyright (c) 2026, Tranquillity - OpenSimulator NGC
 * Utopia Skye LLC
 *
 * This Source Code Form is subject to the terms of the
 * Mozilla Public License, v. 2.0. If a copy of the MPL was not distributed
 * with this file, You can obtain one at http://mozilla.org/MPL/2.0/.
 */

using OpenMetaverse;
using OpenSim.Region.PhysicsModules.SharedBase;
using Xunit;
using static OpenSim.Region.CoreModules.Tests.Physics.AvatarPhysicsWorld;

namespace OpenSim.Region.CoreModules.Tests.Physics;

/// <summary>
/// An avatar walks up low steps without being stopped or thrown into the air. Each physics engine has a class of its own.
/// </summary>
public abstract class AvatarStepTests
{
    private readonly string _engine;

    protected AvatarStepTests(string engine) => _engine = engine;

    public static TheoryData<float, bool, bool> Steps()
    {
        var data = new TheoryData<float, bool, bool>();
        foreach (float speed in new[] { 0.2f * Walk, Walk })
            foreach (bool run in new[] { false, true })
                foreach (bool hollow in new[] { false, true })
                    if (!run || speed == Walk)
                        data.Add(speed, run, hollow);
        return data;
    }

    // The avatar walks from the ground onto a box, and must be a metre onto it in time, never far above its top.
    [Theory]
    [MemberData(nameof(Steps))]
    public void Low_steps_are_walked_up_without_a_bump(float speed, bool run, bool hollow)
    {
        float[] heights = { 0.01f, 0.02f, 0.05f, 0.1f, 0.2f, 0.3f, 0.4f, 0.5f };
        using var world = new AvatarPhysicsWorld(_engine);
        var avatars = new List<PhysicsActor>();
        for (int i = 0; i < heights.Length; i++)
        {
            float y = 20f + 12f * i;
            world.Box(60.8f + 0.5f, y, 0f, new Vector3(1f, 6f, heights[i]), hollow);
            PhysicsActor av = world.Avatar(60f, y);
            av.SetAlwaysRun = run;
            avatars.Add(av);
        }
        world.Step(1.5f);
        float[] z0 = avatars.Select(a => a.Position.Z).ToArray();
        foreach (PhysicsActor av in avatars)
            av.TargetVelocity = new Vector3(speed, 0f, 0f);

        var top = new float[heights.Length];
        float time = speed == Walk ? 1.5f : 5f;
        for (float t = 0; t < time; t += Heartbeat)
        {
            world.Step(Heartbeat);
            for (int i = 0; i < heights.Length; i++)
                top[i] = MathF.Max(top[i], avatars[i].Position.Z - z0[i]);
        }
        for (int i = 0; i < heights.Length; i++)
        {
            Assert.True(avatars[i].Position.X > 61.8f, $"stopped by {heights[i]} m at x {avatars[i].Position.X}");
            Assert.True(top[i] < heights[i] + 0.15f, $"{heights[i]} m: rose {top[i]} m");
        }
    }

    [Fact]
    public void Low_bricks_that_make_a_wall_are_not_climbed()
    {
        using var world = new AvatarPhysicsWorld(_engine);
        for (int i = 0; i < 6; i++)
            world.Box(62f, 60f, 0.25f * i, new Vector3(2f, 6f, 0.25f));
        world.Box(62f, 100f, 0f, new Vector3(2f, 6f, 1.5f));
        PhysicsActor bricks = world.Avatar(60f, 60f), high = world.Avatar(60f, 100f);
        world.Step(1f);
        float z0 = bricks.Position.Z;
        bricks.TargetVelocity = high.TargetVelocity = new Vector3(Walk, 0f, 0f);
        world.Step(4f);
        Assert.InRange(bricks.Position.Z - z0, -0.05f, 0.1f);
        Assert.InRange(bricks.Position.X, 60f, 61f);
        Assert.InRange(high.Position.Z - z0, -0.05f, 0.1f);
        Assert.InRange(high.Position.X, 60f, 61f);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Stairs_and_ramps_are_walked_up_without_leaving_them(bool run)
    {
        using var world = new AvatarPhysicsWorld(_engine);
        // eight stairs of 25 cm, 30 cm deep, then a landing
        for (int i = 0; i < 8; i++)
            world.Box(61f + 0.3f * i + 5f, 60f, 0.25f * i, new Vector3(10f, 4f, 0.25f));
        // a ramp of 30 degrees up to 2 m, then a landing
        float a = MathF.PI / 6f;
        var normal = new Vector3(-MathF.Sin(a), 0f, MathF.Cos(a));
        Vector3 middle = new Vector3(61f + 1f / MathF.Tan(a), 100f, 1f) - normal * 0.25f;
        world.Box(middle.X, middle.Y, middle.Z - 0.25f, new Vector3(4f, 4f, 0.5f), false, Quaternion.CreateFromAxisAngle(0f, 1f, 0f, -a));
        float end = 61f + 2f / MathF.Tan(a);
        world.Box(end + 5f, 100f, 0f, new Vector3(10f, 4f, 2f));

        PhysicsActor stairs = world.Avatar(60f, 60f), ramp = world.Avatar(60f, 100f);
        stairs.SetAlwaysRun = ramp.SetAlwaysRun = run;
        world.Step(1f);
        float z0 = stairs.Position.Z, topStairs = 0f, topRamp = 0f;
        stairs.TargetVelocity = ramp.TargetVelocity = new Vector3(Walk, 0f, 0f);
        for (int i = 0; i < 25; i++)
        {
            world.Step(Heartbeat);
            topStairs = MathF.Max(topStairs, stairs.Position.Z - z0);
            topRamp = MathF.Max(topRamp, ramp.Position.Z - z0);
        }
        Assert.InRange(topStairs, 1.95f, 2.2f);
        Assert.InRange(topRamp, 1.95f, 2.2f);
    }

    [Fact]
    public void A_step_under_a_low_ceiling_does_not_push_the_avatar_through_it()
    {
        using var world = new AvatarPhysicsWorld(_engine);
        world.Box(63f, 60f, 0f, new Vector3(4f, 4f, 0.4f));
        world.Box(60f, 60f, 2.05f, new Vector3(8f, 4f, 0.3f));   // the avatar is 1.9 m tall
        PhysicsActor av = world.Avatar(60f, 60f);
        world.Step(1f);
        float z0 = av.Position.Z, top = z0;
        av.TargetVelocity = new Vector3(Walk, 0f, 0f);
        for (int i = 0; i < 30; i++)
        {
            world.Step(Heartbeat);
            top = MathF.Max(top, av.Position.Z);
        }
        Assert.True(top - z0 < 0.25f, $"rose {top - z0} m");
        Assert.InRange(av.Position.X, 59.5f, 61.2f);
    }
}
