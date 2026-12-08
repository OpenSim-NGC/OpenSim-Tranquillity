/*
 * Copyright (c) 2025, Tranquillity - OpenSimulator NGC
 * Utopia Skye LLC
 *
 * This Source Code Form is subject to the terms of the
 * Mozilla Public License, v. 2.0. If a copy of the MPL was not distributed
 * with this file, You can obtain one at http://mozilla.org/MPL/2.0/.
 */

using OpenMetaverse;
using OpenSim.Framework;
using OpenSim.Tests.Common;

namespace OpenSim.Region.Framework.Scenes.Tests;

/// <summary>
/// An object update goes into the priority queue the Prioritizer picks from the distance to the viewer's avatar. A
/// distance that is not a number, or is infinite, must still give one of the queues (the lowest priority), and the
/// queue must not report an update as queued when it is not.
/// </summary>
public class PrioritizerNonFiniteDistanceTests : OpenSimTestCase
{
    public static TheoryData<UpdatePrioritizationSchemes, float> NonFiniteHeights => new()
    {
        { UpdatePrioritizationSchemes.BestAvatarResponsiveness, float.PositiveInfinity },
        { UpdatePrioritizationSchemes.BestAvatarResponsiveness, float.NaN },
        { UpdatePrioritizationSchemes.SimpleAngularDistance, float.PositiveInfinity },
        { UpdatePrioritizationSchemes.SimpleAngularDistance, float.NaN },
    };

    [Theory]
    [MemberData(nameof(NonFiniteHeights))]
    public void GetUpdatePriority_NonFiniteDistance_ReturnsLowestPriorityQueue(
        UpdatePrioritizationSchemes scheme, float height)
    {
        TestHelpers.InMethod();
        Scene scene = new SceneHelpers().SetupScene();
        scene.UpdatePrioritizationScheme = scheme;
        ScenePresence sp = SceneHelpers.AddScenePresence(scene, TestHelpers.ParseTail(0x1));
        SceneObjectGroup group = SceneHelpers.CreateSceneObject(1, TestHelpers.ParseTail(0x99), "far", 0x100);
        group.AbsolutePosition = new Vector3(128, 128, height);

        int priority = new Prioritizer(scene).GetUpdatePriority(sp.ControllingClient, group.RootPart);

        Assert.Equal(PriorityQueue.NumberOfQueues - 1, priority);
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(PriorityQueue.NumberOfQueues)]
    public void Enqueue_QueueOutOfRange_ReturnsFalseAndQueuesNothing(int pqueue)
    {
        TestHelpers.InMethod();
        SceneObjectGroup group = SceneHelpers.CreateSceneObject(1, TestHelpers.ParseTail(0x99), "obj", 0x100);
        PriorityQueue queue = new(64);

        bool queued = queue.Enqueue(pqueue, new EntityUpdate(group.RootPart, PrimUpdateFlags.FullUpdate));

        Assert.False(queued);
        Assert.Equal(0, queue.Count);
    }

    [Fact]
    public void Enqueue_QueueOutOfRangeForQueuedEntity_ReturnsFalseAndKeepsQueuedUpdate()
    {
        TestHelpers.InMethod();
        SceneObjectGroup group = SceneHelpers.CreateSceneObject(1, TestHelpers.ParseTail(0x99), "obj", 0x100);
        PriorityQueue queue = new(64);
        Assert.True(queue.Enqueue(5, new EntityUpdate(group.RootPart, PrimUpdateFlags.Position)));

        bool queued = queue.Enqueue(-1, new EntityUpdate(group.RootPart, PrimUpdateFlags.FullUpdate));

        Assert.True(queue.TryOrderedDequeue(out EntityUpdate update), "the update queued first can no longer be dequeued");
        Assert.Same(group.RootPart, update.Entity);
        Assert.Equal(5, update.PriorityQueue);
        Assert.False(queued);
    }
}
