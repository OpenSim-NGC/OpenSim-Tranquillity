/* Copyright (c) 2026 Legion Builds
 *
 * This Source Code Form is subject to the terms of the Mozilla Public
 * License, v. 2.0. If a copy of the MPL was not distributed with this
 * file, You can obtain one at https://mozilla.org/MPL/2.0/.
 */

using System;
using System.Collections.Generic;
using OpenMetaverse;
using OpenSim.Framework;

namespace OpenSim.Region.Framework.Scenes;

public partial class Scene
{
    // llDamage's own throttle (https://wiki.secondlife.com/wiki/LlDamage): 10 calls in 30 seconds on one recipient
    private const int DamageCalls = 10;
    private const int DamageCallsMs = 30000;
    private readonly Dictionary<(UUID Source, UUID Target), Queue<long>> m_damageCalls = new();
    private long m_damageCallsSwept;

    /// <summary>
    /// llDamage (https://wiki.secondlife.com/wiki/LlDamage) for every script engine: damage from a prim to an avatar
    /// or an object in the region. The land of both must allow damage. Damage aimed at a seated avatar goes to what
    /// it sits on, unless it comes from that object or from the avatar's own attachment.
    /// </summary>
    /// <param name="script">The script's inventory item.</param>
    /// <returns>False when the call was one too many for this recipient; the script is told.</returns>
    public bool DealDamage(SceneObjectPart source, UUID target, float amount, int damageType, UUID script = default)
    {
        bool allowed = PrepareDamage(source, target, amount, damageType, script, out Action deal);
        deal?.Invoke();
        return allowed;
    }

    /// <summary>
    /// <see cref="DealDamage"/> in two steps, for a script engine that must not wait on the script's thread:
    /// <paramref name="deal"/> waits for the on_damage handlers. It is null when there is nothing to do.
    /// </summary>
    public bool PrepareDamage(SceneObjectPart source, UUID target, float amount, int damageType, UUID script, out Action deal)
    {
        deal = null;
        if (!float.IsFinite(amount) || source?.ParentGroup is null || !AllowsDamageAt(source.GetWorldPosition()))
            return true;

        SceneObjectPart hit;
        Vector3 place;
        bool own = false;
        ScenePresence avatar = GetScenePresence(target);
        if (avatar is not null)
        {
            if (avatar.IsChildAgent)
                return true;
            hit = avatar.ParentPart;
            own = source.ParentGroup.AttachedAvatar == avatar.UUID || hit?.ParentGroup == source.ParentGroup;
            if (own)
                hit = null;
            place = hit?.GetWorldPosition() ?? avatar.AbsolutePosition;   // SL: the land of the prim that receives it
        }
        else
        {
            hit = GetSceneObjectPart(target);
            if (hit?.ParentGroup is null || hit.ParentGroup.IsDeleted || hit.ParentGroup.IsAttachment)
                return true;
            place = hit.GetWorldPosition();
        }

        // A call that can do nothing is not counted either. Zero does something: on_damage gets it, and may change it
        bool hurts = amount > 0f;
        if (hit is null ? !avatar.CanTakeDamage || (hurts && avatar.IsRecovering)
                : !hit.ParentGroup.CanTakeDamage(hurts) || !AllowsDamageAt(place))
            return true;
        if (hurts && IsRecovering(source.OwnerID))
            return true;
        // An object is one recipient, whichever of its prims or passengers the script names
        UUID recipient = hit?.ParentGroup.UUID ?? target;
        if (amount >= 0f && !own && !OwnsLandAt(source.OwnerID, place) && IsOneDamageTooMany(source.ParentGroup.UUID, recipient))
            return false;

        DamageEntry entry = new(source.UUID, source.OwnerID, source.LocalId, amount, damageType) { SourceScript = script };
        entry.CaptureSource(this);   // as it is now: the damage may land a little later
        if (hit is null)
        {
            entry.Life = avatar.Life;
            deal = () => avatar.ApplyDamage(new List<DamageEntry> { entry }, true);
        }
        else
        {
            SceneObjectGroup group = hit.ParentGroup;
            entry.Aboard = group.WhoIsAboard();
            deal = () =>
            {
                if (hit.ParentGroup == group)   // it may have been unlinked meanwhile
                    group.ApplyDamage(hit, new List<DamageEntry> { entry });
            };
        }
        return true;
    }

    // The parcel's owner, or its group for an object deeded to that
    private bool OwnsLandAt(UUID owner, Vector3 pos)
    {
        LandData land = GetLandData(pos);
        return land is not null && owner.IsNotZero() && (owner == land.OwnerID || owner == land.GroupID);
    }

    private bool IsOneDamageTooMany(UUID source, UUID target)
    {
        long now = Environment.TickCount64;
        lock (m_damageCalls)
        {
            if (m_damageCalls.Count > 256 && now - m_damageCallsSwept >= 5000)
            {
                m_damageCallsSwept = now;
                foreach (KeyValuePair<(UUID, UUID), Queue<long>> old in m_damageCalls)
                {
                    while (old.Value.Count > 0 && now - old.Value.Peek() >= DamageCallsMs)
                        old.Value.Dequeue();
                    if (old.Value.Count == 0)
                        m_damageCalls.Remove(old.Key);
                }
            }

            if (!m_damageCalls.TryGetValue((source, target), out Queue<long> calls))
                m_damageCalls[(source, target)] = calls = new Queue<long>(DamageCalls);
            while (calls.Count > 0 && now - calls.Peek() >= DamageCallsMs)
                calls.Dequeue();
            if (calls.Count >= DamageCalls)
                return true;
            calls.Enqueue(now);
            return false;
        }
    }

    /// <summary>The damage is from an avatar that died less than invulnerability_time ago, and so does nothing.</summary>
    internal bool IsFromRecovering(DamageEntry entry) => IsRecovering(entry.SourceOwner);

    private bool IsRecovering(UUID avatar)
        => avatar.IsNotZero() && TryGetScenePresence(avatar, out ScenePresence dealer) && dealer.IsRecovering;
}
