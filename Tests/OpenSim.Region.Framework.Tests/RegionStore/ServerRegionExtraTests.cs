/*
 * Copyright (c) 2026 Legion Builds
 *
 * This Source Code Form is subject to the terms of the
 * Mozilla Public License, v. 2.0. If a copy of the MPL was not distributed
 * with this file, You can obtain one at http://mozilla.org/MPL/2.0/.
 */

using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using MySqlConnector;
using Nini.Config;
using Npgsql;
using OpenMetaverse;
using OpenMetaverse.StructuredData;
using OpenSim.Framework.Servers.HttpServer;
using OpenSim.Data;
using OpenSim.Data.MySQL;
using OpenSim.Data.Null;
using OpenSim.Data.PGSQL;
using OpenSim.Region.CoreModules.World.Estate;
using OpenSim.Region.CoreModules.World.Land;
using OpenSim.Region.CoreModules.World.LightShare;
using OpenSim.Region.Framework.Interfaces;
using OpenSim.Region.Framework.Scenes;
using OpenSim.Region.Framework.Scenes.Tests;
using OpenSim.Tests.Common;
using Xunit;
using Caps = OpenSim.Framework.Capabilities.Caps;

namespace OpenSim.Region.Framework.RegionStore.Tests;

/// <summary>
/// Saving a region's extra setting under a name that is already stored replaces its value (Scene.StoreExtraSetting
/// on a changed setting), on the server region stores. The SQLite store's case is in SQLiteRegionExtraTests.
///
/// Opt-in (OPENSIM_TEST_PGSQL, OPENSIM_TEST_MYSQL): each test gets a new database, dropped when it ends. No
/// process-wide state.
/// </summary>
public class ServerRegionExtraTests : IDisposable
{
    private readonly List<Action> m_cleanup = new();

    public void Dispose()
    {
        for (int i = m_cleanup.Count - 1; i >= 0; i--)
        {
            try { m_cleanup[i](); } catch { /* best effort */ }
        }
        m_cleanup.Clear();
    }

    [PGSQLServerFact]
    public void SavingANameAgainReplacesItsValue_PostgreSQL()
    {
        string conn = NewPostgreSQLDatabase();
        SaveTwiceAndReadBack(() => new PGSQLSimulationData(conn));
        AFailureIsReported(new PGSQLSimulationData(conn), () => PostgreSQL(conn, "DROP TABLE regionextra"));
    }

    [MySQLServerFact]
    public void SavingANameAgainReplacesItsValue_MySQL()
    {
        string conn = NewMySQLDatabase();
        SaveTwiceAndReadBack(() => new MySQLSimulationData(conn));
        AFailureIsReported(new MySQLSimulationData(conn), () => MySQL(conn, "DROP TABLE regionextra"));
    }

    [PGSQLServerFact]
    public void WeatherPreset_IsSavedReplacedRemovedAndKeptOverRestarts_PostgreSQL()
    {
        string conn = NewPostgreSQLDatabase();
        SaveReplaceRemoveAndRestart(() => new PGSQLSimulationData(conn));
    }

    [MySQLServerFact]
    public void WeatherPreset_IsSavedReplacedRemovedAndKeptOverRestarts_MySQL()
    {
        string conn = NewMySQLDatabase();
        SaveReplaceRemoveAndRestart(() => new MySQLSimulationData(conn));
    }

    private string NewPostgreSQLDatabase()
    {
        string server = Environment.GetEnvironmentVariable(PGSQLServerFactAttribute.EnvVar);
        string name = "regionextra_" + Guid.NewGuid().ToString("N");
        string admin = new NpgsqlConnectionStringBuilder(server) { Database = "postgres", Pooling = false }.ConnectionString;
        string conn = new NpgsqlConnectionStringBuilder(server) { Database = name }.ConnectionString;

        PostgreSQL(admin, $"CREATE DATABASE \"{name}\"");
        m_cleanup.Add(() =>
        {
            using (NpgsqlConnection c = new NpgsqlConnection(conn))
                NpgsqlConnection.ClearPool(c);
            PostgreSQL(admin, $"DROP DATABASE IF EXISTS \"{name}\"");
        });
        return conn;
    }

    private string NewMySQLDatabase()
    {
        string server = Environment.GetEnvironmentVariable(MySQLServerFactAttribute.EnvVar);
        string name = "regionextra_" + Guid.NewGuid().ToString("N");
        string conn = new MySqlConnectionStringBuilder(server) { Database = name }.ConnectionString;

        MySQL(server, $"CREATE DATABASE `{name}`");
        m_cleanup.Add(() =>
        {
            using (MySqlConnection c = new MySqlConnection(conn))
                MySqlConnection.ClearPool(c);
            MySQL(server, $"DROP DATABASE IF EXISTS `{name}`");
        });
        return conn;
    }

    /// <summary>
    /// The environment module sets, replaces and removes a weather preset with the region's extra settings in the
    /// given store. Each restart is a new module and scene that read them back through a new store.
    /// </summary>
    internal static void SaveReplaceRemoveAndRestart(Func<ISimulationDataStore> newStore)
    {
        SceneHelpers helpers = new SceneHelpers();
        UUID regionID = UUID.Random();
        UUID owner = UUID.Random();
        TestScene scene = null;

        EnvironmentModule Restart()
        {
            ((NullDataService)helpers.SimDataService).ExtraStore = newStore();

            var config = new IniConfigSource();
            config.AddConfig("ClientStack.LindenCaps").Set("Cap_EnvironmentSettings", "localhost");
            scene = helpers.SetupScene("Weather test region", regionID, 1000, 1000, config);
            scene.RegionInfo.EstateSettings.EstateOwner = owner;

            var module = new EnvironmentModule();
            var land = new LandManagementModule();
            SceneHelpers.SetupSceneModules(
                scene, config, module, new TestEventQueueGetModule(), land, new EstateManagementModule());
            land.EventManagerOnNoLandDataFromStorage();
            scene.Permissions.OnIssueEstateCommand += (user, ownerCommand) => user == owner;
            scene.Permissions.OnIsAdministrator += user => false;
            SceneHelpers.AddScenePresence(scene, owner);
            return module;
        }

        string Shown(EnvironmentModule module)
        {
            var request = new TestOSHttpRequest { HttpMethod = "GET", Query = new Hashtable() };
            var response = new TestOSHttpResponse();
            var caps = new Caps(
                new BaseHttpServer(9), "sim.example.org", 9000, "/CAPS/" + UUID.Random(), owner, "Weather");
            // The environment capability's handler is internal to the module's assembly.
            typeof(EnvironmentModule)
                .GetMethod("processExtEnv", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public)
                .Invoke(module, new object[] { request, response, owner, caps });
            return OSDParser.SerializeLLSDXmlString(OSDParser.Deserialize(response.RawBuffer));
        }

        Dictionary<string, string> Saved() => newStore().GetExtra(regionID);

        Assert.True(Restart().SetWeatherPreset(owner, "rain", 0));
        Assert.Contains("rain", Saved()["weather_preset"]);

        EnvironmentModule env = Restart();
        Assert.Contains("Weather rain", Shown(env));

        var changes = new List<string>();
        scene.EventManager.OnExtraSettingChanged += (_, name, value) => changes.Add(name + "=" + value);
        Assert.True(env.SetWeatherPreset(owner, "snow", 0));
        Assert.Contains("snow", Assert.Single(changes));
        Assert.Single(Saved());
        Assert.Contains("snow", Saved()["weather_preset"]);

        env = Restart();
        Assert.Contains("Weather snow", Shown(env));

        Assert.True(env.ClearWeatherOverlay(owner, 0));
        Assert.Empty(Saved());
        Assert.DoesNotContain("Weather ", Shown(Restart()));
    }

    /// <summary>Whoever changes a setting has to learn that it was not saved.</summary>
    private static void AFailureIsReported(ISimulationDataStore store, Action breakTable)
    {
        breakTable();
        Assert.ThrowsAny<Exception>(() => store.SaveExtra(UUID.Random(), "example_setting", "lost"));
        Assert.ThrowsAny<Exception>(() => store.RemoveExtra(UUID.Random(), "example_setting"));
    }

    /// <summary>
    /// The value read back comes from a second store on the same database, as after a region restart. A setting of
    /// the same name in another region keeps its own value.
    /// </summary>
    private static void SaveTwiceAndReadBack(Func<ISimulationDataStore> newStore)
    {
        UUID regionID = UUID.Random();
        UUID otherRegionID = UUID.Random();
        ISimulationDataStore store = newStore();
        store.SaveExtra(otherRegionID, "example_setting", "theirs");
        store.SaveExtra(regionID, "example_setting", "first");
        store.SaveExtra(regionID, "example_setting", "second");

        ISimulationDataStore reopened = newStore();
        Dictionary<string, string> extra = reopened.GetExtra(regionID);

        Assert.Single(extra);
        Assert.Equal("second", extra["example_setting"]);
        Assert.Equal("theirs", reopened.GetExtra(otherRegionID)["example_setting"]);
    }

    private static void PostgreSQL(string conn, string sql)
    {
        using NpgsqlConnection c = new NpgsqlConnection(conn);
        c.Open();
        using NpgsqlCommand cmd = new NpgsqlCommand(sql, c);
        cmd.ExecuteNonQuery();
    }

    private static void MySQL(string conn, string sql)
    {
        using MySqlConnection c = new MySqlConnection(conn);
        c.Open();
        using MySqlCommand cmd = new MySqlCommand(sql, c);
        cmd.ExecuteNonQuery();
    }
}
