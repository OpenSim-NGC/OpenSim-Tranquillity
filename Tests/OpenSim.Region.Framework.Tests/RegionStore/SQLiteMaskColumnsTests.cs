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
using OpenMetaverse;
using OpenSim.Data.SQLite;
using OpenSim.Framework;
using OpenSim.Region.Framework.Scenes;
using OpenSim.Tests.Common;
using Xunit;

namespace OpenSim.Region.Framework.RegionStore.Tests;

/// <summary>
/// The SQLite region store keeps a prim's five permission masks in INTEGER columns, which hold any 64-bit value. The
/// store's in-memory copy of the prims table typed those columns Int32, while the masks are uint, so a mask with bit
/// 31 set could not be put into the row: the DataTable refused it and the whole object failed to store. Task items
/// already typed their permission columns UInt32.
///
/// SQLite runs against a throwaway in-memory database per test (shared cache, kept alive by an anchor connection,
/// so that a second store instance reads what the first one wrote, as a region restart does). No files are written.
/// </summary>
public class SQLiteMaskColumnsTests : OpenSimTestCase
{
    private const uint HighBit = 0x80000000;

    private static readonly UUID s_region = new UUID("4b8e2f17-93c6-4d05-a1e8-6f2c90d7b354");
    private static readonly UUID s_owner = new UUID("c71d0e94-2a6f-4b38-8e15-d93a4f60b2c7");

    private readonly List<IDisposable> m_disposables = new();
    private readonly List<SQLiteSimulationData> m_stores = new();

    static SQLiteMaskColumnsTests()
    {
        // The System.Data.SQLite native provider must be resolvable before the first use.
        if (Util.IsWindows())
            Util.LoadArchSpecificWindowsDll("sqlite3.dll");
    }

    public override void Dispose()
    {
        foreach (SQLiteSimulationData store in m_stores)
        {
            try { store.Dispose(); } catch { /* best effort */ }
        }
        m_stores.Clear();
        for (int i = m_disposables.Count - 1; i >= 0; i--)
        {
            try { m_disposables[i].Dispose(); } catch { /* best effort */ }
        }
        m_disposables.Clear();
        base.Dispose();
    }

    private string NewMemoryDatabase()
    {
        string conn = "FullUri=file:masks_" + Guid.NewGuid().ToString("N") + "?mode=memory&cache=shared;";
        SQLiteConnection anchor = new SQLiteConnection(conn);
        anchor.Open();
        m_disposables.Add(anchor);
        return conn;
    }

    private SQLiteSimulationData NewStore(string conn)
    {
        SQLiteSimulationData store = new SQLiteSimulationData(conn);
        m_stores.Add(store);
        return store;
    }

    private static void SetMasks(SceneObjectPart part, uint owner, uint next, uint group, uint everyone, uint base_)
    {
        part.OwnerMask = owner;
        part.NextOwnerMask = next;
        part.GroupMask = group;
        part.EveryoneMask = everyone;
        part.BaseMask = base_;
    }

    private static string Masks(SceneObjectPart part) =>
        $"owner {part.OwnerMask:X8} next {part.NextOwnerMask:X8} group {part.GroupMask:X8} " +
        $"everyone {part.EveryoneMask:X8} base {part.BaseMask:X8}";

    [Fact]
    public void StoreObject_MasksWithBit31Set_ReadBackAsStored()
    {
        string conn = NewMemoryDatabase();
        SceneObjectGroup sog = SceneHelpers.CreateSceneObject(1, s_owner, "masks", 0x41);
        SetMasks(sog.RootPart, uint.MaxValue, HighBit | 0x2000, HighBit, HighBit | 1, uint.MaxValue);
        string expected = Masks(sog.RootPart);

        NewStore(conn).StoreObject(sog, s_region);

        SceneObjectGroup loaded = Assert.Single(NewStore(conn).LoadObjects(s_region));
        Assert.Equal(expected, Masks(loaded.RootPart));

        // The column keeps the mask as an integer, as the migrations declare it: no migration is needed.
        using SQLiteConnection c = new SQLiteConnection(conn);
        c.Open();
        using SQLiteCommand cmd = new SQLiteCommand("SELECT typeof(OwnerMask) || ' ' || OwnerMask FROM prims WHERE UUID = @id", c);
        cmd.Parameters.AddWithValue("@id", sog.RootPart.UUID.ToString());
        Assert.Equal("integer 4294967295", cmd.ExecuteScalar());
    }

    [Fact]
    public void StoreObject_PrimStoredWithLowMasks_ReadsBackAndTakesHighMasks()
    {
        // A row written before the change: masks below bit 31, the only ones that could be stored.
        string conn = NewMemoryDatabase();
        SceneObjectGroup sog = SceneHelpers.CreateSceneObject(1, s_owner, "upgrade", 0x42);
        SetMasks(sog.RootPart, 0x7FFFFFFF, 0x0008E000, 0, 0x00080000, 0x7FFFFFFF);
        string low = Masks(sog.RootPart);
        NewStore(conn).StoreObject(sog, s_region);

        SceneObjectGroup loaded = Assert.Single(NewStore(conn).LoadObjects(s_region));
        Assert.Equal(low, Masks(loaded.RootPart));

        SetMasks(loaded.RootPart, uint.MaxValue, HighBit, HighBit, HighBit, uint.MaxValue);
        string high = Masks(loaded.RootPart);
        NewStore(conn).StoreObject(loaded, s_region);

        SceneObjectGroup reloaded = Assert.Single(NewStore(conn).LoadObjects(s_region));
        Assert.Equal(high, Masks(reloaded.RootPart));
    }

    [Fact]
    public void StorePrimInventory_PermissionsWithBit31Set_ReadBackAsStored()
    {
        string conn = NewMemoryDatabase();
        SceneObjectGroup sog = SceneHelpers.CreateSceneObject(1, s_owner, "items", 0x43);
        SceneObjectPart part = sog.RootPart;
        TaskInventoryItem item = new TaskInventoryItem
        {
            ItemID = UUID.Random(),
            AssetID = UUID.Random(),
            ParentID = part.UUID,
            ParentPartID = part.UUID,
            OwnerID = s_owner,
            LastOwnerID = s_owner,
            CreatorID = s_owner,
            Name = "note",
            Type = (int)AssetType.Notecard,
            InvType = (int)InventoryType.Notecard,
            BasePermissions = uint.MaxValue,
            CurrentPermissions = HighBit | 0x2000,
            NextPermissions = HighBit,
            EveryonePermissions = HighBit | 1,
            GroupPermissions = HighBit | 2,
        };
        SQLiteSimulationData store = NewStore(conn);
        store.StoreObject(sog, s_region);

        store.StorePrimInventory(sog.RootPart.UUID, new[] { item });

        SceneObjectGroup loaded = Assert.Single(NewStore(conn).LoadObjects(s_region));
        TaskInventoryItem read = loaded.RootPart.Inventory.GetInventoryItem(item.ItemID);
        Assert.NotNull(read);
        Assert.Equal(
            (uint.MaxValue, HighBit | 0x2000, HighBit, HighBit | 1, HighBit | 2),
            (read.BasePermissions, read.CurrentPermissions, read.NextPermissions, read.EveryonePermissions,
                read.GroupPermissions));
    }
}
