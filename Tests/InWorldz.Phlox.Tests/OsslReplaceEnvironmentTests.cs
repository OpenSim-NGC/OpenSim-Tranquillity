/* Copyright (c) 2026 Legion Builds
 *
 * This Source Code Form is subject to the terms of the Mozilla Public
 * License, v. 2.0. If a copy of the MPL was not distributed with this
 * file, You can obtain one at https://mozilla.org/MPL/2.0/.
 */

using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text;
using Nini.Config;
using OpenMetaverse;
using OpenMetaverse.StructuredData;
using OpenSim.Framework;
using OpenSim.Region.CoreModules.World.LightShare;
using OpenSim.Region.Framework.Interfaces;
using OpenSim.Region.Framework.Scenes;
using OpenSim.Services.Interfaces;
using OpenSim.Tests.Common;
using Xunit;

namespace InWorldz.Phlox.Tests;

/// <summary>
/// osReplaceAgentEnvironment, osReplaceParcelEnvironment, osReplaceRegionEnvironment and osResetEnvironment, called from a
/// script, with the core environment module behind them. The land is two strips: west (x &lt; 128), where the prim is, is its
/// owner's; east is a stranger's. The prim holds a day cycle, a sky, two unreadable settings assets and a notecard.
/// </summary>
// Test grouping: no process-wide state, so the class runs in parallel.
public class OsslReplaceEnvironmentTests : IDisposable
{
    private const string Default = "New Daycycle", Loaded = "Test day";
    private const int Length = 14400, Offset = 57600;   // 4 hours, and 8 hours before the day's start
    private static readonly Vector3 Own = new(40, 128, 25), Other = new(200, 128, 25);

    private readonly SchedulerHarness H;
    private readonly StripLand m_land;
    private readonly EnvironmentModule m_module = new();
    private readonly List<string> m_refreshed = new();
    private readonly UUID m_owner = UUID.Random();
    private bool m_estateRights = true;

    public OsslReplaceEnvironmentTests()
    {
        H = new SchedulerHarness(cfg =>
        {
            var ossl = cfg.AddConfig("OSSL");
            ossl.Set("OSFunctionThreatLevel", "Moderate");
        });
        m_land = new StripLand(H.Scene, (128, m_owner), (256, UUID.Random()));
        H.Scene.LandChannel = m_land;
        H.Scene.RegisterModuleInterface(Fake<IEstateModule>.Create((_, _) => null));
        H.Scene.RegisterModuleInterface(Fake<IEventQueue>.Create((_, _) => null));
        var config = new IniConfigSource();
        config.AddConfig("ClientStack.LindenCaps").Set("Cap_EnvironmentSettings", "localhost");
        SceneHelpers.SetupSceneModules(H.Scene, config, m_module);
        m_module.StoreOnRegion(Environment(Default));
        // The same module, with what it is asked to show noted
        H.Scene.UnregisterModuleInterface<IEnvironmentModule>(m_module);
        H.Scene.RegisterModuleInterface(Fake<IEnvironmentModule>.Create((method, args) =>
        {
            if (method.Name.StartsWith("Windlight"))
                lock (m_refreshed) m_refreshed.Add(method.Name + " " + string.Join(" ", args.Select(a => a is IScenePresence sp ? sp.UUID : a)));
            return method.Invoke(m_module, args);
        }));

        H.Scene.RegionInfo.EstateSettings.AllowEnvironmentOverride = true;
        H.Scene.Permissions.OnIssueEstateCommand += (user, ownerCommand) => m_estateRights && user == m_owner && ownerCommand;
        H.Scene.Permissions.OnEditParcelProperties += (user, parcel, power, manager) =>
            user == parcel.LandData.OwnerID && power == GroupPowers.AllowEnvironment && manager;
        H.Prim.OwnerID = m_owner;
        H.Prim.ParentGroup.UpdateGroupPosition(Own);

        AddItem("day", AssetType.Settings, OSDParser.SerializeLLSDXmlBytes(Cycle(Loaded)));
        AddItem("sky", AssetType.Settings, m_module.GetDefaultAssetData(0));
        AddItem("broken", AssetType.Settings, Encoding.UTF8.GetBytes("{'type':'daycycle','tracks':["));
        OSDMap damaged = Cycle("damaged");
        damaged["tracks"] = new OSDArray { new OSDArray { 1 } };   // a day cycle until its tracks are read
        AddItem("damaged", AssetType.Settings, OSDParser.SerializeLLSDXmlBytes(damaged));
        AddItem("notecard", AssetType.Notecard, OSDParser.SerializeLLSDXmlBytes(Cycle(Loaded)));
    }

    public void Dispose() => H.Dispose();

    private OSDMap Cycle(string name)
    {
        var map = (OSDMap)OSDParser.Deserialize(m_module.GetDefaultAssetData(2));
        map["name"] = name;
        return map;
    }

    private ViewerEnvironment Environment(string cycle)
    {
        var env = new ViewerEnvironment { DayLength = Length, DayOffset = Offset };
        Assert.True(env.CycleFromOSD(Cycle(cycle)));
        return env;
    }

    private static string CycleName(ViewerEnvironment env) => ((OSDMap)((OSDMap)env.ToOSD())["day_cycle"])["name"].AsString();

    private void AddItem(string name, AssetType type, byte[] data)
    {
        var asset = new AssetBase(UUID.Random(), name, (sbyte)type, m_owner.ToString()) { Data = data };
        H.Scene.AssetService.Store(asset);
        H.Prim.Inventory.AddInventoryItem(new TaskInventoryItem
            { ItemID = UUID.Random(), AssetID = asset.FullID, Name = name, Type = (int)type, InvType = (int)InventoryType.Settings, OwnerID = m_owner }, false);
    }

    private ViewerEnvironment Region => H.Scene.RegionEnvironment;
    private LandData OwnLand => m_land.Parcels[0].LandData;

    /// <summary>What the call answers a script, with the refreshes it caused left in <see cref="m_refreshed"/>.</summary>
    private int Call(string call)
    {
        m_refreshed.Clear();
        H.ClearSaid(UUID.Zero);
        H.RezScript("default { state_entry() { llSay(99, \"rc=\" + (string)" + call + "); } }");
        Assert.True(H.PumpUntil(() => H.Said.Any(s => s.StartsWith("rc=")), TestWait.Default), "no answer: " + string.Join(" | ", H.Said));
        Assert.DoesNotContain(H.SaidOn, s => s.Channel == 0x7FFFFFFF);
        return int.Parse(H.Said.First(s => s.StartsWith("rc=")).Substring(3));
    }

    // ------------------------------------------------------------------ parcel

    [Fact]
    public void AParcelGetsTheDayCycleNamedAndKeepsTheRegionsDay()
    {
        Assert.Equal(1, Call("osReplaceParcelEnvironment(5, \"day\")"));
        Assert.Equal(Loaded, CycleName(OwnLand.Environment));
        Assert.Equal((Length, Offset), (OwnLand.Environment.DayLength, OwnLand.Environment.DayOffset));
        Assert.Null(m_land.Parcels[1].LandData.Environment);
        Assert.Equal(Default, CycleName(Region));
        Assert.Equal(new[] { "WindlightRefresh 5 False" }, m_refreshed);
    }

    [Fact]
    public void AParcelsOwnDayStaysAndAKeyNamesTheAssetToo()
    {
        var own = Environment("its own");
        own.DayLength = 36000;
        m_land.Parcels[0].StoreEnvironment(own);
        string key = H.Prim.Inventory.GetInventoryItem("day").AssetID.ToString();
        Assert.Equal(1, Call($"osReplaceParcelEnvironment(0, \"{key}\")"));
        Assert.Equal((Loaded, 36000), (CycleName(OwnLand.Environment), OwnLand.Environment.DayLength));
    }

    [Theory]
    [InlineData("missing", -4)]
    [InlineData("notecard", -4)]
    [InlineData("sky", -5)]
    [InlineData("broken", -5)]
    [InlineData("damaged", -5)]
    [InlineData("", 1)]
    [InlineData("00000000-0000-0000-0000-000000000000", 1)]
    public void WhatIsNoDayCycleLeavesTheParcelAsItWas(string daycycle, int answer)
    {
        m_land.Parcels[0].StoreEnvironment(Environment("its own"));
        Assert.Equal(answer, Call($"osReplaceParcelEnvironment(0, \"{daycycle}\")"));
        Assert.Equal("its own", CycleName(OwnLand.Environment));
        Assert.Empty(m_refreshed);
    }

    [Theory]
    [InlineData("osReplaceParcelEnvironment(0, \"day\")")]
    [InlineData("osResetEnvironment(1, 0)")]
    public void AParcelNeedsTheEstatesLeaveAndTheRightToChangeIt(string call)
    {
        foreach (var parcel in m_land.Parcels) parcel.StoreEnvironment(Environment("its own"));
        H.Scene.RegionInfo.EstateSettings.AllowEnvironmentOverride = false;
        Assert.Equal(-1, Call(call));
        H.Scene.RegionInfo.EstateSettings.AllowEnvironmentOverride = true;
        H.Prim.ParentGroup.UpdateGroupPosition(Other);
        Assert.Equal(-3, Call(call));
        Assert.Empty(m_refreshed);
        Assert.All(m_land.Parcels, p => Assert.Equal("its own", CycleName(p.LandData.Environment)));
    }

    [Fact]
    public void WithoutAParcelUnderThePrimThereIsNoneToChange()
    {
        UUID item = H.RezScript("default { state_entry() { llSay(99, \"ready\"); } }");
        Assert.True(H.PumpUntil(() => H.Said.Contains("ready"), TestWait.Default));
        H.Scene.LandChannel = Fake<ILandChannel>.Create((_, _) => null);
        Assert.Equal(-2, H.ApiFor(item).osReplaceParcelEnvironment(0, "day"));
        Assert.Equal(-2, H.ApiFor(item).osResetEnvironment(1, 0));
    }

    // ------------------------------------------------------------------ region

    [Fact]
    public void TheRegionGetsTheDayCycleTheDayAndTheAltitudesInOrder()
    {
        Assert.Equal(1, Call("osReplaceRegionEnvironment(7, \"day\", 6.0, -8.5, 1500.0, 500.0, 800.0)"));
        Assert.Equal(Loaded, CycleName(Region));
        Assert.Equal((6 * 3600, 55800), (Region.DayLength, Region.DayOffset));   // 15.5 hours: 8.5 before the next day
        Assert.Equal(new[] { 500f, 800f, 1500f }, Region.Altitudes);
        Assert.Equal(new[] { "WindlightRefresh 7 True" }, m_refreshed);
        Assert.Null(OwnLand.Environment);
    }

    public static TheoryData<string, int, int, float[]> Numbers => new()
    {
        { "168.0, 11.5, 0.0, 0.0, 0.0", 168 * 3600, 41400, new[] { 1000f, 2000f, 3000f } },
        { "0.0, 0.0, 0.0, 0.0, 0.0", Length, 86400, new[] { 1000f, 2000f, 3000f } },
        { "0.0, 99.0, 10.0, 0.0, 0.0", Length, Offset, new[] { 10f, 2000f, 3000f } },
        { "0.0, 99.0, 0.0, 0.0, 3999.0", Length, Offset, new[] { 1000f, 2000f, 3999f } },
        { "0.0, 99.0, 0.0, 5000.0, 2500.0", Length, Offset, new[] { 1000f, 2000f, 2500f } },   // each altitude on its own
    };

    [Theory]
    [MemberData(nameof(Numbers))]
    public void EachNumberInItsRangeIsUsedAndTheDayCycleIsKept(string numbers, int length, int offset, float[] altitudes)
    {
        Assert.Equal(1, Call($"osReplaceRegionEnvironment(0, \"\", {numbers})"));
        Assert.Equal((Default, length, offset), (CycleName(Region), Region.DayLength, Region.DayOffset));
        Assert.Equal(altitudes, Region.Altitudes);
        Assert.Single(m_refreshed);
    }

    [Theory]
    [InlineData("3.9, 11.6, 0.0, 4000.0, 5000.0")]            // all out of their ranges
    [InlineData("168.1, -11.6, -1.0, -1.0, -1.0")]
    [InlineData("4.0, -8.0, 1000.0, 2000.0, 3000.0")]         // what the region has already
    public void NumbersThatChangeNothingStoreNothing(string numbers)
    {
        ViewerEnvironment before = Region;
        Assert.Equal(1, Call($"osReplaceRegionEnvironment(0, NULL_KEY, {numbers})"));
        Assert.Same(before, Region);
        Assert.Empty(m_refreshed);
    }

    [Theory]
    [InlineData("missing", -4)]
    [InlineData("notecard", -4)]
    [InlineData("sky", -5)]
    [InlineData("broken", -5)]
    [InlineData("damaged", -5)]
    public void WhatIsNoDayCycleLeavesTheRegionAsItWas(string daycycle, int answer)
    {
        ViewerEnvironment before = Region;
        Assert.Equal(answer, Call($"osReplaceRegionEnvironment(0, \"{daycycle}\", 6.0, 1.0, 10.0, 20.0, 30.0)"));
        Assert.Same(before, Region);
        Assert.Empty(m_refreshed);
    }

    [Theory]
    [InlineData("osReplaceRegionEnvironment(0, \"day\", 6.0, 1.0, 10.0, 20.0, 30.0)")]
    [InlineData("osResetEnvironment(0, 0)")]
    public void TheRegionNeedsTheEstatesRights(string call)
    {
        m_estateRights = false;
        ViewerEnvironment before = Region;
        Assert.Equal(-3, Call(call));
        Assert.Same(before, Region);
        Assert.Empty(m_refreshed);
    }

    // ------------------------------------------------------------------ rights that go meanwhile

    /// <summary>Runs <paramref name="then"/> when a settings asset is fetched, before the caller has it.</summary>
    private void WhenTheAssetIsFetched(Action then)
    {
        IAssetService real = H.Scene.AssetService;
        string day = H.Prim.Inventory.GetInventoryItem("day").AssetID.ToString();
        typeof(Scene).GetField("m_AssetService", BindingFlags.NonPublic | BindingFlags.Instance)!.SetValue(H.Scene,
            Fake<IAssetService>.Create((method, args) =>
            {
                if (method.Name == nameof(IAssetService.Get) && args[0] is string id && id == day) then();
                return method.Invoke(real, args);
            }));
    }

    [Fact]
    public void LandThatChangesHandsWhileTheAssetIsFetchedIsLeftAlone()
    {
        m_land.Parcels[0].StoreEnvironment(Environment("its own"));
        WhenTheAssetIsFetched(() => OwnLand.OwnerID = UUID.Random());
        Assert.Equal(-3, Call("osReplaceParcelEnvironment(0, \"day\")"));
        Assert.Equal("its own", CycleName(OwnLand.Environment));
        Assert.Empty(m_refreshed);
    }

    [Fact]
    public void RightsLostWhileTheAssetIsFetchedLeaveTheRegionAlone()
    {
        ViewerEnvironment before = Region;
        WhenTheAssetIsFetched(() => m_estateRights = false);
        Assert.Equal(-3, Call("osReplaceRegionEnvironment(0, \"day\", 6.0, 1.0, 10.0, 20.0, 30.0)"));
        Assert.Same(before, Region);
        Assert.Empty(m_refreshed);
    }

    [Fact]
    public void ADeletedObjectChangesNothing()
    {
        UUID item = H.RezScript("default { state_entry() { llSay(99, \"ready\"); } }");
        Assert.True(H.PumpUntil(() => H.Said.Contains("ready"), TestWait.Default));
        var api = H.ApiFor(item);
        m_land.Parcels[0].StoreEnvironment(Environment("its own"));
        ViewerEnvironment before = Region;
        H.Scene.DeleteSceneObject(H.Prim.ParentGroup, false);
        Assert.Equal(-2, api.osReplaceParcelEnvironment(0, "day"));
        Assert.Equal(-3, api.osReplaceRegionEnvironment(0, "day", 6f, 1f, 10f, 20f, 30f));
        Assert.Equal(-2, api.osResetEnvironment(1, 0));
        Assert.Equal(-3, api.osResetEnvironment(0, 0));
        Assert.Equal("its own", CycleName(OwnLand.Environment));
        Assert.Same(before, Region);
        Assert.Empty(m_refreshed);
    }

    // ------------------------------------------------------------------ reset

    [Fact]
    public void ResettingAParcelOrTheRegionTakesOnlyThatOneAway()
    {
        m_land.Parcels[0].StoreEnvironment(Environment("its own"));
        Assert.Equal(1, Call("osResetEnvironment(1, 4)"));
        Assert.Null(OwnLand.Environment);
        Assert.NotNull(Region);
        Assert.Equal(new[] { "WindlightRefresh 4 False" }, m_refreshed);
        Assert.Equal(1, Call("osResetEnvironment(1, 4)"));   // nothing left to take away
        Assert.Empty(m_refreshed);

        m_land.Parcels[0].StoreEnvironment(Environment("its own"));
        Assert.Equal(1, Call("osResetEnvironment(0, 6)"));
        Assert.Null(Region);
        Assert.NotNull(OwnLand.Environment);
        Assert.Equal(new[] { "WindlightRefresh 6 True" }, m_refreshed);
    }

    [Fact]
    public void WithoutAnEnvironmentModuleNothingIsDone()
    {
        using var bare = new ApiCallRig(cfg => cfg.AddConfig("OSSL").Set("OSFunctionThreatLevel", "Moderate"));
        Assert.Null(bare.H.Scene.RequestModuleInterface<IEnvironmentModule>());
        Assert.Equal(-5, bare.Api.osResetEnvironment(0, 0));
        Assert.Equal(-5, bare.Api.osReplaceRegionEnvironment(0, "", 6f, 0f, 0f, 0f, 0f));
        Assert.Equal(-5, bare.Api.osReplaceAgentEnvironment(bare.AddAvatar().UUID.ToString(), 0, ""));
    }

    /// <summary>Loading a settings asset and saving a region's or parcel's environment may take long: not on the script thread.</summary>
    [Fact]
    public void WhatAsksAServiceLeavesTheScriptThread()
    {
        using var r = new ApiCallRig();
        var advisor = (InWorldz.Phlox.Glue.ISyscallDeferralAdvisor)r.Api;
        string agent = UUID.Random().ToString(), none = UUID.Zero.ToString();
        Assert.True(advisor.NeedsService("osReplaceAgentEnvironment", new object[] { agent, 0, "day" }));
        Assert.False(advisor.NeedsService("osReplaceAgentEnvironment", new object[] { agent, 0, none }));
        Assert.True(advisor.NeedsService("osReplaceParcelEnvironment", new object[] { 0, "day" }));
        Assert.False(advisor.NeedsService("osReplaceParcelEnvironment", new object[] { 0, "" }));
        Assert.True(advisor.NeedsService("osReplaceRegionEnvironment", new object[] { 0, "", 6f, 0f, 0f, 0f, 0f }));
        Assert.True(advisor.NeedsService("osResetEnvironment", new object[] { 0, 0 }));
        Assert.True(advisor.NeedsService("osResetEnvironment", new object[] { 1, 0 }));
        foreach (string give in new[] { "osGiveLinkInventory", "osGiveLinkInventoryList" })
        {
            Assert.True(advisor.NeedsService(give, new object[] { 1, agent, "x", ApiCallRig.L("y") }));
            Assert.False(advisor.NeedsService(give, new object[] { 1, r.H.Prim.UUID.ToString(), "x", ApiCallRig.L("y") }));
        }
    }

    // ------------------------------------------------------------------ one avatar

    [Fact]
    public void AnAvatarGetsTheDayCycleAndLosesItAgain()
    {
        var sp = SceneHelpers.AddScenePresence(H.Scene, UUID.Random());
        Assert.Equal(1, Call($"osReplaceAgentEnvironment(\"{sp.UUID}\", 3, \"day\")"));
        Assert.Equal((Loaded, Length), (CycleName(sp.Environment), sp.Environment.DayLength));
        Assert.Equal(new[] { $"WindlightRefreshForced {sp.UUID} 3" }, m_refreshed);
        Assert.Equal(Default, CycleName(Region));
        foreach (string none in new[] { "\"\"", "NULL_KEY" })
        {
            sp.Environment = Environment("shown");
            Assert.Equal(1, Call($"osReplaceAgentEnvironment(\"{sp.UUID}\", 2, {none})"));
            Assert.Null(sp.Environment);
            Assert.Equal(new[] { $"WindlightRefreshForced {sp.UUID} 2" }, m_refreshed);
        }
    }

    [Theory]
    [InlineData("missing", -3)]
    [InlineData("notecard", -3)]
    [InlineData("sky", -3)]
    [InlineData("broken", -5)]
    [InlineData("damaged", -5)]
    public void WhatIsNoDayCycleLeavesWhatTheAvatarSees(string daycycle, int answer)
    {
        var sp = SceneHelpers.AddScenePresence(H.Scene, UUID.Random());
        ViewerEnvironment shown = Environment("shown");
        sp.Environment = shown;
        Assert.Equal(answer, Call($"osReplaceAgentEnvironment(\"{sp.UUID}\", 0, \"{daycycle}\")"));
        Assert.Same(shown, sp.Environment);
        Assert.Empty(m_refreshed);
    }

    [Fact]
    public void AKeyThatIsNoAvatarHereIsAnswered()
    {
        foreach (string key in new[] { "x", UUID.Random().ToString(), H.Prim.UUID.ToString() })
            Assert.Equal(-4, Call($"osReplaceAgentEnvironment(\"{key}\", 0, \"day\")"));
    }

    [Fact]
    public void ARefusalByTheThreatLevelIsAnsweredAndNoError()
    {
        using var low = new ApiCallRig(cfg => cfg.AddConfig("OSSL").Set("OSFunctionThreatLevel", "Low"));
        var sp = low.AddAvatar();
        Assert.Equal(-2, low.Api.osReplaceAgentEnvironment(sp.UUID.ToString(), 0, ""));
        Assert.Empty(low.Errors);
    }
}
