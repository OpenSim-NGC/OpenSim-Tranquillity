/*
 * Copyright (c) 2026, Tranquillity - OpenSimulator NGC
 * Utopia Skye LLC
 *
 * This Source Code Form is subject to the terms of the
 * Mozilla Public License, v. 2.0. If a copy of the MPL was not distributed
 * with this file, You can obtain one at http://mozilla.org/MPL/2.0/.
 */

using System.Diagnostics;
using OpenMetaverse;
using OpenSim.Framework;
using OpenSim.Region.Framework.Scenes;
using OpenSim.Services.Interfaces;
using SkiaSharp;
using Xunit;

namespace OpenSim.Region.CoreModules.Tests.World.Warp3DMap;

/// <summary>
/// Measures map tile renders: set WARP3D_BENCH to a directory of .j2c textures named by their asset id (a
/// TexturesAssetSet, say) and the test renders a furnished region twice with them, printing time, managed allocation,
/// asset fetches and peak memory. Settings come from WARP3D_BENCH_SETTINGS ("Key=Value;Key=Value"). Skipped otherwise.
/// Run one configuration per process (peak memory is the process's).
/// </summary>
[Collection("Warp3D map tiles")]
public class Warp3DTileBenchTests
{
    private readonly ITestOutputHelper m_output;

    public Warp3DTileBenchTests(ITestOutputHelper output) => m_output = output;

    [Fact]
    public void BenchFurnishedRegion()
    {
        string? dir = Environment.GetEnvironmentVariable("WARP3D_BENCH");
        Assert.SkipUnless(!string.IsNullOrEmpty(dir) && Directory.Exists(dir), "WARP3D_BENCH is not set");

        Scene scene = Warp3DTileScene.NewScene(Warp3DTileScene.Terrain, withAssetCache: true);
        var ids = new List<UUID>();
        foreach (string file in Directory.GetFiles(dir!, "*.j2c").OrderBy(f => f, StringComparer.Ordinal))
        {
            if (!UUID.TryParse(Path.GetFileNameWithoutExtension(file), out UUID id))
                continue;
            Warp3DTileScene.Store(scene, id, (sbyte)AssetType.Texture, File.ReadAllBytes(file));
            ids.Add(id);
        }
        Assert.True(ids.Count >= 8, "fewer than 8 textures in " + dir);

        RegionSettings rs = scene.RegionInfo.RegionSettings;
        rs.TerrainTexture1 = rs.TerrainPBR1 = ids[0];
        rs.TerrainTexture2 = rs.TerrainPBR2 = ids[1];
        rs.TerrainTexture3 = rs.TerrainPBR3 = ids[2];
        rs.TerrainTexture4 = rs.TerrainPBR4 = ids[3];

        // A furnished region: 60 large textured prims, 400 small ones, 100 Linden trees.
        var rnd = new Random(11);
        float Rnd(float a, float b) => a + (float)rnd.NextDouble() * (b - a);
        UUID Tex() => ids[4 + rnd.Next(ids.Count - 4)];
        for (int i = 0; i < 60; i++)
        {
            float x = Rnd(20, 236), y = Rnd(20, 236);
            Warp3DTileScene.AddBox(scene, new Vector3(x, y, Warp3DTileScene.Terrain((int)x, (int)y) + 3),
                new Vector3(Rnd(30, 45), Rnd(25, 40), Rnd(3, 10)), Tex(), Color4.White);
        }
        for (int i = 0; i < 400; i++)
        {
            float x = Rnd(5, 251), y = Rnd(5, 251);
            Warp3DTileScene.AddBox(scene, new Vector3(x, y, Warp3DTileScene.Terrain((int)x, (int)y) + 1),
                new Vector3(Rnd(1, 8), Rnd(1, 8), Rnd(1, 6)), Tex(), Color4.White);
        }
        for (int i = 0; i < 100; i++)
        {
            float x = Rnd(5, 251), y = Rnd(5, 251), s = Rnd(4, 9);
            Warp3DTileScene.AddPlant(scene, PCode.Tree, (byte)rnd.Next(15),
                new Vector3(x, y, Warp3DTileScene.Terrain((int)x, (int)y)), new Vector3(s, s, s * 1.6f));
        }

        // Count what the renderer fetches: swap the scene's asset service for a counting wrapper.
        IAssetService counting = Warp3DTileScene.CountFetches(scene);

        var settings = new List<(string, string)> { ("RenderMeshes", "true") };
        foreach (string kv in (Environment.GetEnvironmentVariable("WARP3D_BENCH_SETTINGS") ?? "")
                     .Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            string[] p = kv.Split('=', 2);
            settings.Add((p[0].Trim(), p[1].Trim()));
        }
        var module = Warp3DTileScene.AddModule(scene, settings.ToArray());

        string label = Environment.GetEnvironmentVariable("WARP3D_BENCH_LABEL") ?? "bench";
        for (int run = 1; run <= 3; run++)
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
            long alloc0 = GC.GetTotalAllocatedBytes(true);
            int gets0 = Warp3DMapTileTests.CountingAssets.Gets(counting);
            var sw = Stopwatch.StartNew();
            using SKBitmap tile = module.CreateMapTile();
            sw.Stop();
            long alloc = GC.GetTotalAllocatedBytes(true) - alloc0;
            int gets = Warp3DMapTileTests.CountingAssets.Gets(counting) - gets0;
            string line = $"BENCH {label} run{run}: {sw.ElapsedMilliseconds} ms, {alloc / (1024 * 1024)} MiB allocated, " +
                $"{gets} asset gets, peak RSS {PeakRssMiB()} MiB";
            m_output.WriteLine(line);
            Console.WriteLine(line);
            if (run == 1)
                Warp3DTileScene.Dump(tile, "bench-" + label);
        }
        File.Delete("MAP-" + scene.RegionInfo.RegionID + ".png");
    }

    private static long PeakRssMiB()
    {
        try
        {
            foreach (string line in File.ReadLines("/proc/self/status"))
                if (line.StartsWith("VmHWM:"))
                    return long.Parse(line.Split(' ', StringSplitOptions.RemoveEmptyEntries)[1]) / 1024;
        }
        catch (IOException) { }
        return Process.GetCurrentProcess().PeakWorkingSet64 / (1024 * 1024);
    }
}
