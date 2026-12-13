/*
 * Copyright (c) 2025, Tranquillity - OpenSimulator NGC
 * Utopia Skye LLC
 *
 * This Source Code Form is subject to the terms of the
 * Mozilla Public License, v. 2.0. If a copy of the MPL was not distributed
 * with this file, You can obtain one at http://mozilla.org/MPL/2.0/.
 */

using OpenMetaverse;
using Xunit;

namespace OpenSim.Framework.Tests;

/// <summary>
/// <see cref="EstateSettings.AddBan"/> skipped a ban when <see cref="EstateSettings.IsBanned(UUID, int)"/> already
/// answered true. With DenyAnonymous set, IsBanned is true for anyone who is not the owner, a manager or an allowed
/// user, so the ban was dropped. The estate stores load the ban list before the managers and allowed users, so on a
/// load every stored ban except one on the owner was dropped, and the next save deleted them.
/// </summary>
public class EstateSettingsBanTests
{
    private static EstateBan Ban(UUID id) => new()
    {
        BannedUserID = id,
        BanningUserID = UUID.Random(),
        BannedHostAddress = "0.0.0.0",
        BannedHostIPMask = "0.0.0.0",
    };

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public void AddBan_DenyAnonymousOrMinors_KeepsTheBan(bool denyAnonymous, bool denyMinors)
    {
        EstateSettings es = new() { EstateOwner = UUID.Random(), DenyAnonymous = denyAnonymous, DenyMinors = denyMinors };
        UUID stranger = UUID.Random();

        es.AddBan(Ban(stranger));

        Assert.True(es.EstateBansCount() == 1, "the ban was dropped");
        Assert.Equal(stranger, es.EstateBans[0].BannedUserID);
    }

    [Fact]
    public void AddBan_SameUserTwice_KeepsOneBan()
    {
        EstateSettings es = new() { DenyAnonymous = true };
        UUID stranger = UUID.Random();

        es.AddBan(Ban(stranger));
        es.AddBan(Ban(stranger));

        Assert.Equal(1, es.EstateBansCount());
    }
}
