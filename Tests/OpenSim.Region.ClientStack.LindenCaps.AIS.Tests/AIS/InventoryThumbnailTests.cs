/* Copyright (c) 2026 OpenSim contributors
 *
 * This Source Code Form is subject to the terms of the Mozilla Public
 * License, v. 2.0. If a copy of the MPL was not distributed with this
 * file, You can obtain one at https://mozilla.org/MPL/2.0/.
 */

using System.Buffers.Binary;
using OpenMetaverse;
using OpenMetaverse.StructuredData;
using OpenSim.Framework.Servers.HttpServer;
using OpenSim.Region.ClientStack.LindenCaps.AIS;
using OpenSim.Tests.Common;
using Xunit;

namespace OpenSim.Region.ClientStack.LindenCaps.AIS.Tests;

public class InventoryThumbnailTests
{
    [Fact]
    public void LegacyItemFetch_AlsoCarriesThumbnailAndFavorite()
    {
        var item = Inventory().Items[Item];
        item.ThumbnailID = Asset;
        item.IsFavorite = true;
        var xml = LLSDxmlEncode2.Start(4096);
        item.ToLLSDxml(xml);
        var map = Assert.IsType<OSDMap>(OSDParser.DeserializeLLSDXml(LLSDxmlEncode2.End(xml)));

        Assert.Equal(Asset, Assert.IsType<OSDMap>(map["thumbnail"])["asset_id"].AsUUID());
        Assert.True(Assert.IsType<OSDMap>(map["favorite"])["toggled"].AsBoolean());
    }
    private const string Path = "/thumbnail-test";
    private static readonly UUID Owner = UUID.Random();
    private static readonly UUID Root = UUID.Random();
    private static readonly UUID Item = UUID.Random();
    private static readonly UUID Asset = UUID.Random();
    private sealed class Request : TestOSHttpRequest, IOSHttpRequest
    {
        public new string HttpMethod { get; set; } = "POST";
    }
    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now = DateTimeOffset.UtcNow;
        public override DateTimeOffset GetUtcNow() => Now;
    }
    private static FakeAisBackend Inventory()
    {
        var inventory = new FakeAisBackend(Owner);
        inventory.AddFolder(Root, UUID.Zero, "Root");
        inventory.AddItem(Item, Root, "Original name");
        return inventory;
    }
    private static (int Status, OSDMap Body) Send(InventoryThumbnailHandler handler, string path, byte[] bytes)
    {
        var request = new Request { Url = new Uri("http://sim.test" + path), InputStream = new MemoryStream(bytes) };
        var response = new TestOSHttpResponse();
        handler.Handle(request, response);
        Assert.Equal("application/llsd+xml", response.ContentType);
        return (response.StatusCode, Assert.IsType<OSDMap>(OSDParser.DeserializeLLSDXml(response.RawBuffer)));
    }
    private static byte[] Target(bool folder = false) => OSDParser.SerializeLLSDXmlBytes(
        new OSDMap { [folder ? "category_id" : "item_id"] = folder ? Root : Item });
    // Header-only data: the injected decoder determines validity in the protocol tests.
    private static byte[] Header(uint width = 128, uint height = 128)
    {
        var bytes = new byte[51];
        BinaryPrimitives.WriteUInt32BigEndian(bytes, 0xff4fff51);
        BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(8), width);
        BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(12), height);
        BinaryPrimitives.WriteUInt16BigEndian(bytes.AsSpan(40), 3);
        return bytes;
    }
    private static string Uploader(InventoryThumbnailHandler handler, bool folder = false)
    {
        var result = Send(handler, Path, Target(folder));
        Assert.Equal(200, result.Status);
        Assert.Equal("upload", result.Body["state"].AsString());
        return new Uri(result.Body["uploader"].AsString()).AbsolutePath;
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Upload_ItemOrFolder_StoresMetadataAndConsumesTicket(bool folder)
    {
        var inventory = Inventory();
        int stores = 0;
        var handler = new InventoryThumbnailHandler(Path, "http://sim.test" + Path, Owner, inventory,
            _ => { stores++; return Asset; }, _ => true);
        var url = Uploader(handler, folder);
        inventory.Items[Item].Name = "Renamed while uploading";

        var result = Send(handler, url, Header());

        Assert.Equal(200, result.Status);
        Assert.Equal("complete", result.Body["state"].AsString());
        Assert.Equal(Asset, result.Body["new_asset"].AsUUID());
        Assert.Equal(Asset, folder ? inventory.Folders[Root].ThumbnailID : inventory.Items[Item].ThumbnailID);
        Assert.Equal("Renamed while uploading", inventory.Items[Item].Name);
        Assert.Equal(404, Send(handler, url, Header()).Status);
        Assert.Equal(1, stores);
    }

    [Fact]
    public void Upload_ExpiredTicket_IsRefusedAndCapacityIsReclaimed()
    {
        var clock = new Clock();
        var handler = new InventoryThumbnailHandler(Path, "http://sim.test" + Path, Owner, Inventory(),
            _ => throw new InvalidOperationException("must not store"), _ => true, clock);
        var url = Uploader(handler);
        for (int i = 1; i < InventoryThumbnailHandler.MaxPendingUploads; i++) Uploader(handler);
        Assert.Equal(429, Send(handler, Path, Target()).Status);
        clock.Now += InventoryThumbnailHandler.UploadLifetime;

        Assert.Equal(404, Send(handler, url, Header()).Status);
        Assert.Equal(200, Send(handler, Path, Target()).Status);
    }

    [Fact]
    public void Upload_RemovedTarget_IsRefusedBeforeAssetStorage()
    {
        var inventory = Inventory();
        var handler = new InventoryThumbnailHandler(Path, "http://sim.test" + Path, Owner, inventory,
            _ => throw new InvalidOperationException("must not store"), _ => true);
        var url = Uploader(handler);
        inventory.Items.Remove(Item);

        Assert.Equal(404, Send(handler, url, Header()).Status);
    }

    [Theory]
    [InlineData(0, 400)]
    [InlineData(1, 400)]
    [InlineData(2, 413)]
    [InlineData(3, 400)]
    public void Upload_InvalidImage_DoesNotStore(int kind, int expectedStatus)
    {
        var handler = new InventoryThumbnailHandler(Path, "http://sim.test" + Path, Owner, Inventory(),
            _ => throw new InvalidOperationException("must not store"), _ => kind != 3);
        var url = Uploader(handler);
        var data = kind switch { 0 => new byte[20], 1 => Header(4096), 2 => new byte[InventoryThumbnailHandler.MaxImageBytes + 1], _ => Header() };

        Assert.Equal(expectedStatus, Send(handler, url, data).Status);
        Assert.Equal(404, Send(handler, url, Header()).Status);
    }

    [Fact]
    public void Begin_ForeignInventory_IsRefused()
    {
        var inventory = Inventory();
        inventory.Items[Item].Owner = UUID.Random();
        var handler = new InventoryThumbnailHandler(Path, "http://sim.test" + Path, Owner, inventory, _ => Asset, _ => true);

        Assert.Equal(404, Send(handler, Path, Target()).Status);
    }

    [Fact]
    public void Upload_StorageFailure_DoesNotReportSuccess()
    {
        var handler = new InventoryThumbnailHandler(Path, "http://sim.test" + Path, Owner, Inventory(), _ => UUID.Zero, _ => true);
        var result = Send(handler, Uploader(handler), Header());

        Assert.Equal(500, result.Status);
        Assert.Equal("error", result.Body["state"].AsString());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TaskUpload_RechecksEditPermissionBeforeStoring(bool revoked)
    {
        var task = UUID.Random();
        bool mayEdit = true;
        UUID saved = UUID.Zero;
        int stores = 0;
        var handler = new InventoryThumbnailHandler(Path, "http://sim.test" + Path, Owner, Inventory(),
            _ => { stores++; return Asset; }, _ => true,
            canEditTask: (t, item) => mayEdit && t == task && item == Item,
            updateTask: (t, item, asset) => { saved = asset; return true; });
        var body = new OSDMap { ["item_id"] = Item, ["task_id"] = task };
        var begin = Send(handler, Path, OSDParser.SerializeLLSDXmlBytes(body));
        Assert.Equal(200, begin.Status);
        mayEdit = !revoked;

        var uploaded = Send(handler, new Uri(begin.Body["uploader"].AsString()).AbsolutePath, Header());

        Assert.Equal(revoked ? 404 : 200, uploaded.Status);
        Assert.Equal(revoked ? UUID.Zero : Asset, saved);
        Assert.Equal(revoked ? 0 : 1, stores);
    }

    [Fact]
    public void Dimensions_Jp2Container_ReadsCodestream()
    {
        var header = Header();
        var jp2 = new byte[20 + header.Length];
        BinaryPrimitives.WriteUInt32BigEndian(jp2, 12);
        BinaryPrimitives.WriteUInt32BigEndian(jp2.AsSpan(4), 0x6a502020);
        BinaryPrimitives.WriteUInt32BigEndian(jp2.AsSpan(12), (uint)(8 + header.Length));
        BinaryPrimitives.WriteUInt32BigEndian(jp2.AsSpan(16), 0x6a703263);
        header.CopyTo(jp2, 20);

        Assert.True(InventoryThumbnailHandler.HasThumbnailDimensions(jp2));
        BinaryPrimitives.WriteUInt32BigEndian(jp2.AsSpan(12), uint.MaxValue);
        Assert.False(InventoryThumbnailHandler.HasThumbnailDimensions(jp2));
    }

    [Fact]
    public void Upload_RealJpeg2000_UsesRegionDecoderAndReturnsStoredAsset()
    {
        using var bitmap = new SkiaSharp.SKBitmap(128, 128, SkiaSharp.SKColorType.Bgra8888, SkiaSharp.SKAlphaType.Premul);
        bitmap.Erase(SkiaSharp.SKColors.Blue);
        Assert.True(OpenSim.Framework.SkiaImageUtils.TryEncodeToJ2KLossless(bitmap, out var bytes));
        var decoder = new OpenSim.Region.CoreModules.Agent.TextureSender.J2KDecoderModule();
        byte[] stored = null;
        var handler = new InventoryThumbnailHandler(Path, "http://sim.test" + Path, Owner, Inventory(),
            data => { stored = data; return Asset; },
            data => { using var image = decoder.DecodeToImage(data); return image?.Width == 128 && image.Height == 128; });

        var result = Send(handler, Uploader(handler), bytes);

        Assert.Equal(200, result.Status);
        Assert.Equal(Asset, result.Body["new_asset"].AsUUID());
        Assert.Equal(bytes, stored);
    }
}
