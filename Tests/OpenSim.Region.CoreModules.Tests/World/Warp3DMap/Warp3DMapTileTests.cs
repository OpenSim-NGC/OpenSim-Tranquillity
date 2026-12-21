/*
 * Copyright (c) 2026, Tranquillity - OpenSimulator NGC
 * Utopia Skye LLC
 *
 * This Source Code Form is subject to the terms of the
 * Mozilla Public License, v. 2.0. If a copy of the MPL was not distributed
 * with this file, You can obtain one at http://mozilla.org/MPL/2.0/.
 */

using OpenMetaverse;
using OpenSim.Framework;
using OpenSim.Region.CoreModules.World.Warp3DMap;
using OpenSim.Region.Framework.Interfaces;
using OpenSim.Region.Framework.Scenes;
using SkiaSharp;
using Xunit;
using static OpenSim.Region.CoreModules.Tests.World.Warp3DMap.Warp3DTileScene;

namespace OpenSim.Region.CoreModules.Tests.World.Warp3DMap;

/// <summary>
/// The map tile Warp3DImageModule renders: terrain relief, plants, prim colours and textures, antialiasing and the
/// water colour.
/// </summary>
[Collection("Warp3D map tiles")]
public class Warp3DMapTileTests
{
    [Theory]
    [InlineData(0.4f, 0.5f, 60f, -1)]
    [InlineData(3f, 5f, 10f, 0)]
    [InlineData(12f, 0.5f, 2f, 1)]
    [InlineData(32f, 7f, 8f, 2)]
    [InlineData(100f, 4f, 10f, 3)]
    public void MapMeshDetailUsesTheVisibleFootprint(float x, float y, float z, int expected)
    {
        var detail = Warp3DImageModule.MapMeshDetail(new Vector3(x, y, z), new Warp3D.warp_Matrix());
        Assert.Equal(expected, detail.HasValue ? (int)detail.Value : -1);
    }

    [Fact]
    public void TallNarrowPrimUsesItsLengthWhenLaidOnItsSide()
    {
        var rotation = Warp3D.warp_Matrix.rotateMatrix(MathF.PI / 2f, 0f, 0f);
        var detail = Warp3DImageModule.MapMeshDetail(new Vector3(0.4f, 0.5f, 60f), rotation);
        Assert.Equal(OpenMetaverse.Rendering.DetailLevel.High, detail);
    }

    [Fact]
    public void CoLocatedPartsStayWithinTheGeometryAndPixelBudgets()
    {
        var scene = GreyTerrainScene((x, y) => 25f);
        for (int i = 0; i < 64; i++)
            AddBox(scene, new Vector3(117, 113, 28 + i), new Vector3(12, 12, 0.5f),
                UUID.Zero, new Color4(i / 64f, 0, 1, 1));
        var module = AddModule(scene);
        var passes = new List<(int Pixels, int Parts)>();
        module.ObservePass = (w, h, n) => passes.Add((w * h, n));
        using var reference = module.CreateMapTile();
        Assert.NotNull(reference);
        int fullPixels = Assert.Single(passes).Pixels;
        passes.Clear();
        module.MaxPartsPerPass = 8;
        var clock = System.Diagnostics.Stopwatch.StartNew();
        using var result = module.CreateMapTile();
        Assert.NotNull(result);
        Assert.NotEmpty(passes);
        TestContext.Current.TestOutputHelper?.WriteLine($"fullPixels={fullPixels} passes={passes.Count} peakPixels={passes.Max(p => p.Pixels)} peakParts={passes.Max(p => p.Parts)} elapsedMs={clock.ElapsedMilliseconds}");
        Assert.InRange(passes.Max(p => p.Parts), 1, 8);
        Assert.True(passes.Max(p => p.Pixels) <= fullPixels / 2);
        Assert.True(reference.GetPixelSpan().SequenceEqual(result.GetPixelSpan()));
    }

    [Fact]
    public void SectionedRenderPreservesTexturedPrimsAcrossBothAxes()
    {
        Scene scene = GreyTerrainScene((x, y) => 25f);
        UUID checks = AddTexture(scene, SKColors.DarkGreen, SKColors.Orange);
        AddBox(scene, new Vector3(127, 125, 29), new Vector3(50, 36, 5), checks, Color4.White);
        AddBox(scene, new Vector3(90, 156, 27), new Vector3(12, 12, 4), UUID.Zero, Color4.White);
        AddBox(scene, new Vector3(165, 90, 27), new Vector3(16, 8, 4), UUID.Zero, Color4.White);
        var module = AddModule(scene, ("TexturePrimSize", "8"));
        using var reference = module.CreateMapTile();
        module.MaxPartsPerPass = 1;
        using var sectioned = module.CreateMapTile();
        Assert.NotNull(sectioned);
        Assert.True(reference.GetPixelSpan().SequenceEqual(sectioned.GetPixelSpan()),
            "Section boundaries changed the finished map pixels.");
    }

    private sealed class CountingTerrain() : TerrainChannel(256, 256), ITerrainChannel
    {
        public long Samples { get; set; }

        float ITerrainChannel.this[int x, int y]
        {
            get { Samples++; return this[x, y]; }
            set => this[x, y] = value;
        }
    }

    [Fact]
    public void SectionedRenderSamplesTerrainOnceAndKeepsShorelineAndTransparentFaces()
    {
        Scene scene = GreyTerrainScene(Ridge);
        var terrain = new CountingTerrain();
        for (int y = 0; y < terrain.Height; y++)
            for (int x = 0; x < terrain.Width; x++)
                terrain[x, y] = Ridge(x, y) - 10f + y / 32f;
        scene.Heightmap = terrain;
        for (int x = 32; x < 256; x += 64)
            for (int y = 32; y < 256; y += 64)
                AddBox(scene, new Vector3(x, y, 22), new Vector3(9, 11, 8), UUID.Zero, new Color4(1, 0, 0, 0.5f));

        var module = AddModule(scene);
        terrain.Samples = 0;
        using var reference = module.CreateMapTile();
        long singlePassSamples = terrain.Samples;
        module.MaxPartsPerPass = 2;
        terrain.Samples = 0;
        using var sectioned = module.CreateMapTile();

        Assert.NotNull(reference);
        Assert.NotNull(sectioned);
        Assert.True(reference.GetPixelSpan().SequenceEqual(sectioned.GetPixelSpan()));
        Assert.InRange(terrain.Samples, 1, singlePassSamples * 2);
    }

    [Fact]
    public void RectangularMapKeepsEdgePixelsWhenTerrainGridDoesNotDivideHeight()
    {
        var scene = new OpenSim.Tests.Common.SceneHelpers().SetupScene("Map test", UUID.Random(), 1000, 1000,
            768, 512, new Nini.Config.IniConfigSource());
        for (int y = 0; y < 512; y++)
            for (int x = 0; x < 768; x++)
                scene.Heightmap[x, y] = 12f + x / 16f + 4f * MathF.Sin(y / 17f);
        UUID texture = AddTexture(scene, SKColors.Green, SKColors.SandyBrown);
        SetTerrain(scene, texture, texture, texture, texture);
        foreach (int y in new[] { 3, 150, 508 })
            foreach (int x in new[] { 12, 383, 754 })
                AddBox(scene, new Vector3(x, y, 60), new Vector3(30, 30, 6), texture, Color4.White);

        var module = AddModule(scene, ("TexturePrimSize", "8"));
        using var reference = module.CreateMapTile();
        module.MaxPartsPerPass = 2;
        using var sectioned = module.CreateMapTile();

        Assert.NotNull(reference);
        Assert.NotNull(sectioned);
        Assert.True(reference.GetPixelSpan().SequenceEqual(sectioned.GetPixelSpan()));
    }

    private static readonly SKColor Grey = new(128, 128, 128);

    /// <summary>A scene whose four terrain textures are one plain grey, so terrain colour does not vary by layer.</summary>
    private static Scene GreyTerrainScene(Func<int, int, float> height)
    {
        Scene scene = NewScene(height);
        UUID grey = AddTexture(scene, Grey);
        SetTerrain(scene, grey, grey, grey, grey);
        return scene;
    }

    private static SKBitmap Render(Scene scene, params (string, string)[] settings)
        => AddModule(scene, settings).CreateMapTile();

    // A ridge running north-south along x = 128, 40 m high with 45 degree flanks, on flat 25 m land.
    private static float Ridge(int x, int y) => 25f + MathF.Max(0f, 40f - MathF.Abs(x - 128));

    [Fact]
    public void Terrain_SlopeFacingTheNorthWestSunIsLighterThanTheSlopeFacingAway()
    {
        using SKBitmap tile = Render(GreyTerrainScene(Ridge));
        Dump(tile, "test-ridge");

        float flat = Luma(Mean(tile, 40, 128));
        float west = Luma(Mean(tile, 108, 128));
        float east = Luma(Mean(tile, 148, 128));

        Assert.True(west > east + 25, $"no relief: west flank {west}, east flank {east}, flat {flat}");
        Assert.True(east < flat - 15, $"the east flank {east} is not darker than flat ground {flat}");
    }

    [Fact]
    public void Plants_ATreeIsDrawnWhereItStands()
    {
        Scene scene = GreyTerrainScene((x, y) => 25f);
        AddPlant(scene, PCode.Tree, (byte)Tree.Oak, new Vector3(128, 128, 25), new Vector3(8, 8, 10));
        AddPlant(scene, PCode.Grass, 0, new Vector3(60, 60, 25), new Vector3(10, 10, 1));
        using SKBitmap tile = Render(scene);
        Dump(tile, "test-plants");

        var ground = Mean(tile, 200, 200);
        var tree = Mean(tile, 128, 128, 1);
        var grass = Mean(tile, 60, 60, 1);

        Assert.True(tree.G > tree.R + 15 && tree.G > tree.B + 15, $"no tree: {tree}, ground {ground}");
        Assert.True(grass.G > grass.R + 15 && grass.G > grass.B + 15, $"no grass: {grass}, ground {ground}");
    }

    /// <summary>
    /// A Linden tree texture is an atlas: opaque bark in its left half, leaves on transparency in its right half. The
    /// tree is drawn in its leaves' colour, not the bark's.
    /// </summary>
    [Fact]
    public void Plants_ATreeTakesItsLeavesColourNotItsBarks()
    {
        Scene scene = GreyTerrainScene((x, y) => 25f);
        using (SKBitmap atlas = new(64, 64, SKColorType.Bgra8888, SKAlphaType.Unpremul))
        {
            for (int y = 0; y < 64; y++)
                for (int x = 0; x < 64; x++)
                    atlas.SetPixel(x, y, x < 32 ? new SKColor(120, 80, 50)
                        : x >= 40 && x < 56 && y >= 8 && y < 24 ? new SKColor(40, 140, 40) : SKColors.Transparent);
            Assert.True(SkiaImageUtils.TryEncodeToJ2KLossless(atlas, out byte[] j2k), "texture encode");
            Store(scene, new UUID("6de37e4e-7029-61f5-54b8-f5e63f983f58"), (sbyte)AssetType.Texture, j2k);
        }
        AddPlant(scene, PCode.Tree, (byte)Tree.Plumeria, new Vector3(128, 128, 25), new Vector3(8, 8, 10));
        using SKBitmap tile = Render(scene);

        var tree = Mean(tile, 128, 128, 1);
        Assert.True(tree.G > tree.R + 30, $"the tree is not in its leaves' green: {tree}");
    }

    [Fact]
    public void Plants_DrawPlantsOnMapTileFalse_LeavesThemOut()
    {
        Scene scene = GreyTerrainScene((x, y) => 25f);
        AddPlant(scene, PCode.Tree, (byte)Tree.Oak, new Vector3(128, 128, 25), new Vector3(8, 8, 10));
        using SKBitmap tile = Render(scene, ("DrawPlantsOnMapTile", "false"));

        var spot = Mean(tile, 128, 128, 1);
        Assert.True(MathF.Abs(spot.G - spot.R) < 10, $"a tree was drawn: {spot}");
    }

    [Fact]
    public void Prims_AnUntexturedFaceKeepsItsColour()
    {
        Scene scene = GreyTerrainScene((x, y) => 25f);
        AddBox(scene, new Vector3(128, 128, 27), new Vector3(20, 20, 4), UUID.Zero, new Color4(0.9f, 0.5f, 0.1f, 1f));
        using SKBitmap tile = Render(scene);

        var box = Mean(tile, 128, 128);
        Assert.True(box.R > 190 && box.G > 95 && box.G < 160 && box.B < 60, $"orange face drawn as {box}");
    }

    [Fact]
    public void Prims_ASmallPrimIsDrawnInItsTexturesAverageColour()
    {
        // TexturePrimSize 48: the 8 m box's diagonal is under it, the 40 m box's is over it.
        Scene scene = GreyTerrainScene((x, y) => 25f);
        UUID checker = AddTexture(scene, new SKColor(220, 30, 30), new SKColor(240, 230, 40));
        AddBox(scene, new Vector3(60, 128, 26), new Vector3(8, 8, 2), checker, Color4.White);
        AddBox(scene, new Vector3(170, 128, 26), new Vector3(40, 40, 2), checker, Color4.White);
        using SKBitmap tile = Render(scene);
        Dump(tile, "test-primsize");

        Assert.True(Spread(tile, 60, 128, 3) < 20, $"the small box is textured: spread {Spread(tile, 60, 128, 3)}");
        Assert.True(Spread(tile, 170, 128, 15) > 40, $"the large box is not textured: spread {Spread(tile, 170, 128, 15)}");
    }

    [Fact]
    public void Tile_EdgesAreAntialiased()
    {
        // A white box whose west edge is at x = 90.5: the pixel column 90 is half box, half ground.
        Scene scene = GreyTerrainScene((x, y) => 25f);
        AddBox(scene, new Vector3(100.5f, 128, 26), new Vector3(20, 20, 2), UUID.Zero, Color4.White);
        using SKBitmap tile = Render(scene);

        float inside = Luma(Mean(tile, 100, 128, 0));
        float outside = Luma(Mean(tile, 80, 128, 0));
        float edge = Luma(Mean(tile, 90, 128, 0));
        Assert.True(edge > outside + 20 && edge < inside - 20,
            $"edge pixel {edge} is not between ground {outside} and box {inside}");
    }

    [Fact]
    public void Water_UsesMapColorWater()
    {
        Scene scene = GreyTerrainScene((x, y) => x < 128 ? 10f : 30f);
        using SKBitmap tile = Render(scene, ("MapColorWater", "#C00000"));

        var water = Mean(tile, 60, 128);
        Assert.True(water.R > water.G + 60 && water.R > water.B + 60, $"water drawn as {water}");
    }

    [Fact]
    public void Splat_TextureLargerThanTheHeightmapFollowsTheTerrain()
    {
        // Colours by height (TextureOnMapTile off): low ground in the west, high in the east.
        Scene scene = NewScene((x, y) => x * 0.5f);
        using SKBitmap splat = Splat(scene, textured: false, size: 512);

        SKColor west = splat.GetPixel(10, 256);
        SKColor east = splat.GetPixel(500, 256);
        Assert.NotEqual(west, east);
    }

    [Fact]
    public void Splat_ASecondRenderUsesTheCachedDetailTextures()
    {
        Scene scene = NewScene((x, y) => 25f + x * 0.2f, withAssetCache: true);
        SetTerrain(scene, AddTexture(scene, new SKColor(200, 40, 40)), AddTexture(scene, new SKColor(40, 200, 40)),
            AddTexture(scene, new SKColor(40, 40, 200)), AddTexture(scene, new SKColor(200, 200, 40)));
        var counting = CountingAssets.Wrap(scene.AssetService);

        using SKBitmap first = Splat(scene, textured: true, size: 256, counting);
        int fetched = CountingAssets.Gets(counting);
        using SKBitmap second = Splat(scene, textured: true, size: 256, counting);

        Assert.Equal(4, fetched);
        Assert.Equal(fetched, CountingAssets.Gets(counting)); // the second splat fetched and decoded nothing again
        for (int y = 0; y < 256; y += 32)
            for (int x = 0; x < 256; x += 32)
                Assert.Equal(first.GetPixel(x, y), second.GetPixel(x, y));
    }

    /// <summary>
    /// The terrain's textures are fetched and decoded once: a second map tile takes the slots' kinds and the detail
    /// textures from what the first left, and fetches nothing.
    /// </summary>
    [Fact]
    public void Tile_ASecondRenderFetchesNothingForTheTerrain()
    {
        Scene scene = NewScene((x, y) => 25f + x * 0.2f, withAssetCache: true);
        SetTerrain(scene, AddTexture(scene, new SKColor(200, 40, 40)), AddTexture(scene, new SKColor(40, 200, 40)),
            AddTexture(scene, new SKColor(40, 40, 200)), AddTexture(scene, new SKColor(200, 200, 40)));
        var counting = CountFetches(scene);
        var module = AddModule(scene);

        using (SKBitmap first = module.CreateMapTile()) { }
        int afterFirst = CountingAssets.Gets(counting);
        using (SKBitmap second = module.CreateMapTile()) { }

        Assert.True(afterFirst > 0, "the first render fetched nothing");
        Assert.Equal(afterFirst, CountingAssets.Gets(counting));
    }

    /// <summary>WriteJpeg2000Image gives JPEG 2000 (it gave JPEG), a 256 pixel tile for a 256 m region.</summary>
    [Fact]
    public void WriteJpeg2000Image_GivesAJpeg2000Tile()
    {
        Scene scene = GreyTerrainScene((x, y) => 25f);
        byte[] bytes = AddModule(scene).WriteJpeg2000Image();

        Assert.NotNull(bytes);
        bool codestream = bytes.Length > 4 && bytes[0] == 0xFF && bytes[1] == 0x4F;
        bool jp2 = bytes.Length > 12 && bytes[4] == (byte)'j' && bytes[5] == (byte)'P';
        Assert.True(codestream || jp2, "not JPEG 2000: " + Convert.ToHexString(bytes, 0, Math.Min(12, bytes.Length)));
        using SKBitmap decoded = CoreJ2K.J2kImage.FromBytes(bytes).As<SKBitmap>();
        Assert.Equal(256, decoded.Width);
        Assert.Equal(256, decoded.Height);
    }

    /// <summary>An asset service that counts Get calls and passes everything through.</summary>
    public class CountingAssets : System.Reflection.DispatchProxy
    {
        private OpenSim.Services.Interfaces.IAssetService m_inner = null!;
        private int m_gets;

        public static OpenSim.Services.Interfaces.IAssetService Wrap(OpenSim.Services.Interfaces.IAssetService inner)
        {
            var proxy = Create<OpenSim.Services.Interfaces.IAssetService, CountingAssets>();
            ((CountingAssets)(object)proxy).m_inner = inner;
            return proxy;
        }

        public static int Gets(OpenSim.Services.Interfaces.IAssetService proxy) => ((CountingAssets)(object)proxy).m_gets;

        protected override object? Invoke(System.Reflection.MethodInfo? method, object?[]? args)
        {
            if (method!.Name == "Get")
                m_gets++;
            return method.Invoke(m_inner, args);
        }
    }

    [Fact]
    public void Terrain_AMaterialSlotIsDrawnInItsBaseColourTexture()
    {
        Scene scene = NewScene((x, y) => 25f);
        UUID red = AddTexture(scene, new SKColor(200, 30, 30));
        UUID material = AddMaterial(scene, red, Color4.White);
        SetTerrain(scene, material, material, material, material);
        using SKBitmap tile = Render(scene);

        var ground = Mean(tile, 128, 128);
        Assert.True(ground.R > ground.G + 80 && ground.R > ground.B + 80, $"material terrain drawn as {ground}");
    }

    [Fact]
    public void Terrain_AMaterialSlotWithoutATextureIsDrawnInItsBaseColourFactor()
    {
        Scene scene = NewScene((x, y) => 25f);
        UUID material = AddMaterial(scene, UUID.Zero, new Color4(0.1f, 0.2f, 0.9f, 1f));
        SetTerrain(scene, material, material, material, material);
        using SKBitmap tile = Render(scene);

        var ground = Mean(tile, 128, 128);
        Assert.True(ground.B > ground.R + 80 && ground.B > ground.G + 60, $"material terrain drawn as {ground}");
    }

    [Fact]
    public void Prims_AFaceWithARenderMaterialShowsTheMaterialsBaseColour()
    {
        Scene scene = GreyTerrainScene((x, y) => 25f);
        UUID checker = AddTexture(scene, new SKColor(220, 30, 30), new SKColor(240, 230, 40));
        UUID material = AddMaterial(scene, UUID.Zero, new Color4(0.1f, 0.8f, 0.2f, 1f));
        SceneObjectGroup box = AddBox(scene, new Vector3(128, 128, 26), new Vector3(60, 60, 2), checker, Color4.White);
        var entries = new Primitive.RenderMaterials.RenderMaterialEntry[6];
        for (int i = 0; i < 6; i++)
        {
            entries[i].te_index = (byte)i;
            entries[i].id = material;
        }
        box.RootPart.Shape.RenderMaterials = new Primitive.RenderMaterials { entries = entries };
        using SKBitmap tile = Render(scene);

        var top = Mean(tile, 128, 128, 6);
        Assert.True(top.G > top.R + 80 && top.G > top.B + 80, $"PBR face drawn as {top}");
    }

    /// <summary>Sets the four terrain slots as Scene does for textures: the legacy and the PBR ids alike.</summary>
    private static void SetTerrain(Scene scene, UUID t1, UUID t2, UUID t3, UUID t4)
    {
        RegionSettings rs = scene.RegionInfo.RegionSettings;
        rs.TerrainTexture1 = rs.TerrainPBR1 = t1;
        rs.TerrainTexture2 = rs.TerrainPBR2 = t2;
        rs.TerrainTexture3 = rs.TerrainPBR3 = t3;
        rs.TerrainTexture4 = rs.TerrainPBR4 = t4;
    }

    /// <summary>A material asset as the viewer's material editor saves it: GLTF 2.0 JSON inside an LLSD map.</summary>
    private static UUID AddMaterial(Scene scene, UUID baseColorTexture, Color4 factor)
    {
        string f = FormattableString.Invariant($"[{factor.R},{factor.G},{factor.B},{factor.A}]");
        string json = baseColorTexture.IsZero()
            ? "{\"asset\":{\"version\":\"2.0\"},\"materials\":[{\"pbrMetallicRoughness\":{\"baseColorFactor\":" + f + "}}]}"
            : "{\"asset\":{\"version\":\"2.0\"},\"images\":[{\"uri\":\"" + baseColorTexture + "\"}],"
              + "\"textures\":[{\"source\":0}],\"materials\":[{\"pbrMetallicRoughness\":{\"baseColorFactor\":" + f
              + ",\"baseColorTexture\":{\"index\":0}}}]}";
        var asset = new OpenMetaverse.StructuredData.OSDMap
        {
            ["version"] = "1.1",
            ["type"] = "GLTF 2.0",
            ["data"] = json,
        };
        UUID id = UUID.Random();
        Store(scene, id, (sbyte)AssetType.Material, OpenMetaverse.StructuredData.OSDParser.SerializeLLSDXmlBytes(asset));
        return id;
    }

    private static SKBitmap Splat(Scene scene, bool textured, int size,
        OpenSim.Services.Interfaces.IAssetService? assets = null)
    {
        RegionSettings rs = scene.RegionInfo.RegionSettings;
        return TerrainSplat.Splat(scene.Heightmap,
            new[] { rs.TerrainTexture1, rs.TerrainTexture2, rs.TerrainTexture3, rs.TerrainTexture4 },
            new[] { (float)rs.Elevation1SW, (float)rs.Elevation1NW, (float)rs.Elevation1SE, (float)rs.Elevation1NE },
            new[] { (float)rs.Elevation2SW, (float)rs.Elevation2NW, (float)rs.Elevation2SE, (float)rs.Elevation2NE },
            scene.RegionInfo.WorldLocX, scene.RegionInfo.WorldLocY, assets ?? scene.AssetService, null,
            textured, false, size, size);
    }

    /// <summary>The largest difference in luma between pixels in a square around region position (x, y).</summary>
    private static float Spread(SKBitmap tile, int x, int y, int half)
    {
        float min = float.MaxValue, max = float.MinValue;
        for (int dy = -half; dy <= half; dy++)
            for (int dx = -half; dx <= half; dx++)
            {
                float l = Luma(Mean(tile, x + dx, y + dy, 0));
                min = MathF.Min(min, l);
                max = MathF.Max(max, l);
            }
        return max - min;
    }
}
