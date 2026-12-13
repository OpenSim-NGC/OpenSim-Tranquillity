/* Copyright (c) 2026 Legion Builds
 *
 * This Source Code Form is subject to the terms of the Mozilla Public
 * License, v. 2.0. If a copy of the MPL was not distributed with this
 * file, You can obtain one at https://mozilla.org/MPL/2.0/.
 */

using OpenMetaverse;
using OpenSim.Framework;
using OpenSim.Region.OptionalModules.Avatar.ServerSideBaking;
using OpenSim.Services.Interfaces;
using OpenSimNGC.Appearance.Baking;
using Xunit;

namespace OpenSim.Region.OptionalModules.ServerSideBaking.Tests;

/// <summary>
/// The viewer bakes every layer of a type: it has no limit per type (<c>LLWearableData::canAddWearable</c>,
/// llwearabledata.cpp:256-270) and reads at most 60 clothing links plus the four body parts from its Current
/// Outfit, body parts besides (<c>updateAppearanceFromCOF</c>). A server bake kept five per type, so an avatar with nine universal layers
/// on its head was baked with five.
/// </summary>
public class CofWearableLayerCountTests
{
    private const int Skin = 1;
    private const int Shirt = 4;
    private const int Tattoo = 14;
    private const int Universal = 16;

    private static AvatarWearable[] Empty()
    {
        var w = new AvatarWearable[AvatarWearable.MAX_WEARABLES];
        for (var i = 0; i < w.Length; i++) w[i] = new AvatarWearable();
        return w;
    }

    private static CofWearableLink Link(int type, int index, UUID item, UUID asset)
        => new(UUID.Random(), "@" + (type * 100 + index), item, type, asset);

    [Fact]
    public void NineUniversalLinks_AreAllDerived_InLayerOrder()
    {
        var items = new UUID[9];
        var links = new List<CofWearableLink>();
        for (var i = 0; i < items.Length; i++)
        {
            items[i] = UUID.Random();
            links.Add(Link(Universal, i, items[i], UUID.Random()));
        }
        links.Reverse(); // the folder listing has no order; the descriptions do

        var derived = CofWearables.Derive(Empty(), links, Array.Empty<CofUnresolvedLink>(), out var changed);

        Assert.True(changed);
        Assert.Equal(9, derived[Universal].Count);
        for (var i = 0; i < items.Length; i++) Assert.Equal(items[i], derived[Universal][i].ItemID);
    }

    [Fact]
    public void MoreClothingThanTheViewerWears_OnlyTheFirstSixtyAreRead()
    {
        // 70 clothing links over two types; the viewer reads the first 60 (LLWearableData::MAX_CLOTHING_LAYERS).
        var links = new List<CofWearableLink>();
        for (var i = 0; i < 40; i++) links.Add(Link(Tattoo, i, UUID.Random(), UUID.Random()));
        for (var i = 0; i < 30; i++) links.Add(Link(Shirt, i, UUID.Random(), UUID.Random()));

        var derived = CofWearables.Derive(Empty(), links, Array.Empty<CofUnresolvedLink>(), out _);

        Assert.Equal(40, derived[Tattoo].Count);
        Assert.Equal(20, derived[Shirt].Count);
        Assert.Equal(links[59].TargetItemId, derived[Shirt][19].ItemID);
    }

    [Fact]
    public void ABodyPartAfterSixtyClothingLinks_IsStillRead()
    {
        // The viewer keeps body parts outside the clothing limit (filterWearableItems(..., skip_bodyparts: true)).
        var oldSkin = UUID.Random();
        var existing = Empty();
        existing[Skin].Add(oldSkin, UUID.Random());

        var links = new List<CofWearableLink>();
        for (var i = 0; i < 65; i++) links.Add(Link(Tattoo, i, UUID.Random(), UUID.Random()));
        var newSkin = UUID.Random();
        links.Add(new CofWearableLink(UUID.Random(), "", newSkin, Skin, UUID.Random()));

        var derived = CofWearables.Derive(existing, links, Array.Empty<CofUnresolvedLink>(), out _);

        Assert.Equal(60, derived[Tattoo].Count);
        Assert.Equal(newSkin, Assert.Single(Enumerable.Range(0, derived[Skin].Count).Select(i => derived[Skin][i].ItemID)));
    }

    [Fact]
    public void ASecondLinkToTheSameItem_DoesNotUseAClothingSlot()
    {
        // The viewer removes duplicate links before it counts (removeDuplicateItems, then filterWearableItems).
        var tattoo = UUID.Random(); var tattooAsset = UUID.Random();
        var links = new List<CofWearableLink>();
        for (var i = 0; i < 10; i++) links.Add(Link(Tattoo, 0, tattoo, tattooAsset));
        var shirts = new UUID[59];
        for (var i = 0; i < shirts.Length; i++) { shirts[i] = UUID.Random(); links.Add(Link(Shirt, i, shirts[i], UUID.Random())); }

        var derived = CofWearables.Derive(Empty(), links, Array.Empty<CofUnresolvedLink>(), out _);

        Assert.Equal(tattoo, Assert.Single(Enumerable.Range(0, derived[Tattoo].Count).Select(i => derived[Tattoo][i].ItemID)));
        Assert.Equal(59, derived[Shirt].Count);
        Assert.Equal(shirts[58], derived[Shirt][58].ItemID);
    }

    [Fact]
    public void NineTattooLayers_AllReachTheBake()
    {
        var wearables = Empty();
        for (var i = 0; i < 9; i++) wearables[Tattoo].Add(UUID.Random(), UUID.Zero);

        var r = BakeOrchestrator.Resolve(wearables, null, new FakeAssetService(), new AvatarBakeCompositor(), 512);

        Assert.Equal(9, r.Request.Wearables.Count(w => w.WearableType == Tattoo));
    }

    [Fact]
    public void NineUniversalLayers_SurviveTheStoredAppearance()
    {
        var wearables = Empty();
        var items = new UUID[9];
        for (var i = 0; i < items.Length; i++) { items[i] = UUID.Random(); wearables[Universal].Add(items[i], UUID.Random()); }

        var back = new AvatarData(new AvatarAppearance { Wearables = wearables }).ToAvatarAppearance();

        Assert.Equal(9, back.Wearables[Universal].Count);
        for (var i = 0; i < items.Length; i++) Assert.Equal(items[i], back.Wearables[Universal][i].ItemID);
    }
}
