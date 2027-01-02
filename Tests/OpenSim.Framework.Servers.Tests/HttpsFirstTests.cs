/*
 * Copyright (c) 2025, Tranquillity - OpenSimulator NGC
 * Utopia Skye LLC
 *
 * This Source Code Form is subject to the terms of the
 * Mozilla Public License, v. 2.0. If a copy of the MPL was not distributed
 * with this file, You can obtain one at http://mozilla.org/MPL/2.0/.
 */

using System.Collections.Concurrent;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using OpenSim.Framework.Servers.HttpServer;
using OpenSim.Framework.Console;

namespace OpenSim.Framework.Servers.Tests;

/// <summary>
/// A request to an http:// address goes over HTTPS when the server there speaks it, and over HTTP when it does not, as
/// with grids that run older versions. HTTP ports with a certificate take both.
/// </summary>
public sealed class HttpsFirstTests : IDisposable
{
    private readonly string m_folder = Directory.CreateTempSubdirectory("https-first").FullName;
    private readonly ConcurrentQueue<(bool Secure, string Body)> m_requests = new();
    private BaseHttpServer? m_server;
    private TcpListener? m_other;

    public HttpsFirstTests()
    {
        WebUtil.SetupHTTPClients(false, false, null, 4);
        HttpsFirst.Forget();
        HttpsFirst.Enabled = true;
    }

    public void Dispose()
    {
        HttpsFirst.Enabled = false;
        HttpsFirst.Forget();
        WebUtil.SetupHTTPClients(false, false, null, 4);
        m_server?.Stop();
        m_other?.Stop();
        Directory.Delete(m_folder, true);
    }

    private static CancellationToken Stop => TestContext.Current.CancellationToken;

    private static int FreePort()
    {
        TcpListener free = new(IPAddress.Loopback, 0);
        free.Start();
        int port = ((IPEndPoint)free.LocalEndpoint).Port;
        free.Stop();
        return port;
    }

    private string Certificate(string name = "localhost")
    {
        using RSA key = RSA.Create(2048);
        CertificateRequest request = new("CN=" + name, key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        using X509Certificate2 own = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(30));
        File.WriteAllText(Path.Combine(m_folder, "fullchain.pem"), own.ExportCertificatePem());
        File.WriteAllText(Path.Combine(m_folder, "privkey.pem"), key.ExportPkcs8PrivateKeyPem());
        return m_folder;
    }

    /// <summary>An HTTP port, with a certificate or, as before, without.</summary>
    private int Serve(string? certificate)
    {
        int port = FreePort();
        m_server = new BaseHttpServer((uint)port) { ListenIPAddress = IPAddress.Loopback };
        m_server.AcceptHttpsToo(certificate is null ? null : new HttpsCertificateFiles(certificate, "", ""));
        m_server.AddSimpleStreamHandler(new SimpleStreamHandler("/ask", (request, response) =>
        {
            using StreamReader reader = new(request.InputStream);
            m_requests.Enqueue((request.IsSecured, reader.ReadToEnd()));
            response.StatusCode = 200;
            response.RawBuffer = "answer"u8.ToArray();
        }));
        m_server.Start(true, false);
        return port;
    }

    /// <summary>Asks on a connection of its own: an open one would be used again.</summary>
    private static async Task<string> Ask(string address, string body = "question")
    {
        using HttpClient client = WebUtil.GetNewGlobalHttpClient(15000);
        using HttpRequestMessage request = new(HttpMethod.Post, address) { Content = new StringContent(body) };
        request.Headers.ConnectionClose = true;
        using HttpResponseMessage response = await client.SendAsync(request, Stop);
        return await response.Content.ReadAsStringAsync(Stop);
    }

    /// <summary>A server that is not ours. Gives what each connection sent, and answers to complete HTTP requests only.</summary>
    private (int Port, ConcurrentQueue<string> Seen) Other(bool refusesTls)
    {
        ConcurrentQueue<string> seen = new();
        m_other = new TcpListener(IPAddress.Loopback, 0);
        m_other.Start();
        TcpListener listener = m_other;
        _ = Task.Run(async () =>
        {
            while (true)
            {
                TcpClient client = await listener.AcceptTcpClientAsync();
                _ = Task.Run(async () =>
                {
                    using TcpClient own = client;
                    byte[] buffer = new byte[8192];
                    int read = await own.GetStream().ReadAsync(buffer);
                    if (read == 0)
                        return;
                    bool tls = buffer[0] == 0x16;
                    seen.Enqueue(tls ? "TLS" : Encoding.ASCII.GetString(buffer, 0, read).Split('\r')[0]);
                    if (tls && !refusesTls)
                        while (await own.GetStream().ReadAsync(buffer) > 0) { }     // says nothing, until the client gives up
                    if (!tls)
                        await own.GetStream().WriteAsync("HTTP/1.1 200 OK\r\nContent-Length: 6\r\nConnection: close\r\n\r\nanswer"u8.ToArray());
                });
            }
        });
        return (((IPEndPoint)m_other.LocalEndpoint).Port, seen);
    }

    [Fact]
    public async Task AnHttpAddressIsAskedOverHttpsWhenTheServerHasIt()
    {
        int port = Serve(Certificate());

        Assert.Equal("answer", await Ask($"http://localhost:{port}/ask"));

        Assert.Equal((true, "question"), Assert.Single(m_requests));
    }

    /// <summary>The other choice is no encryption, so a certificate for another name does not lead back to HTTP.</summary>
    [Fact]
    public async Task ACertificateForAnotherNameWillDo()
    {
        int port = Serve(Certificate("other.example.org"));

        await Ask($"http://localhost:{port}/ask");

        Assert.True(Assert.Single(m_requests).Secure);
    }

    [Theory]
    [InlineData("global")]
    [InlineData("legacy")]
    [InlineData("no redirects")]
    [InlineData("many connections")]
    [InlineData("plain")]
    public async Task EveryClientTriesHttps(string kind)
    {
        int port = Serve(Certificate());
        using HttpClient client = kind switch
        {
            "legacy" => WebUtil.GetLegacyHttpClient(15000),
            "plain" => HttpsFirst.NewClient(),
            "no redirects" => WebUtil.GetGlobalNoRedirHttpClient(15000),
            "many connections" => WebUtil.GetNewGlobalHttpClient(15000, 50),
            _ => WebUtil.GetNewGlobalHttpClient(15000)
        };

        Assert.Equal("answer", await client.GetStringAsync($"http://localhost:{port}/ask", Stop));

        Assert.True(Assert.Single(m_requests).Secure);
    }

    [Fact]
    public async Task AServerOfOursWithoutACertificateIsAskedOverHttpOnce()
    {
        int port = Serve(null);

        Assert.Equal("answer", await Ask($"http://localhost:{port}/ask"));

        Assert.Equal((false, "question"), Assert.Single(m_requests));
    }

    /// <summary>A server that is silent costs a few seconds, so it must not do so for every connection.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AServerWithoutHttpsIsNotAskedForItAgain(bool refuses)
    {
        (int port, ConcurrentQueue<string> seen) = Other(refuses);

        Assert.Equal("answer", await Ask($"http://localhost:{port}/one"));
        Assert.Equal("answer", await Ask($"http://localhost:{port}/two"));

        Assert.Equal(new[] { "TLS", "POST /one HTTP/1.1", "POST /two HTTP/1.1" }, seen);
    }

    [Fact]
    public async Task AnHttpsAddressIsNeverAskedOverHttp()
    {
        (int port, ConcurrentQueue<string> seen) = Other(refusesTls: true);

        await Assert.ThrowsAsync<HttpRequestException>(() => Ask($"https://localhost:{port}/one"));

        Assert.NotEmpty(seen);
        Assert.All(seen, s => Assert.Equal("TLS", s));
    }

    /// <summary>A connection given up from outside, here by the handler's own limit, does not show what the server has.</summary>
    [Fact]
    public async Task ATryThatIsBrokenOffDoesNotCount()
    {
        (int port, ConcurrentQueue<string> seen) = Other(refusesTls: false);
        using (SocketsHttpHandler hasty = WebUtil.CreateHttpHandler())
        {
            hasty.ConnectTimeout = TimeSpan.FromMilliseconds(500);
            using HttpClient client = new(hasty, false);
            await Assert.ThrowsAnyAsync<Exception>(() => client.GetStringAsync($"http://localhost:{port}/one", Stop));
        }

        Assert.Equal("answer", await Ask($"http://localhost:{port}/two"));

        Assert.Equal(new[] { "TLS", "TLS", "POST /two HTTP/1.1" }, seen);
    }

    /// <summary>One connection stalls, a later one shows that the server has HTTPS: that is not forgotten when the first gives up.</summary>
    [Fact]
    public async Task AStalledTryDoesNotOverruleALaterOneThatWorks()
    {
        using X509Certificate2 certificate = X509CertificateLoader.LoadPkcs12(X509Certificate2.CreateFromPemFile(
            Path.Combine(Certificate(), "fullchain.pem"), Path.Combine(m_folder, "privkey.pem")).Export(X509ContentType.Pkcs12), null);
        ConcurrentQueue<string> seen = new();
        TaskCompletionSource stalled = new();
        m_other = new TcpListener(IPAddress.Loopback, 0);
        m_other.Start();
        TcpListener listener = m_other;
        _ = Task.Run(async () =>
        {
            for (int number = 0; ; number++)
            {
                TcpClient client = await listener.AcceptTcpClientAsync();
                bool stall = number == 0;
                _ = Task.Run(async () =>
                {
                    using TcpClient own = client;
                    byte[] buffer = new byte[8192];
                    await own.Client.ReceiveAsync(buffer.AsMemory(0, 1), SocketFlags.Peek);
                    bool tls = buffer[0] == 0x16;
                    if (stall)
                    {
                        stalled.SetResult();
                        while (await own.GetStream().ReadAsync(buffer) > 0) { }
                        return;
                    }
                    Stream stream = own.GetStream();
                    if (tls)
                    {
                        SslStream secure = new(stream);
                        await secure.AuthenticateAsServerAsync(certificate);
                        stream = secure;
                    }
                    int read = await stream.ReadAsync(buffer);
                    seen.Enqueue((tls ? "HTTPS " : "HTTP ") + Encoding.ASCII.GetString(buffer, 0, read).Split(' ')[1]);
                    await stream.WriteAsync("HTTP/1.1 200 OK\r\nContent-Length: 6\r\nConnection: close\r\n\r\nanswer"u8.ToArray());
                });
            }
        });
        int port = ((IPEndPoint)m_other.LocalEndpoint).Port;

        Task<string> first = Ask($"http://localhost:{port}/first");
        await stalled.Task.WaitAsync(TimeSpan.FromSeconds(10), Stop);
        // With a handler of its own, or the pool could give this request the first one's connection
        using (SocketsHttpHandler other = WebUtil.CreateHttpHandler())
        using (HttpClient client = new(other, false))
            await client.GetStringAsync($"http://localhost:{port}/second", Stop);
        await first;
        await Ask($"http://localhost:{port}/third");

        Assert.Equal(new[] { "HTTPS /second", "HTTP /first", "HTTPS /third" }, seen);
    }

    /// <summary>Any certificate will do at an http:// address only: at https:// the settings for certificates hold.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task TheCertificateAtAnHttpsAddressIsCheckedAsBefore(bool anyWillDo)
    {
        WebUtil.SetupHTTPClients(anyWillDo, anyWillDo, null, 4);
        int port = Serve(Certificate());

        if (anyWillDo)
            Assert.Equal("answer", await Ask($"https://localhost:{port}/ask"));
        else
            await Assert.ThrowsAsync<HttpRequestException>(() => Ask($"https://localhost:{port}/ask"));

        Assert.Equal(anyWillDo ? 1 : 0, m_requests.Count);
    }

    [Fact]
    public async Task ItCanBeTurnedOff()
    {
        HttpsFirst.Enabled = false;
        int port = Serve(Certificate());

        Assert.Equal("answer", await Ask($"http://localhost:{port}/ask"));

        Assert.False(Assert.Single(m_requests).Secure);
    }

    [Fact]
    public async Task AProxyIsAskedAsBefore()
    {
        (int port, ConcurrentQueue<string> seen) = Other(refusesTls: true);
        WebUtil.SetupHTTPClients(false, false, new WebProxy($"http://127.0.0.1:{port}", false), 4);

        Assert.Equal("answer", await Ask("http://grid.example.org:8002/one"));

        Assert.Equal("POST http://grid.example.org:8002/one HTTP/1.1", Assert.Single(seen));
    }

    /// <summary>A request to https:// through a proxy starts with a CONNECT to it, which goes out as it always did.</summary>
    [Fact]
    public async Task AProxyIsAskedForATunnelAsBefore()
    {
        (int port, ConcurrentQueue<string> seen) = Other(refusesTls: false);
        WebUtil.SetupHTTPClients(false, false, new WebProxy($"http://127.0.0.1:{port}", false), 4);

        await Assert.ThrowsAsync<HttpRequestException>(() => Ask("https://grid.example.org:8002/one"));     // the tunnel leads nowhere

        Assert.Equal("CONNECT grid.example.org:8002 HTTP/1.1", seen.First());
    }

    /// <summary>The caller has little time, and part of it is needed to ask over HTTP.</summary>
    [Fact]
    public async Task AClientInAHurryGivesUpOnHttpsSooner()
    {
        (int port, ConcurrentQueue<string> seen) = Other(refusesTls: false);
        using HttpClient client = HttpsFirst.NewClient(TimeSpan.FromMilliseconds(300));
        client.Timeout = TimeSpan.FromSeconds(2);

        Assert.Equal("answer", await client.GetStringAsync($"http://localhost:{port}/one", Stop));

        Assert.Equal(new[] { "TLS", "GET /one HTTP/1.1" }, seen);
    }

    [Fact]
    public async Task AClientWithoutSettingsChecksCertificates()
    {
        int port = Serve(Certificate());
        using HttpClient client = HttpsFirst.NewClient();

        await Assert.ThrowsAsync<HttpRequestException>(() => client.GetStringAsync($"https://localhost:{port}/ask", Stop));

        Assert.Empty(m_requests);
    }

    [Fact]
    public async Task AServerThatIsNotThereFailsAsBefore()
    {
        HttpRequestException e = await Assert.ThrowsAsync<HttpRequestException>(() => Ask($"http://localhost:{FreePort()}/ask"));

        Assert.Equal(HttpRequestError.ConnectionError, e.HttpRequestError);
    }

    /// <summary>Viewers and older grids do not try: the port goes on taking HTTP, and https:// works on it too.</summary>
    [Theory]
    [InlineData("http", false)]
    [InlineData("https", true)]
    public async Task APortWithACertificateTakesBoth(string scheme, bool secure)
    {
        int port = Serve(Certificate());
        using HttpClient client = new(new HttpClientHandler { ServerCertificateCustomValidationCallback = (_, _, _, _) => true });

        Assert.Equal("answer", await client.GetStringAsync($"{scheme}://localhost:{port}/ask", Stop));

        Assert.Equal(secure, Assert.Single(m_requests).Secure);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task APortThatTakesBothLetsGoOfASilentClient(bool serverStops)
    {
        int port = Serve(Certificate());
        using TcpClient silent = new();
        await silent.ConnectAsync(IPAddress.Loopback, port, Stop);
        Assert.Equal("answer", await Ask($"http://localhost:{port}/ask"));      // it holds up no other
        if (serverStops)
            m_server!.Stop();

        using CancellationTokenSource patience = CancellationTokenSource.CreateLinkedTokenSource(Stop);
        patience.CancelAfter(TimeSpan.FromSeconds(serverStops ? 5 : 30));
        try
        {
            Assert.Equal(0, await silent.GetStream().ReadAsync(new byte[1], patience.Token));
        }
        catch (IOException)
        {
        }
    }

    [Fact]
    public async Task APortWhoseCertificateCannotBeUsedTakesHttp()
    {
        int port = Serve(Path.Combine(m_folder, "missing"));

        Assert.Equal("answer", await Ask($"http://localhost:{port}/ask"));

        Assert.Null(m_server!.Certificate);
        Assert.False(Assert.Single(m_requests).Secure);
    }

    [Fact]
    public async Task APortThatTakesBothUsesARenewedCertificate()
    {
        int port = Serve(Certificate());
        string first = await Shown(port);
        Certificate();
        string second = X509CertificateLoader.LoadCertificateFromFile(Path.Combine(m_folder, "fullchain.pem")).Thumbprint;

        Assert.True(m_server!.ReloadCertificate());

        Assert.NotEqual(first, second);
        Assert.Equal(second, await Shown(port));
    }

    /// <summary>The certificate a new connection gets.</summary>
    private static async Task<string> Shown(int port)
    {
        using TcpClient client = new();
        await client.ConnectAsync(IPAddress.Loopback, port, Stop);
        using SslStream secure = new(client.GetStream(), false, (_, _, _, _) => true);
        await secure.AuthenticateAsClientAsync("localhost");
        return ((X509Certificate2)secure.RemoteCertificate!).Thumbprint;
    }

    /// <summary>The public and private ports of a grid server are opened when a connector asks for them.</summary>
    [Fact]
    public void PortsOpenedLaterTakeBoth()
    {
        uint port = (uint)FreePort();
        ICommandConsole console = MainConsole.Instance;
        MainConsole.Instance = new MockConsole();
        MainServer.Instance.CertificateForHttpPorts = new HttpsCertificateFiles(Certificate(), "", "");
        try
        {
            m_server = (BaseHttpServer)MainServer.Instance.GetHttpServer(port, IPAddress.Loopback);

            Assert.NotNull(m_server.Certificate);
            Assert.False(m_server.UseSSL);          // its address stays http://
        }
        finally
        {
            MainServer.Instance.CertificateForHttpPorts = null;
            MainServer.Instance.RemoveHttpServer(port);
            MainConsole.Instance = console;
        }
    }
}
