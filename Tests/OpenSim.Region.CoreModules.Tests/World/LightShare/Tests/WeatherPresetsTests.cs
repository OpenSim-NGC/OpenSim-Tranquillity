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
using OpenSim.Region.CoreModules.World.LightShare;
using OpenSim.Tests.Common;
using Xunit;

namespace OpenSim.Region.CoreModules.Tests.World.LightShare;

/// <summary>The values that make each built-in weather sky what its name says.</summary>
public class WeatherPresetsTests : OpenSimTestCase
{
    private static (OSDMap Day, SkyData Sky, WaterData Water) Read(string name)
    {
        Assert.True(WeatherPresets.TryGet(name, out ViewerEnvironment env), $"no preset {name}");
        var day = (OSDMap)((OSDMap)env.ToOSD())["day_cycle"];
        SkyData sky = null;
        WaterData water = null;
        int skies = 0;
        foreach (KeyValuePair<string, OSD> pair in (OSDMap)day["frames"])
        {
            var frame = (OSDMap)pair.Value;
            if (frame["type"].AsString() == "sky")
            {
                skies++;
                sky = new SkyData();
                sky.FromOSD(pair.Key, frame);
            }
            else
            {
                water = new WaterData();
                water.FromOSD(pair.Key, frame);
            }
        }
        // One sky: the weather looks the same at every hour.
        Assert.Equal(1, skies);
        Assert.NotNull(water);
        return (day, sky, water);
    }

    private static SkyData Sky(string name) => Read(name).Sky;

    private static float Mean(Vector3 v) => (v.X + v.Y + v.Z) / 3f;
    private static float Sun(SkyData sky) => (sky.sunlight_color.X + sky.sunlight_color.Y + sky.sunlight_color.Z) / 3f;
    private static float Spread(Vector3 v) => Math.Max(v.X, Math.Max(v.Y, v.Z)) - Math.Min(v.X, Math.Min(v.Y, v.Z));
    private static float SunHeight(SkyData sky) => ViewerEnvironment.Xrot(sky.sun_rotation).Z;
    private static float Thickness(SkyData sky) => sky.density_multiplier * sky.distance_multiplier;

    [Fact]
    public void Names_AreTheSevenPresets()
        => Assert.Equal(new[] { "clear", "overcast", "rain", "thunderstorm", "snow", "desert", "fog" }, WeatherPresets.Names);

    [Theory]
    [InlineData("clear")]
    [InlineData("overcast")]
    [InlineData("rain")]
    [InlineData("thunderstorm")]
    [InlineData("snow")]
    [InlineData("desert")]
    [InlineData("fog")]
    public void EveryPreset_IsACompleteNamedSkyByDay(string name)
    {
        var (day, sky, _) = Read(name);

        Assert.Contains(name, day["name"].AsString());
        Assert.True(SunHeight(sky) > 0.5f);
        Assert.True(ViewerEnvironment.Xrot(sky.moon_rotation).Z < 0);
        Assert.Equal(0f, sky.star_brightness);
        Assert.True(Mean(sky.ambient) >= 0.35f, "dark enough to hide the ground");
    }

    [Fact]
    public void TryGet_UnknownName_IsFalse()
    {
        Assert.False(WeatherPresets.TryGet("storm", out ViewerEnvironment env));
        Assert.Null(env);
    }

    [Fact]
    public void Clear_IsOpenSkyAndFullSun()
    {
        SkyData sky = Sky("clear");

        Assert.True(sky.cloud_shadow <= 0.15f);
        Assert.True(sky.haze_density <= 1f);
        Assert.True(Sun(sky) >= 0.7f);
        Assert.True(sky.blue_density.Z > sky.blue_density.X * 2);
    }

    [Fact]
    public void Overcast_IsAGreyLidWithADimSun()
    {
        SkyData sky = Sky("overcast");

        Assert.True(sky.cloud_shadow >= 0.8f);
        Assert.True(Spread(sky.cloud_color) < 0.05f);
        Assert.InRange(Mean(sky.cloud_color), 0.3f, 0.5f);
        Assert.True(Spread(sky.blue_horizon) < 0.05f);
        Assert.True(Sun(sky) < Sun(Sky("clear")));
    }

    [Fact]
    public void Rain_IsDarkerAndHazierThanOvercast()
    {
        SkyData sky = Sky("rain");
        SkyData overcast = Sky("overcast");

        Assert.True(sky.cloud_shadow >= 0.9f);
        Assert.True(Mean(sky.cloud_color) < Mean(overcast.cloud_color));
        Assert.True(sky.haze_density > overcast.haze_density);
        Assert.True(Sun(sky) < Sun(overcast));
    }

    [Fact]
    public void Thunderstorm_IsDarkGreyHeavyAndLow()
    {
        var (_, sky, water) = Read("thunderstorm");

        Assert.True(sky.cloud_shadow >= 0.95f);
        Assert.True(Spread(sky.cloud_color) < 0.05f);
        Assert.True(Mean(sky.cloud_color) <= 0.2f);
        Assert.True(Spread(sky.blue_horizon) < 0.05f);
        Assert.True(Spread(sky.blue_density) < 0.05f);
        Assert.True(sky.sunlight_color.X <= sky.sunlight_color.Z);
        Assert.True(Sun(sky) <= 0.3f);
        Assert.True(sky.max_y <= 700f);
        Assert.True(sky.cloud_scroll_rate.Length() > 1f);
        Assert.True(water.waterFogDensity > Read("clear").Water.waterFogDensity);
    }

    [Fact]
    public void Snow_IsABrightCoolWhiteGreySky()
    {
        SkyData sky = Sky("snow");
        SkyData overcast = Sky("overcast");

        Assert.True(sky.cloud_shadow >= 0.85f);
        Assert.True(Mean(sky.cloud_color) > Mean(overcast.cloud_color));
        Assert.True(Mean(sky.ambient) > Mean(overcast.ambient));
        Assert.True(sky.sunlight_color.Z > sky.sunlight_color.X);
        Assert.True(sky.haze_density >= 2f);
    }

    [Fact]
    public void Desert_IsAHighHotSunInAHazyCloudlessSky()
    {
        SkyData sky = Sky("desert");
        SkyData clear = Sky("clear");

        Assert.True(SunHeight(sky) > 0.9f);
        Assert.True(sky.cloud_shadow <= 0.05f);
        Assert.True(Sun(sky) >= 1.5f);
        Assert.True(sky.sunlight_color.X > sky.sunlight_color.Z);
        Assert.True(sky.blue_horizon.X > sky.blue_horizon.Z);
        Assert.True(sky.haze_density > clear.haze_density);
    }

    [Fact]
    public void Fog_IsThickerThanEveryOtherPreset()
    {
        SkyData sky = Sky("fog");

        Assert.True(sky.haze_density >= 4f);
        Assert.True(Spread(sky.blue_horizon) < 0.05f);
        foreach (string other in WeatherPresets.Names.Where(n => n != "fog"))
            Assert.True(Thickness(sky) > 2 * Thickness(Sky(other)), other);
    }
}
