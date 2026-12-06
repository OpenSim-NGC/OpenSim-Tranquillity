/*
 * Copyright (c) 2025, Tranquillity - OpenSimulator NGC
 * Utopia Skye LLC
 *
 * This Source Code Form is subject to the terms of the
 * Mozilla Public License, v. 2.0. If a copy of the MPL was not distributed
 * with this file, You can obtain one at http://mozilla.org/MPL/2.0/.
 */

using OpenMetaverse;
using OpenMetaverse.StructuredData;
using Xunit;

namespace OpenSim.Framework.Tests;

/// <summary>
/// A viewer wears up to 60 clothing items in all, with no limit per type (<c>LLWearableData::canAddWearable</c>,
/// llwearabledata.cpp:256-270). <see cref="AvatarWearable.Add"/> kept five per type, so a sixth tattoo or universal
/// layer was dropped from the stored appearance, from the appearance sent to other regions, and from server-side
/// bakes.
/// </summary>
public class AvatarWearableLayerCountTests
{
    private static (UUID Item, UUID Asset)[] Items(int n)
    {
        var items = new (UUID, UUID)[n];
        for (var i = 0; i < n; i++) items[i] = (UUID.Random(), UUID.Random());
        return items;
    }

    [Fact]
    public void NineItemsOfOneType_AreAllKept_InTheOrderAdded()
    {
        var items = Items(9);
        var w = new AvatarWearable();
        foreach (var (item, asset) in items) w.Add(item, asset);

        Assert.Equal(9, w.Count);
        for (var i = 0; i < items.Length; i++)
        {
            Assert.Equal(items[i].Item, w[i].ItemID);
            Assert.Equal(items[i].Asset, w[i].AssetID);
        }
    }

    [Fact]
    public void OneTypeHoldsAllTheClothingAViewerWears_AndNoMore()
    {
        // 60 is LLWearableData::MAX_CLOTHING_LAYERS (llwearabledata.h:69).
        var items = Items(61);
        var w = new AvatarWearable();
        foreach (var (item, asset) in items) w.Add(item, asset);

        Assert.Equal(60, w.Count);
        Assert.Equal(items[59].Item, w[59].ItemID);
    }

    [Fact]
    public void NineItemsOfOneType_SurvivePackAndUnpack()
    {
        // Pack/Unpack carry the wearables to a neighbour region and across a crossing.
        var items = Items(9);
        var w = new AvatarWearable();
        foreach (var (item, asset) in items) w.Add(item, asset);

        var back = new AvatarWearable((OSDArray)w.Pack());

        Assert.Equal(9, back.Count);
        Assert.Equal(items[8].Item, back[8].ItemID);
        Assert.Equal(items[8].Asset, back[8].AssetID);
    }
}
