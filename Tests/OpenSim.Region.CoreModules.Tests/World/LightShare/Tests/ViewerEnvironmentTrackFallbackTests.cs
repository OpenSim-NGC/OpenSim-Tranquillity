/*
 * This Source Code Form is subject to the terms of the Mozilla Public
 * License, v. 2.0. If a copy of the MPL was not distributed with this
 * file, You can obtain one at https://mozilla.org/MPL/2.0/.
 */

using OpenMetaverse;
using OpenSim.Framework;
using Xunit;

namespace OpenSim.Region.CoreModules.World.LightShare.Tests;

/// <summary>
/// An altitude whose sky track is empty uses the track below it, down to the ground
/// track, so an environment with only a ground sky still has a sun above Altitudes[0].
/// </summary>
public class ViewerEnvironmentTrackFallbackTests
{
    private static ViewerEnvironment GroundOnly()
    {
        ViewerEnvironment env = new();
        env.FromLightShare(new RegionLightShareData());
        return env;
    }

    [Theory]
    [InlineData(25f)]
    [InlineData(1500f)]
    [InlineData(2500f)]
    [InlineData(3500f)]
    public void EveryAltitudeFindsTheGroundSky(float altitude)
    {
        ViewerEnvironment env = GroundOnly();
        Assert.NotNull(env.FindTrack(altitude));
        Assert.NotEmpty(env.FindTrack(altitude));
        Assert.True(env.getPositions_sundir(altitude, 0.25f, out Vector3 dir));
        Assert.NotEqual(Vector3.Zero, dir);
    }

    [Fact]
    public void HighAndLowGiveTheSameSun()
    {
        ViewerEnvironment env = GroundOnly();
        env.getPositions_sunrot(25f, 0.4f, out Quaternion low);
        env.getPositions_sunrot(2500f, 0.4f, out Quaternion high);
        Assert.Equal(low, high);
    }
}
