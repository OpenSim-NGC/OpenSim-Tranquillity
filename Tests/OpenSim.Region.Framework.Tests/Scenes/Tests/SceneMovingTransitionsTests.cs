/* Copyright (c) 2026 Legion Builds
 *
 * This Source Code Form is subject to the terms of the Mozilla Public
 * License, v. 2.0. If a copy of the MPL was not distributed with this
 * file, You can obtain one at https://mozilla.org/MPL/2.0/.
 */

using System.Reflection;
using OpenSim.Framework;
using OpenSim.Region.Framework.Scenes;
using OpenSim.Region.PhysicsModules.BasicPhysics;
using OpenSim.Region.PhysicsModules.SharedBase;
using OpenSim.Tests.Common;

namespace OpenSim.Region.Framework.Scenes.Tests;

/// <summary>
/// The heartbeat's moving_start and moving_end for physical objects (Scene.CheckMovingTransitions), through each way
/// an object comes to be physical or stops being so. The physics scene is a stand-in whose actors keep the velocity
/// the test gives them.
/// </summary>
public class SceneMovingTransitionsTests : OpenSimTestCase
{
    private sealed class Actor(string name, uint localid, Vector3 position, Vector3 size, Quaternion rotation,
        PrimitiveBaseShape shape, Physics physics) : BasicPhysicsPrim(name, localid, position, size, rotation, shape)
    {
        private bool m_physical;
        private Vector3 m_velocity, m_spin;

        public override bool IsPhysical
        {
            get { physics.PhysicalReads++; return m_physical; }
            set { m_physical = value; }
        }

        public override Vector3 Velocity { get => m_velocity; set => m_velocity = value; }
        public override Vector3 RotationalVelocity { get => m_spin; set => m_spin = value; }
    }

    private sealed class Physics : BasicScene
    {
        public int PhysicalReads;

        public override PhysicsActor AddPrimShape(string primName, PrimitiveBaseShape pbs, Vector3 position,
            Vector3 size, Quaternion rotation, bool isPhysical, uint localid)
            => new Actor(primName, localid, position, size, rotation, pbs, this) { IsPhysical = isPhysical };

        public override void RemovePrim(PhysicsActor prim) { }
    }

    private sealed class Rig
    {
        public readonly TestScene Scene;
        public readonly Physics Physics = new();
        public readonly List<string> Events = new();
        private readonly Action m_walk;

        public Rig()
        {
            Scene = new SceneHelpers().SetupScene();
            Scene.PhysicsScene = Physics;
            Scene.EventManager.OnScriptMovingStartEvent += id => Events.Add("start " + id);
            Scene.EventManager.OnScriptMovingEndEvent += id => Events.Add("end " + id);
            m_walk = typeof(Scene).GetMethod("CheckMovingTransitions", BindingFlags.Instance | BindingFlags.NonPublic)
                .CreateDelegate<Action>(Scene);
        }

        public SceneObjectGroup Object(string name = "object")
        {
            var sog = SceneHelpers.AddSceneObject(Scene, name, TestHelpers.ParseTail(1));
            sog.ApplyPhysics();
            return sog;
        }

        /// <summary>An object not yet in the scene, saved with physics on.</summary>
        public SceneObjectGroup SavedPhysical()
        {
            var part = SceneHelpers.CreateSceneObjectPart("saved", UUID.Random(), TestHelpers.ParseTail(1));
            part.Flags |= PrimFlags.Physics;
            return new SceneObjectGroup(part);
        }

        public static void Physical(SceneObjectGroup sog, bool on) => sog.UpdateFlags(on, false, false, false);

        public static void Move(SceneObjectGroup sog, float speed)
            => sog.RootPart.PhysActor.Velocity = new Vector3(speed, 0, 0);

        /// <summary>One heartbeat's walk; returns the events it raised.</summary>
        public string[] Walk()
        {
            Events.Clear();
            m_walk();
            return Events.ToArray();
        }
    }

    private static string Start(SceneObjectGroup sog) => "start " + sog.RootPart.LocalId;
    private static string End(SceneObjectGroup sog) => "end " + sog.RootPart.LocalId;

    [Fact]
    public void ObjectsThatWereNeverPhysicalAreNotVisited()
    {
        var r = new Rig();
        for (int i = 0; i < 20; i++) r.Object("static " + i);
        r.Physics.PhysicalReads = 0;

        r.Walk().Should().BeEmpty();

        r.Physics.PhysicalReads.Should().Be(0);
    }

    [Fact]
    public void AMovingObjectStartsOnceAndEndsOnceWhenItComesToRest()
    {
        var r = new Rig();
        var sog = r.Object();
        Rig.Physical(sog, true);
        r.Walk().Should().BeEmpty();

        Rig.Move(sog, 1);
        r.Walk().Should().Equal(Start(sog));
        r.Walk().Should().BeEmpty();

        Rig.Move(sog, 0);
        r.Walk().Should().Equal(End(sog));
        r.Walk().Should().BeEmpty();
    }

    [Fact]
    public void PhysicsOffSaysNothingAndOnAgainAtRestEnds()
    {
        var r = new Rig();
        var sog = r.Object();
        Rig.Physical(sog, true);
        Rig.Move(sog, 1);
        r.Walk().Should().Equal(Start(sog));

        Rig.Physical(sog, false);
        r.Walk().Should().BeEmpty();

        Rig.Physical(sog, true);
        Rig.Move(sog, 0);
        r.Walk().Should().Equal(End(sog));
    }

    [Fact]
    public void ALinkedObjectSpeaksForItsRootOnlyAndAnUnlinkedPartForItself()
    {
        var r = new Rig();
        var root = r.Object("root");
        var other = r.Object("other");
        Rig.Physical(root, true);
        Rig.Physical(other, true);
        var child = other.RootPart;

        root.LinkToGroup(other);
        Rig.Move(root, 1);
        child.PhysActor.Velocity = new Vector3(1, 0, 0);
        r.Walk().Should().Equal(Start(root));

        var loose = root.DelinkFromGroup(child.LocalId);
        Rig.Move(loose, 1);
        r.Walk().Should().Equal(Start(loose));
    }

    [Fact]
    public void APhysicalObjectLinkedUnderAStaticRootSaysNothingUntilItIsUnlinked()
    {
        var r = new Rig();
        var root = r.Object("static root");
        var other = r.Object("physical");
        Rig.Physical(other, true);
        var child = other.RootPart;

        root.LinkToGroup(other);
        if (child.PhysActor != null) child.PhysActor.Velocity = new Vector3(1, 0, 0);
        r.Walk().Should().BeEmpty();

        var loose = root.DelinkFromGroup(child.LocalId);
        Rig.Physical(loose, true);
        Rig.Move(loose, 1);
        r.Walk().Should().Equal(Start(loose));
    }

    [Fact]
    public void ADeletedObjectSaysNothing()
    {
        var r = new Rig();
        var sog = r.Object();
        Rig.Physical(sog, true);
        Rig.Move(sog, 1);
        r.Walk().Should().Equal(Start(sog));

        r.Scene.DeleteSceneObject(sog, false);

        r.Walk().Should().BeEmpty();
    }

    [Fact]
    public void AnObjectLoadedWithPhysicsOnSpeaks()
    {
        var r = new Rig();
        var sog = r.SavedPhysical();
        r.Scene.AddRestoredSceneObject(sog, false, false).Should().BeTrue();
        sog.ApplyPhysics();

        Rig.Move(sog, 1);

        r.Walk().Should().Equal(Start(sog));
    }

    [Fact]
    public void APhysicalObjectCrossingInSpeaks()
    {
        var r = new Rig();
        var sog = r.SavedPhysical();
        // The add a crossing ends in; the transfer module in front of it is not part of the test scene.
        sog.AbsolutePosition = new Vector3(10, 10, 30);
        r.Scene.AddSceneObject(sog).Should().BeTrue();

        Rig.Move(sog, 1);

        r.Walk().Should().Equal(Start(sog));
    }
}
