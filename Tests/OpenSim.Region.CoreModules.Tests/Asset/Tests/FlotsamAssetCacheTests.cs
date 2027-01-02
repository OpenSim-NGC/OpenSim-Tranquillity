/*
 * Copyright (c) Contributors, http://opensimulator.org/
 * See CONTRIBUTORS.TXT for a full list of copyright holders.
 *
 * Redistribution and use in source and binary forms, with or without
 * modification, are permitted provided that the following conditions are met:
 *     * Redistributions of source code must retain the above copyright
 *       notice, this list of conditions and the following disclaimer.
 *     * Redistributions in binary form must reproduce the above copyright
 *       notice, this list of conditions and the following disclaimer in the
 *       documentation and/or other materials provided with the distribution.
 *     * Neither the name of the OpenSimulator Project nor the
 *       names of its contributors may be used to endorse or promote products
 *       derived from this software without specific prior written permission.
 *
 * THIS SOFTWARE IS PROVIDED BY THE DEVELOPERS ``AS IS'' AND ANY
 * EXPRESS OR IMPLIED WARRANTIES, INCLUDING, BUT NOT LIMITED TO, THE IMPLIED
 * WARRANTIES OF MERCHANTABILITY AND FITNESS FOR A PARTICULAR PURPOSE ARE
 * DISCLAIMED. IN NO EVENT SHALL THE CONTRIBUTORS BE LIABLE FOR ANY
 * DIRECT, INDIRECT, INCIDENTAL, SPECIAL, EXEMPLARY, OR CONSEQUENTIAL DAMAGES
 * (INCLUDING, BUT NOT LIMITED TO, PROCUREMENT OF SUBSTITUTE GOODS OR SERVICES;
 * LOSS OF USE, DATA, OR PROFITS; OR BUSINESS INTERRUPTION) HOWEVER CAUSED AND
 * ON ANY THEORY OF LIABILITY, WHETHER IN CONTRACT, STRICT LIABILITY, OR TORT
 * (INCLUDING NEGLIGENCE OR OTHERWISE) ARISING IN ANY WAY OUT OF THE USE OF THIS
 * SOFTWARE, EVEN IF ADVISED OF THE POSSIBILITY OF SUCH DAMAGE.
 */

using System.Xml.Serialization;
using Nini.Config;
using OpenMetaverse;
using OpenSim.Framework;
using OpenSim.Framework.Console;
using OpenSim.Tests.Common;
using Xunit;

namespace OpenSim.Region.CoreModules.Asset.Tests;

/// <summary>
/// At the moment we're only test the in-memory part of the FlotsamAssetCache.  This is a considerable weakness.
/// </summary>
public class FlotsamAssetCacheTests : OpenSimTestCase
{
    protected TestScene m_scene = null!;
    protected FlotsamAssetCache m_cache = null!;

    public override void SetUp()
    {
        base.SetUp();

        IConfigSource config = new IniConfigSource();

        config.AddConfig("Modules");
        config.Configs["Modules"].Set("AssetCaching", "FlotsamAssetCache");
        config.AddConfig("AssetCache");
        config.Configs["AssetCache"].Set("FileCacheEnabled", "false");
        config.Configs["AssetCache"].Set("MemoryCacheEnabled", "true");

        m_cache = new FlotsamAssetCache();
        m_scene = new SceneHelpers().SetupScene();
        SceneHelpers.SetupSceneModules(m_scene, config, m_cache);
    }

    [Fact]
    public void TestCacheAsset()
    {
        TestHelpers.InMethod();
//            TestHelpers.EnableLogging();

        AssetBase asset = AssetHelpers.CreateNotecardAsset();
        asset.ID = TestHelpers.ParseTail(0x1).ToString();

        // Check we don't get anything before the asset is put in the cache
        AssetBase? retrievedAsset = m_cache.Get(asset.ID.ToString());
        Assert.Null(retrievedAsset);

        m_cache.Store(asset);

        // Check that asset is now in cache
        retrievedAsset = m_cache.Get(asset.ID.ToString());
        Assert.NotNull(retrievedAsset);
        Assert.Equal(asset.ID, retrievedAsset!.ID);
    }

    [Fact]
    public void TestExpireAsset()
    {
        TestHelpers.InMethod();
//            TestHelpers.EnableLogging();

        AssetBase asset = AssetHelpers.CreateNotecardAsset();
        asset.ID = TestHelpers.ParseTail(0x2).ToString();

        m_cache.Store(asset);

        m_cache.Expire(asset.ID);

        AssetBase? retrievedAsset = m_cache.Get(asset.ID.ToString());
        Assert.Null(retrievedAsset);
    }

    [Fact]
    public void TestClearCache()
    {
        TestHelpers.InMethod();
//            TestHelpers.EnableLogging();

        AssetBase asset = AssetHelpers.CreateNotecardAsset();
        asset.ID = TestHelpers.ParseTail(0x2).ToString();

        m_cache.Store(asset);

        m_cache.Clear();

        AssetBase? retrievedAsset = m_cache.Get(asset.ID.ToString());
        Assert.Null(retrievedAsset);
    }
}


/// <summary>
/// The file part of the cache, run against a folder of its own. The background passes are called directly, with
/// their pauses switched off; no scene is loaded, so no timer or pass starts by itself.
/// </summary>
public class FlotsamAssetCacheFileTests : OpenSimTestCase
{
    private static readonly byte[] BinaryFormatterHeader = { 0, 1, 0, 0, 0, 0xFF, 0xFF, 0xFF, 0xFF, 1, 0, 0, 0, 0, 0, 0, 0 };
    private static readonly XmlSerializer Serializer = new(typeof(AssetBase));

    private readonly string m_root = Path.Combine(Path.GetTempPath(), "flotsam-cache-test-" + Guid.NewGuid().ToString("N"));

    public FlotsamAssetCacheFileTests()
    {
        // The module registers its console commands when it is initialised.
        MainConsole.Instance ??= new MockConsole();
        Directory.CreateDirectory(m_root);
    }

    public override void Dispose()
    {
        try
        {
            Directory.Delete(m_root, true);
        }
        catch (IOException) { }
        base.Dispose();
    }

    private FlotsamAssetCache CreateCache(double? maxSizeMB = null, bool memory = false)
    {
        IConfigSource config = new IniConfigSource();
        config.AddConfig("Modules").Set("AssetCaching", "FlotsamAssetCache");
        IConfig assetConfig = config.AddConfig("AssetCache");
        assetConfig.Set("FileCacheEnabled", "true");
        assetConfig.Set("CacheDirectory", m_root);
        assetConfig.Set("FileCleanupTimer", "0");
        if (memory)
            assetConfig.Set("MemoryCacheEnabled", "true");
        if (maxSizeMB.HasValue)
            assetConfig.Set("MaxFileCacheSizeMB", maxSizeMB.Value.ToString(System.Globalization.CultureInfo.InvariantCulture));

        FlotsamAssetCache cache = new();
        cache.Initialise(config);
        cache.PassThrottleMs = 0;
        return cache;
    }

    private static string NewId() => Guid.NewGuid().ToString();

    /// <summary>A file as an older build wrote it: in a tier folder of the cache folder itself.</summary>
    private string WriteLegacyFile(string id, int length = 200, string? tier = null)
    {
        byte[] content = new byte[length];
        BinaryFormatterHeader.CopyTo(content, 0);
        return WriteRaw(Path.Combine(m_root, tier ?? id.Substring(0, 3), id), content);
    }

    private static string WriteRaw(string path, byte[] content)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, content);
        return path;
    }

    /// <summary>A file as the current build writes it, in the format2 folder.</summary>
    private string WriteCurrentFile(string id, int dataLength = 1000, bool local = false, bool temporary = false, DateTime? used = null)
    {
        AssetBase asset = new(id, "test asset", (sbyte)AssetType.Texture, UUID.Zero.ToString())
        {
            Data = new byte[dataLength],
            Local = local,
            Temporary = temporary
        };
        string path = Path.Combine(m_root, "format2", id.Substring(0, 3), id);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        using (FileStream fs = File.Create(path))
            Serializer.Serialize(fs, asset);
        if (used.HasValue)
        {
            File.SetLastWriteTimeUtc(path, used.Value);
            File.SetLastAccessTimeUtc(path, used.Value);
        }
        return path;
    }

    [Fact]
    public void RemoveLegacyFiles_BinaryFormatterFiles_AreRemovedWithTheirEmptiedFolders()
    {
        string idA = NewId(), idB = NewId();
        string a = WriteLegacyFile(idA, 300);
        string b = WriteLegacyFile(idB, 500);
        FlotsamAssetCache cache = CreateCache();

        (int files, long bytes) = cache.RemoveLegacyFiles();

        Assert.Equal(2, files);
        Assert.Equal(800, bytes);
        Assert.False(File.Exists(a));
        Assert.False(File.Exists(b));
        Assert.False(Directory.Exists(Path.GetDirectoryName(a)));
        Assert.False(Directory.Exists(Path.GetDirectoryName(b)));
    }

    [Fact]
    public void RemoveLegacyFiles_FilesThatAreNotOldFormatCacheFiles_AreKept()
    {
        string id = NewId();
        // Same folder as a file that goes, so the folder has to stay too.
        string removable = WriteLegacyFile(id, 100, "abc");
        string idWithoutHeader = NewId();
        string noHeader = WriteRaw(Path.Combine(m_root, "abc", idWithoutHeader), new byte[200]);
        string xmlLookAlike = WriteRaw(Path.Combine(m_root, "abc", NewId()), System.Text.Encoding.UTF8.GetBytes("<?xml version=\"1.0\"?><AssetBase />"));
        byte[] shortHeader = new byte[BinaryFormatterHeader.Length - 1];
        Array.Copy(BinaryFormatterHeader, shortHeader, shortHeader.Length);
        string truncated = WriteRaw(Path.Combine(m_root, "abc", NewId()), shortHeader);
        string notAnId = WriteLegacyFile("notes.txt", 100, "abc");
        string statusFile = WriteRaw(Path.Combine(m_root, "RegionStatus_" + NewId() + ".fac"), BinaryFormatterHeader);
        string outsideTierFolder = WriteLegacyFile(NewId(), 100, "backups");
        FlotsamAssetCache cache = CreateCache();

        (int files, _) = cache.RemoveLegacyFiles();

        Assert.Equal(1, files);
        Assert.False(File.Exists(removable));
        Assert.True(File.Exists(noHeader));
        Assert.True(File.Exists(xmlLookAlike));
        Assert.True(File.Exists(truncated));
        Assert.True(File.Exists(notAnId));
        Assert.True(File.Exists(statusFile));
        Assert.True(File.Exists(outsideTierFolder));
        Assert.True(Directory.Exists(Path.Combine(m_root, "abc")));
    }

    [Fact]
    public void RemoveLegacyFiles_Format2Folder_IsNotTouched()
    {
        string current = WriteCurrentFile(NewId());
        // Even a file there that looks like an old one stays: the pass does not enter format2.
        string idInFormat2 = NewId();
        string lookAlike = WriteRaw(Path.Combine(m_root, "format2", idInFormat2.Substring(0, 3), idInFormat2), BinaryFormatterHeader);
        string legacy = WriteLegacyFile(NewId());
        FlotsamAssetCache cache = CreateCache();

        (int files, _) = cache.RemoveLegacyFiles();

        Assert.Equal(1, files);
        Assert.False(File.Exists(legacy));
        Assert.True(File.Exists(current));
        Assert.True(File.Exists(lookAlike));
    }

    [Fact]
    public void RemoveLegacyFiles_TwoCachesOnOneFolder_BothFinishAndTheFilesGoOnce()
    {
        List<string> paths = new();
        for (int i = 0; i < 60; ++i)
            paths.Add(WriteLegacyFile(NewId(), 100));
        FlotsamAssetCache first = CreateCache();
        FlotsamAssetCache second = CreateCache();
        (int Files, long Bytes) r1 = default, r2 = default;

        Exception? error = null;
        try
        {
            System.Threading.Tasks.Parallel.Invoke(
                () => r1 = first.RemoveLegacyFiles(),
                () => r2 = second.RemoveLegacyFiles());
        }
        catch (Exception e)
        {
            error = e;
        }

        Assert.Null(error);
        Assert.All(paths, p => Assert.False(File.Exists(p)));
        // A file the other one got to first is not counted twice by a pass that sees it gone.
        Assert.InRange(r1.Files + r2.Files, 60, 120);
        Assert.Empty(Directory.GetDirectories(m_root));
    }

    [Fact]
    public void RunStartPass_OldFormatFiles_AreAllLeft()
    {
        List<string> paths = new() { WriteLegacyFile(NewId(), 300), WriteLegacyFile(NewId(), 500), WriteLegacyFile(NewId(), 700) };
        FlotsamAssetCache cache = CreateCache();

        (int files, _) = cache.RunStartPass();

        // It stops at the first one it finds: one is enough to say the folder holds some.
        Assert.Equal(1, files);
        Assert.All(paths, p => Assert.True(File.Exists(p)));
    }

    [Fact]
    public void RemoveLegacyFiles_Count_RemovesNothingAndGivesWhatRemovingThenRemoves()
    {
        List<string> paths = new() { WriteLegacyFile(NewId(), 300), WriteLegacyFile(NewId(), 500) };
        FlotsamAssetCache cache = CreateCache();

        (int Files, long Bytes) counted = cache.RemoveLegacyFiles(FlotsamAssetCache.LegacyPass.Count);

        Assert.All(paths, p => Assert.True(File.Exists(p)));
        Assert.Equal((2, 800L), counted);
        Assert.Equal(counted, cache.RemoveLegacyFiles(FlotsamAssetCache.LegacyPass.Remove));
        Assert.All(paths, p => Assert.False(File.Exists(p)));
    }

    private static long SizeOf(IEnumerable<string> paths) => paths.Where(File.Exists).Sum(p => new FileInfo(p).Length);

    /// <summary>Writes count files of about the same size; the first is the least recently used.</summary>
    private List<string> WriteCurrentFilesOldestFirst(int count, bool local = false, bool temporary = false)
    {
        List<string> paths = new();
        DateTime start = DateTime.UtcNow.AddDays(-10);
        for (int i = 0; i < count; ++i)
            paths.Add(WriteCurrentFile(NewId(), 2000, local, temporary, start.AddHours(i)));
        return paths;
    }

    private static double MegabytesFor(long bytes) => bytes / 1048576.0;

    [Fact]
    public void TryReadListedSize_FileThatIsThere_GivesItsSize()
    {
        string path = WriteRaw(Path.Combine(m_root, "abc", NewId()), new byte[300]);

        Assert.True(FlotsamAssetCache.TryReadListedSize(new FileInfo(path), out long length));

        Assert.Equal(300, length);
    }

    // Linux lists names without sizes, so a file can go away between the listing and the reading of its size.
    [Fact]
    public void TryReadListedSize_FileThatWentAwayAfterItWasListed_IsSkipped()
    {
        FileInfo gone = new(Path.Combine(m_root, "abc", NewId()));

        Assert.False(FlotsamAssetCache.TryReadListedSize(gone, out long length));

        Assert.Equal(0, length);
    }

    [Fact]
    public void TrimToSizeLimit_OverTheLimit_RemovesLeastRecentlyUsedUntilBelowNinetyPercent()
    {
        List<string> paths = WriteCurrentFilesOldestFirst(20);
        long total = SizeOf(paths);
        long fileSize = total / 20;
        // The limit is 80% of what is there, so the target is 72% of it.
        double limitMB = MegabytesFor(total) * 0.8;
        long limit = (long)(limitMB * 1048576);
        FlotsamAssetCache cache = CreateCache(limitMB);

        (int files, long bytes) = cache.TrimToSizeLimit();

        long left = SizeOf(paths);
        Assert.True(left <= limit * 0.9, $"{left} bytes left, over the 90% line of {limit}");
        Assert.True(left > limit * 0.9 - fileSize, "more was removed than needed");
        Assert.Equal(total - left, bytes);
        Assert.Equal(paths.Count(p => !File.Exists(p)), files);
        // What went is the oldest run: no file is gone while an older one stays.
        int firstKept = paths.FindIndex(File.Exists);
        Assert.True(firstKept > 0);
        Assert.All(paths.Skip(firstKept), p => Assert.True(File.Exists(p)));
    }

    // The next two tests serve the file from the memory cache. That path reads nothing from the disk, so
    // whatever the file system itself records on a read cannot change the result: only the cache's own
    // recording can.
    private (FlotsamAssetCache Cache, string Used, string Other, AssetBase Held) PrepareMemoryServedFile(double? limitMB, DateTime usedWritten, DateTime otherWritten)
    {
        string used = WriteCurrentFile(NewId(), 2000, used: usedWritten);
        string other = WriteCurrentFile(NewId(), 2000, used: otherWritten);
        FlotsamAssetCache cache = CreateCache(limitMB is null ? null : MegabytesFor(SizeOf(new[] { used, other })) * limitMB, memory: true);
        // The first read comes from the disk and fills the memory cache; then the file is set back to its old times
        // and the throttle on recording is cleared, so what the second read does is all that shows.
        AssetBase held = cache.Get(Path.GetFileName(used))!;
        Assert.NotNull(held);
        File.SetLastWriteTimeUtc(used, usedWritten);
        File.SetLastAccessTimeUtc(used, usedWritten);
        File.SetLastWriteTimeUtc(other, otherWritten);
        File.SetLastAccessTimeUtc(other, otherWritten);
        FlotsamAssetCache.ResetFileUseThrottle();
        return (cache, used, other, held);
    }

    [Fact]
    public void TrimToSizeLimit_FileWrittenEarlierButReadRecently_SurvivesOverFileWrittenLater()
    {
        DateTime now = DateTime.UtcNow;
        // The limit is 90% of what is there, so one of the two files has to go.
        (FlotsamAssetCache cache, string readRecently, string writtenLater, AssetBase held) =
            PrepareMemoryServedFile(0.9, now.AddDays(-10), now.AddDays(-5));

        Assert.NotNull(cache.Get(Path.GetFileName(readRecently)));
        (int files, _) = cache.TrimToSizeLimit();

        Assert.Equal(1, files);
        Assert.True(File.Exists(readRecently), "the file that was read recently was removed");
        Assert.False(File.Exists(writtenLater), "the file nobody read since it was written stayed");
        GC.KeepAlive(held);
    }

    [Fact]
    public void Get_NoLimitAndNoUpdateSetting_DoesNotChangeTheAccessTime()
    {
        DateTime old = DateTime.UtcNow.AddDays(-10);
        (FlotsamAssetCache cache, string path, _, AssetBase held) = PrepareMemoryServedFile(null, old, old);

        Assert.NotNull(cache.Get(Path.GetFileName(path)));

        Assert.True(File.GetLastAccessTimeUtc(path) < old.AddMinutes(1), "a read changed the access time with no limit set");
        GC.KeepAlive(held);
    }

    [Fact]
    public void TrimToSizeLimit_LocalAndTemporaryAssets_Survive()
    {
        string oldestLocal = WriteCurrentFile(NewId(), 2000, local: true, used: DateTime.UtcNow.AddDays(-30));
        string oldestTemporary = WriteCurrentFile(NewId(), 2000, temporary: true, used: DateTime.UtcNow.AddDays(-29));
        List<string> ordinary = WriteCurrentFilesOldestFirst(10);
        string garbage = WriteRaw(Path.Combine(m_root, "format2", "abc", NewId()), new byte[] { 1, 2, 3, 4 });
        File.SetLastWriteTimeUtc(garbage, DateTime.UtcNow.AddDays(-28));
        File.SetLastAccessTimeUtc(garbage, DateTime.UtcNow.AddDays(-28));
        // A limit so low that every file would have to go.
        FlotsamAssetCache cache = CreateCache(0.00001);

        (int files, _) = cache.TrimToSizeLimit();

        Assert.Equal(10, files);
        Assert.All(ordinary, p => Assert.False(File.Exists(p)));
        Assert.True(File.Exists(oldestLocal));
        Assert.True(File.Exists(oldestTemporary));
        // A file that cannot be read to tell is kept as well.
        Assert.True(File.Exists(garbage));
    }

    [Fact]
    public void TrimToSizeLimit_NoLimit_RemovesNothing()
    {
        List<string> paths = WriteCurrentFilesOldestFirst(10);
        FlotsamAssetCache cache = CreateCache();

        (int files, long bytes) = cache.TrimToSizeLimit();

        Assert.Equal(0, files);
        Assert.Equal(0, bytes);
        Assert.All(paths, p => Assert.True(File.Exists(p)));
    }

    [Fact]
    public void TrimToSizeLimit_UnderTheLimit_RemovesNothing()
    {
        List<string> paths = WriteCurrentFilesOldestFirst(10);
        FlotsamAssetCache cache = CreateCache(MegabytesFor(SizeOf(paths)) * 2);

        (int files, _) = cache.TrimToSizeLimit();

        Assert.Equal(0, files);
        Assert.All(paths, p => Assert.True(File.Exists(p)));
    }

    [Fact]
    public void TrimToSizeLimit_TwoCachesOnOneFolder_BothFinishAndTheLimitHolds()
    {
        List<string> paths = WriteCurrentFilesOldestFirst(60);
        long total = SizeOf(paths);
        double limitMB = MegabytesFor(total) * 0.5;
        FlotsamAssetCache first = CreateCache(limitMB);
        FlotsamAssetCache second = CreateCache(limitMB);

        Exception? error = null;
        try
        {
            System.Threading.Tasks.Parallel.Invoke(
                () => first.TrimToSizeLimit(),
                () => second.TrimToSizeLimit());
        }
        catch (Exception e)
        {
            error = e;
        }

        Assert.Null(error);
        Assert.True(SizeOf(paths) <= limitMB * 1048576 * 0.9);
        Assert.True(File.Exists(paths[^1]));
    }
}
