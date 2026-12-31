/*
 * Copyright (c) Contributors, http://opensimulator.org/
 * See CONTRIBUTORS.TXT for a full list of copyright holders.
 * Redistribution and use in source and binary forms, with or without
 * modification, are permitted provided that the conditions of the
 * BSD licence in the project root are met.
 */

using System;
using System.Collections.Generic;

using Microsoft.Extensions.Logging;
using OpenMetaverse;

namespace OpenSim.Framework;

/// <summary>Optional batched thumbnail sources for older inventory services that
/// omit thumbnail metadata. A stored zero means the thumbnail was cleared.</summary>
public static class InventoryThumbnails
{
    public static Func<UUID[], Dictionary<UUID, UUID>> LookupItems;
    public static Func<UUID[], Dictionary<UUID, UUID>> LookupFolders;

    public static Dictionary<UUID, UUID> ForItems(IEnumerable<InventoryItemBase> items)
        => Ask(LookupItems, items);

    public static Dictionary<UUID, UUID> ForFolders(IEnumerable<InventoryFolderBase> folders)
        => Ask(LookupFolders, folders);

    private static Dictionary<UUID, UUID> Ask(
        Func<UUID[], Dictionary<UUID, UUID>> lookup, IEnumerable<InventoryNodeBase> nodes)
    {
        if (lookup is null)
            return null;

        // Query only nodes returned by the service. Request IDs can include denied items.
        List<UUID> missing = null;
        foreach (var node in nodes)
            if (node is not null && !node.ThumbnailID.HasValue && node.ID.IsNotZero())
                (missing ??= new()).Add(node.ID);
        if (missing is null)
            return null;

        try
        {
            return lookup(missing.ToArray());
        }
        catch (Exception ex)
        {
            LoggerProvider.CreateLogger(typeof(InventoryThumbnails)).LogWarning(
                "[INVENTORY]: Thumbnail lookup failed ({ErrorType})", ex.GetType().Name);
            return null;
        }
    }
}
