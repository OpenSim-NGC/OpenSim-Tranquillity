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
using Nini.Config;
using OpenMetaverse;
using OpenSim.Data;
using OpenSim.Framework;
using OpenSim.Framework.TrustedHypergrid;
using OpenSim.Services.HypergridService;
using Xunit;

namespace OpenSim.TrustedHypergrid.Tests;

/// <summary>
/// Contact recording and the operator commands run on different threads. Each writes only the columns it
/// owns, so neither can put back a value the other one has just changed. The tests make the other side act
/// between a writer's read and its write, which is the window a stale full-row write loses an update in.
/// </summary>
public class NoWriteRaceTests : IDisposable
{
    private readonly List<string> m_tempFiles = new();

    static NoWriteRaceTests()
    {
        if (Util.IsWindows())
            Util.LoadArchSpecificWindowsDll("sqlite3.dll");
    }

    public void Dispose()
    {
        TrustedHypergridHooks.Runtime = null;
        TrustedHypergridHooks.Lookup = null;
        foreach (string f in m_tempFiles)
        {
            try { if (File.Exists(f)) File.Delete(f); } catch { /* best effort */ }
        }
    }

    /// <summary>
    /// Delegates to the real store. After the next row read it runs <see cref="OnNextRead"/> once, which is how a test
    /// lets the other thread act between this caller's read and its write.
    /// </summary>
    internal sealed class InterleavingStore : ITrustedGridData
    {
        private readonly ITrustedGridData m_inner;
        public Action OnNextRead;
        /// <summary>Row reads to let pass before <see cref="OnNextRead"/> fires.</summary>
        public int SkipReads;
        /// <summary>When true every read throws, as a store that has lost its database would.</summary>
        public bool FailReads;

        public InterleavingStore(ITrustedGridData inner) => m_inner = inner;

        private T Read<T>(T row)
        {
            if (FailReads)
                throw new InvalidOperationException("store unavailable");
            Action a = OnNextRead;
            if (a != null && row != null)
            {
                if (SkipReads > 0)
                {
                    SkipReads--;
                    return row;
                }
                OnNextRead = null;
                a();
            }
            return row;
        }

        public TrustedGridData Get(UUID id) => Read(m_inner.Get(id));
        public TrustedGridData GetByHomeUri(string homeUri) => Read(m_inner.GetByHomeUri(homeUri));
        public TrustedGridData GetByFingerprint(string keyFingerprint) => Read(m_inner.GetByFingerprint(keyFingerprint));
        public TrustedGridData GetByAlias(string aliasUri) => Read(m_inner.GetByAlias(aliasUri));
        public bool Store(TrustedGridData data) => m_inner.Store(data);
        public bool StoreAlias(UUID gridId, string aliasUri) => m_inner.StoreAlias(gridId, aliasUri);
        /// <summary>Calls to <see cref="GetAll"/>; the pending cap must not read the whole table.</summary>
        public int GetAllCalls;
        public TrustedGridData[] GetAll() { GetAllCalls++; return m_inner.GetAll(); }
        public int CountPending() => m_inner.CountPending();
        public int DeletePending() => m_inner.DeletePending();
        public string[] GetAliases(UUID gridId) => m_inner.GetAliases(gridId);
        public bool Delete(UUID id) => m_inner.Delete(id);
        public bool TouchLastSeen(UUID id, DateTime lastSeenUtc) => m_inner.TouchLastSeen(id, lastSeenUtc);
        public bool AdoptKey(UUID id, byte[] publicKey, string keyFingerprint, DateTime lastSeenUtc) => m_inner.AdoptKey(id, publicKey, keyFingerprint, lastSeenUtc);
        public bool FlagKeyChanged(UUID id, DateTime lastSeenUtc) => m_inner.FlagKeyChanged(id, lastSeenUtc);
        public bool SetTier(UUID id, TrustTier tier) => m_inner.SetTier(id, tier);
        public bool SetNotes(UUID id, string notes) => m_inner.SetNotes(id, notes);
        public bool SetApproved(UUID id, string approvedBy, DateTime approvedAtUtc) => m_inner.SetApproved(id, approvedBy, approvedAtUtc);
    }

    internal sealed class Registry : TrustedGridRegistryService
    {
        public InterleavingStore Store;
        public ITrustedGridData Inner;

        public Registry(IConfigSource config) : base(config)
        {
            Inner = m_Database;
            Store = new InterleavingStore(m_Database);
            m_Database = Store;
        }

        /// <summary>Console output lines, when the commands are registered with <see cref="RegisterCommands"/>.</summary>
        public readonly List<string> ConsoleOutput = new();

        public void RegisterCommands(ICommands commands) => RegisterConsoleCommands(commands);

        protected override void Output(string text) { lock (ConsoleOutput) ConsoleOutput.Add(text); }
    }

    private Registry NewRegistry()
    {
        string db = Path.Combine(Path.GetTempPath(), "thg-race-" + Guid.NewGuid().ToString("N") + ".db");
        m_tempFiles.Add(db);
        IniConfigSource cfg = new();
        IConfig dbs = cfg.AddConfig("DatabaseService");
        dbs.Set("StorageProvider", Path.Combine(AppContext.BaseDirectory, "OpenSim.Data.SQLite.dll"));
        dbs.Set("ConnectionString", "URI=file:" + db + ",version=3");
        cfg.AddConfig(TrustedHypergridRuntime.ConfigSection).Set("Enabled", "true");
        return new Registry(cfg);
    }

    private static readonly DateTime T0 = new(2026, 9, 1, 12, 0, 0, DateTimeKind.Utc);

    private static byte[] Key(byte fill)
    {
        byte[] k = new byte[32];
        Array.Fill(k, fill);
        return k;
    }

    private static string Fp(byte[] key) => HGSignatureEnvelope.Sha256Hex(key);

    private const string Uri = "http://race.example:8002/";

    [Fact]
    public void Contact_RacingABlock_DoesNotUndoTheBlock()
    {
        Registry reg = NewRegistry();
        byte[] key = Key(0x11);
        reg.RecordPresentedKey(Uri, key, Fp(key), T0);

        reg.Store.SkipReads = 1;                                    // the service's own read; the next is the writer's
        reg.Store.OnNextRead = () => reg.Inner.SetTierForTest(Uri, TrustTier.Blocked);
        reg.RecordPresentedKey(Uri, key, Fp(key), T0.AddMinutes(5));

        TrustedGridData row = reg.Find(Uri);
        Assert.Equal((int)TrustTier.Blocked, row.Tier);
        Assert.Equal(T0.AddMinutes(5), row.LastSeen);
    }

    [Fact]
    public void Contact_RacingAnApproval_DoesNotUndoTheApproval()
    {
        Registry reg = NewRegistry();
        byte[] key = Key(0x12);
        reg.RecordPresentedKey(Uri, key, Fp(key), T0);

        reg.Store.SkipReads = 1;
        reg.Store.OnNextRead = () => reg.Inner.ApproveForTest(Uri);
        reg.RecordPresentedKey(Uri, key, Fp(key), T0.AddMinutes(5));

        TrustedGridData row = reg.Find(Uri);
        Assert.Equal((int)TrustTier.Trusted, row.Tier);
        Assert.Equal((int)TrustState.Approved, row.State);
        Assert.Equal("racer", row.ApprovedBy);
        Assert.Equal(T0.AddMinutes(5), row.LastSeen);
    }

    [Fact]
    public void Block_RacingAContact_KeepsTheNewerLastSeen()
    {
        Registry reg = NewRegistry();
        byte[] key = Key(0x13);
        reg.RecordPresentedKey(Uri, key, Fp(key), T0);

        reg.Store.OnNextRead = () => reg.Inner.RecordPresentedKey(Uri, key, Fp(key), T0.AddMinutes(9));
        reg.Block(Uri);

        TrustedGridData row = reg.Find(Uri);
        Assert.Equal((int)TrustTier.Blocked, row.Tier);
        Assert.Equal(T0.AddMinutes(9), row.LastSeen);
    }

    [Fact]
    public void Approve_RacingAKeyChange_DoesNotClearTheKeyChangedFlag()
    {
        Registry reg = NewRegistry();
        byte[] key = Key(0x14), other = Key(0x15);
        reg.RecordPresentedKey(Uri, key, Fp(key), T0);

        reg.Store.OnNextRead = () => reg.Inner.RecordPresentedKey(Uri, other, Fp(other), T0.AddMinutes(9));
        reg.Approve(Uri, "operator");

        TrustedGridData row = reg.Find(Uri);
        Assert.Equal((int)TrustState.KeyChangedPendingReapproval, row.State);
        Assert.NotEqual((int)TrustTier.Trusted, row.Tier);
        Assert.Equal(Fp(key), row.KeyFingerprint);                  // the original key is still the registered one
    }
}

/// <summary>Test-only shortcuts that change one column group of a registry row through the store.</summary>
internal static class StoreTestExtensions
{
    public static void SetTierForTest(this ITrustedGridData store, string uri, TrustTier tier)
    {
        TrustedGridData r = store.GetByHomeUri(uri);
        r.Tier = (int)tier;
        store.Store(r);
    }

    public static void ApproveForTest(this ITrustedGridData store, string uri)
    {
        TrustedGridData r = store.GetByHomeUri(uri);
        r.Tier = (int)TrustTier.Trusted;
        r.State = (int)TrustState.Approved;
        r.ApprovedBy = "racer";
        r.ApprovedAt = DateTime.UtcNow;
        store.Store(r);
    }
}
