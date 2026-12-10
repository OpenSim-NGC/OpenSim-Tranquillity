/*
 * Copyright (c) 2026 Legion Builds
 *
 * This Source Code Form is subject to the terms of the Mozilla Public
 * License, v. 2.0. If a copy of the MPL was not distributed with this
 * file, You can obtain one at https://mozilla.org/MPL/2.0/.
 */

using Nini.Config;
using OpenSim.Data;
using OpenSim.Framework;
using OpenSim.Framework.Console;
using OpenSim.Framework.TrustedHypergrid;
using OpenSim.Services.HypergridService;
using Xunit;

namespace OpenSim.TrustedHypergrid.Tests;

/// <summary>
/// "hgtrust open &lt;uri&gt; [reason]": sets a row's tier to Open without deleting it, so a grid that was blocked or
/// trusted can be returned to the default without losing its row, its key or its aliases.
/// </summary>
public class OpenConsoleTests : IDisposable
{
    private readonly List<string> m_tempFiles = new();
    private static readonly DateTime T0 = new(2026, 9, 1, 12, 0, 0, DateTimeKind.Utc);

    static OpenConsoleTests()
    {
        if (Util.IsWindows())
            Util.LoadArchSpecificWindowsDll("sqlite3.dll");
    }

    public void Dispose()
    {
        foreach (string f in m_tempFiles)
        {
            try { if (File.Exists(f)) File.Delete(f); } catch { /* best effort */ }
        }
    }

    private (NoWriteRaceTests.Registry Reg, CommandConsole Console) NewRegistryWithConsole()
    {
        string db = Path.Combine(Path.GetTempPath(), "thg-open-" + Guid.NewGuid().ToString("N") + ".db");
        m_tempFiles.Add(db);
        IniConfigSource cfg = new();
        IConfig dbs = cfg.AddConfig("DatabaseService");
        dbs.Set("StorageProvider", Path.Combine(AppContext.BaseDirectory, "OpenSim.Data.SQLite.dll"));
        dbs.Set("ConnectionString", "URI=file:" + db + ",version=3");
        cfg.AddConfig(TrustedHypergridRuntime.ConfigSection).Set("Enabled", "true");
        NoWriteRaceTests.Registry reg = new(cfg);
        CommandConsole console = new("test");
        reg.RegisterCommands(console.Commands);
        return (reg, console);
    }

    private static string NewUri() => $"http://grid-{Guid.NewGuid():N}.example:8002/";

    private static byte[] Contact(TrustedGridRegistryService reg, string uri, DateTime when)
    {
        byte[] key = new byte[32];
        Random.Shared.NextBytes(key);
        reg.RecordPresentedKey(uri, key, HGSignatureEnvelope.Sha256Hex(key), when);
        return key;
    }

    [Fact]
    public void Open_OnABlockedRow_SetsTierOpen_AndKeepsTheRow()
    {
        var (reg, console) = NewRegistryWithConsole();
        string uri = NewUri();
        byte[] key = Contact(reg, uri, T0);
        reg.Block(uri);

        console.RunCommand("hgtrust open " + uri);

        TrustedGridData row = reg.Find(uri);
        Assert.NotNull(row);
        Assert.Equal((int)TrustTier.Open, row.Tier);
        Assert.Equal(HGSignatureEnvelope.Sha256Hex(key), row.KeyFingerprint);
        Assert.Contains(uri, reg.ConsoleOutput.Last());
    }

    [Fact]
    public void Open_OnATrustedRow_SetsTierOpen_AndKeepsTheRow()
    {
        var (reg, console) = NewRegistryWithConsole();
        string uri = NewUri();
        Contact(reg, uri, T0);
        reg.Approve(uri, "operator");

        console.RunCommand("hgtrust open " + uri);

        TrustedGridData row = reg.Find(uri);
        Assert.NotNull(row);
        Assert.Equal((int)TrustTier.Open, row.Tier);
    }

    [Fact]
    public void Open_WithAReason_StoresItInNotes()
    {
        var (reg, console) = NewRegistryWithConsole();
        string uri = NewUri();
        Contact(reg, uri, T0);
        reg.Block(uri);

        console.RunCommand("hgtrust open " + uri + " reviewed after the key rotation");

        Assert.Equal("reviewed after the key rotation", reg.Find(uri).Notes);
    }

    [Fact]
    public void Open_WithNoReason_LeavesTheNotesAlone()
    {
        var (reg, console) = NewRegistryWithConsole();
        string uri = NewUri();
        Contact(reg, uri, T0);
        reg.Block(uri);
        console.RunCommand("hgtrust open " + uri + " first reason");

        reg.Block(uri);
        console.RunCommand("hgtrust open " + uri);

        Assert.Equal("first reason", reg.Find(uri).Notes);
    }

    [Fact]
    public void Open_OnAKeyChangedRow_KeepsTheKeyChangedFlag()
    {
        var (reg, console) = NewRegistryWithConsole();
        string uri = NewUri();
        Contact(reg, uri, T0);
        Contact(reg, uri, T0.AddMinutes(1));                 // a different key under the same URI
        reg.Block(uri);
        Assert.Equal((int)TrustState.KeyChangedPendingReapproval, reg.Find(uri).State);

        console.RunCommand("hgtrust open " + uri);

        TrustedGridData row = reg.Find(uri);
        Assert.Equal((int)TrustTier.Open, row.Tier);
        Assert.Equal((int)TrustState.KeyChangedPendingReapproval, row.State);
    }

    [Fact]
    public void Open_OnAnUnknownUri_ChangesNothing_AndSaysSo()
    {
        var (reg, console) = NewRegistryWithConsole();
        string known = NewUri(), unknown = NewUri();
        Contact(reg, known, T0);
        reg.Block(known);

        console.RunCommand("hgtrust open " + unknown);

        Assert.Equal((int)TrustTier.Blocked, reg.Find(known).Tier);
        Assert.Null(reg.Find(unknown));
        Assert.Contains("No registry entry matches " + unknown, reg.ConsoleOutput);
    }

    [Theory]
    [InlineData("hgtrust open pending")]
    [InlineData("hgtrust open p")]
    [InlineData("hgtrust open pend")]
    public void OpenWithAWordThatIsNotARegisteredUri_ChangesNoRow(string command)
    {
        var (reg, console) = NewRegistryWithConsole();
        string a = NewUri(), b = NewUri();
        Contact(reg, a, T0);
        Contact(reg, b, T0);
        reg.Block(a);
        reg.Block(b);

        console.RunCommand(command);

        Assert.Equal((int)TrustTier.Blocked, reg.Find(a).Tier);
        Assert.Equal((int)TrustTier.Blocked, reg.Find(b).Tier);
        Assert.Equal(2, reg.List().Length);
    }

    [Fact]
    public void OpenWithNoArgument_PrintsUsage_AndChangesNothing()
    {
        var (reg, console) = NewRegistryWithConsole();
        string uri = NewUri();
        Contact(reg, uri, T0);
        reg.Block(uri);

        console.RunCommand("hgtrust open");

        Assert.Equal((int)TrustTier.Blocked, reg.Find(uri).Tier);
        Assert.StartsWith("Usage: hgtrust open", reg.ConsoleOutput.Single());
    }
}
