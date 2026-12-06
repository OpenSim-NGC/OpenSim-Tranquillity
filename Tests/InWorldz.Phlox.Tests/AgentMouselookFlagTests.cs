/* Copyright (c) 2026 Legion Builds
 *
 * This Source Code Form is subject to the terms of the Mozilla Public
 * License, v. 2.0. If a copy of the MPL was not distributed with this
 * file, You can obtain one at https://mozilla.org/MPL/2.0/.
 */

using System;
using OpenMetaverse;
using OpenSim.Region.Framework.Scenes;
using Xunit;

namespace InWorldz.Phlox.Tests;

/// <summary>
/// Mouselook and away come from the viewer's AGENT_CONTROL_MOUSELOOK and AGENT_CONTROL_AWAY control flags
/// (Halcyon LSLSystemAPI.cs llGetAgentInfo and YEngine LSL_Api test the AgentManager.ControlFlags values), and no
/// other flag stands for them: llGetAgentInfo's AGENT_MOUSELOOK and AGENT_AWAY, and the rotation of an
/// attachment's root, which is the camera's in mouselook.
/// </summary>
public class AgentMouselookFlagTests
{
    private const int AGENT_MOUSELOOK = 0x8, AGENT_AWAY = 0x40;

    private static int Info(ApiCallRig r, ScenePresence sp) => r.Api.llGetAgentInfo(sp.UUID.ToString());

    [Fact]
    public void llGetAgentInfo_DriverInMouselook_SetsAgentMouselook()
    {
        using var r = new ApiCallRig();
        ScenePresence sp = r.AddAvatar();

        sp.AgentControlFlags = (uint)AgentManager.ControlFlags.AGENT_CONTROL_MOUSELOOK;

        Assert.Equal(AGENT_MOUSELOOK, Info(r, sp) & AGENT_MOUSELOOK);
    }

    [Fact]
    public void llGetAgentInfo_SitOnGroundFlag_IsNotMouselook()
    {
        using var r = new ApiCallRig();
        ScenePresence sp = r.AddAvatar();

        sp.AgentControlFlags = (uint)AgentManager.ControlFlags.AGENT_CONTROL_SIT_ON_GROUND;

        Assert.Equal(0, Info(r, sp) & AGENT_MOUSELOOK);
    }

    [Fact]
    public void llGetAgentInfo_AwayFlag_SetsAgentAway()
    {
        using var r = new ApiCallRig();
        ScenePresence sp = r.AddAvatar();

        sp.AgentControlFlags = (uint)AgentManager.ControlFlags.AGENT_CONTROL_AWAY;

        Assert.Equal(AGENT_AWAY, Info(r, sp) & AGENT_AWAY);
    }

    [Fact]
    public void llGetRot_OnAnAttachmentRoot_FollowsTheCameraInMouselookOnly()
    {
        using var r = new ApiCallRig();
        ScenePresence sp = r.AddAvatar();
        SceneObjectGroup worn = r.H.Prim.ParentGroup;
        worn.AttachedAvatar = sp.UUID;
        worn.IsAttachment = true;
        worn.AttachmentPoint = (uint)AttachmentPoint.Chest;
        sp.AddAttachment(worn);
        Quaternion body = Quaternion.CreateFromEulers(0, 0, (float)Math.PI / 2);
        Quaternion camera = Quaternion.CreateFromEulers(0, 0, -(float)Math.PI / 2);
        sp.Rotation = body;
        ApiCallRig.SetPrivate(sp, "CameraRotation", camera);

        sp.AgentControlFlags = (uint)AgentManager.ControlFlags.AGENT_CONTROL_MOUSELOOK;
        Quaternion inMouselook = r.Api.llGetRot();
        sp.AgentControlFlags = (uint)AgentManager.ControlFlags.AGENT_CONTROL_SIT_ON_GROUND;
        Quaternion onTheGround = r.Api.llGetRot();

        Assert.Multiple(
            () => AssertSameRotation("in mouselook", camera, inMouselook),
            () => AssertSameRotation("sitting on the ground", body, onTheGround));
    }

    private static void AssertSameRotation(string when, Quaternion expected, Quaternion actual)
        => Assert.True(Math.Abs(Quaternion.Dot(expected, actual)) > 0.9999f,
            $"{when}: expected {expected}, got {actual}");
}
