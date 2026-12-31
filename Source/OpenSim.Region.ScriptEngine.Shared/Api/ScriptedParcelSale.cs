/* Copyright (c) 2026 KanikaBreed
 *
 * This Source Code Form is subject to the terms of the Mozilla Public
 * License, v. 2.0. If a copy of the MPL was not distributed with this
 * file, You can obtain one at https://mozilla.org/MPL/2.0/.
 */

using OpenMetaverse;
using OpenSim.Framework;
using OpenSim.Region.Framework.Scenes;
using static OpenSim.Region.ScriptEngine.Shared.ScriptBase.ScriptBaseClass;

namespace OpenSim.Region.ScriptEngine.Shared.Api;

/// <summary>
/// The sale terms llSetParcelForSale puts on a parcel, for every script engine. The engine reads the options and checks
/// that the script holds PERMISSION_PRIVILEGED_LAND_ACCESS from its owner; the rest is checked here.
/// </summary>
public static class ScriptedParcelSale
{
    private const uint SaleFlags = (uint)(ParcelFlags.ForSale | ParcelFlags.ForSaleObjects | ParcelFlags.SellParcelObjects);

    /// <summary>
    /// Puts <paramref name="land"/> up for sale, or takes it off sale and clears the terms.
    /// </summary>
    /// <param name="owner">The script's owner, who must own the parcel.</param>
    /// <param name="withObjects">Whether the owner's objects on the parcel go with it.</param>
    /// <returns>A PARCEL_SALE_ code. Nothing is changed unless it is PARCEL_SALE_OK.</returns>
    public static int Set(Scene scene, ILandObject land, UUID owner, bool forSale, int price, UUID buyer, bool withObjects)
    {
        if (!IsOwnedBy(land.LandData, owner))
            return PARCEL_SALE_ERROR_NO_PERMISSIONS;

        uint newFlags = 0;
        if (forSale)
        {
            // The estate's "allow land resell", as for a sale set in the viewer
            if (!scene.RegionInfo.RegionSettings.AllowLandResell
                && !scene.RegionInfo.EstateSettings.IsEstateManagerOrOwner(owner)
                && !scene.Permissions.IsAdministrator(owner))
                return PARCEL_SALE_ERROR_NO_PERMISSIONS;

            if (price < 0 || (price == 0 && buyer.IsZero()))
                return PARCEL_SALE_ERROR_INVALID_PRICE;

            // SellParcelObjects is the flag a sale looks at (LandObject.UpdateLandSold) and the viewer sets
            newFlags = (uint)ParcelFlags.ForSale;
            if (withObjects)
                newFlags |= (uint)ParcelFlags.SellParcelObjects;
        }

        lock (land)
        {
            LandData data;
            do
            {
                // A sale or an edit replaces the parcel's data. The owner is read from the same data the terms are
                // written to, so a parcel sold meanwhile is not put up for sale again; if the data was replaced while
                // it was written, the new data is checked and written in turn.
                data = land.LandData;
                if (!IsOwnedBy(data, owner))
                    return PARCEL_SALE_ERROR_NO_PERMISSIONS;

                // Off sale while the terms change: nobody buys at the new price with the old buyer
                data.Flags &= ~SaleFlags;
                data.SalePrice = forSale ? price : 0;
                data.AuthBuyerID = forSale ? buyer : UUID.Zero;
                data.Flags |= newFlags;
            }
            while (!ReferenceEquals(land.LandData, data));
        }

        scene.EventManager.TriggerLandObjectUpdated((uint)land.LandData.LocalID, land);
        return PARCEL_SALE_OK;
    }

    private static bool IsOwnedBy(LandData data, UUID owner) => !data.IsGroupOwned && data.OwnerID.Equals(owner);
}
