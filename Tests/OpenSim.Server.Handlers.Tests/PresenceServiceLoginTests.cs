/*
 * Copyright (c) 2026, Tranquillity - OpenSimulator NGC
 * Utopia Skye LLC
 *
 * This Source Code Form is subject to the terms of the
 * Mozilla Public License, v. 2.0. If a copy of the MPL was not distributed
 * with this file, You can obtain one at http://mozilla.org/MPL/2.0/.
 */

using OpenMetaverse;
using OpenSim.Data;
using OpenSim.Services.Interfaces;
using OpenSim.Tests.Common;
using Xunit;

namespace OpenSim.Server.Handlers.Tests;

public class PresenceServiceLoginTests
{
    private static OpenSim.Services.PresenceService.PresenceService ServiceWithStoreResult(bool stored)
    {
        IPresenceData database = StubProxy.Create<IPresenceData>((m, a) =>
            m.Name == nameof(IPresenceData.Store) ? (true, stored) : (false, null));
        return UninitializedService.Create<OpenSim.Services.PresenceService.PresenceService>(("m_Database", database));
    }

    [Fact]
    public void LoginAgent_StoreRefused_ReturnsFalseAndCachesNothing()
    {
        OpenSim.Services.PresenceService.PresenceService service = ServiceWithStoreResult(false);
        UUID sessionID = UUID.Random();
        string userID = UUID.Random().ToString();

        bool loggedIn = service.LoginAgent(userID, sessionID, UUID.Random());

        Assert.False(loggedIn, "LoginAgent reported success for a session the provider did not store");
        PresenceInfo cached = service.GetAgent(sessionID);
        Assert.True(cached is null, "the refused session was cached and reported as present");
        Assert.Empty(service.GetAgents([userID]));
    }

    [Fact]
    public void LoginAgent_StoreAccepted_ReturnsTrueAndSessionIsPresent()
    {
        OpenSim.Services.PresenceService.PresenceService service = ServiceWithStoreResult(true);
        UUID sessionID = UUID.Random();
        string userID = UUID.Random().ToString();

        bool loggedIn = service.LoginAgent(userID, sessionID, UUID.Random());

        Assert.True(loggedIn);
        PresenceInfo cached = service.GetAgent(sessionID);
        Assert.NotNull(cached);
        Assert.Equal(userID, cached.UserID);
    }
}
