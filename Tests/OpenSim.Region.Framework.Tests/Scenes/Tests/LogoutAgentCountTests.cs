/* Copyright (c) 2026 Legion Builds
 *
 * This Source Code Form is subject to the terms of the Mozilla Public
 * License, v. 2.0. If a copy of the MPL was not distributed with this
 * file, You can obtain one at https://mozilla.org/MPL/2.0/.
 */

using System.Reflection;
using Nini.Config;
using OpenMetaverse;
using OpenSim.Framework;
using OpenSim.Region.Framework.Interfaces;
using OpenSim.Region.Framework.Scenes;
using OpenSim.Services.Interfaces;
using OpenSim.Tests.Common;
using Xunit;

namespace OpenSim.Region.Framework.Scenes.Tests;

public class LogoutAgentCountTests : OpenSimTestCase
{
    public override void SetUp()
    {
        base.SetUp();
        Util.FireAndForgetMethod = FireAndForgetMethod.None;
    }

    public override void Dispose()
    {
        Util.FireAndForgetMethod = Util.DefaultFireAndForgetMethod;
        base.Dispose();
    }

    // The helper gives every agent the same circuit code, so a second agent would replace the first one's circuit.
    private static AgentCircuitData Circuit(int tail)
    {
        AgentCircuitData acd = SceneHelpers.GenerateAgentData(TestHelpers.ParseTail(tail));
        acd.circuitcode = (uint)(1000 + tail);
        return acd;
    }

    [Fact]
    public void RootLogout_IsCountedOnce()
    {
        TestScene scene = new SceneHelpers().SetupScene();
        SceneHelpers.AddScenePresence(scene, Circuit(0x1));
        SceneHelpers.AddScenePresence(scene, Circuit(0x2));
        int seenWhileClosing = -1;
        scene.EventManager.OnClientClosed += (id, s) => seenWhileClosing = s.GetRootAgentCount();

        scene.CloseAgent(TestHelpers.ParseTail(0x1), false);

        Assert.Equal(1, seenWhileClosing);
        Assert.Equal(1, scene.GetRootAgentCount());
    }

    [Fact]
    public void ChildDeparture_IsCountedOnce()
    {
        TestScene scene = new SceneHelpers().SetupScene();
        SceneHelpers.AddChildScenePresence(scene, Circuit(0x1));
        SceneHelpers.AddChildScenePresence(scene, Circuit(0x2));

        scene.CloseAgent(TestHelpers.ParseTail(0x1), false);

        Assert.Equal(1, scene.SceneGraph.GetChildAgentCount());
    }
}
