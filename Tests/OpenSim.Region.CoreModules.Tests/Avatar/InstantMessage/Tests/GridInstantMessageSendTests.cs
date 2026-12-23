/* Copyright (c) 2026 Legion Builds
 *
 * This Source Code Form is subject to the terms of the Mozilla Public
 * License, v. 2.0. If a copy of the MPL was not distributed with this
 * file, You can obtain one at https://mozilla.org/MPL/2.0/.
 */

using System.Collections;
using System.Collections.Concurrent;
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
using OpenSim.Services.Interfaces;
using PresenceInfo = OpenSim.Services.Interfaces.PresenceInfo;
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
        public int SendLimit = 32;
        public IPresenceService? Presence;
        protected override int SendTimeoutMilliseconds => TimeoutMilliseconds;
        protected override int MaxSendsInFlight => SendLimit;
        protected override IPresenceService PresenceService => Presence ?? base.PresenceService;
        /// <summary>When set, stands in for the grid lookup.</summary>
        public Func<UUID, OpenSim.Services.Interfaces.GridRegion>? Regions;
        /// <summary>When set, stands in for the send to the far region.</summary>
        public Func<UUID, bool>? Answer;
        /// <summary>When set, stands in for the send to the far region and decides when it is answered.</summary>
        public Func<string, Task<bool>>? FarEnd;
        protected override OpenSim.Services.Interfaces.GridRegion FindRegion(UUID regionID) =>
            Regions is null ? base.FindRegion(regionID) : Regions(regionID);
        protected override Task<bool> doIMSendingAsync(OpenSim.Services.Interfaces.GridRegion reginfo, Hashtable xmlrpcdata) =>
            FarEnd is not null ? FarEnd((string)xmlrpcdata["message"]!) :
            Answer is null ? base.doIMSendingAsync(reginfo, xmlrpcdata) : Task.FromResult(Answer(reginfo.RegionID));
        public bool HasCachedRegion(UUID agentID)
        {
            lock (m_UserRegionMap)
                return m_UserRegionMap.ContainsKey(agentID);
        }
        public int Pending => AgentsWithSendsPending;
        public Hashtable ToXmlRpc(GridInstantMessage im) => ConvertGridInstantMessageToXMLRPC(im);
    }

    /// <summary>
    /// A presence service whose lookups are slow and block the calling thread, as a lookup over the network does.
    /// It counts how many lookups are open at once. Agents in the unknown set are not online.
    /// </summary>
    private sealed class SlowPresence : IPresenceService
    {
        private readonly UUID m_region;
        private readonly int m_delayMilliseconds;
        private readonly HashSet<string> m_unknown;
        private int m_open;
        private int m_maxOpen;

        public int MaxOpen => Volatile.Read(ref m_maxOpen);
        /// <summary>While set, a lookup throws, as when the presence service cannot be reached.</summary>
        public volatile bool Fails;

        public SlowPresence(UUID region, int delayMilliseconds, HashSet<string> unknown)
        {
            m_region = region;
            m_delayMilliseconds = delayMilliseconds;
            m_unknown = unknown;
        }

        public PresenceInfo[] GetAgents(string[] userIDs)
        {
            int open = Interlocked.Increment(ref m_open);
            int seen;
            while (open > (seen = Volatile.Read(ref m_maxOpen)))
                Interlocked.CompareExchange(ref m_maxOpen, open, seen);
            try
            {
                Thread.Sleep(m_delayMilliseconds);
                if (Fails)
                    throw new InvalidOperationException("presence service unreachable");
                if (m_unknown.Contains(userIDs[0]))
                    return Array.Empty<PresenceInfo>();
                return new[] { new PresenceInfo { UserID = userIDs[0], RegionID = m_region } };
            }
            finally
            {
                Interlocked.Decrement(ref m_open);
            }
        }

        public bool LoginAgent(string userID, UUID sessionID, UUID secureSessionID) => false;
        public bool LogoutAgent(UUID sessionID) => false;
        public bool LogoutRegionAgents(UUID regionID) => false;
        public bool ReportAgent(UUID sessionID, UUID regionID) => false;
        public PresenceInfo GetAgent(UUID sessionID) => null!;
    }

    private readonly List<bool> m_results = new();
    private int m_undelivered;
    private UUID m_regionId;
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
        m_regionId = scene.RegionInfo.RegionID;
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

    private static GridInstantMessage MessageToSomeoneElse(string text)
    {
        GridInstantMessage im = Message(text);
        im.toAgentID = UUID.Random().Guid;
        return im;
    }

    /// <summary>A module whose far region is the given function: it gets the message text and says when it is done.</summary>
    private TestModule SetupWithFarEnd(Func<string, Task<bool>> farEnd)
    {
        TestModule module = Setup($"http://127.0.0.1:{FarSide.FreePort()}/");
        module.Presence = new SlowPresence(m_regionId, 0, new HashSet<string>());
        module.Regions = id => new OpenSim.Services.Interfaces.GridRegion { RegionID = id };
        module.FarEnd = farEnd;
        return module;
    }

    private static bool Within(int milliseconds, Func<bool> condition)
    {
        Stopwatch watch = Stopwatch.StartNew();
        while (!condition())
        {
            if (watch.ElapsedMilliseconds >= milliseconds)
                return false;
            Thread.Sleep(20);
        }
        return true;
    }

    private void Send(TestModule module, GridInstantMessage im)
    {
        module.SendInstantMessage(im, ok => { lock (m_results) m_results.Add(ok); });
    }

    private void WaitForResults(int count, int capSeconds = 120)
    {
        // the send runs on another thread; wait for its result, with a generous cap
        Stopwatch watch = Stopwatch.StartNew();
        while (watch.Elapsed < TimeSpan.FromSeconds(capSeconds))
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
    public void ASendThatFailsInTheCachedRegionAndInTheLookedUpRegionEndsAsUndeliverable()
    {
        UUID cachedRegion = UUID.Random();
        UUID foundRegion = UUID.Random();
        TestModule module = Setup($"http://127.0.0.1:{FarSide.FreePort()}/");
        module.Regions = id => new OpenSim.Services.Interfaces.GridRegion { RegionID = id };
        List<UUID> tried = new();
        bool accept = true;
        // The stand-in gives way after 20 sends, so a retry that never ends fails the test and does not hang it.
        module.Answer = region => { tried.Add(region); return accept || tried.Count > 20; };

        module.Presence = new SlowPresence(cachedRegion, 0, new HashSet<string>());
        Send(module, Message("first"));
        WaitForResults(1);
        Assert.True(module.HasCachedRegion(RecipientId));

        accept = false;
        tried.Clear();
        module.Presence = new SlowPresence(foundRegion, 0, new HashSet<string>());
        Send(module, Message("second"));
        WaitForResults(2);

        Assert.Equal(new[] { cachedRegion, foundRegion }, tried);
        Assert.Equal(1, m_undelivered);
        Assert.Equal(2, m_results.Count);
        Assert.False(module.HasCachedRegion(RecipientId));
    }

    [Fact]
    public void ACachedRegionThatTheGridNoLongerKnowsIsDropped()
    {
        using FarSide far = new(SuccessReply);
        TestModule module = Setup(far.Url);
        module.Presence = new SlowPresence(m_regionId, 0, new HashSet<string>());

        Send(module, Message("first"));
        WaitForResults(1, 30);
        Assert.True(module.HasCachedRegion(RecipientId));

        module.Regions = _ => null!;
        Send(module, Message("second"));
        WaitForResults(2, 30);

        Assert.Equal(1, m_undelivered);
        Assert.False(module.HasCachedRegion(RecipientId));
    }

    [Fact]
    public void APresenceLookupThatThrowsEndsTheSendAsUndeliverableAndFreesItsSlot()
    {
        using FarSide far = new(SuccessReply);
        TestModule module = Setup(far.Url);
        module.SendLimit = 1;
        SlowPresence presence = new(m_regionId, 0, new HashSet<string>()) { Fails = true };
        module.Presence = presence;

        Send(module, Message("first"));
        WaitForResults(1, 30);
        Assert.Equal(1, m_undelivered);

        presence.Fails = false;
        Send(module, Message("second"));
        WaitForResults(2, 30);

        Assert.Equal(new[] { true, true }, m_results);
        Assert.Equal(1, m_undelivered);
        Assert.Equal(1, far.Requests);
    }

    [Fact]
    public void AGridLookupThatThrowsEndsTheSendAsUndeliverableAndFreesItsSlot()
    {
        using FarSide far = new(SuccessReply);
        TestModule module = Setup(far.Url);
        module.SendLimit = 1;
        module.Presence = new SlowPresence(m_regionId, 0, new HashSet<string>());
        module.Regions = _ => throw new InvalidOperationException("grid service unreachable");

        Send(module, Message("first"));
        WaitForResults(1, 30);
        Assert.Equal(1, m_undelivered);

        module.Regions = null;
        Send(module, Message("second"));
        WaitForResults(2, 30);

        Assert.Equal(new[] { true, true }, m_results);
        Assert.Equal(1, m_undelivered);
        Assert.Equal(1, far.Requests);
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
        module.Presence = new SlowPresence(m_regionId, 0, new HashSet<string>());

        for (int i = 0; i < count; i++)
            Send(module, MessageToSomeoneElse($"message {i}"));
        WaitForResults(count);

        Assert.Equal(count, far.Requests);
        Assert.All(m_results, ok => Assert.True(ok));
        Assert.Equal(0, m_undelivered);
        // Today a send holds a worker thread for its whole wait, and three workers share the queue.
        Assert.True(far.MaxInFlight >= 16, $"At most {far.MaxInFlight} messages were open at the far side at once.");
    }

    [Fact]
    public void AMessageIsNotSentUntilTheEarlierOneToTheSameAgentHasFinished()
    {
        ConcurrentQueue<string> arrived = new();
        TaskCompletionSource<bool> first = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TestModule module = SetupWithFarEnd(text =>
        {
            arrived.Enqueue(text);
            return text == "first" ? first.Task : Task.FromResult(true);
        });

        Send(module, Message("first"));
        Assert.True(Within(30000, () => arrived.Count == 1), "The first message never reached the far side.");
        Send(module, Message("second"));

        // a fixed window: this proves that something does not happen
        Assert.False(Within(1000, () => arrived.Count > 1), "The second message was sent while the first was open.");

        first.SetResult(true);
        WaitForResults(2, 30);

        Assert.Equal(new[] { "first", "second" }, arrived);
        Assert.Equal(new[] { true, true }, m_results);
    }

    [Fact]
    public void AMessageThatFailsLetsTheNextOneToTheSameAgentGo()
    {
        ConcurrentQueue<string> arrived = new();
        TaskCompletionSource<bool> first = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TestModule module = SetupWithFarEnd(text =>
        {
            arrived.Enqueue(text);
            return text == "first" ? first.Task : Task.FromResult(true);
        });

        Send(module, Message("first"));
        Send(module, Message("second"));
        Assert.True(Within(30000, () => arrived.Count >= 1), "The first message never reached the far side.");
        first.SetResult(false);
        WaitForResults(2, 30);

        Assert.Equal(new[] { "first", "second" }, arrived);
        Assert.Equal(new[] { true, true }, m_results);
        Assert.Equal(1, m_undelivered);
    }

    [Fact]
    public void AMessageWhoseSendThrowsIsAnsweredOnceAndLetsTheNextOneGo()
    {
        ConcurrentQueue<string> arrived = new();
        TestModule module = SetupWithFarEnd(text =>
        {
            arrived.Enqueue(text);
            return text == "first" ? throw new InvalidOperationException("send failed") : Task.FromResult(true);
        });

        Send(module, Message("first"));
        Send(module, Message("second"));
        WaitForResults(2, 30);

        Assert.Equal(new[] { "first", "second" }, arrived);
        Assert.Equal(new[] { false, true }, m_results);
    }

    [Fact]
    public void AnUndeliveredHandlerThatThrowsStillAnswersTheMessageOnceAndLetsTheNextOneGo()
    {
        ConcurrentQueue<string> arrived = new();
        TestModule module = SetupWithFarEnd(text =>
        {
            arrived.Enqueue(text);
            return Task.FromResult(text != "first");
        });
        module.OnUndeliveredMessage += _ => throw new InvalidOperationException("offline store failed");

        Send(module, Message("first"));
        Send(module, Message("second"));
        WaitForResults(2, 30);

        Assert.Equal(new[] { "first", "second" }, arrived);
        Assert.Equal(new[] { false, true }, m_results);
    }

    [Fact]
    public void AResultCallbackThatThrowsIsCalledOnceAndLetsTheNextOneGo()
    {
        ConcurrentQueue<string> arrived = new();
        TestModule module = SetupWithFarEnd(text =>
        {
            arrived.Enqueue(text);
            return Task.FromResult(true);
        });
        int calls = 0;

        module.SendInstantMessage(Message("first"), _ =>
        {
            Interlocked.Increment(ref calls);
            throw new InvalidOperationException("callback failed");
        });
        Send(module, Message("second"));
        WaitForResults(1, 30);

        Assert.Equal(1, Volatile.Read(ref calls));
        Assert.Equal(new[] { "first", "second" }, arrived);
    }

    [Fact]
    public void TenMessagesToOneAgentArriveInTheOrderTheyWereHandedIn()
    {
        ConcurrentQueue<string> arrived = new();
        int open = 0;
        int maxOpen = 0;
        TestModule module = SetupWithFarEnd(async text =>
        {
            int now = Interlocked.Increment(ref open);
            maxOpen = Math.Max(maxOpen, now);
            // the earlier a message, the longer the far side takes: sends started together would finish backwards
            await Task.Delay(20 * (10 - int.Parse(text)));
            arrived.Enqueue(text);
            Interlocked.Decrement(ref open);
            return true;
        });
        string[] texts = Enumerable.Range(0, 10).Select(i => i.ToString()).ToArray();

        foreach (string text in texts)
            Send(module, Message(text));
        WaitForResults(10, 30);

        Assert.Equal(texts, arrived);
        Assert.Equal(1, maxOpen);
        Assert.All(m_results, ok => Assert.True(ok));
    }

    [Fact]
    public void AHeldMessageDoesNotDelayAnotherAgentAndTheMessageWaitingBehindItHoldsNoSlot()
    {
        ConcurrentQueue<string> arrived = new();
        TaskCompletionSource<bool> held = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TestModule module = SetupWithFarEnd(text =>
        {
            arrived.Enqueue(text);
            return text == "held" ? held.Task : Task.FromResult(true);
        });
        // one slot for the held message, one left: a waiting message that took it would block the other agent
        module.SendLimit = 2;

        Send(module, Message("held"));
        Assert.True(Within(30000, () => arrived.Count == 1), "The first message never reached the far side.");
        Send(module, Message("waiting"));
        Send(module, MessageToSomeoneElse("other agent"));
        WaitForResults(1, 30);

        Assert.Equal(new[] { "held", "other agent" }, arrived);

        held.SetResult(true);
        WaitForResults(3, 30);
        Assert.Equal(new[] { "held", "other agent", "waiting" }, arrived);
    }

    [Fact]
    public void NothingIsKeptForAnAgentOnceTheirLastMessageIsDone()
    {
        TaskCompletionSource<bool> held = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TestModule module = SetupWithFarEnd(text => text switch
        {
            "held" => held.Task,
            "throws" => throw new InvalidOperationException("send failed"),
            _ => Task.FromResult(text != "fails"),
        });

        Send(module, Message("held"));
        Send(module, Message("throws"));
        Send(module, Message("last"));
        Send(module, MessageToSomeoneElse("fails"));
        Send(module, MessageToSomeoneElse("accepted"));
        Assert.True(Within(30000, () => module.Pending == 1), $"{module.Pending} agents have sends pending, not 1.");

        held.SetResult(true);
        WaitForResults(5, 30);

        // the entry goes just after the last result callback
        Assert.True(Within(30000, () => module.Pending == 0), $"{module.Pending} agents are still kept.");
        Assert.Equal(5, m_results.Count);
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
        module.Presence = new SlowPresence(m_regionId, 0, new HashSet<string>());
        var measured = Sampled(() =>
        {
            for (int i = 0; i < count; i++)
                Send(module, MessageToSomeoneElse($"message {i}"));
            WaitForResults(count);
        });
        m_output.WriteLine(
            $"MEASURE sends={count} farDelayMs=200 elapsedMs={measured.ElapsedMs} farMaxOpen={far.MaxInFlight} " +
            $"poolThreadsBefore={measured.PoolBefore} poolThreadsPeak={measured.PoolPeak} " +
            $"processThreadsBefore={measured.ProcessBefore} processThreadsPeak={measured.ProcessPeak}");

        Assert.Equal(count, far.Requests);
        Assert.All(m_results, ok => Assert.True(ok));
    }

    [Fact]
    public void ABurstOfMessagesNeverHasMoreThanTheLimitInTheLookupsOrTheSendAtOnce()
    {
        // 500 messages for 500 different recipients, so every one does its own presence lookup. A fifth of the
        // recipients are not online. The lookups block for 20 ms and the far side answers after 20 ms.
        const int count = 500;
        const int limit = 4;
        using FarSide far = new(SuccessReply, delayMilliseconds: 20);
        TestModule module = Setup(far.Url);
        module.SendLimit = limit;

        HashSet<string> unknown = new();
        List<GridInstantMessage> messages = new();
        for (int i = 0; i < count; i++)
        {
            GridInstantMessage im = Message($"message {i}");
            im.toAgentID = UUID.Random().Guid;
            if (i % 5 == 0)
                unknown.Add(im.toAgentID.ToString());
            messages.Add(im);
        }
        SlowPresence presence = new(m_regionId, 20, unknown);
        module.Presence = presence;

        foreach (GridInstantMessage im in messages)
            Send(module, im);
        WaitForResults(count);

        Assert.True(presence.MaxOpen <= limit, $"{presence.MaxOpen} lookups were open at once; the limit is {limit}.");
        Assert.True(far.MaxInFlight <= limit, $"{far.MaxInFlight} sends were open at once; the limit is {limit}.");
        // every message ends delivered or undeliverable, and the sender is told it was handled either way
        Assert.Equal(count, m_results.Count);
        Assert.All(m_results, ok => Assert.True(ok));
        Assert.Equal(unknown.Count, m_undelivered);
        Assert.Equal(count - unknown.Count, far.Requests);
    }

    [Fact]
    public void FiveHundredMessagesWithSlowLookupsAreMeasured()
    {
        // Same shape as the burst test, with the module's own limit. The lookups block for 50 ms, the far side
        // answers after 50 ms; the figures are printed, not asserted.
        const int count = 500;
        using FarSide far = new(SuccessReply, delayMilliseconds: 50);
        TestModule module = Setup(far.Url);
        SlowPresence presence = new(m_regionId, 50, new HashSet<string>());
        module.Presence = presence;
        List<GridInstantMessage> messages = new();
        for (int i = 0; i < count; i++)
        {
            GridInstantMessage im = Message($"message {i}");
            im.toAgentID = UUID.Random().Guid;
            messages.Add(im);
        }

        var measured = Sampled(() =>
        {
            foreach (GridInstantMessage im in messages)
                Send(module, im);
            WaitForResults(count);
        });
        m_output.WriteLine(
            $"BURST sends={count} lookupMs=50 farDelayMs=50 elapsedMs={measured.ElapsedMs} lookupsMaxOpen={presence.MaxOpen} " +
            $"farMaxOpen={far.MaxInFlight} poolThreadsBefore={measured.PoolBefore} poolThreadsPeak={measured.PoolPeak} " +
            $"processThreadsBefore={measured.ProcessBefore} processThreadsPeak={measured.ProcessPeak}");

        Assert.Equal(count, far.Requests);
        Assert.All(m_results, ok => Assert.True(ok));
    }
}
