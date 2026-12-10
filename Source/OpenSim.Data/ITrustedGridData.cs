/*
 * Copyright (c) 2026 Legion Builds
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

using System;
using System.Data;
using OpenMetaverse;
using OpenSim.Framework.TrustedHypergrid;

namespace OpenSim.Data;

/// <summary>
/// Trust tier for a remote grid (Design Brief §3/§4, <c>tier</c> column).
/// </summary>
public enum TrustTier
{
    Blocked = 0,
    Open = 1,
    Trusted = 2,
}

/// <summary>
/// Establishment state for a trust-registry row (Design Brief §4, <c>state</c> column).
/// </summary>
public enum TrustState
{
    Pending = 0,
    Approved = 1,
    KeyChangedPendingReapproval = 2,
}

/// <summary>
/// One row of the <c>hg_trusted_grids</c> trust registry (Design Brief §4).
/// Columns are exactly as specified by the brief; do not add, rename, or retype.
/// </summary>
public class TrustedGridData
{
    public UUID Id;
    public string HomeUri;
    /// <summary>Ed25519 raw public key (32 bytes). Null for grids that have never signed.</summary>
    public byte[] PublicKey;
    /// <summary>SHA-256 hex of the public key; the operator-facing identifier.</summary>
    public string KeyFingerprint;
    public int Tier;
    public int State;
    public DateTime FirstSeen;
    public DateTime LastSeen;
    public string ApprovedBy;
    public DateTime? ApprovedAt;
    public string Notes;

    /// <summary>Column list in canonical order, shared by every backend's SQL.</summary>
    public static readonly string[] Columns =
    {
        "id", "home_uri", "public_key", "key_fingerprint", "tier", "state",
        "first_seen", "last_seen", "approved_by", "approved_at", "notes",
    };

    /// <summary>Materialise a row from a reader positioned on it. Backend-agnostic.</summary>
    /// <summary>
    /// Timestamps are stored as UTC wall-clock with <see cref="DateTimeKind.Unspecified"/> so
    /// neither provider applies a local-time conversion on the way in (System.Data.SQLite converts
    /// a <see cref="DateTimeKind.Utc"/> value to local time by default). Unspecified input is
    /// taken to already be UTC.
    /// </summary>
    public static DateTime ToDbUtc(DateTime dt)
    {
        DateTime utc = dt.Kind == DateTimeKind.Local ? dt.ToUniversalTime() : dt;
        return DateTime.SpecifyKind(utc, DateTimeKind.Unspecified);
    }

    /// <summary>Read a stored UTC wall-clock back as a <see cref="DateTimeKind.Utc"/> value.</summary>
    public static DateTime FromDbUtc(object dbValue)
    {
        DateTime dt = Convert.ToDateTime(dbValue);
        return DateTime.SpecifyKind(dt.Kind == DateTimeKind.Local ? dt.ToUniversalTime() : dt, DateTimeKind.Utc);
    }

    public static TrustedGridData FromReader(IDataReader r)
    {
        return new TrustedGridData
        {
            Id = new UUID(r["id"].ToString()),
            HomeUri = r["home_uri"].ToString(),
            PublicKey = r["public_key"] is DBNull ? null : (byte[])r["public_key"],
            KeyFingerprint = r["key_fingerprint"] is DBNull ? string.Empty : r["key_fingerprint"].ToString(),
            Tier = Convert.ToInt32(r["tier"]),
            State = Convert.ToInt32(r["state"]),
            FirstSeen = FromDbUtc(r["first_seen"]),
            LastSeen = FromDbUtc(r["last_seen"]),
            ApprovedBy = r["approved_by"] is DBNull ? string.Empty : r["approved_by"].ToString(),
            ApprovedAt = r["approved_at"] is DBNull ? (DateTime?)null : FromDbUtc(r["approved_at"]),
            Notes = r["notes"] is DBNull ? string.Empty : r["notes"].ToString(),
        };
    }
}

/// <summary>
/// Persistence for the Trusted Hypergrid trust registry (Design Brief §4).
/// This interface is persistence only: it enforces and verifies nothing.
///
/// URI normalisation is the single shared <see cref="HGUriNormalizer"/> applied on both
/// the write and the lookup side of every URI-keyed operation, per the Design Brief §4
/// mandate that ad-hoc string comparison (the existing defect) not be reintroduced.
/// </summary>
public interface ITrustedGridData
{
    /// <summary>
    /// The most alias URIs <see cref="RecordPresentedKey"/> adds to one grid. A caller that holds the key
    /// chooses the home URI it claims, so without a limit it could add aliases without end.
    /// </summary>
    const int MaxAliasesPerGrid = 16;

    /// <summary>Lookup by primary key.</summary>
    TrustedGridData Get(UUID id);

    /// <summary>Lookup by home URI. The argument is normalised before comparison.</summary>
    TrustedGridData GetByHomeUri(string homeUri);

    /// <summary>
    /// Lookup by the SHA-256 key fingerprint (the operator-facing identifier). When more than one row
    /// carries the fingerprint, the row with the most restrictive tier is returned (Blocked, then Open,
    /// then Trusted), so a block set on any URI of a key applies to the key.
    /// </summary>
    TrustedGridData GetByFingerprint(string keyFingerprint);

    /// <summary>Lookup a grid via one of its alias URIs (<c>hg_grid_aliases</c>).</summary>
    TrustedGridData GetByAlias(string aliasUri);

    /// <summary>
    /// Insert or update a full row keyed by <see cref="TrustedGridData.Id"/>.
    /// The home URI is normalised on the way in.
    /// </summary>
    bool Store(TrustedGridData data);

    // ---- Targeted updates: each writes only the columns named, so concurrent writers do not undo each other.

    /// <summary>Set <c>last_seen</c> on a row. No other column is written.</summary>
    bool TouchLastSeen(UUID id, DateTime lastSeenUtc);

    /// <summary>
    /// Adopt the first key presented for a row that has none: writes <c>public_key</c>, <c>key_fingerprint</c>
    /// and <c>last_seen</c>, and only when the row still has no key. Returns false when nothing was changed.
    /// </summary>
    bool AdoptKey(UUID id, byte[] publicKey, string keyFingerprint, DateTime lastSeenUtc);

    /// <summary>Flag a row <see cref="TrustState.KeyChangedPendingReapproval"/>: writes <c>state</c> and <c>last_seen</c>.</summary>
    bool FlagKeyChanged(UUID id, DateTime lastSeenUtc);

    /// <summary>Set <c>tier</c> on a row. No other column is written.</summary>
    bool SetTier(UUID id, TrustTier tier);

    /// <summary>Set <c>notes</c> on a row. No other column is written.</summary>
    bool SetNotes(UUID id, string notes);

    /// <summary>
    /// Operator approval: writes <c>tier</c> = Trusted, <c>state</c> = Approved, <c>approved_by</c> and
    /// <c>approved_at</c>. Refused (returns false) for a row in state
    /// <see cref="TrustState.KeyChangedPendingReapproval"/>; the check and the write are one statement.
    /// </summary>
    bool SetApproved(UUID id, string approvedBy, DateTime approvedAtUtc);

    /// <summary>Record an alias URI (normalised) for an existing grid (<c>hg_grid_aliases</c>).</summary>
    bool StoreAlias(UUID gridId, string aliasUri);

    /// <summary>Every registry row, ordered by home URI (operator surface, Design Brief §8).</summary>
    TrustedGridData[] GetAll();

    /// <summary>
    /// The number of rows in state <see cref="TrustState.Pending"/> whose tier is not <see cref="TrustTier.Blocked"/>,
    /// counted by the database. A blocked row keeps state Pending but is not waiting for a decision.
    /// </summary>
    int CountPending();

    /// <summary>
    /// Remove every row in state <see cref="TrustState.Pending"/> together with its aliases, except rows whose tier
    /// is Trusted or Blocked. Rows in any other state are not touched. Returns the number of rows removed.
    /// </summary>
    int DeletePending();

    /// <summary>The alias URIs recorded for a grid, ordered.</summary>
    string[] GetAliases(UUID gridId);

    /// <summary>Remove a grid and all of its aliases. True if a grid row was removed.</summary>
    bool Delete(UUID id);

    /// <summary>
    /// Record a public key presented by a grid at contact, implementing the Design Brief §3
    /// establishment flow:
    ///   * unknown URI whose key fingerprint is already registered -> the URI is recorded as an
    ///     alias of that grid (the key is the identity; no second row, so a block follows the key);
    ///   * unknown URI, unknown key -> insert (tier Open, state Pending), key adopted;
    ///   * same key     -> touch <c>last_seen</c>;
    ///   * a URI that had no key yet -> adopt the key, state unchanged;
    ///   * a *different* key on an established relationship -> state
    ///     <see cref="TrustState.KeyChangedPendingReapproval"/>; the stored key is preserved,
    ///     never silently overwritten (Design Brief §3: a key change is a hard failure
    ///     requiring re-approval).
    /// Returns the stored row.
    /// </summary>
    TrustedGridData RecordPresentedKey(string homeUri, byte[] publicKey, string keyFingerprint, DateTime whenUtc)
    {
        string norm = HGUriNormalizer.Normalize(homeUri);
        TrustedGridData existing = GetByHomeUri(norm) ?? GetByAlias(norm);

        if (existing == null && !string.IsNullOrEmpty(keyFingerprint))
        {
            // The same key under a new URI is the same grid: record the URI as an alias.
            TrustedGridData sameKey = GetByFingerprint(keyFingerprint);
            if (sameKey != null)
            {
                if (GetAliases(sameKey.Id).Length < MaxAliasesPerGrid)
                    StoreAlias(sameKey.Id, norm);
                existing = sameKey;
            }
        }

        if (existing == null)
        {
            var rec = new TrustedGridData
            {
                Id = UUID.Random(),
                HomeUri = norm,
                PublicKey = publicKey,
                KeyFingerprint = keyFingerprint ?? string.Empty,
                Tier = (int)TrustTier.Open,
                State = (int)TrustState.Pending,
                FirstSeen = whenUtc,
                LastSeen = whenUtc,
                ApprovedBy = string.Empty,
                ApprovedAt = null,
                Notes = string.Empty,
            };
            try
            {
                Store(rec);
                return GetByHomeUri(norm);
            }
            catch
            {
                // A concurrent first contact inserted the same home URI (it is unique): carry on with that row.
                existing = GetByHomeUri(norm);
                if (existing == null)
                    throw;
            }
        }

        // Each case below writes only the columns it changes (tier, approval columns and notes belong to the
        // operator commands, and a full-row write here could put back a value an operator has just set).
        if (existing.PublicKey == null || existing.PublicKey.Length == 0)
        {
            // First key ever seen for this URI: adopt it, leave state as-is.
            AdoptKey(existing.Id, publicKey, keyFingerprint ?? string.Empty, whenUtc);
        }
        else if (!KeysEqual(existing.PublicKey, publicKey))
        {
            // Different key on an established relationship: flag for re-approval,
            // preserve the stored key and fingerprint (do not overwrite).
            FlagKeyChanged(existing.Id, whenUtc);
        }
        else
        {
            // Same key: nothing to change beyond last_seen.
            TouchLastSeen(existing.Id, whenUtc);
        }

        return Get(existing.Id);
    }

    private static bool KeysEqual(byte[] a, byte[] b)
    {
        if (ReferenceEquals(a, b))
            return true;
        if (a == null || b == null)
            return false;
        return ((ReadOnlySpan<byte>)a).SequenceEqual(b);
    }
}
