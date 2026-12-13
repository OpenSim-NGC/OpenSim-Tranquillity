/*
 * Copyright (c) 2026, Tranquillity - OpenSimulator NGC
 * Utopia Skye LLC
 *
 * This Source Code Form is subject to the terms of the
 * Mozilla Public License, v. 2.0. If a copy of the MPL was not distributed
 * with this file, You can obtain one at http://mozilla.org/MPL/2.0/.
 */

using OpenMetaverse;
using OpenSim.Framework;
using OpenSim.Region.Framework.Scenes;
using OpenSim.Region.PhysicsModules.SharedBase;
using OpenSim.Tests.Common;
using Xunit;

namespace OpenSim.Region.Framework.Tests.Scenes.Tests;

/// <summary>
/// The scene's physical prim count (SceneGraph.GetActiveObjectsCount, the ActivePrim statistic) is the number of
/// parts with a physical actor. Edits of a part's physics shape type and flags must keep it so.
/// </summary>
public class PhysicalPrimCountTests
{
    /// <summary>An actor that keeps its physical state, as an engine does (BasicPhysics always answers false).</summary>
    private sealed class StandInActor : NullPhysicsActor
    {
        public bool Physical;
        public override bool IsPhysical { get => Physical; set => Physical = value; }
    }

    private sealed class StandInScene : PhysicsScene
    {
        public override PhysicsActor AddPrimShape(string primName, PrimitiveBaseShape pbs, Vector3 position,
            Vector3 size, Quaternion rotation, bool isPhysical, uint localid)
            => new StandInActor { Physical = isPhysical };

        public override PhysicsActor AddAvatar(string avName, Vector3 position, Vector3 velocity, Vector3 size, bool isFlying) => null;
        public override void RemoveAvatar(PhysicsActor actor) { }
        public override void RemovePrim(PhysicsActor prim) { }
        public override float Simulate(float timeStep) => 0f;
        public override void SetTerrain(float[] heightMap) { }
        public override void SetWaterLevel(float baseheight) { }
        public override void DeleteTerrain() { }
        public override void Dispose() { }
        public override Dictionary<uint, float> GetTopColliders() => new();
    }

    private static Scene SceneWithStandInPhysics()
    {
        TestScene scene = new SceneHelpers().SetupScene();
        scene.PhysicsScene = new StandInScene();
        Assert.True(scene.PhysicalPrims);
        return scene;
    }

    private static (Scene scene, SceneObjectGroup group) LinkedObject()
    {
        Scene scene = SceneWithStandInPhysics();
        SceneObjectGroup group = SceneHelpers.AddSceneObject(scene, 2, TestHelpers.ParseTail(0x2), "part", 0x100);
        return (scene, group);
    }

    private static int PhysicalPartsWithActors(SceneObjectGroup group)
        => group.Parts.Count(p => p.PhysActor is not null && p.PhysActor.IsPhysical);

    [Fact]
    public void PhysicsShapeType_NoneOnNonPhysicalChild_LeavesTheCountAlone()
    {
        (Scene scene, SceneObjectGroup group) = LinkedObject();
        SceneObjectPart child = group.Parts.First(p => p != group.RootPart);
        Assert.NotNull(child.PhysActor);
        Assert.Equal(0, scene.SceneGraph.GetActiveObjectsCount());

        child.PhysicsShapeType = (byte)PhysShapeType.none;

        Assert.Null(child.PhysActor);
        Assert.Equal(0, scene.SceneGraph.GetActiveObjectsCount());
    }

    [Fact]
    public void PhysicsShapeType_NoneOnPhysicalChild_LowersTheCountByOne()
    {
        (Scene scene, SceneObjectGroup group) = LinkedObject();
        group.UpdateFlags(true, false, false, false);
        SceneObjectPart child = group.Parts.First(p => p != group.RootPart);
        Assert.Equal(2, PhysicalPartsWithActors(group));
        Assert.Equal(2, scene.SceneGraph.GetActiveObjectsCount());

        child.PhysicsShapeType = (byte)PhysShapeType.none;

        Assert.Equal(1, PhysicalPartsWithActors(group));
        Assert.Equal(1, scene.SceneGraph.GetActiveObjectsCount());
    }

    [Fact]
    public void UpdatePrimFlags_PhysicsOnAPartWithNoActor_CountsItOnce()
    {
        Scene scene = SceneWithStandInPhysics();
        SceneObjectGroup group = SceneHelpers.AddSceneObject(scene);
        SceneObjectPart part = group.RootPart;
        // Phantom and not physical: the part has no actor.
        part.UpdatePrimFlags(false, false, true, false, false);
        Assert.Null(part.PhysActor);
        Assert.Equal(0, scene.SceneGraph.GetActiveObjectsCount());

        part.UpdatePrimFlags(true, false, false, false, false);

        Assert.NotNull(part.PhysActor);
        Assert.True(part.PhysActor.IsPhysical);
        Assert.Equal(1, scene.SceneGraph.GetActiveObjectsCount());

        part.UpdatePrimFlags(false, false, false, false, false);

        Assert.Equal(0, scene.SceneGraph.GetActiveObjectsCount());
    }
}
