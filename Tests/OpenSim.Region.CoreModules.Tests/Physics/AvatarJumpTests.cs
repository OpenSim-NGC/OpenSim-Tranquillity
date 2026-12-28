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
/// An avatar's jump in ubODE and BulletSim is as high standing, walking and running.
/// </summary>
public class AvatarJumpTests
{
    private const float JumpSpeed = 9.4f;           // ScenePresence.JumpSpeed
    private const float JumpHeight = 4.5f;

    [Theory]
    [InlineData(Ode, 0f, false)]
    [InlineData(Ode, Walk, false)]
    [InlineData(Ode, Walk, true)]
    [InlineData(Bullet, 0f, false)]
    [InlineData(Bullet, Walk, false)]
    [InlineData(Bullet, Walk, true)]
    public void A_jump_is_as_high_standing_walking_and_running(string engine, float speed, bool run)
    {
        using var world = new AvatarPhysicsWorld(engine);
        PhysicsActor av = world.Avatar(60f, 60f);
        av.SetAlwaysRun = run;
        world.Step(1f);
        var walk = new Vector3(speed, 0f, 0f);
        av.TargetVelocity = walk;
        world.Step(1f);
        float z0 = av.Position.Z, x0 = av.Position.X;
        world.Step(0.5f);
        float way = av.Position.X - x0;   // in half a second

        av.AvatarJump(JumpSpeed);
        float top = z0;
        for (int i = 0; i < 25; i++)
        {
            av.TargetVelocity = walk;   // ScenePresence sets it again with every agent update
            if (i == 5)
                x0 = av.Position.X;
            world.Step(Heartbeat);
            top = MathF.Max(top, av.Position.Z);
            if (i == 9)
                Assert.InRange(av.Position.X - x0, way - 0.15f, way + 0.15f);   // as fast in the air
        }

        Assert.InRange(top - z0, JumpHeight - 0.1f, JumpHeight + 0.1f);
        Assert.InRange(av.Position.Z - z0, -0.05f, 0.05f);   // and down again
    }

    [Theory]
    [InlineData(Ode)]
    [InlineData(Bullet)]
    public void A_wall_the_avatar_touches_does_not_hold_back_its_jump(string engine)
    {
        using var world = new AvatarPhysicsWorld(engine);
        world.Box(62f, 60f, 0f, new Vector3(2f, 6f, 8f));
        PhysicsActor av = world.Avatar(60f, 60f);
        world.Step(1f);
        av.TargetVelocity = new Vector3(Walk, 0f, 0f);
        world.Step(1f);
        float z0 = av.Position.Z, top = z0;
        av.AvatarJump(JumpSpeed);
        for (int i = 0; i < 15; i++)
        {
            world.Step(Heartbeat);
            top = MathF.Max(top, av.Position.Z);
        }
        Assert.InRange(top - z0, JumpHeight - 0.1f, JumpHeight + 0.1f);
    }
}
