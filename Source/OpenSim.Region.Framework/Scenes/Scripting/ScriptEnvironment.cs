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

namespace OpenSim.Region.Framework.Scenes.Scripting;

/// <summary>
/// The values llGetEnvironment gives for each of its rules (https://wiki.secondlife.com/wiki/LlGetEnvironment), as
/// int, float, Vector3 and Quaternion, for a script engine to turn into its own types.
/// </summary>
public static class ScriptEnvironment
{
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

    /// <summary>
    /// Adds the values of one rule to <paramref name="values"/>. False, with nothing added, for a rule that is not
    /// one of these.
    /// </summary>
    /// <param name="region">The region's environment, which holds the altitudes of the sky tracks.</param>
    /// <param name="env">The environment asked about: a parcel's, or the region's.</param>
    /// <param name="altitude">Picks the sky track.</param>
    /// <param name="now">Seconds since the Unix epoch.</param>
    public static bool TryRead(ViewerEnvironment region, ViewerEnvironment env, float altitude, double now, int rule,
        List<object> values)
    {
        double dayLength = Math.Max(env.DayLength, 1);
        double sinceMidnight = (now + env.DayOffset) % dayLength;
        float dayFraction = (float)(sinceMidnight / dayLength);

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
