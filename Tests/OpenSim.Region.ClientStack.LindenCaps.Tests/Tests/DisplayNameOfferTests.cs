/* Copyright (c) 2026 azdesigncom
 *
 * This Source Code Form is subject to the terms of the Mozilla Public
 * License, v. 2.0. If a copy of the MPL was not distributed with this
 * file, You can obtain one at https://mozilla.org/MPL/2.0/.
 */

using System.Collections.Specialized;
using Nini.Config;
using OpenMetaverse;
using OpenMetaverse.StructuredData;
using OpenSim.Framework;
using OpenSim.Framework.Servers.HttpServer;
using OpenSim.Region.CoreModules.World.Permissions;
using OpenSim.Region.Framework.Scenes;
using OpenSim.Services.Interfaces;
using OpenSim.Tests.Common;
using Xunit;
using Caps = OpenSim.Framework.Capabilities.Caps;

namespace OpenSim.Region.ClientStack.LindenCaps.Tests;

public class DisplayNameOfferTests
{
    [Fact]
    public void GetDisplayNames_MixedOwners_ReportsMissingIdOnceForViewerFallback()
    {
        UUID resident = UUID.Random(), missing = UUID.Random();
        Scene scene = new SceneHelpers().SetupScene();
        SceneHelpers.SetupSceneModules(scene, new IniConfigSource(), new DefaultPermissionsModule());
        UserAccountHelpers.CreateUserWithInventory(scene, resident);
        SceneHelpers.AddScenePresence(scene, resident);
        UserData local = new() { Id = resident, FirstName = "QA", LastName = "Resident" };
        scene.RegisterModuleInterface(StubProxy.Create<IUserManagement>((method, args) =>
            method.Name == nameof(IUserManagement.GetKnownUsers) ? (true, new List<UserData> { local }) : (false, null)));
        Caps caps = new(new BaseHttpServer(0), "example.org", 9000, "/CAPS/" + UUID.Random(), resident, "Example Region");
        BunchOfCaps handler = new(scene, resident, caps, new BunchOfCapsConfigOptions { ModelCost = new ModelCost(scene) });
        NameValueCollection ids = new() { { "ids", missing.ToString() }, { "ids", resident.ToString() }, { "ids", missing.ToString() } };
        var request = StubProxy.Create<IOSHttpRequest>((method, args) => method.Name switch
        {
            "get_HttpMethod" => (true, "GET"),
            "get_QueryString" => (true, ids),
            _ => (false, null)
        });
        var response = new TestOSHttpResponse();

        handler.GetDisplayNames(request, response);

        Assert.Equal(200, response.StatusCode);
        var result = (OSDMap)OSDParser.DeserializeLLSDXml(response.RawBuffer);
        Assert.Equal(resident, ((OSDMap)Assert.Single((OSDArray)result["agents"]))["id"].AsUUID());
        Assert.True(result.ContainsKey("bad_ids"));
        Assert.Equal(missing, Assert.Single((OSDArray)result["bad_ids"]).AsUUID());
    }
}
