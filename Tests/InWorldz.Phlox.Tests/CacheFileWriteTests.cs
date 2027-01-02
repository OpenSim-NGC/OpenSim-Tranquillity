/* Copyright (c) 2026 Legion Builds
 *
 * This Source Code Form is subject to the terms of the Mozilla Public
 * License, v. 2.0. If a copy of the MPL was not distributed with this
 * file, You can obtain one at https://mozilla.org/MPL/2.0/.
 */

using InWorldz.Phlox.Glue;
using OpenMetaverse;
using Phlox.ScriptEngine;
using Xunit;

namespace InWorldz.Phlox.Tests;

/// <summary>
/// Several regions' engines share one bytecode folder, so one loader can open a cache file while another loader, or
/// its own compile thread, is writing it. A cache file must therefore appear complete or not at all.
/// Each test uses its own folder through a test seam (PhloxEngine.BytecodeCacheDir), so the class runs in parallel.
/// </summary>
public class CacheFileWriteTests
{
    private const int Loaders = 8;
    private const int Rounds = 40;

    private readonly ITestOutputHelper _out;
    public CacheFileWriteTests(ITestOutputHelper o) => _out = o;

    private static string NewFolder() => Path.Combine(AppContext.BaseDirectory, "ScriptEngines", "Phlox", "cache-write",
                                                      Environment.ProcessId + "-" + Guid.NewGuid().ToString("N"));

    private static void Remove(string root)
    {
        try { Directory.Delete(root, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    [Fact]
    public void LoadersReadingAndWritingOneScriptAtOnceNeverFail()
    {
        // Large enough that a write takes long enough to be seen half done.
        var source = new System.Text.StringBuilder("default { state_entry() {\n");
        for (int i = 0; i < 1500; i++) source.Append("llSay(0, \"line ").Append(i).Append("\");\n");
        source.Append("} }");
        var compiled = PhloxScriptLoader.CompileOnCompilerThread(
            new CompilerFrontend(new LogOutputListener(UUID.Zero), "."), source.ToString());
        Assert.NotNull(compiled);

        string root = NewFolder();
        var loaders = new PhloxScriptLoader[Loaders];
        int failedWrites = 0;
        var failedReads = new List<string>();
        try
        {
            for (int i = 0; i < Loaders; i++)
                loaders[i] = new PhloxScriptLoader(null, null, () => { }, new PhloxEngine { BytecodeCacheDir = root });

            for (int round = 0; round < Rounds; round++)
            {
                compiled.AssetId = UUID.Random();
                string path = loaders[0].GetCachePath(compiled.AssetId);
                using var go = new Barrier(Loaders);
                int writersLeft = Loaders / 2;
                var threads = Enumerable.Range(0, Loaders).Select(i => new Thread(() =>
                {
                    go.SignalAndWait();
                    if (i % 2 == 0)
                    {
                        if (!loaders[i].SaveToDiskCache(compiled)) Interlocked.Increment(ref failedWrites);
                        Interlocked.Decrement(ref writersLeft);
                        return;
                    }

                    // A reader: open the file as soon as it is there, and keep reading while anyone still writes.
                    while (!File.Exists(path) && Volatile.Read(ref writersLeft) > 0) Thread.SpinWait(20);
                    do
                    {
                        try
                        {
                            var ser = PhloxScriptLoader.ReadCacheFile(path);
                            if (ser?.ToCompiledScript() == null) lock (failedReads) failedReads.Add("empty script");
                        }
                        catch (Exception e) { lock (failedReads) failedReads.Add(e.GetType().Name + ": " + e.Message); }
                    }
                    while (Volatile.Read(ref writersLeft) > 0);
                }) { IsBackground = true }).ToList();
                threads.ForEach(t => t.Start());
                threads.ForEach(t => Assert.True(t.Join(TimeSpan.FromSeconds(30)), "a loader did not finish"));
            }

            _out.WriteLine($"{Rounds} rounds: failed writes={failedWrites} failed reads={failedReads.Count}");
            foreach (var f in failedReads.Take(3)) _out.WriteLine(f);
            Assert.Equal(0, failedWrites);
            Assert.Empty(failedReads);
            var left = Directory.GetFiles(root, "*", SearchOption.AllDirectories).Select(Path.GetFileName)
                                .Where(n => n != ".schema_version").ToList();
            Assert.Equal(Rounds, left.Count);
            Assert.All(left, n => Assert.EndsWith(".plx", n));
        }
        finally
        {
            foreach (var l in loaders) l?.Stop();
            Remove(root);
        }
    }

    [Fact]
    public void AWriteThatFailsLeavesNoFile()
    {
        string root = NewFolder();
        Directory.CreateDirectory(root);
        try
        {
            string path = Path.Combine(root, "script.plx");

            Assert.Throws<InvalidOperationException>(() => PhloxScriptLoader.WriteCacheFile(path, f =>
            {
                f.Write(new byte[8192], 0, 8192);
                f.Flush();
                throw new InvalidOperationException("the write fails part way");
            }));

            Assert.Empty(Directory.GetFiles(root));
        }
        finally { Remove(root); }
    }
}
