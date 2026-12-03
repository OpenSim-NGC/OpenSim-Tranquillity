/*
 * Copyright (c) 2025, Tranquillity - OpenSimulator NGC
 * Utopia Skye LLC
 *
 * This Source Code Form is subject to the terms of the
 * Mozilla Public License, v. 2.0. If a copy of the MPL was not distributed
 * with this file, You can obtain one at http://mozilla.org/MPL/2.0/.
 */

using OpenMetaverse;

namespace OpenSim.Framework.Tests;

/// <summary>
/// A teleport puts the look-at it was asked for into the agent data as the camera's at, left and up axes, which the
/// destination turns into the camera rotation. A look-at with no horizontal part (zero, or straight up or down) has no
/// heading, so the axes are the default frame: at X, left Y, up Z.
/// </summary>
public class AgentDataSetLookAtTests
{
    private static AgentData WithTiltedCamera()
    {
        // as ScenePresence.CopyTo leaves it: the camera's own axes, here looking down at 45 degrees along Y
        const float h = 0.70710677f;
        Vector3 at = new(0, h, -h);
        Vector3 up = new(0, h, h);
        return new AgentData { AtAxis = at, LeftAxis = -Vector3.UnitX, UpAxis = up };
    }

    [Theory]
    [InlineData(0f, 0f, 0f)]
    [InlineData(0f, 0f, 1f)]
    [InlineData(0f, 0f, -1f)]
    public void SetLookAt_NoHorizontalPart_SetsDefaultFrame(float x, float y, float z)
    {
        AgentData agent = WithTiltedCamera();

        agent.SetLookAt(new Vector3(x, y, z));

        Assert.Equal(Vector3.UnitX, agent.AtAxis);
        Assert.Equal(Vector3.UnitY, agent.LeftAxis);
        Assert.Equal(Vector3.UnitZ, agent.UpAxis);
    }

    [Fact]
    public void SetLookAt_HorizontalLook_SetsLevelFrameFacingIt()
    {
        AgentData agent = WithTiltedCamera();

        agent.SetLookAt(new Vector3(0, 2, 5));

        Assert.Equal(Vector3.UnitY, agent.AtAxis);
        Assert.Equal(-Vector3.UnitX, agent.LeftAxis);
        Assert.Equal(Vector3.UnitZ, agent.UpAxis);
    }
}
