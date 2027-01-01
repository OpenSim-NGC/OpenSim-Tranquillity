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

using System.Diagnostics;
using OpenMetaverse;
using OpenSim.Framework;
using OpenSim.Framework.Monitoring;
using OpenSim.Region.Framework.Scenes;
using OpenSim.Tests.Common;
using Xunit;

namespace OpenSim.Region.ClientStack.LindenUDP.Tests;

/// <summary>
/// A client's packets handled off the receive thread (map search, teleport requests, CompleteAgentMovement and most
/// others) run on its own job queue, worked by a thread-pool thread. When the queue emptied the worker kept that
/// thread for 5 s more, waiting for the next packet. With a few dozen avatars active the pool ran out of threads:
/// packets and timers waited seconds for one, and a map search went unanswered past a viewer's patience.
/// </summary>
public class AsyncPacketEngineIdleTests : OpenSimTestCase
{
    public AsyncPacketEngineIdleTests()
    {
        Util.FireAndForgetMethod = FireAndForgetMethod.RegressionTest;
        StatsManager.SimExtraStats = new SimExtraStatsCollector();
    }

    public override void Dispose()
    {
        Util.FireAndForgetMethod = Util.DefaultFireAndForgetMethod;
        base.Dispose();
    }

    [Fact]
    public void IdleReceiveLoop_AllowsAMissedHeartbeatWithinTheWatchdogDeadline()
    {
        Assert.InRange(LLUDPServer.InboundIdleWaitMs, 1, (Watchdog.DEFAULT_WATCHDOG_TIMEOUT_MS - 1) / 2);
    }

    [Fact]
    public void AClientsPacketWorkerGivesItsThreadBackOnceTheQueueIsEmpty()
    {
        TestHelpers.InMethod();
        SceneHelpers sh = new();
        Scene scene = sh.SetupScene("asyncIdle", UUID.Random(), 7720, 7720);
        TestLLUDPServer udp = ClientStackHelpers.AddUdpServer(scene);
        ScenePresence sp = ClientStackHelpers.AddChildClient(scene, udp, UUID.Random(), UUID.Random(), 734651);
        JobEngine engine = ((LLClientView)sp.ControllingClient).m_asyncPacketProcess;

        using ManualResetEventSlim done = new();
        Stopwatch sinceDone = new();
        Assert.True(engine.QueueJob("MapNameRequest", () => { sinceDone.Start(); done.Set(); }));
        Assert.True(done.Wait(TimeSpan.FromSeconds(10)));

        // the worker, inline here or on a pool thread, is gone right after the job, not 5 s later
        while (engine.Workers > 0 && sinceDone.Elapsed < TimeSpan.FromSeconds(3))
            Thread.Sleep(10);
        Assert.Equal(0, engine.Workers);
        Assert.True(sinceDone.Elapsed < TimeSpan.FromSeconds(1), $"the worker kept its thread {sinceDone.ElapsedMilliseconds} ms after the queue emptied");

        // and the next packet still gets a worker
        using ManualResetEventSlim again = new();
        Assert.True(engine.QueueJob("MapNameRequest", () => again.Set()));
        Assert.True(again.Wait(TimeSpan.FromSeconds(10)));

        scene.CloseAgent(sp.UUID, true);
    }
}
