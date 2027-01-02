/*
 * Copyright (c) 2026 Legion Builds
 *
 * This Source Code Form is subject to the terms of the
 * Mozilla Public License, v. 2.0. If a copy of the MPL was not distributed
 * with this file, You can obtain one at http://mozilla.org/MPL/2.0/.
 */

using System;
using System.Collections.Generic;
using System.Data.SQLite;
using System.Linq;
using OpenMetaverse;
using OpenSim.Data.SQLite;
using OpenSim.Framework;
using OpenSim.Region.CoreModules.World.Land;
using OpenSim.Region.Framework.Scenes;
using OpenSim.Tests.Common;
using Xunit;

namespace OpenSim.Region.Framework.RegionStore.Tests;

/// <summary>
/// Parcel experience lists (LandData.AllowedExperiences / BlockedExperiences) have no table of their own:
/// they persist as landaccesslist rows with Flags 8 (allowed) and 16 (blocked), the encoding the viewer
/// uses, and LoadLandObjects splits them back out instead of returning them as ParcelAccessList entries.
/// </summary>
public class SQLiteParcelExperienceListsTests : OpenSimTestCase
{
    private readonly List<IDisposable> m_disposables = new();
    private readonly List<SQLiteSimulationData> m_stores = new();
    private SQLiteConnection m_anchor;

    static SQLiteParcelExperienceListsTests()
    {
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
        string conn = "FullUri=file:parcelexp_" + Guid.NewGuid().ToString("N") + "?mode=memory&cache=shared;";
        m_anchor = new SQLiteConnection(conn);
        m_anchor.Open();
        m_disposables.Add(m_anchor);
        return conn;
    }

    private SQLiteSimulationData NewStore(string conn)
    {
        SQLiteSimulationData store = new SQLiteSimulationData(conn);
        m_stores.Add(store);
        return store;
    }

    private long RowCount(UUID parcelID, uint flags)
    {
        using SQLiteCommand cmd = new SQLiteCommand(
            "SELECT count(*) FROM landaccesslist WHERE LandUUID = @land AND Flags = @flags", m_anchor);
        cmd.Parameters.AddWithValue("@land", parcelID.ToString());
        cmd.Parameters.AddWithValue("@flags", flags);
        return (long)cmd.ExecuteScalar();
    }

    [Fact]
    public void StoreLandObject_ParcelExperienceLists_RoundTrip()
    {
        string conn = NewMemoryDatabase();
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
        NewStore(conn).StoreLandObject(new LandObject(parcel, scene));

        LandData loaded = Assert.Single(NewStore(conn).LoadLandObjects(regionID));

        Assert.Equal(new[] { allowed1, allowed2 }, loaded.AllowedExperiences);
        Assert.Equal(new[] { blocked }, loaded.BlockedExperiences);
        LandAccessEntry access = Assert.Single(loaded.ParcelAccessList);
        Assert.Equal(avatar, access.AgentID);
        Assert.Equal(AccessList.Access, access.Flags);
    }

    [Fact]
    public void StoreLandObject_ClearedLists_RemoveExperienceRows()
    {
        string conn = NewMemoryDatabase();
        TestScene scene = new SceneHelpers().SetupScene();
        UUID regionID = scene.RegionInfo.RegionID;
        LandData parcel = new LandData
        {
            GlobalID = UUID.Random(), Name = "parcel",
            AllowedExperiences = new[] { UUID.Random() },
            BlockedExperiences = new[] { UUID.Random() }
        };
        SQLiteSimulationData store = NewStore(conn);
        store.StoreLandObject(new LandObject(parcel, scene));
        Assert.Equal(1, RowCount(parcel.GlobalID, 8u));
        Assert.Equal(1, RowCount(parcel.GlobalID, 0x10u));

        parcel.AllowedExperiences = Array.Empty<UUID>();
        parcel.BlockedExperiences = Array.Empty<UUID>();
        store.StoreLandObject(new LandObject(parcel, scene));

        LandData loaded = Assert.Single(NewStore(conn).LoadLandObjects(regionID));
        Assert.Empty(loaded.AllowedExperiences);
        Assert.Empty(loaded.BlockedExperiences);
        Assert.Equal(0, RowCount(parcel.GlobalID, 8u));
        Assert.Equal(0, RowCount(parcel.GlobalID, 0x10u));
    }

    [Fact]
    public void StoreLandObject_DuplicateAndZeroEntries_StoredOnce()
    {
        string conn = NewMemoryDatabase();
        TestScene scene = new SceneHelpers().SetupScene();
        UUID experience = UUID.Random();
        LandData parcel = new LandData
        {
            GlobalID = UUID.Random(), Name = "parcel",
            AllowedExperiences = new[] { experience, experience, UUID.Zero }
        };
        NewStore(conn).StoreLandObject(new LandObject(parcel, scene));

        Assert.Equal(1, RowCount(parcel.GlobalID, 8u));
        LandData loaded = Assert.Single(NewStore(conn).LoadLandObjects(scene.RegionInfo.RegionID));
        Assert.Equal(new[] { experience }, loaded.AllowedExperiences);
    }

    [Fact]
    public void LoadLandObjects_LegacyFlagRows_SplitIntoListsAndMigrateOnStore()
    {
        string conn = NewMemoryDatabase();
        TestScene scene = new SceneHelpers().SetupScene();
        UUID regionID = scene.RegionInfo.RegionID;
        UUID allowed = UUID.Random(), blocked = UUID.Random(), avatar = UUID.Random();
        LandData parcel = new LandData { GlobalID = UUID.Random(), Name = "parcel" };
        parcel.ParcelAccessList.Add(new LandAccessEntry { AgentID = avatar, Flags = AccessList.Access });
        SQLiteSimulationData store = NewStore(conn);
        store.StoreLandObject(new LandObject(parcel, scene));

        // Rows written before the lists moved onto LandData.
        foreach ((UUID id, uint flags) in new[] { (allowed, 8u), (blocked, 0x10u) })
        {
            using SQLiteCommand cmd = new SQLiteCommand(
                "INSERT INTO landaccesslist (LandUUID, AccessUUID, Flags) VALUES (@land, @agent, @flags)", m_anchor);
            cmd.Parameters.AddWithValue("@land", parcel.GlobalID.ToString());
            cmd.Parameters.AddWithValue("@agent", id.ToString());
            cmd.Parameters.AddWithValue("@flags", flags);
            Assert.Equal(1, cmd.ExecuteNonQuery());
        }

        LandData loaded = Assert.Single(NewStore(conn).LoadLandObjects(regionID));
        Assert.Equal(new[] { allowed }, loaded.AllowedExperiences);
        Assert.Equal(new[] { blocked }, loaded.BlockedExperiences);
        Assert.Single(loaded.ParcelAccessList);

        // Startup re-stores what it loaded; the migration must not duplicate rows.
        NewStore(conn).StoreLandObject(new LandObject(loaded, scene));
        LandData reloaded = Assert.Single(NewStore(conn).LoadLandObjects(regionID));
        Assert.Equal(new[] { allowed }, reloaded.AllowedExperiences);
        Assert.Equal(new[] { blocked }, reloaded.BlockedExperiences);
        Assert.Equal(1, RowCount(parcel.GlobalID, 8u));
        Assert.Equal(1, RowCount(parcel.GlobalID, 0x10u));
    }
}
