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
/// A throttle rate that is not a finite number is ignored, so the token buckets of the
/// client that sent it, and of every other client under the same scene bucket, keep their rates.
/// </summary>
public class ThrottleRateTests
{
    private const int SceneBytesPerSecond = 6250000;

    [Theory]
    [InlineData(float.NaN)]
    [InlineData(float.PositiveInfinity)]
    public void RequestedDripRate_NonFinite_KeepsRateAndSiblingRates(float value)
    {
        TokenBucket parent = new(null!, 10000, 100);
        TokenBucket child1 = new(parent, 3000, 30);
        TokenBucket child2 = new(parent, 4000, 40);

        child1.RequestedDripRate = value;

        Assert.Equal(3000f, child1.RequestedDripRate);
        Assert.Equal(7000f, parent.TotalDripRequest);
        Assert.Equal(4000f, child2.DripRate);
    }

    [Fact]
    public void SetThrottles_NonFiniteRate_KeepsOtherClientRates()
    {
        TokenBucket scene = new(null!, SceneBytesPerSecond, SceneBytesPerSecond * 10e-3f);
        LLUDPClient first = NewClient(scene, 1);
        LLUDPClient second = NewClient(scene, 2);
        second.SetThrottles(Throttles(20000));

        byte[] block = Throttles(20000);
        Array.Copy(BitConverter.GetBytes(float.NaN), 0, block, 0, 4);
        first.SetThrottles(block);

        Assert.True(float.IsFinite(scene.TotalDripRequest), "scene bucket total is " + scene.TotalDripRequest);
        ClientInfo info = second.GetClientInfo();
        Assert.Equal(20000, info.taskThrottle);
        Assert.Equal(20000, info.textureThrottle);
        Assert.Equal(7 * 20000, info.totalThrottle);
    }

    [Fact]
    public void SetThrottles_NonFiniteRate_KeepsOwnRates()
    {
        TokenBucket scene = new(null!, SceneBytesPerSecond, SceneBytesPerSecond * 10e-3f);
        LLUDPClient client = NewClient(scene, 1);
        client.SetThrottles(Throttles(20000));

        byte[] block = Throttles(30000);
        Array.Copy(BitConverter.GetBytes(float.NaN), 0, block, 24, 4);
        client.SetThrottles(block);

        ClientInfo info = client.GetClientInfo();
        Assert.Equal(20000, info.resendThrottle);
        Assert.Equal(20000, info.taskThrottle);
        Assert.Equal(20000, info.assetThrottle);
        Assert.Equal(7 * 20000, info.totalThrottle);
    }

    private static LLUDPClient NewClient(TokenBucket scene, uint circuitCode)
    {
        return new LLUDPClient(
            null!, new ThrottleRates(null!), scene, circuitCode, UUID.Random(),
            new IPEndPoint(IPAddress.Loopback, 0), 0, 0);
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
