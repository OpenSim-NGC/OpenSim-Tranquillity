/*
 * Copyright (c) 2026, Tranquillity - OpenSimulator NGC
 * Utopia Skye LLC
 *
 * This Source Code Form is subject to the terms of the
 * Mozilla Public License, v. 2.0. If a copy of the MPL was not distributed
 * with this file, You can obtain one at http://mozilla.org/MPL/2.0/.
 */

using OpenMetaverse;
using SkiaSharp;

namespace OpenSim.Region.CoreModules.World.Warp3DMap;

/// <summary>
/// What a map tile needs of the Linden trees and grasses: each species' leaf texture, as the viewer's trees.xml and
/// grass.xml name it (all of them are in the default asset set, TexturesAssetSet), and a colour for when that texture
/// is not available.
/// </summary>
internal static class MapPlants
{
    private static readonly (UUID Texture, SKColor Fallback)[] s_trees =
    {
        (new UUID("0187babf-6c0d-5891-ebed-4ecab1426683"), new SKColor(40, 70, 40)),    // Pine 1
        (new UUID("8a515889-eac9-fb55-8eba-d2dc09eb32c8"), new SKColor(60, 95, 40)),    // Oak
        (new UUID("5bc11cd6-2f40-071e-a8da-0903394204f9"), new SKColor(70, 110, 45)),   // Tropical Bush 1
        (new UUID("ca4e8c27-473c-eb1c-2f5d-50ee3f07d85c"), new SKColor(85, 115, 50)),   // Palm 1
        (new UUID("64367bd1-697e-b3e6-0b65-3f862a577366"), new SKColor(80, 110, 60)),   // Dogwood
        (new UUID("cdd9a9fc-6d0b-f90d-8416-c72b6019bca8"), new SKColor(70, 110, 45)),   // Tropical Bush 2
        (new UUID("2d784476-d0db-9979-0cff-9408745a7cf3"), new SKColor(85, 115, 50)),   // Palm 2
        (new UUID("fb2ae204-3fd1-df33-594f-c9f882830e66"), new SKColor(45, 75, 45)),    // Cypress 1
        (new UUID("30047cec-269d-408e-0c30-b2603b887268"), new SKColor(45, 75, 45)),    // Cypress 2
        (new UUID("d691a01c-13b7-578d-57c0-5caef0b4e7e1"), new SKColor(40, 70, 40)),    // Pine 2
        (new UUID("6de37e4e-7029-61f5-54b8-f5e63f983f58"), new SKColor(90, 120, 60)),   // Plumeria
        (new UUID("10d2a01a-0818-84b9-4b96-c2eb63256519"), new SKColor(180, 190, 190)), // Winter Pine 1
        (new UUID("7c0cf89b-44b1-1ce2-dd74-07102a98ac2a"), new SKColor(170, 165, 150)), // Winter Aspen
        (new UUID("67931331-0c02-4876-1255-28770896c6a2"), new SKColor(180, 190, 190)), // Winter Pine 2
        (new UUID("a6162133-724b-54df-a12f-51cd070ad6f3"), new SKColor(95, 115, 85)),   // Eucalyptus
        (new UUID("8872f2b8-31db-42d8-580a-b3e4a91262de"), new SKColor(70, 110, 50)),   // Fern
        (new UUID("96b4de31-f4fa-337d-ec78-451e3609769e"), new SKColor(60, 90, 60)),    // Eelgrass
        (new UUID("5894e2e7-ab8d-edfa-e61c-18cf16854ba3"), new SKColor(70, 100, 60)),   // Sea Sword
        (new UUID("2caf1179-7861-6ff3-4b7d-46e17780bdfa"), new SKColor(80, 90, 40)),    // Kelp 1
        (new UUID("18fb888b-e8f1-dce7-7da7-321d651ea6b0"), new SKColor(150, 150, 90)),  // Beach Grass 1
        (new UUID("2a4880b6-b7a3-690a-2049-bfbe38eafb9f"), new SKColor(80, 90, 40)),    // Kelp 2
    };

    private static readonly (UUID Texture, SKColor Fallback)[] s_grasses =
    {
        (new UUID("6c4727b8-ac79-ba44-3b81-f9aa887b47eb"), new SKColor(90, 125, 55)),   // Grass 0
        (new UUID("79504bf5-c3ec-0763-6563-d843de66d0a1"), new SKColor(90, 125, 55)),   // Grass 1
        (new UUID("6c4727b8-ac79-ba44-3b81-f9aa887b47eb"), new SKColor(90, 125, 55)),   // Grass 2
        (new UUID("99bd60a2-3250-efc9-2e39-2fbcadefbecc"), new SKColor(90, 125, 55)),   // Grass 3
        (new UUID("7a2b3a4a-53c2-53ac-5716-aac7d743c020"), new SKColor(90, 125, 55)),   // Grass 4
        (new UUID("8f458549-173b-23ff-d4ff-bfaa5ea2371b"), new SKColor(80, 105, 50)),   // Undergrowth 1
    };

    /// <summary>
    /// The species' leaf texture and fallback colour. An unknown species (the viewer draws the first one) is
    /// treated as the first of its kind.
    /// </summary>
    public static (UUID Texture, SKColor Fallback) Get(PCode pcode, byte state)
    {
        var table = pcode == PCode.Grass ? s_grasses : s_trees;
        return state < table.Length ? table[state] : table[0];
    }

    /// <summary>True for the PCodes the viewer draws as Linden plants.</summary>
    public static bool IsPlant(PCode pcode) => pcode is PCode.Tree or PCode.NewTree or PCode.Grass;

    /// <summary>
    /// The mean colour of a plant texture's leaves: its mostly opaque pixels (most of a leaf texture is transparent).
    /// A Linden tree texture is an atlas whose left half is opaque bark and whose right half holds the leaves; when
    /// the left half is opaque, only the right half counts. Null when nothing in it is visible.
    /// </summary>
    public static SKColor? VisibleMean(SKBitmap leaves)
    {
        // GetPixel answers unpremultiplied colour whatever the bitmap's layout; plant textures are at most 512 square.
        int w = leaves.Width, h = leaves.Height, half = w / 2;
        long opaqueLeft = 0;
        for (int y = 0; y < h; y++)
            for (int x = 0; x < half; x++)
                if (leaves.GetPixel(x, y).Alpha >= 250)
                    opaqueLeft++;
        int x0 = half > 0 && opaqueLeft >= 0.95 * half * h ? half : 0;

        long r = 0, g = 0, b = 0, n = 0;
        for (int y = 0; y < h; y++)
            for (int x = x0; x < w; x++)
            {
                SKColor c = leaves.GetPixel(x, y);
                if (c.Alpha < 192)
                    continue;
                r += c.Red;
                g += c.Green;
                b += c.Blue;
                n++;
            }
        if (n == 0)
            return null;
        return new SKColor((byte)(r / n), (byte)(g / n), (byte)(b / n));
    }
}
