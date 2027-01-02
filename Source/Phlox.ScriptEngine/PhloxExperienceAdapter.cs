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
using OpenSim.Region.Framework.Interfaces;
using OpenSim.Region.Framework.Scenes;
using OpenSim.Services.Interfaces;

namespace Phlox.ScriptEngine
{
    /// <summary>
    /// Stable seam between Phlox's experience LSL surface and Tranquillity's NGC
    /// experience subsystem.
    ///
    /// Phlox's LSLSystemAPI calls the experience surface it has always
    /// used (ReadKeyValue/CreateKeyValue→bool/IsAgentGranted/GetExperience/...). This
    /// adapter exposes exactly that surface and maps each call onto Tranquillity's NGC
    /// <see cref="IExperienceService"/> / <see cref="IExperienceModule"/>.
    ///
    /// The NGC service is AUTHORITATIVE for storage and is never modified. All
    /// translation lives here — this is the single place where the team will later
    /// evolve experience behaviour toward SL semantics (search TODO(sl-semantics)).
    /// Do NOT introduce a second experience store.
    /// </summary>
    public class PhloxExperienceAdapter
    {
        private static readonly ILogger m_log = LoggerProvider.CreateLogger(typeof(PhloxExperienceAdapter));

        private readonly Scene m_scene;
        private readonly SceneObjectPart m_host;
        private readonly IExperienceService m_service;
        private readonly IExperienceModule m_module;

        public PhloxExperienceAdapter(Scene world, SceneObjectPart host)
        {
            m_scene = world;
            m_host = host;
            m_service = world?.RequestModuleInterface<IExperienceService>();
            m_module = world?.RequestModuleInterface<IExperienceModule>();
        }

        /// <summary>True when at least one NGC experience backend is present.</summary>
        public bool IsAvailable => m_service != null || m_module != null;

        /// <summary>
        /// Minimal experience record carrying only the fields Phlox reads
        /// (Name/OwnerId/Description/GroupId/Maturity). Mapped from NGC ExperienceInfo
        /// (snake_case) so LSLSystemAPI call sites stay unchanged.
        /// </summary>
        public class PhloxExperienceInfo
        {
            public string Name;
            public UUID OwnerId;
            public string Description;
            public UUID GroupId;
            public int Maturity;
            // Viewer property bitmask (PROPERTY_DISABLED/PROPERTY_PRIVATE/…). Mapped from NGC
            // ExperienceInfo.properties so the Phlox surface (llGetExperienceDetails state) can
            // report enabled/disabled.
            public int Properties;
        }

        // ────────────────────────── Key-Value store ──────────────────────────
        // NGC GetKeyValue returns the value or null (the same contract as Phlox's ReadKeyValue).
        // NGC mutators return status strings ("success"/"exists"/"missing"/"mismatch"/"full"/...);
        // Phlox expects bool, so we translate "success" => true.

        public string ReadKeyValue(UUID experienceId, string key)
            => m_service?.GetKeyValue(experienceId, key);

        public bool CreateKeyValue(UUID experienceId, string key, string value)
            => m_service != null && m_service.CreateKeyValue(experienceId, key, value) == "success";

        public bool UpdateKeyValue(UUID experienceId, string key, string value, string check)
        {
            if (m_service == null)
                return false;
            // A non-empty 'check' means compare-and-set against that original value.
            bool doCheck = !string.IsNullOrEmpty(check);
            return m_service.UpdateKeyValue(experienceId, key, value, doCheck, check ?? string.Empty) == "success";
        }

        public bool DeleteKeyValue(UUID experienceId, string key)
            => m_service != null && m_service.DeleteKey(experienceId, key) == "success";

        // The SL-form calls answer with an XP_ERROR_* per NGC status, so they need the status itself, not the
        // bool above. Same service calls; null means there is no key-value store.

        /// <summary>True when the NGC key-value store (IExperienceService) is present.</summary>
        public bool HasKeyValueStore => m_service != null;

        /// <summary>
        /// The script this call is for was told that it failed, as an earlier step took too long, and runs on. No change
        /// may follow: it could overwrite or delete what the script has written since.
        /// </summary>
        private static bool OutOfTime => InWorldz.Phlox.Glue.SyscallContext.Current?.IsAbandoned == true;

        /// <summary>NGC CreateKeyValue: "success" / "exists" / "full" / "error".</summary>
        public string CreateKeyValueStatus(UUID experienceId, string key, string value)
            => OutOfTime ? "timeout" : m_service?.CreateKeyValue(experienceId, key, value);

        /// <summary>NGC UpdateKeyValue: "success" / "mismatch" / "missing" / "full" / "error". It never creates a key.</summary>
        public string UpdateKeyValueStatus(UUID experienceId, string key, string value, bool check, string original)
            => OutOfTime ? "timeout" : m_service?.UpdateKeyValue(experienceId, key, value, check, original ?? string.Empty);

        /// <summary>NGC DeleteKey: "success" / "missing"; anything else is a failure.</summary>
        public string DeleteKeyValueStatus(UUID experienceId, string key)
            => OutOfTime ? "timeout" : m_service?.DeleteKey(experienceId, key);

        public int KeyCountKeyValue(UUID experienceId)
            => m_service?.GetKeyCount(experienceId) ?? 0;

        public List<string> KeysKeyValue(UUID experienceId, int start, int count)
        {
            string[] keys = m_service?.GetKeys(experienceId, start, count);
            return keys == null ? null : new List<string>(keys);
        }

        public long DataSizeKeyValue(UUID experienceId)
            => m_service?.GetSize(experienceId) ?? 0L;

        // ────────────────────────── Permissions ──────────────────────────

        public bool IsAgentGranted(UUID experienceId, UUID agentId)
        {
            if (m_module != null)
            {
                ExperiencePermission permission = m_module.GetExperiencePermission(agentId, experienceId);
                if (permission == ExperiencePermission.Allowed) return true;
                if (permission == ExperiencePermission.Blocked) return false;
                // Not in the module's cache: the service may still have the permission
            }
            return TryReadPermission(experienceId, agentId, out bool? allowed) && allowed == true;
        }

        /// <summary>What the service has stored: allowed, blocked, or null for neither. False when it cannot be read.</summary>
        private bool TryReadPermission(UUID experienceId, UUID agentId, out bool? allowed)
        {
            allowed = null;
            if (m_service == null)
                return true;
            if (m_module is IExperienceConsentModule consent)
            {
                ExperiencePermission? permission = consent.ReadPermission(m_scene.RegionInfo.RegionID, agentId, experienceId);
                if (permission is ExperiencePermission.Allowed or ExperiencePermission.Blocked)
                    allowed = permission == ExperiencePermission.Allowed;
                return permission != null;
            }
            try
            {
                if (m_service.FetchExperiencePermissions(agentId).TryGetValue(experienceId, out bool stored))
                    allowed = stored;
                return true;
            }
            catch (Exception e)
            {
                m_log.LogWarning("[PhloxExperience]: Could not read the experience permissions of {Agent}: {Error}", agentId, e.Message);
                return false;
            }
        }

        /// <summary>The avatar has blocked the Experience, or it cannot be told whether it has.</summary>
        public bool IsAgentBlocked(UUID experienceId, UUID agentId)
            => ReadBlock(experienceId, agentId) != false;

        /// <summary>
        /// True: the avatar has blocked the Experience. False: it has not. Null: it could not be read, so a block may be
        /// there.
        /// </summary>
        public bool? ReadBlock(UUID experienceId, UUID agentId)
        {
            // The module's cache (loaded on login, updated on every change here) is asked first. What it does not have
            // comes from the service, which stores a block as allow = false and nothing for an avatar that never answered.
            if (m_module != null)
            {
                ExperiencePermission p = m_module.GetExperiencePermission(agentId, experienceId);
                if (p == ExperiencePermission.Blocked) return true;
                if (p == ExperiencePermission.Allowed) return false;
            }
            return TryReadPermission(experienceId, agentId, out bool? allowed) ? allowed == false : null;
        }

        /// <summary>
        /// What the avatar answered, or null when it could not be read. A block known here is read again: it can be from an
        /// earlier visit, and the avatar has allowed the Experience on another simulator since. (Before a grant the module
        /// itself makes sure of an old yes.)
        /// </summary>
        public ExperiencePermission? ReadAnswer(UUID experienceId, UUID agentId)
        {
            ExperiencePermission known = m_module?.GetExperiencePermission(agentId, experienceId) ?? ExperiencePermission.None;
            if (known == ExperiencePermission.Allowed || m_service == null)
                return known;
            if (!TryReadPermission(experienceId, agentId, out bool? allowed))
                return null;
            return allowed switch
            {
                true => ExperiencePermission.Allowed,
                false => ExperiencePermission.Blocked,
                null => ExperiencePermission.None,
            };
        }

        /// <summary>
        /// <see cref="ReadBlock"/> from the service, not from the module's cache: that is as old as the avatar's last visit to this
        /// simulator, and the avatar may have blocked the Experience on another one since.
        /// </summary>
        public bool? ReadStoredBlock(UUID experienceId, UUID agentId)
            => m_service == null ? ReadBlock(experienceId, agentId)
                : TryReadPermission(experienceId, agentId, out bool? allowed) ? allowed == false : null;

        /// <summary>
        /// Runs <paramref name="grant"/> unless the avatar has blocked the Experience, and with <paramref name="save"/>
        /// saves first that the avatar allows it. Allowed: the grant was made. Blocked: the block stays. None: the
        /// avatar's answer could not be read or saved, or there is none and <paramref name="save"/> is false.
        /// </summary>
        public ExperiencePermission GrantUnlessBlocked(UUID experienceId, UUID agentId, bool save, Action grant)
        {
            // Only the module can keep a block of the same moment out of it.
            if (m_module is IExperienceConsentModule consent)
                return consent.GrantUnlessBlocked(m_scene.RegionInfo.RegionID, agentId, experienceId, save, grant);

            bool? blocked = ReadBlock(experienceId, agentId);
            if (blocked == null) return ExperiencePermission.None;
            if (blocked == true) return ExperiencePermission.Blocked;
            if (!save && !IsAgentGranted(experienceId, agentId)) return ExperiencePermission.None;
            if (save && !(m_module != null
                    ? m_module.SetExperiencePermissions(agentId, experienceId, true)
                    : m_service != null && m_service.UpdateExperiencePermissions(agentId, experienceId, ExperiencePermission.Allowed)))
                return ExperiencePermission.None;
            grant();
            return ExperiencePermission.Allowed;
        }

        // ────────────────────────── Region allow list ──────────────────────────

        public List<UUID> GetAllowedExperiences(UUID regionId)
        {
            // TODO(sl-semantics): the port source's allow-list is per-REGION. NGC exposes estate-scoped
            // (GetEstateAllowedExperiences) and avatar-scoped lists, not a direct per-region list.
            // Estate scope is the closest analogue for gating an experience inside the region.
            UUID[] allowed = m_module is IRegionExperienceModule regional
                ? regional.GetEstateAllowedExperiences(regionId)
                : m_module?.GetEstateAllowedExperiences();
            return allowed != null ? new List<UUID>(allowed) : new List<UUID>();
        }

        /// <summary>
        /// Region-TRUSTED experiences. Tranquillity's trusted list = the estate "key" experiences
        /// (EstateKeyExperience) — NOT a dedicated table (the port source uses experience_trusted; its
        /// storage is not ported). A trusted experience grants consent silently (no dialog). This is
        /// the consent SEAM; full trusted ENFORCEMENT (admission/consent-bypass) is in LSLSystemAPI.
        /// </summary>
        public List<UUID> GetTrustedExperiences(UUID regionId)
        {
            UUID[] trusted = m_module is IRegionExperienceModule regional
                ? regional.GetEstateKeyExperiences(regionId)
                : m_module?.GetEstateKeyExperiences();
            return trusted != null ? new List<UUID>(trusted) : new List<UUID>();
        }

        /// <summary>
        /// Region-BLOCKED experiences — estate `BlockedExperiences` (the third list next to
        /// allowed + key/trusted). The block-wins tier of the admission ladder: a region-blocked
        /// experience is denied regardless of allow/trusted/prior-grant.
        /// </summary>
        public List<UUID> GetBlockedExperiences(UUID regionId)
        {
            UUID[] blocked = m_module is IRegionExperienceModule regional
                ? regional.GetEstateBlockedExperiences(regionId)
                : m_module?.GetEstateBlockedExperiences();
            return blocked != null ? new List<UUID>(blocked) : new List<UUID>();
        }

        // ────────────────────────── Parcel allow / block lists ──────────────────────────

        private LandData LandAt(Vector3 pos)
            => m_scene?.LandChannel?.GetLandObject(pos)?.LandData;

        /// <summary>Experiences the parcel at <paramref name="pos"/> allows, on top of the estate lists.</summary>
        public List<UUID> GetParcelAllowedExperiences(Vector3 pos)
            => LandAt(pos)?.ExperiencesWith(LandData.ExperienceAllowedFlag) ?? new List<UUID>();

        /// <summary>Experiences the parcel at <paramref name="pos"/> blocks; a parcel block wins over estate allow.</summary>
        public List<UUID> GetParcelBlockedExperiences(Vector3 pos)
            => LandAt(pos)?.ExperiencesWith(LandData.ExperienceBlockedFlag) ?? new List<UUID>();

        /// <summary>Block-wins at a position: estate-blocked or parcel-blocked.</summary>
        public bool IsBlockedAt(Vector3 pos, UUID experienceId)
        {
            UUID regionId = m_scene?.RegionInfo?.RegionID ?? UUID.Zero;
            return GetBlockedExperiences(regionId).Contains(experienceId)
                || GetParcelBlockedExperiences(pos).Contains(experienceId);
        }

        /// <summary>Admitted at a position: estate allow, estate trusted, or parcel allow.</summary>
        public bool IsAdmittedAt(Vector3 pos, UUID experienceId)
        {
            UUID regionId = m_scene?.RegionInfo?.RegionID ?? UUID.Zero;
            return GetAllowedExperiences(regionId).Contains(experienceId)
                || GetTrustedExperiences(regionId).Contains(experienceId)
                || GetParcelAllowedExperiences(pos).Contains(experienceId);
        }

        // ────────────────────────── Experience metadata ──────────────────────────

        /// <summary>
        /// The Experience as the service has it. <paramref name="fresh"/> false takes the core module's cached copy when
        /// it has one (ExperienceModule keeps each lookup for 60 s); a miss still asks the service, and fills the cache.
        /// </summary>
        public PhloxExperienceInfo GetExperience(UUID experienceId, bool fresh = true)
        {
            ExperienceInfo info = m_module?.GetExperienceInfo(experienceId, fresh);
            if (info == null && m_service != null)
            {
                ExperienceInfo[] infos = m_service.GetExperienceInfos(new[] { experienceId });
                if (infos != null && infos.Length > 0)
                    info = infos[0];
            }
            if (info == null)
                return null;

            return new PhloxExperienceInfo
            {
                Name = info.name,
                OwnerId = info.owner_id,
                Description = info.description,
                GroupId = info.group_id,
                Maturity = info.maturity,
                Properties = info.properties,
            };
        }

        // ────────────────────────── Script ↔ experience association ──────────────────────────

        public UUID GetScriptExperience(UUID scriptItemId)
        {
            // SL-canonical source: the script's task-inventory item carries its ExperienceID,
            // set when the script is compiled under an experience. This replaces the port source's
            // in-memory ExperienceModule.m_ScriptExperiences map with the persisted item field.
            TaskInventoryItem item = m_host?.Inventory?.GetInventoryItem(scriptItemId);
            return item?.ExperienceID ?? UUID.Zero;
        }

        public void InvalidatePermission(UUID experienceId, UUID agentId)
        {
            // TODO(sl-semantics): the port source's ExperienceModule kept a permission cache that this
            // call flushed. The NGC path reads permissions live, so there is nothing to invalidate.
            // Intentionally a no-op — must NOT call ForgetExperiencePermissions (that would REVOKE
            // the grant rather than just drop a cache entry).
        }

        // ────────────────────────── Admin functions (llClearExperience, llSetExperienceKey) ──────────────────────────

        /// <summary>
        /// Whether <paramref name="agentId"/> administers <paramref name="experienceId"/>; false without a module. A group's
        /// power is read from the agent's presence, so in this region.
        /// </summary>
        public bool IsExperienceAdmin(UUID agentId, UUID experienceId)
            => m_module is IRegionExperienceModule regional
                ? regional.IsExperienceAdmin(m_scene.RegionInfo.RegionID, agentId, experienceId)
                : m_module?.IsExperienceAdmin(agentId, experienceId) ?? false;

        /// <summary>Whether <paramref name="experienceId"/> may run; false without a module.</summary>
        public bool IsExperienceEnabled(UUID experienceId)
            => m_module?.IsExperienceEnabled(experienceId) ?? false;

        /// <summary>
        /// The yes of <paramref name="avatarId"/> to <paramref name="experienceId"/> is forgotten, and the grants it gave
        /// through it end. Its block is its own, and stays.
        /// </summary>
        public void ClearExperiencePermission(UUID avatarId, UUID experienceId)
        {
            if (m_module is IExperienceConsentModule consent)
                consent.ForgetUnlessBlocked(m_scene.RegionInfo.RegionID, avatarId, experienceId);
            else if (FetchExperiencePermissions(avatarId).TryGetValue(experienceId, out bool allowed) && allowed)
                m_module.ForgetExperiencePermissions(avatarId, experienceId);
        }

        /// <summary>Every permission row for <paramref name="agentId"/>: experience to allowed or blocked. Empty without a
        /// module, or when they can't be read. (GetAgentExperiences returns the experiences the avatar owns instead.)</summary>
        public Dictionary<UUID, bool> FetchExperiencePermissions(UUID agentId)
        {
            try
            {
                return m_module?.FetchExperiencePermissions(agentId) ?? new Dictionary<UUID, bool>();
            }
            catch (Exception e)
            {
                m_log.LogWarning("[PhloxExperience]: Could not read the experience permissions of {Agent}: {Error}", agentId, e.Message);
                return new Dictionary<UUID, bool>();
            }
        }
    }
}
