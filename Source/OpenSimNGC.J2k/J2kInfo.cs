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
/// What a JPEG 2000 image's main header says: its size, its number of components and its number of wavelet
/// decomposition levels (each level a decode can discard halves both sides).
/// </summary>
public readonly record struct J2kInfo(int Width, int Height, int Components, int Levels)
{
    /// <summary>
    /// The levels to discard so that the larger side stays at least <paramref name="minSize"/> pixels: as many as
    /// keep it so, and none when the image is already that small.
    /// </summary>
    public int ReduceFor(int minSize)
    {
        int size = Math.Max(Width, Height), reduce = 0;
        while (reduce < Levels && ((size + (1 << (reduce + 1)) - 1) >> (reduce + 1)) >= minSize)
            reduce++;
        return reduce;
    }
}

/// <summary>Reads a JPEG 2000 main header without decoding anything.</summary>
internal static class J2kHeader
{
    /// <summary>
    /// Reads the size and components (SIZ) and the decomposition levels (COD) of a codestream, bare (as viewers upload
    /// textures) or inside a JP2 file's codestream box (as CoreJ2K writes files). False for anything else.
    /// </summary>
    public static bool TryRead(ReadOnlySpan<byte> data, out J2kInfo info)
    {
        info = default;
        int pos = CodestreamStart(data);
        // SOC, then SIZ: Lsiz(2) Rsiz(2) Xsiz Ysiz XOsiz YOsiz XTsiz YTsiz XTOsiz YTOsiz (4 each) Csiz(2) ...
        if (pos < 0 || data.Length - pos < 4 + 2 + 36 ||
            data[pos] != 0xFF || data[pos + 1] != 0x4F || data[pos + 2] != 0xFF || data[pos + 3] != 0x51)
            return false;
        pos += 2;
        int width = 0, height = 0, components = 0;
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
            if (marker == 0x51)
            {
                if (length < 2 + 36)
                    return false;
                long x = U32(data, seg + 2) - U32(data, seg + 10);
                long y = U32(data, seg + 6) - U32(data, seg + 14);
                components = (data[seg + 34] << 8) | data[seg + 35];
                if (x <= 0 || y <= 0 || x > 65536 || y > 65536 || components < 1 || components > 16384)
                    return false;
                width = (int)x;
                height = (int)y;
                haveSize = true;
            }
            else if (marker == 0x52)
            {
                // COD: Scod(1) progression(1) layers(2) MCT(1) decomposition levels(1) ...
                if (length < 2 + 6 || !haveSize)
                    return false;
                int levels = data[seg + 5];
                if (levels > 32)
                    return false;
                info = new J2kInfo(width, height, components, levels);
                return true;
            }
            else if (marker == 0x90 || marker == 0x93)
            {
                return false; // a tile (SOT) or its data (SOD) before any COD
            }
            pos += 2 + length;
        }
        return false;
    }

    /// <summary>Where the codestream starts: 0 when bare, inside the "jp2c" box of a JP2 file, -1 otherwise.</summary>
    internal static int CodestreamStart(ReadOnlySpan<byte> data)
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
            if (length < header || length > data.Length - pos)
                return -1; // a box running to the end that is not the codestream, or a broken length
            pos += length;
        }
        return -1;
    }

    private static long U32(ReadOnlySpan<byte> d, int i) =>
        ((long)d[i] << 24) | ((long)d[i + 1] << 16) | ((long)d[i + 2] << 8) | d[i + 3];
}
