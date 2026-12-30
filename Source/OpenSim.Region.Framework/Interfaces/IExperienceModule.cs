using System;
using System.Collections.Generic;
using OpenMetaverse;
using OpenSim.Region.Framework.Scenes;
using OpenSim.Services.Interfaces;

namespace OpenSim.Region.Framework.Interfaces;

public interface IExperienceModule
{
    ExperiencePermission GetExperiencePermission(UUID avatar_id, UUID experience_id);
    bool SetExperiencePermission(UUID avatar_id, UUID experience_id, ExperiencePermission perm);
    bool SetExperiencePermissions(UUID avatar_id, UUID experience_id, bool allow);
    bool ForgetExperiencePermissions(UUID avatar_id, UUID experience_id);

    UUID[] GetAllowedExperiences(UUID avatar_id);
    UUID[] GetBlockedExperiences(UUID avatar_id);

    UUID[] GetAgentExperiences(UUID agent_id);

    /// <summary>Every permission row for an avatar: experience to allowed (true) or blocked (false).
    /// Distinct from <see cref="GetAgentExperiences"/>, which returns the experiences the avatar owns.</summary>
    Dictionary<UUID, bool> FetchExperiencePermissions(UUID agent_id);

    UUID[] GetAdminExperiences(UUID agent_id);
    UUID[] GetConributorExperiences(UUID agent_id);

    ExperienceInfo GetExperienceInfo(UUID experience_id, bool fetch = false);
    ExperienceInfo[] GetExperienceInfos(UUID[] experience_ids, bool fetch = false);

    ExperienceInfo[] FindExperiencesByName(string query);

    UUID[] GetGroupExperiences(UUID group_id);

    ExperienceInfo UpdateExperienceInfo(ExperienceInfo info);

    bool IsExperienceAdmin(UUID agent_id, UUID experience_id);
    bool IsExperienceContributor(UUID agent_id, UUID experience_id);

    UUID[] GetEstateAllowedExperiences();
    UUID[] GetEstateKeyExperiences();
    UUID[] GetEstateBlockedExperiences();

    /// <summary>
    /// Whether an Experience may run for an avatar at a position in a scene: estate allow or
    /// trusted, or the parcel's allow list (legacy flag-8 entries included), minus estate and
    /// parcel blocks, and the avatar's own consent. Used to keep Land-scope attachments off
    /// parcels where their Experience cannot run.
    /// </summary>
    bool IsExperienceAllowedAt(Scene scene, UUID avatar_id, UUID experience_id, Vector3 position);

    /// <summary>
    /// What Experiences put on the avatar comes off where they can't run. For attachments that arrive after the avatar.
    /// </summary>
    void CheckAttachments(ScenePresence avatar);

    bool IsExperienceEnabled(UUID experience_id);

    string GetKeyValue(UUID experience, string key);
    string CreateKeyValue(UUID experience, string key, string value);
    string UpdateKeyValue(UUID experience, string key, string val, bool check, string original);
    string DeleteKey(UUID experience, string key);
    int GetKeyCount(UUID experience);
    string[] GetKeys(UUID experience, int start, int count);
    int GetSize(UUID experience);
}

public interface IRegionExperienceModule : IExperienceModule
{
    UUID[] GetEstateAllowedExperiences(UUID regionId);
    UUID[] GetEstateKeyExperiences(UUID regionId);
    UUID[] GetEstateBlockedExperiences(UUID regionId);

    /// <summary>All three estate lists for one region, read as one snapshot.</summary>
    (UUID[] Allowed, UUID[] Trusted, UUID[] Blocked) GetEstateExperiences(UUID regionId);

    /// <summary>As without a region, but a group's power is looked up where the avatar is: in this region.</summary>
    bool IsExperienceAdmin(UUID regionId, UUID agent_id, UUID experience_id);
}

/// <summary>Gives a script what an avatar allows an Experience, in one step.</summary>
public interface IExperienceConsentModule : IExperienceModule
{
    /// <summary>
    /// Runs <paramref name="grant"/> unless the avatar has blocked the Experience. A block of the same avatar comes
    /// wholly before this or wholly after it, so it either stops the grant or finds it and ends it. Allowed: the grant
    /// was made. Blocked: the avatar has blocked the Experience, and that stays. None: its answer could not be read or
    /// saved, or without <paramref name="save"/> the avatar does not allow the Experience (any more).
    /// </summary>
    /// <param name="regionId">The region the script is in.</param>
    /// <param name="save">The avatar has just said yes, or need not be asked: save that first. False: only what it has
    /// allowed before counts.</param>
    /// <param name="grant">Gives the script the permissions and tells it. Must not wait for another thread.</param>
    ExperiencePermission GrantUnlessBlocked(UUID regionId, UUID avatar_id, UUID experience_id, bool save, Action grant);

    /// <summary>
    /// Forgets that the avatar allows the Experience and ends every grant it gave through it on this simulator. The
    /// avatar's own block stays. False: it has blocked the Experience, or that could not be read or saved.
    /// </summary>
    bool ForgetUnlessBlocked(UUID regionId, UUID avatar_id, UUID experience_id);

    /// <summary>
    /// What is stored now, whatever this simulator knows: a block that was set on another one ends the grants here. Null
    /// when it could not be read.
    /// </summary>
    ExperiencePermission? ReadPermission(UUID regionId, UUID avatar_id, UUID experience_id);
}
