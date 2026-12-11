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
using OpenSim.Framework;
using OpenSim.Region.CoreModules.Framework.UserManagement;
using OpenSim.Region.Framework.Interfaces;
using OpenSim.Tests.Common;
using Xunit;

namespace OpenSim.Region.Framework.Scenes.Tests;

/// <summary>
/// The modules that register an agent's caps look the agent up as they do: GetAssetsModule takes a Hypergrid
/// visitor's home asset service from the user management module, and with none its caps never fetch from the
/// visitor's grid. The visitor was cached only after the caps were made, so on a region that had not seen them
/// since it started, their own bakes and textures answered 404 for the whole visit.
/// </summary>
public class HypergridVisitorCapsTests : OpenSimTestCase
{
    private const string HomeURI = "http://visitors-grid.example:8002/";

    /// <summary>Records what the user management module knows of each agent when its caps are made.</summary>
    private sealed class RecordingCapsModule : ICapabilitiesModule
    {
        private readonly Scene m_scene;
        public readonly Dictionary<UUID, string> HomeAtCreateCaps = new();

        public RecordingCapsModule(Scene scene) => m_scene = scene;

        // GetAssetsModule asks GetUserServerURL, which answers nothing at all for a user it does not know, and
        // otherwise asks the user's home grid (not reachable here): the home URL is what it starts from.
        public void CreateCaps(UUID agentId, uint circuitCode) =>
            HomeAtCreateCaps[agentId] = m_scene.UserManagementModule.GetUserHomeURL(agentId);

        public void RemoveCaps(UUID agentId, uint circuitCode) { }
        public OpenSim.Framework.Capabilities.Caps GetCapsForUser(uint circuitCode) => null;
        public void SetAgentCapsSeeds(AgentCircuitData agent) { }
        public Dictionary<ulong, string> GetChildrenSeeds(UUID agentID) => new();
        public string GetChildSeed(UUID agentID, ulong handle) => null;
        public void SetChildrenSeed(UUID agentID, Dictionary<ulong, string> seeds) { }
        public void DropChildSeed(UUID agentID, ulong handle) { }
        public string GetCapsPath(UUID agentId) => null;
        public void ActivateCaps(uint circuitCode) { }
    }

    [Fact]
    public void NewUserConnection_UnseenHypergridVisitor_IsKnownWhenItsCapsAreMade()
    {
        TestHelpers.InMethod();
        Scene scene = new SceneHelpers().SetupScene();
        IConfigSource config = new IniConfigSource();
        config.AddConfig("Modules");
        SceneHelpers.SetupSceneModules(scene, config, new UserManagementModule());
        RecordingCapsModule caps = new(scene);
        scene.RegisterModuleInterface<ICapabilitiesModule>(caps);
        scene.SetModuleInterfaces();

        UUID visitor = TestHelpers.ParseTail(0x7);
        AgentCircuitData acd = SceneHelpers.GenerateAgentData(visitor);
        acd.firstname = "Test.Visitor";
        acd.lastname = "@visitors-grid.example:8002";
        acd.ServiceURLs = new Dictionary<string, object> { ["HomeURI"] = HomeURI, ["AssetServerURI"] = HomeURI };

        bool accepted = scene.NewUserConnection(acd, (uint)Constants.TeleportFlags.ViaLogin, null, out string reason);

        Assert.True(accepted, reason);
        Assert.True(caps.HomeAtCreateCaps.ContainsKey(visitor), "no caps were made for the visitor");
        Assert.Equal(HomeURI.TrimEnd('/'), caps.HomeAtCreateCaps[visitor]);
    }
}
