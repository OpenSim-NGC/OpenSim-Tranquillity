/*
 * Copyright (c) 2025, Tranquillity - OpenSimulator NGC
 * Utopia Skye LLC
 *
 * This Source Code Form is subject to the terms of the
 * Mozilla Public License, v. 2.0. If a copy of the MPL was not distributed
 * with this file, You can obtain one at http://mozilla.org/MPL/2.0/.
 */

using OpenMetaverse;
using OpenSim.Framework;
using OpenSim.Region.Framework.Scenes;
using OpenSim.Tests.Common;
using Xunit;

namespace OpenSim.Region.ClientStack.LindenUDP.Tests;

/// <summary>
/// ImprovedTerseObjectUpdate packets are filled with blocks up to LLUDPServer.MAXPAYLOAD; the block that crosses it
/// starts the next packet. The viewer reads as many blocks as the count byte says, so every block written must be
/// counted, and every update queued must reach a packet.
/// </summary>
public class TerseUpdateBlockCountTests : OpenSimTestCase
{
    private const byte ImprovedTerseObjectUpdateId = 15; // high frequency
    private const int CountIndex = 17;

    public TerseUpdateBlockCountTests()
    {
        // everything on this thread: the circuit is made when the packet is handled
        Util.FireAndForgetMethod = FireAndForgetMethod.RegressionTest;
    }

    public override void Dispose()
    {
        Util.FireAndForgetMethod = Util.DefaultFireAndForgetMethod;
        base.Dispose();
    }

    /// <summary>
    /// The local IDs of the blocks the viewer reads from an ImprovedTerseObjectUpdate as built (not zero encoded):
    /// the count byte, then per block a one byte length and its data (local ID first), and a two byte texture entry
    /// length and its data. Asserts that nothing is left after the counted blocks.
    /// </summary>
    private static List<uint> ReadTerseBlocks(byte[] packet)
    {
        List<uint> ids = new();
        int count = packet[CountIndex];
        int pos = CountIndex + 1;
        for (int i = 0; i < count; ++i)
        {
            int len = packet[pos++];
            ids.Add(Utils.BytesToUInt(packet, pos));
            pos += len;
            int textureLen = Utils.BytesToUInt16(packet, pos);
            pos += 2 + textureLen;
        }
        Assert.True(pos == packet.Length,
            $"the packet has {packet.Length - pos} bytes after its {count} counted blocks: a block the viewer does not read");
        return ids;
    }

    [Theory]
    [InlineData(18)] // the blocks end under MAXPAYLOAD
    [InlineData(19)] // the last block ends past it
    [InlineData(20)] // a block past it with one after it
    [InlineData(37)] // the last block ends past it in the second packet
    public void FlushPrimUpdates_AvatarTerseUpdates_EveryBlockIsCountedAndSent(int avatars)
    {
        TestHelpers.InMethod();
        Scene scene = new SceneHelpers().SetupScene();
        TestLLUDPServer udpServer = ClientStackHelpers.AddUdpServer(scene);
        ScenePresence viewer = ClientStackHelpers.AddChildClient(
            scene, udpServer, TestHelpers.ParseTail(0x1), TestHelpers.ParseTail(0x2), 123456);
        LLClientView client = (LLClientView)viewer.ControllingClient;
        client.IsActive = true;

        List<ScenePresence> others = new();
        for (int i = 0; i < avatars; ++i)
            others.Add(SceneHelpers.AddScenePresence(scene, TestHelpers.ParseTail(0x100 + i)));
        // the updates of the arrivals themselves
        client.FlushPrimUpdates();
        udpServer.BuffersSent.Clear();

        foreach (ScenePresence sp in others)
            client.SendEntityUpdate(sp, PrimUpdateFlags.TerseUpdate);
        client.FlushPrimUpdates();

        List<byte[]> terse = udpServer.BuffersSent
            .Where(b => b.Category == ThrottleOutPacketType.Task && b.Data[6] == ImprovedTerseObjectUpdateId)
            .Select(b => b.Data)
            .ToList();
        Assert.NotEmpty(terse);
        List<uint> sent = terse.SelectMany(ReadTerseBlocks).ToList();
        Assert.Equal(others.Select(sp => sp.LocalId).Order(), sent.Order());
        Assert.All(terse, p => Assert.True(p.Length <= LLUDPServer.MAXPAYLOAD, $"a packet of {p.Length} bytes"));

        scene.CloseAgent(viewer.UUID, true);
    }
}
