/*
 * Copyright (c) 2026, Tranquillity - OpenSimulator NGC
 * Utopia Skye LLC
 *
 * This Source Code Form is subject to the terms of the
 * Mozilla Public License, v. 2.0. If a copy of the MPL was not distributed
 * with this file, You can obtain one at http://mozilla.org/MPL/2.0/.
 */

using Nini.Config;
using OpenMetaverse;
using OpenSim.Framework;
using OpenSim.Region.Framework.Scenes;
using OpenSim.Region.PhysicsModules.SharedBase;
using OpenSim.Tests.Common;
using Xunit;

namespace OpenSim.Region.Framework.Tests.Scenes.Tests;

/// <summary>
/// With [Startup] physical_prim = false the physics flag is kept but not honoured: no part gets a physical actor,
/// whether it is rezzed, loaded or set physical by a viewer or script, and the scene's physical prim count
/// (SceneGraph.GetActiveObjectsCount, the ActivePrim statistic) stays at zero.
/// </summary>
public class PhysicalPrimDisabledTests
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

        public override PhysicsActor AddAvatar(string avName, Vector3 position, Vector3 velocity, Vector3 size, bool isFlying) => null!;
        public override void RemoveAvatar(PhysicsActor actor) { }
        public override void RemovePrim(PhysicsActor prim) { }
        public override float Simulate(float timeStep) => 0f;
        public override void SetTerrain(float[] heightMap) { }
        public override void SetWaterLevel(float baseheight) { }
        public override void DeleteTerrain() { }
        public override void Dispose() { }
        public override Dictionary<uint, float> GetTopColliders() => new();
    }

    private static Scene SceneWithPhysicalPrimsOff()
    {
        IConfigSource config = new IniConfigSource();
        config.AddConfig("Startup").Set("physical_prim", "false");
        TestScene scene = new SceneHelpers().SetupScene("physical_prim off", UUID.Random(), 1000, 1000, config);
        scene.PhysicsScene = new StandInScene();
        Assert.False(scene.PhysicalPrims);
        return scene;
    }

    private static SceneObjectGroup PhysicalObject()
    {
        SceneObjectGroup group = SceneHelpers.CreateSceneObject(2, TestHelpers.ParseTail(0x2), "part", 0x100);
        foreach (SceneObjectPart part in group.Parts)
            part.AddFlag(PrimFlags.Physics);
        return group;
    }

    private static void AssertNoPartIsPhysical(SceneObjectGroup group)
    {
        foreach (SceneObjectPart part in group.Parts)
        {
            Assert.NotNull(part.PhysActor);
            Assert.False(part.PhysActor.IsPhysical, $"{part.Name} has a physical actor");
        }
    }

    [Fact]
    public void AddNewSceneObject_PhysicalObject_GetsNonPhysicalActorsAndIsNotCounted()
    {
        Scene scene = SceneWithPhysicalPrimsOff();
        SceneObjectGroup group = PhysicalObject();

        scene.AddNewSceneObject(group, false);

        AssertNoPartIsPhysical(group);
        Assert.Equal(0, scene.SceneGraph.GetActiveObjectsCount());
        Assert.True(group.UsesPhysics);   // the flag is kept, only not honoured
    }

    [Fact]
    public void AddRestoredSceneObject_PhysicalObject_GetsNonPhysicalActorsAndIsNotCounted()
    {
        Scene scene = SceneWithPhysicalPrimsOff();
        SceneObjectGroup group = PhysicalObject();

        scene.AddRestoredSceneObject(group, false, false);

        AssertNoPartIsPhysical(group);
        Assert.Equal(0, scene.SceneGraph.GetActiveObjectsCount());
    }

    [Fact]
    public void ScriptSetPhysicsStatus_PhantomObjectWithNoActor_GetsNonPhysicalActorsAndIsNotCounted()
    {
        Scene scene = SceneWithPhysicalPrimsOff();
        SceneObjectGroup group = SceneHelpers.AddSceneObject(scene, 2, TestHelpers.ParseTail(0x2), "part", 0x100);
        // Phantom and not physical: the parts have no actor.
        group.UpdateFlags(false, false, true, false);
        Assert.All(group.Parts, p => Assert.Null(p.PhysActor));

        // llSetStatus(STATUS_PHYSICS, TRUE)
        group.ScriptSetPhysicsStatus(true);

        AssertNoPartIsPhysical(group);
        Assert.Equal(0, scene.SceneGraph.GetActiveObjectsCount());
    }

    [Fact]
    public void UpdateFlags_PhysicsOnObjectWithActors_LeavesThemNonPhysical()
    {
        Scene scene = SceneWithPhysicalPrimsOff();
        SceneObjectGroup group = SceneHelpers.AddSceneObject(scene, 2, TestHelpers.ParseTail(0x2), "part", 0x100);

        // the viewer's physics checkbox
        group.UpdateFlags(true, false, false, false);

        AssertNoPartIsPhysical(group);
        Assert.Equal(0, scene.SceneGraph.GetActiveObjectsCount());
    }

    [Fact]
    public void UpdateFlags_PhantomAndNotPhysicalOnPhysicalObject_LeavesTheCountAtZero()
    {
        Scene scene = SceneWithPhysicalPrimsOff();
        SceneObjectGroup group = PhysicalObject();
        scene.AddNewSceneObject(group, false);

        group.UpdateFlags(false, false, true, false);

        Assert.Equal(0, scene.SceneGraph.GetActiveObjectsCount());
    }

    [Fact]
    public void DeleteSceneObject_PhysicalObject_LeavesTheCountAtZero()
    {
        Scene scene = SceneWithPhysicalPrimsOff();
        SceneObjectGroup group = PhysicalObject();
        scene.AddNewSceneObject(group, false);

        scene.DeleteSceneObject(group, false);

        Assert.Equal(0, scene.SceneGraph.GetActiveObjectsCount());
    }
}
