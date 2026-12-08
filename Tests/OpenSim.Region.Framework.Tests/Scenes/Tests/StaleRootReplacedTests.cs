/*
 * Copyright (c) 2025, Tranquillity - OpenSimulator NGC
 * Utopia Skye LLC
 *
 * This Source Code Form is subject to the terms of the
 * Mozilla Public License, v. 2.0. If a copy of the MPL was not distributed
 * with this file, You can obtain one at http://mozilla.org/MPL/2.0/.
 */

using Nini.Config;
using OpenMetaverse;
using OpenSim.Framework;
using OpenSim.Region.CoreModules.Framework.EntityTransfer;
using OpenSim.Region.CoreModules.Framework.UserManagement;
using OpenSim.Region.CoreModules.ServiceConnectorsOut.GridUser;
using OpenSim.Region.CoreModules.ServiceConnectorsOut.Presence;
using OpenSim.Services.Interfaces;
using OpenSim.Tests.Common;
using Xunit;

namespace OpenSim.Region.Framework.Scenes.Tests;

/// <summary>
/// A new root connection (a login or a teleport) for an agent that still has a stale root presence here closes that
/// presence. The user is the one arriving: that close must not log them out of the grid user service.
/// </summary>
public class StaleRootReplacedTests : OpenSimTestCase
{
    /// <summary>A grid user service that keeps the online flag and records the log-outs it is asked for.</summary>
    private sealed class RecordingGridUsers : IGridUserService
    {
        private readonly Dictionary<string, GridUserInfo> m_users = new();

        public readonly List<string> LoggedOutCalls = new();

        public void Online(UUID user)
        {
            lock (m_users)
                m_users[user.ToString()] = new GridUserInfo { UserID = user.ToString(), Online = true };
        }

        public bool IsOnline(UUID user)
        {
            lock (m_users)
                return m_users.TryGetValue(user.ToString(), out GridUserInfo g) && g.Online;
        }

        public GridUserInfo LoggedIn(string userID) => throw new NotSupportedException();

        public bool LoggedOut(string userID, UUID sessionID, UUID regionID, Vector3 lastPosition, Vector3 lastLookAt)
        {
            lock (m_users)
            {
                LoggedOutCalls.Add(userID);
                if (!m_users.TryGetValue(userID, out GridUserInfo g))
                    return false;
                g.Online = false;
                return true;
            }
        }

        public bool LoggedOutRegion(UUID regionID) => true;
        public bool SetHome(string userID, UUID homeID, Vector3 homePosition, Vector3 homeLookAt) => true;
        public bool SetLastPosition(string userID, UUID sessionID, UUID regionID, Vector3 lastPosition, Vector3 lastLookAt) => true;

        public GridUserInfo GetGridUserInfo(string userID)
        {
            lock (m_users)
                return m_users.TryGetValue(userID, out GridUserInfo g) ? g : null;
        }

        public GridUserInfo[] GetGridUserInfo(string[] userID) => userID.Select(GetGridUserInfo).ToArray();
    }

    [Theory]
    [InlineData((uint)Constants.TeleportFlags.ViaLogin)]
    [InlineData((uint)Constants.TeleportFlags.ViaLocation)]
    public void NewUserConnection_StaleRootOfSameUser_KeepsUserOnline(uint teleportFlags)
    {
        TestHelpers.InMethod();
        Scene scene = new SceneHelpers().SetupScene();
        EntityTransferModule etm = new();
        IConfigSource config = new IniConfigSource();
        config.AddConfig("Modules").Set("EntityTransferModule", etm.Name);
        SceneHelpers.SetupSceneModules(scene, config, etm, new UserManagementModule());
        RecordingGridUsers gridUsers = new();
        scene.RegisterModuleInterface<IGridUserService>(gridUsers);
        new ActivityDetector(gridUsers).AddRegion(scene);
        IPresenceService presence = ((LocalPresenceServicesConnector)scene.PresenceService).m_PresenceService;

        UUID user = TestHelpers.ParseTail(0x1);
        ScenePresence stale = SceneHelpers.AddScenePresence(scene, SceneHelpers.GenerateAgentData(user));
        Assert.False(stale.IsChildAgent);

        // the same user arrives with a new session: the grid has them online in it
        AgentCircuitData arriving = SceneHelpers.GenerateAgentData(user);
        presence.LoginAgent(user.ToString(), arriving.SessionID, arriving.SecureSessionID);
        gridUsers.Online(user);

        bool accepted = scene.NewUserConnection(arriving, teleportFlags, null, out string reason);

        Assert.True(accepted, reason);
        Assert.True(stale.IsDeleted, "the stale root was not closed");
        Assert.True(gridUsers.IsOnline(user), "the user was marked offline");
        Assert.Empty(gridUsers.LoggedOutCalls);
        Assert.NotNull(presence.GetAgent(arriving.SessionID));
        Assert.Equal(arriving.SessionID, scene.AuthenticateHandler.GetAgentCircuitData(user).SessionID);
    }
}
