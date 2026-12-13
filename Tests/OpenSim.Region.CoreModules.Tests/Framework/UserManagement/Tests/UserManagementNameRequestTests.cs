/*
 * Copyright (c) 2025, Tranquillity - OpenSimulator NGC
 * Utopia Skye LLC
 *
 * This Source Code Form is subject to the terms of the
 * Mozilla Public License, v. 2.0. If a copy of the MPL was not distributed
 * with this file, You can obtain one at http://mozilla.org/MPL/2.0/.
 */

using Nini.Config;
using OpenMetaverse;
using OpenSim.Framework;
using OpenSim.Region.Framework.Interfaces;
using OpenSim.Region.Framework.Scenes;
using OpenSim.Services.Interfaces;
using OpenSim.Tests.Common;
using Xunit;

namespace OpenSim.Region.CoreModules.Framework.UserManagement.Tests;

/// <summary>
/// A viewer's UUIDNameRequest for an id that neither the account service nor GridUser knows gets the
/// same UUIDNameReply every time it asks, whether the module looks the id up or answers from its cache.
/// </summary>
public class UserManagementNameRequestTests : OpenSimTestCase
{
    private static readonly UUID NobodyID = new("00000000-0000-4000-8000-000000000089");

    /// <summary>Runs each queued lookup at once, so the test sees its reply without waiting.</summary>
    private sealed class InlineThrottle : IServiceThrottleModule
    {
        public void Enqueue(string category, string itemid, Action continuation) => continuation();
    }

    private sealed class TestUserManagementModule : UserManagementModule
    {
        public TestUserManagementModule()
        {
            m_userAccountService = StubProxy.Create<IUserAccountService>();
            m_gridUserService = StubProxy.Create<IGridUserService>();
            m_ServiceThrottle = new InlineThrottle();
        }

        public void NameRequest(UUID id, IClientAPI client) => HandleUUIDNameRequest(id, client);
    }

    private sealed class NameReplyClient : TestClient
    {
        public readonly List<(UUID Id, string First, string Last)> Replies = new();

        public NameReplyClient(AgentCircuitData agentData, Scene scene) : base(agentData, scene)
        {
        }

        public override void SendNameReply(UUID profileId, string firstname, string lastname)
        {
            Replies.Add((profileId, firstname, lastname));
        }
    }

    [Fact]
    public void HandleUUIDNameRequest_IdNobodyKnows_EveryRequestGetsTheSameReply()
    {
        TestUserManagementModule umm = new();
        TestScene scene = new SceneHelpers().SetupScene();
        IConfigSource config = new IniConfigSource();
        config.AddConfig("Modules");
        SceneHelpers.SetupSceneModules(scene, config, umm);
        NameReplyClient client = new(SceneHelpers.GenerateAgentData(TestHelpers.ParseTail(0x1)), scene);

        umm.NameRequest(NobodyID, client);
        umm.NameRequest(NobodyID, client);

        Assert.True(client.Replies.Count == 2,
            $"expected a reply to each of the 2 requests, got {client.Replies.Count}");
        Assert.Equal((NobodyID, "Unknown", NobodyID.ToString()), client.Replies[0]);
        Assert.Equal(client.Replies[0], client.Replies[1]);
    }
}
