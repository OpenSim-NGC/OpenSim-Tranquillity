/*
 * Copyright (c) 2026, Tranquillity - OpenSimulator NGC
 * Utopia Skye LLC
 *
 * This Source Code Form is subject to the terms of the
 * Mozilla Public License, v. 2.0. If a copy of the MPL was not distributed
 * with this file, You can obtain one at http://mozilla.org/MPL/2.0/.
 */

using System.Threading;
using OpenMetaverse;
using OpenSim.Region.CoreModules.ServiceConnectorsOut.Grid;
using Xunit;
using GridRegion = OpenSim.Services.Interfaces.GridRegion;

namespace OpenSim.Region.CoreModules.Tests.ServiceConnectorsOut.Grid;

public class RegionInfoCacheTests
{
    private const int PurgeTime = 20; // ms

    private static GridRegion ExpiredRegion(RegionInfoCache cache)
    {
        GridRegion region = new()
        {
            RegionID = UUID.Random(), RegionName = "expired", RegionLocX = 256000, RegionLocY = 256000,
            RegionSizeX = 256, RegionSizeY = 256
        };
        cache.AddOrUpdate(region, -10);
        return region;
    }

    [Fact]
    public void ACacheThatWasEmptyAtAPurgeStillDropsExpiredRegionsLater()
    {
        using RegionInfoCache cache = new(PurgeTime);
        // A later timer of the same process, so a slow computer delays both
        using ManualResetEventSlim purged = new();
        using Timer later = new(_ => purged.Set(), null, 10 * PurgeTime, Timeout.Infinite);
        Assert.True(purged.Wait(10_000));

        GridRegion region = ExpiredRegion(cache);

        Assert.True(SpinWait.SpinUntil(() => !cache.Contains(region), 10_000), "the region is still in the cache");
        Assert.Equal(0, cache.Count());
    }

    [Fact]
    public void OneCachesRegionsAreNotInAnother()
    {
        using RegionInfoCache one = new(), other = new();
        GridRegion region = ExpiredRegion(one);

        Assert.True(one.Contains(region));
        Assert.False(other.Contains(region));
    }

    [Fact]
    public void ADisposedCacheIsNotPurged()
    {
        RegionInfoCache cache = new(PurgeTime);
        cache.Dispose();
        Thread.Sleep(5 * PurgeTime);

        GridRegion region = ExpiredRegion(cache);
        Thread.Sleep(10 * PurgeTime);

        Assert.True(cache.Contains(region));
    }
}
