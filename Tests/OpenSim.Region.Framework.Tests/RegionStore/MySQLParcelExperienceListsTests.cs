/* Copyright (c) 2026 Legion Builds
 *
 * This Source Code Form is subject to the terms of the
 * Mozilla Public License, v. 2.0. If a copy of the MPL was not distributed
 * with this file, You can obtain one at http://mozilla.org/MPL/2.0/.
 */

using System;
using System.Collections.Generic;
using MySqlConnector;
using OpenMetaverse;
using OpenSim.Data.MySQL;
using OpenSim.Framework;
using OpenSim.Region.CoreModules.World.Land;
using OpenSim.Region.Framework.Scenes;
using OpenSim.Region.Framework.Scenes.Tests;
using OpenSim.Tests.Common;
using Xunit;

namespace OpenSim.Region.Framework.RegionStore.Tests;

/// <summary>
/// Parcel experience lists persist in the MySQL region store as landaccesslist rows with Flags 8
/// (allowed) and 16 (blocked); LoadLandObjects splits them back out of ParcelAccessList.
/// Opt-in (OPENSIM_TEST_MYSQL): each test gets a new database, dropped when it ends.
/// </summary>
public class MySQLParcelExperienceListsTests : IDisposable
{
    private readonly List<Action> m_cleanup = new();

    public void Dispose()
    {
        for (int i = m_cleanup.Count - 1; i >= 0; i--)
        {
            try { m_cleanup[i](); } catch { /* best effort */ }
        }
        m_cleanup.Clear();
    }

    [MySQLServerFact]
    public void StoreLandObject_ParcelExperienceLists_RoundTrip()
    {
        string conn = NewMySQLDatabase();
        TestScene scene = new SceneHelpers().SetupScene();
        UUID regionID = scene.RegionInfo.RegionID;
        UUID allowed1 = UUID.Random(), allowed2 = UUID.Random(), blocked = UUID.Random(), avatar = UUID.Random();
        LandData parcel = new LandData
        {
            GlobalID = UUID.Random(), Name = "parcel",
            AllowedExperiences = new[] { allowed1, allowed2 },
            BlockedExperiences = new[] { blocked }
        };
        parcel.ParcelAccessList.Add(new LandAccessEntry { AgentID = avatar, Flags = AccessList.Access });
        new MySQLSimulationData(conn).StoreLandObject(new LandObject(parcel, scene));

        LandData loaded = Assert.Single(new MySQLSimulationData(conn).LoadLandObjects(regionID));

        Assert.Equal(new[] { allowed1, allowed2 }, loaded.AllowedExperiences);
        Assert.Equal(new[] { blocked }, loaded.BlockedExperiences);
        LandAccessEntry access = Assert.Single(loaded.ParcelAccessList);
        Assert.Equal(avatar, access.AgentID);
        Assert.Equal(AccessList.Access, access.Flags);
    }

    [MySQLServerFact]
    public void StoreLandObject_ClearedLists_RemoveExperienceRows()
    {
        string conn = NewMySQLDatabase();
        TestScene scene = new SceneHelpers().SetupScene();
        UUID regionID = scene.RegionInfo.RegionID;
        LandData parcel = new LandData
        {
            GlobalID = UUID.Random(), Name = "parcel",
            AllowedExperiences = new[] { UUID.Random() },
            BlockedExperiences = new[] { UUID.Random() }
        };
        MySQLSimulationData store = new MySQLSimulationData(conn);
        store.StoreLandObject(new LandObject(parcel, scene));

        parcel.AllowedExperiences = Array.Empty<UUID>();
        parcel.BlockedExperiences = Array.Empty<UUID>();
        store.StoreLandObject(new LandObject(parcel, scene));

        LandData loaded = Assert.Single(new MySQLSimulationData(conn).LoadLandObjects(regionID));
        Assert.Empty(loaded.AllowedExperiences);
        Assert.Empty(loaded.BlockedExperiences);
        Assert.Empty(loaded.ParcelAccessList);
    }

    private string NewMySQLDatabase()
    {
        string server = Environment.GetEnvironmentVariable(MySQLServerFactAttribute.EnvVar);
        string name = "parcelexp_" + Guid.NewGuid().ToString("N");
        string admin = new MySqlConnectionStringBuilder(server) { Database = "", Pooling = false }.ConnectionString;
        string conn = new MySqlConnectionStringBuilder(server) { Database = name }.ConnectionString;

        Admin(admin, $"CREATE DATABASE `{name}`");
        m_cleanup.Add(() =>
        {
            using (MySqlConnection c = new MySqlConnection(conn))
                MySqlConnection.ClearPool(c);
            Admin(admin, $"DROP DATABASE IF EXISTS `{name}`");
        });
        return conn;
    }

    private static void Admin(string conn, string sql)
    {
        using MySqlConnection c = new MySqlConnection(conn);
        c.Open();
        using MySqlCommand cmd = new MySqlCommand(sql, c);
        cmd.ExecuteNonQuery();
    }
}
