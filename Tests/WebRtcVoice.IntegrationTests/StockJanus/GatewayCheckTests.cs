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
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using osWebRtcVoice.Tests.StockJanus;

namespace osWebRtcVoice.Tests
{
    public class GatewayCheckTests
    {
        private const string Secret = "the-secret";

        private static int FreePort()
        {
            using var probe = new TcpListener(IPAddress.Loopback, 0);
            probe.Start();
            return ((IPEndPoint)probe.LocalEndpoint).Port;
        }

        /// <summary>Answers as a Janus gateway that has the AudioBridge plugin and an API secret, or with fixed text.</summary>
        private sealed class FakeGateway : IDisposable
        {
            private readonly HttpListener _listener = new();
            private readonly string _fixedAnswer;
            public string Url { get; }
            public int OpenSessions;

            public FakeGateway(string fixedAnswer = null)
            {
                _fixedAnswer = fixedAnswer;
                Url = $"http://localhost:{FreePort()}/janus";
                _listener.Prefixes.Add(Url + "/");
                _listener.Start();
                _ = Task.Run(Serve);
            }

            private async Task Serve()
            {
                try
                {
                    while (true)
                    {
                        HttpListenerContext c = await _listener.GetContextAsync();
                        using var reader = new StreamReader(c.Request.InputStream);
                        byte[] answer = Encoding.UTF8.GetBytes(_fixedAnswer ?? Answer(c.Request.HttpMethod, await reader.ReadToEndAsync()));
                        await c.Response.OutputStream.WriteAsync(answer);
                        c.Response.Close();
                    }
                }
                catch (Exception e) when (e is HttpListenerException or ObjectDisposedException) { }
            }

            private string Answer(string method, string body)
            {
                if (method == "GET")
                    return """{"janus":"server_info","plugins":{"janus.plugin.audiobridge":{"version":10}}}""";
                JsonNode request = JsonNode.Parse(body);
                if (request["apisecret"]?.ToString() != Secret)
                    return """{"janus":"error","error":{"code":403,"reason":"Unauthorized request (wrong or missing secret/token)"}}""";
                OpenSessions += request["janus"].ToString() == "create" ? 1 : -1;
                return """{"janus":"success","data":{"id":7}}""";
            }

            public void Dispose() => _listener.Close();
        }

        private static string Problem(string url, string secret = Secret, string plugin = "janus.plugin.audiobridge")
            => StockJanusEnvironment.FindGatewayProblem(url, secret, plugin, TimeSpan.FromSeconds(20));

        // The check blocks; the test's own thread stays free for its timeout.
        private static Task<string> Check(Func<string> problem, CancellationToken token) => Task.Run(problem, token);

        [Fact(Timeout = 60000)]
        public async Task AGatewayThatCanBeUsed_IsNoProblem_AndNoSessionIsLeftOnIt()
        {
            using var gateway = new FakeGateway();
            Assert.Null(await Check(() => Problem(gateway.Url), TestContext.Current.CancellationToken));
            Assert.Equal(0, gateway.OpenSessions);
        }

        [Fact(Timeout = 60000)]
        public async Task NothingListening_SaysWhichVariableNamesIt_AndHowToSkip()
        {
            string url = $"http://localhost:{FreePort()}/janus";
            string problem = await Check(() => Problem(url), TestContext.Current.CancellationToken);
            Assert.Contains($"{StockJanusEnvironment.UrlVariable} is {url}, but no Janus gateway answers there", problem);
            Assert.Contains($"unset {StockJanusEnvironment.UrlVariable} to skip", problem);
        }

        [Fact(Timeout = 60000)]
        public async Task AGatewayWithoutThePlugin_NamesThePlugin()
        {
            using var gateway = new FakeGateway();
            string problem = await Check(() => Problem(gateway.Url, plugin: "janus.plugin.slvoice"), TestContext.Current.CancellationToken);
            Assert.Contains("does not have janus.plugin.slvoice loaded (it has janus.plugin.audiobridge)", problem);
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
