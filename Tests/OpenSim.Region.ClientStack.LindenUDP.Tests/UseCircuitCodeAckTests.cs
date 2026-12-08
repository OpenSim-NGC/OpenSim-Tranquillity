/* Copyright (c) 2026 Legion Builds
 *
 * This Source Code Form is subject to the terms of the Mozilla Public
 * License, v. 2.0. If a copy of the MPL was not distributed with this
 * file, You can obtain one at https://mozilla.org/MPL/2.0/.
 */

using System.Net;
using OpenMetaverse;
using OpenMetaverse.Packets;
using OpenSim.Framework;
using OpenSim.Framework.Monitoring;
using OpenSim.Framework.Servers;
using OpenSim.Framework.Servers.HttpServer;
using OpenSim.Region.CoreModules.Framework;
using OpenSim.Region.Framework.Scenes;
using OpenSim.Tests.Common;
using Xunit;

namespace OpenSim.Region.ClientStack.LindenUDP.Tests;

/// <summary>
/// When the ACK for a UseCircuitCode goes out. A viewer protocol client that already holds a child circuit sends
/// UseCircuitCode again when it crosses into that region, and may wait for the ACK before CompleteAgentMovement,
/// so that ACK must not wait for the periodic ACK send. TestLLUDPServer records only immediate sends of ACKs.
/// </summary>
public class UseCircuitCodeAckTests : OpenSimTestCase
{
    private const uint Circuit = 812377;
    private static readonly IPEndPoint Viewer = new(IPAddress.Loopback, 9211);
    private static readonly IPEndPoint Stranger = new(IPAddress.Loopback, 9212);

    private readonly Scene m_scene;
    private readonly CapabilitiesModule m_caps = new();
    private readonly AgentCircuitData m_circuit;
    private readonly TestLLUDPServer m_udp;

    public UseCircuitCodeAckTests()
    {
        Util.FireAndForgetMethod = FireAndForgetMethod.RegressionTest;
        StatsManager.SimExtraStats = new SimExtraStatsCollector();

        // a server (never started) for the caps; OpenSimTestCase removes it again before the next test
        MainServer.Instance.AddHttpServer(new BaseHttpServer(99996));

        m_scene = new SceneHelpers().SetupScene();
        SceneHelpers.SetupSceneModules(m_scene, m_caps);

        m_circuit = SceneHelpers.GenerateAgentData(UUID.Random());
        m_circuit.child = true;
        m_circuit.CapsPath = UUID.Random().ToString();
        m_scene.AuthenticateHandler.AddNewCircuit(Circuit, m_circuit);
        m_caps.SetAgentCapsSeeds(m_circuit);
        m_caps.CreateCaps(m_circuit.AgentID, Circuit);
        m_caps.ActivateCaps(Circuit);

        m_udp = ClientStackHelpers.AddUdpServer(m_scene);
    }

    public override void Dispose()
    {
        Util.FireAndForgetMethod = Util.DefaultFireAndForgetMethod;
        base.Dispose();
    }

    private void Receive(Packet packet, IPEndPoint from)
    {
        byte[] bytes = packet.ToBytes();
        // full size: the server may take it into its buffer pool
        UDPPacketBuffer buffer = new(from) { DataLength = bytes.Length };
        Buffer.BlockCopy(bytes, 0, buffer.Data, 0, bytes.Length);
        m_udp.PacketReceived(buffer);
    }

    private void UseCircuitCode(uint sequence, IPEndPoint from, uint? code = null, UUID? session = null,
        bool resent = false, UUID? agent = null)
    {
        UseCircuitCodePacket packet = new()
        {
            CircuitCode = new UseCircuitCodePacket.CircuitCodeBlock
            {
                Code = code ?? Circuit,
                ID = agent ?? m_circuit.AgentID,
                SessionID = session ?? m_circuit.SessionID
            }
        };
        packet.Header.Reliable = true;
        packet.Header.Resent = resent;
        packet.Header.Sequence = sequence;
        Receive(packet, from);
    }

    private List<uint> ImmediateAcks()
    {
        return m_udp.PacketsSent.OfType<PacketAckPacket>().SelectMany(a => a.Packets).Select(p => p.ID).ToList();
    }

    private LLClientView OpenChildCircuit()
    {
        UseCircuitCode(1, Viewer);
        ScenePresence presence = m_scene.GetScenePresence(m_circuit.AgentID);
        Assert.NotNull(presence);
        Assert.True(presence.IsChildAgent);
        m_udp.PacketsSent.Clear();
        return (LLClientView)presence.ControllingClient;
    }

    [Fact]
    public void ANewCircuit_IsAckedAtOnce()
    {
        UseCircuitCode(1, Viewer);

        Assert.Equal(new uint[] { 1 }, ImmediateAcks());
        ScenePresence presence = m_scene.GetScenePresence(m_circuit.AgentID);
        Assert.True(presence.IsChildAgent);
        Assert.Equal(0, ((LLClientView)presence.ControllingClient).UDPClient.PendingAcks.Count);
    }

    [Fact]
    public void AnExistingChildCircuit_IsAckedAtOnce_AndNotAgainByThePeriodicSend()
    {
        LLClientView client = OpenChildCircuit();

        UseCircuitCode(7, Viewer);

        Assert.Equal(new uint[] { 7 }, ImmediateAcks());
        Assert.Equal(0, client.UDPClient.PendingAcks.Count);
        Assert.Same(client, m_scene.GetScenePresence(m_circuit.AgentID).ControllingClient);
    }

    [Fact]
    public void ARepeatOnAChildCircuit_IsAckedEachTimeAndChangesNothing()
    {
        LLClientView client = OpenChildCircuit();
        ScenePresence presence = m_scene.GetScenePresence(m_circuit.AgentID);

        UseCircuitCode(7, Viewer);
        UseCircuitCode(7, Viewer, resent: true);

        Assert.Equal(new uint[] { 7, 7 }, ImmediateAcks());
        Assert.Equal(0, client.UDPClient.PendingAcks.Count);
        Assert.Same(presence, m_scene.GetScenePresence(m_circuit.AgentID));
        Assert.True(presence.IsChildAgent);
    }

    [Fact]
    public void ARefusedNewCircuit_IsAckedAsBeforeAndAddsNoAgent()
    {
        UseCircuitCode(3, Stranger, code: Circuit + 1);

        // the first ACK for an unknown endpoint is sent without waiting for the authorisation result
        Assert.Equal(new uint[] { 3 }, ImmediateAcks());
        Assert.Null(m_scene.GetScenePresence(m_circuit.AgentID));
        Assert.False(m_scene.TryGetClient(Stranger, out _));
    }

    [Theory]
    [InlineData("code")]
    [InlineData("session")]
    [InlineData("agent")]
    public void ACircuitCodeThatIsNotThisChildCircuits_WaitsForThePeriodicSendAsBefore(string wrong)
    {
        LLClientView client = OpenChildCircuit();

        UseCircuitCode(9, Viewer,
            code: wrong == "code" ? Circuit + 1 : null,
            session: wrong == "session" ? UUID.Random() : null,
            agent: wrong == "agent" ? UUID.Random() : null);

        Assert.Empty(ImmediateAcks());
        Assert.Equal(1, client.UDPClient.PendingAcks.Count);
    }

    [Fact]
    public void ARepeatOnARootAgentsCircuit_WaitsForThePeriodicSendAsBefore()
    {
        LLClientView client = OpenChildCircuit();
        ScenePresence presence = m_scene.GetScenePresence(m_circuit.AgentID);
        // A real arrival sends on a socket this test server never opens; the rule reads only this flag.
        System.Reflection.PropertyInfo? childFlag = typeof(ScenePresence).GetProperty(nameof(ScenePresence.IsChildAgent));
        Assert.NotNull(childFlag);
        childFlag.SetValue(presence, false);
        Assert.False(presence.IsChildAgent);
        m_udp.PacketsSent.Clear();
        int queued = client.UDPClient.PendingAcks.Count;

        UseCircuitCode(13, Viewer);

        Assert.DoesNotContain(13u, ImmediateAcks());
        Assert.Equal(queued + 1, client.UDPClient.PendingAcks.Count);
    }

    [Fact]
    public void AnotherReliablePacketOnAChildCircuit_WaitsForThePeriodicSend()
    {
        LLClientView client = OpenChildCircuit();

        UUIDNameRequestPacket packet = new()
        {
            UUIDNameBlock = new[] { new UUIDNameRequestPacket.UUIDNameBlockBlock { ID = UUID.Random() } }
        };
        packet.Header.Reliable = true;
        packet.Header.Sequence = 11;
        Receive(packet, Viewer);

        Assert.Empty(ImmediateAcks());
        Assert.Equal(1, client.UDPClient.PendingAcks.Count);
    }
}
