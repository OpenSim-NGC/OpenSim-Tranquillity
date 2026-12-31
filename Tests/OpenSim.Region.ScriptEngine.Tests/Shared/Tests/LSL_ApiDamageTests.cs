/* Copyright (c) 2026 KanikaBreed
 *
 * This Source Code Form is subject to the terms of the Mozilla Public
 * License, v. 2.0. If a copy of the MPL was not distributed with this
 * file, You can obtain one at https://mozilla.org/MPL/2.0/.
 */

#nullable disable

using System.Reflection;
using Nini.Config;
using OpenMetaverse;
using OpenSim.Framework;
using OpenSim.Region.Framework.Interfaces;
using OpenSim.Region.Framework.Scenes;
using OpenSim.Region.ScriptEngine.Interfaces;
using OpenSim.Region.ScriptEngine.Shared;
using OpenSim.Region.ScriptEngine.Shared.Api;
using OpenSim.Tests.Common;

using LSL_Float = OpenSim.Region.ScriptEngine.Shared.LSL_Types.LSLFloat;
using LSL_Integer = OpenSim.Region.ScriptEngine.Shared.LSL_Types.LSLInteger;
using LSL_List = OpenSim.Region.ScriptEngine.Shared.LSL_Types.list;

namespace OpenSim.Region.ScriptEngine.Shared.Tests;

/// <summary>
/// Combat 2.0 in the Shared API: llDetectedDamage reports the pending entry
/// only inside on_damage / final_damage, and llAdjustDamage rewrites it only
/// when the engine gave the handler an adjustment door.
/// </summary>
public class LSL_ApiDamageTests
{
    private sealed class StubEngine : IScriptEngine
    {
        public StubEngine(Scene world) => World = world;
        public Scene World { get; }
        public DetectParams[] Detect { get; set; } = Array.Empty<DetectParams>();
        public IScriptModule ScriptModule => null;
        public IConfig Config => new IniConfigSource().AddConfig("XEngine");
        public IConfigSource ConfigSource => new IniConfigSource();
        public string ScriptEngineName => "Stub";
        public string ScriptEnginePath => "";
        public string ScriptClassName => typeof(LSL_Api).AssemblyQualifiedName;
        public string ScriptBaseClassName => typeof(LSL_Api).AssemblyQualifiedName;
        public string[] ScriptReferencedAssemblies => null;
        public ParameterInfo[] ScriptBaseClassParameters => null;
        public IScriptWorkItem QueueEventHandler(object parms) => null;
        public void CancelScriptEvent(UUID itemID, string eventName) { }
        public bool PostScriptEvent(UUID itemID, EventParams parms) => false;
        public bool PostObjectEvent(uint localID, EventParams parms) => false;
        public bool PostObjectLinksetDataEvent(uint localID, int action, ReadOnlySpan<char> name, ReadOnlySpan<char> value) => false;
        public DetectParams GetDetectParams(UUID item, int number) =>
            number >= 0 && number < Detect.Length ? Detect[number] : null;
        public void SetMinEventDelay(UUID itemID, double delay) { }
        public int GetStartParameter(UUID itemID) => 0;
        public void SetScriptState(UUID itemID, bool state, bool self) { }
        public bool GetScriptState(UUID itemID) => true;
        public void SetState(UUID itemID, string newState) { }
        public void ApiResetScript(UUID itemID) { }
        public void ResetScript(UUID itemID) { }
        public IScriptApi GetApi(UUID itemID, string name) => null;
        public void SleepScript(UUID itemID, int delay) { }
    }

    private static LSL_Api MakeApi(out StubEngine engine)
    {
        Scene scene = new SceneHelpers().SetupScene();
        SceneObjectPart part = SceneHelpers.AddSceneObject(scene).RootPart;
        engine = new StubEngine(scene);
        var api = new LSL_Api();
        api.Initialize(engine, part, new TaskInventoryItem { ItemID = UUID.Random() });
        return api;
    }

    [Fact]
    public void llDetectedDamage_DamageEvent_ReturnsAmountTypeAndOriginal()
    {
        LSL_Api api = MakeApi(out StubEngine engine);
        engine.Detect = new[]
        {
            new DetectParams
            {
                DamageEvent = true, Damage = 12.5f, DamageType = 3, OriginalDamage = 20f,
            },
        };

        LSL_List result = api.llDetectedDamage(new LSL_Integer(0));

        Assert.Equal(3, result.Length);
        Assert.Equal(12.5, ((LSL_Float)result.Data[0]).value);
        Assert.Equal(3, ((LSL_Integer)result.Data[1]).value);
        Assert.Equal(20.0, ((LSL_Float)result.Data[2]).value);
    }

    [Fact]
    public void llDetectedDamage_NotADamageEvent_ReturnsEmpty()
    {
        LSL_Api api = MakeApi(out StubEngine engine);
        engine.Detect = new[] { new DetectParams { Damage = 9f, DamageType = 1, OriginalDamage = 9f } };

        Assert.Equal(0, api.llDetectedDamage(new LSL_Integer(0)).Length);
        Assert.Equal(0, api.llDetectedDamage(new LSL_Integer(5)).Length);
    }

    [Fact]
    public void llAdjustDamage_WithAdjustmentDoor_RewritesAmount()
    {
        LSL_Api api = MakeApi(out StubEngine engine);
        float written = -1f;
        engine.Detect = new[]
        {
            new DetectParams
            {
                DamageEvent = true, Damage = 20f, OriginalDamage = 20f,
                AdjustDamage = (v, _, _) => written = v,
            },
        };

        api.llAdjustDamage(new LSL_Integer(0), new LSL_Float(4.5));

        Assert.Equal(4.5f, written);
    }

    private static LSL_Api MakeHealthApi(bool regionAllows, bool parcelAllows, out ScenePresence avatar)
    {
        LSL_Api api = MakeApi(out StubEngine engine);
        Scene scene = engine.World;
        scene.RegionInfo.RegionSettings.AllowDamage = regionAllows;
        var land = new LandChannelOfOneParcel(scene);
        if (parcelAllows)
            land.Parcel.LandData.Flags |= (uint)ParcelFlags.AllowDamage;
        else
            land.Parcel.LandData.Flags &= ~(uint)ParcelFlags.AllowDamage;
        scene.LandChannel = land;
        avatar = SceneHelpers.AddScenePresence(scene, UUID.Random());
        avatar.Invulnerable = false;
        avatar.setHealthWithUpdate(100f);
        return api;
    }

    private sealed class LandChannelOfOneParcel : TestLandChannel, ILandChannel
    {
        public LandChannelOfOneParcel(Scene scene) : base(scene) => Parcel = AllParcels()[0];
        public ILandObject Parcel { get; }
        ILandObject ILandChannel.GetLandObject(float x, float y) => Parcel;
        ILandObject ILandChannel.GetLandObject(Vector3 position) => Parcel;
        ILandObject ILandChannel.GetLandObject(int x, int y) => Parcel;
    }

    /// <summary>As in Phlox, and as llDamage: the region or the script's own parcel allows it.</summary>
    [Theory]
    [InlineData(true, false, 40f)]
    [InlineData(false, true, 40f)]
    [InlineData(false, false, 100f)]
    public void llSetHealth_WorksWhereDamageIsAllowed(bool region, bool parcel, float expected)
    {
        LSL_Api api = MakeHealthApi(region, parcel, out ScenePresence avatar);

        api.llSetHealth(avatar.UUID.ToString(), new LSL_Float(40.0));

        Assert.Equal(expected, avatar.Health);
    }

    /// <summary>The region's limits are for hits; setting the health is none.</summary>
    [Fact]
    public void llSetHealth_IsNotHeldByTheDamageLimit()
    {
        LSL_Api api = MakeHealthApi(true, true, out ScenePresence avatar);
        Assert.True(avatar.Scene.CombatSettings.TrySet("damage_limit", "5", out string error), error);

        api.llSetHealth(avatar.UUID.ToString(), new LSL_Float(40.0));

        Assert.Equal(40f, avatar.Health);
    }

    [Fact]
    public void llSetHealth_NotANumber_ChangesNothing()
    {
        LSL_Api api = MakeHealthApi(true, true, out ScenePresence avatar);

        api.llSetHealth(avatar.UUID.ToString(), new LSL_Float(double.NaN));

        Assert.Equal(100f, avatar.Health);
    }

    /// <summary>A heal between reading the health and applying the difference would leave another value than asked for.</summary>
    [Fact]
    public void llSetHealth_NothingElseChangesTheHealthMeanwhile()
    {
        LSL_Api api = MakeHealthApi(true, true, out ScenePresence avatar);
        System.Threading.Tasks.Task heal = null;
        bool healedMeanwhile = false;
        avatar.Scene.EventManager.OnAvatarDamage += (_, _) =>
        {
            heal = System.Threading.Tasks.Task.Run(() => avatar.Heal(5f));
            healedMeanwhile = heal.Wait(300);
        };

        api.llSetHealth(avatar.UUID.ToString(), new LSL_Float(40.0));

        Assert.NotNull(heal);
        Assert.False(healedMeanwhile);
        Assert.True(heal.Wait(10000));
        Assert.Equal(45f, avatar.Health);
    }
}
