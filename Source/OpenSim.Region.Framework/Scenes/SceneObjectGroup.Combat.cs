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
    public bool IsDamageable
    {
        get
        {
            // Not from ScriptEvents, which is not brought up to date when a script in a child prim starts
            foreach (SceneObjectPart part in Parts)
            {
                if ((part.AggregatedScriptEvents & (scriptEvents.on_damage | scriptEvents.final_damage)) != 0)
                    return true;
            }
            return false;
        }
    }

    /// <summary>Damage to the object is passed on to this avatar: it sits here, on a seat that lets damage through.</summary>
    private bool PassesDamageTo(ScenePresence sp)
        => sp.ParentPart is { IsSeatWithoutDamage: false } seat && seat.ParentGroup == this;

    internal List<(ScenePresence, int)> WhoIsAboard() => GetSittingAvatars().ConvertAll(sp => (sp, sp.Life));

    private bool HasVulnerableSitter => GetSittingAvatars().Exists(sp => sp.CanTakeDamage && PassesDamageTo(sp));

    /// <summary>
    /// Damage to the object does something: its scripts handle it, or it reaches who sits there. Only what hurts is
    /// kept from someone who died a moment ago.
    /// </summary>
    internal bool CanTakeDamage(bool hurts) => IsDamageable
        || GetSittingAvatars().Exists(sp => sp.CanTakeDamage && PassesDamageTo(sp) && (!hurts || !sp.IsRecovering));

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
        List<(ScenePresence, int)> aboard = WhoIsAboard();
        foreach (DamageEntry d in batch)
        {
            d.CaptureSource(scene);
            d.Aboard ??= aboard;
            d.TargetLink = hit.LinkNum;
            d.Limit(combat.DamageLimit);
        }
        if (batch.Count == 0)
            return;

        // Also when the object damages itself: SL leaves on_damage out only for an avatar's attachment and seat
        bool damageable = IsDamageable;
        if (damageable && combat.AllowDamageAdjust)
            scene.EventManager.TriggerObjectDamage(this, batch);

        // Recovery again: who dealt it may have died while on_damage ran
        batch.RemoveAll(d => !float.IsFinite(d.Amount) || (d.Amount > 0f && scene.IsFromRecovering(d)));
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

        // Only to those who were aboard at the time of the hit and still are
        foreach (ScenePresence sitter in GetSittingAvatars())
        {
            if (PassesDamageTo(sitter))   // asked for each in turn, as the one before may have taken a while
                sitter.ApplyDamage(batch.FindAll(d => d.Aboard.Exists(a => a.Avatar == sitter)).ConvertAll(d => d.ForSitter(sitter)), true);
        }

        if (damageable)
            scene.EventManager.TriggerObjectDamageApplied(this, batch);
    }

    // Bullets that hit this object and wait for ApplyDamage. Not shared with a copy (Copy).
    private DamageQueue m_bulletDamage = new();

    private void ApplyBulletDamage(SceneObjectPart hit, List<DamageEntry> batch)
    {
        if (hit.ParentGroup == this)   // it may have been unlinked meanwhile
            ApplyDamage(hit, batch);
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
            if (!target.IsDamageable && !(target.UsesPhysics && target.HasVulnerableSitter))
                continue;
            if (!scene.AllowsDamageAt(hit.GetWorldPosition()))
                continue;

            DamageEntry damage = new(part.UUID, part.OwnerID, part.LocalId, Damage, m_rootPart.DamageType) { IsBullet = true, Aboard = target.WhoIsAboard() };
            damage.CaptureSource(scene);   // while the bullet is still there
            target.m_bulletDamage.Add(hit, new[] { damage }, target.ApplyBulletDamage);
            scene.DeleteSceneObject(this, false);
            return true;
        }
        return false;
    }
}
