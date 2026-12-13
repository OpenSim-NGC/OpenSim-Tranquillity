/*
 * Copyright (c) 2025, Tranquillity - OpenSimulator NGC
 * Utopia Skye LLC
 *
 * This Source Code Form is subject to the terms of the
 * Mozilla Public License, v. 2.0. If a copy of the MPL was not distributed
 * with this file, You can obtain one at http://mozilla.org/MPL/2.0/.
 */

using System;
using System.Collections.Generic;
using System.Linq;
using Npgsql;
using OpenMetaverse;
using OpenSim.Data.PGSQL;
using OpenSim.Framework;
using OpenSim.Region.CoreModules.World.Land;
using OpenSim.Region.Framework.Scenes.Tests;
using OpenSim.Tests.Common;
using Xunit;

namespace OpenSim.Region.Framework.RegionStore.Tests;

/// <summary>
/// The PostgreSQL region store saves a parcel's access and ban list and loads it back after a restart. The rows were
/// written with the access flag as an enum, which Npgsql refuses for a text parameter, and under the region's id
/// instead of the parcel's, while the load reads them by the parcel's id. So the list was lost at the next restart.
///
/// Opt-in (OPENSIM_TEST_PGSQL): each test gets a new database, dropped when it ends. No process-wide state.
/// </summary>
public class PGSQLLandAccessListTests : OpenSimTestCase
{
    private readonly List<Action> m_cleanup = new();

    public override void Dispose()
    {
        for (int i = m_cleanup.Count - 1; i >= 0; i--)
        {
            try { m_cleanup[i](); } catch { /* best effort */ }
        }
        m_cleanup.Clear();
        base.Dispose();
    }

    [PGSQLServerFact]
    public void StoreLandObject_AccessAndBanEntries_LoadAfterRestart()
    {
        string conn = NewPGSQLDatabase();
        TestScene scene = new SceneHelpers().SetupScene();
        UUID regionID = scene.RegionInfo.RegionID;
        LandData parcel = new LandData { GlobalID = UUID.Random(), Name = "parcel" };
        UUID allowed = UUID.Random();
        UUID banned = UUID.Random();
        parcel.ParcelAccessList.Add(new LandAccessEntry { AgentID = allowed, Flags = AccessList.Access, Expires = 0 });
        parcel.ParcelAccessList.Add(new LandAccessEntry { AgentID = banned, Flags = AccessList.Ban, Expires = 1700003000 });

        new PGSQLSimulationData(conn).StoreLandObject(new LandObject(parcel, scene));

        // A new store instance, as after a region restart.
        LandData loaded = Assert.Single(new PGSQLSimulationData(conn).LoadLandObjects(regionID));
        Assert.Equal(parcel.GlobalID, loaded.GlobalID);
        Assert.Equal(
            new[] { allowed + "/" + AccessList.Access + "/0", banned + "/" + AccessList.Ban + "/1700003000" }.OrderBy(e => e, StringComparer.Ordinal),
            loaded.ParcelAccessList.Select(e => e.AgentID + "/" + e.Flags + "/" + e.Expires).OrderBy(e => e, StringComparer.Ordinal));
    }

    [PGSQLServerFact]
    public void StoreLandObject_AccessInsertFails_KeepsTheStoredParcelAndList()
    {
        string conn = NewPGSQLDatabase();
        TestScene scene = new SceneHelpers().SetupScene();
        UUID regionID = scene.RegionInfo.RegionID;
        UUID allowed = UUID.Random();
        LandData parcel = new LandData { GlobalID = UUID.Random(), Name = "first" };
        parcel.ParcelAccessList.Add(new LandAccessEntry { AgentID = allowed, Flags = AccessList.Access });
        PGSQLSimulationData store = new PGSQLSimulationData(conn);
        store.StoreLandObject(new LandObject(parcel, scene));
        RefuseInserts(conn, "landaccesslist");

        parcel.Name = "second";
        Assert.ThrowsAny<Exception>(() => store.StoreLandObject(new LandObject(parcel, scene)));

        LandData loaded = Assert.Single(new PGSQLSimulationData(conn).LoadLandObjects(regionID));
        Assert.Equal("first", loaded.Name);
        LandAccessEntry entry = Assert.Single(loaded.ParcelAccessList);
        Assert.Equal(allowed, entry.AgentID);
    }

    private static void RefuseInserts(string conn, string table)
    {
        Admin(conn,
            "CREATE OR REPLACE FUNCTION test_refuse_insert() RETURNS trigger LANGUAGE plpgsql AS " +
            "$body$ BEGIN RAISE EXCEPTION 'test trigger refuses the insert'; END; $body$");
        Admin(conn,
            $"CREATE TRIGGER test_refuse_insert BEFORE INSERT ON {table} " +
            "FOR EACH ROW EXECUTE PROCEDURE test_refuse_insert()");
    }

    private string NewPGSQLDatabase()
    {
        string server = Environment.GetEnvironmentVariable(PGSQLServerFactAttribute.EnvVar);
        string name = "landaccess_" + Guid.NewGuid().ToString("N");
        string admin = new NpgsqlConnectionStringBuilder(server) { Database = "postgres", Pooling = false }.ConnectionString;
        string conn = new NpgsqlConnectionStringBuilder(server) { Database = name }.ConnectionString;

        Admin(admin, $"CREATE DATABASE \"{name}\"");
        m_cleanup.Add(() =>
        {
            using (NpgsqlConnection c = new NpgsqlConnection(conn))
                NpgsqlConnection.ClearPool(c);
            Admin(admin, $"DROP DATABASE IF EXISTS \"{name}\"");
        });
        return conn;
    }

    private static void Admin(string conn, string sql)
    {
        using NpgsqlConnection c = new NpgsqlConnection(conn);
        c.Open();
        using NpgsqlCommand cmd = new NpgsqlCommand(sql, c);
        cmd.ExecuteNonQuery();
    }
}
