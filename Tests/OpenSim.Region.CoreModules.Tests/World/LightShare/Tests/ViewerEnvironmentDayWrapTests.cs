/*
 * This Source Code Form is subject to the terms of the Mozilla Public
 * License, v. 2.0. If a copy of the MPL was not distributed with this
 * file, You can obtain one at https://mozilla.org/MPL/2.0/.
 */

using OpenMetaverse;
using OpenMetaverse.StructuredData;
using OpenSim.Framework;
using Xunit;

namespace OpenSim.Region.CoreModules.World.LightShare.Tests;

/// <summary>
/// Between the last keyframe of a day cycle and the first, the sky blends from one to the other across midnight,
/// rather than staying on the last keyframe until the first is reached.
/// </summary>
public class ViewerEnvironmentDayWrapTests
{
    // Two skies, "Morning" at 0.25 and "Evening" at 0.75 of the day.
    private static ViewerEnvironment TwoKeyframes()
    {
        SkyData morning = new() { Name = "Morning" };
        SkyData evening = new() { Name = "Evening" };
        evening.sun_rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitY, 1.0f);

        OSDMap frames = new()
        {
            ["Morning"] = morning.ToOSD(),
            ["Evening"] = evening.ToOSD(),
        };
        OSDArray skyTrack = new()
        {
            new OSDMap { ["key_keyframe"] = 0.25f, ["key_name"] = "Morning" },
            new OSDMap { ["key_keyframe"] = 0.75f, ["key_name"] = "Evening" },
        };
        OSDMap cycle = new()
        {
            ["name"] = "Wrap",
            ["frames"] = frames,
            ["tracks"] = new OSDArray { new OSDArray(), skyTrack },
        };

        ViewerEnvironment env = new();
        env.FromOSD(new OSDMap { ["day_cycle"] = cycle });
        return env;
    }

    [Theory]
    [InlineData(0.10f, 0.70f)] // after midnight, before the first keyframe
    [InlineData(0.00f, 0.50f)] // midnight is halfway from 0.75 to 1.25
    [InlineData(0.90f, 0.30f)] // before midnight
    public void BetweenTheLastAndTheFirstKeyframe_BlendsFromEveningToMorning(float dayfrac, float expected)
    {
        ViewerEnvironment env = TwoKeyframes();
        Assert.True(env.FindSkies(env.FindTrack(0f), dayfrac, out float skyfrac, out SkyData sky1, out SkyData sky2));
        Assert.Equal("Evening", sky1.Name);
        Assert.Equal("Morning", sky2.Name);
        Assert.Equal(expected, skyfrac, 3);
    }

    [Fact]
    public void BetweenTwoKeyframesInTheDay_BlendsAsBefore()
    {
        ViewerEnvironment env = TwoKeyframes();
        Assert.True(env.FindSkies(env.FindTrack(0f), 0.5f, out float skyfrac, out SkyData sky1, out SkyData sky2));
        Assert.Equal("Morning", sky1.Name);
        Assert.Equal("Evening", sky2.Name);
        Assert.Equal(0.5f, skyfrac, 3);
    }

    [Fact]
    public void SunAfterMidnight_IsBetweenTheEveningAndMorningSun()
    {
        ViewerEnvironment env = TwoKeyframes();
        env.getPositions_sunrot(0f, 0.10f, out Quaternion rot);
        Quaternion evening = Quaternion.CreateFromAxisAngle(Vector3.UnitY, 1.0f);
        Assert.NotEqual(evening, rot);
    }
}
