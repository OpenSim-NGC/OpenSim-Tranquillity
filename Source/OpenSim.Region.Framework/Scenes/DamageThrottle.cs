/* Copyright (c) 2026 Legion Builds
 *
 * This Source Code Form is subject to the terms of the Mozilla Public
 * License, v. 2.0. If a copy of the MPL was not distributed with this
 * file, You can obtain one at https://mozilla.org/MPL/2.0/.
 */

using System;
using System.Collections.Generic;
using OpenMetaverse;

namespace OpenSim.Region.Framework.Scenes;

/// <summary>
/// damage_throttle for one target: each source has one second's worth of damage to spend on it, refilled at that
/// rate, and damage beyond it is cut off. Not locked: the target calls it under its own lock.
/// </summary>
public sealed class DamageThrottle
{
    private readonly Dictionary<UUID, (double Left, long At)> m_allowance = new();

    public void Apply(DamageEntry entry, float perSecond)
    {
        if (perSecond <= 0f || !entry.IsWeapon || entry.Amount <= 0f)
            return;

        long now = Environment.TickCount64;
        if (m_allowance.Count > 64)
        {
            // A source unheard of for a second has its full allowance again, as one never seen
            foreach (KeyValuePair<UUID, (double Left, long At)> old in m_allowance)
            {
                if (now - old.Value.At >= 1000)
                    m_allowance.Remove(old.Key);
            }
        }

        double left = perSecond;
        if (m_allowance.TryGetValue(entry.ThrottleKey, out (double Left, long At) seen))
            left = Math.Min(perSecond, seen.Left + perSecond * (now - seen.At) / 1000.0);
        if (entry.Amount > left)
            entry.Amount = (float)left;
        m_allowance[entry.ThrottleKey] = (left - entry.Amount, now);
    }
}
