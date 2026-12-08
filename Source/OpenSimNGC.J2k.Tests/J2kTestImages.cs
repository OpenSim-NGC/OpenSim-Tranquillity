/*
 * Copyright (c) 2026, Tranquillity - OpenSimulator NGC
 * Utopia Skye LLC
 *
 * This Source Code Form is subject to the terms of the
 * Mozilla Public License, v. 2.0. If a copy of the MPL was not distributed
 * with this file, You can obtain one at http://mozilla.org/MPL/2.0/.
 */

using SkiaSharp;
using Xunit;

namespace OpenSimNGC.J2k.Tests;

/// <summary>Test images, and the pnj2k library when there is one to test.</summary>
internal static class J2kTestImages
{
    public static readonly string[] TextureNames =
    {
        "822ded49-9a6c-f61c-cb89-6df54f42cdf4", "DefaultClouds", "rainbow", "blank",
        "a85ac674-cb75-4af6-9499-df7c5aaf7a28", "0187babf-6c0d-5891-ebed-4ecab1426683", "rainbow2",
    };

    public static byte[] Texture(string name) =>
        File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Textures", name + ".j2c"));

    public static TheoryData<string> Textures()
    {
        var data = new TheoryData<string>();
        foreach (string name in TextureNames)
            data.Add(name);
        return data;
    }

    private static readonly Lazy<string?> s_pnj2k = new(() =>
        Pnj2kNative.TryLoad(Environment.GetEnvironmentVariable("OPENSIM_PNJ2K_LIBRARY"), out string d) ? null : d);

    /// <summary>
    /// Skips the test unless the pnj2k library loads: beside the tests, on the library path, or at
    /// OPENSIM_PNJ2K_LIBRARY.
    /// </summary>
    public static void RequirePnj2k()
    {
        string? why = s_pnj2k.Value;
        Assert.SkipWhen(why is not null, "pnj2k is not available: " + why);
    }

    /// <summary>A smooth, textured image with alpha and a mask: something a lossy codec has work to do on.</summary>
    public static J2kPlanes Synthetic(int width, int height, int components)
    {
        var planes = new byte[components][];
        for (int c = 0; c < components; c++)
        {
            planes[c] = new byte[width * height];
            for (int y = 0; y < height; y++)
                for (int x = 0; x < width; x++)
                {
                    double v = 128 + 90 * Math.Sin((x + 7 * c) * 0.07) * Math.Cos((y - 3 * c) * 0.05) + ((x * 31 + y * 17 + c) % 23) - 11;
                    planes[c][y * width + x] = (byte)Math.Clamp(v, 0, 255);
                }
        }
        return new J2kPlanes(width, height, planes);
    }

    public static double Psnr(byte[] a, byte[] b)
    {
        double se = 0;
        for (int i = 0; i < a.Length; i++)
        {
            double d = a[i] - b[i];
            se += d * d;
        }
        double mse = se / a.Length;
        return mse == 0 ? double.PositiveInfinity : 10 * Math.Log10(255.0 * 255.0 / mse);
    }

    public static int MaxDifference(SKBitmap a, SKBitmap b)
    {
        int worst = 0;
        for (int y = 0; y < a.Height; y++)
            for (int x = 0; x < a.Width; x++)
            {
                SKColor p = a.GetPixel(x, y), q = b.GetPixel(x, y);
                worst = Math.Max(worst, Math.Max(Math.Max(Math.Abs(p.Red - q.Red), Math.Abs(p.Green - q.Green)),
                    Math.Max(Math.Abs(p.Blue - q.Blue), Math.Abs(p.Alpha - q.Alpha))));
            }
        return worst;
    }
}
