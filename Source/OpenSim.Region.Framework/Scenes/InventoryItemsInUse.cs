/*
 * Copyright (c) 2026, Tranquillity - OpenSimulator NGC
 * Utopia Skye LLC
 *
 * This Source Code Form is subject to the terms of the
 * Mozilla Public License, v. 2.0. If a copy of the MPL was not distributed
 * with this file, You can obtain one at http://mozilla.org/MPL/2.0/.
 */

using OpenMetaverse;

namespace OpenSim.Region.Framework.Scenes;

/// <summary>
/// The user inventory items that a rez, give, wear or drop is working on right now.
/// </summary>
/// <remarks>
/// A no-copy item is used once. The viewer requests that use an item (RezObject, RezSingleAttachmentFromInv and
/// others) are handled on several threads at once, so two requests for the same item can both read it before either
/// has removed it. The operation reserves the item, reads it again, removes it and only then creates the object or
/// the gift; a second request while the first holds the reservation is refused.
/// </remarks>
public sealed class InventoryItemsInUse
{
    private readonly HashSet<UUID> m_items = new();

    /// <summary>
    /// Reserve an item for one operation.
    /// </summary>
    /// <returns>
    /// The reservation, which releases the item when disposed, or null when another operation holds the item.
    /// </returns>
    public IDisposable TryReserve(UUID itemID)
    {
        lock (m_items)
        {
            if (!m_items.Add(itemID))
                return null;
        }
        return new Reservation(this, itemID);
    }

    private void Release(UUID itemID)
    {
        lock (m_items)
            m_items.Remove(itemID);
    }

    private sealed class Reservation(InventoryItemsInUse owner, UUID itemID) : IDisposable
    {
        private InventoryItemsInUse m_owner = owner;

        public void Dispose()
        {
            Interlocked.Exchange(ref m_owner, null)?.Release(itemID);
        }
    }
}
