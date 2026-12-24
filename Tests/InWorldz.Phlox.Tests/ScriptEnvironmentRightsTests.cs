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
    private int Run(Rig r, string function, string pos)
    {
        r.H.RezScript("default { state_entry() { llSay(0, \"r=\" + (string)" + Call(function, pos) + "); } }");
        Assert.True(r.H.PumpUntil(() => r.H.Said.Any(s => s.StartsWith("r=")), TestWait.Default),
            "the script never answered: " + string.Join(" | ", r.H.Said));
        _out.WriteLine(string.Join("\n", r.H.Said));
        return int.Parse(r.H.Said.First(s => s.StartsWith("r=")).Substring(2));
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
}
