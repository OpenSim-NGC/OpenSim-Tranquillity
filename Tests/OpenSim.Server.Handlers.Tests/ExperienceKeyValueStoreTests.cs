/*
 * Copyright (c) 2026, Tranquillity contributors
 *
 * This Source Code Form is subject to the terms of the Mozilla Public
 * License, v. 2.0. If a copy of the MPL was not distributed with this
 * file, You can obtain one at https://mozilla.org/MPL/2.0/.
 */

using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MySqlConnector;
using Nini.Config;
using OpenMetaverse;
using OpenSim.Data.MySQL;
using OpenSim.Services.ExperienceService;
using Xunit;
using Assert = Xunit.Assert;

namespace OpenSim.Server.Handlers.Tests;

/// <summary>
/// Key-value writes against a real server: what a write answers must be what is stored. Each test uses its own
/// database, dropped afterwards.
/// </summary>
public sealed class ExperienceKeyValueStoreTests : IDisposable
{
    private static readonly UUID Experience = new("63636363-0000-4000-8000-00000000e002");
    private readonly List<Action> m_cleanup = new();

    public void Dispose()
    {
        foreach (Action a in m_cleanup)
            a();
    }

    private string NewDatabase()
    {
        string? server = Environment.GetEnvironmentVariable(MySQLServerFactAttribute.EnvVar);
        Assert.False(string.IsNullOrEmpty(server), MySQLServerFactAttribute.EnvVar + " is not set");
        string name = "experience_kv_" + Guid.NewGuid().ToString("N");
        string admin = new MySqlConnectionStringBuilder(server) { Database = "", Pooling = false }.ConnectionString;
        Execute(admin, $"CREATE DATABASE `{name}`");
        m_cleanup.Add(() => Execute(admin, $"DROP DATABASE IF EXISTS `{name}`"));
        return new MySqlConnectionStringBuilder(server) { Database = name }.ConnectionString;
    }

    /// <summary>
    /// A store whose every connection starts with this sql_mode: the pool holds one session and doesn't reset it, so
    /// the setting of the server itself, which other tests share, stays as it is.
    /// </summary>
    private (MySqlExperienceData Store, string Connection) StoreWithMode(string mode)
    {
        string connection = new MySqlConnectionStringBuilder(NewDatabase())
        {
            Pooling = true, MinimumPoolSize = 1, MaximumPoolSize = 1, ConnectionReset = false
        }.ConnectionString;
        m_cleanup.Insert(0, () => { using var c = new MySqlConnection(connection); MySqlConnection.ClearPool(c); });
        var store = new MySqlExperienceData(connection);
        SetMode(connection, mode);
        return (store, connection);
    }

    private static void SetMode(string connection, string mode)
    {
        Execute(connection, $"SET SESSION sql_mode = '{mode}'");
        AssertMode(connection, mode);
    }

    /// <summary>The next writer on this pool's one session gets this mode.</summary>
    private static void AssertMode(string connection, string mode)
    {
        using var c = new MySqlConnection(connection);
        c.Open();
        using var cmd = new MySqlCommand("SELECT @@SESSION.sql_mode", c);
        Assert.Equal(mode, (string)cmd.ExecuteScalar()!);
    }

    private static void Execute(string connection, string sql)
    {
        using var c = new MySqlConnection(connection);
        c.Open();
        using var cmd = new MySqlCommand(sql, c);
        cmd.ExecuteNonQuery();
    }

    [MySQLServerFact]
    public void AKeyTheColumnCannotHoldIsAnErrorAndNotStoredUnderAnotherName()
    {
        foreach (string mode in new[] { "", "NO_ENGINE_SUBSTITUTION", "STRICT_TRANS_TABLES" })
        {
            var (store, connection) = StoreWithMode(mode);
            Assert.Throws<MySqlException>(() => store.CreateKeyValueIfAbsent(Experience, "\u732b", "v"));
            AssertMode(connection, mode);
            Assert.Throws<MySqlException>(() => store.SetKeyValue(Experience, "\u732b", "v"));
            Assert.Equal(0, store.GetKeyCount(Experience));

            AssertMode(connection, mode);
            Assert.True(store.CreateKeyValueIfAbsent(Experience, "caf\u00e9", "\u732b"));    // latin1 holds this one
            Assert.False(store.CreateKeyValueIfAbsent(Experience, "caf\u00e9", "again"));
            Assert.True(store.SetKeyValue(Experience, "caf\u00e9", "\u732b"));
            AssertMode(connection, mode);
            Assert.Equal("\u732b", store.GetKeyValue(Experience, "caf\u00e9"));
            Assert.Equal(new[] { "caf\u00e9" }, store.GetKeys(Experience, 0, 10));
            Assert.Equal(5 + 3, store.GetKeyValueSize(Experience));   // UTF-8 bytes
        }
    }

    [MySQLServerFact]
    public void AValueTheColumnCannotHoldIsAnErrorAndLeavesTheOldValue()
    {
        var (store, connection) = StoreWithMode("");
        string tooLong = new string('x', 4096);
        Assert.Throws<MySqlException>(() => store.CreateKeyValueIfAbsent(Experience, "new", tooLong));
        Assert.Null(store.GetKeyValue(Experience, "new"));

        Assert.True(store.SetKeyValue(Experience, "old", "kept"));
        AssertMode(connection, "");
        Assert.Throws<MySqlException>(() => store.SetKeyValue(Experience, "old", tooLong));
        Assert.Equal("kept", store.GetKeyValue(Experience, "old"));
    }

    [MySQLServerFact]
    public void CreateLeavesAnExistingValueAlone()
    {
        var store = new MySqlExperienceData(NewDatabase());
        Assert.True(store.CreateKeyValueIfAbsent(Experience, "k", "first"));
        Assert.False(store.CreateKeyValueIfAbsent(Experience, "k", "second"));
        Assert.Equal("first", store.GetKeyValue(Experience, "k"));
        Assert.True(store.CreateKeyValueIfAbsent(UUID.Random(), "k", "another experience"));
    }

    private ExperienceService Service()
    {
        var config = new IniConfigSource();
        IConfig section = config.AddConfig("ExperienceService");
        section.Set("StorageProvider", typeof(MySqlExperienceData).Assembly.Location + ":MySqlExperienceData");
        section.Set("ConnectionString", NewDatabase());
        return new ExperienceService(config);
    }

    [MySQLServerFact]
    public async Task OnlyOneOfManyCreatorsAtOnceSucceeds()
    {
        ExperienceService service = Service();
        const int creators = 8;
        for (int round = 0; round < 25; round++)
        {
            string key = "k" + round;
            using var start = new Barrier(creators);
            string[] answers = await Task.WhenAll(Enumerable.Range(0, creators).Select(i => Task.Factory.StartNew(() =>
            {
                Assert.True(start.SignalAndWait(TimeSpan.FromSeconds(30)));
                return service.CreateKeyValue(Experience, key, "v" + i);
            }, TaskCreationOptions.LongRunning)));

            int winner = Assert.Single(Enumerable.Range(0, creators), i => answers[i] == "success");
            Assert.All(answers.Where((_, i) => i != winner), a => Assert.Equal("exists", a));
            Assert.Equal("v" + winner, service.GetKeyValue(Experience, key));
        }
    }

    [MySQLServerFact]
    public async Task OfManyDeletersAtOnceOneSucceedsAndTheRestFindTheKeyMissing()
    {
        ExperienceService service = Service();
        const int deleters = 8;
        for (int round = 0; round < 25; round++)
        {
            string key = "k" + round;
            Assert.Equal("success", service.CreateKeyValue(Experience, key, "v"));
            using var start = new Barrier(deleters);
            string[] answers = await Task.WhenAll(Enumerable.Range(0, deleters).Select(_ => Task.Factory.StartNew(() =>
            {
                Assert.True(start.SignalAndWait(TimeSpan.FromSeconds(30)));
                return service.DeleteKey(Experience, key);
            }, TaskCreationOptions.LongRunning)));

            Assert.Single(answers, "success");
            Assert.Equal(deleters - 1, answers.Count(a => a == "missing"));
        }
        Assert.Equal(0, service.GetKeyCount(Experience));
    }
}
