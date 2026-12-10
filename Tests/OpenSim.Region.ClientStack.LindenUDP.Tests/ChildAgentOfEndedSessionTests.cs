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
using OpenMetaverse.Packets;
using OpenSim.Framework;
using OpenSim.Framework.Monitoring;
using OpenSim.Framework.Servers;
using OpenSim.Framework.Servers.HttpServer;
using OpenSim.Region.CoreModules.Framework;
using OpenSim.Region.CoreModules.Framework.EntityTransfer;
using OpenSim.Region.CoreModules.ServiceConnectorsOut.Presence;
using OpenSim.Region.CoreModules.ServiceConnectorsOut.Simulation;
using OpenSim.Region.Framework.Scenes;
using OpenSim.Tests.Common;
using Xunit;

namespace OpenSim.Region.ClientStack.LindenUDP.Tests;

/// <summary>
/// A user logs out of one region and logs in to a neighbour a moment later. The region they left had already sent
/// the neighbour a child agent for the old session; it arrives after the new login's viewer has connected. The
/// region took the new session's presence for an earlier session's child agent and closed it, which ended the new
/// login ("left ... before it finished arriving from its login: logging the login out"). The old session is no
/// longer in the presence service, so its late child agent is refused and the new session is left alone.
/// </summary>
public class ChildAgentOfEndedSessionTests : OpenSimTestCase
{
    private const uint OldCircuit = 734541;
    private const uint NewCircuit = 734542;
    private static readonly IPEndPoint NewEndPoint = new(IPAddress.Loopback, 9213);

    private readonly TestScene m_scene;
    private readonly CapabilitiesModule m_caps = new();
    private readonly TestLLUDPServer m_udp;

    public ChildAgentOfEndedSessionTests()
    {
        Util.FireAndForgetMethod = FireAndForgetMethod.RegressionTest;
        StatsManager.SimExtraStats = new SimExtraStatsCollector();

        // a server (never started) for the caps; OpenSimTestCase removes it again before the next test
        MainServer.Instance.AddHttpServer(new BaseHttpServer(99994));

        m_scene = new SceneHelpers().SetupScene();
        m_scene.CheckUserPresence = true;
        EntityTransferModule etm = new();
        LocalSimulationConnectorModule lscm = new();
        IConfigSource config = new IniConfigSource();
        IConfig modules = config.AddConfig("Modules");
        modules.Set("EntityTransferModule", etm.Name);
        modules.Set("SimulationServices", lscm.Name);
        SceneHelpers.SetupSceneModules(m_scene, config, lscm, m_caps, etm);
        m_udp = ClientStackHelpers.AddUdpServer(m_scene);
    }

    public override void Dispose()
    {
        Util.FireAndForgetMethod = Util.DefaultFireAndForgetMethod;
        base.Dispose();
    }

    private void UseCircuitCode(uint circuit, AgentCircuitData acd, IPEndPoint from)
    {
        UseCircuitCodePacket uccp = new()
        {
            CircuitCode = new UseCircuitCodePacket.CircuitCodeBlock
            {
                Code = circuit,
                ID = acd.AgentID,
                SessionID = acd.SessionID
            }
        };
        byte[] bytes = uccp.ToBytes();
        // full size: the server may take it into its buffer pool
        UDPPacketBuffer buffer = new(from) { DataLength = bytes.Length };
        Buffer.BlockCopy(bytes, 0, buffer.Data, 0, bytes.Length);
        m_udp.PacketReceived(buffer);
    }

    [Fact]
    public void NewUserConnection_ChildAgentOfEndedSessionAfterNewLoginConnected_IsRefusedAndLoginKept()
    {
        TestHelpers.InMethod();
        UUID agent = UUID.Random();

        // the new login: a presence session, the region told, the viewer connected (a child agent until it is root)
        AgentCircuitData login = SceneHelpers.GenerateAgentData(agent);
        login.circuitcode = NewCircuit;
        login.CapsPath = UUID.Random().ToString();
        ((LocalPresenceServicesConnector)m_scene.PresenceService).m_PresenceService
            .LoginAgent(agent.ToString(), login.SessionID, login.SecureSessionID);
        Assert.True(m_scene.NewUserConnection(login, (uint)TeleportFlags.ViaLogin, null!, out string reason), reason);
        UseCircuitCode(NewCircuit, login, NewEndPoint);
        ScenePresence sp = m_scene.GetScenePresence(agent);
        Assert.NotNull(sp);
        Assert.Contains(agent, m_scene.LoginsAwaitingViewer);

        // the old session's child agent from the region the user logged out of; that session is logged out
        AgentCircuitData old = SceneHelpers.GenerateAgentData(agent);
        old.child = true;
        old.circuitcode = OldCircuit;
        old.CapsPath = UUID.Random().ToString();
        bool accepted = m_scene.NewUserConnection(old, (uint)TeleportFlags.Default, null!, out _);

        Assert.False(accepted, "the ended session's child agent was accepted");
        Assert.False(sp.IsDeleted, "the new login's presence was closed");
        Assert.Same(sp, m_scene.GetScenePresence(agent));
        Assert.Equal(login.SessionID, sp.ControllingClient.SessionId);
        Assert.Contains(agent, m_scene.LoginsAwaitingViewer);
        Assert.NotNull(m_scene.PresenceService.GetAgent(login.SessionID));
        Assert.NotNull(m_scene.AuthenticateHandler.GetAgentCircuitData(NewCircuit));
        Assert.Null(m_scene.AuthenticateHandler.GetAgentCircuitData(OldCircuit));
    }
}
