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
using OpenSim.Region.CoreModules.World.Archiver;
using OpenSim.Region.CoreModules.World.Serialiser;
using OpenSim.Region.CoreModules.World.Terrain;
using OpenSim.Tests.Common;
using OpenSim.Region.Framework.Scenes;
using SkiaSharp;
using Xunit;

namespace OpenSim.Region.CoreModules.Tests.World.Warp3DMap;

/// <summary>
/// Renders tiles to look at, not to check: set WARP3D_DUMP to a directory to get the PNGs, and WARP3D_OAR to an OAR
/// to render that region too. Without WARP3D_DUMP the tests are skipped.
/// </summary>
[Collection("Warp3D map tiles")]
public class Warp3DTileDumpTests
{
    private static bool Dumping => !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("WARP3D_DUMP"));

    [Fact]
    public void DumpSyntheticRegion()
    {
        Assert.SkipUnless(Dumping, "WARP3D_DUMP is not set");
        Scene scene = Warp3DTileScene.NewScene(Warp3DTileScene.Terrain);
        UUID checker = Warp3DTileScene.AddTexture(scene, new SKColor(200, 40, 40), new SKColor(240, 220, 60));
        UUID plain = Warp3DTileScene.AddTexture(scene, new SKColor(60, 90, 200));
        Warp3DTileScene.AddBox(scene, new Vector3(100, 200, 30), new Vector3(40, 30, 8), checker, Color4.White);
        Warp3DTileScene.AddBox(scene, new Vector3(100, 140, 28), new Vector3(20, 20, 4), UUID.Zero,
            new Color4(0.9f, 0.5f, 0.1f, 1f));
        Warp3DTileScene.AddBox(scene, new Vector3(140, 100, 28), new Vector3(6, 6, 6), plain, Color4.White);
        for (int i = 0; i < 6; i++)
            Warp3DTileScene.AddPlant(scene, PCode.Tree, (byte)Tree.Oak, new Vector3(200 + i * 8, 60, 26),
                new Vector3(6, 6, 10));
        Warp3DTileScene.AddPlant(scene, PCode.Tree, (byte)Tree.Pine1, new Vector3(220, 90, 26), new Vector3(4, 4, 12));
        Warp3DTileScene.AddPlant(scene, PCode.Grass, (byte)Grass.Grass0, new Vector3(160, 40, 25), new Vector3(8, 8, 1));

        var module = Warp3DTileScene.AddModule(scene, ("RenderMeshes", "true"));
        using SKBitmap tile = module.CreateMapTile();
        Warp3DTileScene.Dump(tile, "synthetic");
    }

    [Fact]
    public void DumpOarRegion()
    {
        string? oar = Environment.GetEnvironmentVariable("WARP3D_OAR");
        Assert.SkipUnless(Dumping && !string.IsNullOrEmpty(oar), "WARP3D_DUMP or WARP3D_OAR is not set");
        Scene scene = Warp3DTileScene.LoadOar(oar!);
        var module = Warp3DTileScene.AddModule(scene, ("RenderMeshes", "true"));
        using SKBitmap tile = module.CreateMapTile();
        Warp3DTileScene.Dump(tile, "oar-" + Path.GetFileNameWithoutExtension(oar));
    }

    /// <summary>
    /// Writes the synthetic region, with a forest and a few buildings, as $WARP3D_DUMP/synthetic.oar: something to
    /// load into a running region (load oar) and compare map tiles on.
    /// </summary>
    [Fact]
    public void DumpSyntheticOar()
    {
        Assert.SkipUnless(Dumping, "WARP3D_DUMP is not set");
        Scene scene = Warp3DTileScene.NewScene(Warp3DTileScene.Terrain);
        var archiver = new ArchiverModule();
        SceneHelpers.SetupSceneModules(scene, archiver, new SerialiserModule(), new TerrainModule());
        var map = scene.Heightmap;
        for (int x = 0; x < map.Width; x++)
            for (int y = 0; y < map.Height; y++)
                map[x, y] = Warp3DTileScene.Terrain(x, y);

        UUID roof = Warp3DTileScene.AddTexture(scene, new SKColor(150, 60, 50), new SKColor(120, 45, 40));
        UUID road = Warp3DTileScene.AddTexture(scene, new SKColor(70, 70, 72), new SKColor(80, 80, 82));
        Warp3DTileScene.AddBox(scene, new Vector3(128, 110, 25.2f), new Vector3(200, 6, 0.4f), road, Color4.White);
        for (int i = 0; i < 5; i++)
            Warp3DTileScene.AddBox(scene, new Vector3(60 + i * 30, 125, 28), new Vector3(16, 12, 6), roof, Color4.White);
        Warp3DTileScene.AddBox(scene, new Vector3(100, 200, 30), new Vector3(40, 30, 8), UUID.Zero,
            new Color4(0.85f, 0.85f, 0.8f, 1f));
        var rnd = new Random(7);
        for (int i = 0; i < 60; i++)
        {
            float x = 140 + (float)rnd.NextDouble() * 100, y = 20 + (float)rnd.NextDouble() * 70;
            Tree t = rnd.Next(3) switch { 0 => Tree.Oak, 1 => Tree.Pine1, _ => Tree.Eucalyptus };
            float s = 5 + (float)rnd.NextDouble() * 4;
            Warp3DTileScene.AddPlant(scene, PCode.Tree, (byte)t, new Vector3(x, y, Warp3DTileScene.Terrain((int)x, (int)y)),
                new Vector3(s, s, s * 1.6f));
        }

        var saved = new ManualResetEvent(false);
        string? error = null;
        scene.EventManager.OnOarFileSaved += (guid, message) => { error = message; saved.Set(); };
        string dir = Environment.GetEnvironmentVariable("WARP3D_DUMP")!;
        Directory.CreateDirectory(dir);
        using (FileStream fs = File.Create(Path.Combine(dir, "synthetic.oar")))
        {
            archiver.ArchiveRegion(fs, Guid.NewGuid());
            Assert.True(saved.WaitOne(60000), "the OAR was not saved");
        }
        Assert.True(string.IsNullOrEmpty(error), error);
    }
}
