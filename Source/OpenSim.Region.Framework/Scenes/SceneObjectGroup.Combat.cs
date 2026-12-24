/* Copyright (c) 2026 Legion Builds
 *
 * This Source Code Form is subject to the terms of the Mozilla Public
 * License, v. 2.0. If a copy of the MPL was not distributed with this
 * file, You can obtain one at https://mozilla.org/MPL/2.0/.
 */

using System;
using System.Collections.Generic;
using Microsoft.Extensions.Logging;
using OpenMetaverse;
using OpenSim.Framework;
using OpenSim.Region.PhysicsModules.SharedBase;

namespace OpenSim.Region.Framework.Scenes;

// Combat 2.0 for objects (https://wiki.secondlife.com/wiki/Category:LSL_Combat2). The region never changes an object's
// health: its scripts do, in on_damage or final_damage.
public partial class SceneObjectGroup
{
    // Its own lock as well. Not shared with a copy (Copy).
    private DamageThrottle m_damageThrottle = new();

    /// <summary>
    /// SL's DAMAGEABLE: a script in the object has an on_damage or final_damage handler. Health does not decide it.
    /// </summary>
    public bool IsDamageable => (ScriptEvents & (scriptEvents.on_damage | scriptEvents.final_damage)) != 0;

    /// <summary>
    /// llSetDamage, PRIM_DAMAGE and REZ_DAMAGE: what the object does to what it hits, from -100, which heals, to 100.
    /// </summary>
    public void SetCollisionDamage(float damage, int? damageType = null)
    {
        if (damageType.HasValue)
            m_rootPart.DamageType = damageType.Value;
        if (float.IsFinite(damage))
            Damage = Math.Clamp(damage, -100f, 100f);
    }

    /// <summary>
    /// The one door for damage to an object. As for an avatar: on_damage may adjust it, then it is distributed to the
    /// avatars sitting on the object, then final_damage reports it. Every script in the object gets the events, and
    /// llDetectedLinkNumber is the prim that was hit.
    /// </summary>
    public void ApplyDamage(SceneObjectPart hit, List<DamageEntry> batch)
    {
        Scene scene = m_scene;
        if (scene is null || IsDeleted)
            return;

        batch.RemoveAll(d => d.Amount > 0f && scene.IsFromRecovering(d));
        CombatSettings combat = scene.CombatSettings;
        foreach (DamageEntry d in batch)
        {
            d.CaptureSource(scene);
            d.TargetLink = hit.LinkNum;
            d.Limit(combat.DamageLimit);
        }
        if (batch.Count == 0)
            return;

        // An object that damages itself does not wait for its own scripts, as with an avatar's own attachments
        bool damageable = IsDamageable;
        if (damageable && combat.AllowDamageAdjust && !batch.TrueForAll(d => d.SourceRoot == m_rootPart.UUID))
            scene.EventManager.TriggerObjectDamage(this, batch);

        batch.RemoveAll(d => !float.IsFinite(d.Amount));
        lock (m_damageThrottle)
        {
            foreach (DamageEntry d in batch)
            {
                d.Limit(combat.DamageLimit);   // again: llAdjustDamage may have raised it
                m_damageThrottle.Apply(d, combat.DamageThrottle);
            }
        }
        if (batch.Count == 0)
            return;

        if (damageable)
            scene.CombatLog.Damage(hit.UUID, batch);

        foreach (ScenePresence sitter in GetSittingAvatars())
        {
            if (sitter.ParentPart?.IsSeatWithoutDamage != true)
                sitter.ApplyDamage(batch.ConvertAll(d => d.ForSitter()), true);
        }

        if (damageable)
            scene.EventManager.TriggerObjectDamageApplied(this, batch);
    }

    // Bullets that hit this object and wait for ApplyDamage. Not shared with a copy (Copy).
    private Queue<(SceneObjectPart Hit, DamageEntry Damage)> m_bulletDamage = new();
    private bool m_applyingBullets;   // under m_bulletDamage's lock
    private const int MaxBulletsWaiting = 256;
    private const int MaxBulletsAtOnce = 32;

    /// <summary>
    /// Applies a bullet's damage outside the physics step, which must not wait for the on_damage handlers of the object
    /// and of everyone aboard. One thread at a time for each object; what comes meanwhile goes as one batch.
    /// </summary>
    private void QueueBulletDamage(SceneObjectPart hit, DamageEntry damage)
    {
        lock (m_bulletDamage)
        {
            if (m_bulletDamage.Count >= MaxBulletsWaiting)
                return;
            m_bulletDamage.Enqueue((hit, damage));
            if (m_applyingBullets)
                return;
            m_applyingBullets = true;
        }
        Util.FireAndForget(_ => ApplyBulletDamage(), null, "SceneObjectGroup.ApplyBulletDamage");
    }

    private void ApplyBulletDamage()
    {
        while (true)
        {
            SceneObjectPart hit;
            List<DamageEntry> batch = new();
            lock (m_bulletDamage)
            {
                if (m_bulletDamage.Count == 0)
                {
                    m_applyingBullets = false;
                    return;
                }
                hit = m_bulletDamage.Peek().Hit;
                while (batch.Count < MaxBulletsAtOnce && m_bulletDamage.Count > 0 && m_bulletDamage.Peek().Hit == hit)
                    batch.Add(m_bulletDamage.Dequeue().Damage);
            }
            try
            {
                if (hit.ParentGroup == this)   // it may have been unlinked meanwhile
                    ApplyDamage(hit, batch);
            }
            catch (Exception e)
            {
                m_log.LogError(e, "[SCENE OBJECT GROUP]: could not apply collision damage to {Name}", Name);
            }
        }
    }

    /// <summary>
    /// A damage-bearing object hit something. Avatars take their damage in ScenePresence.PhysicsCollisionUpdate; here
    /// it goes to an object that handles damage, or a physical one that avatars sit on. The bullet dies of it, before
    /// its collision events, as it does on an avatar.
    /// </summary>
    /// <returns>True when it did, and is gone.</returns>
    internal bool DealCollisionDamage(SceneObjectPart part, Dictionary<uint, ContactPoint> contacts)
    {
        Scene scene = m_scene;
        if (Damage == 0f || IsAttachment || IsVolumeDetect || IsPhantom)
            return false;

        foreach (uint id in contacts.Keys)
        {
            SceneObjectPart hit = id == 0 ? null : scene.GetSceneObjectPart(id);
            SceneObjectGroup target = hit?.ParentGroup;
            if (target is null || target == this || target.IsDeleted || target.IsAttachment || target.IsVolumeDetect)
                continue;
            if (!target.IsDamageable && !(target.UsesPhysics && target.GetSittingAvatarsCount() > 0))
                continue;
            if (!scene.AllowsDamageAt(hit.GetWorldPosition()))
                continue;

            DamageEntry damage = new(part.UUID, part.OwnerID, part.LocalId, Damage, m_rootPart.DamageType) { IsBullet = true };
            damage.CaptureSource(scene);   // while the bullet is still there
            target.QueueBulletDamage(hit, damage);
            scene.DeleteSceneObject(this, false);
            return true;
        }
        return false;
    }
}
