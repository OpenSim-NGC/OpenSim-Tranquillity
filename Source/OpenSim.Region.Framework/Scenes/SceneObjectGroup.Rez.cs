/* Copyright (c) 2026 KanikaBreed
 *
 * This Source Code Form is subject to the terms of the Mozilla Public
 * License, v. 2.0. If a copy of the MPL was not distributed with this
 * file, You can obtain one at https://mozilla.org/MPL/2.0/.
 */

using System.Collections.Generic;
using OpenMetaverse;
using OpenSim.Framework;
using OpenSim.Region.PhysicsModules.SharedBase;

namespace OpenSim.Region.Framework.Scenes;

// What llRezObjectWithParams gives an object with REZ_FLAGS, some of it also with llSetStatus. Not saved, not copied,
// and not sent to the next region.
public partial class SceneObjectGroup
{
    private bool m_dieOnCollide;
    private bool m_dieWithRezzer;
    private bool m_noCollideOwner;
    private bool m_noCollideFamily;

    /// <summary>
    /// REZ_FLAG_DIE_ON_COLLIDE: the object is deleted after the first thing it hits, the ground included.
    /// </summary>
    public bool DieOnCollide
    {
        get => m_dieOnCollide;
        set
        {
            m_dieOnCollide = value;
            foreach (SceneObjectPart part in Parts)
                part.UpdatePhysicsSubscribedEvents();
        }
    }

    /// <summary>
    /// STATUS_DIE_AT_NO_ENTRY: the object is deleted when it moves into a parcel that does not let it in. As in SL one
    /// that its owner cannot copy stays.
    /// </summary>
    public bool DieAtNoEntry { get; set; }

    /// <summary>STATUS_DIE_ON_NO_REZZER: the object is deleted when what rezzed it leaves the region, or has left.</summary>
    public bool DieWithRezzer
    {
        get => m_dieWithRezzer;
        set
        {
            m_dieWithRezzer = value;
            m_scene?.Dying.WatchRezzer(this, value);
        }
    }

    /// <summary>
    /// REZ_FLAG_NO_COLLIDE_OWNER: no collision events and no damage between the object and its owner. They still
    /// collide.
    /// </summary>
    public bool NoCollideOwner
    {
        get => m_noCollideOwner;
        set
        {
            m_noCollideOwner = value;
            if (value && m_scene is not null)
                m_scene.HasIgnoredCollisions = true;
        }
    }

    /// <summary>REZ_FLAG_NO_COLLIDE_FAMILY: the same between objects with one rezzer.</summary>
    public bool NoCollideFamily
    {
        get => m_noCollideFamily;
        set
        {
            m_noCollideFamily = value;
            if (value && m_scene is not null)
                m_scene.HasIgnoredCollisions = true;
        }
    }

    /// <summary>For an object that got its flags before it was in the region.</summary>
    internal void WatchRezzer()
    {
        if (m_dieWithRezzer)
            m_scene.Dying.WatchRezzer(this, true);
    }

    // For a copy, which is also what goes to another region of this simulator
    private void ForgetRezFlags()
    {
        m_dieOnCollide = m_dieWithRezzer = m_noCollideOwner = m_noCollideFamily = false;
        DieAtNoEntry = false;
    }

    internal bool IgnoresCollisionWith(ScenePresence avatar) => m_noCollideOwner && avatar.UUID == OwnerID;

    /// <summary>One of the two ignores the other.</summary>
    internal bool IgnoresCollisionWith(SceneObjectGroup other)
        => (m_noCollideFamily || other.m_noCollideFamily) && other != this && RezzerID.IsNotZero() && other.Family == Family;

    /// <summary>
    /// The object whose script rezzed this one, known when it was rezzed in this region: the rezzer id is that of a
    /// prim with llRezObject and of its object with llRezObjectWithParams, and the prim may be gone or unlinked later.
    /// </summary>
    internal UUID RezzerObjectID { get; set; }

    private UUID Family => RezzerObjectID.IsZero() ? RezzerID : RezzerObjectID;

    // The contacts without those that do no damage
    internal Dictionary<uint, ContactPoint> WithoutIgnored(Dictionary<uint, ContactPoint> contacts)
    {
        if (contacts.Count == 0 || m_scene is not { HasIgnoredCollisions: true })
            return contacts;

        Dictionary<uint, ContactPoint> kept = new(contacts.Count);
        foreach ((uint id, ContactPoint contact) in contacts)
        {
            if (id != 0)
            {
                if (m_scene.GetSceneObjectPart(id)?.ParentGroup is SceneObjectGroup other)
                {
                    if (IgnoresCollisionWith(other))
                        continue;
                }
                else if (m_noCollideOwner && m_scene.GetScenePresence(id) is ScenePresence avatar && IgnoresCollisionWith(avatar))
                    continue;
            }
            kept[id] = contact;
        }
        return kept;
    }

    private void DieIfNotAllowedIn(Scene scene, Vector3 pos)
    {
        // As an object that comes in: asked otherwise, it is already in the parcel
        if (DieAtNoEntry && (EffectiveOwnerPerms & (uint)OpenSim.Framework.PermissionMask.Copy) != 0 && !scene.Permissions.CanObjectEntry(this, true, pos))
            scene.Dying.Add(this);
    }
}
