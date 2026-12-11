/*
 * Copyright (c) 2025, Tranquillity - OpenSimulator NGC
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
/// Upgrades a v1.1.2 PostgreSQL user account table. v1.1.2 stopped at UserAccount version 5 but did not start on
/// PostgreSQL until "DisplayName" and "NameChanged" were added by hand, so a running v1.1.2 database already has
/// them. Version 6 added them with a plain ADD, failed on the first one, rolled back and was recorded as done, with a
/// warning that the change must be made by hand; with only "DisplayName" present, "NameChanged" was left out.
///
/// The test makes the v1.1.2 table by running every step on a new database, then dropping the later columns and
/// setting the recorded version back to 5. Each test gets a new database on the server named by
/// <see cref="PGSQLServerFactAttribute.EnvVar"/>, dropped when it ends. It swaps the process-wide logger factory
/// (LogCapture); the assembly runs its tests one at a time.
/// </summary>
public class PGSQLUserAccountMigrationTests : IDisposable
{
    private Action m_cleanup;

    public void Dispose()
    {
        try { m_cleanup?.Invoke(); } catch { /* best effort */ }
        m_cleanup = null;
    }

    [PGSQLServerFact]
    public void PGSQL_UpgradeFromV112_BothNameColumnsAddedByHand_NoStepFails()
    {
        string conn = NewDatabase();
        MakeV112Table(conn, "\"UserCountry\"");

        using LogCapture log = new LogCapture();
        _ = new PGSQLUserAccountData(conn, "UserAccounts");

        Assert.DoesNotContain(log.Messages, m => m.Contains("UserAccount version", StringComparison.Ordinal) && m.Contains("failed", StringComparison.Ordinal));
        Assert.Equal(7, RecordedVersion(conn));
        Assert.True(HasColumn(conn, "UserCountry"));
    }

    [PGSQLServerFact]
    public void PGSQL_UpgradeFromV112_OnlyDisplayNameAddedByHand_AddsNameChanged()
    {
        string conn = NewDatabase();
        MakeV112Table(conn, "\"NameChanged\"", "\"UserCountry\"");

        using LogCapture log = new LogCapture();
        _ = new PGSQLUserAccountData(conn, "UserAccounts");

        Assert.True(HasColumn(conn, "NameChanged"), "version 6 left out \"NameChanged\"");
        Assert.DoesNotContain(log.Messages, m => m.Contains("UserAccount version", StringComparison.Ordinal) && m.Contains("failed", StringComparison.Ordinal));
        Assert.True(HasColumn(conn, "UserCountry"));
    }

    /// <summary>Builds the current table, then drops <paramref name="dropped"/> and records version 5, as v1.1.2 left it.</summary>
    private static void MakeV112Table(string conn, params string[] dropped)
    {
        _ = new PGSQLUserAccountData(conn, "UserAccounts");
        Execute(conn, "ALTER TABLE useraccounts " + string.Join(", ", dropped.Select(c => "DROP COLUMN " + c)));
        Execute(conn, "UPDATE migrations SET version = 5 WHERE name = 'UserAccount'");
        Assert.Equal(5, RecordedVersion(conn));
    }

    private static int RecordedVersion(string conn) =>
        Convert.ToInt32(Scalar(conn, "SELECT max(version) FROM migrations WHERE name = 'UserAccount'"));

    private static bool HasColumn(string conn, string column) =>
        Convert.ToInt64(Scalar(conn, $"SELECT count(*) FROM information_schema.columns WHERE table_name = 'useraccounts' AND column_name = '{column}'")) == 1;

    /// <summary>Creates a new database on the PostgreSQL server and returns its connection string.</summary>
    private string NewDatabase()
    {
        string server = Environment.GetEnvironmentVariable(PGSQLServerFactAttribute.EnvVar);
        string name = "uamig_" + Guid.NewGuid().ToString("N");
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
