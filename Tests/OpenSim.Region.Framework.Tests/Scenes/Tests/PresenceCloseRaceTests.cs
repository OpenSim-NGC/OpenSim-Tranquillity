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
/// An avatar arriving, or crossing in, while another is set up or closed on another thread. Seen under load (32 bots
/// moving, logging in and out): a crossing failed in a module the child agent update ran, and an arrival stopped
/// part-way, both on a presence another thread had just made or just closed.
/// </summary>
public class PresenceCloseRaceTests : OpenSimTestCase
{
    public PresenceCloseRaceTests()
    {
        Util.FireAndForgetMethod = FireAndForgetMethod.RegressionTest;
    }

    public override void Dispose()
    {
        Util.FireAndForgetMethod = Util.DefaultFireAndForgetMethod;
        base.Dispose();
    }

    // A crossing's child agent update waits for the child presence and takes it the moment the presence is in the
    // scene. The client was told its presence (SceneAgent) only after that, and after the scene announced the
    // presence: the update ran the groups module on a client with no agent, which failed, and the crossing with it.
    [Fact]
    public void AChildPresenceIsAnnouncedOnlyOnceItsClientKnowsIt()
    {
        TestHelpers.InMethod();
        Scene scene = new SceneHelpers().SetupScene();
        UUID agent = TestHelpers.ParseTail(0x51);
        ISceneAgent seen = null;
        bool announced = false;
        scene.EventManager.OnNewPresence += p =>
        {
            if (p.UUID != agent)
                return;
            announced = true;
            seen = scene.GetScenePresence(agent).ControllingClient.SceneAgent;
        };

        ScenePresence sp = SceneHelpers.AddChildScenePresence(scene, agent);

        Assert.True(announced);
        Assert.Same(sp, seen);
    }

    // An avatar that logs out while another arrives: the arrival had taken the list of presences before the close,
    // and sent its appearance to the closed one, whose client the close had cleared. The arrival stopped there, and
    // the avatars after it in the list never got the newcomer's appearance or animations.
    [Fact]
    public void AnAvatarClosedSinceTheListWasTakenIsSentNothing()
    {
        TestHelpers.InMethod();
        Scene scene = new SceneHelpers().SetupScene();
        // the helper gives every agent the same circuit code: the one closed is added last, so its circuit is the one held
        ScenePresence arriving = SceneHelpers.AddScenePresence(scene, TestHelpers.ParseTail(0x52));
        ScenePresence leaving = SceneHelpers.AddScenePresence(scene, TestHelpers.ParseTail(0x53));

        scene.CloseAgent(leaving.UUID, false);
        Assert.True(leaving.IsDeleted);

        Assert.Null(Record.Exception(() => arriving.SendAppearanceToAgentNF(leaving)));
        Assert.Null(Record.Exception(() =>
            arriving.SendAnimPackToAgentNF(leaving, new[] { UUID.Random() }, new[] { 1 }, new[] { UUID.Zero })));
    }

    // The other way round: the avatar whose appearance is sent is the one closed, which clears its appearance.
    [Fact]
    public void AnAvatarClosedWhileItsAppearanceIsSentSendsNothing()
    {
        TestHelpers.InMethod();
        Scene scene = new SceneHelpers().SetupScene();
        // the helper gives every agent the same circuit code: the one closed is added last, so its circuit is the one held
        ScenePresence other = SceneHelpers.AddScenePresence(scene, TestHelpers.ParseTail(0x55));
        ScenePresence closed = SceneHelpers.AddScenePresence(scene, TestHelpers.ParseTail(0x54));

        scene.CloseAgent(closed.UUID, false);
        Assert.Null(closed.Appearance);

        Assert.Null(Record.Exception(() => closed.SendAppearanceToAgentNF(other)));
    }

    // Dispose set the known neighbour regions to null, and they were also the lock every reader took: a child agent
    // update or a neighbour check still running for the closed presence threw ArgumentNullException ("Value cannot
    // be null", from the lock), logged as "Util STP threadfunc ... terminated" under load.
    [Fact]
    public void AClosedPresenceKnowsNoNeighbourRegions()
    {
        TestHelpers.InMethod();
        Scene scene = new SceneHelpers().SetupScene();
        ScenePresence sp = SceneHelpers.AddScenePresence(scene, TestHelpers.ParseTail(0x56));

        scene.CloseAgent(sp.UUID, false);
        Assert.True(sp.IsDeleted);

        Assert.Null(Record.Exception(() => Assert.Empty(sp.KnownRegionHandles)));
        Assert.Null(Record.Exception(() => Assert.Equal(0, sp.KnownRegionCount)));
        Assert.Null(Record.Exception(() => Assert.Empty(sp.KnownRegions)));
        Assert.Null(Record.Exception(() => Assert.False(sp.knowsNeighbourRegion(scene.RegionInfo.RegionHandle))));
        Assert.Null(Record.Exception(() => sp.RemoveNeighbourRegion(scene.RegionInfo.RegionHandle)));
    }

    // A viewer's CompleteAgentMovement is queued on its client and can be worked after the presence was closed (here
    // the close after a failed teleport: "was closed in Alpha before the viewer finished arriving"). It made the
    // closed presence root: every OnMakeRootAgent handler then failed on its cleared client (search, friends, groups),
    // and the arrival itself on the next use of the client.
    [Fact]
    public void AnArrivalWorkedAfterThePresenceClosedMakesNoRootAgent()
    {
        TestHelpers.InMethod();
        Scene scene = new SceneHelpers().SetupScene();
        UUID agent = TestHelpers.ParseTail(0x57);
        ScenePresence sp = SceneHelpers.AddChildScenePresence(scene, agent);
        IClientAPI client = sp.ControllingClient;
        int madeRoot = 0;
        scene.EventManager.OnMakeRootAgent += p => { if (p.UUID == agent) madeRoot++; };

        scene.CloseAgent(agent, false);
        Assert.True(sp.IsDeleted);

        Assert.Null(Record.Exception(() => sp.CompleteMovement(client, true)));
        Assert.Equal(0, madeRoot);
        Assert.True(sp.IsChildAgent);
    }

    // ClosePreClosedAgent and CloseAgent claim the close under the scene's remove lock, then close the client after
    // it. A logout or a dead connection on another thread can close the presence in between, and its Dispose clears
    // sp.ControllingClient: the close threw NullReferenceException. The race cannot be timed from a test, so the
    // client is cleared here before the call; the close then reads it the way the old code did after the lock.
    [Fact]
    public void ClosePreClosedAgent_ClientClearedByAnotherClose_DoesNotThrow()
    {
        TestHelpers.InMethod();
        Scene scene = new SceneHelpers().SetupScene();
        ScenePresence sp = SceneHelpers.AddScenePresence(scene, TestHelpers.ParseTail(0x58));
        Assert.True(scene.IncomingPreCloseClient(sp));

        sp.ControllingClient = null;

        Assert.Null(Record.Exception(() => scene.ClosePreClosedAgent(sp)));
    }

    [Fact]
    public void CloseAgent_ClientClearedByAnotherClose_DoesNotThrow()
    {
        TestHelpers.InMethod();
        Scene scene = new SceneHelpers().SetupScene();
        ScenePresence sp = SceneHelpers.AddScenePresence(scene, TestHelpers.ParseTail(0x59));

        sp.ControllingClient = null;

        Assert.Null(Record.Exception(() => scene.CloseAgent(sp.UUID, false)));
    }
}
