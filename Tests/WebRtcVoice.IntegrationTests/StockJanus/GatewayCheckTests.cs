/* Copyright (c) 2026 Legion Builds
 *
 * This Source Code Form is subject to the terms of the Mozilla Public
 * License, v. 2.0. If a copy of the MPL was not distributed with this
 * file, You can obtain one at https://mozilla.org/MPL/2.0/.
 */

/*
 * The check the integration tests make before they use a gateway. These tests need no gateway: a small HTTP server in
 * this process stands in for one, so they run in every run.
 */

using System;
using System.Collections.Concurrent;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using OpenSim.Tests.Common;
using osWebRtcVoice.Tests.StockJanus;

namespace osWebRtcVoice.Tests
{
    public class GatewayCheckTests
    {
        private const string Secret = "the-secret";

        /// <summary>
        /// Answers as a Janus gateway that has the AudioBridge plugin and an API secret, or with fixed text. A command it
        /// does not know, or one sent to the wrong address, is an error, as on a real one.
        /// </summary>
        private sealed class FakeGateway : IDisposable
        {
            private readonly HttpListener _listener;
            private readonly string _fixedAnswer;
            private int _nextSession = 7;
            public string Url { get; }
            /// <summary>What destroy is answered with, instead of closing the session.</summary>
            public string DestroyAnswer;
            /// <summary>What attach is answered with, instead of the right answer; empty for nothing, and the
            /// connection is dropped.</summary>
            public string AttachAnswer;
            /// <summary>So many requests get a proxy's 503 first.</summary>
            public int Unavailable;
            public readonly ConcurrentDictionary<string, bool> OpenSessions = new();
            /// <summary>A request offered to use its connection again.</summary>
            public volatile bool SharedConnection;

            public FakeGateway(string fixedAnswer = null, int port = 0)
            {
                _fixedAnswer = fixedAnswer;
                (_listener, string address) = LoopbackHttp.Start("janus/", port);
                Url = address.TrimEnd('/');
                _ = Task.Run(Serve);
            }

            private async Task Serve()
            {
                try
                {
                    while (true)
                    {
                        HttpListenerContext c = await _listener.GetContextAsync();
                        SharedConnection |= c.Request.KeepAlive;
                        using var reader = new StreamReader(c.Request.InputStream);
                        if (Unavailable > 0)
                        {
                            Unavailable--;
                            c.Response.StatusCode = 503;
                            c.Response.Close();
                            continue;
                        }
                        string answer = _fixedAnswer ?? Answer(c.Request, await reader.ReadToEndAsync());
                        if (answer.Length == 0)
                        {
                            c.Response.Abort();
                            continue;
                        }
                        await c.Response.OutputStream.WriteAsync(Encoding.UTF8.GetBytes(answer));
                        c.Response.Close();
                    }
                }
                catch (Exception e) when (e is HttpListenerException or ObjectDisposedException) { }
            }

            private static string Error(int code, string reason)
                => $$$"""{"janus":"error","error":{"code":{{{code}}},"reason":"{{{reason}}}"}}""";

            private string Answer(HttpListenerRequest http, string body)
            {
                if (http.HttpMethod != "POST")
                    return Error(450, "Use POST for this endpoint");
                JsonNode request = JsonNode.Parse(body);
                if (request["apisecret"]?.ToString() != Secret)
                    return Error(403, "Unauthorized request (wrong or missing secret/token)");

                string command = request["janus"]?.ToString();
                string path = http.Url.AbsolutePath;
                if (path == "/janus")
                {
                    if (command != "create")
                        return Error(457, $"Unhandled request '{command}' at this path");
                    int id = Interlocked.Increment(ref _nextSession);
                    OpenSessions[$"/janus/{id}"] = true;
                    return $$$"""{"janus":"success","data":{"id":{{{id}}}}}""";
                }
                if (!OpenSessions.ContainsKey(path))
                    return Error(458, $"No such session {path}");
                switch (command)
                {
                    case "attach":
                        if (AttachAnswer is not null)
                            return AttachAnswer;
                        string plugin = request["plugin"]?.ToString();
                        return plugin == "janus.plugin.audiobridge" ? """{"janus":"success","data":{"id":99}}"""
                            : Error(460, $"No such plugin '{plugin}'");
                    case "destroy":
                        if (DestroyAnswer is not null)
                            return DestroyAnswer;
                        OpenSessions.TryRemove(path, out _);
                        return """{"janus":"success"}""";
                    default:
                        return Error(457, $"Unknown request '{command}'");
                }
            }

            public void Dispose() => _listener.Close();
        }

        private static string Problem(string url, string secret = Secret, string plugin = "janus.plugin.audiobridge",
            int startupSeconds = 0, Action onRetry = null)
            => StockJanusEnvironment.FindGatewayProblem(url, secret, plugin, TimeSpan.FromSeconds(20),
                TimeSpan.FromSeconds(startupSeconds), onRetry);

        /// <summary>An address that refuses connections: a port this process holds and does not listen on.</summary>
        private static Socket HoldPort(out int port)
        {
            var held = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
            held.Bind(new IPEndPoint(IPAddress.Loopback, 0));
            port = ((IPEndPoint)held.LocalEndPoint).Port;
            return held;
        }

        // The check blocks; the test's own thread stays free for its timeout.
        private static Task<string> Check(Func<string> problem, CancellationToken token) => Task.Run(problem, token);

        [Fact(Timeout = 60000)]
        public async Task AGatewayThatCanBeUsed_IsNoProblem_AndNoSessionIsLeftOnIt()
        {
            using var gateway = new FakeGateway();
            Assert.Null(await Check(() => Problem(gateway.Url), TestContext.Current.CancellationToken));
            Assert.Empty(gateway.OpenSessions);
            Assert.Null(await Check(() => Problem(gateway.Url + "/"), TestContext.Current.CancellationToken));
        }

        [Fact(Timeout = 60000)]
        public async Task AGatewayThatIsStillStarting_IsWaitedFor()
        {
            // The gateway starts only once the check has been refused. Another process may take the port in between; then again.
            for (int attempt = 1; ; attempt++)
            {
                Socket held = HoldPort(out int port);
                FakeGateway gateway = null;
                bool taken = false;
                string problem = await Check(() => Problem($"http://127.0.0.1:{port}/janus", startupSeconds: 40, onRetry: () =>
                {
                    if (gateway is not null || taken) return;
                    held.Dispose();
                    try { gateway = new FakeGateway(port: port); }
                    catch (HttpListenerException) { taken = true; }
                }), TestContext.Current.CancellationToken);
                held.Dispose();
                gateway?.Dispose();
                if (taken && attempt < 3) continue;
                Assert.NotNull(gateway);
                Assert.Null(problem);
                Assert.Empty(gateway.OpenSessions);
                return;
            }
        }

        [Fact(Timeout = 60000)]
        public async Task AProxyThatSaysTheGatewayIsNotUp_IsWaitedFor()
        {
            using var gateway = new FakeGateway { Unavailable = 2 };
            int retries = 0;
            Assert.Null(await Check(() => Problem(gateway.Url, startupSeconds: 40, onRetry: () => retries++), TestContext.Current.CancellationToken));
            Assert.Equal(2, retries);
        }

        [Theory(Timeout = 60000)]
        [InlineData("", "did not answer when janus.plugin.audiobridge was attached")]
        [InlineData("<html>", "did not answer when janus.plugin.audiobridge was attached")]
        [InlineData("""{"janus":"success"}""", "gave no handle")]
        [InlineData("""{"janus":"success","data":{"id":""}}""", "gave no handle")]
        [InlineData("""{"janus":"success","data":{"id":{}}}""", "gave no handle")]
        [InlineData("""{"janus":"success","data":{"id":0}}""", "gave no handle")]
        public async Task ABadAnswerToAttach_IsReported_AndTheSessionIsClosed(string answer, string problem)
        {
            using var gateway = new FakeGateway { AttachAnswer = answer };
            int retries = 0;
            string found = await Check(() => Problem(gateway.Url, startupSeconds: 40, onRetry: () => retries++), TestContext.Current.CancellationToken);
            Assert.Contains(problem, found);
            Assert.True(gateway.OpenSessions.IsEmpty, "a session was left open: " + found);
            Assert.False(gateway.SharedConnection, "the session is closed on the connection that attach may have lost");
            Assert.Equal(0, retries);
        }

        [Theory(Timeout = 60000)]
        [InlineData("""{"janus":"error","error":{"code":490,"reason":"it will not go"}}""", "it will not go")]
        [InlineData("{}", "{}")]
        [InlineData("[]", "{}")]
        public async Task ASessionThatCannotBeClosed_IsReported(string answer, string reason)
        {
            using var gateway = new FakeGateway { DestroyAnswer = answer };
            Assert.Contains("did not close a session: " + reason,
                await Check(() => Problem(gateway.Url), TestContext.Current.CancellationToken));
        }

        [Fact(Timeout = 60000)]
        public async Task ASessionWithoutANumber_IsReported()
        {
            using var gateway = new FakeGateway("""{"janus":"success","data":{"id":"seven"}}""");
            Assert.Contains("gave no number for it", await Check(() => Problem(gateway.Url), TestContext.Current.CancellationToken));
        }

        [Fact(Timeout = 60000)]
        public async Task NothingListening_SaysWhichVariableNamesIt_AndHowToSkip()
        {
            using Socket held = HoldPort(out int port);
            string url = $"http://127.0.0.1:{port}/janus";
            string problem = await Check(() => Problem(url), TestContext.Current.CancellationToken);
            Assert.Contains($"{StockJanusEnvironment.UrlVariable} is {url}, but no Janus gateway answers there", problem);
            Assert.Contains($"unset {StockJanusEnvironment.UrlVariable} to skip", problem);
        }

        [Fact(Timeout = 60000)]
        public async Task AGatewayWithoutThePlugin_NamesThePlugin()
        {
            using var gateway = new FakeGateway();
            string problem = await Check(() => Problem(gateway.Url, plugin: "janus.plugin.slvoice"), TestContext.Current.CancellationToken);
            Assert.Contains("did not attach janus.plugin.slvoice: No such plugin 'janus.plugin.slvoice'", problem);
            Assert.Empty(gateway.OpenSessions);
        }

        [Fact(Timeout = 60000)]
        public async Task AWrongApiSecret_GivesTheGatewaysReason()
        {
            using var gateway = new FakeGateway();
            string problem = await Check(() => Problem(gateway.Url, secret: "another"), TestContext.Current.CancellationToken);
            Assert.Contains("refused a session: Unauthorized request", problem);
        }

        [Theory(Timeout = 60000)]
        [InlineData("<html>hello</html>")]
        [InlineData("""{"status":"ok"}""")]
        [InlineData("[]")]
        public async Task AnotherWebServer_IsNotAGateway(string answer)
        {
            using var gateway = new FakeGateway(answer);
            Assert.Contains("is not a Janus gateway's API", await Check(() => Problem(gateway.Url), TestContext.Current.CancellationToken));
        }

        [Fact(Timeout = 60000)]
        public async Task AnAddressThatIsNotAUrl_IsReported_NotThrown()
            => Assert.Contains("no Janus gateway answers there", await Check(() => Problem("localhost"), TestContext.Current.CancellationToken));
    }
}
