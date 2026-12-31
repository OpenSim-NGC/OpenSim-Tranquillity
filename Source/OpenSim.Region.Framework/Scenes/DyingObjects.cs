/* Copyright (c) 2026 KanikaBreed
 *
 * This Source Code Form is subject to the terms of the Mozilla Public
 * License, v. 2.0. If a copy of the MPL was not distributed with this
 * file, You can obtain one at https://mozilla.org/MPL/2.0/.
 */

using System;
using System.Collections.Concurrent;
using OpenMetaverse;

namespace OpenSim.Region.Framework.Scenes;

/// <summary>The objects of a region that are about to be deleted, and those that go with what rezzed them.</summary>
internal sealed class DyingObjects
{
    // What an object hit is told of it by its own report, up to 50 ms later (SceneObjectPart.UpdatePhysicsSubscribedEvents),
    // and its scripts have to find the object then.
    private const int DelayMs = 100;

    private readonly Scene m_scene;
    private readonly ConcurrentQueue<(SceneObjectGroup Group, long DueMs)> m_dying = new();
    private readonly ConcurrentDictionary<SceneObjectGroup, bool> m_withRezzer = new();

    public DyingObjects(Scene scene)
    {
        m_scene = scene;
        scene.EventManager.OnObjectBeingRemovedFromScene += ObjectLeft;
        scene.EventManager.OnMakeChildAgent += avatar => RezzerLeft(avatar.UUID);
        scene.EventManager.OnRemovePresence += RezzerLeft;
    }

    /// <summary>Deletes the object shortly after this, outside the physics step that this may be called from.</summary>
    public void Add(SceneObjectGroup group) => m_dying.Enqueue((group, Environment.TickCount64 + DelayMs));

    /// <summary>Called once a frame.</summary>
    public void DeleteDue()
    {
        while (m_dying.TryPeek(out var next) && next.DueMs <= Environment.TickCount64)
        {
            m_dying.TryDequeue(out next);
            // It may have left the region, or be worn, by now
            if (next.Group.IsDeleted || next.Group.IsAttachment || next.Group.Scene != m_scene)
                continue;
            if (next.Group.inTransit)
                Add(next.Group);    // it stays when the crossing fails
            else
                m_scene.DeleteSceneObject(next.Group, false);
        }
    }

    /// <summary>The object is no longer in the region, or part of another object.</summary>
    public void Forget(SceneObjectGroup group) => m_withRezzer.TryRemove(group, out _);

    public void WatchRezzer(SceneObjectGroup group, bool watch)
    {
        if (!watch)
        {
            Forget(group);
            return;
        }
        m_withRezzer[group] = true;
        // After it is watched, so that a rezzer that leaves now is not missed. An object without a known rezzer stays.
        if (group.RezzerID.IsNotZero() && m_scene.GetSceneObjectPart(group.RezzerID) is null && m_scene.GetScenePresence(group.RezzerID) is not { IsChildAgent: false })
            Add(group);
    }

    private void ObjectLeft(SceneObjectGroup left)
    {
        if (m_withRezzer.IsEmpty)
            return;
        foreach (SceneObjectGroup group in m_withRezzer.Keys)
        {
            if (group != left && left.ContainsPart(group.RezzerID))
                Add(group);
        }
    }

    private void RezzerLeft(UUID agent)
    {
        foreach (SceneObjectGroup group in m_withRezzer.Keys)
        {
            if (group.RezzerID == agent)
                Add(group);
        }
    }
}
