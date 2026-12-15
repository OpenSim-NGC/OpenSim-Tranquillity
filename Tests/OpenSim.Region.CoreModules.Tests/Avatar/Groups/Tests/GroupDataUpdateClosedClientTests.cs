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

using Nini.Config;
using OpenMetaverse;
using Xunit;

using OpenSim.Framework;
using OpenSim.Region.Framework.Interfaces;
using OpenSim.Region.Framework.Scenes;
using OpenSim.Tests.Common;

using V2Groups = OpenSim.Groups;

namespace OpenSim.Region.CoreModules.Avatar.Groups.Tests;

/// <summary>
/// The group data update a crossing's child agent update asks for, on a client with no agent: one that is closing
/// (the close clears it) or one whose presence is still being set up. There is no one to tell; it failed, and the
/// crossing with it.
/// </summary>
public class GroupDataUpdateClosedClientTests : OpenSimTestCase
{
    [Fact]
    public void AClientWithNoAgentIsToldNothing()
    {
        TestScene scene = new SceneHelpers().SetupScene();
        int asked = 0;
        scene.RegisterModuleInterface<IUserManagement>(GroupInviteEjectResultTests.Stand<IUserManagement>.Create((_, _) => null));
        scene.RegisterModuleInterface<V2Groups.IGroupsServicesConnector>(
            GroupInviteEjectResultTests.Stand<V2Groups.IGroupsServicesConnector>.Create((name, _) =>
            {
                Interlocked.Increment(ref asked);
                return name == "GetAgentGroupMemberships" ? new List<GroupMembershipData>() : null;
            }));

        IConfigSource source = new IniConfigSource();
        IConfig config = source.AddConfig("Groups");
        config.Set("Enabled", true);
        config.Set("Module", "Groups Module V2");
        var gm = new V2Groups.GroupsModule();
        SceneHelpers.SetupSceneModules(scene, source, gm);

        ScenePresence sp = SceneHelpers.AddScenePresence(scene, TestHelpers.ParseTail(0x61));
        IClientAPI client = sp.ControllingClient;
        int before = Volatile.Read(ref asked);
        client.SceneAgent = null;   // as LLClientView.Close leaves it

        Assert.Null(Record.Exception(() => gm.SendAgentGroupDataUpdate(client)));
        Assert.Equal(before, Volatile.Read(ref asked));
        gm.Close();
    }

    // A viewer's CompleteAgentMovement can be worked after its presence was closed (a close after a failed teleport);
    // the arrival then ran the OnMakeRootAgent handlers on a presence whose client the close had cleared, and each
    // failed: groups, group messaging, search. Each handler skips such a presence.
    [Fact]
    public void TheArrivalHandlersSkipAClosedPresence()
    {
        TestScene scene = new SceneHelpers().SetupScene();
        scene.RegisterModuleInterface<IUserManagement>(GroupInviteEjectResultTests.Stand<IUserManagement>.Create((_, _) => null));
        scene.RegisterModuleInterface<V2Groups.IGroupsServicesConnector>(
            GroupInviteEjectResultTests.Stand<V2Groups.IGroupsServicesConnector>.Create((name, _) =>
                name == "GetAgentGroupMemberships" ? new List<GroupMembershipData>() : null));

        IConfigSource source = new IniConfigSource();
        IConfig config = source.AddConfig("Groups");
        config.Set("Enabled", true);
        config.Set("Module", "Groups Module V2");
        config.Set("MessagingModule", "Groups Messaging Module V2");
        source.AddConfig("Modules");
        var gm = new V2Groups.GroupsModule();
        var messaging = new V2Groups.GroupsMessagingModule();
        var search = new OpenSim.Region.CoreModules.Framework.Search.BasicSearchModule();
        SceneHelpers.SetupSceneModules(scene, source, gm, messaging, search);

        ScenePresence sp = SceneHelpers.AddScenePresence(scene, TestHelpers.ParseTail(0x62));
        scene.CloseAgent(sp.UUID, false);
        Assert.True(sp.IsDeleted);
        Assert.Null(sp.ControllingClient);

        var failed = new List<string>();
        foreach (Action<ScenePresence> handler in scene.EventManager.OnMakeRootAgent.GetInvocationList())
        {
            if (Record.Exception(() => handler(sp)) is Exception e)
                failed.Add($"{handler.Method.DeclaringType?.Name}.{handler.Method.Name}: {e.GetType().Name}");
        }

        Assert.Empty(failed);
        gm.Close();
    }
}
