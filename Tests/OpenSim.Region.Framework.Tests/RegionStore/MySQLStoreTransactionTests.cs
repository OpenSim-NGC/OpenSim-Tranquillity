/* Copyright (c) 2026 Legion Builds
 *
 * This Source Code Form is subject to the terms of the Mozilla Public
 * License, v. 2.0. If a copy of the MPL was not distributed with this
 * file, You can obtain one at https://mozilla.org/MPL/2.0/.
 */

using System;
using System.Collections.Generic;
using System.Linq;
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
/// A save in the MySQL region store is several statements: a replace per prim and per shape, or a delete followed by
/// inserts. Each statement committed by itself, so one that failed left an object half written, a prim without its
/// items or a region without its terrain. Each save call now runs in one transaction.
///
/// A statement is made to fail with a test-only trigger, created after the first store.
///
/// Opt-in (OPENSIM_TEST_MYSQL): each test gets a new database, dropped when it ends. The terrain stores run on the
/// caller's thread here (Util.FireAndForgetMethod, process-wide; this assembly does not run tests in parallel).
/// </summary>
public class MySQLStoreTransactionTests : IDisposable
{
    private readonly List<Action> m_cleanup = new();

    public MySQLStoreTransactionTests()
    {
        Util.FireAndForgetMethod = FireAndForgetMethod.RegressionTest;
    }

    public void Dispose()
    {
        Util.FireAndForgetMethod = Util.DefaultFireAndForgetMethod;
        for (int i = m_cleanup.Count - 1; i >= 0; i--)
        {
            try { m_cleanup[i](); } catch { /* best effort */ }
        }
        m_cleanup.Clear();
    }

    [MySQLServerFact]
    public void StoreObject_LinksetRoundTrips()
    {
        string conn = NewMySQLDatabase();
        UUID regionID = UUID.Random();
        MySQLSimulationData store = new MySQLSimulationData(conn);
        SceneObjectGroup sog = SceneHelpers.CreateSceneObject(5, UUID.Random());

        store.StoreObject(sog, regionID);

        SceneObjectGroup loaded = Assert.Single(new MySQLSimulationData(conn).LoadObjects(regionID));
        Assert.Equal(5, loaded.PrimCount);
        Assert.Equal(sog.UUID, loaded.UUID);
        Assert.Equal(Names(sog), Names(loaded));
    }

    [MySQLServerFact]
    public void StoreObject_StatementFails_KeepsTheStoredLinkset()
    {
        string conn = NewMySQLDatabase();
        UUID regionID = UUID.Random();
        MySQLSimulationData store = new MySQLSimulationData(conn);
        SceneObjectGroup sog = SceneHelpers.CreateSceneObject(3, UUID.Random());
        store.StoreObject(sog, regionID);
        string[] stored = Names(sog);
        Refuse(conn, "INSERT", "primshapes");
        foreach (SceneObjectPart part in sog.Parts)
            part.Name = "changed " + part.Name;

        Assert.ThrowsAny<MySqlException>(() => store.StoreObject(sog, regionID));

        SceneObjectGroup loaded = Assert.Single(new MySQLSimulationData(conn).LoadObjects(regionID));
        Assert.Equal(stored, Names(loaded));
    }

    [MySQLServerFact]
    public void StorePrimInventory_InsertFails_KeepsTheStoredItems()
    {
        string conn = NewMySQLDatabase();
        UUID regionID = UUID.Random();
        MySQLSimulationData store = new MySQLSimulationData(conn);
        SceneObjectGroup sog = SceneHelpers.CreateSceneObject(1, UUID.Random());
        SceneObjectPart root = sog.RootPart;
        TaskInventoryItem item = Item(root, "first");
        store.StoreObject(sog, regionID);
        store.StorePrimInventory(root.UUID, new List<TaskInventoryItem> { item });
        Refuse(conn, "INSERT", "primitems");

        Assert.ThrowsAny<MySqlException>(() =>
            store.StorePrimInventory(root.UUID, new List<TaskInventoryItem> { Item(root, "second") }));

        SceneObjectPart loaded = Assert.Single(new MySQLSimulationData(conn).LoadObjects(regionID)).RootPart;
        Assert.NotNull(loaded.Inventory.GetInventoryItem(item.ItemID));
    }

    [MySQLServerFact]
    public void StorePrimInventory_NoItems_RemovesTheStoredItems()
    {
        string conn = NewMySQLDatabase();
        UUID regionID = UUID.Random();
        MySQLSimulationData store = new MySQLSimulationData(conn);
        SceneObjectGroup sog = SceneHelpers.CreateSceneObject(1, UUID.Random());
        SceneObjectPart root = sog.RootPart;
        TaskInventoryItem item = Item(root, "first");
        store.StoreObject(sog, regionID);
        store.StorePrimInventory(root.UUID, new List<TaskInventoryItem> { item });

        store.StorePrimInventory(root.UUID, new List<TaskInventoryItem>());

        SceneObjectPart loaded = Assert.Single(new MySQLSimulationData(conn).LoadObjects(regionID)).RootPart;
        Assert.Null(loaded.Inventory.GetInventoryItem(item.ItemID));
    }

    [MySQLServerFact]
    public void RemoveObject_DeleteFails_KeepsTheStoredObject()
    {
        string conn = NewMySQLDatabase();
        UUID regionID = UUID.Random();
        MySQLSimulationData store = new MySQLSimulationData(conn);
        SceneObjectGroup sog = SceneHelpers.CreateSceneObject(3, UUID.Random());
        store.StoreObject(sog, regionID);
        Refuse(conn, "DELETE", "primshapes");

        Assert.ThrowsAny<MySqlException>(() => store.RemoveObject(sog.UUID, regionID));

        SceneObjectGroup loaded = Assert.Single(new MySQLSimulationData(conn).LoadObjects(regionID));
        Assert.Equal(3, loaded.PrimCount);
    }

    [MySQLServerFact]
    public void StoreTerrain_InsertFails_KeepsTheStoredTerrain()
    {
        string conn = NewMySQLDatabase();
        UUID regionID = UUID.Random();
        MySQLSimulationData store = new MySQLSimulationData(conn);
        store.StoreTerrain(Terrain(21f), regionID);
        Refuse(conn, "INSERT", "terrain");

        // The terrain stores log a failure and do not throw.
        store.StoreTerrain(Terrain(42f), regionID);

        TerrainData loaded = store.LoadTerrain(regionID, 256, 256, 256);
        Assert.True(loaded != null, "the region has no terrain row after a failed store");
        Assert.Equal(21f, loaded[10, 20], 3);
    }

    [MySQLServerFact]
    public void StoreBakedTerrain_InsertFails_KeepsTheStoredTerrain()
    {
        string conn = NewMySQLDatabase();
        UUID regionID = UUID.Random();
        MySQLSimulationData store = new MySQLSimulationData(conn);
        store.StoreBakedTerrain(Terrain(21f), regionID);
        Refuse(conn, "INSERT", "bakedterrain");

        store.StoreBakedTerrain(Terrain(42f), regionID);

        TerrainData loaded = store.LoadBakedTerrain(regionID, 256, 256, 256);
        Assert.True(loaded != null, "the region has no baked terrain row after a failed store");
        Assert.Equal(21f, loaded[10, 20], 3);
    }

    [MySQLServerFact]
    public void StoreLandObject_AccessListInsertFails_KeepsTheStoredParcel()
    {
        string conn = NewMySQLDatabase();
        TestScene scene = new SceneHelpers().SetupScene();
        UUID regionID = scene.RegionInfo.RegionID;
        MySQLSimulationData store = new MySQLSimulationData(conn);
        LandData parcel = new LandData { GlobalID = UUID.Random(), Name = "first" };
        UUID avatar = UUID.Random();
        parcel.ParcelAccessList.Add(new LandAccessEntry { AgentID = avatar, Flags = AccessList.Access });
        LandObject land = new LandObject(parcel, scene);
        store.StoreLandObject(land);
        Refuse(conn, "INSERT", "landaccesslist");
        land.LandData.Name = "second";

        Assert.ThrowsAny<MySqlException>(() => store.StoreLandObject(land));

        LandData loaded = Assert.Single(new MySQLSimulationData(conn).LoadLandObjects(regionID));
        Assert.Equal("first", loaded.Name);
        Assert.Equal(avatar, Assert.Single(loaded.ParcelAccessList).AgentID);
    }

    private static string[] Names(SceneObjectGroup sog) =>
        sog.Parts.Select(p => p.Name).OrderBy(n => n, StringComparer.Ordinal).ToArray();

    private static TaskInventoryItem Item(SceneObjectPart part, string name) => new TaskInventoryItem
    {
        ItemID = UUID.Random(),
        AssetID = UUID.Random(),
        ParentID = part.UUID,
        ParentPartID = part.UUID,
        OwnerID = part.OwnerID,
        CreatorID = part.OwnerID,
        Name = name,
        Type = (int)AssetType.Notecard,
        InvType = (int)InventoryType.Notecard
    };

    private static TerrainData Terrain(float height)
    {
        TerrainData terrain = new TerrainData(256, 256, 256);
        for (int x = 0; x < 256; x++)
            for (int y = 0; y < 256; y++)
                terrain[x, y] = height;
        return terrain;
    }

    private static void Refuse(string conn, string operation, string table)
    {
        Admin(conn,
            $"CREATE TRIGGER test_refuse BEFORE {operation} ON `{table}` FOR EACH ROW " +
            "SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT = 'test trigger refuses the statement'");
    }

    /// <summary>Creates a new database on the MySQL or MariaDB server and returns its connection string.</summary>
    private string NewMySQLDatabase()
    {
        string server = Environment.GetEnvironmentVariable(MySQLServerFactAttribute.EnvVar);
        string name = "storetx_" + Guid.NewGuid().ToString("N");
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
