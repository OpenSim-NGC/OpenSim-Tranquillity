/*
 * Copyright (c) 2026 Legion Builds
 *
 * This Source Code Form is subject to the terms of the Mozilla Public
 * License, v. 2.0. If a copy of the MPL was not distributed with this
 * file, You can obtain one at https://mozilla.org/MPL/2.0/.
 */

using System.Collections;
using System.Net;
using System.Text;
using Nini.Config;
using OpenMetaverse;
using OpenMetaverse.StructuredData;
using OpenSim.Data.Null;
using OpenSim.Framework;
using OpenSim.Framework.Servers.HttpServer;
using OpenSim.Region.CoreModules.World.Land;
using OpenSim.Region.CoreModules.World.LightShare;
using OpenSim.Region.Framework.Scenes;
using OpenSim.Region.CoreModules.World.Estate;
using OpenSim.Tests.Common;
using Xunit;
using Caps = OpenSim.Framework.Capabilities.Caps;

namespace OpenSim.Region.CoreModules.Tests.World.LightShare;

/// <summary>
/// The unsaved weather overlay: what viewers read through the environment capabilities while it shows, and that no
/// environment save made through those capabilities changes anything while it is on.
/// </summary>
public class EnvironmentWeatherOverlayTests : OpenSimTestCase
{
    private const string OwnerSky = "Owner day";
    private const string ParcelSky = "Parcel day";
    private const string Shown = "Shown weather";

    private readonly UUID _owner = UUID.Random();
    private readonly UUID _visitor = UUID.Random();
    private readonly SceneHelpers _helpers = new();
    private readonly UUID _regionId = UUID.Random();
    private readonly TestScene _scene;
    private readonly EnvironmentModule _env = new();
    private readonly ScenePresence _ownerPresence;

    public EnvironmentWeatherOverlayTests()
    {
        _scene = StartRegion(_env);
        _env.StoreOnRegion(Environment(OwnerSky));
        _ownerPresence = SceneHelpers.AddScenePresence(_scene, _owner);
    }

    // One SceneHelpers keeps one data store, so a second call is the same region started again.
    private TestScene StartRegion(EnvironmentModule env)
    {
        var config = new IniConfigSource();
        config.AddConfig("ClientStack.LindenCaps").Set("Cap_EnvironmentSettings", "localhost");

        TestScene scene = _helpers.SetupScene("Weather test region", _regionId, 1000, 1000, config);
        scene.RegionInfo.EstateSettings.EstateOwner = _owner;
        scene.RegionInfo.EstateSettings.AllowEnvironmentOverride = true;

        var land = new LandManagementModule();
        SceneHelpers.SetupSceneModules(scene, config, env, new TestEventQueueGetModule(), land, new EstateManagementModule());
        land.EventManagerOnNoLandDataFromStorage();

        scene.Permissions.OnIssueEstateCommand += (user, ownerCommand) => user == _owner;
        scene.Permissions.OnIsAdministrator += user => false;
        scene.Permissions.OnEditParcelProperties += (user, parcel, powers, allowManager) => user == _owner;
        return scene;
    }

    private static ViewerEnvironment Environment(string name)
    {
        var env = new ViewerEnvironment();
        var day = (OSDMap)OSDParser.Deserialize(
            Encoding.UTF8.GetString(new EnvironmentModule().GetDefaultAssetData(2)));
        day["name"] = name;
        Assert.True(env.CycleFromOSD(day));
        return env;
    }

    private ILandObject Parcel() => _scene.LandChannel.GetLandObject(128f, 128f);

    private string Stored() => _scene.SimulationDataService.LoadRegionEnvironmentSettings(_scene.RegionInfo.RegionID);

    private static Hashtable ParcelQuery(int parcel)
        => parcel < 0 ? new Hashtable() : new Hashtable { { "parcelid", parcel.ToString() } };

    private OSDMap Ext(string method, int parcel, UUID agent, OSD body = null, EnvironmentModule env = null)
    {
        var request = new TestOSHttpRequest { HttpMethod = method, Query = ParcelQuery(parcel) };
        if (body is not null)
            request.InputStream = new MemoryStream(OSDParser.SerializeLLSDXmlToBytes(body));
        var response = new TestOSHttpResponse();
        var caps = new Caps(new BaseHttpServer(9), "sim.example.org", 9000, "/CAPS/" + UUID.Random(), agent, "Weather");
        (env ?? _env).processExtEnv(request, response, agent, caps);
        Assert.Equal((int)HttpStatusCode.OK, response.StatusCode);
        return (OSDMap)OSDParser.Deserialize(response.RawBuffer);
    }

    private OSD Legacy(string method, UUID agent, OSD body = null)
    {
        var request = new TestOSHttpRequest { HttpMethod = method };
        if (body is not null)
            request.InputStream = new MemoryStream(OSDParser.SerializeLLSDXmlToBytes(body));
        var response = new TestOSHttpResponse();
        _env.processEnv(request, response, agent);
        return OSDParser.Deserialize(response.RawBuffer);
    }

    private static string Text(OSD osd) => OSDParser.SerializeLLSDXmlString(osd);

    /// <summary>The save a viewer makes from what it read: the environment map, as Firestorm's PUT carries it.</summary>
    private static OSDMap SaveBody(OSDMap read)
    {
        var read_env = (OSDMap)read["environment"];
        return new OSDMap
        {
            ["environment"] = new OSDMap
            {
                ["day_cycle"] = read_env["day_cycle"],
                ["day_length"] = read_env["day_length"],
                ["day_offset"] = read_env["day_offset"],
            }
        };
    }

    private bool Show() => _env.SetWeatherOverlay(_owner, Environment(Shown), 0);

    private string ParcelStored() => ViewerEnvironment.ToOSDString(Parcel().LandData.Environment, true);

    private static OSDMap NewSkySave() => new()
    {
        ["environment"] = new OSDMap { ["day_cycle"] = ((OSDMap)Environment("New day").ToOSD())["day_cycle"] }
    };

    private static void AssertRefused(OSDMap reply, string reason = "message")
    {
        Assert.False(reply["success"].AsBoolean());
        Assert.Contains("Clear the weather first", reply[reason].AsString());
    }

    [Fact]
    public void SetWeatherOverlay_ByEstateOwner_RegionReadShowsTheCallersSkyAndStoredIsUnchanged()
    {
        string before = Stored();

        Assert.True(Show());

        Assert.Contains(Shown, Text(Ext("GET", -1, _owner)));
        Assert.Equal(before, Stored());
        Assert.DoesNotContain(Shown, before);
    }

    [Fact]
    public void SetWeatherOverlay_LeavesTheCallersEnvironmentAsItWas()
    {
        ViewerEnvironment sky = Environment(Shown);
        int version = sky.version;

        Assert.True(_env.SetWeatherOverlay(_owner, sky, 0));

        Assert.Equal(version, sky.version);
        var read = (OSDMap)Ext("GET", -1, _owner)["environment"];
        Assert.True(read["env_version"].AsInteger() > _scene.RegionEnvironment.version);
    }

    [Fact]
    public void SetWeatherOverlay_ByAnotherAvatar_IsRefused()
    {
        Assert.False(_env.SetWeatherOverlay(_visitor, Environment(Shown), 0));
        Assert.DoesNotContain(Shown, Text(Ext("GET", -1, _owner)));

        Assert.True(Show());
        Assert.False(_env.ClearWeatherOverlay(_visitor, 0));
        Assert.Contains(Shown, Text(Ext("GET", -1, _owner)));
    }

    [Fact]
    public void ClearWeatherOverlay_AfterSet_ReadsOwnersSkyAgain()
    {
        Assert.True(Show());

        Assert.True(_env.ClearWeatherOverlay(_owner, 0));

        string read = Text(Ext("GET", -1, _owner));
        Assert.Contains(OwnerSky, read);
        Assert.DoesNotContain(Shown, read);
    }

    [Fact]
    public void WeatherOverlay_OnParcelWithOwnEnvironment_CoversBothParcelReads()
    {
        Parcel().StoreEnvironment(Environment(ParcelSky));
        int id = Parcel().LandData.LocalID;
        // The legacy read carries sky values and no names, so the weather here has skies of its own.
        string legacyBefore = Text(Legacy("GET", _owner));

        Assert.True(WeatherPresets.TryGet("thunderstorm", out ViewerEnvironment storm));
        Assert.True(_env.SetWeatherOverlay(_owner, storm, 0));

        string read = Text(Ext("GET", id, _owner));
        Assert.DoesNotContain(ParcelSky, read);
        Assert.Contains(">Weather thunderstorm<", read);
        Assert.NotEqual(legacyBefore, Text(Legacy("GET", _owner)));
        Assert.Equal(-1, _env.ViewerParcelEnvironmentVersion(Parcel().LandData.EnvironmentVersion));
        Assert.Contains(ParcelSky, ParcelStored());
    }

    [Fact]
    public void WeatherOverlay_PersonalEnvironment_StillWins()
    {
        _ownerPresence.Environment = Environment("Personal day");

        Assert.True(Show());

        string read = Text(Ext("GET", -1, _owner));
        Assert.Contains("Personal day", read);
        Assert.DoesNotContain(Shown, read);
    }

    [Fact]
    public void WeatherOverlay_RegionStartedAgain_ShowsOwnersSky()
    {
        Assert.True(Show());

        var again = new EnvironmentModule();
        TestScene restarted = StartRegion(again);

        string read = ViewerEnvironment.ToOSDString(again.GetRegionEnvironment(), true);
        Assert.Contains(OwnerSky, read);
        Assert.DoesNotContain(Shown, read);
        Assert.NotNull(restarted.RegionEnvironment);
        Assert.Equal(7, again.ViewerParcelEnvironmentVersion(7));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void RegionSave_WhileWeatherShows_IsRefused(bool sendsTheShownSkyBack)
    {
        string before = Stored();
        Assert.True(Show());

        OSDMap reply = Ext("PUT", -1, _owner, sendsTheShownSkyBack ? SaveBody(Ext("GET", -1, _owner)) : NewSkySave());

        AssertRefused(reply);
        Assert.Equal(before, Stored());
        Assert.Contains(Shown, Text(Ext("GET", -1, _owner)));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ParcelSave_WhileWeatherShows_IsRefused(bool sendsTheShownSkyBack)
    {
        Parcel().StoreEnvironment(Environment(ParcelSky));
        int id = Parcel().LandData.LocalID;
        string before = ParcelStored();
        Assert.True(Show());

        OSDMap reply = Ext("PUT", id, _owner, sendsTheShownSkyBack ? SaveBody(Ext("GET", id, _owner)) : NewSkySave());

        AssertRefused(reply);
        Assert.Equal(before, ParcelStored());
    }

    [Fact]
    public void DayLengthSave_WhileWeatherShows_IsRefused()
    {
        string before = Stored();
        Assert.True(Show());

        OSDMap reply = Ext("PUT", -1, _owner, new OSDMap { ["environment"] = new OSDMap { ["day_length"] = 7200 } });

        AssertRefused(reply);
        Assert.Equal(before, Stored());
        Assert.NotEqual(7200, _scene.RegionEnvironment.DayLength);
    }

    [Fact]
    public void RegionReset_WhileWeatherShows_IsRefused()
    {
        string before = Stored();
        Assert.True(Show());

        AssertRefused(Ext("DELETE", -1, _owner));

        Assert.Equal(before, Stored());
    }

    [Fact]
    public void RegionReset_WithoutEstateRights_WhileWeatherShows_IsRefusedForTheRights()
    {
        SceneHelpers.AddScenePresence(_scene, _visitor);
        string before = Stored();
        Assert.True(Show());

        OSDMap reply = Ext("DELETE", -1, _visitor);

        Assert.False(reply["success"].AsBoolean());
        Assert.Contains("Insufficient estate permissions", reply["message"].AsString());
        Assert.DoesNotContain("Clear the weather first", reply["message"].AsString());
        Assert.Equal(before, Stored());
    }

    [Fact]
    public void ParcelReset_WithoutParcelRights_WhileWeatherShows_IsRefusedForTheRights()
    {
        SceneHelpers.AddScenePresence(_scene, _visitor);
        Parcel().StoreEnvironment(Environment(ParcelSky));
        string before = ParcelStored();
        Assert.True(Show());

        OSDMap reply = Ext("DELETE", Parcel().LandData.LocalID, _visitor);

        Assert.False(reply["success"].AsBoolean());
        Assert.Contains("No permission to change parcel environment", reply["message"].AsString());
        Assert.DoesNotContain("Clear the weather first", reply["message"].AsString());
        Assert.Equal(before, ParcelStored());
    }

    [Fact]
    public void ParcelReset_WhileWeatherShows_IsRefused()
    {
        Parcel().StoreEnvironment(Environment(ParcelSky));
        string before = ParcelStored();
        Assert.True(Show());

        AssertRefused(Ext("DELETE", Parcel().LandData.LocalID, _owner));

        Assert.NotNull(Parcel().LandData.Environment);
        Assert.Equal(before, ParcelStored());
    }

    [Fact]
    public void LegacySave_WhileWeatherShows_IsRefused()
    {
        string before = Stored();
        OSD ownSky = Legacy("GET", _owner);
        Assert.True(Show());

        AssertRefused((OSDMap)Legacy("POST", _owner, ownSky), "fail_reason");

        Assert.Equal(before, Stored());
    }

    [Fact]
    public void RegionSave_AfterTheWeatherIsCleared_IsStored()
    {
        Assert.True(Show());
        Assert.True(_env.ClearWeatherOverlay(_owner, 0));

        Assert.True(Ext("PUT", -1, _owner, NewSkySave())["success"].AsBoolean());

        Assert.Contains("New day", Stored());
    }

    /// <summary>The same region started again, with a new module, on the data it saved.</summary>
    private EnvironmentModule Restart()
    {
        var env = new EnvironmentModule();
        SceneHelpers.AddScenePresence(StartRegion(env), _owner);
        return env;
    }

    private string RegionRead(EnvironmentModule env) => Text(Ext("GET", -1, _owner, env: env));

    [Fact]
    public void SetWeatherPreset_ThenRestart_ShowsTheSamePresetAndStoresNoEnvironment()
    {
        string regionBefore = Stored();
        Parcel().StoreEnvironment(Environment(ParcelSky));
        string parcelBefore = ParcelStored();

        Assert.True(_env.SetWeatherPreset(_owner, "thunderstorm", 0));
        EnvironmentModule restarted = Restart();

        Assert.Contains("Weather thunderstorm", RegionRead(restarted));
        Assert.Equal(-1, restarted.ViewerParcelEnvironmentVersion(7));
        Assert.Equal(regionBefore, Stored());
        Assert.Equal(parcelBefore, ParcelStored());
    }

    [Fact]
    public void ClearWeatherOverlay_ThenRestart_ShowsTheOwnersSky()
    {
        Assert.True(_env.SetWeatherPreset(_owner, "thunderstorm", 0));
        EnvironmentModule restarted = Restart();
        Assert.Contains("Weather thunderstorm", RegionRead(restarted));

        Assert.True(restarted.ClearWeatherOverlay(_owner, 0));
        string read = RegionRead(Restart());

        Assert.Contains(OwnerSky, read);
        Assert.DoesNotContain("Weather thunderstorm", read);
    }

    [Fact]
    public void SetWeatherPreset_Twice_RestartShowsTheLastOne()
    {
        Assert.True(_env.SetWeatherPreset(_owner, "rain", 0));
        Assert.True(_env.SetWeatherPreset(_owner, "snow", 0));

        Assert.Contains("Weather snow", RegionRead(Restart()));
    }

    [Fact]
    public void SetWeatherPreset_OverASavedOne_ReplacesItWithoutRemovingItFirst()
    {
        Assert.True(_env.SetWeatherPreset(_owner, "rain", 0));
        var changes = new List<string>();
        _scene.EventManager.OnExtraSettingChanged += (_, name, value) =>
        {
            if (name == "weather_preset")
                changes.Add(value);
        };

        Assert.True(_env.SetWeatherPreset(_owner, "snow", 0));

        // A removal is announced with an empty value.
        string saved = Assert.Single(changes);
        Assert.Contains("snow", saved);
        Assert.Contains("Weather snow", RegionRead(Restart()));
    }

    [Fact]
    public void SetWeatherOverlay_AfterAPreset_RestartDoesNotBringThePresetBack()
    {
        Assert.True(_env.SetWeatherPreset(_owner, "rain", 0));
        Assert.Contains("Weather rain", RegionRead(Restart()));

        Assert.True(Show());

        Assert.DoesNotContain("Weather rain", RegionRead(Restart()));
    }

    [Fact]
    public void AnotherAvatar_CanNeitherSetNorRemoveTheSavedPreset()
    {
        Assert.False(_env.SetWeatherPreset(_visitor, "rain", 0));
        Assert.DoesNotContain("Weather rain", RegionRead(Restart()));

        Assert.True(_env.SetWeatherPreset(_owner, "snow", 0));
        Assert.False(_env.SetWeatherPreset(_visitor, "rain", 0));
        Assert.False(_env.ClearWeatherOverlay(_visitor, 0));

        Assert.Contains("Weather snow", RegionRead(Restart()));
    }

    [Fact]
    public void SetWeatherPreset_UnknownName_ChangesNothing()
    {
        Assert.True(_env.SetWeatherPreset(_owner, "snow", 0));

        Assert.False(_env.SetWeatherPreset(_owner, "hail", 0));

        Assert.Contains("Weather snow", RegionRead(Restart()));
    }

    private Exception ExtraWriteFailure
    {
        set => ((NullDataService)_helpers.SimDataService).ExtraWriteFailure = value;
    }

    [Fact]
    public void SetWeatherPreset_WhenSavingFails_ReturnsFalseAndLeavesTheShownSky()
    {
        ExtraWriteFailure = new InvalidOperationException("store unreachable");

        Assert.False(_env.SetWeatherPreset(_owner, "rain", 0));
        Assert.Contains(OwnerSky, RegionRead(_env));

        ExtraWriteFailure = null;
        Assert.True(_env.SetWeatherPreset(_owner, "snow", 0));
        ExtraWriteFailure = new InvalidOperationException("store unreachable");

        Assert.False(_env.SetWeatherPreset(_owner, "rain", 0));
        Assert.Contains("Weather snow", RegionRead(_env));

        ExtraWriteFailure = null;
        Assert.True(_env.SetWeatherPreset(_owner, "rain", 0));
        Assert.Contains("Weather rain", RegionRead(Restart()));
    }

    [Fact]
    public void ClearWeatherOverlay_WhenRemovingFails_ReturnsFalseAndLeavesTheShownSky()
    {
        Assert.True(_env.SetWeatherPreset(_owner, "snow", 0));
        ExtraWriteFailure = new InvalidOperationException("store unreachable");

        Assert.False(_env.ClearWeatherOverlay(_owner, 0));
        Assert.Contains("Weather snow", RegionRead(_env));
        Assert.False(Show());
        Assert.Contains("Weather snow", RegionRead(_env));

        ExtraWriteFailure = null;
        Assert.True(_env.ClearWeatherOverlay(_owner, 0));
        Assert.Contains(OwnerSky, RegionRead(Restart()));
    }

    [Theory]
    [InlineData("not a saved preset")]
    [InlineData("<llsd><map><key>preset</key><string>hail</string></map></llsd>")]
    public void Restart_WithASavedValueItCannotRead_ShowsTheOwnersSky(string saved)
    {
        _scene.StoreExtraSetting("weather_preset", saved);

        Assert.Contains(OwnerSky, RegionRead(Restart()));
    }
}
