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

/// <summary>
/// Both codecs, side by side. The pnj2k tests run where its library loads (set OPENSIM_PNJ2K_LIBRARY) and are skipped
/// elsewhere; the CoreJ2K ones always run.
/// </summary>
[Collection("J2k backend")]
public class J2kCodecTests
{
    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    public void CoreJ2K_LosslessRoundTripKeepsEverySample(int components)
    {
        J2kPlanes image = J2kTestImages.Synthetic(80, 72, components);
        J2kPlanes back = CoreJ2KCodec.DecodePlanes(CoreJ2KCodec.Encode(image, J2kEncodeOptions.LosslessTexture), 0);

        Assert.Equal(components, back.Components.Length);
        for (int c = 0; c < components; c++)
            Assert.Equal(image.Components[c], back.Components[c]);
    }

    [Fact]
    public void CoreJ2K_DecodeBitmapReducesTheResolution()
    {
        using SKBitmap? full = CoreJ2KCodec.DecodeBitmap(J2kTestImages.Texture("DefaultClouds"), 0);
        using SKBitmap? quarter = CoreJ2KCodec.DecodeBitmap(J2kTestImages.Texture("DefaultClouds"), 2);

        Assert.Equal(512, full!.Width);
        Assert.Equal(128, quarter!.Width);
        Assert.Equal(128, quarter.Height);
    }

    [Fact]
    public void DecodeBitmap_ReturnsNullForWhatIsNotJpeg2000()
    {
        Assert.Null(Jpeg2000.DecodeBitmap(new byte[] { 1, 2, 3, 4, 5, 6, 7, 8 }));
        Assert.Null(Jpeg2000.DecodeBitmap(Array.Empty<byte>()));
        Assert.Throws<J2kException>(() => Jpeg2000.DecodePlanes(new byte[] { 1, 2, 3, 4, 5, 6, 7, 8 }));
    }

    [Fact]
    public void FromBitmap_DropsAnOpaqueAlphaAndKeepsATranslucentOne()
    {
        using var bmp = new SKBitmap(new SKImageInfo(8, 4, SKColorType.Rgba8888, SKAlphaType.Unpremul));
        bmp.Erase(new SKColor(10, 20, 30, 255));
        Assert.Equal(3, J2kPlanes.FromBitmap(bmp).Components.Length);
        bmp.SetPixel(3, 2, new SKColor(40, 50, 60, 70));
        J2kPlanes planes = J2kPlanes.FromBitmap(bmp);
        Assert.Equal(4, planes.Components.Length);
        Assert.Equal((byte)40, planes.Components[0][2 * 8 + 3]);
        Assert.Equal((byte)70, planes.Components[3][2 * 8 + 3]);
        Assert.Equal((byte)30, planes.Components[2][0]);
    }

    [Fact]
    public void CoreJ2K_EncodesTheLevelsAskedFor()
    {
        J2kPlanes image = J2kTestImages.Synthetic(256, 256, 3);
        Assert.True(Jpeg2000.TryReadInfo(CoreJ2KCodec.Encode(image, J2kEncodeOptions.Texture with { Levels = 7 }), out J2kInfo seven));
        Assert.True(Jpeg2000.TryReadInfo(CoreJ2KCodec.Encode(image, J2kEncodeOptions.Texture), out J2kInfo usual));
        Assert.Equal(7, seven.Levels);
        Assert.Equal(6, usual.Levels);
    }

    // --- pnj2k against CoreJ2K

    [Theory]
    [MemberData(nameof(J2kTestImages.Textures), MemberType = typeof(J2kTestImages))]
    public void Pnj2k_DecodesRealTexturesToCoreJ2KsPixels(string name)
    {
        J2kTestImages.RequirePnj2k();
        byte[] data = J2kTestImages.Texture(name);
        foreach (int reduce in new[] { 0, 1, 3 })
        {
            using SKBitmap expected = CoreJ2KCodec.DecodeBitmap(data, reduce);
            using SKBitmap actual = Pnj2kCodec.DecodeBitmap(data, reduce);

            Assert.Equal((expected.Width, expected.Height), (actual.Width, actual.Height));
            Assert.Equal(expected.ColorType, actual.ColorType);
            Assert.Equal(expected.AlphaType, actual.AlphaType);
            Assert.True(J2kTestImages.MaxDifference(expected, actual) <= 1, $"{name} reduce {reduce}: pixels differ");
        }
    }

    [Theory]
    [MemberData(nameof(J2kTestImages.Textures), MemberType = typeof(J2kTestImages))]
    public void Pnj2k_DecodesRealTexturesToCoreJ2KsPlanes(string name)
    {
        J2kTestImages.RequirePnj2k();
        byte[] data = J2kTestImages.Texture(name);
        J2kPlanes expected = CoreJ2KCodec.DecodePlanes(data, 0);
        J2kPlanes actual = Pnj2kCodec.DecodePlanes(data, 0);

        Assert.Equal((expected.Width, expected.Height, expected.Components.Length),
            (actual.Width, actual.Height, actual.Components.Length));
        for (int c = 0; c < expected.Components.Length; c++)
        {
            int worst = 0;
            for (int i = 0; i < expected.Components[c].Length; i++)
                worst = Math.Max(worst, Math.Abs(expected.Components[c][i] - actual.Components[c][i]));
            Assert.True(worst <= 1, $"{name} component {c}: samples differ by up to {worst}");
        }
    }

    [Fact]
    public void Pnj2k_GreyAndAlphaKeepTheirAlpha()
    {
        J2kTestImages.RequirePnj2k();
        J2kPlanes image = J2kTestImages.Synthetic(64, 64, 2);
        using SKBitmap bmp = Pnj2kCodec.DecodeBitmap(CoreJ2KCodec.Encode(image, J2kEncodeOptions.LosslessTexture), 0);

        Assert.Equal(SKColorType.Rgba8888, bmp.ColorType);
        SKColor p = bmp.GetPixel(10, 20);
        Assert.Equal(image.Components[0][20 * 64 + 10], p.Red);
        Assert.Equal(p.Red, p.Green);
        Assert.Equal(image.Components[1][20 * 64 + 10], p.Alpha);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    public void Pnj2k_LosslessEncodeIsExactAndCoreJ2KReadsIt(int components)
    {
        J2kTestImages.RequirePnj2k();
        J2kPlanes image = J2kTestImages.Synthetic(128, 96, components);
        byte[] encoded = Pnj2kCodec.Encode(image, J2kEncodeOptions.LosslessTexture);

        foreach (J2kPlanes back in new[] { Pnj2kCodec.DecodePlanes(encoded, 0), CoreJ2KCodec.DecodePlanes(encoded, 0) })
        {
            Assert.Equal(components, back.Components.Length);
            for (int c = 0; c < components; c++)
                Assert.Equal(image.Components[c], back.Components[c]);
        }
    }

    /// <summary>
    /// A bake has five components (RGBA and the morph mask) and is often opaque: the upload profile drops an opaque
    /// alpha from a four-channel image, so check a five-channel one keeps all five, and that CoreJ2K reads it.
    /// </summary>
    [Fact]
    public void Pnj2k_LossyBakeKeepsFiveComponentsAndItsQuality()
    {
        J2kTestImages.RequirePnj2k();
        J2kPlanes image = J2kTestImages.Synthetic(512, 512, 5);
        Array.Fill(image.Components[3], (byte)255);
        byte[] encoded = Pnj2kCodec.Encode(image, J2kEncodeOptions.Texture);

        Assert.True(Jpeg2000.TryReadInfo(encoded, out J2kInfo info));
        Assert.Equal(5, info.Components);
        Assert.True(encoded.Length < 512 * 512 * 5 / 4, $"{encoded.Length} bytes is not lossy");
        J2kPlanes back = CoreJ2KCodec.DecodePlanes(encoded, 0);
        for (int c = 0; c < 5; c++)
            Assert.True(J2kTestImages.Psnr(image.Components[c], back.Components[c]) > 30, $"component {c} lost too much");
    }

    [Fact]
    public void J2k_LeavesJp2FilesToCoreJ2K()
    {
        // a JP2 file may carry a colour specification only CoreJ2K applies: pnj2k refuses it, and the facade
        // gives it straight to CoreJ2K without counting a fallback
        J2kTestImages.RequirePnj2k();
        byte[] jp2 = CoreJ2KCodec.Encode(J2kTestImages.Synthetic(64, 64, 3), J2kEncodeOptions.Texture with { Jp2File = true });
        Assert.Throws<J2kException>(() => Pnj2kCodec.DecodeBitmap(jp2, 0));
        Assert.Throws<J2kException>(() => Pnj2kCodec.DecodePlanes(jp2, 0));

        Jpeg2000.Configure("pnj2k", Environment.GetEnvironmentVariable("OPENSIM_PNJ2K_LIBRARY"));
        try
        {
            long before = Jpeg2000.Fallbacks;
            using SKBitmap? bmp = Jpeg2000.DecodeBitmap(jp2);
            Assert.NotNull(bmp);
            Assert.Equal(64, Jpeg2000.DecodePlanes(jp2).Width);
            Assert.Equal(before, Jpeg2000.Fallbacks);
        }
        finally
        {
            Jpeg2000.Configure(null);
        }
    }

    [Fact]
    public void J2k_KeepsTheFirstLibraryItBoundAndSaysAnotherNeedsARestart()
    {
        J2kTestImages.RequirePnj2k();
        string libc = OperatingSystem.IsWindows() ? "kernel32.dll" : OperatingSystem.IsMacOS() ? "libSystem.dylib" : "libc.so.6";
        try
        {
            Jpeg2000.Configure("pnj2k", Environment.GetEnvironmentVariable("OPENSIM_PNJ2K_LIBRARY"));
            Assert.Equal(J2kBackend.Pnj2k, Jpeg2000.Backend);
            Jpeg2000.Configure("pnj2k", libc);
            Assert.Equal(J2kBackend.Pnj2k, Jpeg2000.Backend);
            Assert.Contains("needs a restart", Jpeg2000.Status);
        }
        finally
        {
            Jpeg2000.Configure(null);
        }
    }

    [Fact]
    public void J2k_UsesPnj2kWhenItLoadsAndCoreJ2KWhenAskedTo()
    {
        J2kTestImages.RequirePnj2k();
        try
        {
            Jpeg2000.Configure("corej2k");
            Assert.Equal(J2kBackend.CoreJ2K, Jpeg2000.Backend);
            Jpeg2000.Configure("auto", Environment.GetEnvironmentVariable("OPENSIM_PNJ2K_LIBRARY"));
            Assert.Equal(J2kBackend.Pnj2k, Jpeg2000.Backend);
            Assert.StartsWith("pnj2k", Jpeg2000.Status);
        }
        finally
        {
            Jpeg2000.Configure(null);
        }
    }

    [Fact]
    public void J2k_FallsBackToCoreJ2KAndCountsIt()
    {
        J2kTestImages.RequirePnj2k();
        Jpeg2000.Configure("pnj2k", Environment.GetEnvironmentVariable("OPENSIM_PNJ2K_LIBRARY"));
        try
        {
            // a real texture's main header, then no tile but junk: pnj2k refuses it, then so does CoreJ2K
            byte[] texture = J2kTestImages.Texture("DefaultClouds");
            int sot = 2;
            while (texture[sot] != 0xFF || texture[sot + 1] != 0x90)
                sot += 2 + ((texture[sot + 2] << 8) | texture[sot + 3]);
            byte[] broken = texture[..sot].Concat(Enumerable.Repeat((byte)0x5A, 64)).ToArray();
            Assert.True(Jpeg2000.TryReadInfo(broken, out _));

            long before = Jpeg2000.Fallbacks;
            Assert.Null(Jpeg2000.DecodeBitmap(broken));
            Assert.Equal(before + 1, Jpeg2000.Fallbacks);

            // what has no JPEG 2000 header (a JPEG map tile, say) is not pnj2k's to refuse
            Assert.Null(Jpeg2000.DecodeBitmap(new byte[] { 0xFF, 0xD8, 0xFF, 0xE0, 0, 16, 0x4A, 0x46, 0x49, 0x46 }));
            Assert.Equal(before + 1, Jpeg2000.Fallbacks);
        }
        finally
        {
            Jpeg2000.Configure(null);
        }
    }
}
