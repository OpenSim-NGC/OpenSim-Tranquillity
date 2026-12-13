/* Copyright (c) 2026 Legion Builds
 *
 * This Source Code Form is subject to the terms of the Mozilla Public
 * License, v. 2.0. If a copy of the MPL was not distributed with this
 * file, You can obtain one at https://mozilla.org/MPL/2.0/.
 */

using System.Collections;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;
using Nini.Config;
using Nwc.XmlRpc;
using OpenMetaverse;
using Xunit;

using OpenSim.Framework;
using OpenSim.Region.CoreModules.Avatar.InstantMessage;
using OpenSim.Region.Framework.Interfaces;
using OpenSim.Region.Framework.Scenes;
using OpenSim.Tests.Common;

namespace OpenSim.Region.CoreModules.Avatar.InstantMessage.Tests;

/// <summary>
/// An instant message for an avatar in another region is posted to that region's XML-RPC handler. These tests
/// run the module against a real HTTP listener that stands in for the far region, and pin how each way the
/// far side can answer ends, and that many messages in flight at once do not each hold a thread.
/// </summary>
public class GridInstantMessageSendTests : OpenSimTestCase
{
    private static readonly UUID RecipientId = new("5d2a8c40-e1b7-4f93-a6d5-3b0c97e2f418");
    private static readonly UUID SenderId = new("b7e30f15-6a48-4d29-9c81-f2d4a05e7b63");

    private const string SuccessReply =
        "<?xml version=\"1.0\"?><methodResponse><params><param><value><struct><member><name>success</name>" +
        "<value><string>TRUE</string></value></member></struct></value></param></params></methodResponse>";

    private const string RefusedReply =
        "<?xml version=\"1.0\"?><methodResponse><params><param><value><struct><member><name>success</name>" +
        "<value><string>FALSE</string></value></member></struct></value></param></params></methodResponse>";

    private const string FaultReply =
        "<?xml version=\"1.0\"?><methodResponse><fault><value><struct><member><name>faultCode</name>" +
        "<value><int>4</int></value></member><member><name>faultString</name><value><string>too many parameters" +
        "</string></value></member></struct></value></fault></methodResponse>";

    /// <summary>A far region's XML-RPC handler: answers after a delay and counts how many requests are open at once.</summary>
    private sealed class FarSide : IDisposable
    {
        private readonly HttpListener m_listener = new();
        private readonly string m_reply;
        private readonly TimeSpan m_delay;
        private int m_inFlight;
        private int m_maxInFlight;
        private int m_requests;
        private readonly List<byte[]> m_bodies = new();

        public string Url { get; }
        public int Requests => Volatile.Read(ref m_requests);
        public int MaxInFlight => Volatile.Read(ref m_maxInFlight);

        public FarSide(string reply, int delayMilliseconds = 0)
        {
            m_reply = reply;
            m_delay = TimeSpan.FromMilliseconds(delayMilliseconds);
            Url = $"http://127.0.0.1:{FreePort()}/";
            m_listener.Prefixes.Add(Url);
            m_listener.Start();
            _ = Loop();
        }

        public static int FreePort()
        {
            TcpListener probe = new(IPAddress.Loopback, 0);
            probe.Start();
            int port = ((IPEndPoint)probe.LocalEndpoint).Port;
            probe.Stop();
            return port;
        }

        public byte[][] Bodies()
        {
            lock (m_bodies)
                return m_bodies.ToArray();
        }

        private async Task Loop()
        {
            while (true)
            {
                HttpListenerContext context;
                try
                {
                    context = await m_listener.GetContextAsync();
                }
                catch
                {
                    return;
                }
                _ = Answer(context);
            }
        }

        private async Task Answer(HttpListenerContext context)
        {
            int open = Interlocked.Increment(ref m_inFlight);
            int seen;
            while (open > (seen = Volatile.Read(ref m_maxInFlight)))
                Interlocked.CompareExchange(ref m_maxInFlight, open, seen);
            try
            {
                using MemoryStream body = new();
                await context.Request.InputStream.CopyToAsync(body);
                lock (m_bodies)
                    m_bodies.Add(body.ToArray());
                Interlocked.Increment(ref m_requests);

                await Task.Delay(m_delay);

                byte[] bytes = Encoding.UTF8.GetBytes(m_reply);
                context.Response.ContentType = "text/xml";
                context.Response.ContentLength64 = bytes.Length;
                await context.Response.OutputStream.WriteAsync(bytes);
            }
            catch
            {
                // the caller gave up, or the test ended
            }
            finally
            {
                Interlocked.Decrement(ref m_inFlight);
                try { context.Response.Close(); } catch { }
            }
        }

        public void Dispose()
        {
            try { m_listener.Abort(); } catch { }
        }
    }

    private sealed class TestModule : MessageTransferModule
    {
        public int TimeoutMilliseconds = 10000;
        protected override int SendTimeoutMilliseconds => TimeoutMilliseconds;
        public Hashtable ToXmlRpc(GridInstantMessage im) => ConvertGridInstantMessageToXMLRPC(im);
    }

    private readonly List<bool> m_results = new();
    private int m_undelivered;
    private readonly Xunit.ITestOutputHelper m_output;

    public GridInstantMessageSendTests(Xunit.ITestOutputHelper output)
    {
        m_output = output;
    }

    /// <summary>A region whose presence service places the recipient in it, and whose grid entry points at the stand-in.</summary>
    private TestModule Setup(string farUrl)
    {
        Scene scene = new SceneHelpers().SetupScene();
        TestModule module = new();
        // Not PostInitialise: it registers an XML-RPC handler on the process-wide HTTP server.
        module.Initialise(new IniConfigSource());
        module.AddRegion(scene);
        module.RegionLoaded(scene);
        module.OnUndeliveredMessage += _ => Interlocked.Increment(ref m_undelivered);

        // The recipient is known to the presence service, and their viewer is leaving, so the module goes to the grid.
        ScenePresence sp = SceneHelpers.AddScenePresence(scene, RecipientId);
        sp.ControllingClient.IsLoggingOut = true;

        // The test scene helper registers its region at a fixed address. The region connector hands out one cached
        // entry for it, so pointing that entry at the stand-in sends the module's grid calls there.
        scene.GridService.GetRegionByUUID(UUID.Zero, scene.RegionInfo.RegionID).ServerURI = farUrl;
        return module;
    }

    private static GridInstantMessage Message(string text = "are you there?") => new()
    {
        fromAgentID = SenderId.Guid, toAgentID = RecipientId.Guid, dialog = (byte)InstantMessageDialog.MessageFromAgent,
        message = text, fromAgentName = "Test Sender", imSessionID = UUID.Random().Guid,
    };

    private void Send(TestModule module, GridInstantMessage im)
    {
        module.SendInstantMessage(im, ok => { lock (m_results) m_results.Add(ok); });
    }

    private void WaitForResults(int count)
    {
        // the send runs on another thread; wait for its result, with a generous cap
        Stopwatch watch = Stopwatch.StartNew();
        while (watch.Elapsed < TimeSpan.FromSeconds(120))
        {
            lock (m_results)
                if (m_results.Count >= count)
                    return;
            Thread.Sleep(25);
        }
        Assert.Fail($"Expected {count} results, got {m_results.Count}.");
    }

    [Fact]
    public void AMessageTheFarSideAcceptsIsDelivered()
    {
        using FarSide far = new(SuccessReply);
        TestModule module = Setup(far.Url);

        Send(module, Message());
        WaitForResults(1);

        Assert.Equal(new[] { true }, m_results);
        Assert.Equal(0, m_undelivered);
        Assert.Equal(1, far.Requests);
    }

    [Fact]
    public void AMessageTheFarSideRefusesGoesToTheOfflinePathAndTheSenderIsNotToldItFailed()
    {
        using FarSide far = new(RefusedReply);
        TestModule module = Setup(far.Url);

        Send(module, Message());
        WaitForResults(1);

        Assert.Equal(new[] { true }, m_results);
        Assert.Equal(1, m_undelivered);
        Assert.Equal(1, far.Requests);
    }

    [Fact]
    public void AFaultAnswerGoesToTheOfflinePathLikeARefusal()
    {
        using FarSide far = new(FaultReply);
        TestModule module = Setup(far.Url);

        Send(module, Message());
        WaitForResults(1);

        Assert.Equal(new[] { true }, m_results);
        Assert.Equal(1, m_undelivered);
        Assert.Equal(1, far.Requests);
    }

    [Fact]
    public void AFarSideThatAnswersTooLateGoesToTheOfflinePath()
    {
        using FarSide far = new(SuccessReply, delayMilliseconds: 5000);
        TestModule module = Setup(far.Url);
        module.TimeoutMilliseconds = 300;

        Send(module, Message());
        WaitForResults(1);

        Assert.Equal(new[] { true }, m_results);
        Assert.Equal(1, m_undelivered);
    }

    [Fact]
    public void ARegionNobodyListensOnGoesToTheOfflinePath()
    {
        TestModule module = Setup($"http://127.0.0.1:{FarSide.FreePort()}/");

        Send(module, Message());
        WaitForResults(1);

        Assert.Equal(new[] { true }, m_results);
        Assert.Equal(1, m_undelivered);
    }

    [Fact]
    public void TheRequestOnTheWireIsTheBytesTheSyncSendWrites()
    {
        using FarSide far = new(SuccessReply);
        TestModule module = Setup(far.Url);
        GridInstantMessage im = Message("same bytes");

        Send(module, im);
        WaitForResults(1);

        Hashtable data = module.ToXmlRpc(im);
        data["region_handle"] = 0;
        XmlRpcRequest direct = new("grid_instant_message", new ArrayList { data });
        using HttpClient client = new();
        direct.Send(far.Url, client);

        byte[][] bodies = far.Bodies();
        Assert.Equal(2, bodies.Length);
        Assert.Equal(bodies[1], bodies[0]);
    }

    [Fact]
    public void ManyMessagesToASlowFarSideAreOpenTogetherAndDoNotHoldAThreadEach()
    {
        const int count = 48;
        using FarSide far = new(SuccessReply, delayMilliseconds: 500);
        TestModule module = Setup(far.Url);

        for (int i = 0; i < count; i++)
            Send(module, Message($"message {i}"));
        WaitForResults(count);

        Assert.Equal(count, far.Requests);
        Assert.All(m_results, ok => Assert.True(ok));
        Assert.Equal(0, m_undelivered);
        // Today a send holds a worker thread for its whole wait, and three workers share the queue.
        Assert.True(far.MaxInFlight >= 16, $"At most {far.MaxInFlight} messages were open at the far side at once.");
    }

    /// <summary>Runs the work while sampling the thread pool's size and the process's thread count.</summary>
    private static (long ElapsedMs, int PoolBefore, int PoolPeak, int ProcessBefore, int ProcessPeak) Sampled(Action work)
    {
        int poolBefore = ThreadPool.ThreadCount;
        int processBefore = Process.GetCurrentProcess().Threads.Count;
        int poolPeak = poolBefore;
        int processPeak = processBefore;
        using CancellationTokenSource stop = new();
        Thread sampler = new(() =>
        {
            while (!stop.IsCancellationRequested)
            {
                poolPeak = Math.Max(poolPeak, ThreadPool.ThreadCount);
                processPeak = Math.Max(processPeak, Process.GetCurrentProcess().Threads.Count);
                Thread.Sleep(10);
            }
        }) { IsBackground = true };
        sampler.Start();
        Stopwatch watch = Stopwatch.StartNew();
        work();
        watch.Stop();
        stop.Cancel();
        sampler.Join();
        return (watch.ElapsedMilliseconds, poolBefore, poolPeak, processBefore, processPeak);
    }

    [Fact]
    public void TwoHundredMessagesToASlowFarSideAreMeasured()
    {
        // The stand-in runs in this process, so its own threads are in every figure. The control drives the same
        // stand-in with plain async posts and no module, to show how much of the figure is the stand-in.
        const int count = 200;

        using FarSide controlFar = new(SuccessReply, delayMilliseconds: 200);
        using HttpClient controlClient = WebUtil.GetNewGlobalHttpClient(30000);
        var control = Sampled(() =>
        {
            Task[] posts = new Task[count];
            for (int i = 0; i < count; i++)
                posts[i] = new XmlRpcRequest("grid_instant_message", new ArrayList { new Hashtable { ["a"] = "b" } })
                    .SendAsync(controlFar.Url, controlClient);
            Task.WaitAll(posts);
        });
        m_output.WriteLine(
            $"CONTROL posts={count} farDelayMs=200 elapsedMs={control.ElapsedMs} farMaxOpen={controlFar.MaxInFlight} " +
            $"poolThreadsBefore={control.PoolBefore} poolThreadsPeak={control.PoolPeak} " +
            $"processThreadsBefore={control.ProcessBefore} processThreadsPeak={control.ProcessPeak}");

        using FarSide far = new(SuccessReply, delayMilliseconds: 200);
        TestModule module = Setup(far.Url);
        var measured = Sampled(() =>
        {
            for (int i = 0; i < count; i++)
                Send(module, Message($"message {i}"));
            WaitForResults(count);
        });
        m_output.WriteLine(
            $"MEASURE sends={count} farDelayMs=200 elapsedMs={measured.ElapsedMs} farMaxOpen={far.MaxInFlight} " +
            $"poolThreadsBefore={measured.PoolBefore} poolThreadsPeak={measured.PoolPeak} " +
            $"processThreadsBefore={measured.ProcessBefore} processThreadsPeak={measured.ProcessPeak}");

        Assert.Equal(count, far.Requests);
        Assert.All(m_results, ok => Assert.True(ok));
    }
}
