/*
 * Copyright (c) Contributors, http://opensimulator.org/
 * See CONTRIBUTORS.TXT for a full list of copyright holders.
 *
 * Redistribution and use in source and binary forms, with or without
 * modification, are permitted provided that the following conditions are met:
 *     * Redistributions of source code must retain the above copyright
 *       notice, this list of conditions and the following disclaimer.
 *     * Redistributions in binary form must reproduce the above copyright
 *       notice, this list of conditions and the following disclaimer in the
 *       documentation and/or other materials provided with the distribution.
 *     * Neither the name of the OpenSimulator Project nor the
 *       names of its contributors may be used to endorse or promote products
 *       derived from this software without specific prior written permission.
 *
 * THIS SOFTWARE IS PROVIDED BY THE DEVELOPERS ``AS IS'' AND ANY
 * EXPRESS OR IMPLIED WARRANTIES, INCLUDING, BUT NOT LIMITED TO, THE IMPLIED
 * WARRANTIES OF MERCHANTABILITY AND FITNESS FOR A PARTICULAR PURPOSE ARE
 * DISCLAIMED. IN NO EVENT SHALL THE CONTRIBUTORS BE LIABLE FOR ANY
 * DIRECT, INDIRECT, INCIDENTAL, SPECIAL, EXEMPLARY, OR CONSEQUENTIAL DAMAGES
 * (INCLUDING, BUT NOT LIMITED TO, PROCUREMENT OF SUBSTITUTE GOODS OR SERVICES;
 * LOSS OF USE, DATA, OR PROFITS; OR BUSINESS INTERRUPTION) HOWEVER CAUSED AND
 * ON ANY THEORY OF LIABILITY, WHETHER IN CONTRACT, STRICT LIABILITY, OR TORT
 * (INCLUDING NEGLIGENCE OR OTHERWISE) ARISING IN ANY WAY OUT OF THE USE OF THIS
 * SOFTWARE, EVEN IF ADVISED OF THE POSSIBILITY OF SUCH DAMAGE.
 */

using Nini.Config;
using OpenMetaverse;
using OpenSim.Framework.Capabilities;
using OpenSim.Framework.Servers.HttpServer;
using OpenSim.Region.CoreModules.World.Permissions;
using OpenSim.Region.Framework.Scenes;
using OpenSim.Tests.Common;
using Xunit;
using Caps = OpenSim.Framework.Capabilities.Caps;

namespace OpenSim.Region.ClientStack.LindenCaps.Tests;

/// <summary>
/// NewFileAgentInventory hands the viewer a path to post the new asset to, and the upload then waits for that
/// post. A second request while the first upload was still waiting registered a second path and left the first
/// one registered until it was posted to or its 120 second timer removed it. The viewer uses the newest path.
/// </summary>
[Collection("EventQueueMainServer")]
public class NewFileAgentInventoryWaitTests : OpenSimTestCase
{
    [Fact]
    public void ASecondRequestRemovesTheWaitingPath()
    {
        Scene scene = new SceneHelpers().SetupScene();
        SceneHelpers.SetupSceneModules(scene, new IniConfigSource(), new DefaultPermissionsModule());
        UUID agent = UUID.Random();
        UserAccountHelpers.CreateUserWithInventory(scene, agent);
        SceneHelpers.AddScenePresence(scene, agent);

        BaseHttpServer server = new(0);
        Caps caps = new(server, "example.org", 9000, "/CAPS/" + UUID.Random(), agent, "Example Region");
        BunchOfCaps bunch = new(scene, agent, caps, new BunchOfCapsConfigOptions { ModelCost = new ModelCost(scene) });

        string first = Offer(bunch);
        Assert.Contains("POST:" + first, server.GetStreamHandlerKeys());

        string second = Offer(bunch);
        Assert.NotEqual(first, second);
        Assert.Contains("POST:" + second, server.GetStreamHandlerKeys());
        Assert.DoesNotContain("POST:" + first, server.GetStreamHandlerKeys());

        string third = Offer(bunch);
        Assert.Contains("POST:" + third, server.GetStreamHandlerKeys());
        Assert.DoesNotContain("POST:" + second, server.GetStreamHandlerKeys());
    }

    /// <summary>Asks for an upload path for a new notecard, as a viewer does, and returns the path.</summary>
    private static string Offer(BunchOfCaps bunch)
    {
        LLSDAssetUploadRequest request = new()
        {
            asset_type = "notecard",
            inventory_type = "notecard",
            name = "note",
            description = "a note",
        };
        LLSDAssetUploadResponse answer = bunch.NewAgentInventoryRequest(request);
        Assert.Equal("upload", answer.state);
        return new Uri(answer.uploader).AbsolutePath;
    }
}
