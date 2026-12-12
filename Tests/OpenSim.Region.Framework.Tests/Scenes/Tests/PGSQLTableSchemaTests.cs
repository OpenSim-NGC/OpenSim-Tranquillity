/*
 * Copyright (c) 2026, Tranquillity - OpenSimulator NGC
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
using OpenSim.Data;
using OpenSim.Data.PGSQL;
using Xunit;

namespace OpenSim.Region.Framework.Scenes.Tests;

/// <summary>
/// The PostgreSQL generic table stores read their table's column types and unique keys from the catalog by table name
/// only. A table of the same name in another schema of the database (a backup copy made before an upgrade, another
/// install) was read too: its columns were added a second time, which threw, so the store did not start; its unique
/// indexes became keys of the store's updates. Now only the table the search path finds is read.
///
/// Each test gets a new database on the server named by <see cref="PGSQLServerFactAttribute.EnvVar"/>, dropped when
/// it ends. No process-wide state.
/// </summary>
public class PGSQLTableSchemaTests : IDisposable
{
    private Action m_cleanup;

    public void Dispose()
    {
        try { m_cleanup?.Invoke(); } catch { /* best effort */ }
        m_cleanup = null;
    }

    [PGSQLServerFact]
    public void PGSQL_BackupCopyInAnotherSchema_AccountStoreStartsAndUpdates()
    {
        string conn = NewDatabase();
        _ = new PGSQLUserAccountData(conn, "UserAccounts");
        // a copy kept before an upgrade, with a unique key of its own
        Execute(conn, "CREATE SCHEMA backup");
        Execute(conn, "CREATE TABLE backup.useraccounts AS SELECT * FROM public.useraccounts");
        Execute(conn, "CREATE UNIQUE INDEX backup_useraccounts_email ON backup.useraccounts (\"Email\")");

        PGSQLUserAccountData store = new PGSQLUserAccountData(conn, "UserAccounts");

        UUID id = UUID.Random();
        Assert.True(store.Store(Account(id, "first@example.invalid")));
        Assert.True(store.Store(Account(id, "second@example.invalid")));
        UserAccountData stored = Assert.Single(store.Get("PrincipalID", id.ToString()));
        Assert.Equal("second@example.invalid", stored.Data["Email"]);
        Assert.Equal(0L, Scalar(conn, "SELECT count(*) FROM backup.useraccounts"));
    }

    [PGSQLServerFact]
    public void PGSQL_ColumnsDifferingOnlyInCase_StoreStarts()
    {
        string conn = NewDatabase();
        _ = new PGSQLUserAccountData(conn, "UserAccounts");
        Execute(conn, "ALTER TABLE useraccounts ADD COLUMN email varchar(64) GENERATED ALWAYS AS (lower(\"Email\")) STORED");

        PGSQLUserAccountData store = new PGSQLUserAccountData(conn, "UserAccounts");

        UUID id = UUID.Random();
        Assert.True(store.Store(Account(id, "Mixed@Example.invalid")));
        Assert.Equal("Mixed@Example.invalid", Assert.Single(store.Get("PrincipalID", id.ToString())).Data["Email"]);
    }

    private static UserAccountData Account(UUID id, string email) => new()
    {
        PrincipalID = id,
        ScopeID = UUID.Zero,
        FirstName = "Schema",
        LastName = "Test",
        Data = new Dictionary<string, string>
        {
            ["Email"] = email, ["ServiceURLs"] = "", ["Created"] = "1700000000", ["UserLevel"] = "0",
            ["UserFlags"] = "0", ["UserTitle"] = "", ["active"] = "1",
        },
    };

    /// <summary>Creates a new database on the PostgreSQL server and returns its connection string.</summary>
    private string NewDatabase()
    {
        string server = Environment.GetEnvironmentVariable(PGSQLServerFactAttribute.EnvVar);
        string name = "tblschema_" + Guid.NewGuid().ToString("N");
        string admin = new NpgsqlConnectionStringBuilder(server) { Database = "postgres", Pooling = false }.ConnectionString;
        string conn = new NpgsqlConnectionStringBuilder(server) { Database = name }.ConnectionString;

        Execute(admin, $"CREATE DATABASE \"{name}\"");
        m_cleanup = () =>
        {
            using (NpgsqlConnection c = new NpgsqlConnection(conn))
                NpgsqlConnection.ClearPool(c);
            Execute(admin, $"DROP DATABASE IF EXISTS \"{name}\"");
        };
        return conn;
    }

    private static void Execute(string conn, string sql)
    {
        using NpgsqlConnection c = new NpgsqlConnection(conn);
        c.Open();
        using NpgsqlCommand cmd = new NpgsqlCommand(sql, c);
        cmd.ExecuteNonQuery();
    }

    private static object Scalar(string conn, string sql)
    {
        using NpgsqlConnection c = new NpgsqlConnection(conn);
        c.Open();
        using NpgsqlCommand cmd = new NpgsqlCommand(sql, c);
        return cmd.ExecuteScalar();
    }
}
