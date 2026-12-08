/*
 * Copyright (c) 2026, Tranquillity - OpenSimulator NGC
 * Utopia Skye LLC
 *
 * This Source Code Form is subject to the terms of the
 * Mozilla Public License, v. 2.0. If a copy of the MPL was not distributed
 * with this file, You can obtain one at http://mozilla.org/MPL/2.0/.
 */

using CoreJ2K;
using CoreJ2K.Configuration;
using CoreJ2K.Util;
using SkiaSharp;

[assembly: System.Runtime.CompilerServices.InternalsVisibleTo("OpenSim.Region.CoreModules.Tests")]

namespace OpenSim.Region.CoreModules.World.Warp3DMap;

/// <summary>
/// Decodes JPEG 2000 textures for map tiles at no more resolution than the tile uses. A map tile draws a texture at
/// 256 pixels at most and a colour average needs far fewer, while textures are often 512 or 1024: decoding a lower
/// wavelet resolution level skips most of the decoder's work and memory.
/// </summary>
internal static class MapJ2k
{
    /// <summary>
    /// Decodes <paramref name="data"/> at the lowest resolution whose larger side is still at least
    /// <paramref name="minSize"/> pixels (the full image when it is smaller). Null when it cannot be decoded.
    /// </summary>
    public static SKBitmap Decode(byte[] data, int minSize)
    {
        if (data is null || data.Length == 0)
            return null;
        try
        {
            InterleavedImage image = TryReadHeader(data, out int width, out int height, out int levels)
                ? J2kImage.FromBytes(data, new J2KDecoderConfiguration().WithResolutionLevel(
                    ResolutionLevel(Math.Max(width, height), levels, minSize)))
                : J2kImage.FromBytes(data);
            // CoreJ2K.Skia only registers an image creator for SKBitmap, not SKImage.
            return image?.As<SKBitmap>();
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// The resolution level to decode: level <paramref name="levels"/> is the full image and each level below it halves
    /// both sides, so drop as many levels as keep the larger side at least <paramref name="minSize"/>.
    /// </summary>
    internal static int ResolutionLevel(int size, int levels, int minSize)
    {
        int drop = 0;
        while (drop < levels && (size >> (drop + 1)) >= minSize)
            drop++;
        return levels - drop;
    }

    /// <summary>
    /// Reads the image size (SIZ) and the number of wavelet decomposition levels (COD) from a JPEG 2000 codestream's
    /// main header, bare (as viewers upload textures) or inside a JP2 file's codestream box (as OpenSim's encoder
    /// writes them). False for anything else; the caller then decodes in full.
    /// </summary>
    internal static bool TryReadHeader(byte[] data, out int width, out int height, out int levels)
    {
        width = height = levels = 0;
        if (data is null)
            return false;
        int pos = CodestreamStart(data);
        // SOC, then SIZ: Lsiz(2) Rsiz(2) Xsiz(4) Ysiz(4) XOsiz(4) YOsiz(4) ...
        if (pos < 0 || data.Length - pos < 4 + 2 + 16 + 2 ||
            data[pos] != 0xFF || data[pos + 1] != 0x4F || data[pos + 2] != 0xFF || data[pos + 3] != 0x51)
            return false;
        pos += 2;
        bool haveSize = false;
        while (pos + 4 <= data.Length)
        {
            if (data[pos] != 0xFF)
                return false;
            byte marker = data[pos + 1];
            int length = (data[pos + 2] << 8) | data[pos + 3];
            if (length < 2 || pos + 2 + length > data.Length)
                return false;
            int seg = pos + 4;
            if (marker == 0x51 && length >= 2 + 2 + 16)
            {
                long x = U32(data, seg + 2) - U32(data, seg + 10);
                long y = U32(data, seg + 6) - U32(data, seg + 14);
                if (x <= 0 || y <= 0 || x > 65536 || y > 65536)
                    return false;
                width = (int)x;
                height = (int)y;
                haveSize = true;
            }
            else if (marker == 0x52 && length >= 2 + 6)
            {
                // COD: Scod(1) progression(1) layers(2) MCT(1) decomposition levels(1) ...
                levels = data[seg + 5];
                return haveSize && levels <= 32;
            }
            else if (marker == 0x90 || marker == 0x93)
            {
                return false; // the first tile (SOT) or data (SOD) came before a COD
            }
            pos += 2 + length;
        }
        return false;
    }

    /// <summary>
    /// Where the codestream starts: 0 for a bare one, the contents of the "jp2c" box for a JP2 file, -1 otherwise.
    /// </summary>
    private static int CodestreamStart(byte[] data)
    {
        if (data.Length >= 2 && data[0] == 0xFF && data[1] == 0x4F)
            return 0;
        // JP2 signature box: length 12, type "jP  "
        if (data.Length < 12 || U32(data, 0) != 12 || U32(data, 4) != 0x6A502020)
            return -1;
        long pos = 0;
        while (pos + 8 <= data.Length)
        {
            long length = U32(data, (int)pos);
            uint type = (uint)U32(data, (int)pos + 4);
            int header = 8;
            if (length == 1)
            {
                if (pos + 16 > data.Length)
                    return -1;
                length = (U32(data, (int)pos + 8) << 32) | U32(data, (int)pos + 12);
                header = 16;
            }
            if (type == 0x6A703263) // "jp2c"
                return pos + header < data.Length ? (int)(pos + header) : -1;
            if (length == 0 || length < header)
                return -1; // a box running to the end that is not the codestream, or a broken length
            pos += length;
        }
        return -1;
    }

    private static long U32(byte[] d, int i) => ((long)d[i] << 24) | ((long)d[i + 1] << 16) | ((long)d[i + 2] << 8) | d[i + 3];
}
