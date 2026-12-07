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
using OpenSim.Region.CoreModules.ServiceConnectorsOut.Simulation;
using OpenSim.Region.CoreModules.ServiceConnectorsOut.Presence;
using OpenSim.Region.Framework.Scenes;
using OpenSim.Tests.Common;
using Xunit;

namespace OpenSim.Region.ClientStack.LindenUDP.Tests;

/// <summary>
/// A user logs out of one region and, a moment later, logs in to a neighbour on the same simulator where the old
/// session still has its child agent (the old region closes it asynchronously, and here the login came first).
/// The login reused that child agent; the new session's UseCircuitCode then found the old session's client, closed
/// it, and that close removed the circuit the login had just registered, so the new connection was dropped
/// ("its circuit … was removed while it connected").
/// </summary>
public class LoginOverChildAgentOfEarlierSessionTests : OpenSimTestCase
{
    private const uint OldCircuit = 734531;
    private const uint NewCircuit = 734532;
    private static readonly IPEndPoint OldEndPoint = new(IPAddress.Loopback, 9211);
    private static readonly IPEndPoint NewEndPoint = new(IPAddress.Loopback, 9212);

    private readonly Scene m_scene;
    private readonly CapabilitiesModule m_caps = new();
    private readonly AgentCircuitData m_old;
    private readonly TestLLUDPServer m_udp;

    public LoginOverChildAgentOfEarlierSessionTests()
    {
        Util.FireAndForgetMethod = FireAndForgetMethod.RegressionTest;
        StatsManager.SimExtraStats = new SimExtraStatsCollector();

        // a server (never started) for the caps; OpenSimTestCase removes it again before the next test
        MainServer.Instance.AddHttpServer(new BaseHttpServer(99995));

        m_scene = new SceneHelpers().SetupScene();
        EntityTransferModule etm = new();
        LocalSimulationConnectorModule lscm = new();
        IConfigSource config = new IniConfigSource();
        IConfig modules = config.AddConfig("Modules");
        modules.Set("EntityTransferModule", etm.Name);
        modules.Set("SimulationServices", lscm.Name);
        SceneHelpers.SetupSceneModules(m_scene, config, lscm, m_caps, etm);
        m_udp = ClientStackHelpers.AddUdpServer(m_scene);

        // the earlier session's child agent, connected, as a neighbour of the region the user was in
        m_old = SceneHelpers.GenerateAgentData(UUID.Random());
        m_old.child = true;
        m_old.CapsPath = UUID.Random().ToString();
        m_scene.AuthenticateHandler.AddNewCircuit(OldCircuit, m_old);
        m_caps.SetAgentCapsSeeds(m_old);
        m_caps.CreateCaps(m_old.AgentID, OldCircuit);
        m_caps.ActivateCaps(OldCircuit);
        UseCircuitCode(OldCircuit, m_old, OldEndPoint);
        Assert.True(m_scene.GetScenePresence(m_old.AgentID).IsChildAgent);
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

    /// <summary>What the login service does for the new session: a presence session, then the region told.</summary>
    private AgentCircuitData Login()
    {
        AgentCircuitData acd = SceneHelpers.GenerateAgentData(m_old.AgentID);
        acd.circuitcode = NewCircuit;
        acd.CapsPath = UUID.Random().ToString();
        ((LocalPresenceServicesConnector)m_scene.PresenceService).m_PresenceService
            .LoginAgent(acd.AgentID.ToString(), acd.SessionID, acd.SecureSessionID);
        Assert.True(m_scene.NewUserConnection(acd, (uint)TeleportFlags.ViaLogin, null, out string reason), reason);
        return acd;
    }

    [Fact]
    public void NewUserConnection_LoginWhileChildAgentOfEarlierSessionIsConnected_NewConnectionIsAdded()
    {
        TestHelpers.InMethod();

        AgentCircuitData login = Login();
        UseCircuitCode(NewCircuit, login, NewEndPoint);

        ScenePresence sp = m_scene.GetScenePresence(login.AgentID);
        Assert.True(sp is not null, "the new session's connection was dropped: no presence");
        Assert.Equal(NewCircuit, sp.ControllingClient.CircuitCode);
        Assert.Equal(login.SessionID, sp.ControllingClient.SessionId);
        Assert.NotNull(m_scene.AuthenticateHandler.GetAgentCircuitData(NewCircuit));
        Assert.NotNull(m_caps.GetCapsForUser(NewCircuit));
    }

    [Fact]
    public void NewUserConnection_LoginWhileChildAgentOfEarlierSessionIsConnected_OldChildAgentIsClosed()
    {
        TestHelpers.InMethod();
        ScenePresence old = m_scene.GetScenePresence(m_old.AgentID);

        Login();

        // the earlier session's child agent cannot carry the new session: it is closed now, not left for the old
        // region's close (which may arrive while the login uses it) or for the new UseCircuitCode to find
        Assert.True(old.IsDeleted, "the earlier session's child agent is still in the region");
        Assert.Null(m_scene.AuthenticateHandler.GetAgentCircuitData(OldCircuit));
        Assert.Null(m_caps.GetCapsForUser(OldCircuit));
        Assert.NotNull(m_scene.AuthenticateHandler.GetAgentCircuitData(NewCircuit));
        Assert.NotNull(m_caps.GetCapsForUser(NewCircuit));
    }
}
