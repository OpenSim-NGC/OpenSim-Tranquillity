using CoreJ2K;
using Nini.Config;
using OpenSim.Region.CoreModules.Scripting.DynamicTexture;
using OpenSim.Region.CoreModules.Scripting.VectorRender;
using SkiaSharp;
using Xunit;

namespace OpenSim.Region.CoreModules.Tests.Scripting;

public class ModernSkiaRenderingTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void DynamicTexturesUseRawViewerCodestreams(bool blend)
    {
        var renderer = new VectorRenderModule();
        renderer.Initialise(new IniConfigSource());
        try
        {
            var front = renderer.ConvertData("PenColour Red; FillRectangle 64,64;", "width:64,height:64,bgcolor:Red").Data;
            byte[] result = front;
            if (blend)
            {
                var back = renderer.ConvertData("PenColour Blue; FillRectangle 64,64;", "width:64,height:64,bgcolor:Blue").Data;
                var updater = new DynamicTextureModule.DynamicTextureUpdater();
                var method = updater.GetType().GetMethod("BlendTextures",
                    System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
                result = Assert.IsType<byte[]>(method!.Invoke(updater, new object[] { front, back, (byte)128 }));
            }
            Assert.Equal(0xff, result[0]);
            Assert.Equal(0x4f, result[1]);
            using var image = J2kImage.FromBytes(result, null, TestContext.Current.CancellationToken).As<SKBitmap>();
            SKColor pixel = image.GetPixel(30, 30);
            if (blend)
            {
                Assert.InRange((int)pixel.Red, 105, 150);
                Assert.InRange((int)pixel.Blue, 105, 150);
            }
            else
                Assert.True(pixel.Red > 220 && pixel.Blue < 30);
        }
        finally { renderer.Close(); }
    }

    [Theory]
    [InlineData(0)]
    [InlineData(128)]
    [InlineData(255)]
    public void BitmapCompositionPreservesForegroundOpacity(byte alpha)
    {
        using var front = new SKBitmap(4, 4, SKColorType.Rgba8888, SKAlphaType.Premul);
        using var back = new SKBitmap(4, 4, SKColorType.Rgba8888, SKAlphaType.Premul);
        front.Erase(SKColors.Red);
        back.Erase(SKColors.Blue);
        using var merged = new DynamicTextureModule.DynamicTextureUpdater().MergeBitMaps(front, back, alpha);

        SKColor pixel = merged.GetPixel(2, 2);
        Assert.Equal(255, pixel.Alpha);
        Assert.InRange((int)pixel.Red, Math.Max(0, alpha - 1), Math.Min(255, alpha + 1));
        Assert.Equal(0, pixel.Green);
        Assert.InRange((int)pixel.Blue, Math.Max(0, 254 - alpha), Math.Min(255, 256 - alpha));
    }

    [Theory]
    [InlineData("FillPolygon", false)]
    [InlineData("Polygon", true)]
    public void PolygonPathsRemainClosedAndKeepTheirFillOrStroke(string command, bool stroked)
    {
        var module = new VectorRenderModule();
        module.Initialise(new IniConfigSource());
        try
        {
            var texture = module.ConvertData(
                $"PenColour Red; PenSize 2; {command} 8,8,48,8,48,48;",
                "width:64,height:64,bgcolor:White");
            Assert.NotNull(texture);
            using var bitmap = J2kImage.FromBytes(texture.Data, null, TestContext.Current.CancellationToken).As<SKBitmap>();
            Assert.NotNull(bitmap);

            SKColor interior = bitmap.GetPixel(36, 20);
            Assert.True(stroked ? interior.Green > 200 : interior.Green < 40,
                $"Unexpected polygon interior: {interior}");
            SKColor closingEdge = bitmap.GetPixel(stroked ? 28 : 30, 28);
            Assert.True(closingEdge.Red > 180 && closingEdge.Green < 80,
                $"The final edge was not drawn: {closingEdge}");
            Assert.True(bitmap.GetPixel(4, 55).Green > 200);
        }
        finally
        {
            module.Close();
        }
    }
    [Fact]
    public void TranslucentTexture_StoresStraightRgbInTheCodestream()
    {
        using var red = new SKBitmap(64, 64, SKColorType.Rgba8888, SKAlphaType.Premul);
        red.Erase(SKColors.Red);
        using var png = red.Encode(SKEncodedImageFormat.Png, 100);
        var updater = new DynamicTextureModule.DynamicTextureUpdater();
        var blend = updater.GetType().GetMethod("BlendTextures",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);

        byte[] result = Assert.IsType<byte[]>(blend!.Invoke(updater, [png.ToArray(), null, (byte)128]));
        var image = OpenSimNGC.J2k.Jpeg2000.DecodePlanes(result);

        Assert.InRange((int)image.Components[0][0], 245, 255);
        Assert.InRange((int)image.Components[3][0], 120, 136);
    }

    [Theory]
    [InlineData(128)]
    [InlineData(255)]
    public void Overlay_CoversTheBackgroundDimensions(byte alpha)
    {
        using var small = new SKBitmap(4, 4);
        using var large = new SKBitmap(8, 8);
        small.Erase(SKColors.Red);
        large.Erase(SKColors.Blue);

        using var result = new DynamicTextureModule.DynamicTextureUpdater().MergeBitMaps(small, large, alpha);

        Assert.InRange((int)result.GetPixel(7, 7).Red, alpha - 1, alpha + 1);
    }
}
