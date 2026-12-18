/*
 * Copyright (c) 2025, Tranquillity - OpenSimulator NGC
 * Utopia Skye LLC
 *
 * This Source Code Form is subject to the terms of the
 * Mozilla Public License, v. 2.0. If a copy of the MPL was not distributed
 * with this file, You can obtain one at http://mozilla.org/MPL/2.0/.
 */

using Nini.Config;
using OpenMetaverse;
using OpenSim.Region.CoreModules.Tests.World.Warp3DMap;
using OpenSim.Region.CoreModules.World.LegacyMap;
using OpenSim.Region.Framework.Scenes;
using OpenSim.Tests.Common;
using OpenSimNGC.J2k;
using SkiaSharp;
using Xunit;

namespace OpenSim.Region.CoreModules.Tests.World.LegacyMap;

/// <summary>
/// The map tile the default map image module (MapImageModule) draws for a region: land drawn by the textured or
/// the shaded terrain renderer, as TextureOnMapTile chooses, and water where the terrain is below the water height.
/// </summary>
public class MapImageModuleTests
{
    // MapColorWater's default, in TexturedMapTileRenderer and ShadedMapTileRenderer.
    private static readonly SKColor Water = new(0x1D, 0x47, 0x5F);

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AFlatRegionIsNotDrawnBlack(bool textureOnMapTile)
    {
        using SKBitmap tile = Tile(textureOnMapTile, (x, y) => 25f);

        Assert.NotNull(tile);
        for (int y = 0; y < tile.Height; y++)
            for (int x = 0; x < tile.Width; x++)
                Assert.True(tile.GetPixel(x, y) != SKColors.Black, $"pixel <{x},{y}> is black");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void TerrainBelowTheWaterIsDrawnInTheWaterColour(bool textureOnMapTile)
    {
        // The west half is 10m, under the default 20m water; the east half is land at 30m.
        using SKBitmap tile = Tile(textureOnMapTile, (x, y) => x < 128 ? 10f : 30f);

        Assert.NotNull(tile);
        Assert.Equal(Water, tile.GetPixel(20, 128));
        Assert.Equal(Water, tile.GetPixel(100, 10));
        SKColor land = tile.GetPixel(200, 128);
        Assert.NotEqual(Water, land);
        Assert.NotEqual(SKColors.Black, land);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ObjectOverlayUsesTheConfiguredVisibilityAndDecodedTint(bool drawObjects)
    {
        Scene scene = Warp3DTileScene.NewScene((x, y) => 25f);
        IConfigSource config = new IniConfigSource();
        var map = config.AddConfig("Map");
        map.Set("DrawPrimOnMapTile", drawObjects.ToString());
        MapImageModule module = new();
        SceneHelpers.SetupSceneModules(scene, config, module);
        using SKBitmap terrain = module.CreateMapTile();

        Vector3 size = new(12, 12, 4);
        Warp3DTileScene.AddBox(scene, new Vector3(64, 128, 27), size, UUID.Random(), Color4.White);
        Warp3DTileScene.AddBox(scene, new Vector3(128, 128, 27), size, UUID.Random(), new Color4(1f, 0f, 0f, 1f));
        Warp3DTileScene.AddBox(scene, new Vector3(192, 128, 27), size, UUID.Random(), new Color4(1f, 1f, 1f, 0f));
        using SKBitmap tile = module.CreateMapTile();

        Assert.Equal(drawObjects ? SKColors.Gray : terrain.GetPixel(64, 128), tile.GetPixel(64, 128));
        Assert.Equal(drawObjects ? SKColors.Red : terrain.GetPixel(128, 128), tile.GetPixel(128, 128));
        Assert.Equal(terrain.GetPixel(192, 128), tile.GetPixel(192, 128));
    }

    [Fact]
    public void TheJpeg2000MapTileIsOneBareCodestreamThatDecodesToTheTile()
    {
        // The west half is water, the east half land: an edge for the encoder to keep.
        Func<int, int, float> height = (x, y) => x < 128 ? 10f : 30f;
        using SKBitmap tile = Tile(false, height);
        byte[] j2k = Module(false, height).WriteJpeg2000Image();

        Assert.NotNull(j2k);
        Assert.Equal(0xFF, j2k[0]);
        Assert.Equal(0x4F, j2k[1]);   // SOC: a bare codestream, as viewers take textures
        Assert.True(Jpeg2000.TryReadInfo(j2k, out J2kInfo info));
        Assert.Equal((tile.Width, tile.Height, 3), (info.Width, info.Height, info.Components));

        using SKBitmap back = Jpeg2000.DecodeBitmap(j2k);
        Assert.NotNull(back);
        foreach ((int x, int y) in new[] { (20, 128), (100, 10), (200, 128), (240, 240) })
        {
            SKColor want = tile.GetPixel(x, y), got = back.GetPixel(x, y);
            Assert.InRange(got.Red - want.Red, -6, 6);
            Assert.InRange(got.Green - want.Green, -6, 6);
            Assert.InRange(got.Blue - want.Blue, -6, 6);
        }
    }

    private static SKBitmap Tile(bool textureOnMapTile, Func<int, int, float> height) =>
        Module(textureOnMapTile, height).CreateMapTile();

    private static MapImageModule Module(bool textureOnMapTile, Func<int, int, float> height)
    {
        Scene scene = new SceneHelpers().SetupScene();
        var map = scene.Heightmap;
        for (int x = 0; x < map.Width; x++)
            for (int y = 0; y < map.Height; y++)
                map[x, y] = height(x, y);

        IConfigSource config = new IniConfigSource();
        config.AddConfig("Map").Set("TextureOnMapTile", textureOnMapTile.ToString());
        MapImageModule module = new();
        SceneHelpers.SetupSceneModules(scene, config, module);
        return module;
    }
}
