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
}
