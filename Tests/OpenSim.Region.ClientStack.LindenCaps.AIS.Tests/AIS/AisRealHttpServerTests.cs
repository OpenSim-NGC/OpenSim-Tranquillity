using System;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text;
using System.Threading.Tasks;
using OpenMetaverse;
using OpenMetaverse.StructuredData;
using OpenSim.Framework;
using OpenSim.Framework.Servers.HttpServer;
using OpenSim.Region.ClientStack.LindenCaps.AIS;
using Xunit;

namespace OpenSim.Region.ClientStack.LindenCaps.AIS.Tests;

/// <summary>
/// AIS requests sent over a real socket to a real BaseHttpServer, registered as AISv3Module registers the cap.
/// The other HTTP tests hand the handler a fake request whose RawUrl keeps the query string; the server's
/// OSHttpRequest gives only the path there, so depth, children and tid were lost on a live region and no
/// in-process test could see it.
/// </summary>
public class AisRealHttpServerTests
{
    // One path segment, as AISv3Module registers it ("/" + a random UUID): the server finds a var-path handler by its first segment.
    private const string Cap = "/0a1b2c3d-0000-4000-8000-000000000000";
    private static readonly UUID Agent = new("aaaaaaaa-aaaa-4aaa-8aaa-aaaaaaaaaaaa");
    private static readonly UUID Root = new("00000000-0000-4000-8000-000000000001");
    private static readonly UUID Clothing = new("11111111-1111-4111-8111-111111111111");
    private static readonly UUID Outfits = new("66666666-6666-4666-8666-666666666666");
    private static readonly UUID Party = new("77777777-7777-4777-8777-777777777771");

    private static FakeAisBackend Inventory()
    {
        var b = new FakeAisBackend(Agent);
        b.AddFolder(Root, UUID.Zero, "My Inventory", 3, (short)FolderType.Root);
        b.AddFolder(Clothing, Root, "Clothing", 7, (short)FolderType.Clothing);
        b.AddFolder(Outfits, Clothing, "Outfits", 2);
        b.AddFolder(Party, Outfits, "Party", 5);
        return b;
    }

    [Fact]
    public async Task depth_in_the_query_reaches_the_router_over_a_real_server()
    {
        var server = Start(Inventory());
        try
        {
            var d0 = await Send(server, HttpMethod.Get, $"/category/{Clothing}/children?depth=0");
            var d1 = await Send(server, HttpMethod.Get, $"/category/{Clothing}/children?depth=1");

            Assert.Equal(HttpStatusCode.OK, d0.Status);
            Assert.Equal(HttpStatusCode.OK, d1.Status);
            Assert.False(Child(d0.Body, Outfits).ContainsKey("_embedded"), "depth 0 does not expand the child");
            Assert.True(Child(d1.Body, Outfits).ContainsKey("_embedded"), "depth 1 expands the child");
        }
        finally { server.Stop(); }
    }

    [Fact]
    public async Task a_create_retried_with_the_same_tid_is_applied_once_over_a_real_server()
    {
        var backend = Inventory();
        var server = Start(backend);
        try
        {
            var tid = UUID.Random();
            var path = $"/category/{Clothing}?tid={tid}";
            var body = new OSDMap
            {
                ["categories"] = new OSDArray { new OSDMap { ["name"] = "Retried Folder", ["type_default"] = -1 } },
            };

            var first = await Send(server, HttpMethod.Post, path, body);
            var second = await Send(server, HttpMethod.Post, path, body);

            Assert.Equal(HttpStatusCode.OK, first.Status);
            Assert.Equal(HttpStatusCode.OK, second.Status);
            Assert.Equal(tid, first.Body["tid"].AsUUID());
            Assert.Single(backend.Folders.Values, f => f.Name == "Retried Folder");
        }
        finally { server.Stop(); }
    }

    private static OSDMap Child(OSDMap body, UUID id) =>
        (OSDMap)((OSDMap)((OSDMap)body["_embedded"])["categories"])[id.ToString()];

    private static BaseHttpServer Start(FakeAisBackend backend)
    {
        TcpListener probe = new(IPAddress.Loopback, 0);
        probe.Start();
        uint port = (uint)((IPEndPoint)probe.LocalEndpoint).Port;
        probe.Stop();

        BaseHttpServer server = new(port) { ListenIPAddress = IPAddress.Loopback };
        server.AddSimpleStreamHandler(new AisHandler(Cap, Agent, backend), varPath: AISv3Module.VarPath);
        server.Start(false, false);
        return server;
    }

    private static async Task<(HttpStatusCode Status, OSDMap Body)> Send(BaseHttpServer server, HttpMethod verb, string path, OSDMap? body = null)
    {
        using HttpClient client = new() { Timeout = TimeSpan.FromSeconds(10) };
        using HttpRequestMessage request = new(verb, $"http://127.0.0.1:{server.Port}{Cap}{path}");
        if (body is not null)
            request.Content = new ByteArrayContent(OSDParser.SerializeLLSDXmlBytes(body))
            {
                Headers = { { "Content-Type", "application/llsd+xml" } },
            };
        using HttpResponseMessage response = await client.SendAsync(request);
        byte[] bytes = await response.Content.ReadAsByteArrayAsync();
        OSDMap map = bytes.Length > 0 && OSDParser.DeserializeLLSDXml(bytes) is OSDMap m ? m : new OSDMap();
        return (response.StatusCode, map);
    }
}
