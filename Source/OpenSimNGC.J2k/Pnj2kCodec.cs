/*
 * Copyright (c) 2026, Tranquillity - OpenSimulator NGC
 * Utopia Skye LLC
 *
 * This Source Code Form is subject to the terms of the
 * Mozilla Public License, v. 2.0. If a copy of the MPL was not distributed
 * with this file, You can obtain one at http://mozilla.org/MPL/2.0/.
 */

using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using SkiaSharp;
using static OpenSimNGC.J2k.Pnj2kNative;

namespace OpenSimNGC.J2k;

/// <summary>
/// JPEG 2000 through the native pnj2k library. A decoder or encoder handle serves one call at a time, so they are
/// pooled; each call runs on the caller's thread alone.
/// </summary>
internal static unsafe class Pnj2kCodec
{
    private static readonly ConcurrentBag<IntPtr> s_decoders = new();
    private static readonly ConcurrentBag<IntPtr> s_encoders = new();

    private static IntPtr RentDecoder() =>
        s_decoders.TryTake(out IntPtr d) ? d : pnj2k_decoder_new(IntPtr.Zero) is var n && n != IntPtr.Zero ? n :
            throw new J2kException("pnj2k made no decoder");

    private static IntPtr RentEncoder() =>
        s_encoders.TryTake(out IntPtr e) ? e : pnj2k_encoder_new(IntPtr.Zero) is var n && n != IntPtr.Zero ? n :
            throw new J2kException("pnj2k made no encoder");

    private static string Error(IntPtr handle, uint status, bool decoder)
    {
        string? detail = Marshal.PtrToStringUTF8(decoder ? pnj2k_decoder_last_error(handle) : pnj2k_encoder_last_error(handle));
        return string.IsNullOrEmpty(detail) ? Marshal.PtrToStringUTF8(pnj2k_status_message(status)) ?? $"status {status}" : detail;
    }

    /// <summary>
    /// Decodes to a bitmap of the colour type CoreJ2K's would have, so callers see no difference: Gray8 for one
    /// component, Rgb888x for three, unpremultiplied Rgba8888 for four or more (the first four), and for grey and
    /// alpha unpremultiplied Rgba8888 too (CoreJ2K gives Rg88 there, losing the alpha).
    /// </summary>
    public static SKBitmap DecodeBitmap(byte[] data, int reduce)
    {
        if (J2kHeader.CodestreamStart(data) != 0 || !J2kHeader.TryRead(data, out J2kInfo info))
            throw new J2kException("pnj2k decodes bare codestreams here; JP2 files' colour is CoreJ2K's");
        int c = info.Components;
        if (c == 2)
            return DecodeGreyAlpha(data, reduce);

        // Everything else decodes straight into the bitmap: Gray8 is GRAY8's layout and Rgba8888 RGBA8's. RGB8 goes
        // into the first three quarters of each Rgb888x row and is spread to four bytes a pixel in place.
        int w = Reduced(info.Width, reduce), h = Reduced(info.Height, reduce);
        SKBitmap bmp = c switch
        {
            1 => new SKBitmap(w, h, SKColorType.Gray8, SKAlphaType.Opaque),
            3 => new SKBitmap(w, h, SKColorType.Rgb888x, SKAlphaType.Opaque),
            _ => new SKBitmap(w, h, SKColorType.Rgba8888, SKAlphaType.Unpremul),
        };
        try
        {
            var p = new DecodeParams
            {
                struct_size = (nuint)sizeof(DecodeParams),
                reduce = (uint)reduce,
                format = c switch { 1 => FormatGray8, 3 => FormatRgb8, _ => FormatRgba8 },
                component_count = c > 4 ? 4u : 0u,
                flags = DecodeUpsample,
            };
            var img = new Image
            {
                struct_size = (nuint)sizeof(Image),
                pixels = (byte*)bmp.GetPixels(),
                size = (nuint)bmp.ByteCount,
                stride = (nuint)bmp.RowBytes,
            };
            Decode(data, &p, &img);
            if (img.width != w || img.height != h)
                throw new J2kException($"pnj2k decoded {img.width}x{img.height}, expected {w}x{h}");
            if (c == 3)
            {
                for (int y = 0; y < h; y++)
                {
                    byte* row = img.pixels + (long)y * (long)img.stride;
                    // right to left, so no pixel is overwritten before it is moved
                    for (int x = w - 1; x >= 0; x--)
                    {
                        byte* src = row + x * 3, dst = row + x * 4;
                        byte r = src[0], g = src[1], b = src[2];
                        dst[0] = r; dst[1] = g; dst[2] = b; dst[3] = 255;
                    }
                }
            }
            return bmp;
        }
        catch
        {
            bmp.Dispose();
            throw;
        }
    }

    /// <summary>A side's length <paramref name="reduce"/> levels down: halved that many times, rounding up.</summary>
    private static int Reduced(int size, int reduce) => (size + (1 << reduce) - 1) >> reduce;

    private static void Decode(byte[] data, DecodeParams* p, Image* img)
    {
        IntPtr dec = RentDecoder();
        try
        {
            uint status;
            fixed (byte* d = data)
                status = pnj2k_decode(dec, d, (nuint)data.Length, p, img);
            if (status != 0)
                throw new J2kException("pnj2k: " + Error(dec, status, true));
        }
        finally
        {
            s_decoders.Add(dec);
        }
    }

    /// <summary>Grey and alpha, which no Skia colour type holds: decoded by pnj2k, then spread to RGBA.</summary>
    private static SKBitmap DecodeGreyAlpha(byte[] data, int reduce)
    {
        var p = new DecodeParams
        {
            struct_size = (nuint)sizeof(DecodeParams),
            reduce = (uint)reduce,
            format = FormatGrayAlpha8,
            flags = DecodeUpsample,
        };
        var img = new Image { struct_size = (nuint)sizeof(Image) };
        Decode(data, &p, &img);
        try
        {
            int w = (int)img.width, h = (int)img.height;
            var bmp = new SKBitmap(w, h, SKColorType.Rgba8888, SKAlphaType.Unpremul);
            byte* dst = (byte*)bmp.GetPixels();
            for (int y = 0; y < h; y++)
            {
                byte* s = img.pixels + (long)y * (long)img.stride;
                byte* o = dst + (long)y * bmp.RowBytes;
                for (int x = 0; x < w; x++, s += 2, o += 4)
                {
                    o[0] = o[1] = o[2] = s[0];
                    o[3] = s[1];
                }
            }
            return bmp;
        }
        finally
        {
            pnj2k_image_free(&img);
        }
    }

    /// <summary>Decodes every component to a plane of 8-bit samples at the image's size.</summary>
    public static J2kPlanes DecodePlanes(byte[] data, int reduce)
    {
        if (J2kHeader.CodestreamStart(data) != 0)
            throw new J2kException("pnj2k decodes bare codestreams here; JP2 files' colour is CoreJ2K's");
        var p = new DecodeParams { struct_size = (nuint)sizeof(DecodeParams), reduce = (uint)reduce, flags = DecodeUpsample };
        IntPtr planes = IntPtr.Zero;
        IntPtr dec = RentDecoder();
        try
        {
            uint status;
            fixed (byte* d = data)
                status = pnj2k_decode_planes(dec, d, (nuint)data.Length, &p, &planes);
            if (status != 0)
                throw new J2kException("pnj2k: " + Error(dec, status, true));
        }
        finally
        {
            s_decoders.Add(dec);
        }

        try
        {
            int count = (int)pnj2k_planes_count(planes);
            if (count == 0)
                throw new J2kException("pnj2k decoded no components");
            var components = new byte[count][];
            int width = 0, height = 0;
            for (int i = 0; i < count; i++)
            {
                var plane = new Plane { struct_size = (nuint)sizeof(Plane) };
                uint status = pnj2k_planes_get(planes, (nuint)i, &plane);
                if (status != 0)
                    throw new J2kException("pnj2k: " + (Marshal.PtrToStringUTF8(pnj2k_status_message(status)) ?? $"status {status}"));
                if (i == 0)
                {
                    width = (int)plane.width;
                    height = (int)plane.height;
                }
                else if (plane.width != width || plane.height != height)
                {
                    throw new J2kException($"component {i} is {plane.width}x{plane.height}, the image {width}x{height}");
                }
                components[i] = ToBytes(plane);
            }
            return new J2kPlanes(width, height, components);
        }
        finally
        {
            pnj2k_planes_free(planes);
        }
    }

    /// <summary>A plane's samples as 8-bit values: signed ones offset to unsigned, other depths scaled.</summary>
    private static byte[] ToBytes(in Plane plane)
    {
        int w = (int)plane.width, h = (int)plane.height, precision = (int)plane.precision;
        double offset = plane.is_signed != 0 ? Math.Pow(2, precision - 1) : 0;
        double scale = precision == 8 ? 1 : 255.0 / (Math.Pow(2, precision) - 1);
        var result = new byte[w * h];
        if (plane.sample_type == SamplesI32 && precision == 8 && plane.is_signed == 0)
        {
            // what Second Life textures are: 8-bit unsigned samples, only clamped
            fixed (byte* r = result)
                for (int y = 0; y < h; y++)
                {
                    int* row = (int*)((byte*)plane.samples + (long)y * (long)plane.stride);
                    byte* o = r + (long)y * w;
                    for (int x = 0; x < w; x++)
                        o[x] = (byte)Math.Clamp(row[x], 0, 255);
                }
            return result;
        }
        for (int y = 0; y < h; y++)
        {
            byte* row = (byte*)plane.samples + (long)y * (long)plane.stride;
            for (int x = 0; x < w; x++)
            {
                double v = plane.sample_type switch
                {
                    SamplesI32 => ((int*)row)[x],
                    SamplesI64 => ((long*)row)[x],
                    SamplesF32 => ((float*)row)[x],
                    _ => ((double*)row)[x],
                };
                v = (v + offset) * scale;
                result[y * w + x] = (byte)Math.Clamp(Math.Round(v), 0, 255);
            }
        }
        return result;
    }

    /// <summary>
    /// Encodes with Second Life's upload profile (one tile, 5 levels, the quality layers a viewer's uploads have), or
    /// losslessly. Only bare codestreams: <see cref="Jpeg2000"/> sends JP2 files to CoreJ2K.
    /// </summary>
    public static byte[] Encode(J2kPlanes image, J2kEncodeOptions options)
    {
        int w = image.Width, h = image.Height, c = image.Components.Length;
        if (c > 16)
            throw new J2kException($"pnj2k encodes 1 to 16 channels, not {c}");
        byte[] interleaved = new byte[w * h * c];
        for (int i = 0; i < c; i++)
        {
            byte[] plane = image.Components[i];
            for (int k = 0, o = i; k < plane.Length; k++, o += c)
                interleaved[o] = plane[k];
        }

        bool lossless = options.Lossless || Math.Min(w, h) < 64;
        IntPtr enc = RentEncoder();
        try
        {
            fixed (byte* px = interleaved)
            {
                var src = new Source
                {
                    struct_size = (nuint)sizeof(Source),
                    pixels = px,
                    size = (nuint)interleaved.Length,
                    stride = (nuint)(w * c),
                    width = (uint)w,
                    height = (uint)h,
                    channels = (uint)c,
                    bits = 8,
                };
                var prm = new EncodeParams
                {
                    struct_size = (nuint)sizeof(EncodeParams),
                    preset = PresetSecondLife,
                    flags = lossless ? EncodeReversible : 0,
                };
                var buf = new Pnj2kNative.Buffer { struct_size = (nuint)sizeof(Pnj2kNative.Buffer) };
                uint status = pnj2k_encode(enc, &src, &prm, &buf);
                if (status != 0)
                    throw new J2kException("pnj2k: " + Error(enc, status, false));
                try
                {
                    return new ReadOnlySpan<byte>(buf.data, checked((int)buf.len)).ToArray();
                }
                finally
                {
                    pnj2k_buffer_free(&buf);
                }
            }
        }
        finally
        {
            s_encoders.Add(enc);
        }
    }
}
