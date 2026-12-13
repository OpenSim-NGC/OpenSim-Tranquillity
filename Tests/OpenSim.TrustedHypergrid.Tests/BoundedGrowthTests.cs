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
using Microsoft.Extensions.Logging;
using Nini.Config;
using OpenSim.Data;
using OpenSim.Framework;
using OpenSim.Framework.TrustedHypergrid;
using OpenSim.Services.HypergridService;
using Xunit;

namespace OpenSim.TrustedHypergrid.Tests;

/// <summary>
/// What a remote caller can make us remember is bounded: the replay cache has a hard size cap, the registry stops
/// adding pending rows (and aliases) past a fixed number, and the first-contact log lines are rate limited. In every
/// case the request itself still proceeds; only the memory of it is limited.
/// </summary>
public class BoundedGrowthTests : IDisposable
{
    private readonly List<string> m_tempFiles = new();
    private readonly Capture m_capture = new();
    private readonly ILoggerFactory m_previous;
    private long m_ms = 5_000_000;

    private sealed class Capture : ILoggerFactory
    {
        public readonly List<(LogLevel Level, string Text)> Lines = new();
        public ILogger CreateLogger(string category) => new L(this);
        public void AddProvider(ILoggerProvider provider) { }
        public void Dispose() { }

        private sealed class L : ILogger
        {
            private readonly Capture m_c;
            public L(Capture c) => m_c = c;
            public IDisposable BeginScope<TState>(TState state) where TState : notnull => null;
            public bool IsEnabled(LogLevel logLevel) => true;
            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception exception,
                Func<TState, Exception, string> formatter)
            { lock (m_c.Lines) m_c.Lines.Add((logLevel, formatter(state, exception))); }
        }
    }

    static BoundedGrowthTests()
    {
        if (Util.IsWindows())
            Util.LoadArchSpecificWindowsDll("sqlite3.dll");
    }

    public BoundedGrowthTests()
    {
        m_previous = LoggerProvider.LoggerFactory;
        LoggerProvider.LoggerFactory = m_capture;
        RateLimitedLog.UseClockForTesting(() => m_ms);
    }

    public void Dispose()
    {
        RateLimitedLog.UseClockForTesting(null);
        LoggerProvider.LoggerFactory = m_previous;
        foreach (string f in m_tempFiles)
        {
            try { if (File.Exists(f)) File.Delete(f); } catch { /* best effort */ }
        }
    }

    private List<string> Lines(string contains)
    {
        lock (m_capture.Lines) return m_capture.Lines.Where(l => l.Text.Contains(contains)).Select(l => l.Text).ToList();
    }

    private NoWriteRaceTests.Registry NewRegistry()
    {
        string db = Path.Combine(Path.GetTempPath(), "thg-growth-" + Guid.NewGuid().ToString("N") + ".db");
        m_tempFiles.Add(db);
        IniConfigSource cfg = new();
        IConfig dbs = cfg.AddConfig("DatabaseService");
        dbs.Set("StorageProvider", Path.Combine(AppContext.BaseDirectory, "OpenSim.Data.SQLite.dll"));
        dbs.Set("ConnectionString", "URI=file:" + db + ",version=3");
        cfg.AddConfig(TrustedHypergridRuntime.ConfigSection).Set("Enabled", "true");
        return new NoWriteRaceTests.Registry(cfg);
    }

    private static readonly DateTime T0 = new(2026, 9, 1, 12, 0, 0, DateTimeKind.Utc);

    private static byte[] NewKey()
    {
        byte[] k = new byte[32];
        Random.Shared.NextBytes(k);
        return k;
    }

    private static string Fp(byte[] key) => HGSignatureEnvelope.Sha256Hex(key);

    private static string NewUri() => $"http://grid-{Guid.NewGuid():N}.example:8002/";

    private static void Contact(TrustedGridRegistryService reg, string uri = null, byte[] key = null)
    {
        key ??= NewKey();
        reg.RecordPresentedKey(uri ?? NewUri(), key, Fp(key), T0);
    }

    // ---- replay cache ------------------------------------------------------------------------------------

    [Fact]
    public void NonceCache_AtItsCap_EvictsTheOldestNonce_AndKeepsTheNewest()
    {
        NonceCache cache = new(TimeSpan.FromMinutes(10), 3);
        DateTime t = T0;

        foreach (string n in new[] { "n1", "n2", "n3", "n4" })
            Assert.True(cache.TryRegister(n, t));

        Assert.Equal(3, cache.Count);
        Assert.True(cache.TryRegister("n1", t));      // the oldest was evicted, so it reads as fresh again
        Assert.False(cache.TryRegister("n4", t));     // a newer one is still remembered
        Assert.Equal(3, cache.Count);
    }

    [Fact]
    public void NonceCache_DefaultCap_HoldsTheCountAtTheCap()
    {
        NonceCache cache = new();
        int cap = NonceCache.DefaultMaxEntries;

        for (int i = 0; i < cap + 50; i++)
            cache.TryRegister("nonce-" + i, T0);

        Assert.Equal(cap, cache.Count);
        Assert.False(cache.TryRegister("nonce-" + (cap + 49), T0));
        Assert.True(cache.TryRegister("nonce-0", T0));
    }

    [Fact]
    public void NonceCache_StillExpiresByWindow()
    {
        NonceCache cache = new(TimeSpan.FromMinutes(10), 100);
        Assert.True(cache.TryRegister("a", T0));
        Assert.False(cache.TryRegister("a", T0.AddMinutes(5)));
        Assert.True(cache.TryRegister("a", T0.AddMinutes(11)));
        Assert.Equal(1, cache.Count);
    }

    // ---- pending rows --------------------------------------------------------------------------------------

    [Fact]
    public void Registry_PastThePendingCap_StopsAddingRows_ButKnownGridsStillUpdate()
    {
        NoWriteRaceTests.Registry reg = NewRegistry();
        reg.MaxPendingRows = 5;
        byte[] knownKey = NewKey();
        string knownUri = NewUri();

        Contact(reg, knownUri, knownKey);
        for (int i = 0; i < 20; i++)
            Contact(reg);

        Assert.Equal(5, reg.List().Length);

        reg.RecordPresentedKey(knownUri, knownKey, Fp(knownKey), T0.AddMinutes(3));
        Assert.Equal(T0.AddMinutes(3), reg.Find(knownUri).LastSeen);
        Assert.Equal(5, reg.List().Length);
    }

    [Fact]
    public void Registry_ApprovingARow_FreesRoomForAnother()
    {
        NoWriteRaceTests.Registry reg = NewRegistry();
        reg.MaxPendingRows = 2;
        string a = NewUri(), b = NewUri();
        Contact(reg, a);
        Contact(reg, b);
        Contact(reg);
        Assert.Equal(2, reg.List().Length);

        reg.Approve(a, "operator");
        Contact(reg);
        Assert.Equal(3, reg.List().Length);
    }

    [Fact]
    public void Registry_BlockedRows_NeverUseUpAPlaceUnderTheCap()
    {
        NoWriteRaceTests.Registry reg = NewRegistry();
        reg.MaxPendingRows = 3;
        string[] uris = { NewUri(), NewUri(), NewUri() };
        foreach (string u in uris)
            Contact(reg, u);
        Assert.Equal(3, reg.List().Length);

        // At the cap a new grid is not recorded.
        Contact(reg);
        Assert.Equal(3, reg.List().Length);

        // Blocking every row (a block leaves the state Pending) frees every place.
        foreach (string u in uris)
            Assert.NotNull(reg.Block(u));
        Contact(reg);
        Contact(reg);
        Contact(reg);
        Assert.Equal(6, reg.List().Length);

        // The new rows fill the cap again.
        Contact(reg);
        Assert.Equal(6, reg.List().Length);
    }

    [Fact]
    public void Registry_AKnownKeyUnderManyUris_AddsAtMostTheAliasCap()
    {
        NoWriteRaceTests.Registry reg = NewRegistry();
        byte[] key = NewKey();

        for (int i = 0; i < ITrustedGridData.MaxAliasesPerGrid + 20; i++)
            Contact(reg, NewUri(), key);

        TrustedGridData row = reg.Find(Fp(key));
        Assert.Single(reg.List());
        Assert.Equal(ITrustedGridData.MaxAliasesPerGrid, reg.Aliases(row.Id).Length);
    }

    [Fact]
    public void Registry_PendingCap_IsCheckedWithACountQuery_NotByReadingEveryRow()
    {
        NoWriteRaceTests.Registry reg = NewRegistry();
        reg.MaxPendingRows = 3;
        for (int i = 0; i < 6; i++)
            Contact(reg);
        reg.Store.GetAllCalls = 0;

        Contact(reg);

        Assert.Equal(0, reg.Store.GetAllCalls);
        Assert.Equal(3, reg.List().Length);
    }

    [Fact]
    public void Registry_ForgetPending_RemovesPendingRowsAndAliases_NotTrustedBlockedOrKeyChanged()
    {
        NoWriteRaceTests.Registry reg = NewRegistry();
        reg.MaxPendingRows = 100;
        string trusted = NewUri(), blocked = NewUri(), changed = NewUri(), pending = NewUri();
        byte[] changedKey = NewKey();
        Contact(reg, trusted);
        Contact(reg, blocked);
        Contact(reg, changed, changedKey);
        Contact(reg, pending);
        Contact(reg);
        Contact(reg);
        reg.Approve(trusted, "operator");
        reg.Block(blocked);
        reg.RecordPresentedKey(changed, NewKey(), Fp(changedKey) + "x", T0.AddMinutes(1));
        Assert.Equal((int)TrustState.KeyChangedPendingReapproval, reg.Find(changed).State);
        Guid dummy = Guid.NewGuid();
        Assert.True(reg.AddAlias(pending, "http://alias-" + dummy.ToString("N") + ".example:8002/"));
        string aliasUri = "http://alias-" + dummy.ToString("N") + ".example:8002/";

        int removed = reg.ForgetPending();

        // Pending: pending, two unnamed contacts; the blocked row is Open-tier state Pending but Blocked.
        Assert.Equal(3, removed);
        Assert.Null(reg.Find(pending));
        Assert.Null(reg.Inner.GetByAlias(aliasUri));
        Assert.NotNull(reg.Find(trusted));
        Assert.NotNull(reg.Find(blocked));
        Assert.NotNull(reg.Find(changed));
        Assert.Equal(3, reg.List().Length);
        Assert.Equal(0, reg.ForgetPending());
    }

    [Fact]
    public void Registry_ForgetPending_MakesRoomUnderTheCap()
    {
        NoWriteRaceTests.Registry reg = NewRegistry();
        reg.MaxPendingRows = 2;
        Contact(reg);
        Contact(reg);
        Contact(reg);
        Assert.Equal(2, reg.List().Length);

        Assert.Equal(2, reg.ForgetPending());
        Contact(reg);
        Assert.Single(reg.List());
    }

    // ---- log lines --------------------------------------------------------------------------------------------

    [Fact]
    public void Registry_ManyFirstContacts_WriteOneLineAMinute()
    {
        NoWriteRaceTests.Registry reg = NewRegistry();
        reg.MaxPendingRows = 1000;

        for (int i = 0; i < 50; i++)
        {
            Contact(reg);
            m_ms += 100;
        }

        List<string> first = Lines("first contact");
        Assert.Single(first);
        Assert.DoesNotContain("more like this", first[0]);

        m_ms += 60_000;
        Contact(reg);
        List<string> all = Lines("first contact");
        Assert.Equal(2, all.Count);
        Assert.Contains("49 more like this", all[1]);
    }

    [Fact]
    public void Registry_RecordFailures_WriteOneLineAMinute()
    {
        NoWriteRaceTests.Registry reg = NewRegistry();
        reg.Store.FailReads = true;

        for (int i = 0; i < 30; i++)
        {
            Contact(reg);                                // never throws to the caller
            m_ms += 100;
        }

        Assert.Single(Lines("failed to record presented key"));
    }
}
