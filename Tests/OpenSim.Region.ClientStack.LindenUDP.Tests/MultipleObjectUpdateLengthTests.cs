/*
 * Copyright (c) 2026, Tranquillity - OpenSimulator NGC
 * Utopia Skye LLC
 *
 * This Source Code Form is subject to the terms of the
 * Mozilla Public License, v. 2.0. If a copy of the MPL was not distributed
 * with this file, You can obtain one at http://mozilla.org/MPL/2.0/.
 */

using System.Reflection;
using OpenMetaverse;
using OpenMetaverse.Packets;
using OpenSim.Framework;
using OpenSim.Framework.Monitoring;
using OpenSim.Region.Framework.Scenes;
using OpenSim.Tests.Common;
using Xunit;

namespace OpenSim.Region.ClientStack.LindenUDP.Tests;

/// <summary>
/// A MultipleObjectUpdate block carries 12 bytes for each of position, rotation and scale named by its type.
/// A block with less data than its type needs is ignored; a block with enough data is applied.
/// </summary>
public class MultipleObjectUpdateLengthTests : OpenSimTestCase
{
    private static readonly MethodInfo HandleMultipleObjUpdate =
        typeof(LLClientView).GetMethod("HandleMultipleObjUpdate", BindingFlags.NonPublic | BindingFlags.Static)!;

    public MultipleObjectUpdateLengthTests()
    {
        Util.FireAndForgetMethod = FireAndForgetMethod.RegressionTest;
        StatsManager.SimExtraStats = new SimExtraStatsCollector();
    }

    public override void Dispose()
    {
        Util.FireAndForgetMethod = Util.DefaultFireAndForgetMethod;
        base.Dispose();
    }

    [Theory]
    [InlineData(1, 0)]
    [InlineData(1, 11)]
    [InlineData(2, 8)]
    [InlineData(4, 4)]
    [InlineData(5, 12)]
    [InlineData(0x0B, 23)]
    [InlineData(0x1D, 12)]
    public void HandleMultipleObjUpdate_ShortBlock_IsIgnored(byte type, int length)
    {
        TestHelpers.InMethod();

        int changes = Send(type, new byte[length]);

        Assert.Equal(0, changes);
    }

    [Theory]
    [InlineData(1, 12)]
    [InlineData(2, 12)]
    [InlineData(5, 24)]
    [InlineData(0x0B, 24)]
    [InlineData(0x1D, 36)]
    public void HandleMultipleObjUpdate_FullBlock_IsApplied(byte type, int length)
    {
        TestHelpers.InMethod();

        int changes = Send(type, new byte[length]);

        Assert.Equal(1, changes);
    }

    private static int Send(byte type, byte[] data)
    {
        Scene scene = new SceneHelpers().SetupScene();
        TestLLUDPServer udp = ClientStackHelpers.AddUdpServer(scene);
        ScenePresence sp = ClientStackHelpers.AddChildClient(scene, udp, UUID.Random(), UUID.Random(), 734650);
        LLClientView client = (LLClientView)sp.ControllingClient;
        SceneObjectGroup sog = SceneHelpers.AddSceneObject(scene);

        int changes = 0;
        client.onClientChangeObject += (_, _, _) => changes++;

        MultipleObjectUpdatePacket packet = new();
        packet.AgentData.AgentID = sp.UUID;
        packet.AgentData.SessionID = client.SessionId;
        packet.ObjectData =
        [
            new MultipleObjectUpdatePacket.ObjectDataBlock
            {
                ObjectLocalID = sog.RootPart.LocalId,
                Type = type,
                Data = data,
            },
        ];
        HandleMultipleObjUpdate.Invoke(null, [client, packet]);

        scene.CloseAgent(sp.UUID, true);
        return changes;
    }
}
