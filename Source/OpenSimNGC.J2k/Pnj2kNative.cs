/*
 * Copyright (c) 2026, Tranquillity - OpenSimulator NGC
 * Utopia Skye LLC
 *
 * This Source Code Form is subject to the terms of the
 * Mozilla Public License, v. 2.0. If a copy of the MPL was not distributed
 * with this file, You can obtain one at http://mozilla.org/MPL/2.0/.
 */

using System.Reflection;
using System.Runtime.InteropServices;

namespace OpenSimNGC.J2k;

/// <summary>
/// The C API of pnj2k (crates/pnj2k-capi/include/pnj2k.h), ABI 6. Every struct starts with its own size, which the
/// library checks, so a layout that does not match this header is refused, not misread.
/// </summary>
internal static unsafe class Pnj2kNative
{
    public const uint AbiVersion = 6;
    private const string Lib = "pnj2k";

    public const uint FormatGray8 = 1, FormatGrayAlpha8 = 2, FormatRgb8 = 3, FormatRgba8 = 4;
    public const uint DecodeUpsample = 16;
    public const uint EncodeReversible = 1u << 16;
    public const uint PresetSecondLife = 1;
    public const uint SamplesI32 = 0, SamplesI64 = 1, SamplesF32 = 2, SamplesF64 = 3;

    private static readonly object s_loadLock = new();
    private static IntPtr s_handle;
    private static string? s_bound;

    /// <summary>
    /// Loads the library: from <paramref name="path"/> when given, else as pnj2k_capi (cargo build) or pnj2k (cargo
    /// cinstall) beside this assembly or wherever the system finds libraries. Then checks its ABI through the
    /// library's own export, before anything binds to it. The P/Invoke calls bind to the first library that passes,
    /// for the life of the process: asking for another one afterwards keeps the first and says so.
    /// </summary>
    public static bool TryLoad(string? path, out string description)
    {
        lock (s_loadLock)
        {
            if (s_handle != IntPtr.Zero)
            {
                description = s_bound!;
                if (!string.IsNullOrWhiteSpace(path) && NativeLibrary.TryLoad(path, out IntPtr other))
                {
                    if (other != s_handle)
                        description += $" (already in use; {path} needs a restart)";
                    NativeLibrary.Free(other);
                }
                return true;
            }

            IntPtr handle = IntPtr.Zero;
            string tried;
            if (!string.IsNullOrWhiteSpace(path))
            {
                tried = path;
                NativeLibrary.TryLoad(path, out handle);
            }
            else
            {
                tried = "pnj2k_capi, pnj2k";
                Assembly asm = typeof(Pnj2kNative).Assembly;
                foreach (string name in new[] { "pnj2k_capi", "pnj2k" })
                    if (NativeLibrary.TryLoad(name, asm, DllImportSearchPath.AssemblyDirectory | DllImportSearchPath.SafeDirectories, out handle) ||
                        NativeLibrary.TryLoad(name, out handle))
                        break;
            }
            if (handle == IntPtr.Zero)
            {
                description = $"no pnj2k library found ({tried})";
                return false;
            }

            if (!NativeLibrary.TryGetExport(handle, "pnj2k_abi_version", out IntPtr abiFn) ||
                !NativeLibrary.TryGetExport(handle, "pnj2k_version", out IntPtr versionFn))
            {
                NativeLibrary.Free(handle);
                description = $"{tried} is not a pnj2k library";
                return false;
            }
            uint abi = ((delegate* unmanaged<uint>)abiFn)();
            if (abi != AbiVersion)
            {
                NativeLibrary.Free(handle);
                description = $"{tried} is pnj2k ABI {abi}, this build needs {AbiVersion}";
                return false;
            }

            try
            {
                NativeLibrary.SetDllImportResolver(typeof(Pnj2kNative).Assembly,
                    (name, _, _) => name == Lib ? s_handle : IntPtr.Zero);
            }
            catch (InvalidOperationException)
            {
                NativeLibrary.Free(handle);
                description = "another resolver already serves this assembly's native calls";
                return false;
            }
            s_handle = handle;
            s_bound = "pnj2k " + (Marshal.PtrToStringUTF8(((delegate* unmanaged<IntPtr>)versionFn)()) ?? "?");
            description = s_bound;
            return true;
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct DecodeParams
    {
        public nuint struct_size;
        public IntPtr parse, cancel;
        public uint reduce, first_component, component_count, format, flags, layers;
        public uint region_x, region_y, region_width, region_height, threads, reserved;
        public IntPtr pool;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct Image
    {
        public nuint struct_size;
        public byte* pixels;
        public nuint size, stride;
        public uint width, height, format, reserved;
        public IntPtr release, release_user;
        public nuint capacity;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct Plane
    {
        public nuint struct_size;
        public void* samples;
        public nuint stride;
        public uint width, height, x0, y0, precision, sample_type;
        public byte is_signed;
        public fixed byte reserved[7];
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct Source
    {
        public nuint struct_size;
        public byte* pixels;
        public nuint size, stride;
        public uint width, height, channels, bits;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct EncodeParams
    {
        public nuint struct_size;
        public IntPtr comment;
        public uint flags, content, weighting;
        public float pixels_per_degree;
        public uint resize_width, resize_height;
        public float rate, quality_cap;
        public uint preset, threads;
        public IntPtr codestream, jp2, pool;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct Buffer
    {
        public nuint struct_size;
        public byte* data;
        public nuint len, capacity;
        public IntPtr release, release_user;
    }

    [DllImport(Lib)] public static extern uint pnj2k_abi_version();
    [DllImport(Lib)] public static extern IntPtr pnj2k_version();
    [DllImport(Lib)] public static extern IntPtr pnj2k_status_message(uint status);

    [DllImport(Lib)] public static extern IntPtr pnj2k_decoder_new(IntPtr alloc);
    [DllImport(Lib)] public static extern void pnj2k_decoder_free(IntPtr dec);
    [DllImport(Lib)] public static extern IntPtr pnj2k_decoder_last_error(IntPtr dec);
    [DllImport(Lib)] public static extern uint pnj2k_decode(IntPtr dec, byte* data, nuint len, DecodeParams* p, Image* img);
    [DllImport(Lib)] public static extern void pnj2k_image_free(Image* img);
    [DllImport(Lib)] public static extern uint pnj2k_decode_planes(IntPtr dec, byte* data, nuint len, DecodeParams* p, IntPtr* planes);
    [DllImport(Lib)] public static extern nuint pnj2k_planes_count(IntPtr planes);
    [DllImport(Lib)] public static extern uint pnj2k_planes_get(IntPtr planes, nuint index, Plane* plane);
    [DllImport(Lib)] public static extern void pnj2k_planes_free(IntPtr planes);

    [DllImport(Lib)] public static extern IntPtr pnj2k_encoder_new(IntPtr alloc);
    [DllImport(Lib)] public static extern void pnj2k_encoder_free(IntPtr enc);
    [DllImport(Lib)] public static extern IntPtr pnj2k_encoder_last_error(IntPtr enc);
    [DllImport(Lib)] public static extern uint pnj2k_encode(IntPtr enc, Source* src, EncodeParams* p, Buffer* buf);
    [DllImport(Lib)] public static extern void pnj2k_buffer_free(Buffer* buf);
}
