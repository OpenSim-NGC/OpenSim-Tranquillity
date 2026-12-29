/* Copyright (c) 2026 KanikaBreed
 *
 * This Source Code Form is subject to the terms of the Mozilla Public
 * License, v. 2.0. If a copy of the MPL was not distributed with this
 * file, You can obtain one at https://mozilla.org/MPL/2.0/.
 */

using OpenMetaverse;
using OpenMetaverse.StructuredData;
using OpenSim.Framework;
using OpenSim.Region.Framework.Interfaces;
using OpenSim.Services.Interfaces;

namespace OpenSim.Region.Framework.Scenes.Scripting;

/// <summary>
/// llSetAgentEnvironment and llReplaceAgentEnvironment for every script engine
/// (https://wiki.secondlife.com/wiki/LlSetAgentEnvironment): what one avatar sees, as part of an experience. Their viewer
/// keeps it until they leave the region or it is taken back.
/// </summary>
public static class ScriptAgentEnvironment
{
    // The ENV_* answers
    private const int Ok = 1;
    private const int NotExperience = -1;
    private const int NoExperiencePermission = -2;
    private const int NoEnvironment = -3;
    private const int InvalidAgent = -4;
    private const int InvalidRule = -5;
    private const int ValidationFail = -6;
    private const int NoExperienceLand = -7;

    // What the viewer's list of experience events calls "change your environment settings"
    private const int ChangeEnvironment = 17;

    // An entry of a parcel's access list that allows an experience
    private const uint AllowsExperience = 8;

    private const int SkyAmbient = 0;
    private const int SkyClouds = 2;
    private const int SkyDome = 4;
    private const int SkyGamma = 5;
    private const int SkyGlow = 6;
    private const int SkyMoon = 9;
    private const int SkyPlanet = 10;
    private const int SkyRefraction = 11;
    private const int SkyStarBrightness = 13;
    private const int SkySun = 14;
    private const int SkyCloudTexture = 19;
    private const int SkyMoonTexture = 20;
    private const int SkySunTexture = 21;
    private const int SkyBlue = 22;
    private const int SkyHaze = 23;
    private const int SkyReflectionProbeAmbiance = 24;
    private const int WaterBlurMultiplier = 100;
    private const int WaterFog = 101;
    private const int WaterFresnel = 102;
    private const int WaterNormalScale = 104;
    private const int WaterRefraction = 105;
    private const int WaterWaveDirection = 106;
    private const int WaterNormalTexture = 107;

    /// <summary>
    /// llSetAgentEnvironment. An empty list takes back what the experience changed. A list with a fault in it changes
    /// nothing; a number outside its range is moved to the nearest one inside.
    /// </summary>
    /// <param name="scriptExperience">Gives the script's experience, or zero without one or when the script no longer waits
    /// for this call.</param>
    /// <param name="rules">int, float, string, Vector3 and Quaternion.</param>
    /// <param name="error">Gets what to say on the debug channel.</param>
    public static int Set(SceneObjectPart host, Func<UUID> scriptExperience, string agentId, float transition,
        IReadOnlyList<object> rules, Action<string> error)
    {
        UUID experience = scriptExperience();
        int check = FindAgent(host, experience, agentId, out ScenePresence agent);
        if (check != Ok)
            return check;
        if (rules.Count == 0)
            return Send(host, experience, scriptExperience, agent, transition, new ClearEnvironmentUpdate());

        PartialEnvironmentUpdate update = new();
        try
        {
            RuleReader reader = new(host, rules);
            while (reader.More)
                ReadRule(reader, update);
        }
        catch (RuleException e)
        {
            error(e.Message);
            return e.Code;
        }

        return Send(host, experience, scriptExperience, agent, transition, update);
    }

    /// <summary>llReplaceAgentEnvironment. No environment, or NULL_KEY, takes back what the experience changed.</summary>
    public static int Replace(SceneObjectPart host, Func<UUID> scriptExperience, string agentId, float transition, string environment)
    {
        UUID experience = scriptExperience();
        int check = FindAgent(host, experience, agentId, out ScenePresence agent);
        if (check != Ok)
            return check;
        if (string.IsNullOrEmpty(environment) || UUID.TryParse(environment, out UUID key) && key.IsZero())
            return Send(host, experience, scriptExperience, agent, transition, new ClearEnvironmentUpdate());

        UUID id = ScriptUtils.GetAssetIdFromKeyOrItemName(host, environment);
        AssetBase asset = id.IsZero() ? null : host.ParentGroup.Scene.AssetService.Get(id.ToString());
        if (asset is null || asset.Type != (sbyte)AssetType.Settings)
            return NoEnvironment;
        return Send(host, experience, scriptExperience, agent, transition, new FullEnvironmentUpdate { AssetID = asset.FullID });
    }

    /// <summary>For an avatar who no longer takes part in the experience: their viewer takes back what it changed.</summary>
    public static void Forget(ScenePresence agent, UUID experience)
    {
        lock (agent.ExperienceHaze)
            agent.ExperienceHaze.Remove(experience);
    }

    private static int FindAgent(SceneObjectPart host, UUID experience, string agentId, out ScenePresence agent)
    {
        agent = null;
        if (experience.IsZero())
            return NotExperience;
        if (!UUID.TryParse(agentId, out UUID id) || id.IsZero())
            return InvalidAgent;
        agent = host.ParentGroup.Scene.GetScenePresence(id);
        if (agent is null)
            return InvalidAgent;
        return IsEnabled(host, experience) ? Check(host, experience, agent) : NoExperienceLand;
    }

    // This may have to ask the experience service, so it is not part of Check
    private static bool IsEnabled(SceneObjectPart host, UUID experience) =>
        host.ParentGroup.Scene.ExperienceModule?.IsExperienceEnabled(experience) == true;

    private static int Check(SceneObjectPart host, UUID experience, ScenePresence agent)
    {
        Scene scene = host.ParentGroup.Scene;
        if (agent.IsChildAgent || scene.GetScenePresence(agent.UUID) != agent)
            return InvalidAgent;
        if (!IsAllowedAt(scene, host.GetWorldPosition(), experience) || !IsAllowedAt(scene, agent.AbsolutePosition, experience))
            return NoExperienceLand;
        return scene.ExperienceModule?.GetExperiencePermission(agent.UUID, experience) == ExperiencePermission.Allowed ? Ok : NoExperiencePermission;
    }

    // By the estate, or by the parcel there
    private static bool IsAllowedAt(Scene scene, Vector3 pos, UUID experience)
    {
        EstateSettings estate = scene.RegionInfo.EstateSettings;
        if (estate.BlockedExperiences.Contains(experience))
            return false;
        if (estate.KeyExperiences.Contains(experience) || estate.AllowedExperiences.Contains(experience))
            return true;
        List<LandAccessEntry> list = scene.LandChannel?.GetLandObject(pos.X, pos.Y)?.LandData?.ParcelAccessList;
        return list is not null && list.Exists(entry => entry.AgentID == experience && (uint)entry.Flags == AllowsExperience
            && (entry.Expires == 0 || entry.Expires > Util.UnixTimeSinceEpoch()));
    }

    private static int Send(SceneObjectPart host, UUID experience, Func<UUID> scriptExperience, ScenePresence agent, float transition,
        EnvironmentUpdate update)
    {
        Scene scene = host.ParentGroup.Scene;
        IEventQueue queue = scene.RequestModuleInterface<IEventQueue>();
        if (queue is null)
            return NoEnvironment;

        Vector3 pos = host.GetWorldPosition();
        update.ObjectName = host.ParentGroup.Name;
        update.OwnerID = host.OwnerID;
        update.ParcelName = scene.LandChannel?.GetLandObject(pos.X, pos.Y)?.LandData?.Name ?? string.Empty;
        update.Permission = ChangeEnvironment;
        update.TransitionTime = float.IsFinite(transition) && transition > 0 ? transition : 0;

        // All of this can have changed while the list was read or the asset fetched
        if (!IsEnabled(host, experience))
            return NoExperienceLand;

        // What is remembered must be what the viewer got last, so nobody else sends in between
        lock (agent.ExperienceHaze)
        {
            int check = scriptExperience() == experience ? Check(host, experience, agent) : NotExperience;
            if (check != Ok)
                return check;
            if (update is ClearEnvironmentUpdate)
                agent.ExperienceHaze.Remove(experience);
            else if (update is PartialEnvironmentUpdate partial && partial.sky.TryGetValue("legacy_haze", out OSD haze))
                CompleteHaze(scene, experience, agent, (OSDMap)haze);
            queue.SendEnvironmentUpdate(experience, agent.UUID, update);
        }
        return Ok;
    }

    // The names are those of the settings a viewer stores, and so are the ranges where the wiki gives none
    private static void ReadRule(RuleReader reader, PartialEnvironmentUpdate update)
    {
        OSDMap sky = update.sky, water = update.water;
        switch (reader.Rule())
        {
            case SkyAmbient:
                Haze(sky)["ambient"] = reader.Vector(0, 3);
                break;
            case SkyBlue:
                Haze(sky)["blue_density"] = reader.Vector(0, 3);
                Haze(sky)["blue_horizon"] = reader.Vector(0, 3);
                break;
            case SkyHaze:
                Haze(sky)["haze_density"] = reader.Float(0, 5);
                Haze(sky)["haze_horizon"] = reader.Float(0, 5);
                Haze(sky)["density_multiplier"] = reader.Float(0.0001f, 2);
                Haze(sky)["distance_multiplier"] = reader.Float(0.0001f, 1000);
                break;
            case SkyClouds:
                sky["cloud_color"] = reader.Vector(0, 1);
                sky["cloud_shadow"] = reader.Float(0, 1);
                sky["cloud_scale"] = reader.Float(0.001f, 3);
                sky["cloud_variance"] = reader.Float(0, 1);
                sky["cloud_scroll_rate"] = reader.Vector2(50);
                sky["cloud_pos_density1"] = reader.Vector(Vector3.Zero, new Vector3(1, 1, 3));
                sky["cloud_pos_density2"] = reader.Vector(0, 1);
                break;
            case SkyCloudTexture:
                sky["cloud_id"] = reader.Texture();
                break;
            case SkyDome:
                sky["dome_offset"] = reader.Float(0, 1);
                sky["dome_radius"] = reader.Float(1000, 2000);
                sky["max_y"] = reader.Float(0, 10000);
                break;
            case SkyGamma:
                sky["gamma"] = reader.Float(0, 20);
                break;
            case SkyGlow:
                float size = reader.Float(0.2f, 40);
                sky["glow"] = new Vector3(size, 0, reader.Float(-10, 10));
                break;
            case SkyMoon:
                sky["moon_rotation"] = reader.Rotation();
                sky["moon_scale"] = reader.Float(0.25f, 20);
                sky["moon_brightness"] = reader.Float(0, 1);
                break;
            case SkyMoonTexture:
                sky["moon_id"] = reader.Texture();
                break;
            case SkyPlanet:
                sky["planet_radius"] = reader.Float(1000, 32768);
                sky["sky_bottom_radius"] = reader.Float(1000, 32768);
                sky["sky_top_radius"] = reader.Float(1000, 32768);
                break;
            case SkyReflectionProbeAmbiance:
                sky["reflection_probe_ambiance"] = reader.Float(0, 10);
                break;
            case SkyRefraction:
                sky["moisture_level"] = reader.Float(0, 1);
                sky["droplet_radius"] = reader.Float(5, 1000);
                sky["ice_level"] = reader.Float(0, 1);
                break;
            case SkyStarBrightness:
                sky["star_brightness"] = reader.Float(0, 500);
                break;
            case SkySun:
                sky["sun_rotation"] = reader.Rotation();
                sky["sun_scale"] = reader.Float(0.25f, 20);
                sky["sunlight_color"] = reader.Vector(0, 1);
                break;
            case SkySunTexture:
                sky["sun_id"] = reader.Texture();
                break;
            case WaterBlurMultiplier:
                water["blur_multiplier"] = reader.Float(-0.5f, 0.5f);
                break;
            case WaterFog:
                water["water_fog_color"] = reader.Vector(0, 1);
                // The wiki calls it an exponent, but viewers have a guard for negative numbers here: they get it as it is
                water["water_fog_density"] = reader.Float(-10, 10);
                water["underwater_fog_mod"] = reader.Float(0, 20);
                break;
            case WaterFresnel:
                water["fresnel_offset"] = reader.Float(0, 1);
                water["fresnel_scale"] = reader.Float(0, 1);
                break;
            case WaterNormalScale:
                water["normal_scale"] = reader.Vector(0, 10);
                break;
            case WaterNormalTexture:
                water["normal_map"] = reader.Texture();
                break;
            case WaterRefraction:
                water["scale_above"] = reader.Float(0, 3);
                water["scale_below"] = reader.Float(0, 3);
                break;
            case WaterWaveDirection:
                water["wave1_direction"] = reader.Vector2(20);
                water["wave2_direction"] = reader.Vector2(20);
                break;
            default:
                throw reader.UnknownRule();
        }
    }

    // Three rules share this group of settings
    private static OSDMap Haze(OSDMap sky)
    {
        if (!sky.TryGetValue("legacy_haze", out OSD haze))
            sky["legacy_haze"] = haze = new OSDMap();
        return (OSDMap)haze;
    }

    // A viewer replaces the group as a whole, and gives what is missing from it a default. So it also gets what the
    // experience set before, and the rest as it is for the avatar without that.
    private static void CompleteHaze(Scene scene, UUID experience, ScenePresence agent, OSDMap haze)
    {
        if (agent.ExperienceHaze.TryGetValue(experience, out OSDMap before))
        {
            foreach (string name in before.Keys)
                haze.TryAdd(name, before[name]);
        }

        OSDMap set = new();
        foreach (string name in haze.Keys)
            set[name] = haze[name];
        agent.ExperienceHaze[experience] = set;

        SkyData now = ScriptEnvironment.SkySeenBy(scene, agent) ?? new SkyData();
        haze.TryAdd("ambient", now.ambient);
        haze.TryAdd("blue_density", now.blue_density);
        haze.TryAdd("blue_horizon", now.blue_horizon);
        haze.TryAdd("haze_density", now.haze_density);
        haze.TryAdd("haze_horizon", now.haze_horizon);
        haze.TryAdd("density_multiplier", now.density_multiplier);
        haze.TryAdd("distance_multiplier", now.distance_multiplier);
    }

    private sealed class RuleException(int code, string message) : Exception(message)
    {
        public readonly int Code = code;
    }

    // Reads the list from its start to its end
    private sealed class RuleReader(SceneObjectPart host, IReadOnlyList<object> values)
    {
        private int _next;
        private int _rule;
        private int _count;

        public bool More => _next < values.Count;

        public int Rule()
        {
            _count++;
            if (values[_next] is not int rule)
                throw new RuleException(InvalidRule, $"rule #{_count} must start with an integer");
            _next++;
            return _rule = rule;
        }

        public RuleException UnknownRule() => Fault(InvalidRule, "is not one of the parameters");

        public float Float(float min, float max)
        {
            float number = Next() switch { float x => x, int n => n, _ => throw Expected("a float") };
            Check(float.IsFinite(number));
            return Math.Clamp(number, min, max);
        }

        public Vector3 Vector(float min, float max) => Vector(new Vector3(min, min, min), new Vector3(max, max, max));

        public Vector3 Vector(Vector3 min, Vector3 max)
        {
            Vector3 v = Next() is Vector3 vector ? vector : throw Expected("a vector");
            Check(v.IsFinite());
            return new Vector3(Math.Clamp(v.X, min.X, max.X), Math.Clamp(v.Y, min.Y, max.Y), Math.Clamp(v.Z, min.Z, max.Z));
        }

        // The z of the vector has no use
        public Vector2 Vector2(float limit)
        {
            Vector3 v = Vector(-limit, limit);
            return new Vector2(v.X, v.Y);
        }

        public Quaternion Rotation()
        {
            Quaternion rotation = Next() is Quaternion q ? q : throw Expected("a rotation");
            Check(float.IsFinite(rotation.X + rotation.Y + rotation.Z + rotation.W));
            rotation.Normalize();
            return rotation;
        }

        public UUID Texture()
        {
            string texture = Next() as string ?? throw Expected("the name or key of a texture");
            UUID id = ScriptUtils.GetAssetIdFromKeyOrItemName(host, texture, AssetType.Texture);
            return id.IsZero() ? throw Fault(InvalidRule, $"found no texture '{texture}'") : id;
        }

        private object Next() => More ? values[_next++] : throw Fault(InvalidRule, "has too few values");

        private RuleException Expected(string what) => Fault(InvalidRule, $"needs {what} at position {_next - 1} of the list");

        private void Check(bool isANumber)
        {
            if (!isANumber)
                throw Fault(ValidationFail, $"has a value that is not a number at position {_next - 1} of the list");
        }

        private RuleException Fault(int code, string message) => new(code, $"rule #{_count} ({_rule}) {message}");
    }
}
