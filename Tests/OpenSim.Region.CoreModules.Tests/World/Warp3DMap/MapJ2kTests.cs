/*
 * Copyright (c) 2026, Tranquillity - OpenSimulator NGC
 * Utopia Skye LLC
 *
 * This Source Code Form is subject to the terms of the
 * Mozilla Public License, v. 2.0. If a copy of the MPL was not distributed
 * with this file, You can obtain one at http://mozilla.org/MPL/2.0/.
 */

using OpenSim.Framework;
using OpenSim.Region.CoreModules.World.Warp3DMap;
using SkiaSharp;
using Xunit;

namespace OpenSim.Region.CoreModules.Tests.World.Warp3DMap;

public class MapJ2kTests
{
    private static byte[] Encode(int width, int height)
    {
        using SKBitmap bmp = new(width, height, SKColorType.Bgra8888, SKAlphaType.Opaque);
        for (int y = 0; y < height; y++)
            for (int x = 0; x < width; x++)
                bmp.SetPixel(x, y, new SKColor((byte)x, (byte)y, (byte)(x ^ y)));
        Assert.True(SkiaImageUtils.TryEncodeToJ2KLossless(bmp, out byte[] j2k), "encode");
        return j2k;
    }

    // OpenSim's encoder writes a JP2 file (boxes around the codestream); viewers upload the bare codestream.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TryReadHeader_ReadsTheSizeAndTheDecompositionLevels(bool bare)
    {
        byte[] j2k = Encode(512, 256);
        if (bare)
            j2k = j2k[IndexOfCodestream(j2k)..];

        Assert.True(MapJ2k.TryReadHeader(j2k, out int width, out int height, out int levels));
        Assert.Equal(512, width);
        Assert.Equal(256, height);
        Assert.InRange(levels, 1, 10);
    }

    private static int IndexOfCodestream(byte[] jp2)
    {
        for (int i = 0; i + 3 < jp2.Length; i++)
            if (jp2[i] == 0xFF && jp2[i + 1] == 0x4F && jp2[i + 2] == 0xFF && jp2[i + 3] == 0x51)
                return i;
        throw new InvalidOperationException("no codestream");
    }

    [Theory]
    [InlineData(new byte[] { })]
    [InlineData(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0 })]
    [InlineData(new byte[] { 0xFF, 0x4F, 0xFF, 0x51, 0x00, 0x29, 0, 0, 0, 0 })]
    public void TryReadHeader_RefusesWhatIsNotACompleteCodestreamHeader(byte[] data)
    {
        Assert.False(MapJ2k.TryReadHeader(data, out _, out _, out _));
    }

    [Theory]
    [InlineData(1024, 5, 256, 3)]   // two levels dropped: 256
    [InlineData(512, 5, 256, 4)]
    [InlineData(256, 5, 256, 5)]    // already small enough: full resolution
    [InlineData(128, 5, 256, 5)]
    [InlineData(1024, 5, 32, 0)]    // 32 would need five drops: all there are
    [InlineData(1024, 2, 16, 0)]
    public void ResolutionLevel_DropsLevelsWhileTheImageStaysLargeEnough(int size, int levels, int minSize, int expected)
    {
        Assert.Equal(expected, MapJ2k.ResolutionLevel(size, levels, minSize));
    }

    [Fact]
    public void Decode_GivesTheSmallestResolutionAtLeastTheSizeAsked()
    {
        byte[] j2k = Encode(512, 512);

        using SKBitmap full = MapJ2k.Decode(j2k, 1024);
        using SKBitmap quarter = MapJ2k.Decode(j2k, 128);

        Assert.Equal(512, full.Width);
        Assert.Equal(128, quarter.Width);
        Assert.Equal(128, quarter.Height);
    }

    [Fact]
    public void Decode_ReturnsNullForWhatItCannotDecode()
    {
        Assert.Null(MapJ2k.Decode(new byte[] { 1, 2, 3, 4 }, 64));
        Assert.Null(MapJ2k.Decode(null!, 64));
    }
}
