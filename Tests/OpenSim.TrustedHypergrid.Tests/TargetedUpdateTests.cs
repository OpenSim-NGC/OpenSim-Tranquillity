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
using OpenMetaverse;
using OpenSim.Data;
using OpenSim.Data.MySQL;
using OpenSim.Data.SQLite;
using OpenSim.Framework;
using OpenSim.Framework.TrustedHypergrid;
using Xunit;

namespace OpenSim.TrustedHypergrid.Tests;

/// <summary>
/// The targeted update methods of <see cref="ITrustedGridData"/> each change the columns they name and leave
/// every other column as it was. SQLite always runs; MySQL runs when TRUSTED_HG_MYSQL_CONN names a scratch database.
/// </summary>
public class TargetedUpdateTests : IDisposable
{
    private readonly List<IDisposable> m_disposables = new();
    private readonly List<string> m_tempFiles = new();

    static TargetedUpdateTests()
    {
        if (Util.IsWindows())
            Util.LoadArchSpecificWindowsDll("sqlite3.dll");
    }

    public void Dispose()
    {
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
    private static readonly DateTime T1 = T0.AddMinutes(7);

    private static byte[] NewKey()
    {
        byte[] k = new byte[32];
        Random.Shared.NextBytes(k);
        return k;
    }

    private static TrustedGridData Seed(ITrustedGridData store, bool withKey = true)
    {
        byte[] key = withKey ? NewKey() : null;
        TrustedGridData row = new()
        {
            Id = UUID.Random(),
            HomeUri = $"http://grid-{Guid.NewGuid():N}.example:8002/",
            PublicKey = key,
            KeyFingerprint = withKey ? HGSignatureEnvelope.Sha256Hex(key) : string.Empty,
            Tier = (int)TrustTier.Open,
            State = (int)TrustState.Pending,
            FirstSeen = T0,
            LastSeen = T0,
            ApprovedBy = "nobody",
            ApprovedAt = T0,
            Notes = "operator note",
        };
        Assert.True(store.Store(row));
        return store.Get(row.Id);
    }

    /// <summary>Everything but the named columns equals what was read before.</summary>
    private static void AssertOnly(TrustedGridData before, TrustedGridData after, params string[] changed)
    {
        void Same(string col, object a, object b)
        {
            if (Array.IndexOf(changed, col) < 0)
                Assert.True(Equals(a, b), $"column {col} changed: {a} -> {b}");
        }

        Same("home_uri", before.HomeUri, after.HomeUri);
        Same("public_key", Convert.ToBase64String(before.PublicKey ?? Array.Empty<byte>()), Convert.ToBase64String(after.PublicKey ?? Array.Empty<byte>()));
        Same("key_fingerprint", before.KeyFingerprint, after.KeyFingerprint);
        Same("tier", before.Tier, after.Tier);
        Same("state", before.State, after.State);
        Same("first_seen", before.FirstSeen, after.FirstSeen);
        Same("last_seen", before.LastSeen, after.LastSeen);
        Same("approved_by", before.ApprovedBy, after.ApprovedBy);
        Same("approved_at", before.ApprovedAt, after.ApprovedAt);
        Same("notes", before.Notes, after.Notes);
    }

    private static void RunTouch(ITrustedGridData store)
    {
        TrustedGridData before = Seed(store);
        Assert.True(store.TouchLastSeen(before.Id, T1));
        TrustedGridData after = store.Get(before.Id);
        Assert.Equal(T1, after.LastSeen);
        AssertOnly(before, after, "last_seen");
    }

    private static void RunAdopt(ITrustedGridData store)
    {
        TrustedGridData before = Seed(store, withKey: false);
        byte[] key = NewKey();
        string fp = HGSignatureEnvelope.Sha256Hex(key);

        Assert.True(store.AdoptKey(before.Id, key, fp, T1));
        TrustedGridData after = store.Get(before.Id);
        Assert.Equal(fp, after.KeyFingerprint);
        Assert.Equal(key, after.PublicKey);
        Assert.Equal(T1, after.LastSeen);
        AssertOnly(before, after, "public_key", "key_fingerprint", "last_seen");

        // The row has a key now; a later adoption changes nothing.
        byte[] other = NewKey();
        Assert.False(store.AdoptKey(before.Id, other, HGSignatureEnvelope.Sha256Hex(other), T1.AddMinutes(1)));
        Assert.Equal(fp, store.Get(before.Id).KeyFingerprint);
    }

    private static void RunFlag(ITrustedGridData store)
    {
        TrustedGridData before = Seed(store);
        Assert.True(store.FlagKeyChanged(before.Id, T1));
        TrustedGridData after = store.Get(before.Id);
        Assert.Equal((int)TrustState.KeyChangedPendingReapproval, after.State);
        AssertOnly(before, after, "state", "last_seen");
    }

    private static void RunTier(ITrustedGridData store)
    {
        TrustedGridData before = Seed(store);
        Assert.True(store.SetTier(before.Id, TrustTier.Blocked));
        TrustedGridData after = store.Get(before.Id);
        Assert.Equal((int)TrustTier.Blocked, after.Tier);
        AssertOnly(before, after, "tier");
    }

    private static void RunApprove(ITrustedGridData store)
    {
        TrustedGridData before = Seed(store);
        DateTime at = T1;
        Assert.True(store.SetApproved(before.Id, "operator", at));
        TrustedGridData after = store.Get(before.Id);
        Assert.Equal((int)TrustTier.Trusted, after.Tier);
        Assert.Equal((int)TrustState.Approved, after.State);
        Assert.Equal("operator", after.ApprovedBy);
        Assert.Equal(at, after.ApprovedAt);
        AssertOnly(before, after, "tier", "state", "approved_by", "approved_at");
    }

    private static void RunApproveRefusedWhenKeyChanged(ITrustedGridData store)
    {
        TrustedGridData seeded = Seed(store);
        store.FlagKeyChanged(seeded.Id, T0);
        TrustedGridData before = store.Get(seeded.Id);

        Assert.False(store.SetApproved(seeded.Id, "operator", T1));
        AssertOnly(before, store.Get(seeded.Id));
    }

    private static void RunNotes(ITrustedGridData store)
    {
        TrustedGridData before = Seed(store);
        Assert.Equal("operator note", before.Notes);

        Assert.True(store.SetNotes(before.Id, "reviewed by the operator"));
        TrustedGridData after = store.Get(before.Id);
        Assert.Equal("reviewed by the operator", after.Notes);
        AssertOnly(before, after, "notes");

        Assert.False(store.SetNotes(UUID.Random(), "no such row"));
    }

    [Fact] public void SQLite_SetNotes_WritesOnlyNotes() => RunNotes(NewSqlite());
    [Fact] public void SQLite_TouchLastSeen_WritesOnlyLastSeen() => RunTouch(NewSqlite());
    [Fact] public void SQLite_AdoptKey_WritesOnlyKeyColumns_AndOnlyOnce() => RunAdopt(NewSqlite());
    [Fact] public void SQLite_FlagKeyChanged_WritesOnlyState() => RunFlag(NewSqlite());
    [Fact] public void SQLite_SetTier_WritesOnlyTier() => RunTier(NewSqlite());
    [Fact] public void SQLite_SetApproved_WritesOnlyTheApprovalColumns() => RunApprove(NewSqlite());
    [Fact] public void SQLite_SetApproved_RefusesAKeyChangedRow() => RunApproveRefusedWhenKeyChanged(NewSqlite());

    [MySqlFact] public void MySql_SetNotes_WritesOnlyNotes() => RunNotes(NewMySql());
    [MySqlFact] public void MySql_TouchLastSeen_WritesOnlyLastSeen() => RunTouch(NewMySql());
    [MySqlFact] public void MySql_AdoptKey_WritesOnlyKeyColumns_AndOnlyOnce() => RunAdopt(NewMySql());
    [MySqlFact] public void MySql_FlagKeyChanged_WritesOnlyState() => RunFlag(NewMySql());
    [MySqlFact] public void MySql_SetTier_WritesOnlyTier() => RunTier(NewMySql());
    [MySqlFact] public void MySql_SetApproved_WritesOnlyTheApprovalColumns() => RunApprove(NewMySql());
    [MySqlFact] public void MySql_SetApproved_RefusesAKeyChangedRow() => RunApproveRefusedWhenKeyChanged(NewMySql());
}
