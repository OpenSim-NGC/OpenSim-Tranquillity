/* Copyright (c) 2026 OpenSim contributors
 *
 * This Source Code Form is subject to the terms of the Mozilla Public
 * License, v. 2.0. If a copy of the MPL was not distributed with this
 * file, You can obtain one at https://mozilla.org/MPL/2.0/.
 */

using OpenMetaverse;
using OpenMetaverse.StructuredData;

namespace OpenSim.Framework;

/// <summary>Optional inventory metadata in the region-to-grid inventory protocol.</summary>
public static class InventoryMetadata
{
    public static void WriteViewerXml(InventoryNodeBase node, osUTF8 xml)
        => WriteViewerXml(node, xml, UUID.Zero);

    public static void WriteViewerXml(InventoryNodeBase node, osUTF8 xml, UUID fallbackThumbnail)
    {
        LLSDxmlEncode2.AddMap("thumbnail", xml);
        LLSDxmlEncode2.AddElem_asset_id(node.ThumbnailID ?? fallbackThumbnail, xml);
        LLSDxmlEncode2.AddEndMap(xml);
        LLSDxmlEncode2.AddMap("favorite", xml);
        LLSDxmlEncode2.AddElem("toggled", node.IsFavorite.GetValueOrDefault(), xml);
        LLSDxmlEncode2.AddEndMap(xml);
    }

    public static Dictionary<string, object> Write(InventoryNodeBase node, Dictionary<string, object> data)
    {
        // Omitting an unknown value lets an older region update an item without erasing its metadata.
        if (node.ThumbnailID.HasValue) data["ThumbnailID"] = node.ThumbnailID.Value.ToString();
        if (node.IsFavorite.HasValue) data["IsFavorite"] = node.IsFavorite.Value.ToString();
        return data;
    }

    public static void Read(InventoryNodeBase node, IReadOnlyDictionary<string, object> data)
    {
        if (data.TryGetValue("ThumbnailID", out var thumbnail) && UUID.TryParse(thumbnail?.ToString(), out var id))
            node.ThumbnailID = id;
        if (data.TryGetValue("IsFavorite", out var favorite) && bool.TryParse(favorite?.ToString(), out var value))
            node.IsFavorite = value;
    }
}
