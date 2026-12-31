/* Copyright (c) 2026 Legion Builds
 *
 * This Source Code Form is subject to the terms of the Mozilla Public
 * License, v. 2.0. If a copy of the MPL was not distributed with this
 * file, You can obtain one at https://mozilla.org/MPL/2.0/.
 */

using System;
using System.Data.SQLite;
using System.Net;
using Nini.Config;
using OpenMetaverse;
using OpenSim.Framework;
using OpenSim.Region.Framework.Scenes;
using OpenSim.Services.SimulationService;
using OpenSim.Tests.Common;
using Xunit;

namespace OpenSim.Region.Framework.RegionStore.Tests;

/// <summary>
/// The combat settings of a region are in its database: a region started again on the same SQLite store has them.
/// The database is in memory, kept alive by one open connection.
/// </summary>
public class CombatSettingsPersistenceTests : OpenSimTestCase
{
    private readonly string _conn = "FullUri=file:combat_" + Guid.NewGuid().ToString("N") + "?mode=memory&cache=shared;";
    private readonly SQLiteConnection _anchor;
    private readonly UUID _region = UUID.Random();

    static CombatSettingsPersistenceTests()
    {
        if (Util.IsWindows())
            Util.LoadArchSpecificWindowsDll("sqlite3.dll");
    }

    public CombatSettingsPersistenceTests()
    {
        _anchor = new SQLiteConnection(_conn);
        _anchor.Open();
    }

    public override void Dispose()
    {
        _anchor.Dispose();
        base.Dispose();
    }

    private Scene StartRegion()
    {
        IConfigSource config = new IniConfigSource();
        IConfig db = config.AddConfig("DatabaseService");
        db.Set("StorageProvider", "OpenSim.Data.SQLite.dll");
        db.Set("ConnectionString", _conn);
        RegionInfo info = new(1000, 1000, new IPEndPoint(IPAddress.Loopback, 9000), "127.0.0.1")
        {
            RegionID = _region, RegionName = "combat", RegionSizeX = 256, RegionSizeY = 256, ServerURI = "http://127.0.0.1:9000/"
        };
        return new TestScene(info, new AgentCircuitManager(), new SimulationDataService(config), null, config, null);
    }

    [Fact]
    public void SettingsSurviveARestartAndUnsetRemovesThem()
    {
        CombatSettings first = StartRegion().CombatSettings;
        Assert.True(first.TrySet("damage_limit", "12.5", out _));
        Assert.True(first.TrySet("restore_health", "off", out _));
        Assert.True(first.TrySet("death_action", "3", out _));

        CombatSettings second = StartRegion().CombatSettings;
        Assert.Equal(12.5f, second.DamageLimit);
        Assert.False(second.RestoreHealth);
        Assert.Equal(DeathAction.None, second.DeathAction);
        Assert.Equal(0.5f, second.HealthRegenRate);
        Assert.True(second.Unset("damage_limit"));

        CombatSettings third = StartRegion().CombatSettings;
        Assert.Equal(0f, third.DamageLimit);
        Assert.False(third.RestoreHealth);
    }

    private void Sql(string sql)
    {
        using SQLiteCommand cmd = new(sql, _anchor);
        cmd.ExecuteNonQuery();
    }

    [Fact]
    public void AChangeThatCouldNotBeSavedIsSavedWhenItIsMadeAgain()
    {
        CombatSettings settings = StartRegion().CombatSettings;
        Assert.True(settings.TrySet("damage_throttle", "7", out _));

        Sql("ALTER TABLE regionextra RENAME TO away");
        Assert.ThrowsAny<Exception>(() => settings.TrySet("damage_limit", "10", out _));
        Assert.ThrowsAny<Exception>(() => settings.Unset("damage_throttle"));
        Assert.Equal((0f, 7f), (settings.DamageLimit, settings.DamageThrottle));
        Sql("ALTER TABLE away RENAME TO regionextra");

        Assert.True(settings.TrySet("damage_limit", "10", out _));
        Assert.True(settings.Unset("damage_throttle"));
        CombatSettings after = StartRegion().CombatSettings;
        Assert.Equal((10f, 0f), (after.DamageLimit, after.DamageThrottle));
    }

    [Fact]
    public void AnUnusableSavedValueLeavesTheDefault()
    {
        StartRegion().StoreExtraSetting("death_action", "seven");
        Assert.Equal(DeathAction.TeleportHome, StartRegion().CombatSettings.DeathAction);
    }

    /// <summary>A prim's damage, damage type, health and seat flags, by way of its DynAttrs column.</summary>
    [Fact]
    public void AnObjectsCombatPropertiesSurviveARestart()
    {
        Scene first = StartRegion();
        SceneObjectGroup sog = SceneHelpers.CreateSceneObject(2, UUID.Random(), "tank", 0x10);
        first.AddNewSceneObject(sog, false);
        sog.SetCollisionDamage(-12.5f, 6);
        sog.GetLinkNumPart(2).Health = 1250f;
        sog.GetLinkNumPart(2).SitFlagsStored = 0x20;
        first.SimulationDataService.StoreObject(sog, _region);

        SceneObjectGroup loaded = Assert.Single(StartRegion().SimulationDataService.LoadObjects(_region));
        Assert.Equal((-12.5f, 6, 0f), (loaded.Damage, loaded.RootPart.DamageType, loaded.RootPart.Health));
        Assert.Equal(1250f, loaded.GetLinkNumPart(2).Health);
        Assert.True(loaded.GetLinkNumPart(2).IsSeatWithoutDamage);
    }
}
