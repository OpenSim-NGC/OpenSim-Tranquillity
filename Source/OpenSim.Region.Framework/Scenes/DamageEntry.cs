/* Copyright (c) 2026 Legion Builds
 *
 * This Source Code Form is subject to the terms of the Mozilla Public
 * License, v. 2.0. If a copy of the MPL was not distributed with this
 * file, You can obtain one at https://mozilla.org/MPL/2.0/.
 */

using System;
using System.Collections.Generic;
using OpenMetaverse;

namespace OpenSim.Region.Framework.Scenes;

/// <summary>
/// One pending damage against a presence, as the SL damage pipeline sees it: who did it,
/// how much they asked for, what it was adjusted to, and what kind it was. A batch of these is what
/// <see cref="ScenePresence.ApplyDamage(System.Collections.Generic.List{DamageEntry}, bool)"/> applies
/// in one go - the physics frame's collisions, or a single scripted call - and what on_damage /
/// final_damage see through llDetectedDamage(n). <see cref="Amount"/> is the mutable one: llAdjustDamage
/// inside on_damage rewrites it; <see cref="OriginalDamage"/> keeps what was asked.
/// </summary>
public sealed class DamageEntry
{
    /// <summary>DAMAGE_TYPE_IMPACT: the region's own damage, from the ground or a bump into a prim.</summary>
    public const int TYPE_IMPACT = -1;
    /// <summary>DAMAGE_TYPE_GENERIC: the default for scripted damage and for llSetDamage.</summary>
    public const int TYPE_GENERIC = 0;

    /// <summary>The object that dealt it; UUID.Zero for the ground.</summary>
    public UUID SourceObject;
    /// <summary>Its owner; UUID.Zero for the ground.</summary>
    public UUID SourceOwner;
    /// <summary>Local id of the source, for TriggerAvatarKill's killer argument; 0 for the ground.</summary>
    public uint SourceLocalId;
    /// <summary>What was asked for. Never changes.</summary>
    public float OriginalDamage;
    /// <summary>What will be (on_damage) or was (final_damage) applied. llAdjustDamage writes it.</summary>
    public float Amount;
    /// <summary>A DAMAGE_TYPE_* value.</summary>
    public int DamageType;

    // What the llDetected* functions report about the source. Read while the source is still in the
    // scene (CaptureSource): a bullet dies on contact, and final_damage runs after that.
    public string SourceName = string.Empty;
    public UUID SourceGroup;
    /// <summary>What rezzed the source object: an avatar or a prim. UUID.Zero when unknown.</summary>
    public UUID SourceRezzer;
    public Vector3 SourcePosition;
    public Quaternion SourceRotation = Quaternion.Identity;
    public Vector3 SourceVelocity;
    public bool SourceScripted;
    public bool SourceDamageable;
    /// <summary>The source object was in the scene when it was captured.</summary>
    public bool SourceCaptured;
    /// <summary>The avatar wearing the source; UUID.Zero when it is not an attachment.</summary>
    public UUID SourceWearer;
    /// <summary>The source object's root prim, to tell whether the target sits on it.</summary>
    public UUID SourceRoot;

    /// <summary>One llAdjustDamage: the amount it set, the prim it ran in and the script's name.</summary>
    public readonly record struct Modification(UUID Prim, string Script, float NewDamage);

    /// <summary>What scripts did to the amount, in order, for the combat log; null when none did.</summary>
    public List<Modification> Modifications { get; private set; }

    private const int MaxModifications = 32;

    /// <summary>llAdjustDamage. The caller makes sure that only one script at a time does this.</summary>
    public void Adjust(float newDamage, UUID prim, string script)
    {
        Amount = newDamage;
        Modifications ??= new List<Modification>();
        // A script that adjusts in a loop does not fill the log: past the limit the last ones are kept
        if (Modifications.Count >= MaxModifications)
            Modifications.RemoveAt(0);
        Modifications.Add(new Modification(prim, script ?? string.Empty, newDamage));
    }

    /// <summary>Records the source's details from the scene, once.</summary>
    public void CaptureSource(Scene scene)
    {
        if (SourceCaptured || SourceObject.IsZero())
            return;
        SceneObjectPart part = scene?.GetSceneObjectPart(SourceObject);
        SceneObjectGroup group = part?.ParentGroup;
        if (group is null)
            return;

        SourceName = part.Name ?? string.Empty;
        SourceGroup = part.GroupID;
        SourceRezzer = group.RezzerID;
        SourcePosition = part.AbsolutePosition;
        SourceRotation = part.GetWorldRotation();
        SourceVelocity = group.RootPart.Velocity;
        SourceScripted = group.ContainsScripts();
        SourceDamageable = group.IsDamageable;
        SourceWearer = group.AttachedAvatar;
        SourceRoot = group.RootPart.UUID;
        SourceCaptured = true;
    }

    /// <summary>
    /// A bullet or a scripted hit, which damage_limit and damage_throttle hold down. False for falls, bumps into
    /// ordinary prims and a script setting health outright.
    /// </summary>
    public bool IsWeapon = true;

    /// <summary>The health to set, for llSetHealth: the amount follows from it when the damage lands. Null for any other damage.</summary>
    public float? TargetHealth;

    /// <summary>How often the avatar that was hit had died by then; damage from before a death does not hurt after it.</summary>
    public int? Life;

    /// <summary>Hits that waited together may be from several physics frames; each frame's count together.</summary>
    internal int Frame;

    /// <summary>
    /// Who damage_throttle counts this against: a bullet is a new object each time, so it counts against what
    /// fired it; anything else is its own source.
    /// </summary>
    public UUID ThrottleKey => IsBullet && !SourceRezzer.IsZero() ? SourceRezzer
        : SourceCaptured ? SourceRoot : SourceObject;

    /// <summary>The source is a damage-bearing object that hit the target (llSetDamage).</summary>
    public bool IsBullet;

    /// <summary>The link number of the prim that was hit, for an object; 0 for an avatar.</summary>
    public int TargetLink;

    /// <summary>The script that called llDamage; it cannot run its own on_damage before that returns.</summary>
    public UUID SourceScript;

    /// <summary>Who sat on the object when it was hit, and in which life; null until then, and for an avatar.</summary>
    internal List<(ScenePresence Avatar, int Life)> Aboard;

    /// <summary>damage_limit; 0 for none.</summary>
    public void Limit(float limit)
    {
        if (limit > 0f && IsWeapon && Amount > limit)
            Amount = limit;
    }

    /// <summary>The same damage, passed on to an avatar that sits on the object it hit.</summary>
    internal DamageEntry ForSitter(ScenePresence sitter)
    {
        DamageEntry copy = (DamageEntry)MemberwiseClone();
        copy.Life = Aboard.Find(a => a.Avatar == sitter).Life;
        copy.TargetLink = 0;
        copy.Aboard = null;
        copy.Modifications = Modifications is null ? null : new List<Modification>(Modifications);
        return copy;
    }

    public DamageEntry(UUID sourceObject, UUID sourceOwner, uint sourceLocalId, float amount, int damageType)
    {
        SourceObject = sourceObject;
        SourceOwner = sourceOwner;
        SourceLocalId = sourceLocalId;
        OriginalDamage = amount;
        Amount = amount;
        DamageType = damageType;
    }

    public override string ToString() => $"{Amount}/{OriginalDamage} type {DamageType} from {SourceObject}";
}
