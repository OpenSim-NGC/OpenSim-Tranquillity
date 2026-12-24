/* Copyright (c) 2026 Legion Builds
 *
 * This Source Code Form is subject to the terms of the Mozilla Public
 * License, v. 2.0. If a copy of the MPL was not distributed with this
 * file, You can obtain one at https://mozilla.org/MPL/2.0/.
 */

/*
 * Support for the opt-in Janus integration tests: the environment they read, a real WebRTC peer (aiortc,
 * driven through aiortc_peer.py) and a small Janus API client that checks what the gateway itself holds.
 *
 * The integration tests run only when WEBRTC_JANUS_TEST_URL names a Janus endpoint; without it every one of
 * them is skipped, so a normal test run is unchanged. When it names one that does not answer, lacks the plugin or
 * refuses the API secret, they fail and say so. Point them at a scratch gateway, never a grid's.
 *
 *   WEBRTC_JANUS_TEST_URL           the gateway API, e.g. http://localhost:8088/janus   (required)
 *   WEBRTC_JANUS_TEST_API_SECRET    its api_secret
 *   WEBRTC_JANUS_TEST_ADMIN_URL     its admin API, e.g. http://localhost:7088/admin
 *   WEBRTC_JANUS_TEST_ADMIN_SECRET  its admin_secret
 *   WEBRTC_JANUS_TEST_PLUGIN        the plugin to drive (default janus.plugin.audiobridge)
 *   WEBRTC_JANUS_TEST_PYTHON        a Python interpreter that has aiortc installed (needed by the tests with a peer)
 *   WEBRTC_JANUS_TEST_CONTAINER     the Docker container running the gateway (needed by the restart test, which
 *                                   runs `docker restart` on it)
 *   WEBRTC_JANUS_TEST_GRACE_SECONDS how long to wait for an emptied room to disappear (default 70)
 */

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Reflection;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;
using Nini.Config;
using Xunit;
using Xunit.v3;

namespace osWebRtcVoice.Tests.StockJanus
{
    /// <summary>Which Janus plugin a test needs the run to be driving.</summary>
    public enum JanusPluginKind
    {
        /// <summary>Either: the test says what must hold on both, so a failure on one is a fault.</summary>
        Any,
        /// <summary>Janus's stock AudioBridge only: the test is about something the mixer does not do or does otherwise.</summary>
        Stock,
        /// <summary>The slvoice mixer only: the test is about a feature the stock plugin does not have.</summary>
        Mixer,
    }

    /// <summary>
    /// Declares the plugin an opt-in test needs. When the run is configured for a gateway (WEBRTC_JANUS_TEST_URL) driving
    /// the other plugin, the test is skipped with the reason, so a pass or a skip in a run always says why. Without a
    /// gateway the attribute does nothing and the fixture's own opt-in skip applies.
    /// </summary>
    [AttributeUsage(AttributeTargets.Class | AttributeTargets.Method, AllowMultiple = false)]
    public sealed class NeedsPluginAttribute : BeforeAfterTestAttribute
    {
        public JanusPluginKind Needs { get; }

        public NeedsPluginAttribute(JanusPluginKind needs) { Needs = needs; }

        public string GetSkipReason()
        {
            if (!StockJanusEnvironment.Configured)
                return null;
            bool fits = Needs switch
            {
                JanusPluginKind.Stock => StockJanusEnvironment.IsStockPlugin,
                JanusPluginKind.Mixer => StockJanusEnvironment.IsMixerPlugin,
                _ => true,
            };
            if (fits)
                return null;
            return $"needs the {(Needs == JanusPluginKind.Stock ? "stock AudioBridge" : "slvoice mixer")} plugin; this run drives {StockJanusEnvironment.PluginName}";
        }

        public override void Before(MethodInfo methodUnderTest, IXunitTest test)
        {
            if (GetSkipReason() is { } reason)
                Assert.Skip(reason);
        }
    }

    public static class StockJanusEnvironment
    {
        public const string UrlVariable = "WEBRTC_JANUS_TEST_URL";

        public static string Get(string name) => Environment.GetEnvironmentVariable(name);

        public static bool Configured => !string.IsNullOrEmpty(Get(UrlVariable));

        // Without a slash at the end: the service puts one between this and the session id
        public static string Url => Get(UrlVariable)?.TrimEnd('/');
        public static string ApiSecret => Get("WEBRTC_JANUS_TEST_API_SECRET") ?? string.Empty;
        public static string AdminUrl => Get("WEBRTC_JANUS_TEST_ADMIN_URL")?.TrimEnd('/') ?? string.Empty;
        public static string AdminSecret => Get("WEBRTC_JANUS_TEST_ADMIN_SECRET") ?? string.Empty;
        public static string PluginName => Get("WEBRTC_JANUS_TEST_PLUGIN") ?? "janus.plugin.audiobridge";
        /// <summary>True when the run drives Janus's stock AudioBridge plugin.</summary>
        public static bool IsStockPlugin => PluginName == "janus.plugin.audiobridge";

        /// <summary>True when the run drives the slvoice mixer.</summary>
        public static bool IsMixerPlugin => PluginName == "janus.plugin.slvoice";

        public static string Python => Get("WEBRTC_JANUS_TEST_PYTHON");
        public static string Container => Get("WEBRTC_JANUS_TEST_CONTAINER");

        public static int GraceSeconds =>
            int.TryParse(Get("WEBRTC_JANUS_TEST_GRACE_SECONDS"), out int g) && g > 0 ? g : 70;

        /// <summary>Skips the calling fixture unless a Janus endpoint is named. One that is named but cannot be used
        /// fails the fixture: the run asked for these tests, so a skip would hide that they did not run.</summary>
        public static void IgnoreUnlessConfigured(JanusPluginKind needs = JanusPluginKind.Any)
        {
            if (GetConfigurationSkipReason(needs) is { } reason)
                Assert.Skip(reason);
            if (s_gatewayProblem.Value is { } problem)
                Assert.Fail(problem);
        }

        // Asked once for the whole run, so a gateway that is down costs one timeout and not one for each test.
        private static readonly Lazy<string> s_gatewayProblem =
            new(() => FindGatewayProblem(Url, ApiSecret, PluginName, TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(15)));

        /// <summary>Why the tests cannot use the gateway at <paramref name="url"/>, or null when they can: as the voice
        /// service does, this opens a session with the API secret and attaches the plugin. It then closes the session.</summary>
        /// <param name="timeout">For each request.</param>
        /// <param name="startup">How long to keep trying while nothing accepts a connection: the gateway may have been
        /// started a moment ago. The same while a proxy in front of it says so (502, 503, 504).</param>
        /// <param name="onRetry">Called after each such attempt.</param>
        public static string FindGatewayProblem(string url, string apiSecret, string plugin, TimeSpan timeout, TimeSpan startup,
            Action onRetry = null)
        {
            string advice = $" Start the gateway or correct the WEBRTC_JANUS_TEST_* variables; unset {UrlVariable} to skip these tests.";
            string api = url.TrimEnd('/');
            var waited = Stopwatch.StartNew();
            while (true)
            {
                try
                {
                    return TryGateway(url, api, apiSecret, plugin, timeout) is { } problem ? problem + advice : null;
                }
                catch (GatewayNotUpException) when (waited.Elapsed < startup)
                {
                    onRetry?.Invoke();
                    Thread.Sleep(250);
                }
                catch (Exception e) when (e is HttpRequestException or OperationCanceledException or UriFormatException or InvalidOperationException)
                {
                    return $"{UrlVariable} is {url}, but no Janus gateway answers there ({e.Message}).{advice}";
                }
                catch (System.Text.Json.JsonException)
                {
                    return $"{UrlVariable} is {url}, but what answers there is not a Janus gateway's API.{advice}";
                }
            }
        }

        /// <summary>Nothing accepted the first request, so there is no session yet and it can be sent again.</summary>
        private sealed class GatewayNotUpException(HttpRequestException e) : HttpRequestException(e.Message, e);

        private static bool SaysNotUp(HttpRequestException e) => e.HttpRequestError == HttpRequestError.ConnectionError
            || e.StatusCode is HttpStatusCode.BadGateway or HttpStatusCode.ServiceUnavailable or HttpStatusCode.GatewayTimeout;

        private static string TryGateway(string url, string api, string apiSecret, string plugin, TimeSpan timeout)
        {
            // A connection for each request: the session has to be closed also when the gateway dropped the one before
            using var http = new HttpClient { Timeout = timeout };
            http.DefaultRequestHeaders.ConnectionClose = true;
            JsonObject Ask(string where, string command, string pluginName = null)
            {
                var body = new JsonObject { ["janus"] = command };
                if (pluginName is not null) body["plugin"] = pluginName;
                return ReadJson(http, Command(where, body, apiSecret));
            }
            static bool Succeeded(JsonObject answer) => answer["janus"]?.ToString() == "success";
            static string Reason(JsonObject answer) => (answer["error"]?["reason"] ?? answer["janus"])?.ToString() ?? answer.ToJsonString();
            // Session and handle are numbers, which the service reads as such
            static bool HasId(JsonObject answer, out long id)
            {
                id = 0;
                return (answer["data"] as JsonObject)?["id"] is JsonValue v && v.TryGetValue(out id) && id > 0;
            }

            JsonObject created;
            try { created = Ask(api, "create"); }
            catch (HttpRequestException e) when (SaysNotUp(e)) { throw new GatewayNotUpException(e); }
            if (created["janus"] is null)
                return $"{UrlVariable} is {url}, but what answers there is not a Janus gateway's API.";
            if (!Succeeded(created))
                return $"The Janus gateway at {url} refused a session: {Reason(created)}.";
            if (!HasId(created, out long id))
                return $"The Janus gateway at {url} opened a session but gave no number for it.";

            // From here on the session is closed whatever happens
            string session = $"{api}/{id}";
            string problem = null;
            try
            {
                JsonObject attached = Ask(session, "attach", plugin);
                if (!Succeeded(attached))
                    problem = $"The Janus gateway at {url} did not attach {plugin}: {Reason(attached)}.";
                else if (!HasId(attached, out _))
                    problem = $"The Janus gateway at {url} attached {plugin} but gave no handle.";
            }
            catch (Exception e) when (IsBadAnswer(e))
            {
                problem = $"The Janus gateway at {url} did not answer when {plugin} was attached ({e.Message}).";
            }
            string unclosed = null;
            try
            {
                JsonObject destroyed = Ask(session, "destroy");
                if (!Succeeded(destroyed))
                    unclosed = Reason(destroyed);
            }
            catch (Exception e) when (IsBadAnswer(e))
            {
                unclosed = e.Message;
            }
            if (unclosed is not null)
                problem = (problem is null ? "" : problem + " ") + $"The Janus gateway at {url} did not close a session: {unclosed}.";
            return problem;
        }

        private static bool IsBadAnswer(Exception e)
            => e is HttpRequestException or OperationCanceledException or IOException or InvalidOperationException or System.Text.Json.JsonException;

        private static HttpRequestMessage Command(string url, JsonObject body, string apiSecret)
        {
            body["transaction"] = Guid.NewGuid().ToString("N");
            if (apiSecret.Length > 0) body["apisecret"] = apiSecret;
            return new HttpRequestMessage(HttpMethod.Post, url)
            {
                Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json"),
            };
        }

        private static JsonObject ReadJson(HttpClient http, HttpRequestMessage request)
        {
            using (request)
            using (HttpResponseMessage response = http.Send(request))
            using (var reader = new StreamReader(response.Content.ReadAsStream()))
            {
                if ((int)response.StatusCode >= 500)
                    response.EnsureSuccessStatusCode();
                return JsonNode.Parse(reader.ReadToEnd()) as JsonObject ?? new JsonObject();
            }
        }

        public static string GetConfigurationSkipReason(JanusPluginKind needs) =>
            !Configured ? $"{UrlVariable} is not set: the Janus integration tests are opt-in" :
                new NeedsPluginAttribute(needs).GetSkipReason();

        /// <summary>Skips the calling test unless a Python with aiortc is named.</summary>
        public static void IgnoreUnlessPeerAvailable()
        {
            if (string.IsNullOrEmpty(Python))
                Assert.Skip("WEBRTC_JANUS_TEST_PYTHON is not set: this test needs a real WebRTC peer (aiortc)");
        }

        /// <summary>Skips the calling test unless the plugin under test is the stock AudioBridge.</summary>
        public static void IgnoreUnlessAudioBridge()
        {
            if (PluginName != "janus.plugin.audiobridge")
                Assert.Skip("this test is about the stock AudioBridge plugin");
        }

        public static void IgnoreUnlessRestartable()
        {
            if (string.IsNullOrEmpty(Container))
                Assert.Skip("WEBRTC_JANUS_TEST_CONTAINER is not set: this test restarts the gateway's container");
        }

        /// <summary>Fills the [WebRtcVoice] and [JanusWebRtcVoice] sections the service and region module read.
        /// The caller adds its own feature switches through <paramref name="tweak"/>.</summary>
        public static IConfigSource MakeConfig(Action<IConfig, IConfig> tweak = null)
        {
            var source = new IniConfigSource();
            IConfig voice = source.AddConfig("WebRtcVoice");
            voice.Set("Enabled", "true");
            voice.Set("SpatialVoiceService", "WebRtcJanusService.dll:WebRtcJanusService");
            voice.Set("NonSpatialVoiceService", "WebRtcJanusService.dll:WebRtcJanusService");
            IConfig janus = source.AddConfig("JanusWebRtcVoice");
            janus.Set("JanusGatewayURI", Url);
            janus.Set("APIToken", ApiSecret.Length > 0 ? ApiSecret : "unused");
            janus.Set("JanusGatewayAdminURI", AdminUrl.Length > 0 ? AdminUrl : Url);
            janus.Set("AdminAPIToken", AdminSecret.Length > 0 ? AdminSecret : "unused");
            janus.Set("PluginName", PluginName);
            tweak?.Invoke(voice, janus);
            return source;
        }

        public static string PeerScriptPath => Path.Combine(AppContext.BaseDirectory, "StockJanus", "aiortc_peer.py");
    }

    /// <summary>One level measurement a peer made of the audio it received.</summary>
    public sealed class Measurement
    {
        public int Frames;
        public double Rms;
        public double TotalPower;
        public Dictionary<double, double> Power = new();

        /// <summary>Share of the received signal power that sits at <paramref name="hz"/> (1.0 is a pure tone).</summary>
        public double Share(double hz) => TotalPower > 0 ? Power[hz] / TotalPower : 0;

        /// <summary>The median over several windows of the share of the signal power at <paramref name="hz"/>.</summary>
        public static double MedianShare(IReadOnlyList<Measurement> windows, double hz)
        {
            double[] v = windows.Select(w => w.Share(hz)).OrderBy(x => x).ToArray();
            return v.Length == 0 ? 0 : v[v.Length / 2];
        }

        public static double MedianRms(IReadOnlyList<Measurement> windows)
        {
            double[] v = windows.Select(w => w.Rms).OrderBy(x => x).ToArray();
            return v.Length == 0 ? 0 : v[v.Length / 2];
        }

        public static string Describe(IReadOnlyList<Measurement> windows, params double[] freqs) =>
            $"{windows.Count} windows, median rms {MedianRms(windows):F4}, median share " +
            string.Join(" ", freqs.Select(f => $"{f:F0}Hz={MedianShare(windows, f):P0}"));

        public override string ToString() =>
            $"frames={Frames} rms={Rms:F4} " + string.Join(" ", Power.Select(p => $"{p.Key:F0}Hz={Share(p.Key):P1}"));
    }

    /// <summary>A real WebRTC peer: a child process running aiortc_peer.py. It makes the SDP offer a viewer would,
    /// applies the service's answer, and measures the audio it receives.</summary>
    public sealed class AiortcPeer : IDisposable
    {
        private readonly Process _process;
        private readonly Channel<JsonObject> _events = Channel.CreateUnbounded<JsonObject>();
        private readonly StringBuilder _stderr = new();

        public string Offer { get; private set; }
        private volatile string _connectionState = "new";
        /// <summary>As the peer last reported it, or <see cref="Ended"/> when its process can report no more.</summary>
        public string ConnectionState => _connectionState;
        public const string Ended = "ended";

        private AiortcPeer(Process p) { _process = p; }

        public static async Task<AiortcPeer> StartAsync(double toneHz = 0)
        {
            StockJanusEnvironment.IgnoreUnlessPeerAvailable();
            var psi = new ProcessStartInfo(StockJanusEnvironment.Python)
            {
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
            };
            psi.ArgumentList.Add("-I");
            psi.ArgumentList.Add(StockJanusEnvironment.PeerScriptPath);
            psi.ArgumentList.Add("--tone");
            psi.ArgumentList.Add(toneHz.ToString(System.Globalization.CultureInfo.InvariantCulture));
            var peer = new AiortcPeer(Process.Start(psi));
            peer._process.ErrorDataReceived += (_, e) => { if (e.Data is not null) lock (peer._stderr) peer._stderr.AppendLine(e.Data); };
            peer._process.BeginErrorReadLine();
            _ = Task.Run(peer.ReadLoop);
            JsonObject offer = await peer.NextAsync("offer", TimeSpan.FromSeconds(30));
            peer.Offer = offer["sdp"].GetValue<string>();
            return peer;
        }

        private async Task ReadLoop()
        {
            try
            {
                string line;
                while ((line = await _process.StandardOutput.ReadLineAsync()) is not null)
                {
                    JsonObject o = JsonNode.Parse(line) as JsonObject;
                    if (o is null) continue;
                    if (o["event"]?.GetValue<string>() == "state")
                        _connectionState = o["connection"].GetValue<string>();
                    await _events.Writer.WriteAsync(o);
                }
            }
            catch (Exception) { }
            finally
            {
                _connectionState = Ended;
                _events.Writer.TryComplete();
            }
        }

        private async Task<JsonObject> NextAsync(string name, TimeSpan timeout)
        {
            using var cts = new System.Threading.CancellationTokenSource(timeout);
            try
            {
                while (await _events.Reader.WaitToReadAsync(cts.Token))
                {
                    while (_events.Reader.TryRead(out JsonObject o))
                    {
                        string ev = o["event"].GetValue<string>();
                        if (ev == name) return o;
                        if (ev == "error") throw new InvalidOperationException("peer: " + o["message"]);
                    }
                }
            }
            catch (OperationCanceledException) { }
            string err;
            lock (_stderr) err = _stderr.ToString();
            throw new TimeoutException($"peer sent no '{name}' event within {timeout.TotalSeconds:F0}s. stderr: {err}");
        }

        private void Send(JsonObject o)
        {
            _process.StandardInput.WriteLine(o.ToJsonString());
            _process.StandardInput.Flush();
        }

        public void Answer(string sdp) => Send(new JsonObject { ["cmd"] = "answer", ["sdp"] = sdp });

        public async Task WaitConnectedAsync(TimeSpan timeout)
        {
            DateTime until = DateTime.UtcNow + timeout;
            while (ConnectionState != "connected")
            {
                if (DateTime.UtcNow > until || ConnectionState == Ended)
                    throw new TimeoutException($"peer connection state '{ConnectionState}' within {timeout.TotalSeconds:F0}s");
                try { await NextAsync("state", TimeSpan.FromSeconds(1)); } catch (TimeoutException) { }
            }
        }

        public async Task<Measurement> MeasureAsync(double seconds, params double[] freqs)
        {
            Send(new JsonObject
            {
                ["cmd"] = "measure",
                ["seconds"] = seconds,
                ["freqs"] = new JsonArray(freqs.Select(f => (JsonNode)JsonValue.Create(f)).ToArray()),
            });
            JsonObject m = await NextAsync("measure", TimeSpan.FromSeconds(seconds + 30));
            var result = new Measurement
            {
                Frames = m["frames"].GetValue<int>(),
                Rms = m["rms"].GetValue<double>(),
                TotalPower = m["total_power"].GetValue<double>(),
            };
            foreach (double f in freqs)
                result.Power[f] = m["power"][f.ToString(System.Globalization.CultureInfo.InvariantCulture)].GetValue<double>();
            return result;
        }

        /// <summary>Several short measurements in a row. A sender that hiccups corrupts one window, not the verdict:
        /// judge the median window, not the whole span.</summary>
        public async Task<List<Measurement>> MeasureWindowsAsync(int windows, double secondsEach, params double[] freqs)
        {
            var list = new List<Measurement>();
            for (int i = 0; i < windows; i++)
                list.Add(await MeasureAsync(secondsEach, freqs));
            return list;
        }

        /// <summary>Ends the process as a crash would: it says nothing about its connection.</summary>
        public void Crash() => _process.Kill();

        public void Dispose()
        {
            try { Send(new JsonObject { ["cmd"] = "close" }); } catch (Exception) { }
            try { if (!_process.WaitForExit(5000)) _process.Kill(); } catch (Exception) { }
            _process.Dispose();
        }
    }

    /// <summary>A bare Janus API client: reads what the gateway itself holds, independent of the service under test.</summary>
    public sealed class RawJanus
    {
        private readonly HttpClient _http = new() { Timeout = TimeSpan.FromSeconds(15) };

        private async Task<JsonObject> PostAsync(string url, JsonObject body)
        {
            body["transaction"] = Guid.NewGuid().ToString("N");
            if (StockJanusEnvironment.ApiSecret.Length > 0) body["apisecret"] = StockJanusEnvironment.ApiSecret;
            using var content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json");
            using HttpResponseMessage r = await _http.PostAsync(url, content);
            return JsonNode.Parse(await r.Content.ReadAsStringAsync()) as JsonObject;
        }

        /// <summary>
        /// One plugin request on a short-lived session. The stock AudioBridge answers list-type requests in the reply to the
        /// request; the slvoice mixer acknowledges the request and sends its answer as an event on the session's long poll,
        /// so an acknowledgement is followed by reading that event.
        /// </summary>
        public async Task<JsonObject> PluginRequestAsync(JsonObject pluginBody)
        {
            string api = StockJanusEnvironment.Url.TrimEnd('/');
            JsonObject s = await PostAsync(api, new JsonObject { ["janus"] = "create" });
            string sid = s["data"]["id"].ToString();
            try
            {
                JsonObject h = await PostAsync($"{api}/{sid}", new JsonObject { ["janus"] = "attach", ["plugin"] = StockJanusEnvironment.PluginName });
                string hid = h["data"]["id"].ToString();
                JsonObject r = await PostAsync($"{api}/{sid}/{hid}", new JsonObject { ["janus"] = "message", ["body"] = pluginBody });
                if (r["janus"]?.ToString() == "ack" && r["transaction"] is JsonNode txn)
                {
                    string poll = $"{api}/{sid}?maxev=1&apisecret={Uri.EscapeDataString(StockJanusEnvironment.ApiSecret)}";
                    DateTime until = DateTime.UtcNow.AddSeconds(10);
                    while (DateTime.UtcNow < until)
                    {
                        JsonObject ev = JsonNode.Parse(await _http.GetStringAsync(poll)) as JsonObject;
                        if (ev?["transaction"]?.ToString() == txn.ToString() && ev["plugindata"]?["data"] is JsonObject answered)
                            return answered;
                    }
                }
                return r["plugindata"]?["data"] as JsonObject ?? r;
            }
            finally
            {
                try { await PostAsync($"{api}/{sid}", new JsonObject { ["janus"] = "destroy" }); } catch (Exception) { }
            }
        }

        /// <summary>Joins a room straight on the gateway with the gateway's API secret and an SDP offer, the way anything
        /// that holds that secret can, bypassing the region. Returns the answer SDP, or null when the join was refused.</summary>
        public async Task<string> JoinDirectAsync(int room, string display, string offerSdp)
        {
            string api = StockJanusEnvironment.Url.TrimEnd('/');
            JsonObject s = await PostAsync(api, new JsonObject { ["janus"] = "create" });
            string sid = s["data"]["id"].ToString();
            JsonObject h = await PostAsync($"{api}/{sid}", new JsonObject { ["janus"] = "attach", ["plugin"] = StockJanusEnvironment.PluginName });
            string hid = h["data"]["id"].ToString();
            await PostAsync($"{api}/{sid}/{hid}", new JsonObject
            {
                ["janus"] = "message",
                ["body"] = new JsonObject { ["request"] = "join", ["room"] = room, ["display"] = display },
                ["jsep"] = new JsonObject { ["type"] = "offer", ["sdp"] = offerSdp },
            });
            string poll = $"{api}/{sid}?maxev=1&apisecret={Uri.EscapeDataString(StockJanusEnvironment.ApiSecret)}";
            DateTime until = DateTime.UtcNow.AddSeconds(15);
            while (DateTime.UtcNow < until)
            {
                JsonObject ev = JsonNode.Parse(await _http.GetStringAsync(poll)) as JsonObject;
                if (ev?["jsep"]?["sdp"] is JsonNode sdp) return sdp.GetValue<string>();
                if (ev?["plugindata"]?["data"]?["error_code"] is not null) return null;
            }
            return null;
        }

        /// <summary>The plugin's answer to a join made straight on the gateway.</summary>
        public sealed record DirectJoinResult(string AnswerSdp, int ErrorCode, string Reason);

        /// <summary>Joins a room straight on the gateway, as <see cref="JoinDirectAsync"/> does, carrying the given join
        /// capability and viewer session id when they are not null. Returns the answer SDP, or the plugin's error code and
        /// the machine-readable reason it gave.</summary>
        public async Task<DirectJoinResult> JoinDirectWithCapabilityAsync(int room, string display, string offerSdp,
            string capability, string viewerSession)
        {
            string api = StockJanusEnvironment.Url.TrimEnd('/');
            JsonObject s = await PostAsync(api, new JsonObject { ["janus"] = "create" });
            string sid = s["data"]["id"].ToString();
            try
            {
                JsonObject h = await PostAsync($"{api}/{sid}", new JsonObject { ["janus"] = "attach", ["plugin"] = StockJanusEnvironment.PluginName });
                string hid = h["data"]["id"].ToString();
                var body = new JsonObject { ["request"] = "join", ["room"] = room, ["display"] = display };
                if (capability is not null) body["join_cap"] = capability;
                if (viewerSession is not null) body["session_id"] = viewerSession;
                await PostAsync($"{api}/{sid}/{hid}", new JsonObject
                {
                    ["janus"] = "message",
                    ["body"] = body,
                    ["jsep"] = new JsonObject { ["type"] = "offer", ["sdp"] = offerSdp },
                });
                string poll = $"{api}/{sid}?maxev=1&apisecret={Uri.EscapeDataString(StockJanusEnvironment.ApiSecret)}";
                DateTime until = DateTime.UtcNow.AddSeconds(15);
                while (DateTime.UtcNow < until)
                {
                    JsonObject ev = JsonNode.Parse(await _http.GetStringAsync(poll)) as JsonObject;
                    if (ev?["jsep"]?["sdp"] is JsonNode sdp) return new DirectJoinResult(sdp.GetValue<string>(), 0, null);
                    if (ev?["plugindata"]?["data"] is JsonObject data && data["error_code"] is not null)
                        return new DirectJoinResult(null, data["error_code"].GetValue<int>(), data["reason"]?.ToString());
                }
                return new DirectJoinResult(null, -1, "no answer");
            }
            finally
            {
                try { await PostAsync($"{api}/{sid}", new JsonObject { ["janus"] = "destroy" }); } catch (Exception) { }
            }
        }

        public async Task<bool> IsUpAsync()
        {
            try
            {
                string api = StockJanusEnvironment.Url.TrimEnd('/');
                return (await _http.GetAsync(api + "/info")).IsSuccessStatusCode;
            }
            catch (Exception) { return false; }
        }

        public async Task<List<int>> RoomsAsync()
        {
            JsonObject d = await PluginRequestAsync(new JsonObject { ["request"] = "list" });
            var rooms = new List<int>();
            if (d["list"] is JsonArray a)
                foreach (JsonNode n in a) rooms.Add(n["room"].GetValue<int>());
            return rooms;
        }

        public async Task<bool> RoomExistsAsync(int room) => (await RoomsAsync()).Contains(room);

        /// <summary>Number of participants the gateway reports in a room, or -1 when the room does not exist.</summary>
        public async Task<int> ParticipantCountAsync(int room)
        {
            JsonObject d = await PluginRequestAsync(new JsonObject { ["request"] = "listparticipants", ["room"] = room });
            return d["participants"] is JsonArray a ? a.Count : -1;
        }

        /// <summary>Polls until the participant count in a room reaches the wanted value; false on timeout.</summary>
        public async Task<bool> WaitForParticipantsAsync(int room, int wanted, TimeSpan timeout)
        {
            DateTime until = DateTime.UtcNow + timeout;
            while (true)
            {
                if (await ParticipantCountAsync(room) == wanted) return true;
                if (DateTime.UtcNow > until) return false;
                await Task.Delay(250);
            }
        }
    }

    public static class DockerControl
    {
        /// <summary>Runs `docker restart` on the container named in the environment and returns when Janus answers again.</summary>
        public static async Task RestartGatewayAsync(RawJanus janus)
        {
            var psi = new ProcessStartInfo("docker", "restart " + StockJanusEnvironment.Container)
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
            };
            using Process p = Process.Start(psi);
            await p.WaitForExitAsync();
            if (p.ExitCode != 0)
                throw new InvalidOperationException("docker restart failed: " + await p.StandardError.ReadToEndAsync());
            DateTime until = DateTime.UtcNow.AddSeconds(60);
            while (!await janus.IsUpAsync())
            {
                if (DateTime.UtcNow > until) throw new TimeoutException("the gateway did not answer 60 s after the restart");
                await Task.Delay(500);
            }
        }
    }
}
