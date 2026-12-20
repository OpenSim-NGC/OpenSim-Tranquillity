/* Copyright (c) 2026 Utopia Skye, LLC
 *
 * This Source Code Form is subject to the terms of the Mozilla Public
 * License, v. 2.0. If a copy of the MPL was not distributed with this
 * file, You can obtain one at https://mozilla.org/MPL/2.0/.
 */

using Nini.Config;
using OpenMetaverse;
using OpenSim.Data;
using OpenSim.Data.Null;
using OpenSim.Services.AuthenticationService;

namespace OpenSim.Framework.Tests;

public class WebkeyAuthenticationTests
{
    [Fact]
    public void Authenticate_ConsumesMatchingKeyBeforeIssuingToken()
    {
        UUID principal = UUID.Random();
        UUID key = UUID.Random();
        NullAuthenticationData data = new(string.Empty, "auth");
        data.Store(new AuthenticationData
        {
            PrincipalID = principal,
            Data = new Dictionary<string, object>
            {
                ["accountType"] = "UserAccount",
                ["webLoginKey"] = key.ToString(),
                ["passwordHash"] = string.Empty,
                ["passwordSalt"] = string.Empty
            }
        });
        IniConfigSource config = new();
        config.AddConfig("AuthenticationService")
            .Set("StorageProvider", "OpenSim.Data.Null.dll:NullAuthenticationData");
        WebkeyAuthenticationService service = new(config);

        Assert.NotEmpty(service.Authenticate(principal, key.ToString(), 30));
        Assert.Empty(service.Authenticate(principal, key.ToString(), 30));
        Assert.Equal(UUID.Zero.ToString(), data.Get(principal).Data["webLoginKey"]);
    }
}
