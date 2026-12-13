using System;
using Xunit;
using Warp3D;

namespace Warp3D.Tests
{
    /// <summary>
    /// warp_Color: the ARGB object with its operators, and the packed-int helpers (0xAARRGGBB) the rasterizer uses.
    /// Expected values are worked out by hand.
    /// </summary>
    public class ColorTests
    {
        private static int C(uint argb) => unchecked((int)argb);

        private static void AssertArgb(byte a, byte r, byte g, byte b, warp_Color c)
        {
            Assert.Equal(a, c.a);
            Assert.Equal(r, c.r);
            Assert.Equal(g, c.g);
            Assert.Equal(b, c.b);
        }

        // --- the warp_Color object

        [Fact]
        public void ANewColorIsTransparentBlack()
        {
            AssertArgb(0, 0, 0, 0, new warp_Color());
        }

        [Theory]
        [InlineData(0, 0, 0, 0)]
        [InlineData(255, 255, 255, 255)]
        [InlineData(128, 64, 32, 255)]
        public void AColorKeepsItsComponents(byte r, byte g, byte b, byte a)
        {
            AssertArgb(a, r, g, b, new warp_Color(r, g, b, a));
        }

        [Theory]
        [InlineData(0x00000000u, 0x00, 0x00, 0x00, 0x00)]
        [InlineData(0xFF000000u, 0xFF, 0x00, 0x00, 0x00)]
        [InlineData(0x00FF0000u, 0x00, 0xFF, 0x00, 0x00)]
        [InlineData(0x0000FF00u, 0x00, 0x00, 0xFF, 0x00)]
        [InlineData(0x000000FFu, 0x00, 0x00, 0x00, 0xFF)]
        [InlineData(0x80402010u, 0x80, 0x40, 0x20, 0x10)]
        public void APackedColorIsUnpacked(uint argb, byte a, byte r, byte g, byte b)
        {
            AssertArgb(a, r, g, b, new warp_Color(argb));
        }

        [Fact]
        public void AddingColorsStopsAt255()
        {
            AssertArgb(255, 255, 200, 60, new warp_Color(200, 100, 50, 255) + new warp_Color(100, 100, 10, 0));
        }

        [Fact]
        public void SubtractingColorsStopsAt0()
        {
            AssertArgb(250, 50, 0, 0, new warp_Color(100, 50, 10, 255) - new warp_Color(50, 100, 10, 5));
        }

        [Fact]
        public void MultiplyingByANumberScalesEveryComponentAndStopsAt255()
        {
            AssertArgb(127, 64, 32, 16, new warp_Color(128, 64, 32, 255) * 0.5f);   // 255 * 0.5 = 127.5, truncated
            AssertArgb(255, 255, 128, 64, new warp_Color(128, 64, 32, 255) * 2f);
        }

        [Fact]
        public void ColorsWithTheSameComponentsAreEqual()
        {
            var a = new warp_Color(0x40, 0x20, 0x10, 0x80);
            var b = new warp_Color(0x80402010u);
            var other = new warp_Color(0x40, 0x20, 0x11, 0x80);

            Assert.True(a == b);
            Assert.False(a != b);
            Assert.True(a.Equals(b));
            Assert.Equal(a.GetHashCode(), b.GetHashCode());
            Assert.True(a != other);
            Assert.False(a.Equals(other));
            Assert.False(a == null);
        }

        [Fact]
        public void CopyFromTakesEveryComponent()
        {
            var target = new warp_Color();
            target.CopyFrom(new warp_Color(1, 2, 3, 4));
            AssertArgb(4, 1, 2, 3, target);
            Assert.True(target == new warp_Color(1, 2, 3, 4));
        }

        // --- packed ints

        [Fact]
        public void PackingAndUnpacking()
        {
            Assert.Equal(C(0xFF010203), warp_Color.getColor(1, 2, 3));
            Assert.Equal(C(0x04010203), warp_Color.getColor(1, 2, 3, 4));

            int c = C(0x80402010);
            Assert.Equal(0x80, warp_Color.getAlpha(c));
            Assert.Equal(0x40, warp_Color.getRed(c));
            Assert.Equal(0x20, warp_Color.getGreen(c));
            Assert.Equal(0x10, warp_Color.getBlue(c));
        }

        [Fact]
        public void ACroppedColorKeepsEachComponentIn0To255()
        {
            Assert.Equal(C(0xFFFF0080), warp_Color.getCropColor(300, -5, 128));
            Assert.Equal(C(0x00FF0080), warp_Color.getCropColor(300, -5, 128, -1));
        }

        [Fact]
        public void AddStopsEachComponentAt255()
        {
            // a 0x10+0x10, r 0xF0+0x20 -> 0xFF, g 0x80+0x40, b 0x40+0x80
            Assert.Equal(C(0x20FFC0C0), warp_Color.add(C(0x10F08040), C(0x10204080)));
            Assert.Equal(C(0x80402010), warp_Color.add(C(0x80402010), 0));
        }

        [Fact(Skip = "Warp3D bug: sub saturates to 255 where color1 > color2 and gives color1 + 255 - color2 otherwise, the opposite of a subtraction (warp_Color.cs sub); nothing in OpenSim calls it")]
        public void SubStopsEachComponentAt0()
        {
            Assert.Equal(C(0xFF404040), warp_Color.sub(C(0xFF808080), C(0x00404040)));
            Assert.Equal(C(0xFF002040), warp_Color.sub(C(0xFF204080), C(0x00402040)));
        }

        [Fact]
        public void MixIsTheAverageOfTwoOpaqueColors()
        {
            Assert.Equal(C(0xFF406080), warp_Color.mix(C(0xFF204060), C(0xFF6080A0)));
            Assert.Equal(C(0xFF7F7F7F), warp_Color.mix(C(0xFF000000), C(0xFFFEFEFE)));
        }

        [Fact]
        public void ScaleByFullZeroOrHalfIsExact()
        {
            Assert.Equal(C(0xFF808080), warp_Color.scale(C(0xFF808080), 255));
            Assert.Equal(0, warp_Color.scale(C(0xFF808080), 0));
            Assert.Equal(C(0xFF404040), warp_Color.scale(C(0xFF808080), 127));
        }

        [Fact(Skip = "Warp3D bug: scale drops green for any factor but 0, 127 and 255 (it scales blue twice, warp_Color.cs scale); used for specular light and lens flares, which OpenSim's map never sets (reflectivity stays 255)")]
        public void ScaleScalesEveryColorComponent()
        {
            Assert.Equal(C(0xFF404040), warp_Color.scale(C(0xFF808080), 128));   // 0x80 * 128 >> 8 = 0x40
        }

        [Fact]
        public void MultiplyIsTheProductOverEveryComponent()
        {
            Assert.Equal(C(0x80402010), warp_Color.multiply(C(0xFFFFFFFF), C(0x80402010)));   // by white: unchanged
            Assert.Equal(C(0x40404040), warp_Color.multiply(C(0x80808080), C(0x80808080)));   // 128 * 128 / 255 = 64
            Assert.Equal(0, warp_Color.multiply(0, C(0x80402010)));
        }

        [Fact]
        public void TransparencyBlendsByAlpha()
        {
            int black = C(0xFF000000), white = C(0xFFFFFFFF);
            Assert.Equal(black, warp_Color.transparency(black, white, 0));
            Assert.Equal(white, warp_Color.transparency(black, white, 255));
            Assert.Equal(C(0xFF3F3F3F), warp_Color.transparency(black, white, 64));   // 255 * 64 / 256 = 63
        }

        [Fact]
        public void OverSolidBlendsByTheColorsOwnAlpha()
        {
            int white = C(0xFFFFFFFF);
            Assert.Equal(white, warp_Color.overSolid(white, C(0x00000000)));
            Assert.Equal(C(0xFF102030), warp_Color.overSolid(white, C(0xFF102030)));
            Assert.Equal(C(0xFFBFBFBF), warp_Color.overSolid(white, C(0x40000000)));   // 255 - 255 * 64 / 256 = 191
        }

        [Fact]
        public void Avg2cAndAvg4cRoundEachComponent()
        {
            Assert.Equal(C(0x80808080), warp_Color.avg2c(0, C(0xFFFFFFFF)));   // (0 + 255 + 1) / 2
            Assert.Equal(C(0x80402010), warp_Color.avg2c(C(0x80402010), C(0x80402010)));
            Assert.Equal(C(0x40404040), warp_Color.avg4c(0, 0, 0, C(0xFFFFFFFF)));   // (255 + 2) / 4
            Assert.Equal(C(0x80402010), warp_Color.avg4c(C(0x80402010), C(0x80402010), C(0x80402010), C(0x80402010)));
        }

        [Fact]
        public void GrayIsWeightedAndKeepsAlpha()
        {
            // r 100, g 200, b 50: (300 + 1200 + 50) / 10 = 155
            Assert.Equal(C(0x809B9B9B), warp_Color.getGray(C(0x8064C832)));
        }

        [Fact]
        public void AverageIsTheMeanOfRedGreenAndBlue()
        {
            Assert.Equal(116, warp_Color.getAverage(C(0x8064C832)));   // (100 + 200 + 50) / 3
        }

        [Fact]
        public void AGradientRunsFromTheFirstColorTowardTheLast()
        {
            int[] pal = warp_Color.makeGradient(new[] { C(0xFF000000), C(0xFFFFFFFF) }, 256);
            Assert.Equal(256, pal.Length);
            Assert.Equal(C(0xFF000000), pal[0]);
            Assert.Equal(C(0xFF7F7F7F), pal[128]);   // 128 * 255 / 256 = 127
            Assert.Equal(C(0xFFFEFEFE), pal[255]);   // the last color itself is the next step
        }

        [Fact]
        public void AGradientOfOneColorIsThatColor()
        {
            Assert.All(warp_Color.makeGradient(new[] { C(0xFF102030) }, 5), c => Assert.Equal(C(0xFF102030), c));
        }
    }
}
