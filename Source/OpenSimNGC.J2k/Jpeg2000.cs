/*
 * Copyright (c) 2026, Tranquillity - OpenSimulator NGC
 * Utopia Skye LLC
 *
 * This Source Code Form is subject to the terms of the
 * Mozilla Public License, v. 2.0. If a copy of the MPL was not distributed
 * with this file, You can obtain one at http://mozilla.org/MPL/2.0/.
 */

using SkiaSharp;

namespace OpenSimNGC.J2k;

/// <summary>The codec doing the work.</summary>
public enum J2kBackend
{
    /// <summary>CoreJ2K, the managed codec.</summary>
    CoreJ2K,

    /// <summary>The native pnj2k library, with CoreJ2K for what it cannot handle.</summary>
    Pnj2k,
}

/// <summary>
/// JPEG 2000 for the whole tree. It uses the native pnj2k library when it finds it (beside this assembly, on the
/// system's library path, or at OPENSIM_PNJ2K_LIBRARY) and CoreJ2K otherwise; OPENSIM_J2K_CODEC=corej2k or pnj2k,
/// or <see cref="Configure"/>, chooses explicitly. Both decode to the same pixels. With pnj2k, an image it refuses is
/// retried with CoreJ2K and counted in <see cref="Fallbacks"/>; JP2 files, whose colour specification only CoreJ2K applies, and
/// data with no JPEG 2000 header at all (a JPEG, say) go straight to CoreJ2K, uncounted.
/// </summary>
public static class Jpeg2000
{
    private static readonly object s_lock = new();
    private static string? s_preference;
    private static string? s_library;
    private static volatile bool s_chosen;
    private static J2kBackend s_backend;
    private static string s_status = "not chosen yet";
    private static long s_fallbacks;

    /// <summary>Where a fallback to CoreJ2K is reported; null for nowhere.</summary>
    public static Action<string>? Log { get; set; }

    /// <summary>
    /// Chooses the codec, before the first image or again: <paramref name="codec"/> "auto" (or null or empty) for pnj2k
    /// where its library loads and CoreJ2K otherwise, "pnj2k" the same but saying why when it does not load, "corej2k"
    /// for CoreJ2K. <paramref name="pnj2kLibrary"/> names the library's file; null to search for it. Environment
    /// variables OPENSIM_J2K_CODEC and OPENSIM_PNJ2K_LIBRARY are the defaults.
    /// </summary>
    public static void Configure(string? codec, string? pnj2kLibrary = null)
    {
        lock (s_lock)
        {
            s_preference = codec;
            s_library = pnj2kLibrary;
            s_chosen = false;
            Choose();
        }
    }

    /// <summary>The codec in use.</summary>
    public static J2kBackend Backend
    {
        get
        {
            EnsureChosen();
            return s_backend;
        }
    }

    /// <summary>Which codec is in use and why, for a log line.</summary>
    public static string Status
    {
        get
        {
            EnsureChosen();
            return s_status;
        }
    }

    /// <summary>Images pnj2k refused that CoreJ2K handled instead.</summary>
    public static long Fallbacks => Interlocked.Read(ref s_fallbacks);

    private static void EnsureChosen()
    {
        if (s_chosen)
            return;
        lock (s_lock)
        {
            if (!s_chosen)
                Choose();
        }
    }

    private static void Choose()
    {
        string preference = (s_preference ?? Environment.GetEnvironmentVariable("OPENSIM_J2K_CODEC") ?? "auto").Trim().ToLowerInvariant();
        string? library = s_library ?? Environment.GetEnvironmentVariable("OPENSIM_PNJ2K_LIBRARY");
        if (preference == "corej2k")
        {
            s_backend = J2kBackend.CoreJ2K;
            s_status = "CoreJ2K (chosen)";
        }
        else if (Pnj2kNative.TryLoad(library, out string loaded))
        {
            s_backend = J2kBackend.Pnj2k;
            s_status = loaded + ", CoreJ2K for what it refuses";
        }
        else
        {
            s_backend = J2kBackend.CoreJ2K;
            s_status = preference == "pnj2k" ? $"CoreJ2K: pnj2k was asked for, but {loaded}" : $"CoreJ2K ({loaded})";
        }
        s_chosen = true;
    }

    /// <summary>Reads an image's size, components and levels from its main header, decoding nothing.</summary>
    public static bool TryReadInfo(ReadOnlySpan<byte> data, out J2kInfo info) => J2kHeader.TryRead(data, out info);

    /// <summary>
    /// Decodes to a bitmap, <paramref name="reduce"/> resolution levels down (each halving both sides): Gray8 for one
    /// component, Rgb888x for three, unpremultiplied Rgba8888 otherwise (the first four components). Null when the
    /// image cannot be decoded.
    /// </summary>
    public static SKBitmap? DecodeBitmap(byte[] data, int reduce = 0)
    {
        if (data is null || data.Length == 0)
            return null;
        reduce = Math.Max(0, reduce);
        if (Backend == J2kBackend.Pnj2k && ForPnj2k(data))
        {
            try
            {
                return Pnj2kCodec.DecodeBitmap(data, reduce);
            }
            catch (Exception e)
            {
                Fallback("decode", e);
            }
        }
        try
        {
            return CoreJ2KCodec.DecodeBitmap(data, reduce);
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// Decodes every component to a plane of 8-bit samples, <paramref name="reduce"/> resolution levels down.
    /// </summary>
    /// <exception cref="J2kException">The image cannot be decoded.</exception>
    public static J2kPlanes DecodePlanes(byte[] data, int reduce = 0)
    {
        if (data is null || data.Length == 0)
            throw new J2kException("no JPEG 2000 data");
        reduce = Math.Max(0, reduce);
        if (Backend == J2kBackend.Pnj2k && ForPnj2k(data))
        {
            try
            {
                return Pnj2kCodec.DecodePlanes(data, reduce);
            }
            catch (Exception e)
            {
                Fallback("decode", e);
            }
        }
        try
        {
            return CoreJ2KCodec.DecodePlanes(data, reduce);
        }
        catch (J2kException)
        {
            throw;
        }
        catch (Exception e)
        {
            throw new J2kException("JPEG 2000 decode failed: " + e.Message, e);
        }
    }

    /// <summary>
    /// Encodes one tile. With pnj2k, Second Life's upload profile (or lossless); with CoreJ2K the tree's settings at
    /// <see cref="J2kEncodeOptions.Quality"/>. JP2 files always come from CoreJ2K.
    /// </summary>
    /// <exception cref="J2kException">The image cannot be encoded.</exception>
    public static byte[] Encode(J2kPlanes image, J2kEncodeOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(image);
        options ??= J2kEncodeOptions.Texture;
        if (Backend == J2kBackend.Pnj2k && !options.Jp2File)
        {
            try
            {
                return Pnj2kCodec.Encode(image, options);
            }
            catch (Exception e)
            {
                Fallback("encode", e);
            }
        }
        try
        {
            return CoreJ2KCodec.Encode(image, options);
        }
        catch (J2kException)
        {
            throw;
        }
        catch (Exception e)
        {
            throw new J2kException("JPEG 2000 encode failed: " + e.Message, e);
        }
    }

    /// <summary>Encodes a bitmap's colour, and its alpha unless it is all opaque: see <see cref="Encode"/>.</summary>
    /// <exception cref="J2kException">The image cannot be encoded.</exception>
    public static byte[] EncodeBitmap(SKBitmap bitmap, J2kEncodeOptions? options = null) =>
        Encode(J2kPlanes.FromBitmap(bitmap), options);

    /// <summary>
    /// Whether pnj2k should decode it: a bare codestream (what viewers upload) whose header reads. A JP2 file's colour
    /// specification (sYCC, say) is applied by CoreJ2K and not by pnj2k, so JP2 files go to CoreJ2K; so does what is
    /// not JPEG 2000 at all, without counting as a fallback.
    /// </summary>
    private static bool ForPnj2k(byte[] data) => J2kHeader.CodestreamStart(data) == 0 && J2kHeader.TryRead(data, out _);

    private static void Fallback(string what, Exception e)
    {
        Interlocked.Increment(ref s_fallbacks);
        Log?.Invoke($"pnj2k could not {what} an image, CoreJ2K tries: {e.Message}");
    }
}
