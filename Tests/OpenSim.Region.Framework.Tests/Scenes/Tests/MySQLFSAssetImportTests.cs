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
using MySqlConnector;
using OpenMetaverse;
using OpenSim.Data.MySQL;
using OpenSim.Framework;
using OpenSim.Framework.Console;
using Xunit;

namespace OpenSim.Region.Framework.Scenes.Tests;

/// <summary>
/// The console's "import &lt;conn&gt; &lt;table&gt; &lt;start&gt;" with no count passes count -1 to the MySQL FSAssets store.
/// The store added a limit only when a count was given, so the start was dropped and every row of the legacy table
/// was read. It now reads the rows from row start.
///
/// The legacy table is the assets table of the MySQL asset store, in a new database on the server named by
/// <see cref="MySQLServerFactAttribute.EnvVar"/>, dropped when the test ends. MainConsole.Instance is set for the
/// import's progress lines and put back afterwards; this assembly runs its tests one at a time (AssemblyInfo.cs).
/// </summary>
public class MySQLFSAssetImportTests : IDisposable
{
    private Action m_cleanup;

    public void Dispose()
    {
        try { m_cleanup?.Invoke(); } catch { /* best effort */ }
        m_cleanup = null;
    }

    [MySQLServerFact]
    public void MySQL_ImportWithStartAndNoCount_ReadsTheRowsFromStart()
    {
        string conn = NewDatabase();

        MySQLAssetData legacy = new();
        legacy.Initialise(conn);
        List<string> ids = new();
        for (int i = 0; i < 7; i++)
        {
            UUID id = UUID.Random();
            AssetBase asset = new AssetBase(id, "legacy " + i, (sbyte)AssetType.Notecard, UUID.Zero.ToString());
            asset.Data = new byte[] { (byte)i, 1, 2 };
            Assert.True(legacy.StoreAsset(asset));
            ids.Add(id.ToString());
        }

        MySQLFSAssetData store = new();
        store.Initialise(conn, "fsassets", 0);

        ICommandConsole savedConsole = MainConsole.Instance;
        MainConsole.Instance = new MockConsole();
        try
        {
            List<string> all = new();
            store.Import(conn, "assets", 0, -1, false, (asset, force) => { all.Add(asset.ID); return asset.ID; });
            List<string> read = new();
            store.Import(conn, "assets", 3, -1, false, (asset, force) => { read.Add(asset.ID); return asset.ID; });

            Assert.Equal(ids.OrderBy(id => id, StringComparer.Ordinal), all.OrderBy(id => id, StringComparer.Ordinal));
            // The query has no order by; both reads come back in the table's primary key order.
            Assert.Equal(all.Skip(3), read);
        }
        finally
        {
            MainConsole.Instance = savedConsole;
        }
    }

    /// <summary>Creates a new database on the MySQL or MariaDB server and returns its connection string.</summary>
    private string NewDatabase()
    {
        string server = Environment.GetEnvironmentVariable(MySQLServerFactAttribute.EnvVar);
        string name = "fsimport_" + Guid.NewGuid().ToString("N");
        string admin = new MySqlConnectionStringBuilder(server) { Database = "", Pooling = false }.ConnectionString;
        string conn = new MySqlConnectionStringBuilder(server) { Database = name }.ConnectionString;

        Admin(admin, $"CREATE DATABASE `{name}`");
        m_cleanup = () =>
        {
            using (MySqlConnection c = new MySqlConnection(conn))
                MySqlConnection.ClearPool(c);
            Admin(admin, $"DROP DATABASE IF EXISTS `{name}`");
        };
        return conn;
    }

    private static void Admin(string admin, string sql)
    {
        using MySqlConnection c = new MySqlConnection(admin);
        c.Open();
        using MySqlCommand cmd = new MySqlCommand(sql, c);
        cmd.ExecuteNonQuery();
    }
}
