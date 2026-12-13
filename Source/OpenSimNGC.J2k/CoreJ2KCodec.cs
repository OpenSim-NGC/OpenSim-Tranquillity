/*
 * Copyright (c) 2026, Tranquillity - OpenSimulator NGC
 * Utopia Skye LLC
 *
 * This Source Code Form is subject to the terms of the
 * Mozilla Public License, v. 2.0. If a copy of the MPL was not distributed
 * with this file, You can obtain one at http://mozilla.org/MPL/2.0/.
 */

using System.Text;
using CoreJ2K;
using CoreJ2K.Configuration;
using CoreJ2K.Skia;
using CoreJ2K.Util;
using SkiaSharp;

namespace OpenSimNGC.J2k;

/// <summary>JPEG 2000 through CoreJ2K, the managed codec: always there, the fallback for pnj2k.</summary>
internal static class CoreJ2KCodec
{
    static CoreJ2KCodec()
    {
        // CoreJ2K.Skia registers its SKBitmap image creator when its assembly loads, which nothing guarantees
        // before the first InterleavedImage.As<SKBitmap>(): load it.
        System.Runtime.CompilerServices.RuntimeHelpers.RunModuleConstructor(typeof(SKBitmapJ2kExtensions).Module.ModuleHandle);
    }

    private static J2KDecoderConfiguration Config(byte[] data, int reduce)
    {
        var cfg = new J2KDecoderConfiguration();
        // CoreJ2K counts resolution levels up from the lowest; J2k counts the levels discarded
        if (reduce > 0 && J2kHeader.TryRead(data, out J2kInfo info))
            cfg = cfg.WithResolutionLevel(Math.Max(0, info.Levels - reduce));
        return cfg;
    }

    public static SKBitmap DecodeBitmap(byte[] data, int reduce)
    {
        InterleavedImage image = J2kImage.FromBytes(data, Config(data, reduce)) ??
            throw new J2kException("CoreJ2K decoded nothing");
        return image.As<SKBitmap>();
    }

    public static J2kPlanes DecodePlanes(byte[] data, int reduce)
    {
        using InterleavedImage image = J2kImage.FromBytes(data, Config(data, reduce)) ??
            throw new J2kException("CoreJ2K decoded nothing");
        int n = image.Width * image.Height;
        var components = new byte[image.NumberOfComponents][];
        for (int i = 0; i < components.Length; i++)
        {
            byte[] c = image.GetComponentBytes(i);
            if (c.Length != n)
                throw new J2kException($"component {i} has {c.Length} samples, expected {n}");
            components[i] = c;
        }
        return new J2kPlanes(image.Width, image.Height, components);
    }

    /// <summary>
    /// The tree's encoder settings: one tile (CoreJ2K's default tiling renders blank in viewers), the 9/7 wavelet,
    /// RPCL, 7 decomposition levels at 512 pixels and up and fewer below (or <see cref="J2kEncodeOptions.Levels"/>), lossless under 64 pixels a side (the
    /// quality's bit rate would be smaller than the headers there).
    /// </summary>
    public static J2KEncoderConfiguration EncoderConfig(int width, int height, J2kEncodeOptions options)
    {
        int levels = options.Levels is int l ? Math.Clamp(l, 1, 32) :
            Math.Clamp((int)Math.Floor(Math.Log2(Math.Min(width, height))) - 2, 1, 7);
        bool lossless = options.Lossless || Math.Min(width, height) < 64;
        var cfg = new J2KEncoderConfiguration();
        cfg = lossless ? cfg.WithLossless() : cfg.WithQuality(options.Quality);
        return cfg
            .WithTiles(t => t.SetSize(width, height))
            .WithWavelet(w => { if (!lossless) w.UseIrreversible97(); w.WithDecompositionLevels(levels); })
            .WithProgression(p => p.WithOrder(ProgressionOrder.RPCL))
            .WithFileFormat(options.Jp2File);
    }

    public static byte[] Encode(J2kPlanes image, J2kEncodeOptions options)
    {
        int w = image.Width, h = image.Height, n = w * h;
        // CoreJ2K builds a multi-component source from one greyscale PGM stream a component
        byte[] header = Encoding.ASCII.GetBytes($"P5\n{w} {h}\n255\n");
        var streams = new List<Stream>(image.Components.Length);
        try
        {
            foreach (byte[] plane in image.Components)
            {
                var ms = new MemoryStream(header.Length + n);
                ms.Write(header);
                ms.Write(plane, 0, n);
                ms.Position = 0;
                streams.Add(ms);
            }
            var source = J2kImage.CreateEncodableSource(streams) ??
                throw new J2kException("CoreJ2K made no encodable source");
            return J2kImage.ToBytes(source, EncoderConfig(w, h, options));
        }
        finally
        {
            foreach (Stream s in streams)
                s.Dispose();
        }
    }
}
