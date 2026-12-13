/* Copyright (c) 2026 Legion Builds
 *
 * This Source Code Form is subject to the terms of the Mozilla Public
 * License, v. 2.0. If a copy of the MPL was not distributed with this
 * file, You can obtain one at https://mozilla.org/MPL/2.0/.
 */

using System;
using System.Collections;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using Microsoft.Extensions.Logging;
using LogLevel = Microsoft.Extensions.Logging.LogLevel;
using Nini.Config;
using Nwc.XmlRpc;
using OpenMetaverse;
using OpenSim.Framework;
using OpenSim.Framework.Servers.HttpServer;
using OpenSim.Framework.ServiceAuth;
using OpenSim.Framework.TrustedHypergrid;
using OpenSim.Server.Handlers.Hypergrid;
using Xunit;

namespace OpenSim.TrustedHypergrid.Tests;

/// <summary>
/// The region side of region signing, and the whole path: region client, signing service, signed get_region, far-side verifier.
/// </summary>
public class RegionSigningClientTests : IDisposable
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

    /// <summary>A service stand-in that answers every request the same way, and records what it was sent.</summary>
    private sealed class FixedReply : BaseStreamHandler
    {
        private readonly int m_status;
        private readonly string m_body;
        private readonly int m_delayMs;
        public string LastBody;
        public string LastAuthorization;
        public int Requests;

        public FixedReply(int status, string body, int delayMs = 0) : base("POST", RegionSigningProtocol.Path)
        {
            m_status = status;
            m_body = body;
            m_delayMs = delayMs;
        }

        protected override byte[] ProcessRequest(string path, Stream request, IOSHttpRequest httpRequest, IOSHttpResponse httpResponse)
        {
            Interlocked.Increment(ref Requests);
            LastBody = new StreamReader(request).ReadToEnd();
            LastAuthorization = httpRequest.Headers["Authorization"];
            if (m_delayMs > 0)
                Thread.Sleep(m_delayMs);
            httpResponse.StatusCode = m_status;
            return Encoding.UTF8.GetBytes(m_body);
        }
    }

    private sealed class FakeLookup(string fingerprint, int tier) : IGridTrustLookup
    {
        public bool TryResolveByFingerprint(string keyFingerprint, out UUID id, out int t)
        {
            bool hit = keyFingerprint == fingerprint;
            id = hit ? UUID.Random() : UUID.Zero;
            t = hit ? tier : GridTrustContext.TierOpen;
            return hit;
        }
    }

    private readonly Capture m_capture = new();
    private readonly ILoggerFactory m_previousFactory;
    private readonly List<BaseHttpServer> m_servers = new();
    private readonly List<string> m_files = new();
    private long m_ms = 7_000_000;

    public RegionSigningClientTests()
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
        TrustedHypergridHooks.RegionSigner = null;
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

    private TrustedHypergridRuntime NewRuntime()
    {
        string keyFile = Path.Combine(Path.GetTempPath(), "thg-rc-" + Guid.NewGuid().ToString("N") + ".ini");
        m_files.Add(keyFile);
        IniConfigSource cfg = new();
        IConfig th = cfg.AddConfig(TrustedHypergridRuntime.ConfigSection);
        th.Set("Enabled", "true");
        th.Set("PrivateKeyFile", keyFile);
        cfg.AddConfig("Hypergrid").Set("GatekeeperURI", RobustUri);
        return TrustedHypergridRuntime.FromConfig(cfg);
    }

    /// <summary>The real service on a real in-process server, configured the way an operator would.</summary>
    private BaseHttpServer StartRealService()
    {
        BaseHttpServer server = NewServer();
        IniConfigSource cfg = new();
        cfg.AddConfig("Const").Set("PrivatePort", server.Port.ToString());
        cfg.AddConfig(TrustedHypergridRuntime.ConfigSection).Set("RegionSigning", "true");
        IConfig svc = cfg.AddConfig(Section);
        svc.Set("AuthType", "BasicHttpAuthentication");
        svc.Set("HttpAuthUsername", User);
        svc.Set("HttpAuthPassword", Pass);
        _ = new RegionSigningServiceConnector(cfg, server, Section);
        return server;
    }

    private static IniConfigSource RegionConfig(BaseHttpServer server, string user = User, string pass = Pass)
    {
        IniConfigSource cfg = new();
        IConfig th = cfg.AddConfig(TrustedHypergridRuntime.ConfigSection);
        th.Set("RegionSigningServiceURI", $"http://127.0.0.1:{server.Port}/");
        th.Set("HttpAuthUsername", user);
        th.Set("HttpAuthPassword", pass);
        return cfg;
    }

    private static RegionSigningClient ClientFor(BaseHttpServer server, string user = User, string pass = Pass)
        => RegionSigningClient.FromConfig(RegionConfig(server, user, pass));

    private static Hashtable GetRegionParams(bool withAgent = true)
    {
        var p = new Hashtable { ["region_uuid"] = UUID.Random().ToString() };
        if (withAgent)
        {
            p["agent_id"] = UUID.Random().ToString();
            p["agent_home_uri"] = "https://home.example.org:8002/";
        }
        return p;
    }

    private static bool HasNoSignatureFields(Hashtable p) => !p.Keys.Cast<string>().Any(k => k.StartsWith("tg_"));

    private static Hashtable ThroughXmlRpc(Hashtable p)
    {
        string wire = new XmlRpcRequest("get_region", new ArrayList { p }).ToString();
        using var reader = new StringReader(wire);
        var received = (XmlRpcRequest)new XmlRpcRequestDeserializer().Deserialize(reader);
        return (Hashtable)received.Params[0];
    }

    // ---- configuration -----------------------------------------------------------------------

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void NoServiceUriMeansOff(string uri)
    {
        IniConfigSource cfg = new();
        IConfig th = cfg.AddConfig(TrustedHypergridRuntime.ConfigSection);
        if (uri != null)
            th.Set("RegionSigningServiceURI", uri);

        Assert.Null(RegionSigningClient.FromConfig(cfg));
        Assert.Null(RegionSigningClient.FromConfig(new IniConfigSource()));
        Assert.Empty(Lines("RegionSigningServiceURI"));
    }

    [Theory]
    [InlineData("not a uri")]
    [InlineData("ftp://robust.example.org/")]
    [InlineData("/relative/path")]
    public void AUriThatIsNotHttpIsOffWithAWarning(string uri)
    {
        IniConfigSource cfg = new();
        cfg.AddConfig(TrustedHypergridRuntime.ConfigSection).Set("RegionSigningServiceURI", uri);

        Assert.Null(RegionSigningClient.FromConfig(cfg));
        var warnings = Lines("RegionSigningServiceURI");
        Assert.Single(warnings);
        Assert.Equal(LogLevel.Warning, warnings[0].Level);
    }

    [Fact]
    public void TheTimeoutIsTwoSeconds() => Assert.Equal(2000, RegionSigningClient.DefaultTimeoutMs);

    [Fact]
    public void WithNothingConfiguredAGetRegionIsLeftAlone()
    {
        TrustedHypergridHooks.Runtime = null;
        TrustedHypergridHooks.RegionSigner = null;
        Hashtable p = GetRegionParams();
        Hashtable before = (Hashtable)p.Clone();

        TrustedHypergridHooks.SignOutbound(p, "get_region");

        Assert.Equal(before.Count, p.Count);
        Assert.True(HasNoSignatureFields(p));
    }

    // ---- the hook ----------------------------------------------------------------------------

    [Fact]
    public void TheHookAsksTheServiceForGetRegionOnly()
    {
        var fixedReply = new FixedReply(200, "{}");
        BaseHttpServer server = NewServer();
        server.AddStreamHandler(fixedReply);
        TrustedHypergridHooks.RegionSigner = ClientFor(server);

        Hashtable p = new() { ["region_name"] = "Example Region" };
        TrustedHypergridHooks.SignOutbound(p, "link_region");

        Assert.Equal(0, fixedReply.Requests);
        Assert.True(HasNoSignatureFields(p));
    }

    [Fact]
    public void ALocalGridKeyTakesPrecedenceOverTheService()
    {
        var fixedReply = new FixedReply(200, "{}");
        BaseHttpServer server = NewServer();
        server.AddStreamHandler(fixedReply);
        TrustedHypergridHooks.RegionSigner = ClientFor(server);
        TrustedHypergridRuntime rt = NewRuntime();
        TrustedHypergridHooks.Runtime = rt;

        Hashtable p = GetRegionParams();
        TrustedHypergridHooks.SignOutbound(p, "get_region");

        Assert.Equal(0, fixedReply.Requests);
        Assert.Equal(Convert.ToBase64String(rt.Keypair.PublicKey), p["tg_key"]);
    }

    [Fact]
    public void TheRequestCarriesBasicCredentialsAndExactlyTheCallsParameters()
    {
        var fixedReply = new FixedReply(401, "");
        BaseHttpServer server = NewServer();
        server.AddStreamHandler(fixedReply);
        Hashtable p = GetRegionParams();

        ClientFor(server).TrySignInto("get_region", p);

        Assert.Equal("Basic " + Convert.ToBase64String(Encoding.UTF8.GetBytes(User + ":" + Pass)), fixedReply.LastAuthorization);
        Assert.True(RegionSigningProtocol.TryParseRequest(fixedReply.LastBody, out string method, out var sent, out _));
        Assert.Equal("get_region", method);
        Assert.Equal(p.Keys.Cast<string>().OrderBy(k => k), sent.Keys.OrderBy(k => k));
        foreach (string k in sent.Keys)
            Assert.Equal((string)p[k], sent[k]);
    }

    // ---- the whole path ----------------------------------------------------------------------

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ARegionsGetRegionVerifiesAsTheGridKeyAfterTheXmlRpcWire(bool withAgent)
    {
        TrustedHypergridRuntime robust = NewRuntime();
        TrustedHypergridHooks.Runtime = robust;
        BaseHttpServer service = StartRealService();
        Hashtable p = GetRegionParams(withAgent);

        Assert.True(ClientFor(service).TrySignInto("get_region", p));
        Hashtable received = ThroughXmlRpc(p);

        var verifier = new GridSignatureVerifier(new FakeLookup(robust.Fingerprint, GridTrustContext.TierTrusted));
        GridTrustContext ctx = verifier.Verify(SignatureMaterial.FromHashtable(received), "get_region", received, DateTime.UtcNow);

        Assert.Equal(VerificationOutcome.Verified, ctx.Outcome);
        Assert.Equal(GridTrustContext.TierTrusted, ctx.Tier);
        Assert.Equal(RobustUri, received["tg_uri"]);
        Assert.Equal(Convert.ToBase64String(robust.Keypair.PublicKey), received["tg_key"]);
    }

    [Fact]
    public void ARegionServerWithNoKeyOfItsOwnSignsThroughTheHook()
    {
        TrustedHypergridRuntime robust = NewRuntime();   // Robust's identity, held only by the service
        IniConfigSource auth = new();
        IConfig svc = auth.AddConfig(Section);
        svc.Set("AuthType", "BasicHttpAuthentication");
        svc.Set("HttpAuthUsername", User);
        svc.Set("HttpAuthPassword", Pass);
        BaseHttpServer service = NewServer();
        service.AddStreamHandler(new RegionSigningHandler(ServiceAuth.Create(auth, Section), () => robust.Signer));

        TrustedHypergridHooks.Runtime = null;            // a region server loaded no gatekeeper connector
        TrustedHypergridHooks.RegionSigner = ClientFor(service);
        Hashtable p = GetRegionParams();

        TrustedHypergridHooks.SignOutbound(p, "get_region");
        Hashtable received = ThroughXmlRpc(p);

        var verifier = new GridSignatureVerifier(new FakeLookup(robust.Fingerprint, GridTrustContext.TierTrusted));
        GridTrustContext ctx = verifier.Verify(SignatureMaterial.FromHashtable(received), "get_region", received, DateTime.UtcNow);
        Assert.Equal(VerificationOutcome.Verified, ctx.Outcome);
        Assert.Equal(GridTrustContext.TierTrusted, ctx.Tier);
        Assert.Equal(RobustUri, received["tg_uri"]);
    }

    [Fact]
    public void ABlockedGridIsRefusedAndAnUnknownOneIsOpen()
    {
        TrustedHypergridRuntime robust = NewRuntime();
        TrustedHypergridHooks.Runtime = robust;
        BaseHttpServer service = StartRealService();
        Hashtable p = GetRegionParams();
        Assert.True(ClientFor(service).TrySignInto("get_region", p));
        Hashtable received = ThroughXmlRpc(p);

        GridTrustContext blocked = new GridSignatureVerifier(new FakeLookup(robust.Fingerprint, GridTrustContext.TierBlocked))
            .Verify(SignatureMaterial.FromHashtable(received), "get_region", received, DateTime.UtcNow);
        Hashtable second = GetRegionParams();
        Assert.True(ClientFor(service).TrySignInto("get_region", second));
        Hashtable received2 = ThroughXmlRpc(second);
        GridTrustContext unknown = new GridSignatureVerifier(new FakeLookup("some other fingerprint", GridTrustContext.TierTrusted))
            .Verify(SignatureMaterial.FromHashtable(received2), "get_region", received2, DateTime.UtcNow);

        Assert.Equal(VerificationOutcome.Verified, blocked.Outcome);
        Assert.Equal(GridTrustContext.TierBlocked, blocked.Tier);
        using (GridTrustContext.Enter(blocked))
        {
            bool allowed = new TrustedGridAuthentication().Authenticate(new NameValueCollection(), (k, v) => { }, out HttpStatusCode code);
            Assert.False(allowed);
            Assert.Equal(HttpStatusCode.Forbidden, code);
        }
        Assert.Equal(GridTrustContext.TierOpen, unknown.Tier);
    }

    // ---- failures leave the call unsigned ----------------------------------------------------

    [Theory]
    [InlineData("wrong-pass")]
    [InlineData("")]
    public void BadCredentialsAre401AndTheCallGoesOutUnsigned(string pass)
    {
        TrustedHypergridHooks.Runtime = NewRuntime();
        BaseHttpServer service = StartRealService();
        Hashtable p = GetRegionParams();
        Hashtable before = (Hashtable)p.Clone();

        bool signed = ClientFor(service, User, pass).TrySignInto("get_region", p);

        Assert.False(signed);
        Assert.Equal(before.Count, p.Count);
        Assert.True(HasNoSignatureFields(p));
        var lines = Lines("did not sign");
        Assert.Single(lines);
        Assert.Equal(LogLevel.Information, lines[0].Level);
        Assert.Contains("401", lines[0].Text);
    }

    [Fact]
    public void AServiceThatRefusesLeavesTheCallUnsigned()
    {
        BaseHttpServer server = NewServer();
        server.AddStreamHandler(new FixedReply(400, "{\"error\":\"nope\"}"));
        Hashtable p = GetRegionParams();

        Assert.False(ClientFor(server).TrySignInto("get_region", p));
        Assert.True(HasNoSignatureFields(p));
    }

    [Fact]
    public void AServiceWithNoKeyLeavesTheCallUnsigned()
    {
        TrustedHypergridHooks.Runtime = null;
        BaseHttpServer service = StartRealService();   // answers 503: nothing to sign with
        Hashtable p = GetRegionParams();

        Assert.False(ClientFor(service).TrySignInto("get_region", p));
        Assert.True(HasNoSignatureFields(p));
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("{}")]
    [InlineData("{\"tg_key\":\"a\",\"tg_ts\":\"b\",\"tg_nonce\":\"c\",\"tg_sig\":\"d\",\"tg_uri\":\"e\",\"tg_ver\":\"1\"}")]
    [InlineData("{\"tg_key\":\"a\",\"tg_ts\":\"b\",\"tg_nonce\":\"c\",\"tg_sig\":\"d\",\"tg_uri\":\"e\"}")]
    [InlineData("{\"tg_key\":\"a\",\"tg_ts\":\"b\",\"tg_nonce\":\"c\",\"tg_sig\":\"d\",\"tg_uri\":\"e\",\"tg_ver\":\"2\",\"region_uuid\":\"x\"}")]
    [InlineData("{\"tg_key\":\"a\",\"tg_ts\":\"b\",\"tg_nonce\":\"c\",\"tg_sig\":5,\"tg_uri\":\"e\",\"tg_ver\":\"2\"}")]
    public void AnUnusableReplyLeavesTheCallUnsigned(string reply)
    {
        BaseHttpServer server = NewServer();
        server.AddStreamHandler(new FixedReply(200, reply));
        Hashtable p = GetRegionParams();
        Hashtable before = (Hashtable)p.Clone();

        Assert.False(ClientFor(server).TrySignInto("get_region", p));
        Assert.Equal(before.Count, p.Count);
        Assert.True(HasNoSignatureFields(p));
    }

    [Fact]
    public void AReplyThatIsOnlyWellFormedIsAttached()
    {
        BaseHttpServer server = NewServer();
        server.AddStreamHandler(new FixedReply(200, "{\"tg_key\":\"a\",\"tg_ts\":\"b\",\"tg_nonce\":\"c\",\"tg_sig\":\"d\",\"tg_uri\":\"e\",\"tg_ver\":\"2\"}"));
        Hashtable p = GetRegionParams();

        Assert.True(ClientFor(server).TrySignInto("get_region", p));
        Assert.Equal("d", p["tg_sig"]);
        Assert.Equal(3 + 6, p.Count);
    }

    [Fact]
    public void ANonStringParameterIsNeverSent()
    {
        var fixedReply = new FixedReply(200, "{}");
        BaseHttpServer server = NewServer();
        server.AddStreamHandler(fixedReply);
        Hashtable p = new() { ["region_uuid"] = UUID.Random().ToString(), ["x"] = 5 };

        Assert.False(ClientFor(server).TrySignInto("get_region", p));
        Assert.Equal(0, fixedReply.Requests);
        Assert.True(HasNoSignatureFields(p));
    }

    [Fact]
    public void AnUnreachableServiceLeavesTheCallUnsignedAndDoesNotThrow()
    {
        IniConfigSource cfg = new();
        cfg.AddConfig(TrustedHypergridRuntime.ConfigSection).Set("RegionSigningServiceURI", $"http://127.0.0.1:{FreePort()}/");
        Hashtable p = GetRegionParams();

        Stopwatch watch = Stopwatch.StartNew();
        bool signed = RegionSigningClient.FromConfig(cfg).TrySignInto("get_region", p);
        watch.Stop();

        Assert.False(signed);
        Assert.True(HasNoSignatureFields(p));
        Assert.True(watch.ElapsedMilliseconds < RegionSigningClient.DefaultTimeoutMs + 2000, "took " + watch.ElapsedMilliseconds + " ms");
    }

    [Fact]
    public void ASlowServiceIsGivenUpOnAtTheTimeoutAndTheCallGoesOutUnsigned()
    {
        BaseHttpServer server = NewServer();
        server.AddStreamHandler(new FixedReply(200, "{}", delayMs: 4000));
        var client = new RegionSigningClient($"http://127.0.0.1:{server.Port}/", null, timeoutMs: 400);
        Hashtable p = GetRegionParams();

        Stopwatch watch = Stopwatch.StartNew();
        bool signed = client.TrySignInto("get_region", p);
        watch.Stop();

        Assert.False(signed);
        Assert.True(HasNoSignatureFields(p));
        Assert.InRange(watch.ElapsedMilliseconds, 300, 2500);
        Assert.Contains("400 ms", Lines("did not sign").Single().Text);
    }

    [Fact]
    public void TheDefaultTimeoutBoundsTheWaitAtTwoSeconds()
    {
        BaseHttpServer server = NewServer();
        server.AddStreamHandler(new FixedReply(200, "{}", delayMs: 6000));
        RegionSigningClient client = ClientFor(server);
        Hashtable p = GetRegionParams();

        Stopwatch watch = Stopwatch.StartNew();
        bool signed = client.TrySignInto("get_region", p);
        watch.Stop();

        Assert.False(signed);
        Assert.InRange(watch.ElapsedMilliseconds, 1800, 4500);
    }

    [Fact]
    public void FailuresAreLoggedOnceAWindowAtInformation()
    {
        BaseHttpServer server = NewServer();
        server.AddStreamHandler(new FixedReply(500, ""));
        RegionSigningClient client = ClientFor(server);

        for (int i = 0; i < 50; i++)
        {
            client.TrySignInto("get_region", GetRegionParams());
            m_ms += 100;
        }

        var lines = Lines("did not sign");
        Assert.Single(lines);
        Assert.Equal(LogLevel.Information, lines[0].Level);

        m_ms += 60_000;
        client.TrySignInto("get_region", GetRegionParams());
        Assert.Equal(2, Lines("did not sign").Count);
    }
}
