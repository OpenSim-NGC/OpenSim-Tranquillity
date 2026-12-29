/*
 * Copyright (c) Contributors, http://opensimulator.org/
 * See CONTRIBUTORS.TXT for a full list of copyright holders.
 *
 * Redistribution and use in source and binary forms, with or without
 * modification, are permitted provided that the following conditions are met:
 *     * Redistributions of source code must retain the above copyright
 *       notice, this list of conditions and the following disclaimer.
 *     * Redistributions in binary form must reproduce the above copyright
 *       notice, this list of conditions and the following disclaimer in the
 *       documentation and/or other materials provided with the distribution.
 *     * Neither the name of the OpenSimulator Project nor the
 *       names of its contributors may be used to endorse or promote products
 *       derived from this software without specific prior written permission.
 *
 * THIS SOFTWARE IS PROVIDED BY THE DEVELOPERS ``AS IS'' AND ANY
 * EXPRESS OR IMPLIED WARRANTIES, INCLUDING, BUT NOT LIMITED TO, THE IMPLIED
 * WARRANTIES OF MERCHANTABILITY AND FITNESS FOR A PARTICULAR PURPOSE ARE
 * DISCLAIMED. IN NO EVENT SHALL THE CONTRIBUTORS BE LIABLE FOR ANY
 * DIRECT, INDIRECT, INCIDENTAL, SPECIAL, EXEMPLARY, OR CONSEQUENTIAL DAMAGES
 * (INCLUDING, BUT NOT LIMITED TO, PROCUREMENT OF SUBSTITUTE GOODS OR SERVICES;
 * LOSS OF USE, DATA, OR PROFITS; OR BUSINESS INTERRUPTION) HOWEVER CAUSED AND
 * ON ANY THEORY OF LIABILITY, WHETHER IN CONTRACT, STRICT LIABILITY, OR TORT
 * (INCLUDING NEGLIGENCE OR OTHERWISE) ARISING IN ANY WAY OUT OF THE USE OF THIS
 * SOFTWARE, EVEN IF ADVISED OF THE POSSIBILITY OF SUCH DAMAGE.
 */

using OpenMetaverse;
using OpenSim.Framework;
using OpenSim.Region.Framework.Interfaces;

namespace OpenSim.Region.Framework.Scenes.Scripting;

/// <summary>
/// llGetEnvironment, llSetEnvironment and llReplaceEnvironment for every script engine
/// (https://wiki.secondlife.com/wiki/LlGetEnvironment). Values are int, float, Vector3 and Quaternion, which an engine
/// turns into its own types.
/// </summary>
public static class ScriptEnvironment
{
    // The ENV_* answers
    public const int Ok = 1;
    public const int NoEnvironment = -3;
    public const int InvalidRule = -5;
    public const int NoPermissions = -9;

    // The only two things Set can change so far, each followed by an integer
    private const int SetDayLength = 200;
    private const int SetDayOffset = 201;

    private const int MinDayLength = 14400;
    private const int MaxDayLength = 604800;

    // A script changes a copy of the environment and stores it: another script's change in between would be lost
    private static readonly object s_changing = new();

    private const int SkyAmbient = 0;
    private const int SkyTextureDefaults = 1;
    private const int SkyClouds = 2;
    private const int SkyDome = 4;
    private const int SkyGamma = 5;
    private const int SkyGlow = 6;
    private const int SkyMoon = 9;
    private const int SkyPlanet = 10;
    private const int SkyRefraction = 11;
    private const int SkyStarBrightness = 13;
    private const int SkySun = 14;
    private const int SkyTracks = 15;
    private const int SkyReflectionProbeAmbiance = 24;
    private const int WaterBlurMultiplier = 100;
    private const int WaterFog = 101;
    private const int WaterFresnel = 102;
    private const int WaterTextureDefaults = 103;
    private const int WaterNormalScale = 104;
    private const int WaterRefraction = 105;
    private const int WaterWaveDirection = 106;
    private const int EnvironmentDayInfo = 200;

    /// <summary>llGetEnvironment. <paramref name="error"/> gets what to say on the debug channel.</summary>
    public static List<object> Get(Scene scene, Vector3 pos, IReadOnlyList<object> rules, Action<string> error)
    {
        List<object> values = [];
        ViewerEnvironment region = scene.RequestModuleInterface<IEnvironmentModule>()?.GetRegionEnvironment();
        if (region is null)
            return values;

        ViewerEnvironment env = region;
        if (!IsWholeRegion(pos))
        {
            ILandObject parcel = ParcelAt(scene, pos);
            if (parcel is null)
            {
                error("the position is outside the region");
                return values;
            }
            env = parcel.LandData.Environment ?? region;
        }

        double now = Util.UnixTimeSinceEpochSecs();
        for (int i = 0; i < rules.Count; i++)
        {
            if (rules[i] is not int rule)
                error($"parameter {i} must be an integer");
            else if (!TryRead(region, env, pos.Z, now, rule, values))
                error($"unknown or unsupported parameter {rule}");
        }
        return values;
    }

    /// <summary>llSetEnvironment: day length and day offset only.</summary>
    /// <param name="mayEdit">Whether the script's owner may change this parcel's environment.</param>
    public static int Set(SceneObjectPart host, Vector3 pos, IReadOnlyList<object> rules, Func<ILandObject, bool> mayEdit,
        Action<string> error)
    {
        lock (s_changing)
        {
            int check = FindTarget(host, pos, mayEdit, error, out IEnvironmentModule module, out ILandObject parcel, out ViewerEnvironment env);
            if (check != Ok)
                return check;

            bool changed = false;
            for (int i = 0; i + 1 < rules.Count; i += 2)
            {
                if (rules[i] is not int rule)
                {
                    error($"parameter {i} must be an integer");
                    continue;
                }

                switch (rule)
                {
                    case SetDayLength:
                        if (TryInteger(rules[i + 1], out int length) && length is >= MinDayLength and <= MaxDayLength)
                        {
                            env.DayLength = length;
                            changed = true;
                        }
                        break;
                    case SetDayOffset:
                        if (TryInteger(rules[i + 1], out int offset))
                        {
                            env.DayOffset = offset;
                            changed = true;
                        }
                        break;
                    default:
                        error($"parameter {rule} not yet supported for setting");
                        break;
                }
            }

            if (changed)
            {
                Store(module, parcel, env);
                return Ok;
            }

            // A list of which nothing was applied is no success
            return rules.Count == 0 ? Ok : InvalidRule;
        }
    }

    /// <summary>
    /// llReplaceEnvironment. Without an environment to put in its place it removes the one there is. A named one is
    /// refused: loading a settings asset is not there yet.
    /// </summary>
    /// <param name="track">-1 is every track, 0 the water, 1 the sky at the ground, 2 to 4 the skies over the three
    /// altitudes.</param>
    /// <param name="mayEdit">Whether the script's owner may change this parcel's environment.</param>
    public static int Replace(SceneObjectPart host, Vector3 pos, string environment, int track, int dayLength, int dayOffset,
        Func<ILandObject, bool> mayEdit, Action<string> error)
    {
        if (!string.IsNullOrEmpty(environment) && !(UUID.TryParse(environment, out UUID key) && key.IsZero()))
        {
            error("EEP settings asset loading is not yet supported");
            return InvalidRule;
        }
        if (track is < -1 or > 4)
        {
            error($"there is no track {track}");
            return InvalidRule;
        }

        lock (s_changing)
        {
            int check = FindTarget(host, pos, mayEdit, error, out IEnvironmentModule module, out ILandObject parcel, out ViewerEnvironment env);
            if (check != Ok)
                return check;

            if (track is 0 or 1)
            {
                error("tracks 0 and 1 cannot be removed");
                return NoPermissions;
            }

            if (track == -1)
            {
                Store(module, parcel, null);
                if (dayLength <= 0 && dayOffset < 0)
                    return Ok;
                // What shows without it, with the day that is asked for
                env = module.GetRegionEnvironment().Clone();
            }
            else
            {
                env.RemoveSkyTrack(track - 2);
            }

            if (dayLength > 0)
                env.DayLength = Math.Clamp(dayLength, MinDayLength, MaxDayLength);
            if (dayOffset >= 0)
                env.DayOffset = dayOffset;
            Store(module, parcel, env);
            return Ok;
        }
    }

    // A float is cut off, as LSL does
    private static bool TryInteger(object value, out int number)
    {
        number = value switch { int n => n, float f when MathF.Abs(f) < int.MaxValue => (int)f, _ => 0 };
        return value is int || value is float x && MathF.Abs(x) < int.MaxValue;
    }

    private static bool IsWholeRegion(Vector3 pos) => pos.X == -1f && pos.Y == -1f;

    // Null outside the region. The land channel cuts the fraction off, which would put -0.5 at 0.
    private static ILandObject ParcelAt(Scene scene, Vector3 pos)
    {
        if (!(pos.X >= 0 && pos.X < scene.RegionInfo.RegionSizeX && pos.Y >= 0 && pos.Y < scene.RegionInfo.RegionSizeY))
            return null;
        ILandObject parcel = scene.LandChannel?.GetLandObject(pos.X, pos.Y);
        return parcel?.LandData is null ? null : parcel;
    }

    // The region needs an estate owner or manager, or a god. A parcel needs the right to change it, an estate that
    // allows parcel environments and, as in SL, an environment of its own. env is a copy to change; parcel is null for
    // the region.
    private static int FindTarget(SceneObjectPart host, Vector3 pos, Func<ILandObject, bool> mayEdit, Action<string> error,
        out IEnvironmentModule module, out ILandObject parcel, out ViewerEnvironment env)
    {
        Scene scene = host.ParentGroup.Scene;
        module = scene.RequestModuleInterface<IEnvironmentModule>();
        parcel = null;
        env = null;
        if (module is null)
            return NoEnvironment;

        bool allowed;
        if (IsWholeRegion(pos))
        {
            allowed = scene.RegionInfo.EstateSettings.IsEstateManagerOrOwner(host.OwnerID) || scene.Permissions.IsGod(host.OwnerID);
            env = module.GetRegionEnvironment()?.Clone();
        }
        else
        {
            parcel = ParcelAt(scene, pos);
            if (parcel is null)
                return NoEnvironment;
            allowed = scene.RegionInfo.EstateSettings.AllowEnvironmentOverride && mayEdit(parcel);
            env = parcel.LandData.Environment?.Clone();
        }

        if (!allowed)
        {
            error("insufficient permissions");
            return NoPermissions;
        }
        return env is null ? NoEnvironment : Ok;
    }

    private static void Store(IEnvironmentModule module, ILandObject parcel, ViewerEnvironment env)
    {
        if (parcel is null)
            module.StoreOnRegion(env);
        else
            parcel.StoreEnvironment(env);
        module.WindlightRefresh(0, parcel is null);
    }

    /// <summary>The sky over an avatar at this moment, or null without an environment.</summary>
    internal static SkyData SkySeenBy(Scene scene, ScenePresence avatar)
    {
        Vector3 pos = avatar.AbsolutePosition;
        ILandObject parcel = scene.RegionInfo.EstateSettings.AllowEnvironmentOverride ? ParcelAt(scene, pos) : null;
        IEnvironmentModule module = scene.RequestModuleInterface<IEnvironmentModule>();
        ViewerEnvironment env = avatar.Environment ?? module?.Weather ?? parcel?.LandData.Environment ?? module?.GetRegionEnvironment();
        return env?.GetSky(pos.Z, TimeOfDay(env, Util.UnixTimeSinceEpochSecs(), out _));
    }

    // As a fraction of the day
    private static float TimeOfDay(ViewerEnvironment env, double now, out double sinceMidnight)
    {
        double dayLength = Math.Max(env.DayLength, 1);
        sinceMidnight = (now + env.DayOffset) % dayLength;
        return (float)(sinceMidnight / dayLength);
    }

    /// <summary>
    /// Adds the values of one rule to <paramref name="values"/>. False, with nothing added, for a rule that is not
    /// one of these.
    /// </summary>
    /// <param name="region">The region's environment, which holds the altitudes of the sky tracks.</param>
    /// <param name="env">The environment asked about: a parcel's, or the region's.</param>
    /// <param name="altitude">Picks the sky track.</param>
    /// <param name="now">Seconds since the Unix epoch.</param>
    private static bool TryRead(ViewerEnvironment region, ViewerEnvironment env, float altitude, double now, int rule,
        List<object> values)
    {
        float dayFraction = TimeOfDay(env, now, out double sinceMidnight);

        switch (rule)
        {
            case EnvironmentDayInfo:
                values.Add(env.DayLength);
                values.Add(env.DayOffset);
                values.Add((float)sinceMidnight);
                return true;

            case SkyTracks:
                foreach (float track in region.Altitudes)
                    values.Add(track);
                return true;

            case >= WaterBlurMultiplier and <= WaterWaveDirection:
                ReadWater(env.GetWater(dayFraction), rule, values);
                return true;

            default:
                return ReadSky(env, altitude, dayFraction, rule, values);
        }
    }

    private static void ReadWater(WaterData water, int rule, List<object> values)
    {
        switch (rule)
        {
            case WaterBlurMultiplier:
                values.Add(water.blurMultiplier);
                break;
            case WaterFog:
                values.Add(water.waterFogColor);
                values.Add(water.waterFogDensity);
                values.Add(water.underWaterFogMod);
                break;
            case WaterFresnel:
                values.Add(water.fresnelOffset);
                values.Add(water.fresnelScale);
                break;
            case WaterTextureDefaults:
                values.Add(water.HasDefaultNormalMap ? 1 : 0);
                values.Add(water.HasDefaultTransparentTexture ? 1 : 0);
                break;
            case WaterNormalScale:
                values.Add(water.normScale);
                break;
            case WaterRefraction:
                values.Add(water.scaleAbove);
                values.Add(water.scaleBelow);
                break;
            case WaterWaveDirection:
                values.Add(new Vector3(water.wave1Dir.X, water.wave1Dir.Y, 0f));
                values.Add(new Vector3(water.wave2Dir.X, water.wave2Dir.Y, 0f));
                break;
        }
    }

    private static bool ReadSky(ViewerEnvironment env, float altitude, float dayFraction, int rule, List<object> values)
    {
        SkyData sky = env.GetSky(altitude, dayFraction);
        Vector3 sunlight = new(sky.sunlight_color.X, sky.sunlight_color.Y, sky.sunlight_color.Z);

        switch (rule)
        {
            case SkyAmbient:
                values.Add(sky.ambient);
                return true;
            case SkyTextureDefaults:
                values.Add(sky.HasDefaultBloom ? 1 : 0);
                values.Add(sky.HasDefaultHalo ? 1 : 0);
                values.Add(sky.HasDefaultRainbow ? 1 : 0);
                return true;
            case SkyClouds:
                values.Add(sky.cloud_color);
                values.Add(sky.cloud_shadow);
                values.Add(sky.cloud_scale);
                values.Add(sky.cloud_variance);
                values.Add(new Vector3(sky.cloud_scroll_rate.X, sky.cloud_scroll_rate.Y, 0f));
                values.Add(sky.cloud_pos_density1);
                values.Add(sky.cloud_pos_density2);
                values.Add(sky.HasDefaultCloud ? 1 : 0);
                return true;
            case SkyDome:
                values.Add(sky.dome_offset);
                values.Add(sky.dome_radius);
                values.Add(sky.max_y);
                return true;
            case SkyGamma:
                values.Add(sky.gamma);
                return true;
            case SkyGlow:
                values.Add(sky.glow.X);
                values.Add(sky.glow.Z);
                return true;
            // The last two of the sun and the moon are the colours stored for them. SL works out what is left of the
            // light at the ground from the haze as well, which only a viewer does here.
            case SkyMoon:
                values.Add(sky.moon_rotation);
                values.Add(sky.moon_scale);
                values.Add(sky.moon_brightness);
                values.Add(sky.HasDefaultMoon ? 1 : 0);
                values.Add(ViewerEnvironment.Xrot(sky.moon_rotation));
                values.Add(sky.ambient);
                values.Add(sunlight * sky.moon_brightness);
                return true;
            case SkySun:
                values.Add(sky.sun_rotation);
                values.Add(sky.sun_scale);
                values.Add(sunlight);
                values.Add(sky.HasDefaultSun ? 1 : 0);
                values.Add(ViewerEnvironment.Xrot(sky.sun_rotation));
                values.Add(sky.ambient);
                values.Add(sunlight);
                return true;
            case SkyPlanet:
                values.Add(sky.planet_radius);
                values.Add(sky.sky_bottom_radius);
                values.Add(sky.sky_top_radius);
                return true;
            case SkyRefraction:
                values.Add(sky.moisture_level);
                values.Add(sky.droplet_radius);
                values.Add(sky.ice_level);
                return true;
            case SkyStarBrightness:
                values.Add(sky.star_brightness);
                return true;
            case SkyReflectionProbeAmbiance:
                values.Add(sky.reflectionProbeAmbiance);
                return true;
            default:
                return false;
        }
    }
}
