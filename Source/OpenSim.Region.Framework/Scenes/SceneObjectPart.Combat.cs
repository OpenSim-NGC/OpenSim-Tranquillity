/* Copyright (c) 2026 Legion Builds
 *
 * This Source Code Form is subject to the terms of the Mozilla Public
 * License, v. 2.0. If a copy of the MPL was not distributed with this
 * file, You can obtain one at https://mozilla.org/MPL/2.0/.
 */

using System.Runtime.CompilerServices;
using System.Xml.Serialization;
using OpenMetaverse.StructuredData;
using OpenSim.Framework;

namespace OpenSim.Region.Framework.Scenes;

// A prim's Combat 2.0 properties. They are saved with the prim, in its dynamic attributes, so they are in the region's
// database, in OARs, in inventory and in crossings, and need no column of their own.
public partial class SceneObjectPart
{
    private const string CombatNamespace = "OpenSim";
    private const string CombatStore = "Combat";
    private const int SitFlagNoDamage = 0x20;   // LSL's SIT_FLAG_NO_DAMAGE

    // A value and the store it is saved in change together, whichever threads set them. A copy shares it, which is harmless.
    private readonly object m_combatLock = new();
    private DAMap m_dynAttrs;
    private float m_damage;
    private int m_damageType;
    private float m_health;
    private int m_sitFlagsStored;

    /// <summary>
    /// Dynamic attributes can be created and deleted as required.
    /// </summary>
    public DAMap DynAttrs
    {
        get => m_dynAttrs;
        set
        {
            lock (m_combatLock)
            {
                m_dynAttrs = value;
                if (value is null || !value.TryGetStore(CombatNamespace, CombatStore, out OSDMap store))
                    store = new OSDMap();
                // A missing key reads as 0
                m_damage = (float)store["damage"].AsReal();
                m_damageType = store["type"].AsInteger();
                m_health = (float)store["health"].AsReal();
                m_sitFlagsStored = store["sit"].AsInteger();
            }
        }
    }

    /// <summary>What the object does to what it hits, for the root prim; 0 for nothing, below 0 to heal.</summary>
    public float Damage
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get => m_damage;
        set
        {
            lock (m_combatLock)
            {
                if (m_damage == value)
                    return;
                m_damage = value;
                SaveCombat();
            }
            // Physics reports a damage-bearing object's collisions even when no script listens for them
            if (ParentGroup is not null && ParentGroup.RootPart == this)
            {
                foreach (SceneObjectPart part in ParentGroup.Parts)
                    part.UpdatePhysicsSubscribedEvents();
            }
        }
    }

    /// <summary>The DAMAGE_TYPE_* of <see cref="Damage"/>.</summary>
    public int DamageType
    {
        get => m_damageType;
        set
        {
            lock (m_combatLock)
            {
                if (m_damageType == value)
                    return;
                m_damageType = value;
                SaveCombat();
            }
        }
    }

    /// <summary>PRIM_HEALTH. Only scripts change it: damage does not.</summary>
    public float Health
    {
        get => m_health;
        set
        {
            lock (m_combatLock)
            {
                if (m_health == value || !float.IsFinite(value))
                    return;
                m_health = value;
                SaveCombat();
            }
        }
    }

    /// <summary>
    /// SIT_FLAG_NO_COLLIDE (0x10) and SIT_FLAG_NO_DAMAGE (0x20), as llSetLinkSitFlags set them. ALLOW_UNSIT and
    /// SCRIPTED_ONLY live in AllowUnsit / ScriptedSitOnly, which ScenePresence honours; SIT_TARGET is IsSitTargetSet.
    /// </summary>
    [XmlIgnore]
    public int SitFlagsStored
    {
        get => m_sitFlagsStored;
        set
        {
            lock (m_combatLock)
            {
                if (m_sitFlagsStored == value)
                    return;
                m_sitFlagsStored = value;
                SaveCombat();
            }
        }
    }

    /// <summary>SIT_FLAG_NO_DAMAGE: what hits the object does not hurt the avatar on this seat.</summary>
    public bool IsSeatWithoutDamage => (m_sitFlagsStored & SitFlagNoDamage) != 0;

    // Under m_combatLock
    private void SaveCombat()
    {
        if (m_damage == 0f && m_damageType == 0 && m_health == 0f && m_sitFlagsStored == 0)
            m_dynAttrs?.RemoveStore(CombatNamespace, CombatStore);
        else
        {
            m_dynAttrs ??= new DAMap();
            m_dynAttrs.SetStore(CombatNamespace, CombatStore, new OSDMap
            {
                ["damage"] = OSD.FromReal(m_damage),
                ["type"] = OSD.FromInteger(m_damageType),
                ["health"] = OSD.FromReal(m_health),
                ["sit"] = OSD.FromInteger(m_sitFlagsStored),
            });
        }
        if (ParentGroup is not null)
            ParentGroup.HasGroupChanged = true;
    }
}
