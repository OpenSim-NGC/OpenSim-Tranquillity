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
using System.Data.SQLite;
using System.Linq;
using MySqlConnector;
using Npgsql;
using OpenMetaverse;
using OpenSim.Data.MySQL;
using OpenSim.Data.PGSQL;
using OpenSim.Data.SQLite;
using OpenSim.Framework;
using OpenSim.Region.Framework.Interfaces;
using OpenSim.Region.Framework.Scenes;
using OpenSim.Region.Framework.Scenes.Tests;
using OpenSim.Tests.Common;
using Xunit;

namespace OpenSim.Region.Framework.RegionStore.Tests;

/// <summary>
/// How the three region stores load prims whose scene group id names no stored root.
///
/// A linkset whose root row is gone (no row has the group's id): PostgreSQL gave its first part the group's id,
/// which left that part's stored row behind, so the next save added a row and the next load had one prim more;
/// MySQL and SQLite left the whole linkset out. Now every store makes the first part, in link order, the root
/// under its own id, and numbers the parts from it. Its items load, and after a save the linkset loads the same.
///
/// A linkset whose root row is there but cannot be read is still left out, so that it is not split in two.
///
/// A zero scene group id: PostgreSQL threw out of the load (the zero id sorts first and matched the loader's
/// starting group id, so the prim went to no group) and the region got no objects. Now every store leaves that
/// prim out and loads the rest.
///
/// SQLite runs on a throwaway in-memory database. MySQL and PostgreSQL are opt-in (OPENSIM_TEST_MYSQL,
/// OPENSIM_TEST_PGSQL): each test gets a new database, dropped when it ends. No process-wide state.
/// </summary>
public class SceneGroupIdLoadTests : OpenSimTestCase
{
    private static readonly UUID s_owner = new UUID("3f1c9a7e-52d4-4b80-8e6a-0d4b7c2e9f15");

    private readonly List<Action> m_cleanup = new();

    static SceneGroupIdLoadTests()
    {
        // The System.Data.SQLite native provider must be resolvable before the first use.
        if (Util.IsWindows())
            Util.LoadArchSpecificWindowsDll("sqlite3.dll");
    }

    public override void Dispose()
    {
        for (int i = m_cleanup.Count - 1; i >= 0; i--)
        {
            try { m_cleanup[i](); } catch { /* best effort */ }
        }
        m_cleanup.Clear();
        base.Dispose();
    }

    /// <summary>A store kind: how to open a store on the test's database, and run one statement on one prim.</summary>
    private sealed class Backend
    {
        public Func<ISimulationDataStore> Open;
        public Action<string, UUID> Exec; // a statement with @id, the prim id it names
        public string Quote(string column) => Quoted ? "\"" + column + "\"" : column;
        public bool Quoted;
    }

    [Fact]
    public void SQLite_LinksetWithNoStoredRoot_LoadsFromItsFirstPart_AndASaveKeepsIt() =>
        LinksetWithNoStoredRoot_LoadsFromItsFirstPart_AndASaveKeepsIt(SQLite());

    [MySQLServerFact]
    public void MySQL_LinksetWithNoStoredRoot_LoadsFromItsFirstPart_AndASaveKeepsIt() =>
        LinksetWithNoStoredRoot_LoadsFromItsFirstPart_AndASaveKeepsIt(MySQL());

    [PGSQLServerFact]
    public void PGSQL_LinksetWithNoStoredRoot_LoadsFromItsFirstPart_AndASaveKeepsIt() =>
        LinksetWithNoStoredRoot_LoadsFromItsFirstPart_AndASaveKeepsIt(PGSQL());

    [Fact]
    public void SQLite_PrimWithZeroSceneGroupId_IsLeftOut_RestOfRegionLoads() =>
        PrimWithZeroSceneGroupId_IsLeftOut_RestOfRegionLoads(SQLite());

    [MySQLServerFact]
    public void MySQL_PrimWithZeroSceneGroupId_IsLeftOut_RestOfRegionLoads() =>
        PrimWithZeroSceneGroupId_IsLeftOut_RestOfRegionLoads(MySQL());

    [PGSQLServerFact]
    public void PGSQL_PrimWithZeroSceneGroupId_IsLeftOut_RestOfRegionLoads() =>
        PrimWithZeroSceneGroupId_IsLeftOut_RestOfRegionLoads(PGSQL());

    [Fact]
    public void SQLite_LinksetWhoseRootCannotBeRead_IsLeftOut_NoPartIsMadeTheRoot()
    {
        Backend db = SQLite();
        UUID regionID = UUID.Random();
        SceneObjectGroup linkset = Linkset("badroot", 3);
        SceneObjectGroup good = Linkset("good", 1);
        ISimulationDataStore store = db.Open();
        store.StoreObject(linkset, regionID);
        store.StoreObject(good, regionID);

        // The root row is there but cannot be read: buildPrim converts the creation date with Convert.ToInt32.
        db.Exec("UPDATE prims SET CreationDate = NULL WHERE UUID = @id", linkset.UUID);

        SceneObjectGroup loaded = Assert.Single(db.Open().LoadObjects(regionID));
        Assert.Equal(good.UUID, loaded.UUID);
    }

    [PGSQLServerFact]
    public void PGSQL_PrimWithNullSceneGroupId_IsLeftOut_RestOfRegionLoads()
    {
        Backend db = PGSQL();
        UUID regionID = UUID.Random();
        SceneObjectGroup good = Linkset("good", 2);
        SceneObjectGroup nullRoot = Linkset("nullroot", 1);
        ISimulationDataStore store = db.Open();
        store.StoreObject(good, regionID);
        store.StoreObject(nullRoot, regionID);

        db.Exec("UPDATE prims SET \"SceneGroupID\" = NULL WHERE \"UUID\" = @id", nullRoot.UUID);

        SceneObjectGroup loaded = Assert.Single(db.Open().LoadObjects(regionID));
        Assert.Equal(good.UUID, loaded.UUID);
        Assert.Equal(2, loaded.PrimCount);
    }

    private void LinksetWithNoStoredRoot_LoadsFromItsFirstPart_AndASaveKeepsIt(Backend db)
    {
        UUID regionID = UUID.Random();
        SceneObjectGroup linkset = Linkset("rootless", 4);
        SceneObjectGroup good = Linkset("good", 1);
        SceneObjectPart lostRoot = linkset.RootPart;
        SceneObjectPart first = linkset.Parts.Single(p => p.LinkNum == 2);
        SceneObjectPart last = linkset.Parts.Single(p => p.LinkNum == 4);
        TaskInventoryItem onFirst = Item(first, "onfirst");
        TaskInventoryItem onLast = Item(last, "onlast");

        ISimulationDataStore store = db.Open();
        store.StoreObject(linkset, regionID);
        store.StoreObject(good, regionID);
        store.StorePrimInventory(first.UUID, new List<TaskInventoryItem> { onFirst });
        store.StorePrimInventory(last.UUID, new List<TaskInventoryItem> { onLast });

        // The root's row is gone; the other parts still name its id as their group.
        db.Exec("DELETE FROM prims WHERE " + db.Quote("UUID") + " = @id", lostRoot.UUID);

        List<SceneObjectGroup> loaded = db.Open().LoadObjects(regionID);
        AssertLoadedFromFirstPart(loaded, good, lostRoot, first, onFirst, onLast);

        // A save writes the new group id on every part; the next load has the same linkset, no prim more.
        ISimulationDataStore saver = db.Open();
        SceneObjectGroup fromFirst = loaded.Single(g => g.UUID == first.UUID);
        saver.StoreObject(fromFirst, regionID);
        foreach (SceneObjectPart part in fromFirst.Parts)
            saver.StorePrimInventory(part.UUID, part.Inventory.GetInventoryItems());

        AssertLoadedFromFirstPart(db.Open().LoadObjects(regionID), good, lostRoot, first, onFirst, onLast);
    }

    private static void AssertLoadedFromFirstPart(List<SceneObjectGroup> loaded, SceneObjectGroup good,
        SceneObjectPart lostRoot, SceneObjectPart first, TaskInventoryItem onFirst, TaskInventoryItem onLast)
    {
        Assert.Equal(new HashSet<UUID> { good.UUID, first.UUID }, loaded.Select(g => g.UUID).ToHashSet());
        Assert.DoesNotContain(loaded, g => g.GetPart(lostRoot.UUID) != null);

        SceneObjectGroup group = loaded.Single(g => g.UUID == first.UUID);
        Assert.Equal(first.UUID, group.RootPart.UUID);
        Assert.Equal("rootless2=1 rootless3=2 rootless4=3",
            string.Join(" ", group.Parts.OrderBy(p => p.LinkNum).Select(p => p.Name + "=" + p.LinkNum)));

        TaskInventoryItem gotFirst = group.RootPart.Inventory.GetInventoryItem(onFirst.ItemID);
        Assert.NotNull(gotFirst);
        Assert.Equal(first.UUID, gotFirst.ParentPartID);
        Assert.NotNull(group.GetPart(onLast.ParentPartID).Inventory.GetInventoryItem(onLast.ItemID));
    }

    private void PrimWithZeroSceneGroupId_IsLeftOut_RestOfRegionLoads(Backend db)
    {
        UUID regionID = UUID.Random();
        SceneObjectGroup good = Linkset("good", 3);
        SceneObjectGroup zeroChild = Linkset("zerochild", 2);
        SceneObjectGroup zeroRoot = Linkset("zeroroot", 1);
        ISimulationDataStore store = db.Open();
        foreach (SceneObjectGroup sog in new[] { good, zeroChild, zeroRoot })
            store.StoreObject(sog, regionID);

        // On PostgreSQL the zero id sorts before every other group id, so these rows come back first.
        SceneObjectPart lostChild = zeroChild.Parts.Single(p => p.LinkNum == 2);
        string setZero = "UPDATE prims SET " + db.Quote("SceneGroupID") + " = '" + UUID.Zero + "' WHERE " +
            db.Quote("UUID") + " = @id";
        db.Exec(setZero, lostChild.UUID);
        db.Exec(setZero, zeroRoot.UUID);

        List<SceneObjectGroup> loaded = db.Open().LoadObjects(regionID);

        Assert.Equal(new HashSet<UUID> { good.UUID, zeroChild.UUID }, loaded.Select(g => g.UUID).ToHashSet());
        Assert.Equal(3, loaded.Single(g => g.UUID == good.UUID).PrimCount);
        Assert.Equal(1, loaded.Single(g => g.UUID == zeroChild.UUID).PrimCount);
        Assert.DoesNotContain(loaded, g => g.GetPart(lostChild.UUID) != null);
    }

    /// <summary>A linkset named name1..nameN, with link numbers 1..N in that order, and random ids.</summary>
    private static SceneObjectGroup Linkset(string name, int parts)
    {
        SceneObjectGroup sog = new SceneObjectGroup(SceneHelpers.CreateSceneObjectPart(name + "1", UUID.Random(), s_owner));
        for (int i = 2; i <= parts; i++)
            sog.AddPart(SceneHelpers.CreateSceneObjectPart(name + i, UUID.Random(), s_owner));
        return sog;
    }

    private static TaskInventoryItem Item(SceneObjectPart part, string name)
    {
        return new TaskInventoryItem
        {
            ItemID = UUID.Random(),
            AssetID = UUID.Random(),
            ParentID = part.UUID,
            ParentPartID = part.UUID,
            OwnerID = part.OwnerID,
            LastOwnerID = part.OwnerID,
            CreatorID = part.OwnerID,
            Name = name,
            Description = name + " description",
            Type = (int)AssetType.Notecard,
            InvType = (int)InventoryType.Notecard
        };
    }

    private Backend SQLite()
    {
        string conn = "FullUri=file:scenegroupid_" + Guid.NewGuid().ToString("N") + "?mode=memory&cache=shared;";
        SQLiteConnection anchor = new SQLiteConnection(conn);
        anchor.Open();
        m_cleanup.Add(anchor.Dispose);

        return new Backend
        {
            Open = () =>
            {
                SQLiteSimulationData store = new SQLiteSimulationData(conn);
                m_cleanup.Add(store.Dispose);
                return store;
            },
            Exec = (sql, id) =>
            {
                using SQLiteCommand cmd = new SQLiteCommand(sql, anchor);
                cmd.Parameters.AddWithValue("@id", id.ToString());
                Assert.Equal(1, cmd.ExecuteNonQuery());
            }
        };
    }

    private Backend MySQL()
    {
        string server = Environment.GetEnvironmentVariable(MySQLServerFactAttribute.EnvVar);
        string name = "scenegroupid_" + Guid.NewGuid().ToString("N");
        string admin = new MySqlConnectionStringBuilder(server) { Database = "", Pooling = false }.ConnectionString;
        string conn = new MySqlConnectionStringBuilder(server) { Database = name }.ConnectionString;
        MySQLAdmin(admin, $"CREATE DATABASE `{name}`");
        m_cleanup.Add(() =>
        {
            using (MySqlConnection c = new MySqlConnection(conn))
                MySqlConnection.ClearPool(c);
            MySQLAdmin(admin, $"DROP DATABASE IF EXISTS `{name}`");
        });

        return new Backend
        {
            Open = () => new MySQLSimulationData(conn),
            Exec = (sql, id) =>
            {
                using MySqlConnection c = new MySqlConnection(conn);
                c.Open();
                using MySqlCommand cmd = new MySqlCommand(sql, c);
                cmd.Parameters.AddWithValue("@id", id.ToString());
                Assert.Equal(1, cmd.ExecuteNonQuery());
            }
        };
    }

    private Backend PGSQL()
    {
        string server = Environment.GetEnvironmentVariable(PGSQLServerFactAttribute.EnvVar);
        string name = "scenegroupid_" + Guid.NewGuid().ToString("N");
        string admin = new NpgsqlConnectionStringBuilder(server) { Database = "postgres", Pooling = false }.ConnectionString;
        string conn = new NpgsqlConnectionStringBuilder(server) { Database = name }.ConnectionString;
        PGSQLAdmin(admin, $"CREATE DATABASE \"{name}\"");
        m_cleanup.Add(() =>
        {
            using (NpgsqlConnection c = new NpgsqlConnection(conn))
                NpgsqlConnection.ClearPool(c);
            PGSQLAdmin(admin, $"DROP DATABASE IF EXISTS \"{name}\"");
        });

        return new Backend
        {
            Quoted = true,
            Open = () => new PGSQLSimulationData(conn),
            Exec = (sql, id) =>
            {
                using NpgsqlConnection c = new NpgsqlConnection(conn);
                c.Open();
                using NpgsqlCommand cmd = new NpgsqlCommand(sql, c);
                cmd.Parameters.AddWithValue("id", id.Guid);
                Assert.Equal(1, cmd.ExecuteNonQuery());
            }
        };
    }

    private static void MySQLAdmin(string conn, string sql)
    {
        using MySqlConnection c = new MySqlConnection(conn);
        c.Open();
        using MySqlCommand cmd = new MySqlCommand(sql, c);
        cmd.ExecuteNonQuery();
    }

    private static void PGSQLAdmin(string conn, string sql)
    {
        using NpgsqlConnection c = new NpgsqlConnection(conn);
        c.Open();
        using NpgsqlCommand cmd = new NpgsqlCommand(sql, c);
        cmd.ExecuteNonQuery();
    }
}
