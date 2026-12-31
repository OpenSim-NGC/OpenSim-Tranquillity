/* Copyright (c) 2026 KanikaBreed
 *
 * This Source Code Form is subject to the terms of the Mozilla Public
 * License, v. 2.0. If a copy of the MPL was not distributed with this
 * file, You can obtain one at https://mozilla.org/MPL/2.0/.
 */

#nullable disable

using System.Collections.Concurrent;
using System.Reflection;
using Nini.Config;
using OpenMetaverse;
using OpenMetaverse.StructuredData;
using OpenSim.Framework;
using OpenSim.Region.CoreModules.World.Land;
using OpenSim.Region.Framework.Interfaces;
using OpenSim.Region.Framework.Scenes;
using OpenSim.Region.ScriptEngine.Interfaces;
using OpenSim.Region.ScriptEngine.Shared.Api;
using OpenSim.Region.ScriptEngine.Shared.ScriptBase;
using OpenSim.Region.ScriptEngine.Yengine.Tests;
using OpenSim.Tests.Common;

using LSL_Float = OpenSim.Region.ScriptEngine.Shared.LSL_Types.LSLFloat;
using LSL_Integer = OpenSim.Region.ScriptEngine.Shared.LSL_Types.LSLInteger;
using LSL_List = OpenSim.Region.ScriptEngine.Shared.LSL_Types.list;
using LSL_Rotation = OpenSim.Region.ScriptEngine.Shared.LSL_Types.Quaternion;
using LSL_String = OpenSim.Region.ScriptEngine.Shared.LSL_Types.LSLString;
using LSL_Vector = OpenSim.Region.ScriptEngine.Shared.LSL_Types.Vector3;

namespace OpenSim.Region.ScriptEngine.Shared.Tests;

/// <summary>
/// llGetEnvironment and llSetGroundTexture have Second Life's names, shapes and values, and a change of the ground
/// reaches the viewers.
/// </summary>
public class LSL_ApiGroundAndSkyTests
{
    /// <summary>The names and values of LL's lsl_definitions</summary>
    private static readonly Dictionary<string, int> s_constants = new()
    {
        { "SKY_TEXTURE_DEFAULTS", 1 },
        { "SKY_LIGHT", 8 },
        { "WATER_TEXTURE_DEFAULTS", 103 },
        { "ENVIRONMENT_DAYINFO", 200 },
        { "TERRAIN_DETAIL_1", 0 },
        { "TERRAIN_DETAIL_2", 1 },
        { "TERRAIN_DETAIL_3", 2 },
        { "TERRAIN_DETAIL_4", 3 },
        { "TERRAIN_HEIGHT_RANGE_SW", 4 },
        { "TERRAIN_HEIGHT_RANGE_SE", 5 },
        { "TERRAIN_HEIGHT_RANGE_NW", 6 },
        { "TERRAIN_HEIGHT_RANGE_NE", 7 },
        { "TERRAIN_PBR_SCALE_1", 8 },
        { "TERRAIN_PBR_SCALE_2", 9 },
        { "TERRAIN_PBR_SCALE_3", 10 },
        { "TERRAIN_PBR_SCALE_4", 11 },
        { "TERRAIN_PBR_ROTATION_1", 12 },
        { "TERRAIN_PBR_ROTATION_2", 13 },
        { "TERRAIN_PBR_ROTATION_3", 14 },
        { "TERRAIN_PBR_ROTATION_4", 15 },
        { "TERRAIN_PBR_OFFSET_1", 16 },
        { "TERRAIN_PBR_OFFSET_2", 17 },
        { "TERRAIN_PBR_OFFSET_3", 18 },
        { "TERRAIN_PBR_OFFSET_4", 19 },
    };

    [Fact]
    public void Constants_HaveSecondLifesValues()
    {
        foreach ((string name, int value) in s_constants)
        {
            FieldInfo field = typeof(ScriptBaseClass).GetField(name);
            Assert.True(field is not null, name + " is missing");
            Assert.True(value.Equals(field.GetValue(null)), name + " is " + field.GetValue(null));
        }
    }

    [Fact]
    public void Constants_CanBeUsedInAScript()
    {
        Assert.Empty(YEngineCompiler.CompileUseOf(s_constants.Keys));
    }

    // Answers what a test sets, counts the calls, and gives the default of its type for the rest
    public class Stub : DispatchProxy
    {
        public readonly Dictionary<string, object> Answers = [];
        public readonly List<string> Calls = [];
        public readonly Dictionary<string, object[]> LastArguments = [];
        public readonly ConcurrentDictionary<string, Action> OnCall = [];

        public static T Of<T>(out Stub stub) where T : class
        {
            T proxy = Create<T, Stub>();
            stub = (Stub)(object)proxy;
            return proxy;
        }

        protected override object Invoke(MethodInfo method, object[] args)
        {
            lock (Calls)
            {
                Calls.Add(method.Name);
                LastArguments[method.Name] = args;
            }
            if (OnCall.TryGetValue(method.Name, out Action onCall))
                onCall();
            if (Answers.TryGetValue(method.Name, out object answer))
                return answer;
            Type type = method.ReturnType;
            return type.IsValueType && type != typeof(void) ? Activator.CreateInstance(type) : null;
        }
    }

    private readonly UUID _owner = UUID.Random();
    private readonly TestScene _scene;
    private readonly SceneObjectPart _part;
    private readonly LSL_Api _api = new();
    private readonly Stub _estate;
    private readonly Stub _environment;
    private readonly List<string> _errors = [];

    public LSL_ApiGroundAndSkyTests()
    {
        _scene = new SceneHelpers().SetupScene();
        _scene.RegionInfo.EstateSettings.EstateOwner = _owner;
        _scene.RegisterModuleInterface(Stub.Of<IEstateModule>(out _estate));
        _scene.RegisterModuleInterface(Stub.Of<IEnvironmentModule>(out _environment));
        _environment.Answers[nameof(IEnvironmentModule.GetRegionEnvironment)] = _region;
        _scene.EventManager.OnChatFromWorld += (_, chat) => _errors.Add(chat.Message);

        _part = SceneHelpers.AddSceneObject(_scene, "ground", _owner).RootPart;
        IScriptEngine engine = Stub.Of<IScriptEngine>(out Stub answers);
        answers.Answers["get_World"] = _scene;
        answers.Answers["get_Config"] = new IniConfigSource().AddConfig("YEngine");
        answers.Answers["get_ConfigSource"] = new IniConfigSource();
        _api.Initialize(engine, _part, new TaskInventoryItem { ItemID = UUID.Random() });
    }

    // ---- llSetGroundTexture ----

    private RegionSettings Ground => _scene.RegionInfo.RegionSettings;

    private void SetGround(params object[] changes) => Assert.Equal(0, _api.llSetGroundTexture(new LSL_List(changes)).value);

    private static LSL_Integer I(int n) => new(n);
    private static LSL_Float F(double x) => new(x);
    private static LSL_String S(object s) => new(s.ToString());

    private UUID AddItem(string name, AssetType type)
    {
        UUID asset = UUID.Random();
        _part.Inventory.AddInventoryItem(new TaskInventoryItem
        {
            Name = name, ItemID = UUID.Random(), AssetID = asset, Type = (int)type, InvType = (int)type,
            OwnerID = _owner
        }, false);
        return asset;
    }

    [Fact]
    public void Ground_TextureByKeyAndByName_IsSetForEveryViewer_WhoAreToldOnce()
    {
        UUID key = UUID.Random();
        UUID item = AddItem("my rock", AssetType.Texture);
        int saved = 0;
        Ground.OnSave += _ => saved++;

        SetGround(I(ScriptBaseClass.TERRAIN_DETAIL_1), S(key), I(ScriptBaseClass.TERRAIN_DETAIL_4), S("my rock"));

        Assert.Equal((key, key), (Ground.TerrainTexture1, Ground.TerrainPBR1));
        Assert.Equal((item, item), (Ground.TerrainTexture4, Ground.TerrainPBR4));
        Assert.Equal(RegionSettings.DEFAULT_TERRAIN_TEXTURE_2, Ground.TerrainTexture2);
        Assert.Equal(1, saved);
        Assert.Single(_estate.Calls, nameof(IEstateModule.sendRegionHandshakeToAll));
        Assert.Single(_estate.Calls, nameof(IEstateModule.TriggerRegionInfoChange));
        Assert.Empty(_errors);
    }

    [Fact]
    public void Ground_Material_LeavesTheTextureForOlderViewers()
    {
        UUID item = AddItem("my material", AssetType.Material);
        UUID stored = UUID.Random();
        _scene.AssetService.Store(new AssetBase(stored, "stored", (sbyte)AssetType.Material, _owner.ToString()) { Data = [1] });
        UUID before2 = Ground.TerrainTexture2, before3 = Ground.TerrainTexture3;

        SetGround(I(ScriptBaseClass.TERRAIN_DETAIL_2), S("my material"), I(ScriptBaseClass.TERRAIN_DETAIL_3), S(stored));

        Assert.Equal((before2, item), (Ground.TerrainTexture2, Ground.TerrainPBR2));
        Assert.Equal((before3, stored), (Ground.TerrainTexture3, Ground.TerrainPBR3));
    }

    [Theory]
    [InlineData("")]
    [InlineData("00000000-0000-0000-0000-000000000000")]
    public void Ground_NoTexture_IsTheDefault(string none)
    {
        SetGround(I(ScriptBaseClass.TERRAIN_DETAIL_2), S(UUID.Random()));
        SetGround(I(ScriptBaseClass.TERRAIN_DETAIL_2), S(none));

        Assert.Equal(RegionSettings.DEFAULT_TERRAIN_TEXTURE_2, Ground.TerrainTexture2);
        Assert.Equal(RegionSettings.DEFAULT_TERRAIN_PBR_2, Ground.TerrainPBR2);
    }

    [Fact]
    public void Ground_HeightRanges_AreForTheCornerTheyName()
    {
        SetGround(I(ScriptBaseClass.TERRAIN_HEIGHT_RANGE_SW), F(1), F(2), I(ScriptBaseClass.TERRAIN_HEIGHT_RANGE_SE), F(3), F(4),
            I(ScriptBaseClass.TERRAIN_HEIGHT_RANGE_NW), I(5), I(6), I(ScriptBaseClass.TERRAIN_HEIGHT_RANGE_NE), F(7), F(8));

        Assert.Equal((1.0, 2.0), (Ground.Elevation1SW, Ground.Elevation2SW));
        Assert.Equal((3.0, 4.0), (Ground.Elevation1SE, Ground.Elevation2SE));
        Assert.Equal((5.0, 6.0), (Ground.Elevation1NW, Ground.Elevation2NW));
        Assert.Equal((7.0, 8.0), (Ground.Elevation1NE, Ground.Elevation2NE));
        Assert.Empty(_errors);
    }

    public static TheoryData<object[]> BadLists => new()
    {
        new object[] { S("texture") },
        new object[] { I(20), F(1) },
        new object[] { I(ScriptBaseClass.TERRAIN_DETAIL_2) },
        new object[] { I(ScriptBaseClass.TERRAIN_DETAIL_2), S("not in the object") },
        new object[] { I(ScriptBaseClass.TERRAIN_DETAIL_2), I(1) },
        new object[] { I(ScriptBaseClass.TERRAIN_HEIGHT_RANGE_NE), F(1) },
        new object[] { I(ScriptBaseClass.TERRAIN_HEIGHT_RANGE_NE), F(1), S("2") },
        new object[] { I(ScriptBaseClass.TERRAIN_HEIGHT_RANGE_NE), F(1), F(double.NaN) },
        new object[] { I(ScriptBaseClass.TERRAIN_PBR_SCALE_1), F(1) },
        new object[] { I(ScriptBaseClass.TERRAIN_PBR_ROTATION_1), new LSL_Vector(1, 1, 1) },
    };

    [Theory]
    [MemberData(nameof(BadLists))]
    public void Ground_AListWithAnError_ChangesNothing(object[] bad)
    {
        object[] good = [I(ScriptBaseClass.TERRAIN_DETAIL_1), S(UUID.Random())];

        SetGround([.. good, .. bad]);

        Assert.Equal(RegionSettings.DEFAULT_TERRAIN_TEXTURE_1, Ground.TerrainTexture1);
        Assert.Empty(_estate.Calls);
        Assert.Single(_errors);
    }

    [Fact]
    public void Ground_MaterialTransforms_AreRefusedOutLoud_AndTheRestIsDone()
    {
        UUID key = UUID.Random();

        SetGround(I(ScriptBaseClass.TERRAIN_PBR_SCALE_1), new LSL_Vector(2, 2, 1), I(ScriptBaseClass.TERRAIN_PBR_ROTATION_4), F(1),
            I(ScriptBaseClass.TERRAIN_PBR_OFFSET_4), new LSL_Vector(1, 1, 0), I(ScriptBaseClass.TERRAIN_DETAIL_1), S(key));

        Assert.Equal(key, Ground.TerrainTexture1);
        Assert.Contains("not supported", Assert.Single(_errors));
    }

    [Fact]
    public void Ground_NeedsAnEstateManager()
    {
        _scene.RegionInfo.EstateSettings.EstateOwner = UUID.Random();
        _scene.Permissions.OnIsAdministrator += _ => false;

        SetGround(I(ScriptBaseClass.TERRAIN_DETAIL_1), S(UUID.Random()));

        Assert.Equal(RegionSettings.DEFAULT_TERRAIN_TEXTURE_1, Ground.TerrainTexture1);
        Assert.Empty(_estate.Calls);
        Assert.Single(_errors);
    }

    [Fact]
    public void Ground_IsSetByAScript_WithSecondLifesList()
    {
        Assert.Empty(YEngineCompiler.Compile("""
            default { state_entry() {
                integer done = llSetGroundTexture([TERRAIN_DETAIL_1, "rock", TERRAIN_HEIGHT_RANGE_SW, 1.0, 2.0]);
            } }
            """));
    }

    // ---- llGetEnvironment ----

    private static OSDMap Key(float time, string frame) => new() { ["key_keyframe"] = time, ["key_name"] = frame };

    // Two skies and two waters, at a quarter and at three quarters of the day, and a third sky over 1000 m
    private static ViewerEnvironment MakeEnvironment(float gamma)
    {
        ViewerEnvironment env = new();
        env.FromOSD(new OSDMap
        {
            ["day_length"] = 14400,
            ["day_offset"] = 3600,
            ["track_altitudes"] = new OSDArray { 1000, 2000, 3000 },
            ["day_cycle"] = new OSDMap
            {
                ["tracks"] = new OSDArray
                {
                    new OSDArray { Key(0.25f, "water a"), Key(0.75f, "water b") },
                    new OSDArray { Key(0.25f, "sky a"), Key(0.75f, "sky b") },
                    new OSDArray { Key(0f, "sky c") }
                },
                ["frames"] = new OSDMap
                {
                    ["sky a"] = new OSDMap { ["type"] = "sky", ["gamma"] = gamma, ["cloud_id"] = UUID.Random(), ["star_brightness"] = 100 },
                    ["sky b"] = new OSDMap { ["type"] = "sky", ["gamma"] = gamma + 2, ["star_brightness"] = 200 },
                    ["sky c"] = new OSDMap { ["type"] = "sky", ["gamma"] = 9 },
                    ["water a"] = new OSDMap { ["type"] = "water", ["blur_multiplier"] = 0.1, ["normal_map"] = UUID.Random() },
                    ["water b"] = new OSDMap { ["type"] = "water", ["blur_multiplier"] = 0.3 }
                }
            }
        });
        return env;
    }

    private readonly ViewerEnvironment _region = MakeEnvironment(1);

    private object[] Get(LSL_Vector pos, params int[] rules) =>
        _api.llGetEnvironment(pos, new LSL_List([.. rules.Select(r => (object)I(r))])).Data;

    private static readonly LSL_Vector s_wholeRegion = new(-1, -1, 0);

    // i, f, v and r: the types that the wiki lists for the rule
    [Theory]
    [InlineData(ScriptBaseClass.SKY_AMBIENT, "v")]
    [InlineData(ScriptBaseClass.SKY_TEXTURE_DEFAULTS, "iii")]
    [InlineData(ScriptBaseClass.SKY_CLOUDS, "vfffvvvi")]
    [InlineData(ScriptBaseClass.SKY_DOME, "fff")]
    [InlineData(ScriptBaseClass.SKY_GAMMA, "f")]
    [InlineData(ScriptBaseClass.SKY_GLOW, "ff")]
    [InlineData(ScriptBaseClass.SKY_MOON, "rffivvv")]
    [InlineData(ScriptBaseClass.SKY_PLANET, "fff")]
    [InlineData(ScriptBaseClass.SKY_REFRACTION, "fff")]
    [InlineData(ScriptBaseClass.SKY_STAR_BRIGHTNESS, "f")]
    [InlineData(ScriptBaseClass.SKY_SUN, "rfvivvv")]
    [InlineData(ScriptBaseClass.SKY_TRACKS, "fff")]
    [InlineData(ScriptBaseClass.SKY_REFLECTION_PROBE_AMBIANCE, "f")]
    [InlineData(ScriptBaseClass.WATER_BLUR_MULTIPLIER, "f")]
    [InlineData(ScriptBaseClass.WATER_FOG, "vff")]
    [InlineData(ScriptBaseClass.WATER_FRESNEL, "ff")]
    [InlineData(ScriptBaseClass.WATER_TEXTURE_DEFAULTS, "ii")]
    [InlineData(ScriptBaseClass.WATER_NORMAL_SCALE, "v")]
    [InlineData(ScriptBaseClass.WATER_REFRACTION, "ff")]
    [InlineData(ScriptBaseClass.WATER_WAVE_DIRECTION, "vv")]
    [InlineData(ScriptBaseClass.ENVIRONMENT_DAYINFO, "iif")]
    public void Sky_EachRule_GivesItsOwnValues(int rule, string types)
    {
        string got = string.Concat(Get(s_wholeRegion, rule).Select(value => value switch
        {
            LSL_Integer => 'i', LSL_Float => 'f', LSL_Vector => 'v', LSL_Rotation => 'r', _ => '?'
        }));

        Assert.Equal(types, got);
        Assert.Empty(_errors);
    }

    [Fact]
    public void Sky_DayInfo_IsTheDayAndTheTimeInIt()
    {
        double now = Util.UnixTimeSinceEpochSecs();

        object[] day = Get(s_wholeRegion, ScriptBaseClass.ENVIRONMENT_DAYINFO);

        Assert.Equal((14400, 3600), (((LSL_Integer)day[0]).value, ((LSL_Integer)day[1]).value));
        double late = (((LSL_Float)day[2]).value - (now + 3600) % 14400 + 14400) % 14400;
        Assert.True(late is < 30 or > 14399.9, "off by " + late);
    }

    [Fact]
    public void Sky_ARuleThatIsNotOne_IsAnError_AndTheOthersAreAnswered()
    {
        object[] got = Get(s_wholeRegion, 999, ScriptBaseClass.SKY_LIGHT, ScriptBaseClass.SKY_TRACKS);

        Assert.Equal([1000.0, 2000.0, 3000.0], got.Select(x => ((LSL_Float)x).value));
        Assert.Equal(2, _errors.Count);
    }

    [Fact]
    public void Sky_AParcelsOwn_IsUsedOnThatParcel_AndTheRegionsElsewhere()
    {
        ViewerEnvironment own = MakeEnvironment(1);
        own.DayLength = 20000;
        LandObject land = new(_owner, false, _scene);
        ILandChannel channel = Stub.Of<ILandChannel>(out Stub parcels);
        parcels.Answers[nameof(ILandChannel.GetLandObject)] = land;
        _scene.LandChannel = channel;
        int DayLength(LSL_Vector pos) => ((LSL_Integer)Get(pos, ScriptBaseClass.ENVIRONMENT_DAYINFO)[0]).value;

        Assert.Equal(14400, DayLength(new LSL_Vector(10, 10, 0)));
        land.LandData.Environment = own;
        Assert.Equal(20000, DayLength(new LSL_Vector(10, 10, 0)));
        Assert.Equal(14400, DayLength(s_wholeRegion));

        parcels.Answers[nameof(ILandChannel.GetLandObject)] = null;
        Assert.Empty(Get(new LSL_Vector(5000, 10, 0), ScriptBaseClass.ENVIRONMENT_DAYINFO));
        Assert.Single(_errors);
    }

    // A quarter past the first frame is a quarter of the way to the next: half a day apart, also over midnight
    [Theory]
    [InlineData(0.25f, 1.0f, 0.1f)]
    [InlineData(0.375f, 1.5f, 0.15f)]
    [InlineData(0.75f, 3.0f, 0.3f)]
    [InlineData(0.875f, 2.5f, 0.25f)]
    [InlineData(0f, 2.0f, 0.2f)]
    [InlineData(0.125f, 1.5f, 0.15f)]
    public void Sky_BetweenTwoFrames_IsBetweenTheirValues(float time, float gamma, float blur)
    {
        Assert.Equal(gamma, _region.GetSky(0, time).gamma, 0.001f);
        Assert.Equal(blur, _region.GetWater(time).blurMultiplier, 0.001f);
    }

    [Fact]
    public void Sky_IsTheOneOfTheAltitude_AndKnowsItsOwnTextures()
    {
        Assert.Equal(9f, _region.GetSky(1500, 0.5f).gamma);
        Assert.False(_region.GetSky(0, 0.3f).HasDefaultCloud);
        Assert.True(_region.GetSky(0, 0.8f).HasDefaultCloud);
        Assert.False(_region.GetWater(0.3f).HasDefaultNormalMap);
        Assert.True(_region.GetWater(0.8f).HasDefaultNormalMap);
    }

    [Fact]
    public void Sky_WithoutFrames_IsTheDefaultOne()
    {
        ViewerEnvironment empty = new();

        Assert.Equal(1f, empty.GetSky(0, 0.5f).gamma);
        Assert.Equal(0.04f, empty.GetWater(0.5f).blurMultiplier);
    }

    // ---- llReplaceEnvironment ----

    private Stub _parcels;

    private LandObject AddParcel()
    {
        LandObject land = new(_owner, false, _scene);
        land.LandData.Environment = MakeEnvironment(5);
        ILandChannel channel = Stub.Of<ILandChannel>(out _parcels);
        _parcels.Answers[nameof(ILandChannel.GetLandObject)] = land;
        _scene.LandChannel = channel;
        _scene.RegionInfo.EstateSettings.AllowEnvironmentOverride = true;
        return land;
    }

    private int Replace(LSL_Vector pos, int track, int dayLength = -1, int dayOffset = -1) =>
        _api.llReplaceEnvironment(pos, "", I(track), I(dayLength), I(dayOffset)).value;

    private static readonly LSL_Vector s_onParcel = new(10, 10, 0);

    [Fact]
    public void Replace_WithNoEnvironment_RemovesTheParcels()
    {
        LandObject land = AddParcel();

        Assert.Equal(ScriptBaseClass.ENV_OK, Replace(s_onParcel, -1));

        Assert.Null(land.LandData.Environment);
    }

    [Fact]
    public void Replace_WithNoEnvironment_RemovesTheRegions()
    {
        Assert.Equal(ScriptBaseClass.ENV_OK, Replace(s_wholeRegion, -1));

        Assert.Null(Assert.Single(_environment.LastArguments[nameof(IEnvironmentModule.StoreOnRegion)]));
    }

    [Fact]
    public void Replace_WithADay_ShowsTheRegionsSkyWithThatDay()
    {
        LandObject land = AddParcel();

        Assert.Equal(ScriptBaseClass.ENV_OK, Replace(s_onParcel, -1, 20000, -2));

        Assert.Equal((20000, 3600), (land.LandData.Environment.DayLength, land.LandData.Environment.DayOffset));
        Assert.Equal(1f, land.LandData.Environment.GetSky(0, 0.25f).gamma);
    }

    [Fact]
    public void Replace_OneTrack_RemovesThatSkyOnly()
    {
        LandObject land = AddParcel();
        Assert.Equal(9f, land.LandData.Environment.GetSky(1500, 0.25f).gamma);

        Assert.Equal(ScriptBaseClass.ENV_OK, Replace(s_onParcel, 2));

        ViewerEnvironment left = land.LandData.Environment;
        Assert.Equal(5f, left.GetSky(1500, 0.25f).gamma);
        Assert.True(left.getPositions(1500, 0.25f, out Vector3 sun, out _, out _, out _));
        Assert.True(left.getPositions(0, 0.25f, out Vector3 sunOnTheGround, out _, out _, out _));
        Assert.Equal(sunOnTheGround, sun);
    }

    [Theory]
    [InlineData(0, ScriptBaseClass.ENV_NO_PERMISSIONS)]
    [InlineData(1, ScriptBaseClass.ENV_NO_PERMISSIONS)]
    [InlineData(5, ScriptBaseClass.ENV_INVALID_RULE)]
    [InlineData(-2, ScriptBaseClass.ENV_INVALID_RULE)]
    public void Replace_ATrackThatCannotGo_ChangesNothing(int track, int answer)
    {
        LandObject land = AddParcel();
        ViewerEnvironment before = land.LandData.Environment;

        Assert.Equal(answer, Replace(s_onParcel, track, 20000));

        Assert.Same(before, land.LandData.Environment);
        Assert.Single(_errors);
    }

    [Theory]
    [InlineData(-0.5, 20)]
    [InlineData(20, -0.5)]
    [InlineData(256, 20)]
    [InlineData(double.NaN, 20)]
    public void APositionOutsideTheRegion_IsNoParcel(double x, double y)
    {
        LandObject land = AddParcel();
        LSL_Vector pos = new(x, y, 0);

        Assert.Empty(Get(pos, ScriptBaseClass.ENVIRONMENT_DAYINFO));
        Assert.Equal(ScriptBaseClass.ENV_NO_ENVIRONMENT, Replace(pos, -1));
        Assert.Equal(ScriptBaseClass.ENV_NO_ENVIRONMENT, _api.llSetEnvironment(pos, new LSL_List(I(200), I(20000))).value);

        Assert.NotNull(land.LandData.Environment);
    }

    [Fact]
    public void AParcelWithoutItsOwnEnvironment_IsNotChanged()
    {
        LandObject land = AddParcel();
        land.LandData.Environment = null;

        Assert.Equal(ScriptBaseClass.ENV_NO_ENVIRONMENT, _api.llSetEnvironment(s_onParcel, new LSL_List(I(200), I(20000))).value);
        Assert.Equal(ScriptBaseClass.ENV_NO_ENVIRONMENT, Replace(s_onParcel, -1, 20000));

        Assert.Null(land.LandData.Environment);
    }

    [Fact]
    public void TheDaysNumbers_MayBeFloats()
    {
        LandObject land = AddParcel();

        Assert.Equal(ScriptBaseClass.ENV_OK, _api.llSetEnvironment(s_onParcel, new LSL_List(I(200), new LSL_Float(20000.0), I(201), new LSL_Float(77.0))).value);

        Assert.Equal((20000, 77), (land.LandData.Environment.DayLength, land.LandData.Environment.DayOffset));
    }

    // The first script is held with its change made and not yet stored. The second has to wait for it, and so sees it.
    [Fact]
    public async Task TwoScriptsChangingTheEnvironmentAtOnce_KeepBothChanges()
    {
        LandData data = AddParcel().LandData;
        ILandObject parcel = Stub.Of<ILandObject>(out Stub land);
        land.Answers["get_LandData"] = data;
        _parcels.Answers[nameof(ILandChannel.GetLandObject)] = parcel;
        using ManualResetEventSlim begun = new(), go = new();
        int calls = 0;
        land.OnCall[nameof(ILandObject.StoreEnvironment)] = () =>
        {
            object env = land.LastArguments[nameof(ILandObject.StoreEnvironment)][0];
            if (Interlocked.Increment(ref calls) == 1)
            {
                begun.Set();
                go.Wait(TimeSpan.FromSeconds(20));
            }
            data.Environment = (ViewerEnvironment)env;
        };

        Task first = Task.Run(() => _api.llSetEnvironment(s_onParcel, new LSL_List(I(200), I(20000))));
        Assert.True(begun.Wait(TimeSpan.FromSeconds(20)));
        Task second = Task.Run(() => _api.llSetEnvironment(s_onParcel, new LSL_List(I(201), I(77))));
        await Task.WhenAny(second, Task.Delay(300));
        go.Set();
        await Task.WhenAll(first, second);

        Assert.Equal((20000, 77), (data.Environment.DayLength, data.Environment.DayOffset));
    }
}
