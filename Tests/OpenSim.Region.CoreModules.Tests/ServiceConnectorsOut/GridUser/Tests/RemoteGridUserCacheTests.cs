/*
 * Copyright (c) 2025, Tranquillity - OpenSimulator NGC
 * Utopia Skye LLC
 *
 * This Source Code Form is subject to the terms of the
 * Mozilla Public License, v. 2.0. If a copy of the MPL was not distributed
 * with this file, You can obtain one at http://mozilla.org/MPL/2.0/.
 */

using System.Collections.Concurrent;
using System.Reflection;
using OpenMetaverse;
using OpenSim.Services.Interfaces;
using Xunit;

namespace OpenSim.Region.CoreModules.ServiceConnectorsOut.GridUser.Tests;

/// <summary>
/// RemoteGridUserServicesConnector keeps the grid's answers for 30 s. A user with no GridUser row yet (one who has never
/// logged in) got no answer, and that null was kept: SetLastPosition and SetHome then found it and dereferenced it
/// (a NullReferenceException on every root arrival, from ActivityDetector), and GetGridUserInfo kept returning null
/// after the row was made.
/// </summary>
public class RemoteGridUserCacheTests
{
    /// <summary>The grid's GridUser service: a user has a row once a position or a home is written.</summary>
    private sealed class Grid : IGridUserService
    {
        public readonly ConcurrentDictionary<string, GridUserInfo> Rows = new();
        public int Lookups;

        private GridUserInfo Row(string userID) => Rows.GetOrAdd(userID, id => new GridUserInfo { UserID = id });

        public GridUserInfo LoggedIn(string userID) => Row(userID);
        public bool LoggedOut(string userID, UUID sessionID, UUID regionID, Vector3 position, Vector3 lookAt) => true;
        public bool LoggedOutRegion(UUID regionID) => true;

        public bool SetHome(string userID, UUID homeID, Vector3 position, Vector3 lookAt)
        {
            GridUserInfo r = Row(userID);
            r.HomeRegionID = homeID;
            r.HomePosition = position;
            r.HomeLookAt = lookAt;
            return true;
        }

        public bool SetLastPosition(string userID, UUID sessionID, UUID regionID, Vector3 position, Vector3 lookAt)
        {
            GridUserInfo r = Row(userID);
            r.LastRegionID = regionID;
            r.LastPosition = position;
            r.LastLookAt = lookAt;
            return true;
        }

        public GridUserInfo GetGridUserInfo(string userID)
        {
            Interlocked.Increment(ref Lookups);
            // a copy, as the remote connector makes a new object from each answer
            return Rows.TryGetValue(userID, out GridUserInfo r)
                ? new GridUserInfo
                {
                    UserID = r.UserID, HomeRegionID = r.HomeRegionID, HomePosition = r.HomePosition, HomeLookAt = r.HomeLookAt,
                    LastRegionID = r.LastRegionID, LastPosition = r.LastPosition, LastLookAt = r.LastLookAt,
                }
                : null;
        }

        public GridUserInfo[] GetGridUserInfo(string[] userIDs) => userIDs.Select(GetGridUserInfo).Where(i => i != null).ToArray();
    }

    private static (RemoteGridUserServicesConnector Connector, Grid Grid) Connector()
    {
        var grid = new Grid();
        var connector = new RemoteGridUserServicesConnector();
        typeof(RemoteGridUserServicesConnector)
            .GetField("m_RemoteConnector", BindingFlags.Instance | BindingFlags.NonPublic)!
            .SetValue(connector, grid);
        return (connector, grid);
    }

    [Fact]
    public void ANewUsersFirstPositionIsWrittenAndThenSeen()
    {
        var (c, grid) = Connector();
        string user = UUID.Random().ToString();
        UUID region = UUID.Random();

        Assert.Null(c.GetGridUserInfo(user));   // never logged in: no row

        Assert.True(c.SetLastPosition(user, UUID.Zero, region, new Vector3(1, 2, 3), Vector3.UnitX));
        Assert.Equal(region, grid.Rows[user].LastRegionID);   // written to the grid

        // within the 30 s, the row the write made is seen, not the earlier "no row"
        GridUserInfo info = c.GetGridUserInfo(user);
        Assert.NotNull(info);
        Assert.Equal(region, info.LastRegionID);
        Assert.Equal(new Vector3(1, 2, 3), info.LastPosition);
    }

    [Fact]
    public void ANewUsersFirstHomeIsWrittenAndThenSeen()
    {
        var (c, grid) = Connector();
        string user = UUID.Random().ToString();
        UUID home = UUID.Random();

        Assert.Null(c.GetGridUserInfo(user));

        Assert.True(c.SetHome(user, home, new Vector3(4, 5, 6), Vector3.UnitY));
        Assert.Equal(home, grid.Rows[user].HomeRegionID);

        GridUserInfo info = c.GetGridUserInfo(user);
        Assert.NotNull(info);
        Assert.Equal(home, info.HomeRegionID);
    }

    [Fact]
    public void SeveralNewUsersArrivingAtOnceAreAllWritten()
    {
        var (c, grid) = Connector();
        string[] users = Enumerable.Range(0, 16).Select(_ => UUID.Random().ToString()).ToArray();
        UUID region = UUID.Random();

        // a lookup (another module asking) then the root arrival's position, for each at the same moment
        System.Threading.Tasks.Parallel.ForEach(users, user =>
        {
            c.GetGridUserInfo(user);
            Assert.True(c.SetLastPosition(user, UUID.Zero, region, Vector3.One, Vector3.UnitX));
        });

        Assert.All(users, u => Assert.Equal(region, grid.Rows[u].LastRegionID));
        Assert.All(users, u => Assert.Equal(region, c.GetGridUserInfo(u).LastRegionID));
    }

    [Fact]
    public void AKnownUsersAnswerIsStillKeptAndUpdated()
    {
        var (c, grid) = Connector();
        string user = UUID.Random().ToString();
        grid.SetLastPosition(user, UUID.Zero, UUID.Random(), Vector3.Zero, Vector3.UnitX);

        Assert.NotNull(c.GetGridUserInfo(user));
        int lookups = grid.Lookups;
        UUID region = UUID.Random();
        Assert.True(c.SetLastPosition(user, UUID.Zero, region, Vector3.One, Vector3.UnitX));

        // the answer kept is updated in place; the grid is not asked again
        Assert.Equal(region, c.GetGridUserInfo(user).LastRegionID);
        Assert.Equal(lookups, grid.Lookups);
    }
}
