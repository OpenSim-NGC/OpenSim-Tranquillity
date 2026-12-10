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
using OpenMetaverse;
using OpenSim.Data;
using OpenSim.Data.MySQL;
using OpenSim.Data.SQLite;
using OpenSim.Framework;
using OpenSim.Framework.TrustedHypergrid;
using OpenSim.Services.HypergridService;
using Xunit;

namespace OpenSim.TrustedHypergrid.Tests;

/// <summary>
/// A block follows the key. A fingerprint is the identity of a grid; the same key shown under a second home URI
/// is the same grid, so it must not become a second, unblocked registry row. When more than one row does share a
/// fingerprint, the most restrictive tier wins (Blocked over Open over Trusted).
///
/// SQLite always runs. MySQL runs when TRUSTED_HG_MYSQL_CONN names a scratch database (see MySqlFactAttribute).
/// </summary>
public class BlockFollowsKeyTests : IDisposable
{
    private readonly List<IDisposable> m_disposables = new();
    private readonly List<string> m_tempFiles = new();

    static BlockFollowsKeyTests()
    {
        if (Util.IsWindows())
            Util.LoadArchSpecificWindowsDll("sqlite3.dll");
    }

    public void Dispose()
    {
        TrustedHypergridHooks.Runtime = null;
        TrustedHypergridHooks.Lookup = null;
        foreach (IDisposable d in m_disposables)
        {
            try { d.Dispose(); } catch { /* best effort */ }
        }
        foreach (string f in m_tempFiles)
        {
            try { if (File.Exists(f)) File.Delete(f); } catch { /* best effort */ }
        }
    }

    private ITrustedGridData NewSqlite()
    {
        string file = Path.GetTempFileName() + ".db";
        m_tempFiles.Add(file);
        SQLiteTrustedGridData store = new("URI=file:" + file + ",version=3");
        m_disposables.Add(store);
        return store;
    }

    private static ITrustedGridData NewMySql()
        => new MySQLTrustedGridData(Environment.GetEnvironmentVariable(MySqlFactAttribute.EnvVar));

    private static readonly DateTime T0 = new(2026, 9, 1, 12, 0, 0, DateTimeKind.Utc);

    private static byte[] NewKey()
    {
        byte[] k = new byte[32];
        Random.Shared.NextBytes(k);
        return k;
    }

    private static string Fp(byte[] key) => HGSignatureEnvelope.Sha256Hex(key);

    private static string NewUri() => $"http://grid-{Guid.NewGuid():N}.example:8002/";

    /// <summary>What <c>hgtrust block &lt;uri&gt;</c> does: find by home URI or alias, set the tier.</summary>
    private static void Block(ITrustedGridData store, string uri)
    {
        TrustedGridData row = store.GetByHomeUri(uri) ?? store.GetByAlias(uri);
        Assert.NotNull(row);
        row.Tier = (int)TrustTier.Blocked;
        store.Store(row);
    }

    private static int RowsWithFingerprint(ITrustedGridData store, string fp)
        => store.GetAll().Count(r => r.KeyFingerprint == fp);

    // ---- first URI blocked, then the key shows up under a second URI -------------------------------

    private static void RunBlockFirstThenContactSecond(ITrustedGridData store)
    {
        byte[] key = NewKey();
        string fp = Fp(key);
        string first = NewUri(), second = NewUri();

        store.RecordPresentedKey(first, key, fp, T0);
        Block(store, first);
        store.RecordPresentedKey(second, key, fp, T0.AddMinutes(1));

        Assert.Equal(1, RowsWithFingerprint(store, fp));                        // an alias, not a new row
        Assert.Equal((int)TrustTier.Blocked, store.GetByFingerprint(fp).Tier);
        Assert.Equal((int)TrustTier.Blocked, store.GetByAlias(second).Tier);
    }

    [Fact] public void SQLite_BlockFirstUri_ThenContactUnderSecond_ResolvesBlocked() => RunBlockFirstThenContactSecond(NewSqlite());
    [MySqlFact] public void MySql_BlockFirstUri_ThenContactUnderSecond_ResolvesBlocked() => RunBlockFirstThenContactSecond(NewMySql());

    // ---- contact under two URIs, then the second URI is blocked ------------------------------------

    private static void RunContactTwiceThenBlockSecond(ITrustedGridData store)
    {
        byte[] key = NewKey();
        string fp = Fp(key);
        string first = NewUri(), second = NewUri();

        store.RecordPresentedKey(first, key, fp, T0);
        store.RecordPresentedKey(second, key, fp, T0.AddMinutes(1));
        Block(store, second);

        Assert.Equal((int)TrustTier.Blocked, store.GetByFingerprint(fp).Tier);
        Assert.Equal((int)TrustTier.Blocked, store.GetByHomeUri(first).Tier);
    }

    [Fact] public void SQLite_ContactUnderTwoUris_ThenBlockSecond_ResolvesBlocked() => RunContactTwiceThenBlockSecond(NewSqlite());
    [MySqlFact] public void MySql_ContactUnderTwoUris_ThenBlockSecond_ResolvesBlocked() => RunContactTwiceThenBlockSecond(NewMySql());

    // ---- rows that already share a fingerprint -------------------------------------------------------

    private static TrustedGridData Row(string uri, byte[] key, TrustTier tier) => new()
    {
        Id = UUID.Random(), HomeUri = uri, PublicKey = key, KeyFingerprint = Fp(key),
        Tier = (int)tier, State = (int)TrustState.Pending, FirstSeen = T0, LastSeen = T0,
        ApprovedBy = string.Empty, Notes = string.Empty,
    };

    private static void RunMostRestrictiveWins(ITrustedGridData store)
    {
        byte[] key = NewKey();
        string fp = Fp(key);
        // Insert the permissive rows first so a lookup that returns the first row found gets it wrong.
        store.Store(Row(NewUri(), key, TrustTier.Trusted));
        store.Store(Row(NewUri(), key, TrustTier.Open));
        Assert.Equal((int)TrustTier.Open, store.GetByFingerprint(fp).Tier);     // Open over Trusted

        store.Store(Row(NewUri(), key, TrustTier.Blocked));
        Assert.Equal((int)TrustTier.Blocked, store.GetByFingerprint(fp).Tier);  // Blocked over Open
    }

    [Fact] public void SQLite_SharedFingerprint_ResolvesMostRestrictiveTier() => RunMostRestrictiveWins(NewSqlite());
    [MySqlFact] public void MySql_SharedFingerprint_ResolvesMostRestrictiveTier() => RunMostRestrictiveWins(NewMySql());

    // ---- aliasing leaves the other rules alone ----------------------------------------------------------

    private static void RunDifferentKeyUnderNewUri_IsANewRow(ITrustedGridData store)
    {
        byte[] k1 = NewKey(), k2 = NewKey();
        string a = NewUri(), b = NewUri();

        store.RecordPresentedKey(a, k1, Fp(k1), T0);
        store.RecordPresentedKey(b, k2, Fp(k2), T0);

        Assert.NotEqual(store.GetByHomeUri(a).Id, store.GetByHomeUri(b).Id);
        Assert.Null(store.GetByAlias(b));
    }

    [Fact] public void SQLite_DifferentKeyUnderNewUri_IsANewRow() => RunDifferentKeyUnderNewUri_IsANewRow(NewSqlite());
    [MySqlFact] public void MySql_DifferentKeyUnderNewUri_IsANewRow() => RunDifferentKeyUnderNewUri_IsANewRow(NewMySql());

    private static void RunAliasContactTouchesLastSeen(ITrustedGridData store)
    {
        byte[] key = NewKey();
        string fp = Fp(key);
        string first = NewUri(), second = NewUri();

        store.RecordPresentedKey(first, key, fp, T0);
        store.RecordPresentedKey(second, key, fp, T0.AddMinutes(1));
        store.RecordPresentedKey(second, key, fp, T0.AddMinutes(5));            // known as an alias now

        Assert.Equal(1, RowsWithFingerprint(store, fp));
        Assert.Equal(T0.AddMinutes(5), store.GetByFingerprint(fp).LastSeen);
        Assert.Equal((int)TrustState.Pending, store.GetByFingerprint(fp).State);
    }

    [Fact] public void SQLite_ContactUnderAlias_TouchesLastSeen_OnTheSameRow() => RunAliasContactTouchesLastSeen(NewSqlite());
    [MySqlFact] public void MySql_ContactUnderAlias_TouchesLastSeen_OnTheSameRow() => RunAliasContactTouchesLastSeen(NewMySql());

    // ---- through the registry service, as the verifier uses it ---------------------------------------------

    private TrustedGridRegistryService NewRegistry()
    {
        string db = Path.Combine(Path.GetTempPath(), "thg-bfk-" + Guid.NewGuid().ToString("N") + ".db");
        m_tempFiles.Add(db);
        IniConfigSource cfg = new();
        IConfig dbs = cfg.AddConfig("DatabaseService");
        dbs.Set("StorageProvider", Path.Combine(AppContext.BaseDirectory, "OpenSim.Data.SQLite.dll"));
        dbs.Set("ConnectionString", "URI=file:" + db + ",version=3");
        cfg.AddConfig(TrustedHypergridRuntime.ConfigSection).Set("Enabled", "true");
        return new TrustedGridRegistryService(cfg);
    }

    [Fact]
    public void Registry_BlockFirstUri_ThenSecondUriContact_VerifiedKeyResolvesBlocked()
    {
        TrustedGridRegistryService reg = NewRegistry();
        byte[] key = NewKey();
        string first = NewUri(), second = NewUri();

        reg.RecordPresentedKey(first, key, Fp(key), T0);
        reg.Block(first);
        reg.RecordPresentedKey(second, key, Fp(key), T0.AddMinutes(1));

        Assert.True(reg.TryResolveByFingerprint(Fp(key), out _, out int tier));
        Assert.Equal(GridTrustContext.TierBlocked, tier);
        Assert.Single(reg.List());
    }

    [Fact]
    public void Registry_ContactUnderTwoUris_ThenBlockSecond_VerifiedKeyResolvesBlocked()
    {
        TrustedGridRegistryService reg = NewRegistry();
        byte[] key = NewKey();
        string first = NewUri(), second = NewUri();

        reg.RecordPresentedKey(first, key, Fp(key), T0);
        reg.RecordPresentedKey(second, key, Fp(key), T0.AddMinutes(1));
        reg.Block(second);

        Assert.True(reg.TryResolveByFingerprint(Fp(key), out _, out int tier));
        Assert.Equal(GridTrustContext.TierBlocked, tier);
    }
}
