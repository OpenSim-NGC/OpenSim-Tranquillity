/* Copyright (c) 2026 OpenSim contributors
 *
 * This Source Code Form is subject to the terms of the Mozilla Public
 * License, v. 2.0. If a copy of the MPL was not distributed with this
 * file, You can obtain one at https://mozilla.org/MPL/2.0/.
 */

using OpenMetaverse;
using OpenSim.Framework.Servers.HttpServer;

namespace OpenSim.Region.ClientStack.LindenCaps.AIS;

/// <summary>
/// Receipts for the viewer's tid retries, scoped to one capability lifetime. Partial-failure replies are
/// receipts too: repeating an additive operation must not create a second set of the successful rows.
/// </summary>
public sealed class AisTransactions(TimeProvider time = null)
{
    public const int MaxReceipts = 128;
    public const int MaxBytes = 8 * 1024 * 1024;
    public static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(5);
    private readonly TimeProvider m_time = time ?? TimeProvider.System;
    private readonly object m_sync = new();
    private readonly Dictionary<UUID, Receipt> m_receipts = [];
    private int m_bytes;

    public enum Result { Started, Replayed, Conflict, Busy, ResultTooLarge }
    private sealed class Receipt(string fingerprint, DateTimeOffset expires)
    {
        public readonly string Fingerprint = fingerprint;
        public DateTimeOffset Expires = expires;
        public bool Complete;
        public int Status;
        public string ContentType;
        public byte[] Body;
    }

    public Result Begin(UUID transaction, string fingerprint, IOSHttpResponse response)
    {
        lock (m_sync)
        {
            var now = m_time.GetUtcNow();
            foreach (var key in m_receipts.Where(entry => entry.Value.Complete && entry.Value.Expires <= now)
                .Select(entry => entry.Key).ToArray())
            {
                m_bytes -= m_receipts[key].Body?.Length ?? 0;
                m_receipts.Remove(key);
            }
            if (m_receipts.TryGetValue(transaction, out var existing))
            {
                if (existing.Fingerprint != fingerprint) return Result.Conflict;
                if (!existing.Complete) return Result.Busy;
                if (existing.Body is null) return Result.ResultTooLarge;
                response.StatusCode = existing.Status;
                response.ContentType = existing.ContentType;
                response.RawBuffer = (byte[])existing.Body.Clone();
                return Result.Replayed;
            }
            if (m_receipts.Count >= MaxReceipts || m_bytes >= MaxBytes) return Result.Busy;
            m_receipts.Add(transaction, new Receipt(fingerprint, now + Lifetime));
            return Result.Started;
        }
    }

    /// <summary>
    /// Drops the receipt of a transaction whose mutation never started (the folder lock was refused), so that a
    /// retry with the same id runs it instead of replaying the refusal. A completed receipt is kept.
    /// </summary>
    public void Abandon(UUID transaction)
    {
        lock (m_sync)
        {
            if (m_receipts.TryGetValue(transaction, out var receipt) && !receipt.Complete)
                m_receipts.Remove(transaction);
        }
    }

    public void Complete(UUID transaction, IOSHttpResponse response)
    {
        lock (m_sync)
        {
            var receipt = m_receipts[transaction];
            receipt.Status = response.StatusCode;
            receipt.ContentType = response.ContentType;
            if (response.RawBuffer is { } body && body.Length <= MaxBytes - m_bytes)
            {
                receipt.Body = (byte[])body.Clone();
                m_bytes += body.Length;
            }
            // Keep a tombstone even when the response exceeds the memory budget. A retry may fetch fresh
            // inventory, but must never run the mutation again merely because its receipt was too large.
            receipt.Expires = m_time.GetUtcNow() + Lifetime;
            receipt.Complete = true;
        }
    }
}
