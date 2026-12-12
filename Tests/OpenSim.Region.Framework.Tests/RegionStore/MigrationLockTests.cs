/*
 * Copyright (c) 2025, Tranquillity - OpenSimulator NGC
 * Utopia Skye LLC
 *
 * This Source Code Form is subject to the terms of the
 * Mozilla Public License, v. 2.0. If a copy of the MPL was not distributed
 * with this file, You can obtain one at http://mozilla.org/MPL/2.0/.
 */

using System.Collections.Concurrent;
using System.Data.Common;
using MySqlConnector;
using Npgsql;
using OpenSim.Data;
using OpenSim.Data.MySQL;
using OpenSim.Data.PGSQL;
using OpenSim.Region.Framework.Scenes.Tests;
using Xunit;

namespace OpenSim.Region.Framework.RegionStore.Tests;

/// <summary>
/// Region servers that share one database and start together each migrate the region store. They used to run the
/// same steps at the same time: each step failed because the other server had just made the change, was recorded as
/// done, and was reported as "must be fixed by hand". One server now migrates a store while the others wait, then
/// read the version again and find nothing to do.
///
/// Opt-in (OPENSIM_TEST_MYSQL, OPENSIM_TEST_PGSQL): each test gets new databases, dropped when it ends.
/// </summary>
public class MigrationLockTests : IDisposable
{
    private const string Store = "RegionStore";
    private readonly List<Action> m_cleanup = new();

    public void Dispose()
    {
        for (int i = m_cleanup.Count - 1; i >= 0; i--)
        {
            try { m_cleanup[i](); } catch { /* best effort */ }
        }
        m_cleanup.Clear();
    }

    /// <summary>The class the stores use, recording every script that failed.</summary>
    private sealed class RecordingMigration : Migration
    {
        public readonly ConcurrentQueue<string> Failed = new();
        private readonly TimeSpan? m_timeout;

        public RecordingMigration(DbConnection conn, System.Reflection.Assembly assem, TimeSpan? timeout = null)
            : base(conn, assem, Store)
        {
            m_timeout = timeout;
        }

        protected override TimeSpan LockTimeout => m_timeout ?? base.LockTimeout;

        protected override void ExecuteScript(DbConnection conn, string[] script)
        {
            try
            {
                base.ExecuteScript(conn, script);
            }
            catch
            {
                Failed.Enqueue(string.Join("\n", script));
                throw;
            }
        }
    }

    // ---------- MySQL / MariaDB ----------

    [MySQLServerFact]
    public void MySQL_TwoServersStartingTogether_MigrateTheStoreOnce()
    {
        string reference = NewMySQLDatabase();
        string shared = NewMySQLDatabase();
        TwoServersStartingTogether_MigrateTheStoreOnce(
            () => new MySqlConnection(reference), () => new MySqlConnection(shared),
            typeof(MySQLSimulationData).Assembly, MySQLSchema);
    }

    [MySQLServerFact]
    public void MySQL_AServerWaitsForTheOneMigrating_ThenFindsNothingLeftToDo()
    {
        string conn = NewMySQLDatabase();
        string name = Migration.MySqlLockName(new MySqlConnectionStringBuilder(conn).Database, Store);

        using MySqlConnection other = Open(new MySqlConnection(conn));
        Assert.Equal(1L, Convert.ToInt64(Scalar(other, $"SELECT GET_LOCK('{name}', 0)")));

        using MySqlConnection mine = Open(new MySqlConnection(conn));
        RecordingMigration m = new(mine, typeof(MySQLSimulationData).Assembly);
        Task update = Task.Factory.StartNew(m.Update, TaskCreationOptions.LongRunning);

        Thread.Sleep(2000);
        Assert.False(update.IsCompleted);
        Assert.Equal(0L, Convert.ToInt64(Scalar(other,
            "SELECT COUNT(*) FROM information_schema.TABLES WHERE TABLE_SCHEMA = DATABASE() AND TABLE_NAME = 'migrations'")));

        Scalar(other, $"SELECT RELEASE_LOCK('{name}')");
        Assert.True(update.Wait(TimeSpan.FromMinutes(3)));
        Assert.True(Convert.ToInt32(Scalar(other, $"SELECT version FROM migrations WHERE name = '{Store}'")) > 0);
        // and the lock is released when it has finished
        Assert.Equal(1L, Convert.ToInt64(Scalar(other, $"SELECT IS_FREE_LOCK('{name}')")));
    }

    [MySQLServerFact]
    public void MySQL_AServerThatWaitsTooLong_DoesNotMigrate()
    {
        string conn = NewMySQLDatabase();
        string name = Migration.MySqlLockName(new MySqlConnectionStringBuilder(conn).Database, Store);

        using MySqlConnection other = Open(new MySqlConnection(conn));
        Assert.Equal(1L, Convert.ToInt64(Scalar(other, $"SELECT GET_LOCK('{name}', 0)")));

        using MySqlConnection mine = Open(new MySqlConnection(conn));
        RecordingMigration m = new(mine, typeof(MySQLSimulationData).Assembly, TimeSpan.FromSeconds(2));
        Assert.Throws<TimeoutException>(m.Update);
        Assert.Equal(0L, Convert.ToInt64(Scalar(other,
            "SELECT COUNT(*) FROM information_schema.TABLES WHERE TABLE_SCHEMA = DATABASE() AND TABLE_NAME = 'migrations'")));
    }

    /// <summary>The wait for another server's lock ends with an error (here the wait is killed, as a lost or
    /// interrupted query would end it). This server used to treat that like a database without locks and go on to
    /// migrate the store while the other server still held the lock. It must stop instead.</summary>
    [MySQLServerFact]
    public void MySQL_AnErrorWhileWaitingForTheOtherServer_StopsInsteadOfMigrating()
    {
        string conn = NewMySQLDatabase();
        string name = Migration.MySqlLockName(new MySqlConnectionStringBuilder(conn).Database, Store);

        using MySqlConnection other = Open(new MySqlConnection(conn));
        Assert.Equal(1L, Convert.ToInt64(Scalar(other, $"SELECT GET_LOCK('{name}', 0)")));

        using MySqlConnection mine = Open(new MySqlConnection(conn));
        long id = Convert.ToInt64(Scalar(mine, "SELECT CONNECTION_ID()"));
        RecordingMigration m = new(mine, typeof(MySQLSimulationData).Assembly);
        Task update = Task.Factory.StartNew(m.Update, TaskCreationOptions.LongRunning);

        DateTime until = DateTime.UtcNow.AddSeconds(30);
        while (Convert.ToInt64(Scalar(other,
            $"SELECT COUNT(*) FROM information_schema.PROCESSLIST WHERE ID = {id} AND INFO LIKE 'SELECT GET_LOCK%'")) == 0)
        {
            Assert.True(DateTime.UtcNow < until, "the server never waited for the lock");
            Thread.Sleep(100);
        }
        Scalar(other, $"KILL QUERY {id}");

        Assert.True(((IAsyncResult)update).AsyncWaitHandle.WaitOne(TimeSpan.FromMinutes(3)));
        Assert.True(update.IsFaulted, "the server migrated the store while another server held its lock");
        Assert.IsType<System.Data.DataException>(update.Exception!.InnerException);
        Assert.Equal(0L, Convert.ToInt64(Scalar(other,
            "SELECT COUNT(*) FROM information_schema.TABLES WHERE TABLE_SCHEMA = DATABASE() AND TABLE_NAME = 'migrations'")));
    }

    [Fact]
    public void MySQLLockName_FitsIn64Characters()
    {
        Assert.Equal("opensim.migrations.RegionStore", Migration.MySqlLockName("opensim", Store));
        string longName = Migration.MySqlLockName(new string('d', 64), Store);
        Assert.True(longName.Length <= 64);
        Assert.Equal(longName, Migration.MySqlLockName(new string('d', 64), Store));
        Assert.NotEqual(longName, Migration.MySqlLockName(new string('e', 64), Store));
    }

    // ---------- PostgreSQL ----------

    [PGSQLServerFact]
    public void PGSQL_TwoServersStartingTogether_MigrateTheStoreOnce()
    {
        string reference = NewPGSQLDatabase();
        string shared = NewPGSQLDatabase();
        TwoServersStartingTogether_MigrateTheStoreOnce(
            () => new NpgsqlConnection(reference), () => new NpgsqlConnection(shared),
            typeof(PGSQLSimulationData).Assembly, PGSQLSchema);
    }

    // ---------- shared ----------

    /// <summary>One server migrates a database alone; two migrate another one at the same moment. The two must end
    /// with the same schema and version as the one, with only the failures the one had (steps that copy from tables
    /// of older versions fail on any new database), and a single version row.</summary>
    private static void TwoServersStartingTogether_MigrateTheStoreOnce(
        Func<DbConnection> reference, Func<DbConnection> shared, System.Reflection.Assembly assem,
        Func<DbConnection, List<string>> schema)
    {
        List<string> alone;
        string[] aloneFailed;
        int aloneVersion;
        using (DbConnection c = Open(reference()))
        {
            RecordingMigration m = new(c, assem);
            m.Update();
            aloneFailed = m.Failed.ToArray();
            aloneVersion = Convert.ToInt32(Scalar(c, $"SELECT version FROM migrations WHERE name = '{Store}'"));
            alone = schema(c);
        }

        using DbConnection c1 = Open(shared());
        using DbConnection c2 = Open(shared());
        RecordingMigration m1 = new(c1, assem), m2 = new(c2, assem);
        using Barrier start = new(2);
        Task t1 = Task.Factory.StartNew(() => { start.SignalAndWait(); m1.Update(); }, TaskCreationOptions.LongRunning);
        Task t2 = Task.Factory.StartNew(() => { start.SignalAndWait(); m2.Update(); }, TaskCreationOptions.LongRunning);
        Assert.True(Task.WaitAll(new[] { t1, t2 }, TimeSpan.FromMinutes(5)));

        string[] together = m1.Failed.Concat(m2.Failed).ToArray();
        Assert.Equal(aloneFailed.OrderBy(s => s), together.OrderBy(s => s));
        Assert.True(m1.Failed.IsEmpty || m2.Failed.IsEmpty || aloneFailed.Length == 0);
        Assert.Equal(1L, Convert.ToInt64(Scalar(c1, $"SELECT COUNT(*) FROM migrations WHERE name = '{Store}'")));
        Assert.Equal(aloneVersion, Convert.ToInt32(Scalar(c1, $"SELECT version FROM migrations WHERE name = '{Store}'")));
        Assert.Equal(1L, Convert.ToInt64(Scalar(c1, "SELECT COUNT(*) FROM migrations WHERE name = 'migrations'")));
        Assert.Equal(alone, schema(c1));
    }

    private static List<string> MySQLSchema(DbConnection c) => Rows(c,
        "SELECT CONCAT_WS('|', TABLE_NAME, COLUMN_NAME, COLUMN_TYPE, IS_NULLABLE, IFNULL(COLUMN_DEFAULT, '<null>'), EXTRA) " +
        "FROM information_schema.COLUMNS WHERE TABLE_SCHEMA = DATABASE() " +
        "UNION ALL SELECT CONCAT_WS('|', TABLE_NAME, INDEX_NAME, SEQ_IN_INDEX, COLUMN_NAME, NON_UNIQUE) " +
        "FROM information_schema.STATISTICS WHERE TABLE_SCHEMA = DATABASE()");

    private static List<string> PGSQLSchema(DbConnection c) => Rows(c,
        "SELECT table_name || '|' || column_name || '|' || data_type || '|' || is_nullable || '|' || coalesce(column_default, '<null>') " +
        "FROM information_schema.columns WHERE table_schema = current_schema() " +
        "UNION ALL SELECT tablename || '|' || indexdef FROM pg_indexes WHERE schemaname = current_schema()");

    private static List<string> Rows(DbConnection c, string sql)
    {
        List<string> rows = new();
        using DbCommand cmd = c.CreateCommand();
        cmd.CommandText = sql;
        using DbDataReader r = cmd.ExecuteReader();
        while (r.Read())
            rows.Add(r.GetString(0));
        rows.Sort(StringComparer.Ordinal);
        return rows;
    }

    private static T Open<T>(T c) where T : DbConnection
    {
        c.Open();
        return c;
    }

    private static object Scalar(DbConnection c, string sql)
    {
        using DbCommand cmd = c.CreateCommand();
        cmd.CommandText = sql;
        return cmd.ExecuteScalar();
    }

    private string NewMySQLDatabase()
    {
        string server = Environment.GetEnvironmentVariable(MySQLServerFactAttribute.EnvVar);
        string name = "migrlock_" + Guid.NewGuid().ToString("N");
        string admin = new MySqlConnectionStringBuilder(server) { Database = "", Pooling = false }.ConnectionString;
        string conn = new MySqlConnectionStringBuilder(server) { Database = name, Pooling = false }.ConnectionString;
        using (MySqlConnection c = Open(new MySqlConnection(admin)))
            Scalar(c, $"CREATE DATABASE `{name}`");
        m_cleanup.Add(() =>
        {
            using MySqlConnection c = Open(new MySqlConnection(admin));
            Scalar(c, $"DROP DATABASE IF EXISTS `{name}`");
        });
        return conn;
    }

    private string NewPGSQLDatabase()
    {
        string server = Environment.GetEnvironmentVariable(PGSQLServerFactAttribute.EnvVar);
        string name = "migrlock_" + Guid.NewGuid().ToString("N");
        string admin = new NpgsqlConnectionStringBuilder(server) { Database = "postgres", Pooling = false }.ConnectionString;
        string conn = new NpgsqlConnectionStringBuilder(server) { Database = name, Pooling = false }.ConnectionString;
        using (NpgsqlConnection c = Open(new NpgsqlConnection(admin)))
            Scalar(c, $"CREATE DATABASE \"{name}\"");
        m_cleanup.Add(() =>
        {
            using NpgsqlConnection c = Open(new NpgsqlConnection(admin));
            Scalar(c, $"DROP DATABASE IF EXISTS \"{name}\"");
        });
        return conn;
    }
}
