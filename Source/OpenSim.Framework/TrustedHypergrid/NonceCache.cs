/*
 * Copyright (c) 2026 Legion Builds
 * Copyright (c) Contributors, http://opensimulator.org/
 * See CONTRIBUTORS.TXT for a full list of copyright holders.
 *
 * Redistribution and use in source and binary forms, with or without
 * modification, are permitted provided that the following conditions are met:
 *     * Redistributions of source code must retain the above copyright
 *       notice, this list of conditions and the following disclaimer.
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
using System.Collections.Generic;

namespace OpenSim.Framework.TrustedHypergrid;

/// <summary>
/// Replay defence for signature nonces (Design Brief §5). A nonce seen within the retention
/// window is a replay. Entries older than the window are pruned lazily on access, and the cache
/// holds at most <see cref="MaxEntries"/> nonces (the oldest is evicted first), so a caller that
/// sends many distinct nonces cannot grow it without limit and there is no background timer.
/// </summary>
/// <remarks>
/// When the cap is reached before the window ends, the oldest nonce is forgotten early and could be
/// replayed within the window; the signed timestamp's skew limit still applies to such a replay.
/// </remarks>
public sealed class NonceCache
{
    /// <summary>The number of nonces held when no cap is given.</summary>
    public const int DefaultMaxEntries = 100_000;

    private readonly TimeSpan m_window;
    private readonly int m_max;
    private readonly object m_lock = new();
    private readonly Dictionary<string, DateTime> m_seen = new();
    // Registration order: the head is the oldest nonce, for both pruning and eviction.
    private readonly Queue<KeyValuePair<string, DateTime>> m_order = new();

    public NonceCache() : this(HGSignatureEnvelope.NonceWindow) { }

    public NonceCache(TimeSpan window) : this(window, DefaultMaxEntries) { }

    public NonceCache(TimeSpan window, int maxEntries)
    {
        m_window = window;
        m_max = maxEntries > 0 ? maxEntries : DefaultMaxEntries;
    }

    /// <summary>The most nonces this cache holds.</summary>
    public int MaxEntries => m_max;

    /// <summary>How many nonces are held now.</summary>
    public int Count
    {
        get { lock (m_lock) return m_seen.Count; }
    }

    /// <summary>
    /// Register a nonce as seen at <paramref name="nowUtc"/>. Returns true if it is fresh,
    /// false if it is a replay within the window.
    /// </summary>
    public bool TryRegister(string nonce, DateTime nowUtc)
    {
        if (string.IsNullOrEmpty(nonce))
            return false;

        lock (m_lock)
        {
            Prune(nowUtc);

            if (m_seen.ContainsKey(nonce))
                return false;

            while (m_seen.Count >= m_max && m_order.Count > 0)
                m_seen.Remove(m_order.Dequeue().Key);

            m_seen[nonce] = nowUtc;
            m_order.Enqueue(new KeyValuePair<string, DateTime>(nonce, nowUtc));
            return true;
        }
    }

    private void Prune(DateTime nowUtc)
    {
        DateTime cutoff = nowUtc - m_window;
        while (m_order.Count > 0 && m_order.Peek().Value < cutoff)
            m_seen.Remove(m_order.Dequeue().Key);
    }
}
