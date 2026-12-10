/* Copyright (c) 2026 Legion Builds
 *
 * This Source Code Form is subject to the terms of the Mozilla Public
 * License, v. 2.0. If a copy of the MPL was not distributed with this
 * file, You can obtain one at https://mozilla.org/MPL/2.0/.
 */

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using OpenSimNGC.Appearance.Baking;

namespace OpenSim.Region.OptionalModules.Avatar.ServerSideBaking;

/// <summary>
/// Bakes the same request once, and runs at most a set number of different bakes at once.
/// </summary>
/// <remarks>
/// <para>
/// A full bake decodes its textures and encodes five 1024 px JPEG 2000 images: seconds of CPU and a few hundred MB
/// of short-lived arrays, and the encoder spreads each image over the thread pool itself. When many avatars arrived
/// together every bake ran at once: memory rose by GBs, every core was busy, and timers, packet queues and
/// teleports waited seconds for a thread.
/// </para>
/// <para>
/// Many of those bakes were the same bake. An avatar that moves on before its bake is stored is baked again in the
/// next region (its reuse index is written only when the first bake ends), and new avatars in the same outfit have
/// the same inputs. The backend is pure (same request, same bytes), so a request equal to one being baked, or baked
/// in the last <see cref="KeepFor"/>, gets that bake's results.
/// </para>
/// <para>
/// Requests are equal when every channel's <see cref="BakeHash"/> is (wearables, textures named, parameters, size),
/// they ask for the same channels, and the same textures arrived (a texture that could not be fetched is drawn as
/// missing). A bake that only reuses stored bakes never reaches the backend, so it is never queued.
/// </para>
/// </remarks>
public sealed class LimitedBakeBackend : IBakeBackend, IDisposable
{
    /// <summary>How long a finished bake's results are kept for an equal request.</summary>
    public static readonly TimeSpan KeepFor = TimeSpan.FromMinutes(2);

    /// <summary>The most finished bakes kept.</summary>
    public const int KeepMost = 64;

    /// <summary>How often kept bakes are dropped by age when no request comes to do it.</summary>
    private static readonly TimeSpan ExpireEvery = TimeSpan.FromSeconds(30);

    private readonly IBakeBackend m_inner;
    private readonly AvatarBakeCompositor m_compositor;
    private readonly SemaphoreSlim m_slots;
    private readonly object m_lock = new();
    private readonly Dictionary<string, Task<IReadOnlyList<BakeResult>>> m_inFlight = new();
    private readonly Dictionary<string, (IReadOnlyList<BakeResult> Results, long At)> m_done = new();
    private readonly Queue<string> m_doneOrder = new();
    private readonly Timer m_expireTimer;
    private int m_running;
    private int m_waiting;
    private long m_baked;
    private long m_shared;

    public LimitedBakeBackend(IBakeBackend inner, AvatarBakeCompositor compositor, int maxConcurrent)
    {
        m_inner = inner ?? throw new ArgumentNullException(nameof(inner));
        m_compositor = compositor ?? throw new ArgumentNullException(nameof(compositor));
        if (maxConcurrent < 1)
            throw new ArgumentOutOfRangeException(nameof(maxConcurrent), maxConcurrent, "at least one bake must be able to run");
        MaxConcurrent = maxConcurrent;
        m_slots = new SemaphoreSlim(maxConcurrent, maxConcurrent);
        m_expireTimer = new Timer(_ => { lock (m_lock) Expire(); }, null, ExpireEvery, ExpireEvery);
    }

    /// <summary>Stops the timer that drops kept bakes by age.</summary>
    public void Dispose() => m_expireTimer.Dispose();

    /// <summary>The most different bakes that run at once.</summary>
    public int MaxConcurrent { get; }

    /// <summary>Bakes running now.</summary>
    public int Running => Volatile.Read(ref m_running);

    /// <summary>Bakes waiting for a turn now.</summary>
    public int Waiting => Volatile.Read(ref m_waiting);

    /// <summary>Bakes the inner backend made.</summary>
    public long Baked => Interlocked.Read(ref m_baked);

    /// <summary>Requests answered with another equal request's bake.</summary>
    public long Shared => Interlocked.Read(ref m_shared);

    /// <summary>The default: a quarter of the cores, at least one. The encoder already uses several cores per bake.</summary>
    public static int DefaultMaxConcurrent(int processorCount) => Math.Max(1, processorCount / 4);

    /// <summary>What makes two requests the same bake (see the remarks on the class).</summary>
    public string KeyOf(BakeRequest r)
    {
        var sb = new StringBuilder();
        foreach (BakeChannel ch in Enum.GetValues<BakeChannel>())
            sb.Append(BakeHash.Compute(ch, r, m_compositor)).Append(',');
        sb.Append("|ch=");
        if (r.Channels is null) sb.Append('*');
        else sb.Append(string.Join(",", r.Channels.Select(c => (int)c).OrderBy(c => c)));
        sb.Append("|tex=").Append(string.Join(",", r.Textures.Keys.Select(k => k.ToString()).OrderBy(s => s, StringComparer.Ordinal)));
        return sb.ToString();
    }

    public Task<IReadOnlyList<BakeResult>> BakeAsync(BakeRequest r, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(r);
        ct.ThrowIfCancellationRequested();
        string key = KeyOf(r);

        while (true)
        {
            Task<IReadOnlyList<BakeResult>> running;
            TaskCompletionSource<IReadOnlyList<BakeResult>> tcs = null;
            lock (m_lock)
            {
                Expire();
                if (m_done.TryGetValue(key, out var done))
                {
                    Interlocked.Increment(ref m_shared);
                    return Task.FromResult(done.Results);
                }
                if (!m_inFlight.TryGetValue(key, out running))
                {
                    tcs = new TaskCompletionSource<IReadOnlyList<BakeResult>>(TaskCreationOptions.RunContinuationsAsynchronously);
                    m_inFlight[key] = tcs.Task;
                }
            }

            if (tcs is not null)
                return Task.FromResult(BakeOwn(r, key, tcs, ct));

            // An equal bake is being made: wait for it (blocking, see BakeLimited) and take its results. If it was
            // cancelled (its avatar left) or failed, look again: the first waiter back makes the bake and the others
            // wait on that one, instead of each baking on its own.
            Interlocked.Increment(ref m_shared);
            try
            {
                running.Wait(ct);
                return Task.FromResult(running.Result);
            }
            catch (OperationCanceledException)
            {
                Interlocked.Decrement(ref m_shared);
                throw;
            }
            catch (Exception)
            {
                Interlocked.Decrement(ref m_shared);
                ct.ThrowIfCancellationRequested();
            }
        }
    }

    /// <summary>Makes the bake equal requests wait on, keeps its results, and hands them (or its failure) to the waiters.</summary>
    private IReadOnlyList<BakeResult> BakeOwn(BakeRequest r, string key, TaskCompletionSource<IReadOnlyList<BakeResult>> tcs, CancellationToken ct)
    {
        try
        {
            var results = BakeLimited(r, ct);
            lock (m_lock)
            {
                m_inFlight.Remove(key);
                m_done[key] = (results, Stopwatch.GetTimestamp());
                m_doneOrder.Enqueue(key);
                Expire();
            }
            tcs.SetResult(results);
            return results;
        }
        catch (Exception e)
        {
            lock (m_lock)
                m_inFlight.Remove(key);
            if (e is OperationCanceledException oce) tcs.SetCanceled(oce.CancellationToken);
            else
            {
                tcs.SetException(e);
                // The caller gets the exception from this call; with no waiter, nothing else reads the task's.
                _ = tcs.Task.Exception;
            }
            throw;
        }
    }

    /// <summary>
    /// One bake, when a slot is free. The waits block: the orchestrator runs on a pool thread and blocks on this call
    /// anyway (BakeOrchestrator.Run is synchronous); an async wait would need a second pool thread to resume the bake
    /// while the first sits blocked on it, which is the shortage this class is here to relieve.
    /// </summary>
    private IReadOnlyList<BakeResult> BakeLimited(BakeRequest r, CancellationToken ct)
    {
        Interlocked.Increment(ref m_waiting);
        try
        {
            m_slots.Wait(ct);
        }
        finally
        {
            Interlocked.Decrement(ref m_waiting);
        }

        Interlocked.Increment(ref m_running);
        try
        {
            var results = m_inner.BakeAsync(r, ct).GetAwaiter().GetResult();
            Interlocked.Increment(ref m_baked);
            return results;
        }
        finally
        {
            Interlocked.Decrement(ref m_running);
            m_slots.Release();
        }
    }

    /// <summary>Drops finished bakes older than <see cref="KeepFor"/>, and the oldest past <see cref="KeepMost"/>. Under m_lock.</summary>
    private void Expire()
    {
        while (m_doneOrder.Count > 0)
        {
            string oldest = m_doneOrder.Peek();
            if (!m_done.TryGetValue(oldest, out var e))
            {
                m_doneOrder.Dequeue();
                continue;
            }
            if (m_done.Count > KeepMost || Stopwatch.GetElapsedTime(e.At) > KeepFor)
            {
                m_doneOrder.Dequeue();
                m_done.Remove(oldest);
                continue;
            }
            break;
        }
    }
}
