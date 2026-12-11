/*
 * Copyright (c) 2026, Tranquillity - OpenSimulator NGC
 * Utopia Skye LLC
 *
 * This Source Code Form is subject to the terms of the
 * Mozilla Public License, v. 2.0. If a copy of the MPL was not distributed
 * with this file, You can obtain one at http://mozilla.org/MPL/2.0/.
 */

using System;
using System.Linq;
using Npgsql;
using OpenSim.Data.PGSQL;
using OpenSim.Tests.Common;
using Xunit;

namespace OpenSim.Region.Framework.Scenes.Tests;

/// <summary>
/// UserAccount 2, AuthStore 2 and FriendsStore 2 copy rows out of the "users" and "userfriends" tables of versions
/// before 0.7. A new PostgreSQL database has neither, so each step failed, was recorded as done, and logged two
/// warnings ending in "must be fixed by hand" on every first start. The steps now skip the copy when the old table is
/// not there, and still copy when it is.
///
/// Each test gets a new database on the server named by <see cref="PGSQLServerFactAttribute.EnvVar"/>, dropped when
/// it ends. It swaps the process-wide logger factory (LogCapture); the assembly runs its tests one at a time.
/// </summary>
public class PGSQLLegacyCopyMigrationTests : IDisposable
{
    private Action m_cleanup;

    public void Dispose()
    {
        try { m_cleanup?.Invoke(); } catch { /* best effort */ }
        m_cleanup = null;
    }

    [PGSQLServerFact]
    public void PGSQL_NewDatabase_AccountAuthAndFriendsStores_NoStepFails()
    {
        string conn = NewDatabase();

        using LogCapture log = new LogCapture();
        _ = new PGSQLUserAccountData(conn, "UserAccounts");
        _ = new PGSQLAuthenticationData(conn, "auth");
        _ = new PGSQLFriendsData(conn, "Friends");

        Assert.Empty(log.Messages.Where(m => m.Contains("failed and is recorded as done", StringComparison.Ordinal)));
        Assert.Equal(7, Version(conn, "UserAccount"));
        Assert.Equal(3, Version(conn, "AuthStore"));
        Assert.Equal(3, Version(conn, "FriendsStore"));
    }

    [PGSQLServerFact]
    public void PGSQL_OldUserFriendsTable_IsStillCopied()
    {
        string conn = NewDatabase();
        Execute(conn, "CREATE TABLE userfriends (\"ownerID\" uuid, \"friendID\" varchar(255), \"friendPerms\" varchar(16))");
        Execute(conn,
            "INSERT INTO userfriends VALUES ('11111111-2222-3333-4444-555555555555', '66666666-7777-8888-9999-000000000000', '1')");

        using LogCapture log = new LogCapture();
        _ = new PGSQLFriendsData(conn, "Friends");

        Assert.Empty(log.Messages.Where(m => m.Contains("failed and is recorded as done", StringComparison.Ordinal)));
        Assert.Equal(1L, Scalar(conn,
            "SELECT count(*) FROM friends WHERE \"PrincipalID\" = '11111111-2222-3333-4444-555555555555' " +
            "AND \"Friend\" = '66666666-7777-8888-9999-000000000000'"));
    }

    private static int Version(string conn, string store) =>
        Convert.ToInt32(Scalar(conn, $"SELECT max(version) FROM migrations WHERE name = '{store}'"));

    /// <summary>Creates a new database on the PostgreSQL server and returns its connection string.</summary>
    private string NewDatabase()
    {
        string server = Environment.GetEnvironmentVariable(PGSQLServerFactAttribute.EnvVar);
        string name = "legacycopy_" + Guid.NewGuid().ToString("N");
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
