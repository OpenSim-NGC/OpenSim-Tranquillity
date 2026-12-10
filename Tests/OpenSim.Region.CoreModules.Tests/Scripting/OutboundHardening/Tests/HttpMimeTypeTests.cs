/*
 * Copyright (c) 2026 Legion Builds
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

using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Reflection;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using Nini.Config;
using OpenMetaverse;
using OpenSim.Framework;
using OpenSim.Region.CoreModules.Scripting.HttpRequest;
using OpenSim.Region.Framework.Interfaces;
using OpenSim.Region.Framework.Scenes;
using OpenSim.Tests.Common;
using Xunit;

namespace OpenSim.Region.CoreModules.Scripting.OutboundHardening.Tests;

/// <summary>
/// HTTP_MIMETYPE becomes the request's Content-Type line. A value that is not a media type - above all one with
/// a line break, which would add header lines of the script's choosing - must refuse the request; a valid one must
/// reach the wire exactly as before.
/// </summary>
/// <remarks>
/// The destination is a listener this test runs on a loopback address, which the test's configuration excepts from the
/// outbound filter because the module connects only to addresses the filter allows.
/// </remarks>
[Collection("OutboundProcessWideState")]
public class HttpMimeTypeTests : OpenSimTestCase
{
    private const string ForgedOwner = "00000000-0000-0000-0000-00000000dead";

    private readonly RecordingHttpServer m_server = new();
    private readonly HttpRequestModule m_module = new();
    private readonly Scene m_scene;

    private static readonly FieldInfo s_httpModuleFilter =
        typeof(HttpRequestModule).GetField("m_outboundUrlFilter", BindingFlags.NonPublic | BindingFlags.Static)
        ?? throw new MissingFieldException(typeof(HttpRequestModule).FullName, "m_outboundUrlFilter");

    private readonly object? m_savedFilter;

    public HttpMimeTypeTests()
    {
        IConfigSource config = new IniConfigSource();
        config.AddConfig("Startup");
        config.AddConfig("Network").Set("OutboundDisallowForUserScriptsExcept", "127.0.0.1/32|127.0.0.3/32");
        m_scene = new SceneHelpers().SetupScene();
        m_savedFilter = s_httpModuleFilter.GetValue(null);
        m_module.Initialise(config);
        // The module reads the shared filter from its configuration only when no instance is running yet, so an
        // earlier test's exceptions can still be in force: set this class's own, and put the other back afterwards.
        s_httpModuleFilter.SetValue(null, new OutboundUrlFilter("Script HTTP request module", config));
        m_module.AddRegion(m_scene);
        m_module.RegionLoaded(m_scene);
    }

    public override void Dispose()
    {
        s_httpModuleFilter.SetValue(null, m_savedFilter);
        m_module.RemoveRegion(m_scene);
        m_module.Close();
        m_server.Dispose();
        base.Dispose();
    }

    private UUID Start(string? mimeType, string body = "hello")
    {
        List<string> parameters = new()
        {
            ((int)HttpRequestConstants.HTTP_METHOD).ToString(), "POST",
        };
        if (mimeType is not null)
        {
            parameters.Add(((int)HttpRequestConstants.HTTP_MIMETYPE).ToString());
            parameters.Add(mimeType);
        }
        return m_module.StartHttpRequest(1, UUID.Random(), m_server.BaseUri + "mime", parameters,
            new Dictionary<string, string>(), body);
    }

    private string ContentTypeLineSent()
    {
        Assert.True(m_server.WaitForRequests(1), "the request never reached the test listener");
        m_server.Requests.TryPeek(out RecordingHttpServer.Received? rec);
        Assert.NotNull(rec);
        return rec.HeaderLines.Single(l => l.StartsWith("Content-Type:", StringComparison.OrdinalIgnoreCase));
    }

    private void AssertRefusedAndNothingSent(UUID id)
    {
        Assert.Equal(UUID.Zero, id);
        Thread.Sleep(500);
        Assert.Equal(0, m_server.Connections);
    }

    [Theory]
    [InlineData("text/plain\r\nX-SecondLife-Owner-Key: " + ForgedOwner)]
    [InlineData("text/plain\nX-SecondLife-Owner-Key: " + ForgedOwner)]
    [InlineData("text/plain\rX-SecondLife-Owner-Key: " + ForgedOwner)]
    [InlineData("text/plain;charset=utf-8\r\n\r\nsmuggled body")]
    public void ALineBreakInTheMimeTypeRefusesTheRequest(string mimeType)
    {
        AssertRefusedAndNothingSent(Start(mimeType));
    }

    [Fact]
    public void TheInjectionPayloadNeverReachesTheWire()
    {
        UUID id = Start("text/plain\r\nX-SecondLife-Owner-Key: " + ForgedOwner);
        Thread.Sleep(500);
        foreach (RecordingHttpServer.Received rec in m_server.Requests)
            Assert.DoesNotContain(rec.HeaderLines, l => l.Contains(ForgedOwner));
        Assert.Equal(UUID.Zero, id);
    }

    [Theory]
    [InlineData("text/plain\0")]
    [InlineData("text/plain;\u0001x=1")]
    [InlineData("text/plain\u007f")]
    [InlineData("text/plain\u0085")]
    [InlineData("")]
    [InlineData("json")]
    [InlineData("/plain")]
    [InlineData("text/")]
    [InlineData("te xt/plain")]
    [InlineData("text/plain x")]
    public void AValueThatIsNotAMediaTypeRefusesTheRequest(string mimeType)
    {
        AssertRefusedAndNothingSent(Start(mimeType));
    }

    [Theory]
    [InlineData("text/plain;charset=utf-8")]
    [InlineData("text/plain; charset=utf-8")]
    [InlineData("application/json")]
    [InlineData("application/json; charset=\"utf-8\"")]
    [InlineData("application/x-www-form-urlencoded")]
    [InlineData("text/xml;charset=UTF-8;version=1")]
    [InlineData("application/vnd.api+json")]
    [InlineData("text/plain;\tcharset=utf-8")]
    public void AValidMediaTypeIsSentUnchanged(string mimeType)
    {
        UUID id = Start(mimeType);
        Assert.NotEqual(UUID.Zero, id);
        Assert.Equal("Content-Type: " + mimeType, ContentTypeLineSent());
    }

    [Fact]
    public void TheDefaultMimeTypeIsSentUnchanged()
    {
        UUID id = Start(null);
        Assert.NotEqual(UUID.Zero, id);
        Assert.Equal("Content-Type: text/plain;charset=utf-8", ContentTypeLineSent());
    }

    [Fact]
    public void AnOrdinaryRequestCompletesWithItsResponse()
    {
        m_server.Responder = _ => RecordingHttpServer.Reply.Text("pong");
        UUID id = Start("text/plain;charset=utf-8");
        Assert.NotEqual(UUID.Zero, id);

        IHttpServiceRequest? done = null;
        DateTime end = DateTime.UtcNow.AddSeconds(10);
        while (done is null && DateTime.UtcNow < end)
        {
            done = m_module.GetNextCompletedRequest();
            if (done is null)
                Thread.Sleep(20);
        }
        Assert.NotNull(done);
        Assert.Equal(id, done.ReqID);
        Assert.Equal(200, done.Status);
        Assert.Equal("pong", done.ResponseBody);
        Assert.Equal("POST", m_server.Requests.Single().Method);
    }

    [Theory]
    [InlineData(SslProtocols.Tls12, true)]
    [InlineData(SslProtocols.Tls12, false)]
    [InlineData(SslProtocols.Tls13, true)]
    [InlineData(SslProtocols.Tls13, false)]
    public async Task SystemTlsDefaultsConnectToModernServers(SslProtocols protocol, bool verifyCertificate)
    {
        // On Windows, once the process has completed a TLS 1.2 handshake with a host name, its next ClientHello for that
        // name offers nothing newer than TLS 1.2 (there is no supported_versions extension), whatever the port, so a
        // TLS 1.3-only listener answers "no common algorithm". With TLS resume switched off on the client it offers
        // TLS 1.3 again, so it comes from the system's session cache, which is keyed by name; the module's client has
        // no switch for that. Other cases and classes here speak TLS 1.2 to "localhost" and 127.0.0.1, so on Windows
        // the TLS 1.3 cases use a loopback name no other test uses.
        bool ownAddress = protocol == SslProtocols.Tls13 && OperatingSystem.IsWindows();
        IPAddress address = ownAddress ? IPAddress.Parse("127.0.0.3") : IPAddress.Loopback;
        string host = ownAddress ? address.ToString() : "localhost";
        using var key = RSA.Create(2048);
        var certRequest = new CertificateRequest("CN=localhost", key, HashAlgorithmName.SHA256,
            RSASignaturePadding.Pkcs1);
        // Name the certificate for both ways the cases below reach the listener.
        var names = new SubjectAlternativeNameBuilder();
        names.AddDnsName("localhost");
        names.AddIpAddress(address);
        certRequest.CertificateExtensions.Add(names.Build());
        using var generated = certRequest.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1),
            DateTimeOffset.UtcNow.AddDays(1));
        // Windows SChannel cannot run a server handshake with a certificate whose private key exists only in
        // memory ("the platform does not support ephemeral keys"). A PFX round trip gives it a key it accepts;
        // the key is removed when the certificate is disposed. Other platforms are unaffected.
        using var certificate = X509CertificateLoader.LoadPkcs12(generated.Export(X509ContentType.Pfx), null,
            X509KeyStorageFlags.Exportable);
        var listener = new TcpListener(address, 0);
        listener.Start();
        using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        Task<SslProtocols> server = ServeTls(listener, certificate, protocol, cancellation.Token);

        try
        {
            int port = ((IPEndPoint)listener.LocalEndpoint).Port;
            List<string> parameters = new()
            {
                ((int)HttpRequestConstants.HTTP_VERIFY_CERT).ToString(), verifyCertificate ? "1" : "0"
            };
            UUID id = m_module.StartHttpRequest(1, UUID.Random(), $"https://{host}:{port}/tls",
                parameters, new Dictionary<string, string>(), "");
            Assert.NotEqual(UUID.Zero, id);

            Assert.Equal(protocol, await server);
            IHttpServiceRequest? done;
            do
            {
                done = m_module.GetNextCompletedRequest();
                if (done is null)
                    await Task.Delay(20, cancellation.Token);
            } while (done is null);

            Assert.Equal(id, done.ReqID);
            Assert.Equal(200, done.Status);
            Assert.Equal("pong", done.ResponseBody);
        }
        finally
        {
            cancellation.Cancel();
            listener.Stop();
        }
    }

    private static async Task<SslProtocols> ServeTls(TcpListener listener, X509Certificate2 certificate,
        SslProtocols protocol, CancellationToken cancellation)
    {
        using var client = await listener.AcceptTcpClientAsync(cancellation);
        using var stream = new SslStream(client.GetStream());
        await stream.AuthenticateAsServerAsync(new SslServerAuthenticationOptions
        {
            ServerCertificate = certificate,
            EnabledSslProtocols = protocol
        }, cancellation);
        using var reader = new StreamReader(stream, Encoding.ASCII, false, 1024, leaveOpen: true);
        string? line;
        do
        {
            line = await reader.ReadLineAsync(cancellation);
        } while (!string.IsNullOrEmpty(line));

        await stream.WriteAsync(Encoding.ASCII.GetBytes(
            "HTTP/1.1 200 OK\r\nContent-Length: 4\r\nConnection: close\r\n\r\npong"), cancellation);
        return stream.SslProtocol;
    }
}
