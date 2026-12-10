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
/// The unsaved storm sky: what viewers read through the environment capabilities while it shows, and that no save
/// made during it puts the storm into the stored environment.
/// </summary>
public class EnvironmentStormOverlayTests : OpenSimTestCase
{
    private const string OwnerSky = "Owner day";
    private const string ParcelSky = "Parcel day";
    private const string Storm = "Storm overlay";

    private readonly UUID _owner = UUID.Random();
    private readonly UUID _visitor = UUID.Random();
    private readonly SceneHelpers _helpers = new();
    private readonly UUID _regionId = UUID.Random();
    private readonly TestScene _scene;
    private readonly EnvironmentModule _env = new();
    private readonly ScenePresence _ownerPresence;

    public EnvironmentStormOverlayTests()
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

        TestScene scene = _helpers.SetupScene("Storm test region", _regionId, 1000, 1000, config);
        scene.RegionInfo.EstateSettings.EstateOwner = _owner;
        scene.RegionInfo.EstateSettings.AllowEnvironmentOverride = true;

        var land = new LandManagementModule();
        SceneHelpers.SetupSceneModules(scene, config, env, new TestEventQueueGetModule(), land, new EstateManagementModule());
        land.EventManagerOnNoLandDataFromStorage();

        scene.Permissions.OnIssueEstateCommand += (user, ownerCommand) => user == _owner;
        scene.Permissions.OnIsAdministrator += user => false;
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

    private OSDMap Ext(string method, int parcel, UUID agent, OSD body = null)
    {
        var request = new TestOSHttpRequest { HttpMethod = method, Query = ParcelQuery(parcel) };
        if (body is not null)
            request.InputStream = new MemoryStream(OSDParser.SerializeLLSDXmlToBytes(body));
        var response = new TestOSHttpResponse();
        var caps = new Caps(new BaseHttpServer(9), "sim.example.org", 9000, "/CAPS/" + UUID.Random(), agent, "Storm");
        _env.processExtEnv(request, response, agent, caps);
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

    [Fact]
    public void SetStormOverlay_ByEstateOwner_RegionReadShowsStormAndStoredIsUnchanged()
    {
        string before = Stored();

        bool set = _env.SetStormOverlay(_owner, 0);

        Assert.True(set);
        Assert.Contains(Storm, Text(Ext("GET", -1, _owner)));
        Assert.Equal(before, Stored());
        Assert.DoesNotContain(Storm, before);
    }

    [Fact]
    public void SetStormOverlay_ByAnotherAvatar_IsRefused()
    {
        Assert.False(_env.SetStormOverlay(_visitor, 0));
        Assert.DoesNotContain(Storm, Text(Ext("GET", -1, _owner)));

        Assert.True(_env.SetStormOverlay(_owner, 0));
        Assert.False(_env.ClearStormOverlay(_visitor, 0));
        Assert.Contains(Storm, Text(Ext("GET", -1, _owner)));
    }

    [Fact]
    public void ClearStormOverlay_AfterSet_ReadsOwnersSkyAgain()
    {
        _env.SetStormOverlay(_owner, 0);

        bool cleared = _env.ClearStormOverlay(_owner, 0);

        Assert.True(cleared);
        string read = Text(Ext("GET", -1, _owner));
        Assert.Contains(OwnerSky, read);
        Assert.DoesNotContain(Storm, read);
    }

    [Fact]
    public void StormOverlay_OnParcelWithOwnEnvironment_CoversBothParcelReads()
    {
        Parcel().StoreEnvironment(Environment(ParcelSky));
        int id = Parcel().LandData.LocalID;

        _env.SetStormOverlay(_owner, 0);

        Assert.Contains(Storm, Text(Ext("GET", id, _owner)));
        Assert.Contains(Storm, Text(Legacy("GET", _owner)));
        Assert.Equal(-1, _env.ViewerParcelEnvironmentVersion(Parcel().LandData.EnvironmentVersion));
        Assert.Contains(ParcelSky, ViewerEnvironment.ToOSDString(Parcel().LandData.Environment, true));
    }

    [Fact]
    public void StormOverlay_PersonalEnvironment_StillWins()
    {
        _ownerPresence.Environment = Environment("Personal day");

        Assert.True(_env.SetStormOverlay(_owner, 0));

        string read = Text(Ext("GET", -1, _owner));
        Assert.Contains("Personal day", read);
        Assert.DoesNotContain(Storm, read);
    }

    [Fact]
    public void StormOverlay_RegionStartedAgain_ShowsNoStorm()
    {
        Assert.True(_env.SetStormOverlay(_owner, 0));

        var again = new EnvironmentModule();
        TestScene restarted = StartRegion(again);

        string read = ViewerEnvironment.ToOSDString(again.GetRegionEnvironment(), true);
        Assert.Contains(OwnerSky, read);
        Assert.DoesNotContain(Storm, read);
        Assert.NotNull(restarted.RegionEnvironment);
        Assert.Equal(7, again.ViewerParcelEnvironmentVersion(7));
    }

    [Fact]
    public void RegionSaveOfTheStorm_WithFramesUnderNewKeys_IsRefused()
    {
        string before = Stored();
        Assert.True(_env.SetStormOverlay(_owner, 0));
        OSDMap body = SaveBody(Ext("GET", -1, _owner));
        var day = (OSDMap)((OSDMap)body["environment"])["day_cycle"];

        // A viewer may file the frames under keys of its own; each frame keeps its name.
        var frames = (OSDMap)day["frames"];
        var keys = new List<string>();
        foreach (KeyValuePair<string, OSD> frame in frames)
            keys.Add(frame.Key);
        var renamed = new OSDMap();
        for (int i = 0; i < keys.Count; i++)
            renamed["key" + i] = frames[keys[i]];
        day["frames"] = renamed;
        foreach (OSD track in (OSDArray)day["tracks"])
            foreach (OSD entry in (OSDArray)track)
                ((OSDMap)entry)["key_name"] = "key" + keys.IndexOf(((OSDMap)entry)["key_name"].AsString());
        day["name"] = "Edited";

        OSDMap reply = Ext("PUT", -1, _owner, body);

        Assert.False(reply["success"].AsBoolean());
        Assert.Equal(before, Stored());
    }

    [Fact]
    public void RegionSaveOfTheStorm_DuringStorm_IsRefusedAndKeepsTheOwnersSky()
    {
        string before = Stored();
        Assert.True(_env.SetStormOverlay(_owner, 0));

        OSDMap reply = Ext("PUT", -1, _owner, SaveBody(Ext("GET", -1, _owner)));

        Assert.False(reply["success"].AsBoolean());
        Assert.Contains("storm", reply["message"].AsString());
        Assert.Equal(before, Stored());
        Assert.Contains(Storm, Text(Ext("GET", -1, _owner)));
    }

    [Fact]
    public void ParcelSaveOfTheStorm_DuringStorm_IsRefusedAndKeepsTheParcelsSky()
    {
        Parcel().StoreEnvironment(Environment(ParcelSky));
        int id = Parcel().LandData.LocalID;
        string before = ViewerEnvironment.ToOSDString(Parcel().LandData.Environment, true);
        Assert.True(_env.SetStormOverlay(_owner, 0));

        OSDMap reply = Ext("PUT", id, _owner, SaveBody(Ext("GET", id, _owner)));

        Assert.False(reply["success"].AsBoolean());
        Assert.Equal(before, ViewerEnvironment.ToOSDString(Parcel().LandData.Environment, true));
        Assert.Contains(Storm, Text(Ext("GET", id, _owner)));
    }

    [Fact]
    public void LegacySaveOfTheStorm_DuringStorm_IsRefused()
    {
        string before = Stored();
        Assert.True(_env.SetStormOverlay(_owner, 0));
        OSD read = Legacy("GET", _owner);
        Assert.Contains(Storm, Text(read));

        var reply = (OSDMap)Legacy("POST", _owner, read);

        Assert.False(reply["success"].AsBoolean());
        Assert.Contains("storm", reply["fail_reason"].AsString());
        Assert.Equal(before, Stored());
    }

    [Fact]
    public void RegionSaveOfTheOwnersOwnSky_DuringStorm_IsStoredAndStormStaysShown()
    {
        Assert.True(_env.SetStormOverlay(_owner, 0));
        var body = new OSDMap
        {
            ["environment"] = new OSDMap { ["day_cycle"] = ((OSDMap)Environment("New day").ToOSD())["day_cycle"] }
        };

        OSDMap reply = Ext("PUT", -1, _owner, body);

        Assert.True(reply["success"].AsBoolean());
        Assert.Contains("New day", Stored());
        Assert.Contains(Storm, Text(Ext("GET", -1, _owner)));
    }

    [Fact]
    public void DayLengthSave_DuringStorm_IsStoredWithoutTheStorm()
    {
        Assert.True(_env.SetStormOverlay(_owner, 0));

        Ext("PUT", -1, _owner, new OSDMap { ["environment"] = new OSDMap { ["day_length"] = 7200 } });

        Assert.Equal(7200, _scene.RegionEnvironment.DayLength);
        Assert.DoesNotContain(Storm, Stored());
        Assert.Contains(Storm, Text(Ext("GET", -1, _owner)));
    }
}
