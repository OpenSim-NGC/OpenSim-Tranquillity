/* Copyright (c) 2026 KanikaBreed
 *
 * This Source Code Form is subject to the terms of the Mozilla Public
 * License, v. 2.0. If a copy of the MPL was not distributed with this
 * file, You can obtain one at https://mozilla.org/MPL/2.0/.
 */

#nullable disable

using System.Reflection;
using OpenSimNGC.J2k;
using SkiaSharp;
using Xunit;

namespace OpenSim.Region.CoreModules.Scripting.DynamicTexture.Tests;

/// <summary>
/// An old texture without data is no old texture: the new one still gets the alpha the script asked for.
/// </summary>
public class BlendTexturesTests
{
    private static readonly MethodInfo Blend = typeof(DynamicTextureModule.DynamicTextureUpdater).GetMethod(
        "BlendTextures", BindingFlags.Instance | BindingFlags.NonPublic);

    private static byte[] RedPng()
    {
        using var bitmap = new SKBitmap(64, 64, SKColorType.Rgba8888, SKAlphaType.Premul);
        bitmap.Erase(SKColors.Red);
        using var data = bitmap.Encode(SKEncodedImageFormat.Png, 100);
        return data.ToArray();
    }

    private static byte[] InvokeBlend(byte[] front, byte[] back)
        => (byte[])Blend.Invoke(new DynamicTextureModule.DynamicTextureUpdater(), new object[] { front, back, (byte)128 });

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AnOldTextureWithoutDataLeavesTheNewOneWithItsAlpha(bool empty)
    {
        byte[] result = InvokeBlend(RedPng(), empty ? Array.Empty<byte>() : null);

        Assert.NotNull(result);
        var image = Jpeg2000.DecodePlanes(result);
        Assert.InRange((int)image.Components[0][0], 245, 255);
        Assert.InRange((int)image.Components[3][0], 120, 136);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ANewTextureWithoutDataGivesNothing(bool empty)
        => Assert.Null(InvokeBlend(empty ? Array.Empty<byte>() : null, RedPng()));
}
