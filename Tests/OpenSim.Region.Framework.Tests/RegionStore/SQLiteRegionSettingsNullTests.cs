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
using OpenSim.Tests.Common;
using Xunit;

namespace OpenSim.Region.Framework.RegionStore.Tests;

/// <summary>
/// The SQLite region store loads a region's settings when a regionsettings cell is NULL. Scene startup calls
/// LoadRegionSettings before anything else; a NULL covenant (the one column the schema leaves nullable apart from
/// cacheID), or a NULL in any column of a table written without the NOT NULL constraints, used to throw out of
/// buildRegionSettings and stop the region from starting. A NULL cell now reads as that setting's default.
///
/// SQLite runs against a throwaway in-memory database per test (shared cache, kept alive by an anchor connection,
/// so that a second store instance reads what the first one wrote, as a region restart does). No files are written.
/// The assembly runs its tests one at a time (AssemblyInfo.cs); this class has no process-wide state of its own.
/// </summary>
public class SQLiteRegionSettingsNullTests : OpenSimTestCase
{
    private readonly List<IDisposable> m_disposables = new();
    private readonly List<SQLiteSimulationData> m_stores = new();
    private SQLiteConnection m_anchor;

    static SQLiteRegionSettingsNullTests()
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
        string conn = "FullUri=file:regionsettingsnull_" + Guid.NewGuid().ToString("N") + "?mode=memory&cache=shared;";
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

    private void Execute(string sql)
    {
        using SQLiteCommand cmd = new SQLiteCommand(sql, m_anchor);
        cmd.ExecuteNonQuery();
    }

    private static RegionSettings NonDefaultSettings(UUID regionID)
    {
        return new RegionSettings
        {
            RegionUUID = regionID,
            AgentLimit = 75,
            WaterHeight = 33,
            BlockFly = true,
            TerrainTexture1 = UUID.Random(),
            TelehubObject = UUID.Random(),
            Covenant = UUID.Random(),
            CovenantChangedDateTime = 1700000000
        };
    }

    [Fact]
    public void LoadRegionSettings_NullCovenant_LoadsWithZeroCovenantAndKeepsOtherSettings()
    {
        string conn = NewMemoryDatabase();
        UUID regionID = UUID.Random();
        RegionSettings stored = NonDefaultSettings(regionID);
        NewStore(conn).StoreRegionSettings(stored);
        Execute("UPDATE regionsettings SET covenant = NULL");

        // A new store instance reads the database afresh, as at region startup.
        RegionSettings loaded = NewStore(conn).LoadRegionSettings(regionID);

        Assert.Equal(regionID, loaded.RegionUUID);
        Assert.Equal(UUID.Zero, loaded.Covenant);
        Assert.Equal(75, loaded.AgentLimit);
        Assert.Equal(33, loaded.WaterHeight);
        Assert.True(loaded.BlockFly);
        Assert.Equal(stored.TerrainTexture1, loaded.TerrainTexture1);
        Assert.Equal(stored.TelehubObject, loaded.TelehubObject);
    }

    [Fact]
    public void LoadRegionSettings_EveryCellNullInUnconstrainedTable_LoadsWithDefaults()
    {
        string conn = NewMemoryDatabase();
        UUID regionID = UUID.Random();
        SQLiteSimulationData writer = NewStore(conn);
        writer.StoreRegionSettings(NonDefaultSettings(regionID));
        writer.Dispose();
        m_stores.Remove(writer);

        // A regionsettings table written by another tool or an older schema need not carry the NOT NULL
        // constraints. CREATE TABLE ... AS SELECT copies the columns without them, so every cell but the key
        // can be set NULL.
        Execute("CREATE TABLE regionsettings_copy AS SELECT * FROM regionsettings");
        Execute("DROP TABLE regionsettings");
        Execute("ALTER TABLE regionsettings_copy RENAME TO regionsettings");
        List<string> columns = new();
        using (SQLiteCommand cmd = new SQLiteCommand("PRAGMA table_info(regionsettings)", m_anchor))
        using (SQLiteDataReader reader = cmd.ExecuteReader())
        {
            while (reader.Read())
                columns.Add(reader.GetString(1));
        }
        Assert.Contains("covenant", columns);
        Assert.Contains("water_height", columns);
        Assert.Contains("terrain_texture_1", columns);
        foreach (string column in columns)
        {
            if (column != "regionUUID")
                Execute("UPDATE regionsettings SET \"" + column + "\" = NULL");
        }

        RegionSettings loaded = NewStore(conn).LoadRegionSettings(regionID);

        RegionSettings defaults = new RegionSettings();
        Assert.Equal(regionID, loaded.RegionUUID);
        Assert.Equal(defaults.Covenant, loaded.Covenant);
        Assert.Equal(defaults.CovenantChangedDateTime, loaded.CovenantChangedDateTime);
        Assert.Equal(defaults.AgentLimit, loaded.AgentLimit);
        Assert.Equal(defaults.ObjectBonus, loaded.ObjectBonus);
        Assert.Equal(defaults.WaterHeight, loaded.WaterHeight);
        Assert.Equal(defaults.Elevation2NW, loaded.Elevation2NW);
        Assert.Equal(defaults.BlockFly, loaded.BlockFly);
        Assert.Equal(defaults.AllowLandResell, loaded.AllowLandResell);
        Assert.Equal(defaults.UseEstateSun, loaded.UseEstateSun);
        Assert.Equal(RegionSettings.DEFAULT_TERRAIN_TEXTURE_1, loaded.TerrainTexture1);
        Assert.Equal(defaults.TelehubObject, loaded.TelehubObject);
        Assert.Equal(defaults.TerrainImageID, loaded.TerrainImageID);
        Assert.Equal(defaults.TerrainPBR1, loaded.TerrainPBR1);
    }
}
