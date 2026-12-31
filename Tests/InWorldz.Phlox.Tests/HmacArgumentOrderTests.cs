/* Copyright (c) 2026 Covey Stores
 *
 * This Source Code Form is subject to the terms of the Mozilla Public
 * License, v. 2.0. If a copy of the MPL was not distributed with this
 * file, You can obtain one at https://mozilla.org/MPL/2.0/.
 */

using Nini.Config;
using OpenMetaverse;
using Phlox.ScriptEngine;
using Xunit;

namespace InWorldz.Phlox.Tests;

/// <summary>
/// llHMAC argument order. Second Life: llHMAC(string private_key, string message, string algorithm) returns the
/// Base64 HMAC of message under private_key (wiki llHMAC). Phlox has always used the script's first argument as the
/// message and the second as the key, and OpenSim content relies on that, so the default stays; [LL-Functions]
/// SecondLifeHmac = true gives the Second Life order, for a region whose scripts are written for Second Life.
/// </summary>
// Expected values are the RFC 2104 HMACs of the classic "quick brown fox" message and the key "key".
public class HmacArgumentOrderTests
{
    private const string Message = "The quick brown fox jumps over the lazy dog";

    private static LSLSystemAPI Api(SchedulerHarness h) => new LSLSystemAPI(h.Engine, h.Prim, h.Prim.LocalId, UUID.Random());

    private static SchedulerHarness SecondLifeHarness()
        => new(c => c.AddConfig("LL-Functions").Set("SecondLifeHmac", "true"));

    [Theory]
    [InlineData("sha256", "97yD9DBThCSxMpjmqm+xQ+9NWaFJRhdZl0edvC0aPNg=")]
    [InlineData("sha1", "3nybhbi3iqa8ino29wqQcBydtNk=")]
    [InlineData("md5", "gAcHE0Y+d0m5DC3CSRHidQ==")]
    public void LlHMAC_WithSecondLifeHmac_ReturnsBase64HmacOfMessageUnderKey(string algorithm, string expected)
    {
        using var h = SecondLifeHarness();

        string hmac = Api(h).llHMAC("key", Message, algorithm);

        Assert.Equal(expected, hmac);
    }

    [Theory]
    [InlineData("sha256", "PJGK4wBh4XqCMLyBQhvdwJsPB+6gM0tkZ4VakoohZ1Y=")]
    [InlineData("sha1", "tkaIMObSIQyBmYZ3mg9lwZk+BKY=")]
    [InlineData("md5", "PnfdHWvT34d3UbMDvHQw8A==")]
    public void LlHMAC_ByDefault_KeepsTheOpenSimOrder(string algorithm, string expected)
    {
        using var h = new SchedulerHarness();

        string hmac = Api(h).llHMAC("key", Message, algorithm);

        Assert.Equal(expected, hmac);
    }

    [Fact]
    public void LlHMAC_CalledFromAScriptWithSecondLifeHmac_TakesTheKeyFirst()
    {
        using var h = SecondLifeHarness();

        h.RezScript(@"default { state_entry() { llSay(0, ""hmac="" + llHMAC(""key"", """ + Message + @""", ""sha256"")); llSay(0, ""done""); } }");
        h.PumpUntil(() => h.Said.Contains("done"));

        Assert.Contains("hmac=97yD9DBThCSxMpjmqm+xQ+9NWaFJRhdZl0edvC0aPNg=", h.Said);
    }
}
