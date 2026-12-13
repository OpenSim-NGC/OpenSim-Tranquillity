/* Copyright (c) 2026 Legion Builds
 *
 * This Source Code Form is subject to the terms of the Mozilla Public
 * License, v. 2.0. If a copy of the MPL was not distributed with this
 * file, You can obtain one at https://mozilla.org/MPL/2.0/.
 */

using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Nini.Config;
using OpenSim.Framework;
using OpenSim.Framework.Servers.HttpServer;
using OpenSim.Framework.TrustedHypergrid;
using OpenSim.Server.Handlers.Hypergrid;
using Xunit;

namespace OpenSim.TrustedHypergrid.Tests;

/// <summary>
/// The Robust-side region signing service: when it registers, what it accepts, what it signs and with which URI,
/// and how often one caller may ask.
/// </summary>
public class RegionSigningServiceTests : IDisposable
{
    private const string Section = "RegionSigningService";
    private const string User = "region-user";
    private const string Pass = "region-pass";
    private const string RobustUri = "https://gatekeeper.example.org:8002/";

    private sealed class Capture : ILoggerFactory
    {
        public readonly List<(LogLevel Level, string Text)> Lines = new();
        public ILogger CreateLogger(string category) => new L(this);
        public void AddProvider(ILoggerProvider provider) { }
        public void Dispose() { }

        private sealed class L : ILogger
        {
            private readonly Capture m_c;
            public L(Capture c) => m_c = c;
            public IDisposable BeginScope<TState>(TState state) where TState : notnull => null;
            public bool IsEnabled(LogLevel logLevel) => true;
            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception exception,
                Func<TState, Exception, string> formatter)
            { lock (m_c.Lines) m_c.Lines.Add((logLevel, formatter(state, exception))); }
        }
    }

    private readonly Capture m_capture = new();
    private readonly ILoggerFactory m_previousFactory;
    private readonly List<BaseHttpServer> m_servers = new();
    private readonly List<string> m_files = new();
    private long m_ms = 5_000_000;

    public RegionSigningServiceTests()
    {
        m_previousFactory = LoggerProvider.LoggerFactory;
        LoggerProvider.LoggerFactory = m_capture;
        RateLimitedLog.UseClockForTesting(() => m_ms);
    }

    public void Dispose()
    {
        foreach (BaseHttpServer s in m_servers)
            s.Stop();
        TrustedHypergridHooks.Runtime = null;
        RateLimitedLog.UseClockForTesting(null);
        LoggerProvider.LoggerFactory = m_previousFactory;
        foreach (string f in m_files)
        {
            try { File.Delete(f); } catch { /* best effort */ }
        }
    }

    private List<(LogLevel Level, string Text)> Lines(string contains)
    {
        lock (m_capture.Lines) return m_capture.Lines.Where(l => l.Text.Contains(contains)).ToList();
    }

    private static uint FreePort()
    {
        TcpListener probe = new(IPAddress.Loopback, 0);
        probe.Start();
        uint port = (uint)((IPEndPoint)probe.LocalEndpoint).Port;
        probe.Stop();
        return port;
    }

    private BaseHttpServer NewServer()
    {
        BaseHttpServer server = new(FreePort()) { ListenIPAddress = IPAddress.Loopback };
        server.Start(false, false);
        m_servers.Add(server);
        return server;
    }

    /// <summary>Robust's own identity: a runtime with a generated key and the grid's gatekeeper URI.</summary>
    private TrustedHypergridRuntime NewRuntime()
    {
        string keyFile = Path.Combine(Path.GetTempPath(), "thg-rs-" + Guid.NewGuid().ToString("N") + ".ini");
        m_files.Add(keyFile);
        IniConfigSource cfg = new();
        IConfig th = cfg.AddConfig(TrustedHypergridRuntime.ConfigSection);
        th.Set("Enabled", "true");
        th.Set("PrivateKeyFile", keyFile);
        cfg.AddConfig("Hypergrid").Set("GatekeeperURI", RobustUri);
        return TrustedHypergridRuntime.FromConfig(cfg);
    }

    private static IniConfigSource Config(uint privatePort, bool? regionSigning = true, string authType = "BasicHttpAuthentication")
    {
        IniConfigSource cfg = new();
        cfg.AddConfig("Const").Set("PrivatePort", privatePort.ToString());
        IConfig th = cfg.AddConfig(TrustedHypergridRuntime.ConfigSection);
        if (regionSigning.HasValue)
            th.Set("RegionSigning", regionSigning.Value ? "true" : "false");
        IConfig svc = cfg.AddConfig(Section);
        if (authType != null)
            svc.Set("AuthType", authType);
        svc.Set("HttpAuthUsername", User);
        svc.Set("HttpAuthPassword", Pass);
        return cfg;
    }

    /// <summary>Loads the connector the way the service list does, on a real in-process server.</summary>
    private BaseHttpServer StartService(IConfigSource cfg = null, BaseHttpServer server = null)
    {
        server ??= NewServer();
        cfg ??= Config(server.Port);
        _ = new RegionSigningServiceConnector(cfg, server, Section);
        return server;
    }

    private static HttpRequestMessage Post(BaseHttpServer server, string body, string user = User, string pass = Pass)
    {
        var req = new HttpRequestMessage(HttpMethod.Post, $"http://127.0.0.1:{server.Port}{RegionSigningProtocol.Path}")
        {
            Content = new StringContent(body, Encoding.UTF8, "text/plain"),
        };
        if (user != null)
            req.Headers.TryAddWithoutValidation("Authorization", "Basic " + Convert.ToBase64String(Encoding.UTF8.GetBytes(user + ":" + pass)));
        return req;
    }

    private static string Body(string method, IDictionary<string, object> p)
        => JsonSerializer.Serialize(new Dictionary<string, object> { ["method"] = method, ["params"] = p });

    private static string GetRegionBody(string regionUuid = null, string agentId = null, string homeUri = null)
    {
        var p = new Dictionary<string, object> { ["region_uuid"] = regionUuid ?? Guid.NewGuid().ToString() };
        if (agentId != null) p["agent_id"] = agentId;
        if (homeUri != null) p["agent_home_uri"] = homeUri;
        return Body("get_region", p);
    }

    private static async System.Threading.Tasks.Task<(HttpStatusCode Status, string Text)> Send(HttpRequestMessage req)
    {
        using HttpClient client = new() { Timeout = TimeSpan.FromSeconds(10) };
        using HttpResponseMessage resp = await client.SendAsync(req);
        return (resp.StatusCode, await resp.Content.ReadAsStringAsync());
    }

    private async System.Threading.Tasks.Task<(HttpStatusCode Status, string Text)> Ask(BaseHttpServer server, string body)
        => await Send(Post(server, body));

    private static bool Registered(BaseHttpServer server) => server.GetStreamHandlerKeys().Any(k => k.Contains(RegionSigningProtocol.Path));

    private static void AssertNothingSigned(string text) => Assert.DoesNotContain("tg_sig", text);

    // ---- registration ------------------------------------------------------------------------

    [Theory]
    [InlineData(null)]
    [InlineData(false)]
    public async System.Threading.Tasks.Task NotRegisteredWhenOffOrAbsent(bool? setting)
    {
        TrustedHypergridHooks.Runtime = NewRuntime();
        BaseHttpServer server = NewServer();
        StartService(Config(server.Port, setting), server);

        var (status, text) = await Ask(server, GetRegionBody());

        Assert.False(Registered(server));
        AssertNothingSigned(text);
        Assert.Empty(Lines("RegionSigning"));
    }

    [Fact]
    public async System.Threading.Tasks.Task NotRegisteredWithoutBasicAuth_OneWarningNamesTheSetting()
    {
        TrustedHypergridHooks.Runtime = NewRuntime();
        BaseHttpServer server = NewServer();
        StartService(Config(server.Port, true, authType: null), server);

        var (status, _) = await Ask(server, GetRegionBody());

        Assert.False(Registered(server));
        var warnings = Lines("AuthType");
        Assert.Single(warnings);
        Assert.Equal(LogLevel.Warning, warnings[0].Level);
        Assert.Contains("BasicHttpAuthentication", warnings[0].Text);
    }

    [Fact]
    public async System.Threading.Tasks.Task NotRegisteredWithAnotherAuthType()
    {
        TrustedHypergridHooks.Runtime = NewRuntime();
        BaseHttpServer server = NewServer();
        StartService(Config(server.Port, true, authType: "TrustedGridAuthentication"), server);

        var (status, _) = await Ask(server, GetRegionBody());

        Assert.False(Registered(server));
        Assert.Single(Lines("AuthType"));
    }

    [Fact]
    public async System.Threading.Tasks.Task NotRegisteredWhenAuthTypeIsOnlyInTheNetworkSection()
    {
        TrustedHypergridHooks.Runtime = NewRuntime();
        BaseHttpServer server = NewServer();
        IniConfigSource cfg = Config(server.Port, true, authType: null);
        cfg.AddConfig("Network").Set("AuthType", "BasicHttpAuthentication");
        StartService(cfg, server);

        var (status, _) = await Ask(server, GetRegionBody());

        Assert.False(Registered(server));
        Assert.Single(Lines("AuthType"));
    }

    [Fact]
    public async System.Threading.Tasks.Task NotRegisteredOffThePrivatePort_OneWarningNamesIt()
    {
        TrustedHypergridHooks.Runtime = NewRuntime();
        BaseHttpServer server = NewServer();
        StartService(Config(FreePort()), server);   // PrivatePort names some other port

        var (status, _) = await Ask(server, GetRegionBody());

        Assert.False(Registered(server));
        var warnings = Lines("PrivatePort");
        Assert.Single(warnings);
        Assert.Equal(LogLevel.Warning, warnings[0].Level);
    }

    [Fact]
    public async System.Threading.Tasks.Task NotRegisteredWhenThePrivatePortIsNotConfigured()
    {
        TrustedHypergridHooks.Runtime = NewRuntime();
        BaseHttpServer server = NewServer();
        IniConfigSource cfg = Config(server.Port);
        cfg.Configs["Const"].Remove("PrivatePort");
        StartService(cfg, server);

        var (status, _) = await Ask(server, GetRegionBody());

        Assert.False(Registered(server));
        Assert.Single(Lines("PrivatePort"));
    }

    [Fact]
    public async System.Threading.Tasks.Task RegisteredWhenOnTheEnabledPrivatePortWithBasicAuth()
    {
        TrustedHypergridHooks.Runtime = NewRuntime();
        BaseHttpServer server = StartService();

        var (status, text) = await Ask(server, GetRegionBody());

        Assert.True(Registered(server));
        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Contains("tg_sig", text);
        Assert.Empty(Lines("AuthType"));
        Assert.Empty(Lines("PrivatePort"));
    }

    // ---- authentication ----------------------------------------------------------------------

    [Theory]
    [InlineData(null, null)]
    [InlineData("region-user", "wrong")]
    [InlineData("someone", "region-pass")]
    public async System.Threading.Tasks.Task BadCredentialsAre401AndNothingIsSigned(string user, string pass)
    {
        TrustedHypergridHooks.Runtime = NewRuntime();
        BaseHttpServer server = StartService();

        var (status, text) = await Send(Post(server, GetRegionBody(), user, pass));

        Assert.Equal(HttpStatusCode.Unauthorized, status);
        AssertNothingSigned(text);
    }

    // ---- what is accepted --------------------------------------------------------------------

    [Theory]
    [InlineData("link_region")]
    [InlineData("grid_instant_message")]
    [InlineData("get_home_region")]
    [InlineData("GET_REGION")]
    [InlineData("")]
    public async System.Threading.Tasks.Task AnyMethodButGetRegionIsRefused(string method)
    {
        TrustedHypergridHooks.Runtime = NewRuntime();
        BaseHttpServer server = StartService();

        var (status, text) = await Ask(server, Body(method, new Dictionary<string, object> { ["region_uuid"] = Guid.NewGuid().ToString() }));

        Assert.Equal(HttpStatusCode.BadRequest, status);
        Assert.Contains("error", text);
        AssertNothingSigned(text);
    }

    [Fact]
    public async System.Threading.Tasks.Task AnExtraParameterIsRefused()
    {
        TrustedHypergridHooks.Runtime = NewRuntime();
        BaseHttpServer server = StartService();

        var (status, text) = await Ask(server, Body("get_region", new Dictionary<string, object>
        {
            ["region_uuid"] = Guid.NewGuid().ToString(),
            ["tg_uri"] = "https://evil.example.org/",
        }));

        Assert.Equal(HttpStatusCode.BadRequest, status);
        AssertNothingSigned(text);
    }

    [Fact]
    public async System.Threading.Tasks.Task AMissingRegionUuidIsRefused()
    {
        TrustedHypergridHooks.Runtime = NewRuntime();
        BaseHttpServer server = StartService();

        var (status, text) = await Ask(server, Body("get_region", new Dictionary<string, object> { ["agent_id"] = Guid.NewGuid().ToString() }));

        Assert.Equal(HttpStatusCode.BadRequest, status);
        AssertNothingSigned(text);
    }

    [Fact]
    public async System.Threading.Tasks.Task AHomeUriWithoutAnAgentIsRefused()
    {
        TrustedHypergridHooks.Runtime = NewRuntime();
        BaseHttpServer server = StartService();

        var (status, text) = await Ask(server, GetRegionBody(homeUri: "https://home.example.org/"));

        Assert.Equal(HttpStatusCode.BadRequest, status);
        AssertNothingSigned(text);
    }

    [Theory]
    [InlineData("{\"method\":\"get_region\",\"params\":{\"region_uuid\":5}}")]
    [InlineData("{\"method\":\"get_region\",\"params\":{\"region_uuid\":true}}")]
    [InlineData("{\"method\":\"get_region\",\"params\":{\"region_uuid\":null}}")]
    [InlineData("{\"method\":\"get_region\",\"params\":{\"region_uuid\":[\"a\"]}}")]
    [InlineData("{\"method\":\"get_region\",\"params\":{\"region_uuid\":{\"a\":\"b\"}}}")]
    [InlineData("{\"method\":\"get_region\",\"params\":{\"region_uuid\":\"a\",\"agent_id\":1.5}}")]
    [InlineData("{\"method\":5,\"params\":{\"region_uuid\":\"a\"}}")]
    [InlineData("{\"method\":\"get_region\",\"params\":[\"a\"]}")]
    [InlineData("{\"method\":\"get_region\"}")]
    [InlineData("not json")]
    [InlineData("")]
    public async System.Threading.Tasks.Task ANonStringValueOrAMalformedRequestIsRefused(string body)
    {
        TrustedHypergridHooks.Runtime = NewRuntime();
        BaseHttpServer server = StartService();

        var (status, text) = await Ask(server, body);

        Assert.Equal(HttpStatusCode.BadRequest, status);
        AssertNothingSigned(text);
    }

    [Fact]
    public async System.Threading.Tasks.Task AnOversizedBodyIsRefused()
    {
        TrustedHypergridHooks.Runtime = NewRuntime();
        BaseHttpServer server = StartService();

        var (status, text) = await Ask(server, GetRegionBody(regionUuid: new string('a', 100_000)));

        Assert.Equal(HttpStatusCode.BadRequest, status);
        AssertNothingSigned(text);
    }

    [Fact]
    public async System.Threading.Tasks.Task AValidCallWithAnAgentIsSigned()
    {
        TrustedHypergridHooks.Runtime = NewRuntime();
        BaseHttpServer server = StartService();

        var (status, text) = await Ask(server, GetRegionBody(agentId: Guid.NewGuid().ToString(), homeUri: "https://home.example.org/"));

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Contains("tg_sig", text);
    }

    // ---- what is signed ----------------------------------------------------------------------

    [Fact]
    public async System.Threading.Tasks.Task TheResponseCarriesFormat2FieldsAndRobustsOwnUri()
    {
        TrustedHypergridRuntime rt = NewRuntime();
        TrustedHypergridHooks.Runtime = rt;
        BaseHttpServer server = StartService();

        var (status, text) = await Ask(server, GetRegionBody());

        Assert.Equal(HttpStatusCode.OK, status);
        var fields = JsonSerializer.Deserialize<Dictionary<string, string>>(text);
        Assert.Equal(new[] { "tg_key", "tg_nonce", "tg_sig", "tg_ts", "tg_uri", "tg_ver" }, fields.Keys.OrderBy(k => k).ToArray());
        Assert.Equal("2", fields["tg_ver"]);
        Assert.Equal(Convert.ToBase64String(rt.Keypair.PublicKey), fields["tg_key"]);
        Assert.Equal(rt.HomeUri, fields["tg_uri"]);
    }

    [Fact]
    public async System.Threading.Tasks.Task TgUriInTheResponseIsNeverTakenFromTheRequest()
    {
        TrustedHypergridRuntime rt = NewRuntime();
        TrustedHypergridHooks.Runtime = rt;
        BaseHttpServer server = StartService();

        // a request that tries to name its own tg_uri is refused outright
        var (refusedStatus, _) = await Ask(server, "{\"method\":\"get_region\",\"tg_uri\":\"https://evil.example.org/\",\"params\":{\"region_uuid\":\"a\"}}");
        // and the agent's home URI, which is a legitimate parameter, never becomes the signing URI
        var (status, text) = await Ask(server, GetRegionBody(agentId: Guid.NewGuid().ToString(), homeUri: "https://evil.example.org/"));

        Assert.Equal(HttpStatusCode.BadRequest, refusedStatus);
        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal(rt.HomeUri, JsonSerializer.Deserialize<Dictionary<string, string>>(text)["tg_uri"]);
    }

    [Fact]
    public async System.Threading.Tasks.Task WithoutAnEnabledRuntimeNothingIsSigned()
    {
        TrustedHypergridHooks.Runtime = null;
        BaseHttpServer server = StartService();

        var (status, text) = await Ask(server, GetRegionBody());

        Assert.Equal(HttpStatusCode.ServiceUnavailable, status);
        AssertNothingSigned(text);
    }

    [Fact]
    public async System.Threading.Tasks.Task EachSigningIsLoggedAtDebug()
    {
        TrustedHypergridHooks.Runtime = NewRuntime();
        BaseHttpServer server = StartService();

        await Ask(server, GetRegionBody());
        await Ask(server, GetRegionBody());

        var lines = Lines("signed get_region");
        Assert.Equal(2, lines.Count);
        Assert.All(lines, l => Assert.Equal(LogLevel.Debug, l.Level));
    }

    // ---- rate limit --------------------------------------------------------------------------

    [Fact]
    public async System.Threading.Tasks.Task ACallerOverTheLimitIs429AndOneLineIsLogged()
    {
        TrustedHypergridHooks.Runtime = NewRuntime();
        BaseHttpServer server = StartService();

        int ok = 0, limited = 0;
        for (int i = 0; i < RegionSigningHandler.MaxRequestsPerWindow + 20; i++)
        {
            var (status, text) = await Ask(server, GetRegionBody());
            if (status == HttpStatusCode.OK) ok++;
            else if (status == (HttpStatusCode)429) { limited++; AssertNothingSigned(text); }
        }

        Assert.Equal(RegionSigningHandler.MaxRequestsPerWindow, ok);
        Assert.Equal(20, limited);
        var lines = Lines("rate limit");
        Assert.Single(lines);
        Assert.Equal(LogLevel.Warning, lines[0].Level);
    }

    [Fact]
    public async System.Threading.Tasks.Task TheLimitIsPerCallerAndPerWindow()
    {
        // The handler's own clock is injected here so the window can be crossed without waiting.
        TrustedHypergridRuntime rt = NewRuntime();
        long now = 1_000_000;
        var handler = new RegionSigningHandler(null, () => rt.Signer, () => now);
        BaseHttpServer server = NewServer();
        server.AddStreamHandler(handler);

        for (int i = 0; i < RegionSigningHandler.MaxRequestsPerWindow; i++)
            Assert.Equal(HttpStatusCode.OK, (await Ask(server, GetRegionBody())).Status);
        Assert.Equal((HttpStatusCode)429, (await Ask(server, GetRegionBody())).Status);

        now += RegionSigningHandler.WindowSeconds * 1000L + 1;   // next window
        Assert.Equal(HttpStatusCode.OK, (await Ask(server, GetRegionBody())).Status);
    }

    [Fact]
    public void TheLimiterCountsEachCallerSeparately()
    {
        long now = 0;
        var limiter = new RegionSigningRateLimiter(2, 1000, () => now);

        Assert.True(limiter.TryAcquire("192.0.2.1"));
        Assert.True(limiter.TryAcquire("192.0.2.1"));
        Assert.False(limiter.TryAcquire("192.0.2.1"));
        Assert.True(limiter.TryAcquire("192.0.2.2"));

        now += 1001;
        Assert.True(limiter.TryAcquire("192.0.2.1"));
    }

    [Fact]
    public void TheLimiterForgetsCallersThatStoppedAsking()
    {
        long now = 0;
        var limiter = new RegionSigningRateLimiter(1, 1000, () => now);
        for (int i = 0; i < 5000; i++)
            limiter.TryAcquire("10.0." + (i / 250) + "." + (i % 250));

        now += 5000;
        limiter.TryAcquire("192.0.2.9");

        Assert.True(limiter.TrackedCallers < 10, "tracked callers: " + limiter.TrackedCallers);
    }
}
