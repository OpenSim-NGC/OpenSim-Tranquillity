/* Copyright (c) 2026 Legion Builds
 *
 * This Source Code Form is subject to the terms of the Mozilla Public
 * License, v. 2.0. If a copy of the MPL was not distributed with this
 * file, You can obtain one at https://mozilla.org/MPL/2.0/.
 */

using Nini.Config;
using OpenSim.Region.CoreModules.World.LegacyMap;
using OpenSim.Region.Framework.Scenes;
using OpenSim.Tests.Common;
using SkiaSharp;
using Xunit;

namespace OpenSim.Region.CoreModules.Tests.World.LegacyMap;

/// <summary>
/// The textured terrain renderer blends the four corners' terrain heights across the region. The terrain here is
/// flat at 30m. A corner set far above it draws there in the first terrain colour, and a corner set below it in the
/// fourth.
/// </summary>
public class TexturedMapTileRendererTests
{
    private static readonly SKColor Lowest = new(255, 0, 0);
    private static readonly SKColor Highest = new(0, 0, 255);

    private enum Corner { SW, NW, SE, NE }

    // A pixel 8m in from each corner. The bitmap's top row is the region's north edge.
    private static readonly (int X, int Y)[] NearCorner = { (8, 247), (8, 8), (247, 247), (247, 8) };

    [Theory]
    [InlineData((int)Corner.SW)]
    [InlineData((int)Corner.NW)]
    [InlineData((int)Corner.SE)]
    [InlineData((int)Corner.NE)]
    public void TerrainToBitmap_WithOneCornerRaised_UsesItsHeightsOnlyNearThatCorner(int raised)
    {
        using SKBitmap tile = Tile((Corner)raised);

        for (int corner = 0; corner < 4; corner++)
        {
            SKColor want = corner == raised ? Lowest : Highest;
            SKColor got = tile.GetPixel(NearCorner[corner].X, NearCorner[corner].Y);
            Assert.True(want == got, $"near {(Corner)corner}: expected {want}, got {got}");
        }
    }

    [Theory]
    [InlineData((int)Corner.NW)]
    [InlineData((int)Corner.SE)]
    [InlineData((int)Corner.NE)]
    public void TerrainToBitmap_InTheMiddle_GivesEveryCornerAQuarter(int raised)
    {
        using SKBitmap tile = Tile((Corner)raised);

        // A quarter of the raised corner's 200m is still above the terrain.
        Assert.Equal(Lowest, tile.GetPixel(128, 127));
    }

    private static SKBitmap Tile(Corner raised)
    {
        Scene scene = new SceneHelpers().SetupScene();
        var map = scene.Heightmap;
        for (int x = 0; x < map.Width; x++)
            for (int y = 0; y < map.Height; y++)
                map[x, y] = 30f;

        var settings = scene.RegionInfo.RegionSettings;
        (settings.Elevation1SW, settings.Elevation2SW) = Heights(raised == Corner.SW);
        (settings.Elevation1NW, settings.Elevation2NW) = Heights(raised == Corner.NW);
        (settings.Elevation1SE, settings.Elevation2SE) = Heights(raised == Corner.SE);
        (settings.Elevation1NE, settings.Elevation2NE) = Heights(raised == Corner.NE);

        IniConfigSource config = new();
        IConfig mapConfig = config.AddConfig("Map");
        mapConfig.Set("MapColor1", "#FF0000");
        mapConfig.Set("MapColor4", "#0000FF");
        TexturedMapTileRenderer renderer = new();
        renderer.Initialise(scene, config);

        SKBitmap tile = new(map.Width, map.Height);
        renderer.TerrainToBitmap(tile);
        return tile;
    }

    private static (double, double) Heights(bool raised) => raised ? (200, 201) : (0, 1);
}
