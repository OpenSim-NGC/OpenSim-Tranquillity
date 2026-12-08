/*
 * Copyright (c) 2026, Tranquillity - OpenSimulator NGC
 * Utopia Skye LLC
 *
 * This Source Code Form is subject to the terms of the
 * Mozilla Public License, v. 2.0. If a copy of the MPL was not distributed
 * with this file, You can obtain one at http://mozilla.org/MPL/2.0/.
 */

using Xunit;

namespace OpenSimNGC.J2k.Tests;

public class J2kHeaderTests
{
    [Fact]
    public void TryReadInfo_ReadsARealTexture()
    {
        Assert.True(Jpeg2000.TryReadInfo(J2kTestImages.Texture("0187babf-6c0d-5891-ebed-4ecab1426683"), out J2kInfo info));
        Assert.Equal(new J2kInfo(512, 512, 4, 5), info);
    }

    [Fact]
    public void TryReadInfo_ReadsAJp2FileAndABareCodestream()
    {
        J2kPlanes image = J2kTestImages.Synthetic(96, 64, 3);
        byte[] jp2 = CoreJ2KCodec.Encode(image, J2kEncodeOptions.Texture with { Jp2File = true });
        byte[] bare = CoreJ2KCodec.Encode(image, J2kEncodeOptions.Texture);

        Assert.NotEqual(0, J2kHeader.CodestreamStart(jp2));
        Assert.Equal(0, J2kHeader.CodestreamStart(bare));
        foreach (byte[] data in new[] { jp2, bare })
        {
            Assert.True(Jpeg2000.TryReadInfo(data, out J2kInfo info));
            Assert.Equal((96, 64, 3), (info.Width, info.Height, info.Components));
        }
    }

    [Theory]
    [InlineData(new byte[] { })]
    [InlineData(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0 })]
    [InlineData(new byte[] { 0xFF, 0x4F, 0xFF, 0x51, 0x00, 0x29, 0, 0, 0, 0 })]
    public void TryReadInfo_RefusesWhatIsNotACompleteHeader(byte[] data)
    {
        Assert.False(Jpeg2000.TryReadInfo(data, out _));
    }

    [Theory]
    [InlineData(1024, 5, 256, 2)]
    [InlineData(512, 5, 256, 1)]
    [InlineData(256, 5, 256, 0)]
    [InlineData(100, 5, 256, 0)]
    [InlineData(1024, 5, 16, 5)]   // all five levels discarded still leave 32
    [InlineData(1024, 2, 16, 2)]
    [InlineData(300, 5, 75, 2)]    // 150, then 75 (rounding up)
    public void ReduceFor_DiscardsLevelsWhileTheImageStaysLargeEnough(int size, int levels, int minSize, int expected)
    {
        Assert.Equal(expected, new J2kInfo(size, size / 2, 3, levels).ReduceFor(minSize));
    }
}
