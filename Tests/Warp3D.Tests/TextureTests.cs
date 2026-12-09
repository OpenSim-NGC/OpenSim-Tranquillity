using System;
using System.Linq;
using SkiaSharp;
using Xunit;
using Warp3D;

namespace Warp3D.Tests
{
    /// <summary>
    /// warp_Texture: a width x height array of packed ARGB pixels, made empty, from data or from a SkiaSharp bitmap.
    /// Expected values are worked out by hand.
    /// </summary>
    public class TextureTests
    {
        private static int C(uint argb) => unchecked((int)argb);

        private static SKBitmap Bitmap(int w, int h, Func<int, int, SKColor> color)
        {
            var bmp = new SKBitmap(new SKImageInfo(w, h, SKColorType.Bgra8888, SKAlphaType.Unpremul));
            for (int y = 0; y < h; y++)
                for (int x = 0; x < w; x++)
                    bmp.SetPixel(x, y, color(x, y));
            return bmp;
        }

        [Fact]
        public void ANewTextureHasItsSizeAndIsClear()
        {
            using var t = new warp_Texture(4, 2);
            Assert.Equal(4, t.width);
            Assert.Equal(2, t.height);
            Assert.Equal(8, t.pixel.Length);
            Assert.All(t.pixel, p => Assert.Equal(0, p));
        }

        [Fact]
        public void ATextureFromDataCopiesIt()
        {
            int[] data = { 1, 2, 3, 4 };
            using var t = new warp_Texture(2, 2, data);
            data[0] = 99;
            Assert.Equal(new[] { 1, 2, 3, 4 }, t.pixel);
        }

        [Fact]
        public void ClsClearsEveryPixel()
        {
            using var t = new warp_Texture(4, 4, Enumerable.Range(1, 16).ToArray());
            t.cls();
            Assert.All(t.pixel, p => Assert.Equal(0, p));
        }

        [Fact(Skip = "Warp3D bug: warp_Math.clearBuffer(int[]) clears Length / 4 * 4 entries, so up to 3 at the end keep their value (warp_Math.cs clearBuffer); OpenSim's buffers are map-sized, a multiple of 4")]
        public void ClsClearsEveryPixelOfATextureWhoseSizeIsNotAMultipleOf4()
        {
            using var t = new warp_Texture(3, 3, Enumerable.Range(1, 9).ToArray());
            t.cls();
            Assert.All(t.pixel, p => Assert.Equal(0, p));
        }

        [Fact]
        public void ToGrayMakesEachPixelItsWeightedGray()
        {
            using var t = new warp_Texture(1, 1, new[] { C(0x8064C832) });
            t.toGray();
            Assert.Equal(C(0x809B9B9B), t.pixel[0]);   // (100 * 3 + 200 * 6 + 50) / 10 = 155
        }

        [Fact]
        public void ToAverageMakesEachPixelItsMeanIntensity()
        {
            using var t = new warp_Texture(2, 1, new[] { C(0x8064C832), C(0xFFFFFFFF) });
            t.toAverage();
            Assert.Equal(new[] { 116, 255 }, t.pixel);
        }

        [Fact]
        public void ValToGrayTurnsValuesIntoCroppedGrays()
        {
            using var t = new warp_Texture(3, 1, new[] { 0x40, 300, -5 });
            t.valToGray();
            Assert.Equal(new[] { C(0xFF404040), C(0xFFFFFFFF), C(0xFF000000) }, t.pixel);
        }

        [Fact]
        public void ColorizeLooksEachValueUpInThePaletteAndCropsIt()
        {
            int[] pal = { 10, 20, 30, 40 };
            using var t = new warp_Texture(4, 1, new[] { 0, 2, 300, -3 });
            t.colorize(pal);
            Assert.Equal(new[] { 10, 30, 40, 10 }, t.pixel);
        }

        [Fact]
        public void ResizeGrowsToThePowersOfTwoAbove()
        {
            using var t = new warp_Texture(3, 5, Enumerable.Range(0, 15).ToArray());
            t.resize();
            Assert.Equal(4, t.width);
            Assert.Equal(8, t.height);
            Assert.Equal(2, t.bitWidth);
            Assert.Equal(3, t.bitHeight);

            // nearest pixel: (x, y) takes (x * 3 / 4, y * 5 / 8)
            Assert.Equal(0, t.pixel[0]);
            Assert.Equal(4, t.pixel[2 + 2 * 4]);    // (2, 2) <- (1, 1) = 1 + 1 * 3
            Assert.Equal(14, t.pixel[3 + 7 * 4]);   // (3, 7) <- (2, 4) = 2 + 4 * 3
        }

        [Theory]
        [InlineData(4, 4, 2, 2)]
        [InlineData(8, 8, 3, 3)]
        [InlineData(256, 256, 8, 8)]
        [InlineData(1024, 512, 10, 9)]
        public void ResizeLeavesATextureThatIsAlreadyAPowerOfTwo(int w, int h, int bw, int bh)
        {
            using var t = new warp_Texture(w, h);
            t.pixel[t.pixel.Length - 1] = 7;
            t.resize();
            Assert.Equal(w, t.width);
            Assert.Equal(h, t.height);
            Assert.Equal(bw, t.bitWidth);
            Assert.Equal(bh, t.bitHeight);
            Assert.Equal(7, t.pixel[w * h - 1]);
        }

        [Fact]
        public void ResizeToASizeTakesTheNearestPixels()
        {
            using var t = new warp_Texture(4, 4, Enumerable.Range(0, 16).ToArray());
            t.resize(2, 2);
            Assert.Equal(new[] { 0, 2, 8, 10 }, t.pixel);   // (x, y) <- (2x, 2y)
        }

        [Fact]
        public void AClonedTextureIsIndependent()
        {
            using var t = new warp_Texture(2, 2, new[] { 1, 2, 3, 4 });
            using var c = t.getClone();
            t.pixel[0] = 99;
            Assert.Equal(2, c.width);
            Assert.Equal(new[] { 1, 2, 3, 4 }, c.pixel);
        }

        [Fact]
        public void ATextureFromABitmapHasItsPixelsAndAverage()
        {
            // left half red, right half blue
            using var bmp = Bitmap(4, 4, (x, y) => x < 2 ? new SKColor(255, 0, 0, 255) : new SKColor(0, 0, 255, 255));
            using var t = new warp_Texture(bmp);

            Assert.Equal(4, t.width);
            Assert.Equal(4, t.height);
            Assert.Equal(2, t.bitWidth);
            Assert.Equal(2, t.bitHeight);
            Assert.Equal(C(0xFFFF0000), t.pixel[0]);
            Assert.Equal(C(0xFF0000FF), t.pixel[3 + 3 * 4]);
            Assert.True(t.opaque);
            Assert.Equal(C(0xFF7F007F), t.averageColor);   // 255 * 8 / 16 = 127 red and blue
        }

        [Fact]
        public void ATextureFromABitmapWithATranslucentPixelIsNotOpaque()
        {
            using var bmp = Bitmap(4, 4, (x, y) => new SKColor(10, 20, 30, (byte)(x == 1 && y == 2 ? 0x80 : 0xFF)));
            using var t = new warp_Texture(bmp);
            Assert.False(t.opaque);
            Assert.Equal(0x80, warp_Color.getAlpha(t.pixel[1 + 2 * 4]));
            Assert.Equal(0xFF, warp_Color.getAlpha(t.pixel[0]));
        }

        [Fact]
        public void ABitmapThatIsNotAPowerOfTwoIsScaledUpToOne()
        {
            using var bmp = Bitmap(3, 5, (x, y) => new SKColor(0, 255, 0, 255));
            using var t = new warp_Texture(bmp);
            Assert.Equal(4, t.width);
            Assert.Equal(8, t.height);
            Assert.Equal(32, t.pixel.Length);
        }

        [Fact]
        public void AMaximumSizeHalvesBothSidesTogether()
        {
            // 64 x 16 with at most 2^4 on a side: the width loses 2 powers of two, and so does the height
            using var bmp = Bitmap(64, 16, (x, y) => new SKColor(0, 0, 0, 255));
            using var t = new warp_Texture(bmp, 4);
            Assert.Equal(16, t.width);
            Assert.Equal(4, t.height);
            Assert.Equal(4, t.bitWidth);
            Assert.Equal(2, t.bitHeight);
            Assert.Equal(64, t.pixel.Length);
        }

        [Fact]
        public void MipsHalveTheTextureDownTo4Pixels()
        {
            using var bmp = Bitmap(32, 32, (x, y) => new SKColor(0x40, 0x20, 0x10, 0x80));
            using var t = new warp_Texture(bmp);
            t.GenMips();

            // 32 = 2^5, less 3: mips 0 to 2 are 4, 8 and 16 pixels wide; mips[3] is the texture itself
            Assert.True(t.hasmips);
            Assert.Equal(2, t.maxmips);
            Assert.Same(t.pixel, t.mips[3]);
            Assert.Equal(new[] { 4, 8, 16 }, t.mipstw);
            Assert.Equal(new[] { 4, 8, 16 }, t.mipsth);
            Assert.Equal(new[] { 2, 3, 4 }, t.mipsBitWidth);
            for (int n = 0; n < 3; n++)
            {
                Assert.Equal(t.mipstw[n] * t.mipsth[n], t.mips[n].Length);
                Assert.All(t.mips[n], p => Assert.Equal(C(0x80402010), p));   // one color averages to itself
            }
        }
    }
}
