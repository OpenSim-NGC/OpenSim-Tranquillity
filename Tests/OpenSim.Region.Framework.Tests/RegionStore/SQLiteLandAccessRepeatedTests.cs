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
using OpenMetaverse;
using OpenSim.Data.SQLite;
using OpenSim.Framework;
using OpenSim.Region.CoreModules.World.Land;
using OpenSim.Region.Framework.Scenes;
using OpenSim.Tests.Common;
using Xunit;

namespace OpenSim.Region.Framework.RegionStore.Tests;

/// <summary>
/// The SQLite region store saves a parcel whose landaccesslist holds more than one row for the same avatar. At
/// startup every parcel loaded is stored again (Scene binds OnLandObjectAdded to StoreLandObject); with two rows for
/// one (parcel, avatar) pair, the first per-row delete removed both and the second affected none, so the save threw
/// DBConcurrencyException and the region did not start.
///
/// SQLite runs against a throwaway in-memory database per test (shared cache, kept alive by an anchor connection,
/// so that a second store instance reads what the first one wrote, as a region restart does). No files are written.
/// The assembly runs its tests one at a time (AssemblyInfo.cs); this class has no process-wide state of its own.
/// </summary>
public class SQLiteLandAccessRepeatedTests : OpenSimTestCase
{
    private readonly List<IDisposable> m_disposables = new();
    private readonly List<SQLiteSimulationData> m_stores = new();
    private SQLiteConnection m_anchor;

    static SQLiteLandAccessRepeatedTests()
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
        string conn = "FullUri=file:landaccessrepeated_" + Guid.NewGuid().ToString("N") + "?mode=memory&cache=shared;";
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

    private long AccessRowCount(UUID parcelID)
    {
        using SQLiteCommand cmd = new SQLiteCommand("SELECT count(*) FROM landaccesslist WHERE LandUUID = @land", m_anchor);
        cmd.Parameters.AddWithValue("@land", parcelID.ToString());
        return (long)cmd.ExecuteScalar();
    }

    [Theory]
    [InlineData(AccessList.Access)] // the same row twice
    [InlineData(AccessList.Ban)]    // the same avatar on the access list and the ban list
    public void StoreLandObject_RepeatedParcelAvatarRows_StartupSaveSucceeds(AccessList repeatedFlags)
    {
        string conn = NewMemoryDatabase();
        TestScene scene = new SceneHelpers().SetupScene();
        UUID regionID = scene.RegionInfo.RegionID;
        UUID avatar = UUID.Random();
        UUID other = UUID.Random();
        LandData parcel = new LandData { GlobalID = UUID.Random(), Name = "parcel" };
        parcel.ParcelAccessList.Add(new LandAccessEntry { AgentID = avatar, Flags = AccessList.Access });
        parcel.ParcelAccessList.Add(new LandAccessEntry { AgentID = other, Flags = AccessList.Access });
        NewStore(conn).StoreLandObject(new LandObject(parcel, scene));

        using (SQLiteCommand cmd = new SQLiteCommand(
            "INSERT INTO landaccesslist (LandUUID, AccessUUID, Flags) VALUES (@land, @agent, @flags)", m_anchor))
        {
            cmd.Parameters.AddWithValue("@land", parcel.GlobalID.ToString());
            cmd.Parameters.AddWithValue("@agent", avatar.ToString());
            cmd.Parameters.AddWithValue("@flags", (uint)repeatedFlags);
            Assert.Equal(1, cmd.ExecuteNonQuery());
        }
        Assert.Equal(3, AccessRowCount(parcel.GlobalID));

        // Startup: a new store instance loads the parcels and each one is stored again.
        SQLiteSimulationData store = NewStore(conn);
        LandData loaded = Assert.Single(store.LoadLandObjects(regionID));
        Exception error = Record.Exception(() => store.StoreLandObject(new LandObject(loaded, scene)));

        Assert.Null(error);
        LandData reloaded = Assert.Single(NewStore(conn).LoadLandObjects(regionID));
        List<string> entries = reloaded.ParcelAccessList
            .Select(e => e.AgentID + "/" + e.Flags)
            .OrderBy(e => e, StringComparer.Ordinal)
            .ToList();
        List<string> expected = loaded.ParcelAccessList
            .Select(e => e.AgentID + "/" + e.Flags)
            .OrderBy(e => e, StringComparer.Ordinal)
            .ToList();
        Assert.Equal(expected, entries);
        Assert.Contains(avatar + "/" + AccessList.Access, entries);
        Assert.Contains(avatar + "/" + repeatedFlags, entries);
        Assert.Contains(other + "/" + AccessList.Access, entries);
    }

    [Fact]
    public void StoreLandObject_AccessListNamesAvatarTwice_SavesAgain()
    {
        string conn = NewMemoryDatabase();
        TestScene scene = new SceneHelpers().SetupScene();
        UUID avatar = UUID.Random();
        LandData parcel = new LandData { GlobalID = UUID.Random(), Name = "parcel" };
        parcel.ParcelAccessList.Add(new LandAccessEntry { AgentID = avatar, Flags = AccessList.Access });
        parcel.ParcelAccessList.Add(new LandAccessEntry { AgentID = avatar, Flags = AccessList.Access });
        parcel.ParcelAccessList.Add(new LandAccessEntry { AgentID = UUID.Random(), Flags = AccessList.Access });
        SQLiteSimulationData store = NewStore(conn);
        LandObject land = new LandObject(parcel, scene);
        store.StoreLandObject(land);

        Exception error = Record.Exception(() => store.StoreLandObject(land));

        Assert.Null(error);
        Assert.Equal(2, AccessRowCount(parcel.GlobalID));
    }

    [Fact]
    public void RemoveLandObject_AvatarOnAccessAndBanLists_RemovesEveryRow()
    {
        string conn = NewMemoryDatabase();
        TestScene scene = new SceneHelpers().SetupScene();
        UUID avatar = UUID.Random();
        LandData parcel = new LandData { GlobalID = UUID.Random(), Name = "parcel" };
        parcel.ParcelAccessList.Add(new LandAccessEntry { AgentID = avatar, Flags = AccessList.Access });
        parcel.ParcelAccessList.Add(new LandAccessEntry { AgentID = avatar, Flags = AccessList.Ban });
        SQLiteSimulationData store = NewStore(conn);
        store.StoreLandObject(new LandObject(parcel, scene));
        Assert.Equal(2, AccessRowCount(parcel.GlobalID));

        Exception error = Record.Exception(() => store.RemoveLandObject(parcel.GlobalID));

        Assert.Null(error);
        Assert.Equal(0, AccessRowCount(parcel.GlobalID));
        Assert.Empty(NewStore(conn).LoadLandObjects(scene.RegionInfo.RegionID));
    }
}
