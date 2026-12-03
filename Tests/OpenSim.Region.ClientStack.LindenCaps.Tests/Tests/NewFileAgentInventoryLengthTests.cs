/*
 * Copyright (c) 2025, Tranquillity - OpenSimulator NGC
 * Utopia Skye LLC
 *
 * This Source Code Form is subject to the terms of the
 * Mozilla Public License, v. 2.0. If a copy of the MPL was not distributed
 * with this file, You can obtain one at http://mozilla.org/MPL/2.0/.
 */

using System.Net;
using Nini.Config;
using OpenMetaverse;
using OpenSim.Framework;
using OpenSim.Framework.Capabilities;
using OpenSim.Framework.Servers.HttpServer;
using OpenSim.Region.CoreModules.World.Permissions;
using OpenSim.Region.Framework.Scenes;
using OpenSim.Tests.Common;
using Xunit;
using Caps = OpenSim.Framework.Capabilities.Caps;
using PermissionMask = OpenSim.Framework.PermissionMask;

namespace OpenSim.Region.ClientStack.LindenCaps.Tests;

/// <summary>
/// NewFileAgentInventory: the viewer offers a name and a description, then posts the content to the uploader the
/// cap answers with. The inventory stores keep 64 UTF-16 units of a name and 128 of a description, so the item
/// made from the offer is cut to the same limits, and a character outside the Basic Multilingual Plane (two units)
/// is never cut in half.
/// </summary>
// Not an OpenSimTestCase: that constructor removes MainServer's default server, which the event queue tests may be
// using at the same time. Every region here builds its own caps server, so this class runs in parallel.
public class NewFileAgentInventoryLengthTests
{
    private const string Emoji = "\U0001F600";

    [Fact]
    public void NewAgentInventoryRequest_LongNameAndDescription_ItemIsCutToTheStoreLimits()
    {
        string name = new string('a', 63) + Emoji + "tail";
        string description = new string('b', 127) + Emoji + "tail";

        InventoryItemBase item = Upload(name, description);

        Assert.Equal(new string('a', 63), item.Name);
        Assert.Equal(new string('b', 127), item.Description);
    }

    [Fact]
    public void NewAgentInventoryRequest_NameAndDescriptionWithinTheLimits_AreKept()
    {
        string name = new string('a', 62) + Emoji;
        string description = new string('b', 126) + Emoji;

        InventoryItemBase item = Upload(name, description);

        Assert.Equal(name, item.Name);
        Assert.Equal(description, item.Description);
    }

    /// <summary>
    /// Offers a sound with the given name and description, as a viewer does, posts its content to the uploader and
    /// returns the inventory item made from it.
    /// </summary>
    private static InventoryItemBase Upload(string name, string description)
    {
        Scene scene = new SceneHelpers().SetupScene();
        SceneHelpers.SetupSceneModules(scene, new IniConfigSource(), new DefaultPermissionsModule());
        UUID owner = UUID.Random();
        UserAccountHelpers.CreateUserWithInventory(scene, owner);
        SceneHelpers.AddScenePresence(scene, owner);

        // The uploader is added to the caps server as a stream handler; keep it to post the content to.
        BaseHttpServer server = new(0);
        IRequestHandler uploader = null;
        IHttpServer listener = StubProxy.Create<IHttpServer>((method, args) =>
        {
            if (method.Name == nameof(IHttpServer.AddStreamHandler) && args[0] is BinaryStreamHandler handler)
                uploader = handler;
            return (true, method.Invoke(server, args));
        });
        Caps caps = new(listener, "example.org", 9000, "/CAPS/" + UUID.Random(), owner, "Example Region");
        BunchOfCaps bunch = new(scene, owner, caps, new BunchOfCapsConfigOptions { ModelCost = new ModelCost(scene) });
        UUID folder = scene.InventoryService.GetRootFolder(owner).ID;

        LLSDAssetUploadResponse offer = bunch.NewAgentInventoryRequest(new LLSDAssetUploadRequest
        {
            asset_type = "sound",
            inventory_type = "sound",
            folder_id = folder,
            name = name,
            description = description,
            everyone_mask = (int)PermissionMask.All,
            group_mask = (int)PermissionMask.All,
            next_owner_mask = (int)PermissionMask.All,
        });
        Assert.Equal("upload", offer.state);
        BinaryStreamHandler post = Assert.IsType<BinaryStreamHandler>(uploader);

        IOSHttpRequest request = StubProxy.Create<IOSHttpRequest>((method, args) =>
            method.Name == "get_RemoteIPEndPoint" ? (true, new IPEndPoint(IPAddress.Loopback, 13000)) : (false, null));
        post.Handle(post.Path, new MemoryStream([1, 2, 3, 4]), request, new TestOSHttpResponse());

        return Assert.Single(scene.InventoryService.GetFolderItems(owner, folder),
            i => i.AssetType == (int)AssetType.Sound);
    }
}
