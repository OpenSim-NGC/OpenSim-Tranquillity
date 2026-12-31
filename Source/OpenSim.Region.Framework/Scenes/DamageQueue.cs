/* Copyright (c) 2026 Legion Builds
 *
 * This Source Code Form is subject to the terms of the Mozilla Public
 * License, v. 2.0. If a copy of the MPL was not distributed with this
 * file, You can obtain one at https://mozilla.org/MPL/2.0/.
 */

using System;
using System.Collections.Generic;
using Microsoft.Extensions.Logging;
using OpenSim.Framework;

namespace OpenSim.Region.Framework.Scenes;

/// <summary>
/// Collision damage to one avatar or object that is applied outside the physics step, as the step must not wait for
/// on_damage handlers. One thread at a time works on it, in the order of the hits; what comes meanwhile goes as one batch,
/// in which a physics frame is always whole.
/// </summary>
internal sealed class DamageQueue
{
    private const int MaxWaiting = 256;
    private const int MaxAtOnce = 32;

    private static readonly ILogger m_log = LoggerProvider.CreateLogger(typeof(DamageQueue));

    // The prim that was hit is null for an avatar
    private readonly Queue<(SceneObjectPart Hit, List<DamageEntry> Frame)> m_waiting = new();
    private int m_count;      // of the entries in m_waiting; these are all under its lock
    private bool m_working;
    private int m_frame;

    /// <summary>Nothing waits and nothing is being applied.</summary>
    public bool IsIdle
    {
        get
        {
            lock (m_waiting)
                return !m_working && m_waiting.Count == 0;
        }
    }

    /// <summary>The hits of one physics frame. Those past the limit are dropped.</summary>
    public void Add(SceneObjectPart hit, IEnumerable<DamageEntry> damage, Action<SceneObjectPart, List<DamageEntry>> apply)
    {
        lock (m_waiting)
        {
            m_frame++;
            List<DamageEntry> frame = new();
            foreach (DamageEntry entry in damage)
            {
                if (m_count >= MaxWaiting)
                    break;
                entry.Frame = m_frame;
                frame.Add(entry);
                m_count++;
            }
            if (frame.Count > 0)
                m_waiting.Enqueue((hit, frame));
            if (m_working || m_waiting.Count == 0)
                return;
            m_working = true;
        }
        try
        {
            Util.FireAndForget(_ => Work(apply), null, "DamageQueue.Work");
        }
        catch (Exception e)
        {
            // What waits goes with the next hit
            m_log.LogError(e, "[DAMAGE QUEUE]: could not start a thread for collision damage");
            lock (m_waiting)
                m_working = false;
        }
    }

    private void Work(Action<SceneObjectPart, List<DamageEntry>> apply)
    {
        while (true)
        {
            SceneObjectPart hit;
            List<DamageEntry> batch = new();
            lock (m_waiting)
            {
                if (m_waiting.Count == 0)
                {
                    m_working = false;
                    return;
                }
                hit = m_waiting.Peek().Hit;
                do
                    batch.AddRange(m_waiting.Dequeue().Frame);
                while (m_waiting.Count > 0 && m_waiting.Peek().Hit == hit && batch.Count + m_waiting.Peek().Frame.Count <= MaxAtOnce);
                m_count -= batch.Count;
            }
            try
            {
                apply(hit, batch);
            }
            catch (Exception e)
            {
                m_log.LogError(e, "[DAMAGE QUEUE]: could not apply collision damage");
            }
        }
    }
}
