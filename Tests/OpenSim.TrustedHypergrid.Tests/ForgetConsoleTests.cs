/*
 * Copyright (c) 2026 Legion Builds
 *
 * This Source Code Form is subject to the terms of the
 * Mozilla Public License, v. 2.0. If a copy of the MPL was not distributed
 * with this file, You can obtain one at http://mozilla.org/MPL/2.0/.
 */

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Nini.Config;
using OpenSim.Framework;
using OpenSim.Framework.Console;
using OpenSim.Framework.TrustedHypergrid;
using OpenSim.Services.HypergridService;
using Xunit;

namespace OpenSim.TrustedHypergrid.Tests;

/// <summary>
/// The <c>hgtrust forget</c> console commands, run through the console's own command resolver so the test sees
/// the words the way a handler does after the console has completed abbreviations.
/// </summary>
public class ForgetConsoleTests : IDisposable
{
    private readonly List<string> m_tempFiles = new();
    private static readonly DateTime T0 = new(2026, 9, 1, 12, 0, 0, DateTimeKind.Utc);

    static ForgetConsoleTests()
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
        string db = Path.Combine(Path.GetTempPath(), "thg-forget-" + Guid.NewGuid().ToString("N") + ".db");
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

    private static void Contact(TrustedGridRegistryService reg, string uri)
    {
        byte[] key = new byte[32];
        Random.Shared.NextBytes(key);
        reg.RecordPresentedKey(uri, key, HGSignatureEnvelope.Sha256Hex(key), T0);
    }

    [Fact]
    public void ForgetPending_ReachesThePendingCommand_AndKeepsTrustedAndBlockedRows()
    {
        var (reg, console) = NewRegistryWithConsole();
        string pendingA = NewUri(), pendingB = NewUri(), trusted = NewUri(), blocked = NewUri();
        foreach (string u in new[] { pendingA, pendingB, trusted, blocked })
            Contact(reg, u);
        reg.Approve(trusted, "operator");
        reg.Block(blocked);

        console.RunCommand("hgtrust forget pending");

        Assert.Null(reg.Find(pendingA));
        Assert.Null(reg.Find(pendingB));
        Assert.NotNull(reg.Find(trusted));
        Assert.NotNull(reg.Find(blocked));
        Assert.Contains("Forgot 2 pending grids", reg.ConsoleOutput);
    }

    [Fact]
    public void ForgetUri_ReachesTheSingleUriCommand_AndRemovesOnlyThatRow()
    {
        var (reg, console) = NewRegistryWithConsole();
        string target = NewUri(), other = NewUri();
        Contact(reg, target);
        Contact(reg, other);

        console.RunCommand("hgtrust forget " + target);

        Assert.Null(reg.Find(target));
        Assert.NotNull(reg.Find(other));
        Assert.Contains("Forgotten " + target, reg.ConsoleOutput);
    }

    [Theory]
    [InlineData("hgtrust forget p")]
    [InlineData("hgtrust forget pe")]
    [InlineData("hgtrust forget pend")]
    [InlineData("hgtrust forget pendin")]
    public void ForgetWithAShortenedPending_DeletesNothing_AndPrintsUsage(string command)
    {
        var (reg, console) = NewRegistryWithConsole();
        string a = NewUri(), b = NewUri();
        Contact(reg, a);
        Contact(reg, b);

        console.RunCommand(command);

        Assert.NotNull(reg.Find(a));
        Assert.NotNull(reg.Find(b));
        Assert.Equal(2, reg.List().Length);
        Assert.Single(reg.ConsoleOutput);
        Assert.StartsWith("Usage: hgtrust forget", reg.ConsoleOutput[0]);
    }

    [Fact]
    public void ForgetWithNoArgument_PrintsUsage_AndDeletesNothing()
    {
        var (reg, console) = NewRegistryWithConsole();
        Contact(reg, NewUri());

        console.RunCommand("hgtrust forget");

        Assert.Single(reg.List());
        Assert.StartsWith("Usage: hgtrust forget", reg.ConsoleOutput.Single());
    }
}
