/*
 * Copyright (c) 2025, Tranquillity - OpenSimulator NGC
 * Utopia Skye LLC
 *
 * This Source Code Form is subject to the terms of the
 * Mozilla Public License, v. 2.0. If a copy of the MPL was not distributed
 * with this file, You can obtain one at http://mozilla.org/MPL/2.0/.
 */

using System.Reflection;
using Microsoft.Extensions.Logging;
using Nini.Config;
using OpenSim.Data;
using OpenSim.Region.CoreModules.ServiceConnectorsOut.Experience;
using OpenSim.Server.Base;
using OpenSim.Server.Handlers.Experience;
using OpenSim.Tests.Common;
using Xunit;
using Assert = Xunit.Assert;

namespace OpenSim.Server.Handlers.Tests;

/// <summary>
/// Only MySQL has an Experience store. A region or grid on another database runs without experiences, and says so
/// once as a warning; a store that exists but fails still logs an error.
/// </summary>
[Collection("LogCapture")]
public class ExperienceStoreMissingTests
{
    private const string NotAvailable = "Experiences are not available";

    private static string Dll(string name) => Path.Combine(AppContext.BaseDirectory, name);

    private static IConfigSource Config(string storageDll, string connectionString)
    {
        var source = new IniConfigSource();
        source.AddConfig("Modules").Set("ExperienceService", "LocalExperienceServicesConnector");
        IConfig db = source.AddConfig("DatabaseService");
        db.Set("StorageProvider", Dll(storageDll));
        db.Set("ConnectionString", connectionString);
        source.AddConfig("ExperienceService").Set("LocalServiceModule", Dll("OpenSim.Services.ExperienceService.dll") + ":ExperienceService");
        return source;
    }

    private static bool Enabled(LocalExperienceServicesConnector connector) =>
        (bool)typeof(LocalExperienceServicesConnector).GetField("m_Enabled", BindingFlags.Instance | BindingFlags.NonPublic)!
            .GetValue(connector)!;

    private static void AssertNoLoadErrors(LogCapture log)
    {
        Assert.Null(log.LevelOf("Error loading plugin OpenSim.Services.Interfaces.IExperienceService"));
        Assert.Null(log.LevelOf("Can't load experience service"));
        Assert.Null(log.LevelOf("Failed to load experience service"));
    }

    [Fact]
    public void ARegionOnSQLiteSaysOnceThatThereAreNoExperiencesAndRunsWithout()
    {
        using LogCapture log = new();
        var connector = new LocalExperienceServicesConnector();

        connector.Initialise(Config("OpenSim.Data.SQLite.dll", "URI=file::memory:"));

        Assert.Equal(LogLevel.Warning, log.LevelOf(NotAvailable));
        Assert.Single(log.Messages, m => m.Contains(NotAvailable, StringComparison.Ordinal));
        Assert.Contains(log.Messages, m => m.Contains("OpenSim.Data.SQLite.dll has no Experience store", StringComparison.Ordinal));
        AssertNoLoadErrors(log);
        Assert.False(Enabled(connector));
    }

    [Fact]
    public void AMySQLStoreThatFailsIsStillAnError()
    {
        using LogCapture log = new();
        var connector = new LocalExperienceServicesConnector();

        // MySQL has the store, so the service is loaded; it fails on a server that is not there
        connector.Initialise(Config("OpenSim.Data.MySQL.dll", "Server=127.0.0.1;Port=1;User ID=nobody;Password=none;Connection Timeout=2;"));

        Assert.Null(log.LevelOf(NotAvailable));
        Assert.Equal(LogLevel.Error, log.LevelOf("Can't load experience service"));
        Assert.False(Enabled(connector));
    }

    [Fact]
    public void AGridOnSQLiteSaysOnceThatThereAreNoExperiencesAndServesNone()
    {
        using LogCapture log = new();

        // with no store nothing is registered, so no server is needed
        _ = new ExperienceServiceConnector(Config("OpenSim.Data.SQLite.dll", "URI=file::memory:"), null, string.Empty);

        Assert.Equal(LogLevel.Warning, log.LevelOf(NotAvailable));
        Assert.Contains(log.Messages, m => m.Contains("OpenSim.Data.SQLite.dll has no Experience store", StringComparison.Ordinal));
        AssertNoLoadErrors(log);
    }

    [Fact]
    public void HasPluginTellsWhetherADllHasAClassForAnInterfaceWithoutMakingOne()
    {
        Assert.True(ServerUtils.HasPlugin<IExperienceData>(Dll("OpenSim.Data.MySQL.dll")));
        Assert.True(ServerUtils.HasPlugin<IExperienceData>(Dll("OpenSim.Data.MySQL.dll") + ":MySqlExperienceData"));
        Assert.True(ServerUtils.HasPlugin<IExperienceData>("extra@" + Dll("OpenSim.Data.MySQL.dll")));
        Assert.False(ServerUtils.HasPlugin<IExperienceData>(Dll("OpenSim.Data.MySQL.dll") + ":MySQLAssetData"));
        Assert.False(ServerUtils.HasPlugin<IExperienceData>(Dll("OpenSim.Data.SQLite.dll")));
        Assert.False(ServerUtils.HasPlugin<IExperienceData>(Dll("OpenSim.Data.PGSQL.dll")));

        // can't tell: the caller loads as usual, and the reason is logged there
        Assert.Null(ServerUtils.HasPlugin<IExperienceData>(Dll("OpenSim.Data.NotThere.dll")));
        Assert.Null(ServerUtils.HasPlugin<IExperienceData>(string.Empty));
    }

    [Fact]
    public void TheStorageProviderIsTheServicesOwnElseTheDatabaseServices()
    {
        var source = new IniConfigSource();
        source.AddConfig("DatabaseService").Set("StorageProvider", "OpenSim.Data.SQLite.dll");
        Assert.Equal("OpenSim.Data.SQLite.dll", ServerUtils.GetStorageProvider(source, "ExperienceService"));

        source.AddConfig("ExperienceService").Set("StorageProvider", "OpenSim.Data.MySQL.dll");
        Assert.Equal("OpenSim.Data.MySQL.dll", ServerUtils.GetStorageProvider(source, "ExperienceService"));

        Assert.Equal(string.Empty, ServerUtils.GetStorageProvider(new IniConfigSource(), "ExperienceService"));
    }
}
