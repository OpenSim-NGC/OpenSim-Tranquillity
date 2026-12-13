using System;
using System.Buffers.Binary;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Threading.Tasks;
using OpenMetaverse;
using OpenMetaverse.StructuredData;
using OpenSim.Framework.Servers.HttpServer;
using OpenSim.Region.ClientStack.LindenCaps.AIS;
using Xunit;

namespace OpenSim.Region.ClientStack.LindenCaps.AIS.Tests;

/// <summary>
/// The viewer's thumbnail upload, sent over a real socket to a real BaseHttpServer with the cap registered as
/// AISv3Module registers it (a var-path handler at "/" + a random UUID). The viewer's first POST goes to the cap
/// URL itself; the server used to look var-path handlers up only when more path followed, so that POST was a 404.
/// </summary>
public class InventoryThumbnailRealHttpServerTests
{
    private static readonly UUID Owner = UUID.Random();
    private static readonly UUID Root = UUID.Random();
    private static readonly UUID Item = UUID.Random();
    private static readonly UUID Asset = UUID.Random();

    [Theory]
    [InlineData("")]
    [InlineData("/")]
    public async Task the_viewers_upload_reaches_the_cap_url_itself_over_a_real_server(string trailing)
    {
        var inventory = new FakeAisBackend(Owner);
        inventory.AddFolder(Root, UUID.Zero, "Root");
        inventory.AddItem(Item, Root, "Item");

        TcpListener probe = new(IPAddress.Loopback, 0);
        probe.Start();
        uint port = (uint)((IPEndPoint)probe.LocalEndpoint).Port;
        probe.Stop();

        string path = "/" + UUID.Random();
        string capUrl = $"http://127.0.0.1:{port}{path}";
        BaseHttpServer server = new(port) { ListenIPAddress = IPAddress.Loopback };
        server.AddSimpleStreamHandler(new InventoryThumbnailHandler(path, capUrl, Owner, inventory, _ => Asset, _ => true),
            varPath: true);
        server.Start(false, false);
        try
        {
            using HttpClient client = new() { Timeout = TimeSpan.FromSeconds(10) };

            // stage 1: the viewer names the item at the cap URL itself
            var begin = await Post(client, capUrl + trailing, OSDParser.SerializeLLSDXmlBytes(new OSDMap { ["item_id"] = Item }));
            Assert.Equal(HttpStatusCode.OK, begin.Status);
            Assert.Equal("upload", begin.Body["state"].AsString());

            // stage 2: the image goes to the uploader URL it was given
            var done = await Post(client, begin.Body["uploader"].AsString(), Header());
            Assert.Equal(HttpStatusCode.OK, done.Status);
            Assert.Equal("complete", done.Body["state"].AsString());
            Assert.Equal(Asset, inventory.Items[Item].ThumbnailID);
        }
        finally { server.Stop(); }
    }

    [Fact]
    public async Task a_path_no_handler_owns_is_still_404()
    {
        TcpListener probe = new(IPAddress.Loopback, 0);
        probe.Start();
        uint port = (uint)((IPEndPoint)probe.LocalEndpoint).Port;
        probe.Stop();

        BaseHttpServer server = new(port) { ListenIPAddress = IPAddress.Loopback };
        server.AddSimpleStreamHandler(new InventoryThumbnailHandler("/" + UUID.Random(), "http://unused", Owner,
            new FakeAisBackend(Owner), _ => Asset, _ => true), varPath: true);
        server.Start(false, false);
        try
        {
            using HttpClient client = new() { Timeout = TimeSpan.FromSeconds(10) };
            var other = await Post(client, $"http://127.0.0.1:{port}/{UUID.Random()}", Array.Empty<byte>());
            Assert.Equal(HttpStatusCode.NotFound, other.Status);
        }
        finally { server.Stop(); }
    }

    private static async Task<(HttpStatusCode Status, OSDMap Body)> Post(HttpClient client, string url, byte[] bytes)
    {
        using var content = new ByteArrayContent(bytes);
        content.Headers.TryAddWithoutValidation("Content-Type", "application/llsd+xml");
        using HttpResponseMessage response = await client.PostAsync(url, content);
        byte[] body = await response.Content.ReadAsByteArrayAsync();
        OSDMap map = body.Length > 0 && OSDParser.DeserializeLLSDXml(body) is OSDMap m ? m : new OSDMap();
        return (response.StatusCode, map);
    }

    // Header-only J2K codestream: the injected validator accepts it, as in InventoryThumbnailTests.
    private static byte[] Header(uint width = 128, uint height = 128)
    {
        var bytes = new byte[51];
        BinaryPrimitives.WriteUInt32BigEndian(bytes, 0xff4fff51);
        BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(8), width);
        BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(12), height);
        BinaryPrimitives.WriteUInt16BigEndian(bytes.AsSpan(40), 3);
        return bytes;
    }
}
