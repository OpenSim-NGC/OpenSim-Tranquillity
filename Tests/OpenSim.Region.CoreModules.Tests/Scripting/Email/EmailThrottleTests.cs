/*
 * Copyright (c) 2026 OpenSim contributors
 *
 * This Source Code Form is subject to the terms of the
 * Mozilla Public License, v. 2.0. If a copy of the MPL was not distributed
 * with this file, You can obtain one at http://mozilla.org/MPL/2.0/.
 */

using OpenSim.Region.CoreModules.Scripting.EmailModules;
using Xunit;

namespace OpenSim.Region.CoreModules.Tests.Scripting.Email;

/// <summary>The refill of an llEmail limit, and the region's SMTP_MailsPerDay over time.</summary>
public sealed class EmailThrottleTests
{
    /// <summary>A region whose SMTP_MailsPerDay was used up a day ago may send again.</summary>
    [Fact]
    public void SMTPAllows_DayAfterTheLimitWasUsedUp_AllowsAgain()
    {
        using EmailRateLimitTests rig = new();
        var (module, _) = rig.Start(s => s.Set("SMTP_MailsPerDay", "4"));
        double start = OpenSim.Framework.Util.GetTimeStamp();
        for (int i = 0; i < 4; i++)
            Assert.True(module.SMTPAllows($"a{i}@example.invalid", start));
        Assert.False(module.SMTPAllows("b@example.invalid", start));

        Assert.True(module.SMTPAllows("c@example.invalid", start + 86400));
    }

    [Fact]
    public void TryTake_UsedUpLimit_RefillsAtItsRate()
    {
        EmailModule.throttleControlInfo limit = new();
        double now = 1_000_000;
        for (int i = 0; i < 10; i++)
            Assert.True(EmailModule.TryTake(limit, now, 10.0 / 3600.0, 10));
        Assert.False(EmailModule.TryTake(limit, now, 10.0 / 3600.0, 10));

        // One mail comes back every 360 s; a part of one is not enough.
        Assert.False(EmailModule.TryTake(limit, now + 300, 10.0 / 3600.0, 10));
        Assert.True(EmailModule.TryTake(limit, now + 361, 10.0 / 3600.0, 10));
        Assert.False(EmailModule.TryTake(limit, now + 361, 10.0 / 3600.0, 10));
        // An hour unused gives the whole limit back, no more.
        for (int i = 0; i < 10; i++)
            Assert.True(EmailModule.TryTake(limit, now + 361 + 3600, 10.0 / 3600.0, 10));
        Assert.False(EmailModule.TryTake(limit, now + 361 + 3600, 10.0 / 3600.0, 10));
    }
}
