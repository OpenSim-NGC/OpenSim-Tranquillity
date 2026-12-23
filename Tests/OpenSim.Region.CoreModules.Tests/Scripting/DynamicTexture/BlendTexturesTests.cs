/* Copyright (c) 2026 KanikaBreed
 *
 * This Source Code Form is subject to the terms of the Mozilla Public
 * License, v. 2.0. If a copy of the MPL was not distributed with this
 * file, You can obtain one at https://mozilla.org/MPL/2.0/.
 */

#nullable disable

using System.Reflection;
using SkiaSharp;
using Xunit;

namespace OpenSim.Region.CoreModules.Scripting.DynamicTexture.Tests;

/// <summary>
/// Blending with an empty back image must not throw: an asset without
/// data used to reach SKBitmap.Decode(null) and kill the script.
/// </summary>
public class BlendTexturesTests
{
    private static readonly MethodInfo Blend = typeof(DynamicTextureModule.DynamicTextureUpdater).GetMethod(
        "BlendTextures", BindingFlags.Instance | BindingFlags.NonPublic);

    private static byte[] Png()
    {
        using var bitmap = new SKBitmap(1, 1);
        using var image = SKImage.FromBitmap(bitmap);
        using var data = image.Encode(SKEncodedImageFormat.Png, 100);
        return data.ToArray();
    }

    private static byte[] InvokeBlend(DynamicTextureModule.DynamicTextureUpdater updater, byte[] front, byte[] back)
        => (byte[])Blend.Invoke(updater, new object[] { front, back, (byte)128 });

    [Fact]
    public void BlendTextures_NullBackImage_ReturnsEncodedImage()
    {
        var module = new DynamicTextureModule.DynamicTextureUpdater();

        byte[] result = InvokeBlend(module, Png(), null);

        Assert.NotNull(result);
        Assert.NotEmpty(result);
    }

    [Fact]
    public void BlendTextures_EmptyBackImage_ReturnsEncodedImage()
    {
        var module = new DynamicTextureModule.DynamicTextureUpdater();

        byte[] result = InvokeBlend(module, Png(), Array.Empty<byte>());

        Assert.NotNull(result);
        Assert.NotEmpty(result);
    }

    [Fact]
    public void BlendTextures_NullFrontImage_ReturnsNull()
    {
        var module = new DynamicTextureModule.DynamicTextureUpdater();

        Assert.Null(InvokeBlend(module, null, Png()));
    }

    [Fact]
    public void BlendTextures_EmptyFrontImage_ReturnsNull()
    {
        var module = new DynamicTextureModule.DynamicTextureUpdater();

        Assert.Null(InvokeBlend(module, Array.Empty<byte>(), Png()));
    }
}
