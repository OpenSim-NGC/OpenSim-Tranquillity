/* Copyright (c) 2026 Legion Builds
 *
 * This Source Code Form is subject to the terms of the Mozilla Public
 * License, v. 2.0. If a copy of the MPL was not distributed with this
 * file, You can obtain one at https://mozilla.org/MPL/2.0/.
 */

using OpenMetaverse.Packets;
using OpenSim.Framework;
using OpenSim.Region.Framework.Scenes;
using OpenSim.Tests.Common;
using Xunit;

namespace OpenSim.Region.ClientStack.LindenUDP.Tests;

/// <summary>A KillObject packet names up to 200 objects; every object is named once, however many there are.</summary>
public class KillObjectPackingTests : OpenSimTestCase
{
    public KillObjectPackingTests()
    {
        // everything on this thread: the circuit is made when the packet is handled
        Util.FireAndForgetMethod = FireAndForgetMethod.RegressionTest;
    }

    public override void Dispose()
    {
        Util.FireAndForgetMethod = Util.DefaultFireAndForgetMethod;
        base.Dispose();
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1, 1)]
    [InlineData(199, 199)]
    [InlineData(200, 200)]
    [InlineData(201, 200, 1)]
    [InlineData(400, 200, 200)]
    [InlineData(450, 200, 200, 50)]
    public void EveryObjectIsNamedOnce(int objects, params int[] perPacket)
    {
        Scene scene = new SceneHelpers().SetupScene();
        TestLLUDPServer udpServer = ClientStackHelpers.AddUdpServer(scene);
        ScenePresence viewer = ClientStackHelpers.AddChildClient(
            scene, udpServer, TestHelpers.ParseTail(0x1), TestHelpers.ParseTail(0x2), 123456);
        List<uint> ids = Enumerable.Range(1000, objects).Select(i => (uint)i).ToList();
        udpServer.PacketsSent.Clear();

        viewer.ControllingClient.SendKillObject(ids);

        List<KillObjectPacket> kills = udpServer.PacketsSent.OfType<KillObjectPacket>().ToList();
        Assert.Equal(perPacket, kills.Select(k => k.ObjectData.Length));
        Assert.Equal(ids, kills.SelectMany(k => k.ObjectData).Select(o => o.ID));

        scene.CloseAgent(viewer.UUID, true);
    }
}
