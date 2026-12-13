/* Copyright (c) 2026 Legion Builds
 *
 * This Source Code Form is subject to the terms of the Mozilla Public
 * License, v. 2.0. If a copy of the MPL was not distributed with this
 * file, You can obtain one at https://mozilla.org/MPL/2.0/.
 */

using System.Diagnostics;
using Nini.Config;
using OpenMetaverse;
using OpenSim.Framework;
using OpenSim.Region.Framework.Scenes;
using OpenSim.Region.PhysicsModules.SharedBase;
using OpenSim.Tests.Common;
using Xunit;

namespace OpenSim.Region.Framework.Tests.Scenes.Tests;

/// <summary>
/// [RegionIdle]: an empty region at rest runs its heartbeat slowly and goes back to full rate as soon as anything
/// needs it.
/// </summary>
public class RegionIdleTests : OpenSimTestCase
{
    private sealed class StandInActor : NullPhysicsActor
    {
        public bool Physical;
        public Vector3 Speed;
        public override bool IsPhysical { get => Physical; set => Physical = value; }
        public override Vector3 Velocity { get => Speed; set => Speed = value; }
    }

    private sealed class StandInScene : PhysicsScene
    {
        public readonly List<float> Steps = new();

        public override PhysicsActor AddPrimShape(string primName, PrimitiveBaseShape pbs, Vector3 position,
            Vector3 size, Quaternion rotation, bool isPhysical, uint localid)
            => new StandInActor { Physical = isPhysical };

        public override PhysicsActor AddAvatar(string avName, Vector3 position, Vector3 velocity, Vector3 size, bool isFlying) => new StandInActor();
        public override void RemoveAvatar(PhysicsActor actor) { }
        public override void RemovePrim(PhysicsActor prim) { }
        public override float Simulate(float timeStep) { Steps.Add(timeStep); return 0f; }
        public override void SetTerrain(float[] heightMap) { }
        public override void SetWaterLevel(float baseheight) { }
        public override void DeleteTerrain() { }
        public override void Dispose() { }
        public override Dictionary<uint, float> GetTopColliders() => new();
    }

    private long m_now = 1_000_000;
    private StandInScene m_physics;

    private TestScene NewScene(bool enabled = true, int afterSeconds = 60, float rate = 1f)
    {
        IniConfigSource config = new();
        IConfig idle = config.AddConfig("RegionIdle");
        idle.Set("Enabled", enabled);
        idle.Set("IdleAfterSeconds", afterSeconds);
        idle.Set("IdleFrameRate", rate);

        TestScene scene = new SceneHelpers().SetupScene("Idle region", TestHelpers.ParseTail(0x1d1e), 1000, 1000, config);
        m_physics = new StandInScene();
        scene.PhysicsScene = m_physics;
        scene.IdleClock = () => m_now;
        return scene;
    }

    /// <summary>The region has been quiet for as long as it takes to idle.</summary>
    private void Settle(Scene scene, int seconds = 60)
    {
        scene.EvaluateIdle();
        m_now += seconds * 1000L;
        scene.EvaluateIdle();
    }

    private static SceneObjectGroup AddObject(Scene scene)
        => SceneHelpers.AddSceneObject(scene, 1, TestHelpers.ParseTail(0x2), "part", 0x100);

    [Fact]
    public void AnEmptyRegionIdlesOnlyAfterTheQuietTime()
    {
        Scene scene = NewScene();
        scene.EvaluateIdle();
        m_now += 59_999;
        scene.EvaluateIdle();
        Assert.False(scene.IsIdle);

        m_now += 1;
        scene.EvaluateIdle();

        Assert.True(scene.IsIdle);
    }

    [Fact]
    public void ADisabledRegionNeverIdles()
    {
        Scene scene = NewScene(enabled: false);

        Settle(scene, 3600);

        Assert.False(scene.IdleModeEnabled);
        Assert.False(scene.IsIdle);
        Assert.Equal(scene.FrameTime * 1000.0, scene.HeartbeatIntervalMS, 3);
    }

    [Fact]
    public void ARegionWithoutTheSectionNeverIdles()
    {
        Scene scene = new SceneHelpers().SetupScene();
        scene.IdleClock = () => m_now;

        Settle(scene, 3600);

        Assert.False(scene.IsIdle);
    }

    [Fact]
    public void ARootAgentKeepsTheRegionAwake()
    {
        Scene scene = NewScene();
        SceneHelpers.AddScenePresence(scene, TestHelpers.ParseTail(0x9));

        Settle(scene, 3600);

        Assert.False(scene.IsIdle);
    }

    [Fact]
    public void AChildAgentKeepsTheRegionAwake()
    {
        Scene scene = NewScene();
        SceneHelpers.AddChildScenePresence(scene, TestHelpers.ParseTail(0x9));

        Settle(scene, 3600);

        Assert.False(scene.IsIdle);
    }

    [Fact]
    public void AMovingPhysicalObjectKeepsTheRegionAwakeAndOneAtRestDoesNot()
    {
        Scene scene = NewScene();
        SceneObjectGroup group = AddObject(scene);
        group.UpdateFlags(true, false, false, false);
        StandInActor actor = (StandInActor)group.RootPart.PhysActor;
        actor.Speed = new Vector3(0, 0, 1);

        Settle(scene);
        Assert.False(scene.IsIdle);

        actor.Speed = Vector3.Zero;
        Settle(scene);
        Assert.True(scene.IsIdle);
    }

    [Fact]
    public void AMovingKeyframedObjectKeepsTheRegionAwake()
    {
        Scene scene = NewScene();
        SceneObjectGroup group = AddObject(scene);
        KeyframeMotion motion = NewMotion(group);
        motion.Start();
        try
        {
            Settle(scene);
            Assert.False(scene.IsIdle);
        }
        finally
        {
            motion.Stop();
        }

        Settle(scene);
        Assert.True(scene.IsIdle);
    }

    private static KeyframeMotion NewMotion(SceneObjectGroup group)
    {
        var motion = new KeyframeMotion(group, KeyframeMotion.PlayMode.Forward,
            KeyframeMotion.DataFormat.Translation | KeyframeMotion.DataFormat.Rotation);
        motion.SetKeyframes(new[]
        {
            new KeyframeMotion.Keyframe { Position = new Vector3(2, 0, 0), Rotation = Quaternion.Identity, TimeMS = 600_000 },
        });
        group.RootPart.KeyframeMotion = motion;
        return motion;
    }

    private TestScene IdleScene()
    {
        TestScene scene = NewScene();
        Settle(scene);
        Assert.True(scene.IsIdle);
        return scene;
    }

    private static AgentCircuitData Circuit(Scene scene, int tail)
        => SceneHelpers.GenerateAgentData(TestHelpers.ParseTail(tail));

    [Theory]
    [InlineData(Constants.TeleportFlags.ViaLogin)]
    [InlineData(Constants.TeleportFlags.ViaLocation)]
    [InlineData(Constants.TeleportFlags.ViaGodlikeLure)]
    public void AnIncomingAgentWakesTheRegion(Constants.TeleportFlags flags)
    {
        Scene scene = IdleScene();

        scene.NewUserConnection(Circuit(scene, 0x9), (uint)flags, null, out _);

        Assert.False(scene.IsIdle);
    }

    [Fact]
    public void ALoginWaitingForItsViewerKeepsTheRegionAwake()
    {
        Scene scene = NewScene();
        AgentCircuitData circuit = Circuit(scene, 0x9);
        Assert.True(scene.NewUserConnection(circuit, (uint)Constants.TeleportFlags.ViaLogin, null, out string reason), reason);
        Assert.NotEmpty(scene.LoginsAwaitingViewer);

        Settle(scene);

        Assert.False(scene.IsIdle);
    }

    [Fact]
    public void AnAgentConnectionWakesTheRegion()
    {
        Scene scene = IdleScene();

        SceneHelpers.AddScenePresence(scene, TestHelpers.ParseTail(0x9));

        Assert.False(scene.IsIdle);
    }

    [Fact]
    public void AnObjectArrivingFromANeighbourWakesTheRegion()
    {
        Scene source = new SceneHelpers().SetupScene();
        SceneObjectGroup arriving = AddObject(source);
        Scene scene = IdleScene();

        scene.IncomingCreateObject(new Vector3(10, 10, 30), arriving);

        Assert.False(scene.IsIdle);
    }

    [Fact]
    public void AnObjectBecomingPhysicalWakesTheRegion()
    {
        Scene scene = NewScene();
        SceneObjectGroup group = AddObject(scene);
        Settle(scene);
        Assert.True(scene.IsIdle);

        group.UpdateFlags(true, false, false, false);

        Assert.False(scene.IsIdle);
    }

    public static TheoryData<string> ScriptedMotions => new()
    {
        "impulse", "angular impulse", "move to target", "look at", "hover", "velocity", "angular velocity",
        "force", "torque", "buoyancy", "vehicle",
    };

    [Theory]
    [MemberData(nameof(ScriptedMotions))]
    public void AScriptStartingMotionOnAPhysicalObjectWakesTheRegion(string motion)
    {
        Scene scene = NewScene();
        SceneObjectGroup group = AddObject(scene);
        group.UpdateFlags(true, false, false, false);
        Settle(scene);
        Assert.True(scene.IsIdle);
        SceneObjectPart root = group.RootPart;

        switch (motion)
        {
            case "impulse": root.ApplyImpulse(Vector3.UnitZ, false); break;
            case "angular impulse": root.ApplyAngularImpulse(Vector3.UnitZ, false); break;
            case "move to target": group.MoveToTarget(new Vector3(1, 1, 1), 1f); break;
            case "look at": group.RotLookAt(Quaternion.Identity, 1f, 1f); break;
            case "hover": group.SetHoverHeight(5f, PIDHoverType.Ground, 1f); break;
            case "velocity": root.SetVelocity(Vector3.UnitX, false); break;
            case "angular velocity": root.SetAngularVelocity(Vector3.UnitX, false); break;
            case "force": root.SetForce(Vector3.UnitX); break;
            case "torque": root.SetTorque(Vector3.UnitX, false); break;
            case "buoyancy": root.SetBuoyancy(1f); break;
            case "vehicle": root.SetVehicleType((int)Vehicle.TYPE_CAR); break;
        }

        Assert.False(scene.IsIdle);
    }

    [Fact]
    public void AScriptStartingKeyframedMotionWakesTheRegion()
    {
        Scene scene = NewScene();
        SceneObjectGroup group = AddObject(scene);
        KeyframeMotion motion = NewMotion(group);
        Settle(scene);
        Assert.True(scene.IsIdle);

        motion.Start();
        try
        {
            Assert.False(scene.IsIdle);
        }
        finally
        {
            motion.Stop();
        }
    }

    [Fact]
    public void AWokenRegionWaitsTheQuietTimeAgain()
    {
        Scene scene = IdleScene();
        scene.WakeFromIdle("test");

        m_now += 59_999;
        scene.EvaluateIdle();
        Assert.False(scene.IsIdle);

        m_now += 1;
        scene.EvaluateIdle();
        Assert.True(scene.IsIdle);
    }

    [Theory]
    [InlineData(1f, 1000.0)]
    [InlineData(2f, 500.0)]
    [InlineData(0.01f, 2000.0)] // no slower than one frame in two seconds: the heartbeat must not look stalled
    public void TheIdleHeartbeatRunsAtTheConfiguredRate(float rate, double intervalMS)
    {
        Scene scene = NewScene(rate: rate);
        Assert.Equal(scene.FrameTime * 1000.0, scene.HeartbeatIntervalMS, 3);

        Settle(scene);

        Assert.Equal(intervalMS, scene.HeartbeatIntervalMS, 3);
    }

    [Fact]
    public void PhysicsKeepsItsTimestepWhileIdle()
    {
        Scene scene = NewScene(rate: 4f);
        scene.Update(2);
        Settle(scene);
        Assert.True(scene.IsIdle);

        scene.Update(3);

        Assert.Equal(5, m_physics.Steps.Count);
        Assert.All(m_physics.Steps, step => Assert.Equal(scene.FrameTime, step));
    }

    [Fact]
    public void IdleFramesCountTheTimeTheyStandForInTheHousekeepingSchedule()
    {
        Scene scene = NewScene(rate: 2f);
        scene.Update(1);
        Settle(scene);
        Assert.True(scene.IsIdle);
        scene.Update(1);
        uint frame = scene.Frame;
        uint schedule = scene.ScheduleFrame;

        scene.Update(2);

        Assert.Equal(frame + 2, scene.Frame);
        Assert.InRange(scene.ScheduleFrame - schedule, 10u, 14u); // 2 x 500 ms in 90.8 ms frames
    }

    [Fact]
    public void AWakeEndsTheIdleSleepAtOnce()
    {
        Scene scene = NewScene(rate: 0.5f);
        scene.Update(1);
        Settle(scene);
        Assert.True(scene.IsIdle);
        Stopwatch watch = Stopwatch.StartNew();
        using Timer wake = new(_ => scene.WakeFromIdle("test"), null, 200, Timeout.Infinite);

        scene.Update(1);

        Assert.InRange(watch.ElapsedMilliseconds, 150, 1500);
        Assert.False(scene.IsIdle);
    }

    [Fact]
    public void AnIdleFrameSleepsForTheIdleInterval()
    {
        Scene scene = NewScene(rate: 4f);
        scene.Update(1);
        Settle(scene);
        Assert.True(scene.IsIdle);
        scene.Update(1);
        Stopwatch watch = Stopwatch.StartNew();

        scene.Update(2);

        Assert.True(watch.ElapsedMilliseconds >= 400, $"took {watch.ElapsedMilliseconds} ms");
    }
}
