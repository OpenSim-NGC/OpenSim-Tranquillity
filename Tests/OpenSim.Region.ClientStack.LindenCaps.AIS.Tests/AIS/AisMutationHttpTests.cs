/* Copyright (c) 2026 Legion Builds
 *
 * This Source Code Form is subject to the terms of the Mozilla Public
 * License, v. 2.0. If a copy of the MPL was not distributed with this
 * file, You can obtain one at https://mozilla.org/MPL/2.0/.
 */

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using Xunit;
using OpenMetaverse;
using OpenMetaverse.StructuredData;
using OpenSim.Framework;
using OpenSim.Region.ClientStack.LindenCaps.AIS;
using OpenSim.Tests.Common;

namespace OpenSim.Region.ClientStack.LindenCaps.AIS.Tests;

/// <summary>
/// The A2 mutations driven over HTTP: PATCH and DELETE on a single item or category, asserting the delta envelope
/// the viewer actually applies (AIS-V3-SPEC.md §1d-bis) rather than just a 200. The cases that matter are the
/// ones where a plausible-looking response would be silently useless: an update that omits
/// <c>_updated_category_versions</c> is discarded by the viewer, a version read before the write is stale, and a
/// removal under the wrong key does nothing.
/// </summary>
public class AisMutationHttpTests
{
    private const string Cap = "/CAP/0a1b2c3d-0000-4000-8000-000000000000";
    private static readonly UUID Agent = new("aaaaaaaa-aaaa-4aaa-8aaa-aaaaaaaaaaaa");

    private static readonly UUID Root = new("00000000-0000-4000-8000-000000000001");
    private static readonly UUID Clothing = new("11111111-1111-4111-8111-111111111111");
    private static readonly UUID Outfits = new("66666666-6666-4666-8666-666666666666");
    private static readonly UUID Party = new("77777777-7777-4777-8777-777777777771");
    private static readonly UUID Shirt = new("22222222-2222-4222-8222-222222222222");
    private static readonly UUID PartyHat = new("33333333-3333-4333-8333-333333333331");

    internal sealed class MutTestRequest : OpenSim.Framework.Servers.HttpServer.IOSHttpRequest
    {
        /// <summary>
        /// The body is <see cref="OSD"/>, not <see cref="OSDMap"/>. It used to be <c>OSDMap</c>, and that
        /// narrowing was not harmless: the one caller with a non-map body wrote <c>body as OSDMap</c> to satisfy
        /// it, which silently became <c>null</c> and sent <b>no body at all</b>. A slam body is a bare LLSD
        /// <b>array</b> (<c>llappearancemgr.cpp:2209-2245</c>) — so the one shape the viewer really sends was
        /// exactly the shape this harness could not express.
        /// </summary>
        public MutTestRequest(string verb, string url, OSD body = null)
        {
            HttpMethod = verb;
            Url = new Uri("http://sim.test" + url);
            RawUrl = url;
            InputStream = body is null ? new MemoryStream() : new MemoryStream(OSDParser.SerializeLLSDXmlBytes(body));
        }
        public string HttpMethod { get; }
        public Uri Url { get; }
        public string RawUrl { get; }
        public string UriPath => Url.AbsolutePath;
        public Stream InputStream { get; set; }
        public System.Collections.Specialized.NameValueCollection Headers { get; } = new();
        public bool HasEntityBody => InputStream.Length > 0;
        public long ContentLength => InputStream.Length;
        public long ContentLength64 => InputStream.Length;
        public string ContentType => "application/llsd+xml";
        public string[] AcceptTypes => Array.Empty<string>();
        public System.Text.Encoding ContentEncoding => System.Text.Encoding.UTF8;
        public bool IsSecured => false;
        public bool KeepAlive => false;
        public System.Collections.Specialized.NameValueCollection QueryString => throw new NotImplementedException();
        public System.Collections.Hashtable Query => throw new NotImplementedException();
        public HashSet<string> QueryFlags => throw new NotImplementedException();
        public Dictionary<string, string> QueryAsDictionary => throw new NotImplementedException();
        public IPEndPoint RemoteIPEndPoint => new(IPAddress.Loopback, 1);
        public IPEndPoint LocalIPEndPoint => new(IPAddress.Loopback, 2);
        public string UserAgent => "test";
        public double ArrivalTS => 0;
    }

    /// <summary>Root ├ Clothing (shirt) ├ Outfits ├ Party (party hat).</summary>
    private static FakeAisBackend Inventory()
    {
        var b = new FakeAisBackend(Agent);
        b.AddFolder(Root, UUID.Zero, "My Inventory", 3, (short)FolderType.Root);
        b.AddFolder(Clothing, Root, "Clothing", 7, (short)FolderType.Clothing);
        b.AddFolder(Outfits, Clothing, "Outfits", 2);
        b.AddFolder(Party, Outfits, "Party", 5);
        b.AddItem(Shirt, Clothing, "Blue Shirt");
        b.AddItem(PartyHat, Party, "Party Hat");
        return b;
    }

    private static (int Status, OSDMap Body) Send(FakeAisBackend backend, string verb, string path, OSD body = null, AisMode mode = AisMode.Inventory, AisHandler handler = null)
    {
        handler ??= new AisHandler(Cap, Agent, backend, mode);
        var response = new TestOSHttpResponse();
        handler.Handle(new MutTestRequest(verb, Cap + path, body), response);
        Assert.Equal("application/llsd+xml", response.ContentType);
        var parsed = OSDParser.DeserializeLLSDXml(response.RawBuffer);
        Assert.True(parsed is OSDMap, "the viewer forces 500 on a non-map body (llaisapi.cpp:882-885)");
        return (response.StatusCode, (OSDMap)parsed);
    }

    private static OSDMap Versions(OSDMap body)
    {
        Assert.True(body.ContainsKey("_updated_category_versions"), "without this key the viewer skips the folder entirely: 'Skipping version increment for non-updated category' (llaisapi.cpp:1625-1629)");
        return (OSDMap)body["_updated_category_versions"];
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void CreateInventory_RetryWithSameTransaction_ReplaysWithoutDuplicateWrites(bool failPartway)
    {
        var backend = Inventory();
        var handler = new AisHandler(Cap, Agent, backend);
        var path = $"/category/{Party}?tid={UUID.Random()}";
        var request = new OSDMap { ["categories"] = new OSDArray
        {
            new OSDMap { ["name"] = "First", ["type_default"] = -1 },
            new OSDMap { ["name"] = "Second", ["type_default"] = -1 },
        }};
        if (failPartway) backend.AddFolderGate = folder => folder.Name != "Second";
        var first = Send(backend, "POST", path, request, handler: handler);
        int writes = backend.Writes.Count;

        var retry = Send(backend, "POST", path, request, handler: handler);

        Assert.Equal(failPartway ? 500 : 200, first.Status);
        Assert.Equal(first.Status, retry.Status);
        Assert.Equal(OSDParser.SerializeLLSDXmlString(first.Body), OSDParser.SerializeLLSDXmlString(retry.Body));
        Assert.Equal(writes, backend.Writes.Count);
        request["categories"] = new OSDArray { new OSDMap { ["name"] = "Different" } };
        Assert.Equal(409, Send(backend, "POST", path, request, handler: handler).Status);
        Assert.Equal(writes, backend.Writes.Count);
    }

    [Theory]
    [InlineData("categories")]
    [InlineData("links")]
    public void CreateInventory_MalformedLaterEntry_RefusesBeforeAnyWrite(string key)
    {
        var backend = Inventory();
        var body = new OSDMap { [key] = new OSDArray { new OSDMap { ["name"] = "Valid", ["linked_id"] = Shirt, ["type"] = (int)AssetType.Link }, OSD.FromInteger(7) } };
        var (status, _) = Send(backend, "POST", $"/category/{Party}", body);
        Assert.Equal(400, status);
        Assert.Empty(backend.Writes);
    }

    // ------------------------------------------------------------------ PATCH /item

    [Fact]
    public void patching_an_item_name_returns_the_item_as_content_with_its_parents_new_version()
    {
        var b = Inventory();
        var before = b.Folders[Clothing].Version;

        var (status, body) = Send(b, "PATCH", $"/item/{Shirt}", new OSDMap { ["name"] = "Red Shirt" });

        Assert.Equal(200, status);
        Assert.Equal("Red Shirt", b.Items[Shirt].Name);

        // there is no "updated" delta key: an updated item is top-level content (§1d-bis)
        Assert.Equal(Shirt, body["item_id"].AsUUID());
        Assert.Equal(Clothing, body["parent_id"].AsUUID());
        Assert.Equal("Red Shirt", body["name"].AsString());
        Assert.False(body.ContainsKey("_updated_items"), "no such key exists in the viewer");

        var versions = Versions(body);
        Assert.True(versions.ContainsKey(Clothing.ToString()), "the parent must be listed or the update is discarded");
        Assert.Equal(before + 1, versions[Clothing.ToString()].AsInteger());
    }

    [Fact]
    public void the_reported_version_is_read_after_the_write_not_before()
    {
        // a backend that bumps again underneath the handler proves the version is not cached from before the write
        var b = Inventory();
        b.OnWrite = () => b.Folders[Clothing].Version += 10;

        var (_, body) = Send(b, "PATCH", $"/item/{Shirt}", new OSDMap { ["name"] = "Green Shirt" });

        Assert.Equal(b.Folders[Clothing].Version, Versions(body)[Clothing.ToString()].AsInteger());
    }

    /// <summary>
    /// The viewer sends the item's whole <c>asLLSD</c> map (<c>llviewerinventory.cpp:435-454</c>), so a
    /// body is mostly keys carrying values that have not changed. <c>created_at</c> and the invariants
    /// <c>type</c> / <c>inv_type</c> are ignored rather than refused, because refusing would fail every ordinary
    /// rename; <c>item_id</c> and <c>parent_id</c> repeating what the item already has are no change at all.
    /// A16 moved <c>asset_id</c>, <c>hash_id</c> and <c>permissions</c> out of this set; the two here are still
    /// no-ops for their own reasons — an unknown transaction has no asset yet, and <c>owner_mask</c> is not a
    /// client-settable field. A <c>thumbnail</c> or <c>favorite</c> that asks for a value is a change this
    /// tree cannot store, and is refused (see the PATCH field-refusal tests below); absent, as here, it is fine.
    /// </summary>
    [Fact]
    public void a_patch_carrying_fields_this_tree_cannot_store_is_ignored_not_refused()
    {
        var b = Inventory();
        var body = new OSDMap
        {
            ["name"] = "Renamed",
            ["item_id"] = Shirt,
            ["parent_id"] = Clothing,
            ["hash_id"] = UUID.Random(),
            ["type"] = 5,
            ["inv_type"] = 18,
            ["created_at"] = 1756900000,
            ["permissions"] = new OSDMap { ["owner_mask"] = 0 },
        };

        var (status, response) = Send(b, "PATCH", $"/item/{Shirt}", body);

        Assert.Equal(200, status);
        Assert.Equal("Renamed", b.Items[Shirt].Name);
        Assert.Equal(0x7fffffffu, b.Items[Shirt].CurrentPermissions);
        Assert.Equal(Shirt, response["item_id"].AsUUID());
    }

    [Fact]
    public void patching_sale_info_and_flags_is_applied()
    {
        var b = Inventory();
        var (status, _) = Send(b, "PATCH", $"/item/{Shirt}", new OSDMap
        {
            ["sale_info"] = new OSDMap { ["sale_price"] = 250, ["sale_type"] = 2 },
            ["flags"] = 4,
        });
        Assert.Equal(200, status);
        Assert.Equal(250, b.Items[Shirt].SalePrice);
        Assert.Equal(2, b.Items[Shirt].SaleType);
        Assert.Equal(4u, b.Items[Shirt].Flags);
    }

    [Theory]
    [InlineData("not", 0)]
    [InlineData("orig", 1)]
    [InlineData("copy", 2)]
    [InlineData("cntn", 3)]
    public void UpdateItem_ViewerSaleTypeName_PreservesSaleOnRename(string saleType, byte expected)
    {
        var backend = Inventory();
        backend.Items[Shirt].SaleType = expected;
        backend.Items[Shirt].SalePrice = 250;

        // LLInventoryItem::asLLSD uses LLSaleInfo::asLLSD, which emits names, not numbers.
        var (status, response) = Send(backend, "PATCH", $"/item/{Shirt}", new OSDMap
        {
            ["name"] = "Renamed shirt",
            ["sale_info"] = new OSDMap { ["sale_type"] = saleType, ["sale_price"] = 250 },
        });

        Assert.Equal(200, status);
        Assert.Equal(expected, backend.Items[Shirt].SaleType);
        Assert.Equal(expected, ((OSDMap)response["sale_info"])["sale_type"].AsInteger());
        Assert.Equal(250, backend.Items[Shirt].SalePrice);
        Assert.Equal("Renamed shirt", backend.Items[Shirt].Name);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void UpdateMetadata_ThumbnailAndFavorite_RoundTripAndClear(bool folder)
    {
        var backend = Inventory();
        var path = folder ? $"/category/{Clothing}" : $"/item/{Shirt}";
        var thumbnail = UUID.Random();

        var (status, saved) = Send(backend, "PATCH", path, new OSDMap
        {
            ["thumbnail"] = new OSDMap { ["asset_id"] = thumbnail.ToString() },
            ["favorite"] = new OSDMap { ["toggled"] = true },
        });

        Assert.Equal(200, status);
        Assert.Equal(thumbnail, ((OSDMap)saved["thumbnail"])["asset_id"].AsUUID());
        Assert.True(((OSDMap)saved["favorite"])["toggled"].AsBoolean());

        var (clearStatus, cleared) = Send(backend, "PATCH", path, new OSDMap
        {
            ["thumbnail"] = new OSD(),
            ["favorite"] = new OSD(),
        });

        Assert.Equal(200, clearStatus);
        Assert.Equal(UUID.Zero, ((OSDMap)cleared["thumbnail"])["asset_id"].AsUUID());
        Assert.False(((OSDMap)cleared["favorite"])["toggled"].AsBoolean());
    }

    // ------------------------------------------------------------------ A16: the asset id

    /// <summary>
    /// An asset named directly in <c>asset_id</c> must be the resident's own upload of the item's type; any other
    /// is refused whole, and the item keeps its asset. (A viewer sends <c>hash_id</c>, never a changed asset_id.)
    /// </summary>
    [Fact]
    public void patching_asset_id_to_an_asset_that_is_not_the_residents_is_refused()
    {
        var b = Inventory();
        var others = UUID.Random();
        b.OthersAssets.Add(others);
        var before = b.Items[Shirt].AssetID;
        var versionBefore = b.Folders[Clothing].Version;

        var (status, body) = Send(b, "PATCH", $"/item/{Shirt}", new OSDMap { ["name"] = "Mine now", ["asset_id"] = others });

        Assert.Equal((int)HttpStatusCode.Forbidden, status);
        Assert.False(body.ContainsKey("_updated_category_versions"), "a refusal reports no folder version");
        Assert.Equal(before, b.Items[Shirt].AssetID);
        Assert.NotEqual("Mine now", b.Items[Shirt].Name);
        Assert.Empty(b.Writes);
        Assert.Equal(versionBefore, b.Folders[Clothing].Version);
    }

    /// <summary>
    /// The A16 defect, reproduced. A wearable save uploads a new asset and then PATCHes the item; the PATCH
    /// answered 200 and the item kept its old asset, so the edit survived only in the viewer's cache. Live on
    /// 2026-09-05: asset 44f77403 uploaded at 16:27:24,899, PATCH of item e2c03d62 answered 200 at :24,958, and
    /// the row still read 637022fb. The legacy UDP path did persist it, which is what made the bug look
    /// intermittent.
    /// </summary>
    [Fact]
    public void patching_asset_id_persists_it()
    {
        var b = Inventory();
        var uploaded = UUID.Random();
        var before = b.Items[Shirt].AssetID;
        var versionBefore = b.Folders[Clothing].Version;

        var (status, body) = Send(b, "PATCH", $"/item/{Shirt}", new OSDMap { ["asset_id"] = uploaded });

        Assert.Equal(200, status);
        Assert.NotEqual(before, b.Items[Shirt].AssetID);
        Assert.Equal(uploaded, b.Items[Shirt].AssetID);
        Assert.Equal(uploaded, body["asset_id"].AsUUID());
        Assert.Equal(versionBefore + 1, Versions(body)[Clothing.ToString()].AsInteger());
    }

    /// <summary>
    /// The path a wearable save actually takes. <c>LLViewerInventoryItem::updateServer</c> erases
    /// <c>asset_id</c> from the body and sends <c>hash_id</c> — the xfer transaction id — in its place
    /// (<c>llviewerinventory.cpp:445-452</c>), so the server never sees an asset id at all and must ask the
    /// asset-transaction module which asset that transaction produced.
    /// </summary>
    [Fact]
    public void patching_hash_id_resolves_the_transaction_to_the_uploaded_asset()
    {
        var b = Inventory();
        var transaction = UUID.Random();
        var uploaded = UUID.Random();
        b.Transactions[transaction] = uploaded;
        var versionBefore = b.Folders[Clothing].Version;

        var (status, body) = Send(b, "PATCH", $"/item/{Shirt}", new OSDMap { ["hash_id"] = transaction });

        Assert.Equal(200, status);
        Assert.Equal(uploaded, b.Items[Shirt].AssetID);
        Assert.Equal(uploaded, body["asset_id"].AsUUID());
        Assert.Equal(versionBefore + 1, Versions(body)[Clothing.ToString()].AsInteger());
    }

    [Fact]
    public void the_map_fields_are_stored_before_the_transaction_is_handed_over()
    {
        // the legacy route's order: InventoryService.UpdateItem (Scene.Inventory.cs:576), then
        // HandleItemUpdateFromTransaction (:579-582), which stores again once the xfer completes
        var b = Inventory();
        var transaction = UUID.Random();
        b.Transactions[transaction] = UUID.Random();

        Send(b, "PATCH", $"/item/{Shirt}", new OSDMap { ["name"] = "Saved Shirt", ["hash_id"] = transaction });

        var order = b.Calls.Where(c => c.StartsWith("UpdateItem(") || c.StartsWith("ApplyAssetTransaction(")).ToList();
        Assert.StartsWith("UpdateItem(", order.First());
        Assert.Contains($"ApplyAssetTransaction({transaction})", order);
        Assert.Equal("Saved Shirt", b.Items[Shirt].Name);
    }

    [Fact]
    public void an_unresolvable_transaction_leaves_the_asset_alone_and_still_answers_200()
    {
        // a region with no transaction module, or the library: the item keeps what it had
        var b = Inventory();
        b.ResolvesTransactions = false;
        var before = b.Items[Shirt].AssetID;

        var (status, _) = Send(b, "PATCH", $"/item/{Shirt}", new OSDMap { ["hash_id"] = UUID.Random() });

        Assert.Equal(200, status);
        Assert.Equal(before, b.Items[Shirt].AssetID);
    }

    // ------------------------------------------------------------------ A19: a refused save is not a 200

    [Fact]
    public void a_refused_transaction_answers_403_and_does_not_bump_the_category_version()
    {
        // 2026-09-06 09:52:55: a wearable referencing a library texture was refused by the uploader
        // ("REJECTED update with texture 00000000-0000-2222-3333-100000001002 ... because they do not own the
        // texture") and the cap still answered "UpdateItem -> 200" with the item's asset unchanged. The viewer was
        // told the save had succeeded.
        var b = Inventory();
        var transaction = UUID.Random();
        b.RefusedTransactions.Add(transaction);
        var assetBefore = b.Items[Shirt].AssetID;
        var versionBefore = b.Folders[Clothing].Version;

        var (status, body) = Send(b, "PATCH", $"/item/{Shirt}", new OSDMap { ["hash_id"] = transaction });

        Assert.Equal(403, status);
        Assert.Equal(assetBefore, b.Items[Shirt].AssetID);
        Assert.False(body.ContainsKey("_updated_category_versions"), "a failed save must not advance the folder version the viewer holds, or its next fetch skips the folder "
            + "and it never sees the true state (llaisapi.cpp:1625-1629)");
        Assert.Equal(versionBefore, b.Folders[Clothing].Version);
    }

    [Fact]
    public void a_refused_transaction_does_not_fire_the_worn_wearable_rebake()
    {
        // The worn-asset hook is keyed on the asset actually changing, so a refusal must leave it silent - it did before this
        // fix and it must keep doing so, or a refused edit would cost a bake of an outfit that did not change.
        var b = Inventory();
        var transaction = UUID.Random();
        b.RefusedTransactions.Add(transaction);

        Send(b, "PATCH", $"/item/{Shirt}", new OSDMap { ["hash_id"] = transaction });

        Assert.Empty(b.AssetChanges);
    }

    [Fact]
    public void a_refused_transaction_still_leaves_the_body_fields_it_already_stored()
    {
        // The map fields are applied and stored before the transaction is handed over (the legacy route's order),
        // so a rename that travelled with a refused asset is already written. The 403 is about the ASSET; it does
        // not pretend the rest of the PATCH did not happen, and the viewer re-reads the item either way.
        var b = Inventory();
        var transaction = UUID.Random();
        b.RefusedTransactions.Add(transaction);

        var (status, _) = Send(b, "PATCH", $"/item/{Shirt}", new OSDMap
        {
            ["name"] = "Renamed Shirt",
            ["hash_id"] = transaction,
        });

        Assert.Equal(403, status);
        Assert.Equal("Renamed Shirt", b.Items[Shirt].Name);
    }

    [Fact]
    public void patching_permissions_applies_next_everyone_and_group_masked_by_base()
    {
        // set_default_permissions changes exactly these three and calls updateServer (llagentwearables.cpp:62-78)
        var b = Inventory();
        b.Items[Shirt].BasePermissions = 0x0000000e;   // copy | modify | transfer, nothing else
        b.Items[Shirt].NextPermissions = 0;
        b.Items[Shirt].EveryOnePermissions = 0;
        b.Items[Shirt].GroupPermissions = 0;

        var (status, _) = Send(b, "PATCH", $"/item/{Shirt}", new OSDMap
        {
            ["permissions"] = new OSDMap
            {
                ["next_owner_mask"] = unchecked((int)0xffffffff),
                ["everyone_mask"] = unchecked((int)0xffffffff),
                ["group_mask"] = 0x00000008,
            },
        });

        Assert.Equal(200, status);
        Assert.Equal(0x0000000eu, b.Items[Shirt].NextPermissions);
        Assert.Equal(0x0000000eu, b.Items[Shirt].EveryOnePermissions);
        Assert.Equal(0x00000008u, b.Items[Shirt].GroupPermissions);
    }

    [Fact]
    public void patching_permissions_never_takes_base_or_current_from_the_body()
    {
        var b = Inventory();
        var (status, _) = Send(b, "PATCH", $"/item/{Shirt}", new OSDMap
        {
            ["permissions"] = new OSDMap { ["base_mask"] = 0, ["owner_mask"] = 0, ["next_owner_mask"] = 8 },
        });
        Assert.Equal(200, status);
        Assert.Equal(0x7fffffffu, b.Items[Shirt].BasePermissions);
        Assert.Equal(0x7fffffffu, b.Items[Shirt].CurrentPermissions);
    }

    [Fact]
    public void patching_permissions_leaves_the_export_bit_as_it_stands()
    {
        var b = Inventory();
        b.Items[Shirt].BasePermissions = 0x7fffffff;
        b.Items[Shirt].EveryOnePermissions = 0;

        Send(b, "PATCH", $"/item/{Shirt}", new OSDMap
        {
            ["permissions"] = new OSDMap { ["everyone_mask"] = (int)OpenSim.Framework.PermissionMask.Export },
        });

        Assert.Equal(0u, b.Items[Shirt].EveryOnePermissions & (uint)OpenSim.Framework.PermissionMask.Export);
    }

    [Fact]
    public void a_patch_that_changes_nothing_writes_nothing()
    {
        var b = Inventory();
        var asset = b.Items[Shirt].AssetID;
        var version = b.Folders[Clothing].Version;

        var (status, _) = Send(b, "PATCH", $"/item/{Shirt}", new OSDMap
        {
            ["name"] = "Blue Shirt",
            ["asset_id"] = asset,
        });

        Assert.Equal(200, status);
        Assert.DoesNotContain($"UpdateItem({Shirt})", b.Calls);
        Assert.Equal(version, b.Folders[Clothing].Version);
    }

    [Fact]
    public void patching_an_unknown_item_is_404()
    {
        var (status, body) = Send(Inventory(), "PATCH", $"/item/{UUID.Random()}", new OSDMap { ["name"] = "x" });
        Assert.Equal((int)HttpStatusCode.NotFound, status);
        AssertErrorBody(body, 404);
    }

    // ------------------------------------------------------------------ PATCH /category

    [Fact]
    public void patching_a_category_lists_both_the_category_and_its_parent()
    {
        var b = Inventory();
        var (status, body) = Send(b, "PATCH", $"/category/{Outfits}", new OSDMap { ["name"] = "My Outfits" });

        Assert.Equal(200, status);
        Assert.Equal("My Outfits", b.Folders[Outfits].Name);
        Assert.Equal(Outfits, body["category_id"].AsUUID());
        Assert.Equal("My Outfits", body["name"].AsString());

        var versions = Versions(body);
        Assert.Equivalent(new[] { Outfits.ToString(), Clothing.ToString() }, versions.Keys, true);
    }

    [Fact]
    public void renaming_a_protected_system_folder_is_403_and_changes_nothing()
    {
        var b = Inventory();
        var (status, body) = Send(b, "PATCH", $"/category/{Clothing}", new OSDMap { ["name"] = "Not Clothing" });

        Assert.Equal((int)HttpStatusCode.Forbidden, status);
        AssertErrorBody(body, 403);
        Assert.Equal("Clothing", b.Folders[Clothing].Name);
        Assert.DoesNotContain(b.Calls, c => c.StartsWith("Update"));
    }

    [Fact]
    public void a_protected_folder_patch_that_repeats_its_name_is_still_applied()
    {
        // the viewer sends only thumbnail or favorite to a protected folder; a body that repeats the name is no rename
        var b = Inventory();
        var (status, _) = Send(b, "PATCH", $"/category/{Clothing}", new OSDMap
        {
            ["name"] = "Clothing",
            ["favorite"] = new OSDMap { ["toggled"] = true },
        });

        Assert.Equal(200, status);
        Assert.Equal("Clothing", b.Folders[Clothing].Name);
        Assert.True(b.Folders[Clothing].IsFavorite);
    }

    [Fact]
    public void patching_an_unknown_category_is_404()
    {
        var (status, body) = Send(Inventory(), "PATCH", $"/category/{UUID.Random()}", new OSDMap { ["name"] = "x" });
        Assert.Equal((int)HttpStatusCode.NotFound, status);
        AssertErrorBody(body, 404);
    }

    // ------------------------------------------------------------------ DELETE /item

    [Fact]
    public void deleting_an_item_reports_removed_items_and_the_parents_new_version()
    {
        var b = Inventory();
        var before = b.Folders[Clothing].Version;

        var (status, body) = Send(b, "DELETE", $"/item/{Shirt}");

        Assert.Equal(200, status);
        Assert.False(b.Items.ContainsKey(Shirt), "the item is gone");
        Assert.True(body.ContainsKey("_removed_items"));
        Assert.Equivalent(new[] { Shirt }, ((OSDArray)body["_removed_items"]).Select(o => o.AsUUID()), true);
        Assert.False(body.ContainsKey("item_id"), "a delete returns no content, only deltas");
        Assert.Equal(before + 1, Versions(body)[Clothing.ToString()].AsInteger());
    }

    [Fact]
    public void deleting_an_unknown_item_is_404()
    {
        var (status, body) = Send(Inventory(), "DELETE", $"/item/{UUID.Random()}");
        Assert.Equal((int)HttpStatusCode.NotFound, status);
        AssertErrorBody(body, 404);
    }

    // ------------------------------------------------------------------ DELETE /category

    [Fact]
    public void deleting_a_category_names_only_the_folder_and_lets_the_viewer_purge_its_descendents()
    {
        var b = Inventory();
        var before = b.Folders[Clothing].Version;

        var (status, body) = Send(b, "DELETE", $"/category/{Outfits}");

        Assert.Equal(200, status);
        Assert.False(b.Folders.ContainsKey(Outfits));
        Assert.False(b.Folders.ContainsKey(Party), "descendents are gone on the server");
        Assert.False(b.Items.ContainsKey(PartyHat));

        var removed = ((OSDArray)body["_categories_removed"]).Select(o => o.AsUUID()).ToList();
        Assert.Equivalent(new[] { Outfits }, removed, true);
        Assert.False(body.ContainsKey("_removed_items"), "the descendent item is not enumerated either");
        Assert.Equal(before + 1, Versions(body)[Clothing.ToString()].AsInteger());
        Assert.False(Versions(body).ContainsKey(Outfits.ToString()), "the deleted folder must not be listed: the viewer would dereference a category it has just removed (Ledger A-R6)");
    }

    /// <summary>
    /// A2b, replacing A2's 409: the handler passes onlyIfTrash: false through the IInventoryService overload
    /// added in A2b, so a folder outside Trash is deleted rather than silently skipped. The trash gate is armed
    /// on the backend here, so this fails if the handler ever stops passing the flag.
    /// </summary>
    [Fact]
    public void a_folder_outside_trash_is_deleted_because_the_handler_passes_only_if_trash_false()
    {
        var b = Inventory();
        b.DeleteFoldersOnlyIfTrash = true;   // armed: with onlyIfTrash true this folder would be skipped
        var before = b.Folders[Clothing].Version;

        var (status, body) = Send(b, "DELETE", $"/category/{Outfits}");

        Assert.Equal(200, status);
        Assert.False(b.Folders.ContainsKey(Outfits), "the folder is gone even though it was never in Trash");
        Assert.Contains("DeleteFolders[1, onlyIfTrash=False]", b.Calls);
        Assert.Equivalent(new[] { Outfits }, ((OSDArray)body["_categories_removed"]).Select(o => o.AsUUID()), true);
        Assert.Equal(before + 1, Versions(body)[Clothing.ToString()].AsInteger());
    }

    /// <summary>
    /// Protected folders are still refused, server side. The viewer refuses to send RemoveCategory for a folder
    /// whose type lookupIsProtectedType accepts (llviewerinventory.cpp:1557-1561), so this is defence in depth;
    /// the exact membership of that predicate is UNVERIFIED (llfoldertype.cpp is not a permitted read), so the
    /// server rule is "the root, or any system type except Outfit".
    /// </summary>
    [Fact]
    public void a_protected_folder_is_refused_with_403_and_nothing_is_deleted()
    {
        var b = Inventory();

        // a system-typed folder
        var (status, body) = Send(b, "DELETE", $"/category/{Clothing}");
        Assert.Equal((int)HttpStatusCode.Forbidden, status);
        AssertErrorBody(body, 403);
        Assert.True(b.Folders.ContainsKey(Clothing));
        Assert.False(b.Calls.Any(c => c.StartsWith("DeleteFolders")), "the backend is never asked");

        // the inventory root
        var (rootStatus, _) = Send(b, "DELETE", $"/category/{Root}");
        Assert.Equal((int)HttpStatusCode.Forbidden, rootStatus);
        Assert.True(b.Folders.ContainsKey(Root));
    }

    /// <summary>A saved outfit is ordinary user data and must stay deletable.</summary>
    [Fact]
    public void a_saved_outfit_folder_is_not_protected()
    {
        var b = Inventory();
        var outfit = new UUID("55555555-5555-4555-8555-555555555551");
        b.AddFolder(outfit, Outfits, "Beach Outfit", 1, (short)FolderType.Outfit);

        var (status, body) = Send(b, "DELETE", $"/category/{outfit}");

        Assert.Equal(200, status);
        Assert.False(b.Folders.ContainsKey(outfit));
        Assert.Equivalent(new[] { outfit }, ((OSDArray)body["_categories_removed"]).Select(o => o.AsUUID()), true);
    }

    /// <summary>
    /// A3 Part 0: the protected set is the viewer's own table, not a guess. Every type whose PROTECTED column is
    /// false in LLFolderDictionary (llfoldertype.cpp:85-127) must be deletable, and every other type - including
    /// one the viewer's table has never heard of, which lookupIsProtectedType defaults to protected (:154-162) -
    /// must be refused.
    /// </summary>
    [Theory]
    [InlineData((short)FolderType.None, false)]
    [InlineData((short)FolderType.Outfit, false)]
    [InlineData((short)FolderType.MarketplaceListings, false)]
    [InlineData((short)FolderType.MarkplaceStock, false)]
    [InlineData((short)55, false)]   // FT_MARKETPLACE_VERSION, which a retype may also set
    [InlineData((short)30, false)]
    [InlineData((short)FolderType.Clothing, true)]
    [InlineData((short)FolderType.Trash, true)]
    [InlineData((short)FolderType.CurrentOutfit, true)]
    [InlineData((short)FolderType.MyOutfits, true)]
    [InlineData((short)FolderType.Favorites, true)]
    [InlineData((short)FolderType.Settings, true)]
    [InlineData((short)FolderType.Suitcase, true)]
    public void the_protected_set_is_the_viewers_table(short folderType, bool expectRefused)
    {
        var b = Inventory();
        var id = new UUID("44444444-4444-4444-8444-44444444444" + (folderType < 0 ? "0" : "1"));
        b.AddFolder(id, Outfits, "subject", 1, folderType);

        var (status, _) = Send(b, "DELETE", $"/category/{id}");

        if (expectRefused)
        {
            Assert.Equal((int)HttpStatusCode.Forbidden, status);
            Assert.True(b.Folders.ContainsKey(id));
        }
        else
        {
            Assert.Equal(200, status);
            Assert.False(b.Folders.ContainsKey(id));
        }
    }

    /// <summary>
    /// The verification survives: a service that answers yes and really does nothing is a 500, not a false 200.
    /// A service that answers no is a refusal, and that is a 403 (<see cref="AisRefusedDeleteHttpTests"/>).
    /// </summary>
    [Fact]
    public void a_delete_the_service_did_not_perform_is_reported_as_a_failure()
    {
        var b = Inventory();
        b.DeletesClaimSuccessButDoNothing = true;   // DeleteFolders returns true and changes nothing

        var (status, body) = Send(b, "DELETE", $"/category/{Outfits}");

        Assert.Equal((int)HttpStatusCode.InternalServerError, status);
        AssertErrorBody(body, 500);
        Assert.True(b.Folders.ContainsKey(Outfits));
    }

    [Fact]
    public void a_delete_the_service_refuses_is_403()
    {
        var b = Inventory();
        b.AllowWrite = false;   // DeleteFolders returns false and changes nothing

        var (status, body) = Send(b, "DELETE", $"/category/{Outfits}");

        Assert.Equal((int)HttpStatusCode.Forbidden, status);
        AssertErrorBody(body, 403);
        Assert.True(b.Folders.ContainsKey(Outfits));
    }

    [Fact]
    public void deleting_an_unknown_category_is_404()
    {
        var (status, body) = Send(Inventory(), "DELETE", $"/category/{UUID.Random()}");
        Assert.Equal((int)HttpStatusCode.NotFound, status);
        AssertErrorBody(body, 404);
    }

    // ------------------------------------------------------------------ cross-cutting

    [Fact]
    public void tid_is_echoed_on_a_mutation()
    {
        var tid = UUID.Random();
        var (_, body) = Send(Inventory(), "DELETE", $"/item/{Shirt}?tid={tid}");
        Assert.Equal(tid, body["tid"].AsUUID());
    }

    [Fact]
    public void every_mutation_through_the_library_cap_is_405_and_changes_nothing()
    {
        foreach (var (verb, path) in new (string, string)[]
        {
            ("PATCH", $"/item/{Shirt}"), ("PATCH", $"/category/{Outfits}"),
            ("DELETE", $"/item/{Shirt}"), ("DELETE", $"/category/{Outfits}"),
        })
        {
            var b = Inventory();
            var (status, body) = Send(b, verb, path, new OSDMap { ["name"] = "hacked" }, AisMode.Library);
            Assert.Equal((int)HttpStatusCode.MethodNotAllowed, status);
            AssertErrorBody(body, 405);
            Assert.Equal("Blue Shirt", b.Items[Shirt].Name);
            Assert.Equal("Outfits", b.Folders[Outfits].Name);
            Assert.False(b.Calls.Any(c => c.StartsWith("Update") || c.StartsWith("Delete")), "the backend is never even asked");
        }
    }

    [Fact]
    public void a_service_that_refuses_the_write_is_a_500_not_a_silent_success()
    {
        var b = Inventory();
        b.AllowWrite = false;
        var (status, body) = Send(b, "PATCH", $"/item/{Shirt}", new OSDMap { ["name"] = "Nope" });
        Assert.Equal((int)HttpStatusCode.InternalServerError, status);
        AssertErrorBody(body, 500);
    }

    /// <summary>
    /// After A4 nothing in the spec answers 501 on the inventory cap except COPY, which belongs to the library
    /// cap. Purge, slam and create all landed in A3/A4.
    /// </summary>
    [Fact]
    public void the_previously_unimplemented_mutations_now_answer_properly()
    {
        var b = Inventory();
        foreach (var (verb, path, expected) in new (string, string, int)[]
        {
            ("DELETE", $"/category/{Outfits}/children", 200),   // purge (A4)
            ("PUT", $"/category/{Outfits}/links", 200),         // slam (A3)
            ("POST", $"/category/{Outfits}", 200),              // create (A3)
            ("COPY", $"/category/{Outfits}", 501),              // library-cap operation
        })
        {
            var handler = new AisHandler(Cap, Agent, b);
            var response = new TestOSHttpResponse();
            // The PUT case must send the bare array it builds. `body as OSDMap` used to stand here and turned it
            // into null, i.e. no body at all — see the remarks on MutTestRequest.
            var body = verb == "PUT" ? (OSD)new OSDArray() : new OSDMap();
            handler.Handle(new MutTestRequest(verb, Cap + path, body), response);
            Assert.Equal(expected, response.StatusCode);
        }
    }
    // ------------------------------------------------------------------ PATCH fields that are refused, not ignored

    // SL's published Inventory API v3 lists the fields a PATCH may set: Item-PATCH's modifyItem schema (asset_id,
    // name, sale_info, flags, desc, hash_id, permissions) and Category-PATCH's modifyCategory schema (name). Neither
    // has parent_id; moving is a separate MOVE verb (wiki.secondlife.com/wiki/Linden_Lab_Official:Inventory_API_v3,
    // "Item-MOVE", "Category-MOVE"), and the official viewer moves by the UDP MoveInventoryItem / MoveInventoryFolder
    // messages (llviewerinventory.cpp:558, :639). A PATCH that asks for a change this tree does not carry out is
    // answered 400 (the page's "Invalid request") and writes nothing, rather than 200 with the change dropped.

    /// <summary>A refusal: 400, the field named, no delta envelope (so no folder version moves on the client).</summary>
    private static void AssertRefusedNaming(int status, OSDMap body, string field)
    {
        Assert.Equal((int)HttpStatusCode.BadRequest, status);
        AssertErrorBody(body, 400);
        Assert.Contains(field, body["message"].AsString());
        Assert.False(body.ContainsKey("_updated_category_versions"), "a refusal reports no folder version");
    }

    [Fact]
    public void patching_an_item_with_a_new_parent_id_is_400_and_the_item_stays_where_it_was()
    {
        var b = Inventory();
        var clothingVersion = b.Folders[Clothing].Version;
        var partyVersion = b.Folders[Party].Version;

        var (status, body) = Send(b, "PATCH", $"/item/{Shirt}", new OSDMap { ["parent_id"] = Party });

        AssertRefusedNaming(status, body, "parent_id");
        Assert.Equal(Clothing, b.Items[Shirt].Folder);
        Assert.Equal(clothingVersion, b.Folders[Clothing].Version);
        Assert.Equal(partyVersion, b.Folders[Party].Version);
        Assert.Empty(b.Writes);
    }

    [Fact]
    public void a_new_parent_id_alongside_a_rename_refuses_the_whole_patch()
    {
        var b = Inventory();

        var (status, body) = Send(b, "PATCH", $"/item/{Shirt}", new OSDMap { ["name"] = "Moved Shirt", ["parent_id"] = Party });

        AssertRefusedNaming(status, body, "parent_id");
        Assert.Equal("Blue Shirt", b.Items[Shirt].Name);
        Assert.Equal(Clothing, b.Items[Shirt].Folder);
        Assert.Empty(b.Writes);
    }

    [Fact]
    public void patching_an_item_with_a_null_parent_id_is_400()
    {
        var b = Inventory();

        var (status, body) = Send(b, "PATCH", $"/item/{Shirt}", new OSDMap { ["parent_id"] = UUID.Zero });

        AssertRefusedNaming(status, body, "parent_id");
        Assert.Equal(Clothing, b.Items[Shirt].Folder);
    }

    [Fact]
    public void patching_an_item_with_its_own_parent_id_is_an_ordinary_update()
    {
        // The viewer's body is the item's whole asLLSD (llinventory.cpp:936-939), so parent_id is in every rename.
        var b = Inventory();
        var before = b.Folders[Clothing].Version;

        var (status, body) = Send(b, "PATCH", $"/item/{Shirt}", new OSDMap { ["name"] = "Red Shirt", ["parent_id"] = Clothing, ["item_id"] = Shirt });

        Assert.Equal(200, status);
        Assert.Equal("Red Shirt", b.Items[Shirt].Name);
        Assert.Equal(Clothing, b.Items[Shirt].Folder);
        Assert.Equal(Clothing, body["parent_id"].AsUUID());
        Assert.Equal(before + 1, Versions(body)[Clothing.ToString()].AsInteger());
    }

    [Fact]
    public void patching_an_item_whose_body_names_another_item_id_is_400()
    {
        var b = Inventory();

        var (status, body) = Send(b, "PATCH", $"/item/{Shirt}", new OSDMap { ["name"] = "x", ["item_id"] = PartyHat });

        AssertRefusedNaming(status, body, "item_id");
        Assert.Equal("Blue Shirt", b.Items[Shirt].Name);
        Assert.Equal("Party Hat", b.Items[PartyHat].Name);
    }

    [Fact]
    public void UpdateItem_MalformedThumbnail_IsRefused()
    {
        var b = Inventory();

        var (status, body) = Send(b, "PATCH", $"/item/{Shirt}", new OSDMap { ["thumbnail"] = new OSDMap { ["asset_id"] = "not-a-uuid" } });

        AssertRefusedNaming(status, body, "thumbnail");
        Assert.Empty(b.Writes);
    }

    [Fact]
    public void UpdateItem_MalformedFavorite_IsRefused()
    {
        var b = Inventory();

        var (status, body) = Send(b, "PATCH", $"/item/{Shirt}", new OSDMap { ["favorite"] = new OSDMap { ["toggled"] = "yes" } });

        AssertRefusedNaming(status, body, "favorite");
        Assert.Empty(b.Writes);
    }

    [Fact]
    public void clearing_favorite_or_thumbnail_on_an_item_that_has_neither_is_not_a_change()
    {
        // favorite_send sends an undefined value to clear (llinventoryfunctions.cpp:2516-2527); this tree stores
        // no favorite or thumbnail, so clearing one asks for the state it already has.
        var b = Inventory();

        var (status, _) = Send(b, "PATCH", $"/item/{Shirt}", new OSDMap
        {
            ["name"] = "Red Shirt",
            ["favorite"] = new OSD(),
            ["thumbnail"] = new OSDMap { ["asset_id"] = UUID.Zero },
        });

        Assert.Equal(200, status);
        Assert.Equal("Red Shirt", b.Items[Shirt].Name);
    }

    [Fact]
    public void patching_a_category_with_a_new_parent_id_is_400_and_the_folder_stays_where_it_was()
    {
        var b = Inventory();
        var rootVersion = b.Folders[Root].Version;
        var clothingVersion = b.Folders[Clothing].Version;

        var (status, body) = Send(b, "PATCH", $"/category/{Party}", new OSDMap { ["parent_id"] = Root });

        AssertRefusedNaming(status, body, "parent_id");
        Assert.Equal(Outfits, b.Folders[Party].ParentID);
        Assert.Equal(rootVersion, b.Folders[Root].Version);
        Assert.Equal(clothingVersion, b.Folders[Clothing].Version);
        Assert.Empty(b.Writes);
    }

    [Fact]
    public void a_new_category_parent_id_alongside_a_rename_refuses_the_whole_patch()
    {
        var b = Inventory();

        var (status, body) = Send(b, "PATCH", $"/category/{Party}", new OSDMap { ["name"] = "Moved", ["parent_id"] = Root });

        AssertRefusedNaming(status, body, "parent_id");
        Assert.Equal("Party", b.Folders[Party].Name);
        Assert.Equal(Outfits, b.Folders[Party].ParentID);
    }

    [Fact]
    public void patching_a_category_with_its_own_parent_id_and_type_is_an_ordinary_rename()
    {
        // LLInventoryCategory::asLLSD (llinventory.cpp:1236-1256) sends item_id, parent_id, type and name.
        var b = Inventory();

        var (status, body) = Send(b, "PATCH", $"/category/{Party}", new OSDMap
        {
            ["name"] = "Party Clothes",
            ["item_id"] = Party,
            ["parent_id"] = Outfits,
            ["type"] = (int)b.Folders[Party].Type,
        });

        Assert.Equal(200, status);
        Assert.Equal("Party Clothes", b.Folders[Party].Name);
        Assert.Equal(Outfits, b.Folders[Party].ParentID);
        Assert.Equivalent(new[] { Party.ToString(), Outfits.ToString() }, Versions(body).Keys, true);
    }

    [Fact]
    public void moving_a_system_folder_by_patch_is_400_and_it_stays_put()
    {
        var b = Inventory();

        var (status, body) = Send(b, "PATCH", $"/category/{Clothing}", new OSDMap { ["parent_id"] = Party });

        AssertRefusedNaming(status, body, "parent_id");
        Assert.Equal(Root, b.Folders[Clothing].ParentID);
        Assert.Empty(b.Writes);
    }

    [Fact]
    public void changing_a_category_type_by_patch_is_400_and_the_type_stays()
    {
        // LLViewerInventoryCategory::changeType sends the whole asLLSD with a new "type" (llviewerinventory.cpp:866-881).
        var b = Inventory();
        var type = b.Folders[Party].Type;

        var (status, body) = Send(b, "PATCH", $"/category/{Party}", new OSDMap { ["type"] = (int)FolderType.Root });

        AssertRefusedNaming(status, body, "type");
        Assert.Equal(type, b.Folders[Party].Type);
        Assert.Empty(b.Writes);
    }

    [Fact]
    public void changing_a_category_type_default_by_patch_is_400()
    {
        var b = Inventory();

        var (status, body) = Send(b, "PATCH", $"/category/{Party}", new OSDMap { ["type_default"] = (int)FolderType.Root });

        AssertRefusedNaming(status, body, "type_default");
        Assert.Empty(b.Writes);
    }

    [Theory]
    [InlineData("type", 47)]
    [InlineData("type_default", 26)]
    [InlineData("type", 45)]
    [InlineData("type", 54)]
    public void UpdateCategory_UserFolderType_ChangesAndCanReturnToPlainFolder(string key, int type)
    {
        var backend = Inventory();
        var (status, body) = Send(backend, "PATCH", $"/category/{Party}", new OSDMap { [key] = type });
        Assert.Equal(200, status);
        Assert.Equal(type, backend.Folders[Party].Type);
        Assert.Equal(type, body["type_default"].AsInteger());
        var (reset, _) = Send(backend, "PATCH", $"/category/{Party}", new OSDMap { [key] = -1 });
        Assert.Equal(200, reset);
        Assert.Equal(-1, backend.Folders[Party].Type);
    }

    [Fact]
    public void patching_a_category_whose_body_names_another_id_is_400()
    {
        var b = Inventory();

        var (status, body) = Send(b, "PATCH", $"/category/{Party}", new OSDMap { ["name"] = "x", ["category_id"] = Outfits });

        AssertRefusedNaming(status, body, "category_id");
        Assert.Equal("Party", b.Folders[Party].Name);
        Assert.Equal("Outfits", b.Folders[Outfits].Name);
    }

    [Fact]
    public void UpdateCategory_MalformedMetadata_IsRefused()
    {
        // The one PATCH the viewer sends for a protected folder (update_inventory_category, llviewerinventory.cpp:1436-1457).
        var b = Inventory();

        var (tStatus, tBody) = Send(b, "PATCH", $"/category/{Clothing}", new OSDMap { ["thumbnail"] = new OSDMap { ["asset_id"] = "not-a-uuid" } });
        var (fStatus, fBody) = Send(b, "PATCH", $"/category/{Clothing}", new OSDMap { ["favorite"] = new OSDMap { ["toggled"] = "yes" } });

        AssertRefusedNaming(tStatus, tBody, "thumbnail");
        AssertRefusedNaming(fStatus, fBody, "favorite");
        Assert.Empty(b.Writes);
    }

    private static void AssertErrorBody(OSDMap body, int code)
    {
        Assert.Equal(code, body["error_code"].AsInteger());
        Assert.True(body.ContainsKey("message"));
        Assert.False(body.ContainsKey("parent_id"));
        Assert.False(body.ContainsKey("item_id"));
        Assert.False(body.ContainsKey("category_id"));
        Assert.False(body.ContainsKey("_embedded"));
    }
}
