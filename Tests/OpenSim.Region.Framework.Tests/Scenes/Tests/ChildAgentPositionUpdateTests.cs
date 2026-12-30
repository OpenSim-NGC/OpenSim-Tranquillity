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

using OpenMetaverse;
using OpenSim.Framework;
using OpenSim.Tests.Common;
using Xunit;

namespace OpenSim.Region.Framework.Scenes.Tests;

/// <summary>
/// A child agent's position update (PUT /agent, AgentPosition) is open to any caller: the region a Hypergrid visitor
/// comes from sends its agent update through the same PUT, so it is not limited to the trusted hosts. Its session was not checked, and anyone who knew an
/// avatar's and a region's ids (both public) could set the agent's position, draw distance, throttles and seed
/// capabilities in that region.
/// </summary>
public class ChildAgentPositionUpdateTests : OpenSimTestCase
{
    private static AgentPosition Update(ScenePresence sp, UUID session, float far) => new()
    {
        AgentID = sp.UUID,
        SessionID = session,
        RegionHandle = sp.Scene.RegionInfo.RegionHandle,
        Position = new Vector3(10, 20, 30),
        Center = new Vector3(10, 20, 32),
        Far = far,
        Size = new Vector3(0.45f, 0.6f, 1.9f),
    };

    [Fact]
    public void AnUpdateWithAnotherSessionIsIgnored()
    {
        TestHelpers.InMethod();
        Scene scene = new SceneHelpers().SetupScene();
        ScenePresence sp = SceneHelpers.AddChildScenePresence(scene, TestHelpers.ParseTail(0x1));
        float far = sp.DrawDistance;
        Vector3 at = sp.AbsolutePosition;

        Assert.False(scene.IncomingUpdateChildAgent(Update(sp, UUID.Random(), 200)));
        Assert.False(scene.IncomingUpdateChildAgent(Update(sp, UUID.Zero, 200)));

        Assert.Equal(far, sp.DrawDistance);
        Assert.Equal(at, sp.AbsolutePosition);
    }

    [Fact]
    public void AnUpdateWithTheAgentsSessionIsApplied()
    {
        TestHelpers.InMethod();
        Scene scene = new SceneHelpers().SetupScene();
        ScenePresence sp = SceneHelpers.AddChildScenePresence(scene, TestHelpers.ParseTail(0x2));
        float far = sp.DrawDistance == 64 ? 128 : 64;

        Assert.True(scene.IncomingUpdateChildAgent(Update(sp, sp.ControllingClient.SessionId, far)));

        Assert.Equal(far, sp.DrawDistance);
        Assert.Equal(new Vector3(10, 20, 30), sp.AbsolutePosition);
    }

    /// <summary>
    /// The region an avatar teleports from sends its child agents position updates asynchronously while the avatar is
    /// still root there. One sent just before the teleport could reach the destination after the teleport's agent
    /// data, while the arriving presence was still a child: it put the avatar back at its position in the region it
    /// left, in this region's coordinates (outside it), and CompleteMovement made it root there, clamped to the edge.
    /// </summary>
    private static (AgentData data, AgentPosition late) Arrival(ScenePresence sp)
    {
        RegionInfo here = sp.Scene.RegionInfo;
        ulong west = Util.RegionGridLocToHandle(here.RegionLocX - 1, here.RegionLocY);
        AgentData data = new()
        {
            AgentID = sp.UUID,
            SessionID = sp.ControllingClient.SessionId,
            RegionID = UUID.Random(),
            Position = new Vector3(128, 128, 30),
            Center = new Vector3(128, 128, 32),
            AtAxis = Vector3.UnitX,
            LeftAxis = Vector3.UnitY,
            UpAxis = Vector3.UnitZ,
            Far = 128,
        };
        AgentPosition late = new()
        {
            AgentID = sp.UUID,
            SessionID = sp.ControllingClient.SessionId,
            RegionHandle = west,
            Position = new Vector3(128, 128, 26),
            Center = new Vector3(128, 128, 28),
            Far = 128,
            Size = new Vector3(0.45f, 0.6f, 1.9f),
        };
        return (data, late);
    }

    [Fact]
    public void IncomingUpdateChildAgent_PositionUpdateAfterArrivalData_KeepsArrivalPosition()
    {
        TestHelpers.InMethod();
        Scene scene = new SceneHelpers().SetupScene();
        ScenePresence sp = SceneHelpers.AddChildScenePresence(scene, TestHelpers.ParseTail(0x3));
        (AgentData data, AgentPosition late) = Arrival(sp);

        Assert.True(scene.IncomingUpdateChildAgent(data));
        scene.IncomingUpdateChildAgent(late);

        Assert.Equal(new Vector3(128, 128, 30), sp.AbsolutePosition);
    }

    [Fact]
    public void CompleteMovement_PositionUpdateAfterArrivalData_RootIsAtArrivalPosition()
    {
        TestHelpers.InMethod();
        Scene scene = new SceneHelpers().SetupScene();
        ScenePresence sp = SceneHelpers.AddChildScenePresence(scene, TestHelpers.ParseTail(0x4));
        (AgentData data, AgentPosition late) = Arrival(sp);

        Assert.True(scene.IncomingUpdateChildAgent(data));
        scene.IncomingUpdateChildAgent(late);
        sp.CompleteMovement(sp.ControllingClient, false);

        Assert.False(sp.IsChildAgent);
        Assert.Equal(128f, sp.AbsolutePosition.X, 0.5f);
        Assert.Equal(128f, sp.AbsolutePosition.Y, 0.5f);
    }

    [Fact]
    public async Task CompleteMovement_AcceptsSlowAvatarDataWithinTheArrivalWindow()
    {
        Scene scene = new SceneHelpers().SetupScene();
        ScenePresence sp = SceneHelpers.AddChildScenePresence(scene, UUID.Random());
        sp.TeleportFlags = OpenSim.Framework.Constants.TeleportFlags.ViaLocation;
        (AgentData data, _) = Arrival(sp);
        Task movement = Task.Run(() => sp.CompleteMovement(sp.ControllingClient, false));
        Assert.True(SpinWait.SpinUntil(() => sp.IsInTransit, TimeSpan.FromSeconds(5)));

        // The production failures took longer than the old ten-second wait to deliver fully usable data.
        await Task.Delay(TimeSpan.FromSeconds(11), TestContext.Current.CancellationToken);
        Assert.True(sp.IsChildAgent);
        Assert.True(scene.IncomingUpdateChildAgent(data));
        await movement.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);

        Assert.False(sp.IsChildAgent);
        Assert.Equal(data.Position, sp.AbsolutePosition);
    }

    [Fact]
    public async Task CompleteMovement_MissingAvatarDataTimesOutAndLeavesThePresenceAChild()
    {
        Scene scene = new SceneHelpers().SetupScene();
        scene.RootAgentWait = TimeSpan.Zero;
        ScenePresence sp = SceneHelpers.AddChildScenePresence(scene, UUID.Random());
        sp.TeleportFlags = OpenSim.Framework.Constants.TeleportFlags.ViaLocation;

        Task movement = Task.Run(() => sp.CompleteMovement(sp.ControllingClient, false));
        await movement.WaitAsync(TimeSpan.FromSeconds(15), TestContext.Current.CancellationToken);

        Assert.True(sp.IsChildAgent);
        Assert.False(sp.IsInTransit);
    }

    [Fact]
    public void IncomingUpdateChildAgent_PositionUpdateFromNeighbourWithoutArrival_IsApplied()
    {
        TestHelpers.InMethod();
        Scene scene = new SceneHelpers().SetupScene();
        ScenePresence sp = SceneHelpers.AddChildScenePresence(scene, TestHelpers.ParseTail(0x5));
        (_, AgentPosition update) = Arrival(sp);

        Assert.True(scene.IncomingUpdateChildAgent(update));

        // a child agent of an avatar in the region to the west, in this region's coordinates
        Assert.Equal(new Vector3(128 - 256, 128, 26), sp.AbsolutePosition);
    }
}
