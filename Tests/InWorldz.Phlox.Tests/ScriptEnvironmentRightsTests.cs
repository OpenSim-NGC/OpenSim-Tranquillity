/* Copyright (c) 2026 Legion Builds
 *
 * This Source Code Form is subject to the terms of the Mozilla Public
 * License, v. 2.0. If a copy of the MPL was not distributed with this
 * file, You can obtain one at https://mozilla.org/MPL/2.0/.
 */

using System.Reflection;
using Nini.Config;
using OpenMetaverse;
using OpenSim.Framework;
using OpenSim.Region.CoreModules.World.LightShare;
using OpenSim.Region.Framework.Interfaces;
using OpenSim.Tests.Common;
using Xunit;

namespace InWorldz.Phlox.Tests;

/// <summary>
/// Who llSetEnvironment and llReplaceEnvironment may change the environment for, by the rules of the SL wiki:
/// a position of &lt;-1, -1, z&gt; is the whole region and needs an estate owner or manager (or a god); any other
/// position is the parcel there and needs the right to change that parcel's environment.
/// The land is two strips: west (x &lt; 128) owned by the object's owner, east owned by a stranger.
/// </summary>
public class ScriptEnvironmentRightsTests
{
    private const string Region = "<-1.0, -1.0, -1.0>", Own = "<40.0, 128.0, 25.0>", Other = "<200.0, 128.0, 25.0>";
    private const int NewLength = 20000, NewOffset = 3600;

    private readonly ITestOutputHelper _out;
    public ScriptEnvironmentRightsTests(ITestOutputHelper o) => _out = o;

    private sealed class Rig : IDisposable
    {
        public SchedulerHarness H;
        public StripLand Land;
        public IEnvironmentModule Env;
        public UUID Owner, God;
        public ILandObject OwnLand => Land.Parcels[0];
        public ILandObject OtherLand => Land.Parcels[1];
        public (int, int) RegionDay => (Env.GetRegionDayLength(), Env.GetRegionDayOffset());
        public void Dispose() => H.Dispose();
    }

    public class Unused : DispatchProxy
    {
        protected override object Invoke(MethodInfo targetMethod, object[] args)
            => targetMethod.ReturnType.IsValueType && targetMethod.ReturnType != typeof(void)
                ? Activator.CreateInstance(targetMethod.ReturnType) : null;
    }

    private static Rig NewRig(bool parcelOverrides = true)
    {
        var h = new SchedulerHarness();
        var r = new Rig { H = h, Owner = UUID.Random(), God = UUID.Random() };
        r.Land = new StripLand(h.Scene, (128, r.Owner), (256, UUID.Random()));
        h.Scene.LandChannel = r.Land;
        // The module only finishes loading when the region has an estate module and an event queue.
        h.Scene.RegisterModuleInterface<IEstateModule>(DispatchProxy.Create<IEstateModule, Unused>());
        h.Scene.RegisterModuleInterface<IEventQueue>(DispatchProxy.Create<IEventQueue, Unused>());
        var module = new EnvironmentModule();
        var config = new IniConfigSource();
        config.AddConfig("ClientStack.LindenCaps").Set("Cap_EnvironmentSettings", "localhost");
        SceneHelpers.SetupSceneModules(h.Scene, config, module);
        r.Env = module;
        // The region's own environment, so no test reads the module's shared default.
        module.StoreOnRegion(new ViewerEnvironment { DayLength = 14400, DayOffset = 57600 });
        // Without a permissions module Scene.Permissions.IsGod answers yes for everybody.
        h.Scene.Permissions.OnIsAdministrator += id => id == r.God;
        h.Scene.RegionInfo.EstateSettings.EstateOwner = UUID.Random();
        h.Scene.RegionInfo.EstateSettings.AllowEnvironmentOverride = parcelOverrides;
        h.Prim.OwnerID = r.Owner;
        h.Prim.ParentGroup.UpdateGroupPosition(new Vector3(40, 128, 25));
        return r;
    }

    private static string Call(string function, string pos) => function == "llSetEnvironment"
        ? $"llSetEnvironment({pos}, [200, {NewLength}, 201, {NewOffset}])"
        : $"llReplaceEnvironment({pos}, \"\", -1, {NewLength}, {NewOffset})";

    /// <summary>The value the script got back.</summary>
    private int Run(Rig r, string function, string pos) => int.Parse(Answer(r, "(string)" + Call(function, pos)));

    /// <summary>What the script says of a string expression.</summary>
    private string Answer(Rig r, string expression)
    {
        r.H.ClearSaid(UUID.Zero);
        r.H.RezScript("default { state_entry() { llSay(0, \"r=\" + " + expression + "); } }");
        Assert.True(r.H.PumpUntil(() => r.H.Said.Any(s => s.StartsWith("r=")), TestWait.Default),
            "the script never answered: " + string.Join(" | ", r.H.Said));
        _out.WriteLine(string.Join("\n", r.H.Said));
        return r.H.Said.First(s => s.StartsWith("r=")).Substring(2);
    }

    [Theory]
    [InlineData("llSetEnvironment")]
    [InlineData("llReplaceEnvironment")]
    public void ARegionChangeNeedsEstateRights(string function)
    {
        using var r = NewRig();
        var before = r.RegionDay;

        int result = Run(r, function, Region);

        Assert.Equal(before, r.RegionDay);
        Assert.Equal(-9, result); // ENV_NO_PERMISSIONS
        Assert.Null(r.OwnLand.LandData.Environment);
    }

    [Theory]
    [InlineData("llSetEnvironment")]
    [InlineData("llReplaceEnvironment")]
    public void AParcelOwnerChangesTheirOwnParcelOnly(string function)
    {
        using var r = NewRig();
        r.OwnLand.LandData.Environment = new ViewerEnvironment { DayLength = 14400, DayOffset = 57600 };
        var before = r.RegionDay;

        int result = Run(r, function, Own);

        Assert.Equal(before, r.RegionDay);
        Assert.Equal(1, result);
        Assert.NotNull(r.OwnLand.LandData.Environment);
        Assert.Equal(NewLength, r.OwnLand.LandData.Environment.DayLength);
        Assert.Equal(NewOffset, r.OwnLand.LandData.Environment.DayOffset);
        Assert.Null(r.OtherLand.LandData.Environment);
    }

    [Theory]
    [InlineData("llSetEnvironment")]
    [InlineData("llReplaceEnvironment")]
    public void AParcelWithoutItsOwnEnvironmentIsNotChanged(string function)
    {
        using var r = NewRig();
        var before = r.RegionDay;

        int result = Run(r, function, Own);

        Assert.Equal(before, r.RegionDay);
        Assert.Equal(-3, result); // ENV_NO_ENVIRONMENT
        Assert.Null(r.OwnLand.LandData.Environment);
    }

    [Theory]
    [InlineData("llSetEnvironment")]
    [InlineData("llReplaceEnvironment")]
    public void TheParcelCheckedIsTheOneAtThePositionNotTheObjects(string function)
    {
        using var r = NewRig();
        var before = r.RegionDay;

        int result = Run(r, function, Other);

        Assert.Equal(before, r.RegionDay);
        Assert.Equal(-9, result);
        Assert.Null(r.OtherLand.LandData.Environment);
        Assert.Null(r.OwnLand.LandData.Environment);
    }

    [Theory]
    [InlineData("llSetEnvironment")]
    [InlineData("llReplaceEnvironment")]
    public void AParcelChangeIsRefusedWhenTheEstateForbidsParcelEnvironments(string function)
    {
        using var r = NewRig(parcelOverrides: false);
        var before = r.RegionDay;

        int result = Run(r, function, Own);

        Assert.Equal(before, r.RegionDay);
        Assert.Equal(-9, result);
        Assert.Null(r.OwnLand.LandData.Environment);
    }

    [Theory]
    [InlineData("llSetEnvironment", "manager")]
    [InlineData("llReplaceEnvironment", "manager")]
    [InlineData("llSetEnvironment", "estate owner")]
    [InlineData("llReplaceEnvironment", "estate owner")]
    [InlineData("llSetEnvironment", "god")]
    [InlineData("llReplaceEnvironment", "god")]
    public void EstateRightsChangeTheRegion(string function, string who)
    {
        using var r = NewRig();
        var estate = r.H.Scene.RegionInfo.EstateSettings;
        if (who == "manager") estate.AddEstateManager(r.Owner);
        else if (who == "estate owner") estate.EstateOwner = r.Owner;
        else r.God = r.Owner;

        int result = Run(r, function, Region);

        Assert.Equal(1, result);
        Assert.Equal((NewLength, NewOffset), r.RegionDay);
        Assert.Null(r.OwnLand.LandData.Environment);
    }

    // What each rule gives is ScriptEnvironment, tested with the shared script API; this is that Phlox uses it.
    [Fact]
    public void llGetEnvironment_ReadsTheEnvironmentThatIsSet()
    {
        using var r = NewRig();
        r.OwnLand.LandData.Environment = new ViewerEnvironment { DayLength = NewLength, DayOffset = NewOffset };

        // Day length, day offset, seconds into the day
        Assert.Matches(@"^20000\|3600\|[\d.]+$", Answer(r, $"llDumpList2String(llGetEnvironment({Own}, [ENVIRONMENT_DAYINFO]), \"|\")"));
        Assert.Matches(@"^14400\|57600\|[\d.]+$", Answer(r, $"llDumpList2String(llGetEnvironment({Region}, [ENVIRONMENT_DAYINFO]), \"|\")"));

        // Every type a value can have gets to the script: vector, float, integer, rotation
        string types = Answer(r, $"(string)llGetListEntryType(llGetEnvironment({Region}, [SKY_CLOUDS]), 0) + "
            + $"(string)llGetListEntryType(llGetEnvironment({Region}, [SKY_SUN]), 0) + "
            + $"(string)llGetListEntryType(llGetEnvironment({Region}, [WATER_FOG]), 1) + "
            + $"(string)llGetListEntryType(llGetEnvironment({Region}, [SKY_TEXTURE_DEFAULTS]), 0)");
        Assert.Equal("5621", types);

        Assert.Equal("0", Answer(r, $"(string)llGetListLength(llGetEnvironment({Region}, [99999, \"x\"]))"));
        Assert.Contains(r.H.Said, s => s.Contains("llGetEnvironment: unknown or unsupported parameter 99999"));
    }

    [Fact]
    public void llReplaceEnvironment_RemovesTheParcelsOwn_AndRefusesWhatItCannotLoad()
    {
        using var r = NewRig();
        r.OwnLand.LandData.Environment = new ViewerEnvironment { DayLength = 14400, DayOffset = 57600 };

        // It was said to have worked, with nothing loaded
        Assert.Equal("-5", Answer(r, $"(string)llReplaceEnvironment({Own}, \"sunset\", -1, -1, -1)"));
        Assert.NotNull(r.OwnLand.LandData.Environment);

        Assert.Equal("1", Answer(r, $"(string)llReplaceEnvironment({Own}, \"\", -1, -1, -1)"));
        Assert.Null(r.OwnLand.LandData.Environment);
    }

    [Fact]
    public void llSetEnvironment_OfWhichNothingWasApplied_IsNoSuccess()
    {
        using var r = NewRig();
        r.OwnLand.LandData.Environment = new ViewerEnvironment { DayLength = 14400, DayOffset = 57600 };

        Assert.Equal("-5", Answer(r, $"(string)llSetEnvironment({Own}, [SKY_GAMMA, 1.0])"));
        Assert.Equal("-5", Answer(r, $"(string)llSetEnvironment({Own}, [ENVIRONMENT_DAYINFO, 5])"));
    }

    [Fact]
    public void llSetGroundTexture_HasSecondLifesForm_AndTheOldOne()
    {
        using var r = NewRig();
        r.H.Scene.RegionInfo.EstateSettings.EstateOwner = r.Owner;
        UUID grass = UUID.Random(), rock = UUID.Random();
        var settings = r.H.Scene.RegionInfo.RegionSettings;

        Assert.Equal("0", Answer(r, $"(string)llSetGroundTexture([TERRAIN_DETAIL_2, \"{grass}\", TERRAIN_HEIGHT_RANGE_NE, 5, 9.5])"));
        Assert.Equal(grass, settings.TerrainTexture2);
        Assert.Equal((5.0, 9.5), (settings.Elevation1NE, settings.Elevation2NE));

        r.H.RezScript($"default {{ state_entry() {{ llSetGroundTexture(\"{rock}\", 3); llSay(0, \"old form\"); }} }}");
        Assert.True(r.H.PumpUntil(() => r.H.Said.Contains("old form"), TestWait.Default), string.Join(" | ", r.H.Said));
        Assert.Equal(rock, settings.TerrainTexture4);
    }

    [Fact]
    public void llSetGroundTexture_NeedsEstateRights()
    {
        using var r = NewRig();
        UUID before = r.H.Scene.RegionInfo.RegionSettings.TerrainTexture1;

        Answer(r, $"(string)llSetGroundTexture([TERRAIN_DETAIL_1, \"{UUID.Random()}\"])");

        Assert.Equal(before, r.H.Scene.RegionInfo.RegionSettings.TerrainTexture1);
        Assert.Contains(r.H.Said, s => s.Contains("llSetGroundTexture: requires estate manager permissions"));
    }
}
