/* Copyright (c) 2026 Legion Builds
 *
 * This Source Code Form is subject to the terms of the Mozilla Public
 * License, v. 2.0. If a copy of the MPL was not distributed with this
 * file, You can obtain one at https://mozilla.org/MPL/2.0/.
 */

using System;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Threading;
using OpenMetaverse;
using OpenMetaverse.Packets;
using OpenSim.Framework;
using OpenSim.Region.Framework.Scenes;
using OpenSim.Tests.Common;
using Xunit;

namespace OpenSim.Region.ClientStack.LindenUDP.Tests;

/// <summary>
/// A client with more than 50 unacknowledged packets is sent nothing but resends until ACKs arrive. The outbound loop
/// sleeps only after a pass in which nothing was sent, so such a client must not count as a packet sent when nothing
/// was: otherwise the loop runs without pause for as long as the client is stalled.
/// </summary>
public class UnackedStallOutboundTests : OpenSimTestCase
{
    private readonly Scene m_scene;
    private readonly TestLLUDPServer m_udp;

    // The server is not started; packets it sends leave through this socket.
    private readonly Socket m_socket = new(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);

    public UnackedStallOutboundTests()
    {
        Util.FireAndForgetMethod = FireAndForgetMethod.RegressionTest;
        m_scene = new SceneHelpers().SetupScene();
        m_udp = ClientStackHelpers.AddUdpServer(m_scene);
        typeof(OpenSimUDPBase).GetField("m_udpSocket", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public)
            .SetValue(m_udp, m_socket);
    }

    public override void Dispose()
    {
        Util.FireAndForgetMethod = Util.DefaultFireAndForgetMethod;
        m_socket.Dispose();
        base.Dispose();
    }

    [Fact]
    public void StalledClientWithNothingToSend_PassSendsNothing()
    {
        LLClientView client = AddStalledClient(1);

        bool sent = Pass(client);

        Assert.False(sent, "the pass counts a packet as sent, so the loop does not sleep");
    }

    [Fact]
    public void StalledClientWithAPacketQueued_HoldsItAndPassSendsNothing()
    {
        LLClientView client = AddStalledClient(1);
        Queue(client.UDPClient, ThrottleOutPacketType.Task);
        int before = client.UDPClient.PacketsSent;

        bool sent = Pass(client);

        Assert.Equal(before, client.UDPClient.PacketsSent);
        Assert.False(sent, "the pass counts a packet as sent, so the loop does not sleep");
    }

    [Fact]
    public void StalledClient_IsSentItsResendAndThenNothing()
    {
        LLClientView client = AddStalledClient(1);
        LLUDPClient udp = client.UDPClient;
        OutgoingPacket lost = Reliable(udp, ThrottleOutPacketType.Task, m_udp.ResendUnacked);
        lost.SequenceNumber = 5000;
        lost.TickCount = (Environment.TickCount - 600_000) & int.MaxValue;
        udp.NeedAcks.Add(lost);

        m_udp.RunOutgoingPass(true, false, false, client);
        PassUntil(() => udp.PacketsResent == 1, client);
        bool idlePass = Pass(client);
        Assert.False(idlePass, "the pass counts a packet as sent, so the loop does not sleep");
    }

    [Fact]
    public void StalledClient_StillGetsAcksAndPings()
    {
        LLClientView client = AddStalledClient(1);
        LLUDPClient udp = client.UDPClient;
        udp.PendingAcks.Enqueue(77);
        int before = udp.PacketsSent;

        m_udp.RunOutgoingPass(false, true, true, client);
        bool idlePass = Pass(client);

        Assert.Equal(0, udp.PendingAcks.Count);
        // one PacketAck and one StartPingCheck
        Assert.Equal(before + 2, udp.PacketsSent);
        Assert.False(idlePass, "the pass counts a packet as sent, so the loop does not sleep");
    }

    [Fact]
    public void HealthyClientBesideAStalledOne_IsSentItsPacketAndThenNothing()
    {
        LLClientView stalled = AddStalledClient(1);
        LLClientView healthy = AddClient(2);
        Queue(healthy.UDPClient, ThrottleOutPacketType.Task);
        int before = healthy.UDPClient.PacketsSent;

        PassUntil(() => healthy.UDPClient.PacketsSent == before + 1, stalled, healthy);
        bool idlePass = Pass(stalled, healthy);
        Assert.False(idlePass, "the pass counts a packet as sent, so the loop does not sleep");
    }

    [Fact]
    public void StalledClient_ResendCancelledByAnAck_DoesNotHoldBackTheNextOne()
    {
        LLClientView client = AddStalledClient(1);
        LLUDPClient udp = client.UDPClient;
        OutgoingPacket cancelled = Queue(udp, ThrottleOutPacketType.Resend);
        cancelled.Buffer = null;
        Queue(udp, ThrottleOutPacketType.Resend);
        int before = udp.PacketsSent;

        bool discardPass = Pass(client);

        Assert.True(discardPass, "the loop sleeps with a resend still queued behind a cancelled one");
        PassUntil(() => udp.PacketsSent == before + 1, client);
    }

    private bool Pass(params LLClientView[] clients)
    {
        return m_udp.RunOutgoingPass(false, false, false, clients.Cast<IClientAPI>().ToArray());
    }

    /// <summary>Passes until the throttle has let the packet out.</summary>
    private void PassUntil(Func<bool> done, params LLClientView[] clients)
    {
        bool reached = SpinWait.SpinUntil(() =>
        {
            Pass(clients);
            return done();
        }, TimeSpan.FromSeconds(10));
        Assert.True(reached, "the packet was not sent");
    }

    /// <summary>A client with nothing waiting to go out.</summary>
    private LLClientView AddClient(uint number)
    {
        ScenePresence sp = AddPresence(number);
        LLClientView client = (LLClientView)sp.ControllingClient;

        for (int i = 0; Pass(client) && i < 1000 && client.UDPClient.NeedAcks.Count() <= 50; i++)
        {
        }

        return client;
    }

    /// <summary>As ClientStackHelpers.AddChildClient, with its own endpoint so that two clients can be added.</summary>
    private ScenePresence AddPresence(uint number)
    {
        UUID agentId = TestHelpers.ParseTail((int)number);
        UUID sessionId = TestHelpers.ParseTail(0x100 + (int)number);
        UseCircuitCodePacket packet = new()
        {
            CircuitCode = new UseCircuitCodePacket.CircuitCodeBlock
            {
                Code = 9000 + number,
                ID = agentId,
                SessionID = sessionId
            }
        };
        byte[] bytes = packet.ToBytes();
        UDPPacketBuffer buffer = new(new IPEndPoint(IPAddress.Loopback, 9000 + (int)number)) { DataLength = bytes.Length };
        Buffer.BlockCopy(bytes, 0, buffer.Data, 0, bytes.Length);
        m_scene.AuthenticateHandler.AddNewCircuit(9000 + number, new AgentCircuitData { AgentID = agentId, SessionID = sessionId });
        m_udp.PacketReceived(buffer);

        return m_scene.GetScenePresence(agentId);
    }

    private LLClientView AddStalledClient(uint number)
    {
        LLClientView client = AddClient(number);
        LLUDPClient udp = client.UDPClient;
        for (uint i = 0; i < 60; i++)
        {
            OutgoingPacket unacked = Reliable(udp, ThrottleOutPacketType.Task, m_udp.ResendUnacked);
            unacked.SequenceNumber = 1000 + i;
            unacked.TickCount = Environment.TickCount & int.MaxValue;
            udp.NeedAcks.Add(unacked);
        }
        return client;
    }

    private static OutgoingPacket Reliable(LLUDPClient udp, ThrottleOutPacketType category, UnackedPacketMethod method)
    {
        UDPPacketBuffer buffer = new(udp.RemoteEndPoint) { DataLength = 20 };
        buffer.Data[0] = Helpers.MSG_RELIABLE;
        return new OutgoingPacket(udp, buffer, category, method);
    }

    private OutgoingPacket Queue(LLUDPClient udp, ThrottleOutPacketType category)
    {
        OutgoingPacket packet = Reliable(udp, category, m_udp.ResendUnacked);
        Assert.True(udp.EnqueueOutgoing(packet));
        return packet;
    }
}
