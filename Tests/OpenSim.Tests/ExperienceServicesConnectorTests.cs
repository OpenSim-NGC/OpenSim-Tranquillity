/* Copyright (c) 2026 Legion Builds
 *
 * This Source Code Form is subject to the terms of the Mozilla Public
 * License, v. 2.0. If a copy of the MPL was not distributed with this
 * file, You can obtain one at https://mozilla.org/MPL/2.0/.
 */

using System.Collections.Specialized;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Web;
using OpenMetaverse;
using OpenSim.Services.Connectors;
using Xunit;

namespace OpenSim.Tests;

public class ExperienceServicesConnectorTests
{
    private sealed class TestServer : IAsyncDisposable
    {
        private HttpListener m_listener = new();
        private readonly Func<NameValueCollection, (int StatusCode, string Body)> m_handler;
        private Task m_loop;
        private Exception m_error;
        private int m_requestCount;
        private volatile bool m_stopping;

        public string Uri { get; private set; }
        public int RequestCount => Volatile.Read(ref m_requestCount);

        public TestServer(Func<NameValueCollection, (int StatusCode, string Body)> handler)
        {
            m_handler = handler;
            for (int attempt = 0; ; attempt++)
            {
                int port = GetFreePort();
                try
                {
                    m_listener.Prefixes.Add($"http://127.0.0.1:{port}/");
                    m_listener.Start();
                    Uri = $"http://127.0.0.1:{port}";
                    m_loop = Task.Run(Loop);
                    return;
                }
                catch (HttpListenerException) when (attempt < 5)
                {
                    m_listener.Close();
                    m_listener = new HttpListener();
                }
            }
        }

        private static int GetFreePort()
        {
            using var probe = new TcpListener(IPAddress.Loopback, 0);
            probe.Start();
            return ((IPEndPoint)probe.LocalEndpoint).Port;
        }

        private async Task Loop()
        {
            try
            {
                while (m_listener.IsListening)
                {
                    HttpListenerContext context;
                    try
                    {
                        context = await m_listener.GetContextAsync();
                    }
                    catch (Exception) when (m_stopping)
                    {
                        break;
                    }

                    string requestBody;
                    using (var reader = new StreamReader(context.Request.InputStream, context.Request.ContentEncoding))
                        requestBody = await reader.ReadToEndAsync();
                    NameValueCollection request = HttpUtility.ParseQueryString(requestBody);
                    Interlocked.Increment(ref m_requestCount);
                    var (statusCode, body) = m_handler(request);
                    byte[] bytes = Encoding.UTF8.GetBytes(body ?? string.Empty);
                    context.Response.StatusCode = statusCode;
                    context.Response.ContentType = "text/xml";
                    context.Response.ContentLength64 = bytes.Length;
                    await context.Response.OutputStream.WriteAsync(bytes);
                    context.Response.Close();
                }
            }
            catch (Exception ex)
            {
                if (!m_stopping)
                    m_error = ex;
            }
        }

        public async ValueTask DisposeAsync()
        {
            m_stopping = true;
            m_listener.Stop();
            m_listener.Close();
            if (m_loop != null)
                await m_loop;
            if (m_error != null)
                throw new InvalidOperationException("Test server failed", m_error);
        }
    }

    private static ExperienceServicesConnector Connector(TestServer server) => new(server.Uri);

    private static UUID Experience => UUID.Parse("66666666-0000-4000-8000-00000000e066");

    [Fact]
    public async Task GetKeyValueDistinguishesEmptyMissingAndFailure()
    {
        await using var server = new TestServer(request =>
        {
            string key = request["KEY"];
            return key switch
            {
                "empty" => (200, "<ServerResponse><result>success</result><value></value></ServerResponse>"),
                "missing" => (200, "<ServerResponse><result>missing</result></ServerResponse>"),
                _ => (200, "<ServerResponse><result>Failure</result></ServerResponse>")
            };
        });
        var connector = Connector(server);

        Assert.Equal(string.Empty, connector.GetKeyValue(Experience, "empty"));
        Assert.Null(connector.GetKeyValue(Experience, "missing"));
        Assert.Throws<InvalidOperationException>(() => connector.GetKeyValue(Experience, "failure"));
        Assert.Equal(3, server.RequestCount);
    }

    [Fact]
    public async Task GetKeyCountAndSizePropagateServerFailure()
    {
        await using var server = new TestServer(_ => (200, "<ServerResponse><result>Failure</result></ServerResponse>"));
        var connector = Connector(server);

        Assert.Throws<InvalidOperationException>(() => connector.GetKeyCount(Experience));
        Assert.Throws<InvalidOperationException>(() => connector.GetSize(Experience));
        Assert.Equal(2, server.RequestCount);
    }

    [Fact]
    public async Task GetKeysDistinguishesValidEmptyResponseFromFailure()
    {
        await using var server = new TestServer(request =>
            request["START"] == "0"
                ? (200, "<ServerResponse />")
                : (200, "<ServerResponse><Result>Failure</Result></ServerResponse>"));
        var connector = Connector(server);

        Assert.Empty(connector.GetKeys(Experience, 0, 10));
        Assert.Throws<InvalidOperationException>(() => connector.GetKeys(Experience, 1, 10));
        Assert.Equal(2, server.RequestCount);
    }

    [Fact]
    public async Task GetKeysFiltersEnvelopeFields()
    {
        await using var server = new TestServer(_ =>
            (200, "<ServerResponse><result>success</result><key_0>alpha</key_0><key_1>beta</key_1></ServerResponse>"));
        var connector = Connector(server);

        Assert.Equal(new[] { "alpha", "beta" }, connector.GetKeys(Experience, 0, 10));
        Assert.Equal(1, server.RequestCount);
    }

    [Fact]
    public async Task GetKeysAcceptsProductionShapeWithoutResult()
    {
        // The production server emits only key_N fields, no result element.
        await using var server = new TestServer(_ =>
            (200, "<ServerResponse><key_0>alpha</key_0><key_1>beta</key_1></ServerResponse>"));
        var connector = Connector(server);

        Assert.Equal(new[] { "alpha", "beta" }, connector.GetKeys(Experience, 0, 10));
    }

    [Fact]
    public async Task GetKeysRejectsErrorPayloads()
    {
        await using var server = new TestServer(_ =>
            (200, "<ServerResponse><error>unavailable</error></ServerResponse>"));
        var connector = Connector(server);
        Assert.Throws<InvalidOperationException>(() => connector.GetKeys(Experience, 0, 10));

        await using var server2 = new TestServer(_ =>
            (200, "<ServerResponse><result>success</result><error>bad</error></ServerResponse>"));
        var connector2 = Connector(server2);
        Assert.Throws<InvalidOperationException>(() => connector2.GetKeys(Experience, 0, 10));

        await using var server3 = new TestServer(_ => (200, "<ServerResponse>bad</ServerResponse>"));
        var connector3 = Connector(server3);
        Assert.Throws<InvalidOperationException>(() => connector3.GetKeys(Experience, 0, 10));
    }

    [Theory]
    [InlineData("<ServerResponse><![CDATA[unavailable]]></ServerResponse>")]
    [InlineData("<ServerResponse><result>Failure</result><result>success</result></ServerResponse>")]
    [InlineData("<ServerResponse><Result>Failure</Result><result>success</result></ServerResponse>")]
    [InlineData("<ServerResponse><key_0>alpha</key_0><key_0>beta</key_0></ServerResponse>")]
    public async Task GetKeysRejectsAReplyThatIsNotOneSetOfFields(string reply)
    {
        await using var server = new TestServer(_ => (200, reply));

        Assert.Throws<InvalidOperationException>(() => Connector(server).GetKeys(Experience, 0, 10));
    }

    [Theory]
    [InlineData(200, "<ServerResponse><Result>Failure</Result></ServerResponse>")]
    [InlineData(200, "<ServerResponse />")]
    [InlineData(200, "")]
    [InlineData(500, "")]
    public async Task MutationsThatGetNoStatusThrow(int statusCode, string reply)
    {
        await using var server = new TestServer(_ => (statusCode, reply));
        var connector = Connector(server);

        Assert.Throws<InvalidOperationException>(() => connector.CreateKeyValue(Experience, "a", "1"));
        Assert.Throws<InvalidOperationException>(() => connector.UpdateKeyValue(Experience, "a", "2", false, string.Empty));
        Assert.Throws<InvalidOperationException>(() => connector.DeleteKey(Experience, "a"));
    }

    [Fact]
    public async Task MalformedAndTransportFailuresAreInvalidOperationExceptions()
    {
        await using (var server = new TestServer(_ => (200, "not xml")))
        {
            var connector = Connector(server);
            Assert.Throws<InvalidOperationException>(() => connector.GetKeyValue(Experience, "a"));
            Assert.Equal(1, server.RequestCount);
        }

        await using (var server = new TestServer(_ => (200, "<ServerResponse><result>success</result>")))
        {
            var connector = Connector(server);
            Assert.Throws<InvalidOperationException>(() => connector.GetKeys(Experience, 0, 10));
            Assert.Equal(1, server.RequestCount);
        }

        await using (var server = new TestServer(_ => (200, "<ServerResponse><key_0>x</key_0></ServerResponse><")))
        {
            var connector = Connector(server);
            Assert.Throws<InvalidOperationException>(() => connector.GetKeys(Experience, 0, 10));
            Assert.Equal(1, server.RequestCount);
        }

        await using (var server = new TestServer(_ => (500, string.Empty)))
        {
            var connector = Connector(server);
            Assert.Throws<InvalidOperationException>(() => connector.GetKeyCount(Experience));
            Assert.Equal(1, server.RequestCount);
        }

        await using (var server = new TestServer(_ => (200, string.Empty)))
        {
            var connector = Connector(server);
            Assert.Throws<InvalidOperationException>(() => connector.GetKeyCount(Experience));
            Assert.Equal(1, server.RequestCount);
        }
    }

    [Fact]
    public async Task MutationsPreserveStoreErrorStatus()
    {
        await using var server = new TestServer(_ => (200, "<ServerResponse><result>error</result></ServerResponse>"));
        var connector = Connector(server);

        Assert.Equal("error", connector.CreateKeyValue(Experience, "a", "1"));
        Assert.Equal("error", connector.UpdateKeyValue(Experience, "a", "2", false, string.Empty));
        Assert.Equal("error", connector.DeleteKey(Experience, "a"));
        Assert.Equal(3, server.RequestCount);
    }
}
