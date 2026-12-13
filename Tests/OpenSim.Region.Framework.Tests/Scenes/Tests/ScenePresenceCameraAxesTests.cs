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
/// The camera axes a viewer sends in an agent update are stored as unit vectors. HandleAgentCamerasUpdate called
/// Normalize() on the CameraAtAxis, CameraLeftAxis and CameraUpAxis auto-properties, which normalised the copy the
/// getter returned and left the stored axes as sent.
/// </summary>
public class ScenePresenceCameraAxesTests : OpenSimTestCase
{
    private const float Tolerance = 1e-6f;

    private static void AssertNear(Vector3 expected, Vector3 actual, string axis)
    {
        Assert.True(
            Vector3.Distance(expected, actual) < Tolerance,
            $"{axis} axis was {actual}, expected {expected}");
    }

    [Fact]
    public void HandleAgentCamerasUpdate_AxesNotUnitLength_StoresUnitAxes()
    {
        TestScene scene = new SceneHelpers().SetupScene();
        ScenePresence sp = SceneHelpers.AddScenePresence(scene, TestHelpers.ParseTail(0x1));
        TestClient client = (TestClient)sp.ControllingClient;
        AgentUpdateArgs args = new()
        {
            CameraCenter = new Vector3(128, 128, 30),
            CameraAtAxis = new Vector3(3, 4, 0),
            CameraLeftAxis = new Vector3(-8, 6, 0),
            CameraUpAxis = new Vector3(0, 0, 0.5f),
            Far = 64,
        };

        client.TriggerAgentCameraUpdate(args);

        AssertNear(new Vector3(0.6f, 0.8f, 0), sp.CameraAtAxis, "at");
        AssertNear(new Vector3(-0.8f, 0.6f, 0), sp.CameraLeftAxis, "left");
        AssertNear(new Vector3(0, 0, 1), sp.CameraUpAxis, "up");
    }
}
