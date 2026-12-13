/*
 * Copyright (c) 2026, Tranquillity - OpenSimulator NGC
 * Utopia Skye LLC
 *
 * This Source Code Form is subject to the terms of the
 * Mozilla Public License, v. 2.0. If a copy of the MPL was not distributed
 * with this file, You can obtain one at http://mozilla.org/MPL/2.0/.
 */

using System.Net;
using Nini.Config;
using OpenMetaverse;
using OpenMetaverse.StructuredData;
using OpenSim.Framework;
using OpenSim.Framework.Capabilities;
using OpenSim.Framework.Servers.HttpServer;
using OpenSim.Region.CoreModules.World.Permissions;
using OpenSim.Region.Framework.Scenes;
using OpenSim.Tests.Common;
using Xunit;
using Caps = OpenSim.Framework.Capabilities.Caps;
using OSDMap = OpenMetaverse.StructuredData.OSDMap;
using PermissionMask = OpenSim.Framework.PermissionMask;

namespace OpenSim.Region.ClientStack.LindenCaps.Tests;

/// <summary>
/// The upload and script resource addresses a cap answers with use the same scheme, host and port as the caps the
/// region advertises (CapsHandlers.BaseURL). Under SSL that host is the certificate's common name, not the region's
/// external host name, which the addresses used to pair with the SSL port.
/// </summary>
// Not an OpenSimTestCase: that constructor removes MainServer's default server, which the event queue tests may be
// using at the same time. Every region here builds its own caps server, so this class runs in parallel.
public class UploaderUrlSslTests
{
    private const string ExternalHost = "region.example.org";
    private const string CommonName = "ssl.example.org";
    private const uint HttpPort = 9000;
    private const uint SslPort = 9443;
    private const string SslBase = "https://" + CommonName + ":9443/";

    private sealed class Region
    {
        public Scene Scene;
        public UUID Owner = UUID.Random();
        public Caps Caps;
        public BunchOfCaps Bunch;
    }

    private static Region NewRegion(bool ssl)
    {
        Region r = new() { Scene = new SceneHelpers().SetupScene() };
        SceneHelpers.SetupSceneModules(r.Scene, new IniConfigSource(), new DefaultPermissionsModule());
        UserAccountHelpers.CreateUserWithInventory(r.Scene, r.Owner);
        SceneHelpers.AddScenePresence(r.Scene, r.Owner);

        // A caps server set up for SSL as BaseHttpServer is with a certificate; handlers go to a plain server.
        BaseHttpServer server = new(0);
        IHttpServer listener = StubProxy.Create<IHttpServer>((method, args) => method.Name switch
        {
            "get_UseSSL" => (true, ssl),
            "get_SSLCommonName" => (true, ssl ? CommonName : string.Empty),
            "get_SSLPort" => (true, ssl ? SslPort : 0u),
            "get_Port" => (true, HttpPort),
            _ => (true, method.Invoke(server, args)),
        });
        r.Caps = new Caps(listener, ExternalHost, HttpPort, "/CAPS/" + UUID.Random(), r.Owner, "Example Region");
        r.Bunch = new BunchOfCaps(r.Scene, r.Owner, r.Caps,
            new BunchOfCapsConfigOptions { ModelCost = new ModelCost(r.Scene) });
        return r;
    }

    [Fact]
    public void NewAgentInventoryRequest_SslCaps_UploaderUsesTheSslCommonName()
    {
        Region r = NewRegion(ssl: true);

        LLSDAssetUploadResponse offer = r.Bunch.NewAgentInventoryRequest(SoundOffer(r));

        Assert.Equal("upload", offer.state);
        Assert.StartsWith(SslBase, offer.uploader);
    }

    [Fact]
    public void NewAgentInventoryRequest_PlainCaps_UploaderIsTheCapsHostAndPort()
    {
        Region r = NewRegion(ssl: false);

        LLSDAssetUploadResponse offer = r.Bunch.NewAgentInventoryRequest(SoundOffer(r));

        Assert.Equal("upload", offer.state);
        Assert.StartsWith("http://" + ExternalHost + ":9000/", offer.uploader);
    }

    [Fact]
    public void UpdateNotecardItemAsset_SslCaps_UploaderUsesTheSslCommonName()
    {
        Region r = NewRegion(ssl: true);
        InventoryItemBase notecard = AgentNotecard(r);
        OSDMap body = new() { ["item_id"] = notecard.ID };

        OSDMap answer = Answer(response => r.Bunch.UpdateNotecardItemAsset(Request("POST"), response, body));

        Assert.Equal("upload", answer["state"].AsString());
        Assert.StartsWith(SslBase, answer["uploader"].AsString());
    }

    [Fact]
    public void UpdateScriptTaskInventory_SslCaps_UploaderUsesTheSslCommonName()
    {
        Region r = NewRegion(ssl: true);
        SceneObjectGroup so = SceneHelpers.AddSceneObject(r.Scene, "box", r.Owner);
        TaskInventoryItem script = TaskInventoryHelpers.AddScript(
            r.Scene.AssetService, so.RootPart, UUID.Random(), UUID.Random(), "script", "default { }");
        script.OwnerID = r.Owner;
        so.RootPart.Inventory.UpdateInventoryItem(script);
        OSDMap body = new() { ["item_id"] = script.ItemID, ["task_id"] = so.UUID };

        OSDMap answer = Answer(response => r.Bunch.UpdateScriptTaskInventory(Request("POST"), response, body));

        Assert.Equal("upload", answer["state"].AsString());
        Assert.StartsWith(SslBase, answer["uploader"].AsString());
    }

    [Fact]
    public void LandResources_SslCaps_ScriptResourceUrlsUseTheSslCommonName()
    {
        Region r = NewRegion(ssl: true);
        OSDMap body = new() { ["parcel_id"] = Util.BuildFakeParcelID(r.Scene.RegionInfo.RegionHandle, 128, 128) };

        OSDMap answer = Answer(response => r.Bunch.LandResources(Request("POST"), response, body));

        Assert.StartsWith(SslBase, answer["ScriptResourceSummary"].AsString());
        if (answer.ContainsKey("ScriptResourceDetails"))
            Assert.StartsWith(SslBase, answer["ScriptResourceDetails"].AsString());
    }

    [Fact]
    public void UploadBakedTexture_SslCaps_UploaderUsesTheSslCommonName()
    {
        Region r = NewRegion(ssl: true);
        UploadBakedTextureModule module = new();

        OSDMap answer = Answer(response => module.UploadBakedTexture(Request("POST"), response, r.Owner, r.Caps, null));

        Assert.Equal("upload", answer["state"].AsString());
        Assert.StartsWith(SslBase, answer["uploader"].AsString());
    }

    private static LLSDAssetUploadRequest SoundOffer(Region r) => new()
    {
        asset_type = "sound",
        inventory_type = "sound",
        folder_id = r.Scene.InventoryService.GetRootFolder(r.Owner).ID,
        name = "sound",
        description = "sound",
        everyone_mask = (int)PermissionMask.All,
        group_mask = (int)PermissionMask.All,
        next_owner_mask = (int)PermissionMask.All,
    };

    private static InventoryItemBase AgentNotecard(Region r)
    {
        AssetBase asset = AssetHelpers.CreateAsset(UUID.Random(), AssetType.Notecard, "content", r.Owner);
        r.Scene.AssetService.Store(asset);
        InventoryItemBase item = new()
        {
            ID = UUID.Random(),
            Name = "notecard",
            AssetID = asset.FullID,
            AssetType = (int)AssetType.Notecard,
            InvType = (int)InventoryType.Notecard,
            Owner = r.Owner,
            CreatorId = r.Owner.ToString(),
            Folder = r.Scene.InventoryService.GetRootFolder(r.Owner).ID,
            BasePermissions = (uint)PermissionMask.All,
            CurrentPermissions = (uint)PermissionMask.All,
            NextPermissions = (uint)PermissionMask.All,
        };
        Assert.True(r.Scene.InventoryService.AddItem(item));
        return item;
    }

    private static IOSHttpRequest Request(string httpMethod) =>
        StubProxy.Create<IOSHttpRequest>((method, args) => method.Name switch
        {
            "get_RemoteIPEndPoint" => (true, new IPEndPoint(IPAddress.Loopback, 13000)),
            "get_HttpMethod" => (true, httpMethod),
            _ => (false, null),
        });

    private static OSDMap Answer(Action<IOSHttpResponse> cap)
    {
        TestOSHttpResponse response = new();
        cap(response);
        return Assert.IsType<OSDMap>(OSDParser.DeserializeLLSDXml(response.RawBuffer));
    }
}
