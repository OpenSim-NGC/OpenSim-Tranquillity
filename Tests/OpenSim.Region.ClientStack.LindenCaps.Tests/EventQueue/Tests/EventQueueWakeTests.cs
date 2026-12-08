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
using System.Reflection;
using System.Text;

using Nini.Config;
using OpenMetaverse;
using OpenMetaverse.StructuredData;

using OpenSim.Framework;
using OpenSim.Framework.Servers;
using OpenSim.Framework.Servers.HttpServer;
using OpenSim.Region.ClientStack.LindenCaps;
using OpenSim.Region.CoreModules.Framework;
using OpenSim.Region.Framework.Scenes;
using OpenSim.Tests.Common;
using Xunit;

namespace OpenSim.Region.ClientStack.Linden.Tests
{
    /// <summary>
    /// A parked long poll is checked as soon as its event source signals a new event, not only on the periodic
    /// recheck. These run over real HTTP against a started server.
    /// </summary>
    // MainServer is process-wide and the poll service manager is static.
    [Collection("EventQueueMainServer")]
    public class EventQueueWakeTests : OpenSimTestCase
    {
        // Well under the periodic recheck interval (100 ms), whose median wait is about half of it.
        private const double PromptMedianMs = 25;
        private const int Rounds = 15;

        private TestScene m_scene;
        private EventQueueGetModule m_eqgMod;
        private BaseHttpServer m_server;
        private HttpClient m_client;
        private uint m_port;

        public override void SetUp()
        {
            base.SetUp();

            using (TcpListener probe = new(IPAddress.Loopback, 0))
            {
                probe.Start();
                m_port = (uint)((IPEndPoint)probe.LocalEndpoint).Port;
                probe.Stop();
            }

            m_server = new BaseHttpServer(m_port, false, "", "", "");
            MainServer.Instance.AddHttpServer(m_server);

            IConfigSource config = new IniConfigSource();
            config.AddConfig("Startup");
            m_eqgMod = new EventQueueGetModule();
            m_scene = new SceneHelpers().SetupScene();
            SceneHelpers.SetupSceneModules(m_scene, config, new CapabilitiesModule(), m_eqgMod);
            // After the scene: starting the server needs the console the scene helper sets up.
            m_server.Start();

            m_client = new HttpClient { Timeout = TimeSpan.FromSeconds(20) };
        }

        public override void Dispose()
        {
            m_client?.Dispose();
            m_server?.Stop(true);
            MainServer.Instance.RemoveHttpServer(m_port);
            base.Dispose();
        }

        private Task<HttpResponseMessage> Poll(string path)
        {
            return m_client.PostAsync($"http://127.0.0.1:{m_port}{path}",
                new StringContent("<llsd><map/></llsd>", Encoding.UTF8, "application/llsd+xml"),
                TestContext.Current.CancellationToken);
        }

        private static async Task WaitFor(Func<bool> condition)
        {
            Stopwatch limit = Stopwatch.StartNew();
            while (!condition())
            {
                Assert.True(limit.Elapsed < TimeSpan.FromSeconds(10), "condition not reached");
                await Task.Delay(10, TestContext.Current.CancellationToken);
            }
        }

        private (UUID agent, string path) AddAgent()
        {
            ScenePresence sp = SceneHelpers.AddScenePresence(m_scene, TestHelpers.ParseTail(0x1));
            string path = Assert.Single(m_server.GetPollServiceHandlerKeys());
            // Drop whatever agent setup queued.
            for (int i = 0; i < 20 && m_eqgMod.HasEvents(UUID.Zero, sp.UUID); i++)
                m_eqgMod.GetEvents(UUID.Zero, sp.UUID);
            Assert.False(m_eqgMod.HasEvents(UUID.Zero, sp.UUID));
            return (sp.UUID, path);
        }

        private static async Task<(int id, List<int> seqs)> ReadEvents(HttpResponseMessage response)
        {
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            string data = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
            OSDMap map = (OSDMap)OSDParser.DeserializeLLSDXml(data);
            List<int> seqs = new();
            foreach (OSD osd in (OSDArray)map["events"])
            {
                OSDMap ev = (OSDMap)osd;
                if (ev["message"].AsString() == "WakeTest")
                    seqs.Add(((OSDMap)ev["body"])["seq"].AsInteger());
            }
            return (map["id"].AsInteger(), seqs);
        }

        private void EnqueueSeq(UUID agent, int seq, int overload)
        {
            OSDMap body = new() { ["seq"] = seq };
            byte[] bytes = m_eqgMod.BuildEvent("WakeTest", body);
            if (overload == 0)
                Assert.True(m_eqgMod.Enqueue((OSD)new OSDMap { ["message"] = "WakeTest", ["body"] = body }, agent));
            else if (overload == 1)
                Assert.True(m_eqgMod.Enqueue(bytes, agent));
            else
            {
                osUTF8 text = new(bytes);
                Assert.True(m_eqgMod.Enqueue(text, agent));
            }
        }

        private static double Median(List<double> values)
        {
            List<double> sorted = values.Order().ToList();
            return sorted[sorted.Count / 2];
        }

        [Theory]
        [InlineData(0)]
        [InlineData(1)]
        [InlineData(2)]
        public async Task Enqueue_WhileAPollIsWaiting_AnswersItAtOnce(int overload)
        {
            (UUID agent, string path) = AddAgent();
            List<double> waits = new();

            for (int round = 0; round < Rounds; round++)
            {
                Task<HttpResponseMessage> poll = Poll(path);
                // Let the request park; the varying delay also varies its phase against the periodic recheck.
                await Task.Delay(130 + (round * 37 % 101), TestContext.Current.CancellationToken);
                Assert.False(poll.IsCompleted);

                Stopwatch watch = Stopwatch.StartNew();
                EnqueueSeq(agent, round, overload);
                using HttpResponseMessage response = await poll;
                waits.Add(watch.Elapsed.TotalMilliseconds);

                Assert.Equal(new[] { round }, (await ReadEvents(response)).seqs);
            }

            Assert.True(Median(waits) < PromptMedianMs,
                $"median {Median(waits):0.0} ms; all: {string.Join(", ", waits.Select(w => w.ToString("0")))}");
        }

        [Fact]
        public async Task Enqueue_DuringRepeatedPolls_SendsEachEventOnceInOrder()
        {
            (UUID agent, string path) = AddAgent();
            const int total = 300;

            Task producer = Task.Run(async () =>
            {
                Random random = new(1);
                for (int i = 0; i < total; i++)
                {
                    EnqueueSeq(agent, i, 1);
                    if (random.Next(10) == 0)
                        await Task.Delay(20, TestContext.Current.CancellationToken);
                    else
                        Thread.SpinWait(random.Next(20000));
                }
            }, TestContext.Current.CancellationToken);

            List<int> received = new();
            List<int> ids = new();
            while (received.Count < total)
            {
                using HttpResponseMessage response = await Poll(path);
                (int id, List<int> seqs) = await ReadEvents(response);
                ids.Add(id);
                received.AddRange(seqs);
            }
            await producer;

            Assert.Equal(Enumerable.Range(0, total), received);
            Assert.Equal(Enumerable.Range(ids[0], ids.Count), ids);
            Assert.False(m_eqgMod.HasEvents(UUID.Zero, agent));
        }

        /// <summary>A poll source with no events, to see how often and for how long the manager checks it.</summary>
        private sealed class Source
        {
            public int Checks;
            public volatile bool Ready;
            public Action OnCheck;
            public readonly PollServiceEventArgs Args;

            public Source(string path, int timeoutMs)
            {
                Args = new PollServiceEventArgs(null, path,
                    (_, _) =>
                    {
                        Interlocked.Increment(ref Checks);
                        bool ready = Ready;
                        OnCheck?.Invoke();
                        return ready;
                    },
                    (_, _) => new Hashtable
                    {
                        ["int_response_code"] = 200, ["content_type"] = "text/plain", ["str_response_string"] = "ok",
                    },
                    (_, _) => new Hashtable { ["int_response_code"] = 502 },
                    null, UUID.Random(), timeoutMs);
            }
        }

        [Fact]
        public async Task Signal_ArrivingWhileThePollIsBeingChecked_IsNotLost()
        {
            Source source = new("/wake-race", 15000);
            m_server.AddPollServiceHTTPHandler(source.Args);
            List<double> waits = new();

            for (int round = 0; round < Rounds; round++)
            {
                source.Ready = false;
                Stopwatch watch = new();
                int once = 0;
                // The event arrives after "no events" has been decided and before the request is parked.
                source.OnCheck = () =>
                {
                    if (Interlocked.Exchange(ref once, 1) != 0)
                        return;
                    watch.Start();
                    source.Ready = true;
                    source.Args.Signal();
                };

                using HttpResponseMessage response = await Poll("/wake-race");
                waits.Add(watch.Elapsed.TotalMilliseconds);
                Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            }

            Assert.True(Median(waits) < PromptMedianMs,
                $"median {Median(waits):0.0} ms; all: {string.Join(", ", waits.Select(w => w.ToString("0")))}");
        }

        private static async Task<double> MicrosecondsPerSignal(PollServiceEventArgs args)
        {
            const int batches = 21, perBatch = 2000;
            List<double> perSignal = new();
            for (int batch = 0; batch < batches; batch++)
            {
                Stopwatch watch = Stopwatch.StartNew();
                for (int i = 0; i < perBatch; i++)
                    args.Signal();
                perSignal.Add(watch.Elapsed.TotalMilliseconds * 1000 / perBatch);
                // Spread over several periodic passes, so that one burst of other work cannot decide the median.
                await Task.Delay(15, TestContext.Current.CancellationToken);
            }
            return Median(perSignal);
        }

        private Task<HttpResponseMessage> Poll(HttpClient client, string path)
        {
            return client.PostAsync($"http://127.0.0.1:{m_port}{path}",
                new StringContent("<llsd><map/></llsd>", Encoding.UTF8, "application/llsd+xml"),
                TestContext.Current.CancellationToken);
        }

        [Fact]
        public async Task Signal_WithManyPollsWaitingOnOtherSignals_TouchesOnlyItsOwn()
        {
            const int others = 1000;
            using HttpClient client = new() { Timeout = TimeSpan.FromMinutes(2) };
            Source own = new("/wake-own", 60000);
            m_server.AddPollServiceHTTPHandler(own.Args);

            // The cost of a signal that finds nothing of its own waiting, first with no other poll waiting. The
            // first poll makes the poll service known to the signal.
            own.Ready = true;
            using (HttpResponseMessage first = await Poll(client, "/wake-own"))
                Assert.Equal(HttpStatusCode.OK, first.StatusCode);
            own.Ready = false;
            await MicrosecondsPerSignal(own.Args);
            double alone = await MicrosecondsPerSignal(own.Args);

            List<Source> sources = new();
            List<Task<HttpResponseMessage>> waiting = new();
            for (int i = 0; i < others; i++)
            {
                Source other = new($"/wake-other-{i}", 60000);
                m_server.AddPollServiceHTTPHandler(other.Args);
                sources.Add(other);
                waiting.Add(Poll(client, $"/wake-other-{i}"));
                // In groups, so the listener's backlog is not overrun.
                if (i % 50 == 49)
                    await WaitFor(() => sources.All(s => Volatile.Read(ref s.Checks) > 0));
            }
            await WaitFor(() => sources.All(s => Volatile.Read(ref s.Checks) > 1));

            double crowded = await MicrosecondsPerSignal(own.Args);

            List<double> waits = new();
            for (int round = 0; round < Rounds; round++)
            {
                own.Ready = false;
                int checks = Volatile.Read(ref own.Checks);
                Task<HttpResponseMessage> poll = Poll(client, "/wake-own");
                await WaitFor(() => Volatile.Read(ref own.Checks) > checks);
                await Task.Delay(30 + (round * 37 % 101), TestContext.Current.CancellationToken);
                Assert.False(poll.IsCompleted);

                Stopwatch watch = Stopwatch.StartNew();
                own.Ready = true;
                own.Args.Signal();
                using HttpResponseMessage response = await poll;
                waits.Add(watch.Elapsed.TotalMilliseconds);
                Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            }
            own.Ready = false;

            // The others are still waiting, and each is still rechecked once by each periodic pass, while another
            // source keeps signalling. A fixed window: it shows that extra checks do not happen.
            Assert.DoesNotContain(waiting, t => t.IsCompleted);
            int[] before = sources.Select(s => Volatile.Read(ref s.Checks)).ToArray();
            Stopwatch window = Stopwatch.StartNew();
            for (int i = 0; i < 100; i++)
            {
                own.Args.Signal();
                await Task.Delay(10, TestContext.Current.CancellationToken);
            }
            int[] during = sources.Select((s, i) => Volatile.Read(ref s.Checks) - before[i]).ToArray();
            int mostAllowed = (int)(window.Elapsed.TotalMilliseconds / 100) + 2;

            string measured = $"per signal: {alone:0.000} us with no other poll waiting, {crowded:0.000} us with " +
                $"{others}; own poll answered in a median {Median(waits):0.00} ms; others checked {during.Min()} to " +
                $"{during.Max()} times in {window.Elapsed.TotalMilliseconds:0} ms";
            TestContext.Current.TestOutputHelper.WriteLine(measured);

            Assert.InRange(during.Min(), 1, mostAllowed);
            Assert.InRange(during.Max(), 1, mostAllowed);
            Assert.True(Median(waits) < 10,
                $"median {Median(waits):0.0} ms; all: {string.Join(", ", waits.Select(w => w.ToString("0.0")))}");
            // Looking through 1000 waiting requests costs microseconds; the bound allows for timer noise.
            Assert.True(crowded < Math.Max(5 * alone, 0.75), measured);

            foreach (Source other in sources)
                other.Ready = true;
            foreach (HttpResponseMessage response in await Task.WhenAll(waiting))
                response.Dispose();
        }

        /// <summary>
        /// An event added while the previous answer is still being sent finds no poll waiting. It goes out in the
        /// answer to the next poll, which is checked as soon as the server takes it up, after that send has ended.
        /// </summary>
        [Fact]
        public async Task EventAdded_WhileThePreviousResponseIsBeingSent_GoesOutWithTheNextPoll()
        {
            // Larger than the socket buffers, so the send cannot finish while the client is not reading.
            const int largeBody = 32 * 1024 * 1024;
            const string request = "POST /wake-sending HTTP/1.1\r\nHost: 127.0.0.1\r\n" +
                "Content-Type: application/llsd+xml\r\nContent-Length: 19\r\n\r\n<llsd><map/></llsd>";
            CancellationToken token = TestContext.Current.CancellationToken;
            int answers = 0;
            int checks = 0;
            int ready = 0;
            PollServiceEventArgs args = new(null, "/wake-sending",
                (_, _) =>
                {
                    Interlocked.Increment(ref checks);
                    return Volatile.Read(ref ready) != 0;
                },
                (_, _) =>
                {
                    Volatile.Write(ref ready, 0);
                    return new Hashtable
                    {
                        ["int_response_code"] = 200, ["content_type"] = "text/plain",
                        ["str_response_string"] = Interlocked.Increment(ref answers) % 2 == 1
                            ? new string('a', largeBody) : "second",
                    };
                },
                (_, _) => new Hashtable { ["int_response_code"] = 502 },
                null, UUID.Random(), 30000);
            m_server.AddPollServiceHTTPHandler(args);
            List<double> waits = new();

            for (int round = 0; round < 5; round++)
            {
                using TcpClient tcp = new() { ReceiveBufferSize = 8192 };
                await tcp.ConnectAsync(IPAddress.Loopback, (int)m_port, token);
                NetworkStream stream = tcp.GetStream();

                Volatile.Write(ref ready, 1);
                await stream.WriteAsync(Encoding.ASCII.GetBytes(request), token);
                byte[] buffer = new byte[65536];
                int received = await stream.ReadAsync(buffer, token);
                Assert.True(received > 0);

                // The answer has started and the client has stopped reading. Add the next event now, and send the
                // next poll on the same connection.
                int checksBefore = Volatile.Read(ref checks);
                Volatile.Write(ref ready, 1);
                args.Signal();
                await stream.WriteAsync(Encoding.ASCII.GetBytes(request), token);
                // A fixed window: nothing is checked while the previous answer is still being sent.
                await Task.Delay(250 + (round * 37 % 101), token);
                Assert.Equal(checksBefore, Volatile.Read(ref checks));

                // Read the rest of the first answer.
                string head = Encoding.ASCII.GetString(buffer, 0, received);
                int headerEnd = head.IndexOf("\r\n\r\n", StringComparison.Ordinal);
                Assert.True(headerEnd > 0, "headers not in the first read");
                long total = headerEnd + 4 + largeBody;
                long count = received;
                while (count < total)
                {
                    int read = await stream.ReadAsync(
                        buffer.AsMemory(0, (int)Math.Min(buffer.Length, total - count)), token);
                    Assert.True(read > 0, "connection closed during the first answer");
                    count += read;
                }

                Stopwatch watch = Stopwatch.StartNew();
                string second = "";
                while (!second.EndsWith("second", StringComparison.Ordinal))
                {
                    int read = await stream.ReadAsync(buffer, token).AsTask()
                        .WaitAsync(TimeSpan.FromSeconds(10), token);
                    Assert.True(read > 0, "connection closed before the second answer");
                    second += Encoding.ASCII.GetString(buffer, 0, read);
                }
                waits.Add(watch.Elapsed.TotalMilliseconds);
                Assert.StartsWith("HTTP/1.1 200", second);
            }

            string all = string.Join(", ", waits.Select(w => w.ToString("0.0")));
            TestContext.Current.TestOutputHelper.WriteLine($"second answer after the first was read: {all} ms");
            Assert.True(Median(waits) < PromptMedianMs, $"median {Median(waits):0.0} ms; all: {all}");
        }

        /// <summary>
        /// Idle polls are parked again after every periodic pass, so parking one must not allocate. The manager's
        /// park and pass steps are run here on one thread, so that only their own allocations are counted: the
        /// manager is not started, and its worker pool has no callback, so it takes no jobs.
        /// </summary>
        [Fact]
        public void IdlePolls_ParkedAgainEachPass_AllocateNothingMorePerPass()
        {
            const int polls = 1000;
            const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
            PollServiceRequestManager manager = new(false, 1, 1000);
            Type type = typeof(PollServiceRequestManager);
            using ObjectJobEngine noJobs = new(null, "NoJobs", 1000, 1);
            type.GetField("m_workerPool", hidden).SetValue(manager, noJobs);
            type.GetField("m_running", hidden).SetValue(manager, true);
            Action<PollServiceHttpRequest, int> park = type.GetMethod("ParkUnlessSignalled", hidden)
                .CreateDelegate<Action<PollServiceHttpRequest, int>>(manager);
            Action pass = type.GetMethod("RecheckParked", hidden).CreateDelegate<Action>(manager);

            PollServiceHttpRequest[] requests = Enumerable.Range(0, polls)
                .Select(i => new PollServiceHttpRequest(new Source($"/wake-alloc-{i}", 60000).Args, null))
                .ToArray();

            long BytesFor(int passes)
            {
                long before = GC.GetAllocatedBytesForCurrentThread();
                for (int p = 0; p < passes; p++)
                {
                    pass();
                    foreach (PollServiceHttpRequest request in requests)
                        park(request, 0);
                }
                return GC.GetAllocatedBytesForCurrentThread() - before;
            }

            foreach (PollServiceHttpRequest request in requests)
                park(request, 0);
            // Let the collections reach their working size.
            BytesFor(3);

            long ten = BytesFor(10);
            long twenty = BytesFor(20);

            string measured = $"allocated with {polls} idle polls: {ten} bytes over 10 passes, {twenty} over 20";
            TestContext.Current.TestOutputHelper.WriteLine(measured);
            // All of them are waiting: the steps measured above did park them.
            object waiting = type.GetField("m_parked", hidden).GetValue(manager);
            Assert.Equal(polls, ((IEnumerable)waiting).Cast<object>().Count());
            // Less than one byte for each time a poll is parked, so nothing is allocated per poll or per pass.
            Assert.True(ten < 1000 && twenty < 1000, measured);
        }

        [Fact]
        public async Task Poll_WithNoEvents_StillTimesOut()
        {
            Source source = new("/wake-timeout", 600);
            m_server.AddPollServiceHTTPHandler(source.Args);

            Stopwatch watch = Stopwatch.StartNew();
            Task<HttpResponseMessage> poll = Poll("/wake-timeout");
            await WaitFor(() => Volatile.Read(ref source.Checks) > 0);
            // A signal with nothing to send must not answer the poll.
            source.Args.Signal();
            using HttpResponseMessage response = await poll;

            Assert.Equal(HttpStatusCode.BadGateway, response.StatusCode);
            Assert.True(watch.ElapsedMilliseconds >= 580, $"answered after {watch.ElapsedMilliseconds} ms");
            Assert.True(watch.ElapsedMilliseconds < 3000, $"answered after {watch.ElapsedMilliseconds} ms");
        }

        [Fact]
        public async Task WaitingPoll_WithNoEvents_IsCheckedOnlyPeriodically()
        {
            Source source = new("/wake-idle", 15000);
            m_server.AddPollServiceHTTPHandler(source.Args);
            Task<HttpResponseMessage> poll = Poll("/wake-idle");
            await WaitFor(() => Volatile.Read(ref source.Checks) > 0);

            // Fixed windows: these show that extra checks do not happen.
            int start = Volatile.Read(ref source.Checks);
            Stopwatch watch = Stopwatch.StartNew();
            await Task.Delay(1000, TestContext.Current.CancellationToken);
            int idle = Volatile.Read(ref source.Checks) - start;
            double periods = watch.Elapsed.TotalMilliseconds / 100;
            TestContext.Current.TestOutputHelper.WriteLine($"idle checks: {idle} in {periods * 100:0} ms");
            // At most about two per recheck period: a busy loop would be thousands.
            Assert.InRange(idle, 1, (int)(2 * periods) + 2);

            // One signal with nothing to send costs at most one extra check and starts no loop.
            start = Volatile.Read(ref source.Checks);
            watch.Restart();
            source.Args.Signal();
            await Task.Delay(1000, TestContext.Current.CancellationToken);
            int afterSignal = Volatile.Read(ref source.Checks) - start;
            periods = watch.Elapsed.TotalMilliseconds / 100;
            TestContext.Current.TestOutputHelper.WriteLine($"after a signal: {afterSignal} in {periods * 100:0} ms");
            Assert.InRange(afterSignal, 1, (int)(2 * periods) + 3);

            source.Ready = true;
            using HttpResponseMessage response = await poll;
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        }

        [Fact]
        public async Task ServerStop_WithAWaitingPoll_AnswersServiceUnavailable()
        {
            Source source = new("/wake-stop", 15000);
            m_server.AddPollServiceHTTPHandler(source.Args);
            Task<HttpResponseMessage> poll = Poll("/wake-stop");
            await WaitFor(() => Volatile.Read(ref source.Checks) > 1);

            BaseHttpServer.m_pollServiceManager.Stop();
            using HttpResponseMessage response = await poll;

            Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
            // A late signal after shutdown does nothing.
            int checks = Volatile.Read(ref source.Checks);
            source.Args.Signal();
            Assert.Equal(checks, Volatile.Read(ref source.Checks));
        }
    }
}
