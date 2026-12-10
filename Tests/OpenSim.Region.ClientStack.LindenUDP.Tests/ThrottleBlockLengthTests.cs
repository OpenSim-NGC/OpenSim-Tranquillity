/*
 * Copyright (c) 2026, Tranquillity - OpenSimulator NGC
 * Utopia Skye LLC
 *
 * This Source Code Form is subject to the terms of the
 * Mozilla Public License, v. 2.0. If a copy of the MPL was not distributed
 * with this file, You can obtain one at http://mozilla.org/MPL/2.0/.
 */

using System.Net;
using OpenMetaverse;
using OpenSim.Framework;
using Xunit;

namespace OpenSim.Region.ClientStack.LindenUDP.Tests;

/// <summary>
/// The AgentThrottle block holds seven floats. A shorter block is ignored and the client keeps its rates.
/// </summary>
public class ThrottleBlockLengthTests
{
    [Theory]
    [InlineData(0)]
    [InlineData(4)]
    [InlineData(27)]
    public void SetThrottles_ShortBlock_KeepsRates(int length)
    {
        TokenBucket scene = new(null!, 6250000, 62500);
        LLUDPClient client = new(
            null!, new ThrottleRates(null!), scene, 1, UUID.Random(), new IPEndPoint(IPAddress.Loopback, 0), 0, 0);
        client.SetThrottles(Throttles(20000));

        client.SetThrottles(Throttles(30000)[..length]);

        ClientInfo info = client.GetClientInfo();
        Assert.Equal(20000, info.resendThrottle);
        Assert.Equal(20000, info.landThrottle);
        Assert.Equal(20000, info.taskThrottle);
        Assert.Equal(20000, info.textureThrottle);
        Assert.Equal(20000, info.assetThrottle);
        Assert.Equal(7 * 20000, info.totalThrottle);
    }

    [Fact]
    public void SetThrottles_FullBlock_SetsRates()
    {
        TokenBucket scene = new(null!, 6250000, 62500);
        LLUDPClient client = new(
            null!, new ThrottleRates(null!), scene, 1, UUID.Random(), new IPEndPoint(IPAddress.Loopback, 0), 0, 0);

        client.SetThrottles(Throttles(30000));

        ClientInfo info = client.GetClientInfo();
        Assert.Equal(30000, info.taskThrottle);
        Assert.Equal(7 * 30000, info.totalThrottle);
    }

    // Seven rates in bits per second, as AgentThrottle carries them.
    private static byte[] Throttles(int bytesPerSecond)
    {
        byte[] block = new byte[7 * 4];
        for (int i = 0; i < 7; i++)
            Array.Copy(BitConverter.GetBytes(bytesPerSecond * 8f), 0, block, i * 4, 4);
        return block;
    }
}
