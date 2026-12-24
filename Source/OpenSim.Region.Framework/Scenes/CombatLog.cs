/* Copyright (c) 2026 Legion Builds
 *
 * This Source Code Form is subject to the terms of the Mozilla Public
 * License, v. 2.0. If a copy of the MPL was not distributed with this
 * file, You can obtain one at https://mozilla.org/MPL/2.0/.
 */

using System;
using System.Buffers;
using System.Collections.Generic;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Threading;
using Microsoft.Extensions.Logging;
using OpenMetaverse;
using OpenSim.Framework;
using OpenSim.Region.Framework.Interfaces;

namespace OpenSim.Region.Framework.Scenes;

/// <summary>
/// SL's combat log (https://wiki.secondlife.com/wiki/Combat_Log): the region says every damage and every death on
/// COMBAT_CHANNEL, region-wide, from COMBAT_LOG_ID, as JSON. As in SL the events of a moment go out together, so a
/// message is always an array. Only scripts hear it: the channel is not shown to avatars.
/// </summary>
public sealed class CombatLog
{
    /// <summary>COMBAT_LOG_ID, the key the region's own messages come from.</summary>
    public static readonly UUID SenderID = new("45e0fcfa-2268-4490-a51c-3e51bdfe80d1");
    public const string SenderName = "Combat Log";

    /// <summary>SL sends within a second of the event.</summary>
    private const int SendAfterMs = 500;
    // A busy fight goes out as several messages, so that a listener can hold and parse each one.
    private const int MaxMessageBytes = 4096;
    private const int MaxWaiting = 1000;

    // Script names as they are; everything JSON itself needs escaped still is.
    private static readonly JsonWriterOptions s_json = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
    private static readonly ILogger m_log = LoggerProvider.CreateLogger(typeof(CombatLog));

    private readonly Scene m_scene;
    private readonly object m_lock = new();
    private readonly Timer m_timer;
    private List<string> m_waiting = new();
    private int m_dropped;

    public CombatLog(Scene scene)
    {
        m_scene = scene;
        m_timer = new Timer(_ => Send(), null, Timeout.Infinite, Timeout.Infinite);
    }

    /// <summary>A DAMAGE event for each entry that did, or was meant to do, something.</summary>
    public void Damage(UUID target, List<DamageEntry> batch)
    {
        foreach (DamageEntry entry in batch)
        {
            if (!float.IsFinite(entry.Amount) || !float.IsFinite(entry.OriginalDamage)
                || (entry.Amount == 0f && entry.OriginalDamage == 0f))
                continue;

            // An event has to fit in a message: of too many adjustments, the last ones are kept
            List<DamageEntry.Modification> modifications = entry.Modifications;
            string text = Write(json => WriteDamage(json, target, entry, modifications));
            while (modifications?.Count > 0 && Encoding.UTF8.GetByteCount(text) > MaxMessageBytes - 2)
            {
                modifications = modifications.GetRange((modifications.Count + 1) / 2, modifications.Count / 2);
                text = Write(json => WriteDamage(json, target, entry, modifications));
            }
            Add(text);
        }
    }

    private static void WriteDamage(Utf8JsonWriter json, UUID target, DamageEntry entry, List<DamageEntry.Modification> modifications)
    {
        json.WriteNumber("damage", entry.Amount);
        json.WriteString("event", "DAMAGE");
        json.WriteNumber("initial", entry.OriginalDamage);
        if (modifications?.Count > 0)
            WriteModifications(json, modifications);
        WriteParties(json, entry, target, null);
    }

    /// <summary>A DEATH event; <paramref name="entry"/> is the damage that killed.</summary>
    public void Death(UUID target, Vector3 targetPosition, DamageEntry entry)
        => Add(Write(json =>
        {
            json.WriteString("event", "DEATH");
            WriteParties(json, entry, target, targetPosition);
        }));

    // SL's order of keys. The positions are a DEATH's only.
    private static void WriteParties(Utf8JsonWriter json, DamageEntry entry, UUID target, Vector3? targetPosition)
    {
        json.WriteString("owner", entry.SourceOwner.ToString());
        json.WriteString("rezzer", entry.SourceRezzer.ToString());
        json.WriteString("source", entry.SourceObject.ToString());
        if (targetPosition.HasValue)
            WritePosition(json, "source_pos", entry.SourcePosition);
        json.WriteString("target", target.ToString());
        if (targetPosition.HasValue)
            WritePosition(json, "target_pos", targetPosition.Value);
        json.WriteNumber("type", entry.DamageType);
    }

    private static void WritePosition(Utf8JsonWriter json, string key, Vector3 pos)
    {
        if (!pos.IsFinite())
            pos = Vector3.Zero;
        json.WriteStartArray(key);
        json.WriteNumberValue(pos.X);
        json.WriteNumberValue(pos.Y);
        json.WriteNumberValue(pos.Z);
        json.WriteEndArray();
    }

    /// <summary>One element for each prim that adjusted the damage, with each adjustment its scripts made.</summary>
    private static void WriteModifications(Utf8JsonWriter json, List<DamageEntry.Modification> modifications)
    {
        List<UUID> prims = new();
        foreach (DamageEntry.Modification m in modifications)
        {
            if (!prims.Contains(m.Prim))
                prims.Add(m.Prim);
        }

        json.WriteStartArray("modifications");
        foreach (UUID prim in prims)
        {
            json.WriteStartObject();
            json.WriteStartArray("events");
            foreach (DamageEntry.Modification m in modifications)
            {
                if (m.Prim != prim)
                    continue;
                json.WriteStartObject();
                json.WriteNumber("new_damage", m.NewDamage);
                json.WriteString("script", m.Script);
                json.WriteEndObject();
            }
            json.WriteEndArray();
            json.WriteString("task_id", prim.ToString());
            json.WriteEndObject();
        }
        json.WriteEndArray();
    }

    private static string Write(Action<Utf8JsonWriter> write)
    {
        ArrayBufferWriter<byte> buffer = new(400);
        using (Utf8JsonWriter json = new(buffer, s_json))
        {
            json.WriteStartObject();
            write(json);
            json.WriteEndObject();
        }
        return Encoding.UTF8.GetString(buffer.WrittenSpan);
    }

    private void Add(string text)
    {
        lock (m_lock)
        {
            if (m_waiting.Count >= MaxWaiting)
            {
                m_dropped++;
                return;
            }
            m_waiting.Add(text);
            if (m_waiting.Count == 1)
                m_timer.Change(SendAfterMs, Timeout.Infinite);
        }
    }

    private void Send()
    {
        List<string> events;
        int dropped;
        lock (m_lock)
        {
            events = m_waiting;
            m_waiting = new List<string>();
            dropped = m_dropped;
            m_dropped = 0;
        }
        if (dropped > 0)
            m_log.LogWarning("[COMBAT LOG]: {Region}: {Count} events in half a second were too many and are not in the log",
                m_scene.Name, dropped);

        // On a timer's thread, where an exception would end the process
        try
        {
            IWorldComm comm = m_scene.RequestModuleInterface<IWorldComm>();
            if (comm is null)
                return;

            StringBuilder message = new("[");
            int bytes = 2;
            foreach (string text in events)
            {
                int size = Encoding.UTF8.GetByteCount(text) + 1;
                if (message.Length > 1 && bytes + size > MaxMessageBytes)
                {
                    Say(comm, message);
                    bytes = 2;
                }
                if (message.Length > 1)
                    message.Append(',');
                message.Append(text);
                bytes += size;
            }
            if (message.Length > 1)
                Say(comm, message);
        }
        catch (Exception e)
        {
            m_log.LogError(e, "[COMBAT LOG]: {Region}: could not send the log", m_scene.Name);
        }
    }

    private static void Say(IWorldComm comm, StringBuilder message)
    {
        comm.DeliverMessage(ChatTypeEnum.Region, CombatSettings.CombatChannel, SenderName, SenderID,
            message.Append(']').ToString());
        message.Clear().Append('[');
    }
}
