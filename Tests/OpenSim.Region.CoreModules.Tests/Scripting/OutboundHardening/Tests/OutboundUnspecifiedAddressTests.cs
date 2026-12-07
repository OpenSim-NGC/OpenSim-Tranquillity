/*
 * Copyright (c) 2026, Tranquillity - OpenSimulator NGC
 * Utopia Skye LLC
 *
 * This Source Code Form is subject to the terms of the
 * Mozilla Public License, v. 2.0. If a copy of the MPL was not distributed
 * with this file, You can obtain one at http://mozilla.org/MPL/2.0/.
 */

using System.Net;
using Nini.Config;
using OpenSim.Framework;
using Xunit;

namespace OpenSim.Region.CoreModules.Scripting.OutboundHardening.Tests;

/// <summary>
/// The unspecified address (0.0.0.0, or :: in IPv6) names this machine, so a URL whose host is that address is
/// refused, whatever the blocked ranges are. Uri reads http://0/ as 0.0.0.0. Dns parses an address literal
/// without asking a name server, so the tests that use it touch no network.
/// </summary>
public class OutboundUnspecifiedAddressTests
{
    [Theory]
    [InlineData("http://0.0.0.0/")]
    [InlineData("http://0/")]
    [InlineData("http://0x0:8080/")]
    [InlineData("http://[::]/")]
    [InlineData("http://[::ffff:0.0.0.0]/")]
    public void CheckAllowed_UnspecifiedAddress_IsRefused(string url)
    {
        OutboundUrlFilter filter = new("Test", new IniConfigSource());

        bool allowed = filter.CheckAllowed(new Uri(url));

        Assert.False(allowed);
    }

    [Theory]
    [InlineData("http://0.0.0.0/")]
    [InlineData("http://0/")]
    [InlineData("http://[::]/")]
    public void CheckAllowed_UnspecifiedAddressNotInBlockedRanges_IsRefused(string url)
    {
        IConfigSource config = new IniConfigSource();
        config.AddConfig("Network").Set("OutboundDisallowForUserScripts", "10.0.0.0/8");
        OutboundUrlFilter filter = new("Test", config);

        bool allowed = filter.CheckAllowed(new Uri(url));

        Assert.False(allowed);
    }

    [Fact]
    public void CheckAllowed_PublicAddress_IsAllowed()
    {
        IConfigSource config = new IniConfigSource();
        config.AddConfig("Network").Set("OutboundDisallowForUserScripts", "10.0.0.0/8");
        OutboundUrlFilter filter = new("Test", config);

        bool allowed = filter.CheckAllowed(new Uri("http://198.51.100.7/"));

        Assert.True(allowed);
    }
}
