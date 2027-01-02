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
using Npgsql;
using OpenMetaverse;
using OpenSim.Data.PGSQL;
using OpenSim.Framework;
using OpenSim.Region.Framework.Scenes;
using OpenSim.Region.Framework.Scenes.Tests;
using OpenSim.Tests.Common;
using Xunit;

namespace OpenSim.Region.Framework.RegionStore.Tests;

/// <summary>
/// The PostgreSQL region store replaces a region's terrain, baked terrain and environment by deleting the stored row
/// and inserting the new one. The delete and the insert ran on two connections, so an insert that failed after the
/// delete left the region with no row at all. Now both run in one transaction, and a failed insert leaves the stored
/// row as it was.
///
/// The insert is made to fail with a test-only trigger, created after the first store, that refuses every insert into
/// the table.
///
/// Opt-in (OPENSIM_TEST_PGSQL): each test gets a new database, dropped when it ends. No process-wide state.
/// </summary>
public class PGSQLStoreTransactionTests : IDisposable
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

    [PGSQLServerFact]
    public void StoreTerrain_InsertFails_KeepsTheStoredTerrain()
    {
        string conn = NewPGSQLDatabase();
        UUID regionID = UUID.Random();
        PGSQLSimulationData store = new PGSQLSimulationData(conn);
        store.StoreTerrain(Terrain(21f), regionID);
        RefuseInserts(conn, "terrain");

        Assert.ThrowsAny<Exception>(() => store.StoreTerrain(Terrain(42f), regionID));

        TerrainData loaded = store.LoadTerrain(regionID, 256, 256, 256);
        Assert.True(loaded != null, "the region has no terrain row after a failed store");
        Assert.Equal(21f, loaded[10, 20], 3);
    }

    [PGSQLServerFact]
    public void StoreBakedTerrain_InsertFails_KeepsTheStoredTerrain()
    {
        string conn = NewPGSQLDatabase();
        UUID regionID = UUID.Random();
        PGSQLSimulationData store = new PGSQLSimulationData(conn);
        store.StoreBakedTerrain(Terrain(21f), regionID);
        RefuseInserts(conn, "bakedterrain");

        Assert.ThrowsAny<Exception>(() => store.StoreBakedTerrain(Terrain(42f), regionID));

        TerrainData loaded = store.LoadBakedTerrain(regionID, 256, 256, 256);
        Assert.True(loaded != null, "the region has no baked terrain row after a failed store");
        Assert.Equal(21f, loaded[10, 20], 3);
    }

    [PGSQLServerFact]
    public void StoreRegionEnvironmentSettings_InsertFails_KeepsTheStoredSettings()
    {
        string conn = NewPGSQLDatabase();
        UUID regionID = UUID.Random();
        PGSQLSimulationData store = new PGSQLSimulationData(conn);
        store.StoreRegionEnvironmentSettings(regionID, "<llsd><string>first</string></llsd>");
        RefuseInserts(conn, "regionenvironment");

        Assert.ThrowsAny<Exception>(() => store.StoreRegionEnvironmentSettings(regionID, "<llsd><string>second</string></llsd>"));

        Assert.Equal("<llsd><string>first</string></llsd>", store.LoadRegionEnvironmentSettings(regionID));
    }

    /// <summary>
    /// An object that is not stored is reported to the scene, which keeps it as still to be saved. The store wrote the
    /// error to the log and returned as if the object had been stored.
    /// </summary>
    [PGSQLServerFact]
    public void StoreObject_InsertFails_IsReported_AndStoresNoPartOfTheObject()
    {
        string conn = NewPGSQLDatabase();
        UUID regionID = UUID.Random();
        PGSQLSimulationData store = new PGSQLSimulationData(conn);
        SceneObjectGroup sog = new SceneObjectGroup(SceneHelpers.CreateSceneObjectPart("part", UUID.Random(), UUID.Random()));
        RefuseInserts(conn, "primshapes");

        PostgresException e = Assert.Throws<PostgresException>(() => store.StoreObject(sog, regionID));
        Assert.Equal("test trigger refuses the insert", e.MessageText);

        Assert.Empty(store.LoadObjects(regionID));
    }

    private static TerrainData Terrain(float height)
    {
        TerrainData terrain = new TerrainData(256, 256, 256);
        for (int x = 0; x < 256; x++)
            for (int y = 0; y < 256; y++)
                terrain[x, y] = height;
        return terrain;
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
        string name = "storetx_" + Guid.NewGuid().ToString("N");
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
