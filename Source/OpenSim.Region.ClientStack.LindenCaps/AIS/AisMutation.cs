/* Copyright (c) 2026 Legion Builds
 *
 * This Source Code Form is subject to the terms of the Mozilla Public
 * License, v. 2.0. If a copy of the MPL was not distributed with this
 * file, You can obtain one at https://mozilla.org/MPL/2.0/.
 */

using System.Collections.Generic;
using System.Text;
using OpenMetaverse;
using OpenMetaverse.StructuredData;
using OpenSim.Framework;

namespace OpenSim.Region.ClientStack.LindenCaps.AIS;

/// <summary>
/// Applying a PATCH body to an item or a folder, and building the delta envelope the viewer applies
/// (AIS-V3-SPEC.md §1d-bis). Pure: no backend, no I/O, so the field rules are unit-testable on their own.
/// </summary>
public static class AisMutation
{
    /// <summary>
    /// Fields of an item PATCH this tree can store. The viewer sends the item's **whole** <c>asLLSD()</c> map with
    /// <c>asset_id</c>/<c>shadow_id</c> swapped for <c>hash_id</c> (<c>llviewerinventory.cpp:435-454</c> and
    /// <c>:1399-1422</c>), so most keys in a body are just the item as the viewer already had it.
    /// <c>parent_id</c> and <c>item_id</c> are refused when they ask for a
    /// change (<see cref="RefusedItemChanges"/>); the other keys not listed here (<c>type</c>, <c>inv_type</c>,
    /// <c>created_at</c>) are ignored.
    ///
    /// <para>
    /// <c>hash_id</c> is listed but is not applied here: it is a transaction id, and only the region's
    /// asset-transaction module knows which asset it produced. <see cref="ApplyToItem"/> reports it and the
    /// handler hands it to <see cref="IAisInventoryBackend.ApplyAssetTransaction"/> (A16).
    /// </para>
    ///
    /// <para>
    /// <c>shadow_id</c> is deliberately absent. It is the obfuscated form <c>asLLSD</c> emits instead of
    /// <c>asset_id</c> for a restricted-permission item (<c>llinventory.cpp:952-964</c>), and both of the two
    /// callers that build an update body erase it before sending (<c>llviewerinventory.cpp:445-452</c>,
    /// <c>:1414-1421</c>), so no PATCH this tree can receive from a stock viewer carries one.
    /// </para>
    /// </summary>
    public static readonly string[] ItemFields = { "name", "desc", "sale_info", "flags", "asset_id", "hash_id", "permissions", "thumbnail", "thumbnail_id", "favorite" };

    /// <summary>
    /// Fields of a category PATCH this tree can store. The viewer sends the category's whole <c>asLLSD()</c> for a
    /// rename or a type change, or a single-key <c>{thumbnail}</c> / <c>{favorite}</c> map for a protected folder
    /// (<c>llviewerinventory.cpp:651-665</c>, <c>:866-884</c>, <c>:1436-1457</c>). <c>thumbnail</c> and
    /// <c>favorite</c> are persisted for ordinary and protected folders.
    /// </summary>
    public static readonly string[] CategoryFields = { "name", "thumbnail", "thumbnail_id", "favorite" };

    /// <summary>What a patch actually changed, for the log and for deciding whether to write at all.</summary>
    /// <param name="Transaction">
    /// The body's <c>hash_id</c>, if it carried one. Not a field this class can apply — resolving a transaction
    /// id to the asset it uploaded needs the region's asset-transaction module — so it is reported for the
    /// handler to hand to <see cref="IAisInventoryBackend.ApplyAssetTransaction"/> (A16).
    /// </param>
    public sealed record Applied(IReadOnlyList<string> Changed, IReadOnlyList<string> Ignored, UUID Transaction = default)
    {
        public bool Any => Changed.Count > 0;
    }

    /// <summary>
    /// The permission masks a client may set, each first masked by the item's own <c>BasePermissions</c>. Base
    /// and current are never taken from a request body. This is the tree's existing rule for a client-supplied
    /// item update, lifted from the legacy UDP path (<c>Scene.Inventory.cs:497-548</c>) so both routes agree.
    ///
    /// <para>
    /// One simplification against that path, deliberate: it also forces full next-owner permissions when the
    /// everyone mask gains <c>Export</c>, and denies the change outright for a non-creator. Here the export bit
    /// is simply preserved as it stands — masking by base already prevents granting an export the item does not
    /// have, and preserving it prevents removing one through a route that was never asked to manage exports.
    /// </para>
    /// </summary>
    private static bool ApplyPermissions(OSDMap perms, InventoryItemBase item)
    {
        const uint Export = (uint)OpenSim.Framework.PermissionMask.Export;   // Scene.Inventory.cs uses this one
        var next = perms.ContainsKey("next_owner_mask") ? (uint)perms["next_owner_mask"].AsInteger() : item.NextPermissions;
        var everyone = perms.ContainsKey("everyone_mask") ? (uint)perms["everyone_mask"].AsInteger() : item.EveryOnePermissions;
        var group = perms.ContainsKey("group_mask") ? (uint)perms["group_mask"].AsInteger() : item.GroupPermissions;

        next &= item.BasePermissions;
        everyone &= item.BasePermissions;
        group &= item.BasePermissions;
        everyone = (everyone & ~Export) | (item.EveryOnePermissions & Export);   // the export bit stands as it is

        if (next == item.NextPermissions && everyone == item.EveryOnePermissions && group == item.GroupPermissions)
            return false;

        item.NextPermissions = next;
        item.EveryOnePermissions = everyone;
        item.GroupPermissions = group;
        return true;
    }

    /// <summary>
    /// The keys of an item PATCH body that ask for a change this route does not make. The handler answers such a
    /// body 400 and writes nothing, rather than applying the rest and answering 200 as if the whole body had
    /// been carried out.
    ///
    /// <para>
    /// <c>parent_id</c>: SL's published Inventory API v3 gives Item-PATCH a <c>modifyItem</c> schema of
    /// <c>asset_id</c>, <c>name</c>, <c>sale_info</c>, <c>flags</c>, <c>desc</c>, <c>hash_id</c> and
    /// <c>permissions</c>, and puts moving under a separate MOVE verb
    /// (wiki.secondlife.com/wiki/Linden_Lab_Official:Inventory_API_v3, "Item-PATCH", "Item-MOVE"). The official
    /// viewer moves with the MoveInventoryItem UDP message (<c>llviewerinventory.cpp:558</c>) and its PATCH body
    /// repeats the item's current parent (<c>LLInventoryItem::asLLSD</c>, <c>llinventory.cpp:936-939</c>), so the
    /// same parent is no change and a different one is a move this route does not do.
    /// </para>
    /// <para>
    /// <c>item_id</c> must name the item addressed by the URL. Metadata accepts the viewer's
    /// thumbnail UUID/map and favorite boolean/map formats, including undefined values to clear them.
    /// </para>
    /// </summary>
    public static IReadOnlyList<string> RefusedItemChanges(OSDMap body, InventoryItemBase item)
    {
        var refused = new List<string>();
        if (body.ContainsKey("parent_id") && body["parent_id"].AsUUID() != item.Folder) refused.Add("parent_id");
        if (body.ContainsKey("item_id") && body["item_id"].AsUUID() != item.ID) refused.Add("item_id");
        AddInvalidMetadata(body, refused);
        return refused;
    }

    /// <summary>
    /// The keys of a category PATCH body that ask for a change this route does not make. SL's Category-PATCH
    /// <c>modifyCategory</c> schema is <c>name</c> alone and moving is Category-MOVE (same page). The viewer's
    /// body is <c>LLInventoryCategory::asLLSD</c> (<c>llinventory.cpp:1236-1256</c>): the folder's id under
    /// <c>item_id</c>, <c>parent_id</c>, its type under <c>type</c>, <c>name</c>, and a thumbnail or favorite when
    /// set. Parent moves use the viewer's UDP path. LLViewerInventoryCategory::changeType may change
    /// unprotected types; system folders keep their type. type_default is the create-map spelling.
    /// </summary>
    public static IReadOnlyList<string> RefusedFolderChanges(OSDMap body, InventoryFolderBase folder)
    {
        var refused = new List<string>();
        if (body.ContainsKey("parent_id") && body["parent_id"].AsUUID() != folder.ParentID) refused.Add("parent_id");
        foreach (var idKey in new[] { "item_id", "category_id" })
            if (body.ContainsKey(idKey) && body[idKey].AsUUID() != folder.ID) refused.Add(idKey);
        foreach (var typeKey in new[] { "type", "type_default" })
            if (body.ContainsKey(typeKey) && (body[typeKey].Type != OSDType.Integer
                || (body[typeKey].AsInteger() != folder.Type && (!InventoryFolderBase.IsUserFolderType(folder.Type)
                    || !InventoryFolderBase.IsUserFolderType(body[typeKey].AsInteger()))))) refused.Add(typeKey);
        if (body.ContainsKey("type") && body.ContainsKey("type_default")
            && body["type"].AsInteger() != body["type_default"].AsInteger()) refused.Add("type_default");
        AddInvalidMetadata(body, refused);
        return refused;
    }

    /// <summary>
    /// Validate metadata before applying any part of a PATCH. The viewer sends a UUID string inside
    /// thumbnail.asset_id, and sends an undefined thumbnail or favorite to clear it.
    /// </summary>
    public static void AddInvalidMetadata(OSDMap body, List<string> refused)
    {
        static bool IsId(OSD value) => value.Type == OSDType.UUID
            || value.Type == OSDType.String && UUID.TryParse(value.AsString(), out _);

        if (body.TryGetValue("thumbnail", out var thumbnail) && thumbnail.Type != OSDType.Unknown
            && (thumbnail is not OSDMap map || !map.TryGetValue("asset_id", out var id) || !IsId(id)))
            refused.Add("thumbnail");
        if (body.TryGetValue("thumbnail_id", out var flatId) && !IsId(flatId))
            refused.Add("thumbnail_id");
        if (body.TryGetValue("favorite", out var favorite) && favorite.Type != OSDType.Unknown
            && (favorite is not OSDMap map2 || !map2.TryGetValue("toggled", out var toggled) || toggled.Type != OSDType.Boolean))
            refused.Add("favorite");
    }

    public static bool ApplyMetadata(OSDMap body, InventoryNodeBase node)
    {
        bool changed = false;
        if (body.ContainsKey("thumbnail") || body.ContainsKey("thumbnail_id"))
        {
            UUID id = body.TryGetValue("thumbnail", out var thumbnail)
                ? thumbnail is OSDMap map ? map["asset_id"].AsUUID() : UUID.Zero
                : body["thumbnail_id"].AsUUID();
            changed |= node.ThumbnailID.GetValueOrDefault() != id;
            node.ThumbnailID = id;
        }
        if (body.TryGetValue("favorite", out var favorite))
        {
            bool value = favorite is OSDMap map && map["toggled"].AsBoolean();
            changed |= node.IsFavorite.GetValueOrDefault() != value;
            node.IsFavorite = value;
        }
        return changed;
    }

    /// <summary>
    /// Applies the storable fields of <paramref name="body"/> to <paramref name="item"/> and reports what it did.
    /// Call <see cref="RefusedItemChanges"/> first: a body it refuses must not reach this. <c>parent_id</c> and
    /// <c>item_id</c> are not applied here; by then they name the item's own parent and id.
    /// </summary>
    public static Applied ApplyToItem(OSDMap body, InventoryItemBase item)
    {
        var changed = new List<string>();
        var ignored = new List<string>();
        var transaction = UUID.Zero;
        if (ApplyMetadata(body, item)) changed.Add("metadata");
        foreach (var key in body.Keys)
        {
            switch (key)
            {
                case "name":
                    var name = body["name"].AsString() ?? "";
                    if (name != item.Name) { item.Name = name; changed.Add(key); }
                    break;
                case "desc":
                    var desc = body["desc"].AsString() ?? "";
                    if (desc != item.Description) { item.Description = desc; changed.Add(key); }
                    break;
                case "flags":
                    // The viewer was told the flags without the region's own script bits (ForViewer), so those are
                    // kept as the item has them, as the UDP item update keeps every bit but the low byte.
                    var flags = ((uint)body["flags"].AsInteger() & ~ScriptCompileTargets.RegionOnlyFlags)
                        | (item.Flags & ScriptCompileTargets.RegionOnlyFlags);
                    if (flags != item.Flags) { item.Flags = flags; changed.Add(key); }
                    break;
                case "asset_id":
                    // The asset the viewer wants this item to point at. A16: dropping this answered 200 and left
                    // the wearable pointing at its previous asset, so an outfit edit survived only in the
                    // viewer's cache until it re-read the item.
                    var assetId = body["asset_id"].AsUUID();
                    if (assetId != item.AssetID) { item.AssetID = assetId; changed.Add(key); }
                    break;
                case "hash_id":
                    // A transaction id, not an asset id (llviewerinventory.cpp:435-454). Reported, not applied.
                    transaction = body["hash_id"].AsUUID();
                    break;
                case "permissions":
                    if (body["permissions"] is OSDMap perms && ApplyPermissions(perms, item)) changed.Add(key);
                    break;
                case "sale_info":
                    if (body["sale_info"] is OSDMap sale)
                    {
                        var price = sale.ContainsKey("sale_price") ? sale["sale_price"].AsInteger() : item.SalePrice;
                        // LLSaleInfo::asLLSD emits names; its reader also accepts the legacy integers.
                        var type = item.SaleType;
                        if (sale.TryGetValue("sale_type", out var saleType))
                            type = saleType.Type == OSDType.String ? saleType.AsString() switch
                            {
                                "orig" => (byte)1,
                                "copy" => (byte)2,
                                "cntn" => (byte)3,
                                _ => (byte)0,
                            } : (byte)saleType.AsInteger();
                        if (price != item.SalePrice || type != item.SaleType)
                        {
                            item.SalePrice = price;
                            item.SaleType = type;
                            changed.Add(key);
                        }
                    }
                    break;
                case "thumbnail":
                case "thumbnail_id":
                case "favorite":
                    break;
                default:
                    ignored.Add(key);
                    break;
            }
        }
        return new Applied(changed, ignored, transaction);
    }

    /// <summary>
    /// Applies the storable fields of a category PATCH. Call <see cref="RefusedFolderChanges"/> first: by the time a
    /// body reaches this its parent and ids repeat the folder's own, and any type change is unprotected.
    /// </summary>
    public static Applied ApplyToFolder(OSDMap body, InventoryFolderBase folder)
    {
        var changed = new List<string>();
        var ignored = new List<string>();
        if (ApplyMetadata(body, folder)) changed.Add("metadata");
        foreach (var key in body.Keys)
        {
            if (key == "name")
            {
                var name = body["name"].AsString() ?? "";
                if (name != folder.Name) { folder.Name = name; changed.Add(key); }
            }
            else if (key is "type" or "type_default")
            {
                var type = (short)body[key].AsInteger();
                if (type != folder.Type) { folder.Type = type; changed.Add(key); }
            }
            else if (key is not ("thumbnail" or "thumbnail_id" or "favorite")) ignored.Add(key);
        }
        return new Applied(changed, ignored);
    }

    // ------------------------------------------------------------------ the delta envelope

    public const string CategoriesRemoved = "_categories_removed";
    public const string RemovedItems = "_removed_items";
    public const string UpdatedCategoryVersions = "_updated_category_versions";
    public const string CreatedItems = "_created_items";
    public const string CreatedCategories = "_created_categories";
    public const string CategoryItemsRemoved = "_category_items_removed";
    public const string BrokenLinksRemoved = "_broken_links_removed";

    /// <summary>
    /// Every delta key of spec §1d-bis, in the order a reader wants them: what was made, then what went, then the
    /// versions that gate both. The response logging walks this, so the log cannot drift from the contract.
    /// </summary>
    public static readonly string[] DeltaKeys =
    {
        CreatedCategories, CreatedItems,
        CategoriesRemoved, RemovedItems, CategoryItemsRemoved, BrokenLinksRemoved,
        UpdatedCategoryVersions,
    };

    /// <summary>
    /// A one-line rendering of a mutation response's deltas, for the DEBUG log. Absent keys are omitted, so a
    /// response that reported nothing prints as <c>no deltas</c> — which is the interesting case, because a
    /// mutation that changed a folder and said nothing is exactly how a viewer's model goes stale (§1d-bis).
    ///
    /// <para><b>Only ever call this inside an <c>IsEnabled(LogLevel.Debug)</c> guard.</b> It allocates a builder
    /// and walks the whole envelope; with DEBUG off none of it should run.</para>
    /// </summary>
    public static string SummariseDeltas(OSDMap body)
    {
        if (body is null || body.Count == 0) return "empty body";

        var sb = new StringBuilder();

        // the content object a response carries at top level, when it has one
        foreach (var idKey in new[] { "category_id", "item_id" })
            if (body.TryGetValue(idKey, out var id))
                sb.Append(idKey).Append('=').Append(id.AsUUID()).Append(' ');

        foreach (var key in DeltaKeys)
        {
            if (!body.TryGetValue(key, out var value)) continue;
            sb.Append(key).Append('=');
            switch (value)
            {
                case OSDArray array:
                    sb.Append('[');
                    for (var i = 0; i < array.Count; i++)
                    {
                        if (i > 0) sb.Append(',');
                        sb.Append(array[i].AsUUID());
                    }
                    sb.Append(']');
                    break;
                case OSDMap map:      // _updated_category_versions: folder -> version
                    sb.Append('{');
                    var first = true;
                    foreach (string folder in map.Keys)
                    {
                        if (!first) sb.Append(',');
                        first = false;
                        sb.Append(folder).Append(':').Append(map[folder].AsInteger());
                    }
                    sb.Append('}');
                    break;
                default:
                    sb.Append(value.AsString());
                    break;
            }
            sb.Append(' ');
        }

        return sb.Length == 0 ? "no deltas" : sb.ToString().TrimEnd();
    }

    /// <summary>
    /// Adds <paramref name="folder"/>'s freshly read version to the response's
    /// <c>_updated_category_versions</c>. Every mutation must list every folder whose contents it changed, and the
    /// zero-delta entries the viewer creates for an update are discarded unless the folder is listed
    /// (<c>llaisapi.cpp:1625-1629</c>). Never list a folder the viewer may not have: that is a null dereference in
    /// <c>doUpdate</c> (<c>:1760-1762</c>, Ledger A-R6).
    /// </summary>
    public static void ReportVersion(OSDMap response, InventoryFolderBase folder)
    {
        if (folder is null) return;
        if (response[UpdatedCategoryVersions] is not OSDMap versions)
        {
            versions = new OSDMap();
            response[UpdatedCategoryVersions] = versions;
        }
        versions[folder.ID.ToString()] = (int)folder.Version;
    }

    /// <summary>Adds an id to one of the removal arrays, creating it on first use.</summary>
    public static void ReportRemoved(OSDMap response, string key, UUID id)
    {
        if (response[key] is not OSDArray array)
        {
            array = new OSDArray();
            response[key] = array;
        }
        array.Add(OSD.FromUUID(id));
    }
}
