/*
 * Copyright (c) 2026, Tranquillity - OpenSimulator NGC
 * Utopia Skye LLC
 *
 * This Source Code Form is subject to the terms of the
 * Mozilla Public License, v. 2.0. If a copy of the MPL was not distributed
 * with this file, You can obtain one at http://mozilla.org/MPL/2.0/.
 */

using System.Reflection;
using OpenMetaverse.Packets;
using OpenSim.Framework;
using OpenSim.Region.Framework.Scenes;
using OpenSim.Tests.Common;
using Xunit;

namespace OpenSim.Region.ClientStack.LindenUDP.Tests;

/// <summary>
/// An object is marked deleted while it waits to be taken into inventory, which can still fail: a viewer that was told
/// it is gone would not show it any more.
/// </summary>
public class TakenObjectKillTests : OpenSimTestCase
{
    public TakenObjectKillTests()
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
    [InlineData(true, 0)]
    [InlineData(false, 1)]
    public void AnUpdateOfADeletedObjectKillsItUnlessItWaitsToBeTaken(bool pending, int kills)
    {
        (TestLLUDPServer server, LLClientView client, SceneObjectGroup group) = DeletedObject(pending);

        client.SendEntityUpdate(group.RootPart, PrimUpdateFlags.FullUpdate);
        client.FlushPrimUpdates();

        Assert.Equal(kills, Kills(server, group));
    }

    [Theory]
    [InlineData(true, 0)]
    [InlineData(false, 1)]
    public void MovingADeletedObjectKillsItUnlessItWaitsToBeTaken(bool pending, int kills)
    {
        (TestLLUDPServer server, LLClientView client, SceneObjectGroup group) = DeletedObject(pending);
        MultipleObjectUpdatePacket move = new();
        move.AgentData.AgentID = client.AgentId;
        move.AgentData.SessionID = client.SessionId;
        move.ObjectData =
            [new MultipleObjectUpdatePacket.ObjectDataBlock { ObjectLocalID = group.LocalId, Type = 1, Data = new byte[12] }];

        typeof(LLClientView).GetMethod("HandleMultipleObjUpdate", BindingFlags.NonPublic | BindingFlags.Static)!
            .Invoke(null, [client, move]);

        Assert.Equal(kills, Kills(server, group));
    }

    private static (TestLLUDPServer, LLClientView, SceneObjectGroup) DeletedObject(bool pending)
    {
        Scene scene = new SceneHelpers().SetupScene();
        TestLLUDPServer server = ClientStackHelpers.AddUdpServer(scene);
        ScenePresence viewer = ClientStackHelpers.AddChildClient(
            scene, server, TestHelpers.ParseTail(0x1), TestHelpers.ParseTail(0x2), 123456);
        LLClientView client = (LLClientView)viewer.ControllingClient;
        client.IsActive = true;
        SceneObjectGroup group = SceneHelpers.AddSceneObject(scene, "taken", TestHelpers.ParseTail(0x900));
        client.FlushPrimUpdates();
        server.PacketsSent.Clear();

        Mark(group, nameof(SceneObjectGroup.IsDeletePending), pending);
        Mark(group, nameof(SceneObjectGroup.IsDeleted), true);
        return (server, client, group);
    }

    private static int Kills(TestLLUDPServer server, SceneObjectGroup group)
        => server.PacketsSent.OfType<KillObjectPacket>().Count(p => p.ObjectData.Any(d => d.ID == group.LocalId));

    private static void Mark(SceneObjectGroup group, string property, bool value)
    {
        PropertyInfo info = typeof(SceneObjectGroup).GetProperty(property)!;
        info.DeclaringType!.GetProperty(property)!.GetSetMethod(true)!.Invoke(group, [value]);
    }
}
