/*
 * Copyright (c) 2026, Tranquillity - OpenSimulator NGC
 * Utopia Skye LLC
 *
 * This Source Code Form is subject to the terms of the
 * Mozilla Public License, v. 2.0. If a copy of the MPL was not distributed
 * with this file, You can obtain one at http://mozilla.org/MPL/2.0/.
 */

namespace OpenSimNGC.J2k;

/// <summary>
/// An image as planes of 8-bit samples, one a component, all of the image's size: what JPEG 2000 codes. Second Life
/// textures have 1 (grey), 2 (grey and alpha), 3 (RGB), 4 (RGBA) or 5 components (RGBA and a bake's morph mask).
/// </summary>
public sealed class J2kPlanes
{
    /// <summary>The width in pixels.</summary>
    public int Width { get; }

    /// <summary>The height in pixels.</summary>
    public int Height { get; }

    /// <summary>One plane a component, rows top to bottom, <see cref="Width"/> samples a row.</summary>
    public byte[][] Components { get; }

    /// <summary>An image of <paramref name="components"/>, each holding width times height samples.</summary>
    public J2kPlanes(int width, int height, params byte[][] components)
    {
        if (width <= 0 || height <= 0)
            throw new ArgumentOutOfRangeException(nameof(width), "the image must have pixels");
        if (components is null || components.Length == 0)
            throw new ArgumentException("an image needs at least one component", nameof(components));
        foreach (byte[] c in components)
            if (c is null || c.Length != width * height)
                throw new ArgumentException($"every component must hold {width * height} samples", nameof(components));
        Width = width;
        Height = height;
        Components = components;
    }

    /// <summary>
    /// A bitmap's red, green and blue planes, and its alpha unless the bitmap is opaque or every pixel is: RGB or
    /// RGBA, unpremultiplied.
    /// </summary>
    public static J2kPlanes FromBitmap(SkiaSharp.SKBitmap bitmap)
    {
        ArgumentNullException.ThrowIfNull(bitmap);
        int w = bitmap.Width, h = bitmap.Height, n = w * h;
        byte[] r = new byte[n], g = new byte[n], b = new byte[n], a = new byte[n];
        bool translucent = false;
        var info = new SkiaSharp.SKImageInfo(w, h, SkiaSharp.SKColorType.Rgba8888, SkiaSharp.SKAlphaType.Unpremul);
        byte[] px = new byte[n * 4];
        unsafe
        {
            using SkiaSharp.SKPixmap? pixmap = bitmap.PeekPixels();
            fixed (byte* p = px)
                if (pixmap is null || !pixmap.ReadPixels(info, (IntPtr)p, w * 4, 0, 0))
                    throw new J2kException($"cannot read a {bitmap.ColorType} bitmap's pixels");
        }
        for (int i = 0, o = 0; i < n; i++, o += 4)
        {
            r[i] = px[o];
            g[i] = px[o + 1];
            b[i] = px[o + 2];
            a[i] = px[o + 3];
            translucent |= a[i] != 255;
        }
        return translucent && bitmap.AlphaType != SkiaSharp.SKAlphaType.Opaque
            ? new J2kPlanes(w, h, r, g, b, a)
            : new J2kPlanes(w, h, r, g, b);
    }
}

/// <summary>How to encode. The default is a lossy texture as viewers upload them.</summary>
public sealed record J2kEncodeOptions
{
    /// <summary>The default: lossy, as viewers upload textures.</summary>
    public static readonly J2kEncodeOptions Texture = new();

    /// <summary>Lossless: the reversible wavelet and every coding pass.</summary>
    public static readonly J2kEncodeOptions LosslessTexture = new() { Lossless = true };

    /// <summary>Encode losslessly. Images under 64 pixels a side are always encoded losslessly.</summary>
    public bool Lossless { get; init; }

    /// <summary>
    /// CoreJ2K only: its quality, from 0 to 1 (the tree's encoders use 0.85). pnj2k encodes with Second Life's upload
    /// profile instead, the quality layers a viewer's uploads have.
    /// </summary>
    public double Quality { get; init; } = 0.85;

    /// <summary>
    /// CoreJ2K only: the wavelet decomposition levels, 1 to 32; null for 7 at 512 pixels and up and fewer below. The
    /// upload profile pnj2k encodes with has 5.
    /// </summary>
    public int? Levels { get; init; }

    /// <summary>
    /// Write a JP2 file (boxes around the codestream) rather than a bare codestream. Viewers upload bare
    /// codestreams.
    /// </summary>
    public bool Jp2File { get; init; }
}

/// <summary>A JPEG 2000 image could not be decoded or encoded.</summary>
public sealed class J2kException : Exception
{
    /// <summary>What went wrong, and the exception behind it if any.</summary>
    public J2kException(string message, Exception? inner = null) : base(message, inner) { }
}
