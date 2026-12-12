/*
 * Copyright (c) 2026 Legion Builds
 *
 * This Source Code Form is subject to the terms of the Mozilla Public
 * License, v. 2.0. If a copy of the MPL was not distributed with this
 * file, You can obtain one at https://mozilla.org/MPL/2.0/.
 */

using OpenMetaverse;
using OpenMetaverse.StructuredData;
using OpenSim.Framework;

namespace OpenSim.Region.CoreModules.World.LightShare;

/// <summary>
/// The built-in weather skies. Each is a whole environment built from fixed values, one sky and one water held
/// all day: nothing is taken from the region's own environment.
/// </summary>
public static class WeatherPresets
{
    private static readonly (string Name, Func<SkyData> Sky, Func<WaterData> Water)[] s_presets =
    {
        ("clear", Clear, OpenWater),
        ("overcast", Overcast, GreyWater),
        ("rain", Rain, GreyWater),
        ("thunderstorm", Thunderstorm, StormWater),
        ("snow", Snow, GreyWater),
        ("desert", Desert, OpenWater),
        ("fog", Fog, GreyWater),
    };

    public static IReadOnlyList<string> Names { get; } = s_presets.Select(p => p.Name).ToArray();

    /// <summary>A new copy of the named preset. False when there is none of that name.</summary>
    public static bool TryGet(string name, out ViewerEnvironment environment)
    {
        environment = null;
        foreach (var preset in s_presets)
        {
            if (preset.Name != name)
                continue;

            SkyData sky = preset.Sky();
            sky.Name = "Weather sky " + name;
            WaterData water = preset.Water();
            water.Name = "Weather water " + name;

            var day = new DayCycle { Name = "Weather " + name };
            day.skyframes.Add(sky.Name, sky);
            day.skyTrack0.Add(new DayCycle.TrackEntry(-1, sky.Name));
            day.waterframes.Add(water.Name, water);
            day.waterTrack.Add(new DayCycle.TrackEntry(-1, water.Name));

            environment = new ViewerEnvironment();
            environment.FromOSD(new OSDMap { ["day_cycle"] = day.ToOSD() });
            return true;
        }
        return false;
    }

    // The numbers below were chosen for the look each name describes. A field that is not set keeps the
    // default of SkyData or WaterData.

    private static SkyData Clear() => new()
    {
        sun_rotation = Elevation(55), moon_rotation = Elevation(-55),
        sunlight_color = Light(0.85f, 0.82f, 0.75f),
        ambient = Grey(0.75f),
        blue_density = new(0.18f, 0.38f, 0.82f),
        blue_horizon = new(0.40f, 0.55f, 0.75f),
        haze_density = 0.6f, haze_horizon = 0.15f,
        density_multiplier = 0.0002f, distance_multiplier = 1f,
        cloud_color = Grey(0.5f), cloud_shadow = 0.1f,
    };

    private static SkyData Overcast() => new()
    {
        sun_rotation = Elevation(45), moon_rotation = Elevation(-45),
        sunlight_color = Light(0.35f, 0.35f, 0.37f),
        ambient = Grey(0.7f),
        blue_density = new(0.30f, 0.31f, 0.33f),
        blue_horizon = Grey(0.42f),
        haze_density = 1.2f, haze_horizon = 0.35f,
        density_multiplier = 0.0003f, distance_multiplier = 1f,
        cloud_color = Grey(0.4f), cloud_shadow = 0.9f, cloud_scale = 0.6f,
        cloud_scroll_rate = new(0.25f, 0.1f),
    };

    private static SkyData Rain() => new()
    {
        sun_rotation = Elevation(45), moon_rotation = Elevation(-45),
        sunlight_color = Light(0.24f, 0.25f, 0.27f),
        ambient = Grey(0.55f),
        blue_density = new(0.30f, 0.31f, 0.33f),
        blue_horizon = Grey(0.32f),
        haze_density = 2.2f, haze_horizon = 0.45f,
        density_multiplier = 0.0005f, distance_multiplier = 1.2f,
        cloud_color = Grey(0.28f), cloud_shadow = 0.95f, cloud_scale = 0.55f,
        cloud_scroll_rate = new(0.8f, 0.3f),
    };

    private static SkyData Thunderstorm() => new()
    {
        sun_rotation = Elevation(40), moon_rotation = Elevation(-40),
        sunlight_color = Light(0.17f, 0.18f, 0.20f),
        ambient = Grey(0.45f),
        blue_density = new(0.30f, 0.30f, 0.32f),
        blue_horizon = new(0.20f, 0.20f, 0.22f),
        haze_density = 2.0f, haze_horizon = 0.5f,
        density_multiplier = 0.0006f, distance_multiplier = 1.2f,
        cloud_color = Grey(0.14f), cloud_shadow = 1f, cloud_scale = 0.7f,
        cloud_scroll_rate = new(2.0f, 0.9f),
        max_y = 600f,
    };

    private static SkyData Snow() => new()
    {
        sun_rotation = Elevation(35), moon_rotation = Elevation(-35),
        sunlight_color = Light(0.50f, 0.56f, 0.68f),
        ambient = new(1.15f, 1.18f, 1.28f),
        blue_density = new(0.24f, 0.28f, 0.36f),
        blue_horizon = new(0.60f, 0.63f, 0.70f),
        haze_density = 2.5f, haze_horizon = 0.4f,
        density_multiplier = 0.0004f, distance_multiplier = 1.5f,
        cloud_color = Grey(0.72f), cloud_shadow = 0.9f,
        cloud_scroll_rate = new(0.15f, 0.08f),
    };

    private static SkyData Desert() => new()
    {
        sun_rotation = Elevation(75), moon_rotation = Elevation(-75),
        sunlight_color = Light(2.1f, 1.75f, 1.2f),
        ambient = new(0.85f, 0.78f, 0.66f),
        blue_density = new(0.24f, 0.36f, 0.62f),
        blue_horizon = new(0.78f, 0.62f, 0.42f),
        haze_density = 1.8f, haze_horizon = 0.6f,
        density_multiplier = 0.00035f, distance_multiplier = 1.2f,
        cloud_shadow = 0f,
    };

    private static SkyData Fog() => new()
    {
        sun_rotation = Elevation(40), moon_rotation = Elevation(-40),
        sunlight_color = Light(0.30f, 0.30f, 0.31f),
        ambient = Grey(0.75f),
        blue_density = Grey(0.30f),
        blue_horizon = Grey(0.45f),
        haze_density = 4.5f, haze_horizon = 0.8f,
        density_multiplier = 0.0015f, distance_multiplier = 4f,
        cloud_color = Grey(0.45f), cloud_shadow = 0.8f,
        max_y = 900f,
    };

    private static WaterData OpenWater() => new()
    {
        waterFogColor = new(0.03f, 0.20f, 0.30f), waterFogDensity = 8f,
    };

    private static WaterData GreyWater() => new()
    {
        waterFogColor = new(0.10f, 0.14f, 0.16f), waterFogDensity = 14f,
    };

    private static WaterData StormWater() => new()
    {
        waterFogColor = new(0.05f, 0.07f, 0.09f), waterFogDensity = 22f,
        wave1Dir = new(2.0f, -1.0f), wave2Dir = new(1.6f, -1.8f),
    };

    private static Vector3 Grey(float level) => new(level, level, level);

    private static Vector4 Light(float red, float green, float blue) => new(red, green, blue, 0f);

    /// <summary>The rotation of a sun or moon that many degrees above the horizon; below it when negative.</summary>
    private static Quaternion Elevation(float degrees)
    {
        float half = degrees * MathF.PI / 360f;
        return new Quaternion(0f, -MathF.Sin(half), 0f, MathF.Cos(half));
    }
}
