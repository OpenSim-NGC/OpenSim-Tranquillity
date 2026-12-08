/*
 * Copyright (c) 2026, Tranquillity - OpenSimulator NGC
 * Utopia Skye LLC
 *
 * This Source Code Form is subject to the terms of the
 * Mozilla Public License, v. 2.0. If a copy of the MPL was not distributed
 * with this file, You can obtain one at http://mozilla.org/MPL/2.0/.
 */

using Nini.Config;
using OpenMetaverse;
using OpenSim.Framework;
using OpenSim.Region.CoreModules.World.Archiver;
using OpenSim.Region.CoreModules.World.Land;
using OpenSim.Region.CoreModules.World.Serialiser;
using OpenSim.Region.CoreModules.World.Terrain;
using OpenSim.Region.CoreModules.World.Warp3DMap;
using OpenSim.Region.Framework.Scenes;
using OpenSim.Tests.Common;
using SkiaSharp;
using Xunit;

namespace OpenSim.Region.CoreModules.Tests.World.Warp3DMap;

/// <summary>
/// Scenes for Warp3DImageModule tests: terrain, prims and textures placed where a test can read them back from the
/// tile. Tile pixel (x, y) is region position (x, 255 - y): north is up.
/// </summary>
internal static class Warp3DTileScene
{
    public const float WaterHeight = 20f;

    /// <param name="withAssetCache">Give the scene an asset cache, as every region server has (the plain test
    /// scene has none, so nothing a module caches is found again).</param>
    public static Scene NewScene(Func<int, int, float> height, bool withAssetCache = false)
    {
        Scene scene = (withAssetCache ? new SceneHelpers(new TestsAssetCache()) : new SceneHelpers()).SetupScene();
        scene.RegionInfo.RegionSettings.WaterHeight = WaterHeight;
        var map = scene.Heightmap;
        for (int x = 0; x < map.Width; x++)
            for (int y = 0; y < map.Height; y++)
                map[x, y] = height(x, y);
        return scene;
    }

    public static Warp3DImageModule AddModule(Scene scene, params (string Key, string Value)[] settings)
    {
        IConfigSource config = new IniConfigSource();
        IConfig map = config.AddConfig("Map");
        map.Set("MapImageModule", "Warp3DImageModule");
        foreach ((string key, string value) in settings)
            map.Set(key, value);
        Warp3DImageModule module = new();
        SceneHelpers.SetupSceneModules(scene, config, module);
        return module;
    }

    /// <summary>A single prim of the given shape; faces get <paramref name="texture"/> and <paramref name="color"/>.</summary>
    public static SceneObjectGroup AddPrim(Scene scene, PrimitiveBaseShape shape, Vector3 pos, Vector3 scale,
        UUID texture, Color4 color)
    {
        shape.Scale = scale;
        var te = new Primitive.TextureEntry(texture);
        te.DefaultTexture.RGBA = color;
        shape.Textures = te;
        SceneObjectGroup sog = new(UUID.Random(), pos, Quaternion.Identity, shape);
        scene.AddNewSceneObject(sog, false);
        return sog;
    }

    public static SceneObjectGroup AddBox(Scene scene, Vector3 pos, Vector3 scale, UUID texture, Color4 color)
        => AddPrim(scene, PrimitiveBaseShape.CreateBox(), pos, scale, texture, color);

    /// <summary>A tree or grass object as the viewer's plant tool rezzes it (ObjectAdd with a tree PCode).</summary>
    public static SceneObjectGroup AddPlant(Scene scene, PCode pcode, byte state, Vector3 pos, Vector3 scale)
    {
        PrimitiveBaseShape shape = new()
        {
            PCode = (byte)pcode,
            State = state,
            Scale = scale,
        };
        SceneObjectGroup sog = new(UUID.Random(), pos, Quaternion.Identity, shape);
        scene.AddNewSceneObject(sog, false);
        return sog;
    }

    /// <summary>A lossless JPEG 2000 texture asset filled with one colour, or with a two-colour checker.</summary>
    public static UUID AddTexture(Scene scene, SKColor a, SKColor? b = null, int size = 64)
    {
        using SKBitmap bmp = new(size, size, SKColorType.Bgra8888, SKAlphaType.Opaque);
        for (int y = 0; y < size; y++)
            for (int x = 0; x < size; x++)
                bmp.SetPixel(x, y, b is null || ((x / 8 + y / 8) & 1) == 0 ? a : b.Value);
        Assert.True(SkiaImageUtils.TryEncodeToJ2KLossless(bmp, out byte[] j2k), "texture encode");
        UUID id = UUID.Random();
        scene.AssetService.Store(new AssetBase(id, "tex", (sbyte)AssetType.Texture, UUID.Zero.ToString()) { Data = j2k });
        return id;
    }

    /// <summary>
    /// Puts a wrapper that counts Get calls in place of the scene's asset service, so what a render fetches can be
    /// counted (Warp3DMapTileTests.CountingAssets.Gets).
    /// </summary>
    public static OpenSim.Services.Interfaces.IAssetService CountFetches(Scene scene)
    {
        var field = typeof(Scene).GetField("m_AssetService",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
        var counting = Warp3DMapTileTests.CountingAssets.Wrap(scene.AssetService);
        field.SetValue(scene, counting);
        return counting;
    }

    public static void Store(Scene scene, UUID id, sbyte type, byte[] data)
        => scene.AssetService.Store(new AssetBase(id, "asset", type, UUID.Zero.ToString()) { Data = data });

    /// <summary>Loads an OAR into a new scene, for the dump tests.</summary>
    public static Scene LoadOar(string path)
    {
        Scene scene = new SceneHelpers().SetupScene();
        var archiver = new ArchiverModule();
        SceneHelpers.SetupSceneModules(scene, new LandManagementModule(), archiver, new SerialiserModule(),
            new TerrainModule());
        var loaded = new ManualResetEvent(false);
        string? message = null;
        scene.EventManager.OnOarFileLoaded += (guid, scenes, m) => { message = m; loaded.Set(); };
        using (FileStream fs = File.OpenRead(path))
            archiver.DearchiveRegion(fs);
        Assert.True(loaded.WaitOne(120000), "the OAR was not loaded");
        Assert.True(string.IsNullOrEmpty(message), "OAR load: " + message);
        return scene;
    }

    /// <summary>The mean colour of a square of the tile, centred on region position (x, y).</summary>
    public static (float R, float G, float B) Mean(SKBitmap tile, int x, int y, int half = 2)
    {
        float r = 0, g = 0, b = 0;
        int n = 0;
        float scale = tile.Width / 256f;
        int cx = (int)(x * scale), cy = (int)((255 - y) * scale);
        int h = (int)(half * scale);
        for (int py = cy - h; py <= cy + h; py++)
            for (int px = cx - h; px <= cx + h; px++)
            {
                SKColor c = tile.GetPixel(px, py);
                r += c.Red; g += c.Green; b += c.Blue; n++;
            }
        return (r / n, g / n, b / n);
    }

    public static float Luma((float R, float G, float B) c) => 0.299f * c.R + 0.587f * c.G + 0.114f * c.B;

    /// <summary>Writes the tile to $WARP3D_DUMP/name.png when that variable is set (for looking at it).</summary>
    public static void Dump(SKBitmap tile, string name)
    {
        string? dir = Environment.GetEnvironmentVariable("WARP3D_DUMP");
        if (string.IsNullOrEmpty(dir))
            return;
        Directory.CreateDirectory(dir);
        using SKImage img = SKImage.FromBitmap(tile);
        using SKData data = img.Encode(SKEncodedImageFormat.Png, 100);
        File.WriteAllBytes(Path.Combine(dir, name + ".png"), data.ToArray());
    }

    /// <summary>
    /// The terrain of the synthetic test region: 25 m land, a hill rising to about 70 m centred at (176, 176),
    /// a 10 m deep bay in the south-west corner, and a long east-facing slope from x = 20 to 60 in the north.
    /// </summary>
    public static float Terrain(int x, int y)
    {
        float h = 25f;
        float dx = x - 176, dy = y - 176;
        h += 45f * MathF.Exp(-(dx * dx + dy * dy) / (2 * 28f * 28f));
        if (x < 70 && y < 70)
            h = 10f + (MathF.Max(x, y) / 70f) * 15f;
        if (y > 200 && x >= 20 && x < 60)
            h += (60 - x) * 0.8f;
        return h;
    }
}
