/*
 * Copyright (c) 2026, Tranquillity - OpenSimulator NGC
 * Utopia Skye LLC
 *
 * This Source Code Form is subject to the terms of the
 * Mozilla Public License, v. 2.0. If a copy of the MPL was not distributed
 * with this file, You can obtain one at http://mozilla.org/MPL/2.0/.
 */

using OpenSim.Framework;
using OpenSim.Tests.Common;

namespace OpenSim.Region.Framework.Scenes.Tests;

/// <summary>
/// When a root avatar leaves a region, Scene.RemoveClient sends a KillObject for it to the viewers that stay. The
/// leaving client is still in the scene's client list at that point, so it was sent the kill for its own avatar too,
/// after its logout.
/// </summary>
public class LeavingRootKillTests : OpenSimTestCase
{
    // Each avatar needs its own circuit code: the scene keeps circuits by code.
    private static ScenePresence AddRoot(TestScene scene, UUID agentId, uint circuitCode)
    {
        AgentCircuitData acd = SceneHelpers.GenerateAgentData(agentId);
        acd.circuitcode = circuitCode;
        return SceneHelpers.AddScenePresence(scene, acd);
    }

    [Fact]
    public void RemoveClient_RootLeaves_KillGoesOnlyToRemainingClients()
    {
        TestScene scene = new SceneHelpers().SetupScene();
        ScenePresence leaving = AddRoot(scene, TestHelpers.ParseTail(0x1), 1001);
        ScenePresence staying = AddRoot(scene, TestHelpers.ParseTail(0x2), 1002);
        TestClient leavingClient = (TestClient)leaving.ControllingClient;
        TestClient stayingClient = (TestClient)staying.ControllingClient;
        uint leavingId = leaving.LocalId;
        Assert.False(leaving.IsChildAgent);

        scene.CloseAgent(leaving.UUID, false);

        Assert.Null(scene.GetScenePresence(leaving.UUID));
        Assert.Contains(leavingId, stayingClient.ReceivedKills);
        Assert.DoesNotContain(leavingId, leavingClient.ReceivedKills);
    }
}
