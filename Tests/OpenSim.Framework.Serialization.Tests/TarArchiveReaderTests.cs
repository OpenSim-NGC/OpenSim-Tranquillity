/* Copyright (c) 2026 OpenSim contributors
 *
 * This Source Code Form is subject to the terms of the Mozilla Public
 * License, v. 2.0. If a copy of the MPL was not distributed with this
 * file, You can obtain one at https://mozilla.org/MPL/2.0/.
 */

using System.Formats.Tar;
using System.Text;
using Xunit;

namespace OpenSim.Framework.Serialization.Tests;

/// <summary>
/// Archives written by other tools (bsdtar, Python, Go, .NET) keep a path longer than 100 characters in a pax extended
/// header, or in the ustar prefix field. The reader knew only GNU long names, so such paths were cut to their last 100
/// characters, or to the start of the path without its folder, and IAR items landed in the wrong folders.
/// </summary>
public class TarArchiveReaderTests
{
    private static readonly string LongPath =
        "inventory/RF Root__6b1f1a51-3c46-4b6e-9a27-0f3b1c2d4e5f/Level One__0d1e2f3a-4b5c-4d6e-8f70-81a2b3c4d5e6/"
        + "a note__9e8d7c6b-5a49-4382-a716-f5e4d3c2b1a0.xml";

    private static byte[] Write(TarEntryFormat format, params (string Path, string Content)[] files)
    {
        var output = new MemoryStream();
        using (var writer = new TarWriter(output, format, leaveOpen: true))
        {
            foreach (var (path, content) in files)
            {
                TarEntry entry = format switch
                {
                    TarEntryFormat.Pax => new PaxTarEntry(TarEntryType.RegularFile, path),
                    TarEntryFormat.Ustar => new UstarTarEntry(TarEntryType.RegularFile, path),
                    TarEntryFormat.Gnu => new GnuTarEntry(TarEntryType.RegularFile, path),
                    _ => new V7TarEntry(TarEntryType.V7RegularFile, path),
                };
                entry.DataStream = new MemoryStream(Encoding.UTF8.GetBytes(content));
                writer.WriteEntry(entry);
            }
        }
        return output.ToArray();
    }

    private static List<(string Path, TarArchiveReader.TarEntryType Type, string Content)> ReadAll(byte[] archive)
    {
        var reader = new TarArchiveReader(new MemoryStream(archive));
        var entries = new List<(string, TarArchiveReader.TarEntryType, string)>();
        byte[] data;
        while ((data = reader.ReadEntry(out string path, out TarArchiveReader.TarEntryType type)) != null)
            entries.Add((path, type, Encoding.UTF8.GetString(data)));
        return entries;
    }

    [Theory]
    [InlineData(TarEntryFormat.Pax)]
    [InlineData(TarEntryFormat.Ustar)]
    [InlineData(TarEntryFormat.Gnu)]
    public void ReadEntry_PathLongerThan100_IsReadWhole(TarEntryFormat format)
    {
        Assert.True(LongPath.Length > 100);
        byte[] archive = Write(format, (LongPath, "first"), ("archive.xml", "second"));

        var entries = ReadAll(archive);

        Assert.Equal(2, entries.Count);
        Assert.Equal((LongPath, TarArchiveReader.TarEntryType.TYPE_NORMAL_FILE, "first"), entries[0]);
        Assert.Equal(("archive.xml", TarArchiveReader.TarEntryType.TYPE_NORMAL_FILE, "second"), entries[1]);
    }

    [Fact]
    public void ReadEntry_PaxPathWithNonAsciiName_IsReadAsUtf8()
    {
        string path = "inventory/Café ☕ folder__6b1f1a51-3c46-4b6e-9a27-0f3b1c2d4e5f/x.xml";
        byte[] archive = Write(TarEntryFormat.Pax, (path, "data"));

        Assert.Equal(path, Assert.Single(ReadAll(archive)).Path);
    }

    [Fact]
    public void ReadEntry_PaxGlobalHeader_IsNotAnEntry()
    {
        var output = new MemoryStream();
        using (var writer = new TarWriter(output, TarEntryFormat.Pax, leaveOpen: true))
        {
            writer.WriteEntry(new PaxGlobalExtendedAttributesTarEntry(new Dictionary<string, string> { ["comment"] = "made elsewhere" }));
            var entry = new PaxTarEntry(TarEntryType.RegularFile, "archive.xml")
            {
                DataStream = new MemoryStream(Encoding.UTF8.GetBytes("control")),
            };
            writer.WriteEntry(entry);
        }

        var entries = ReadAll(output.ToArray());

        Assert.Equal(("archive.xml", TarArchiveReader.TarEntryType.TYPE_NORMAL_FILE, "control"), Assert.Single(entries));
    }

    [Fact]
    public void ReadEntry_ArchiveWrittenByTarArchiveWriter_ReadsBack()
    {
        var output = new MemoryStream();
        var writer = new TarArchiveWriter(output);
        writer.WriteDir("inventory/RF Root__6b1f1a51-3c46-4b6e-9a27-0f3b1c2d4e5f");
        writer.WriteFile(LongPath, "first");
        writer.WriteFile("archive.xml", "second");
        writer.Close();

        var entries = ReadAll(output.ToArray());

        Assert.Equal(3, entries.Count);
        Assert.Equal(TarArchiveReader.TarEntryType.TYPE_DIRECTORY, entries[0].Type);
        Assert.Equal((LongPath, TarArchiveReader.TarEntryType.TYPE_NORMAL_FILE, "first"), entries[1]);
        Assert.Equal(("archive.xml", TarArchiveReader.TarEntryType.TYPE_NORMAL_FILE, "second"), entries[2]);
    }

    [Theory]
    [InlineData("14 path=a/b/c\n", "a/b/c")]
    [InlineData("20 mtime=1700000000\n14 path=a/b/c\n", "a/b/c")]
    [InlineData("20 mtime=1700000000\n", null)]
    [InlineData("garbage", null)]
    public void ReadPaxPath_Records_FindsThePath(string records, string? expected)
    {
        Assert.Equal(expected, TarArchiveReader.ReadPaxPath(Encoding.UTF8.GetBytes(records)));
    }
}
