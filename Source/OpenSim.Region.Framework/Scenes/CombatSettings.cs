/* Copyright (c) 2026 Legion Builds
 *
 * This Source Code Form is subject to the terms of the Mozilla Public
 * License, v. 2.0. If a copy of the MPL was not distributed with this
 * file, You can obtain one at https://mozilla.org/MPL/2.0/.
 */

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Microsoft.Extensions.Logging;
using OpenSim.Framework;

namespace OpenSim.Region.Framework.Scenes;

/// <summary>What happens to an avatar that dies in the region; death_action's values.</summary>
public enum DeathAction
{
    TeleportHome = 0,
    TeleportToLandingPoint = 1,
    TeleportToTelehub = 2,
    None = 3,
}

/// <summary>
/// The region's Combat 2.0 settings, under SL's names (https://wiki.secondlife.com/wiki/LlGetEnv). They are kept in the
/// region's extra settings, in the database, and can be changed while the region runs. A setting nobody has set has
/// SL's default, except health_regen_rate, which keeps the rate OpenSim regions have always had.
/// </summary>
public sealed class CombatSettings
{
    /// <summary>SL's COMBAT_CHANNEL, which carries the combat log.</summary>
    public const int CombatChannel = 0x7FFFFFFE;

    private enum Kind { Boolean, Integer, Float }

    private sealed record Definition(string Name, Kind Kind, float Default, float Max, string Help);

    private static readonly Definition[] s_definitions =
    {
        new("allow_damage_adjust", Kind.Boolean, 1f, 1f, "Scripts may adjust damage in on_damage"),
        new("restrict_combat_log", Kind.Boolean, 0f, 1f, "Scripts may not write to the combat log"),
        new("restore_health", Kind.Boolean, 1f, 1f, "Health is reset to 100% on death"),
        new("invulnerability_time", Kind.Float, 0f, 3600f, "Seconds after its death in which an avatar neither deals nor takes damage"),
        new("damage_throttle", Kind.Float, 0f, float.MaxValue, "Most damage per second one source can do to one avatar; 0 for no limit"),
        new("damage_limit", Kind.Float, 0f, float.MaxValue, "Most damage of one bullet or one llDamage call; 0 for no limit"),
        new("health_regen_rate", Kind.Float, 0.5f, 100f, "Health regained per second"),
        new("death_action", Kind.Integer, 0f, 3f, "On death: 0 teleport home, 1 to the parcel's landing point, 2 to the telehub, 3 nothing"),
    };

    private static readonly ILogger m_log = LoggerProvider.CreateLogger(typeof(CombatSettings));

    private readonly Scene m_scene;
    private readonly object m_lock = new();
    // Replaced whole on a change, so the damage path reads it without a lock.
    private volatile Dictionary<string, float> m_values;

    public CombatSettings(Scene scene)
    {
        m_scene = scene;
        Dictionary<string, float> values = new();
        foreach (Definition d in s_definitions)
        {
            values[d.Name] = d.Default;
            string saved = scene.GetExtraSetting(d.Name);
            if (string.IsNullOrEmpty(saved))
                continue;
            if (TryParse(d, saved, out float value, out string error))
                values[d.Name] = value;
            else
                m_log.LogWarning("[COMBAT]: {Region}: the saved {Name} is not usable, the default applies: {Error}",
                    scene.Name, d.Name, error);
        }
        m_values = values;
    }

    public static IEnumerable<(string Name, string Help)> All => s_definitions.Select(d => (d.Name, d.Help));

    public bool AllowDamageAdjust => m_values["allow_damage_adjust"] != 0f;
    public bool RestrictCombatLog => m_values["restrict_combat_log"] != 0f;
    public bool RestoreHealth => m_values["restore_health"] != 0f;
    public float InvulnerabilityTime => m_values["invulnerability_time"];
    public float DamageThrottle => m_values["damage_throttle"];
    public float DamageLimit => m_values["damage_limit"];
    public float HealthRegenRate => m_values["health_regen_rate"];
    public DeathAction DeathAction => (DeathAction)(int)m_values["death_action"];

    /// <summary>A script's chat on this channel is refused: it is the combat log's and the region restricts that.</summary>
    public bool RefusesScriptChat(int channel) => channel == CombatChannel && RestrictCombatLog;

    /// <summary>The value as llGetEnv and the consoles give it: "1" or "0" for a switch. Null for any other name.</summary>
    public string GetText(string name)
        => name is not null && m_values.TryGetValue(name, out float value) ? Format(value) : null;

    /// <summary>Changes a setting and saves it. An exception from the data store leaves it as it was.</summary>
    public bool TrySet(string name, string text, out string error)
    {
        Definition d = Array.Find(s_definitions, x => x.Name == name);
        if (d is null)
        {
            error = $"There is no combat setting {name}";
            return false;
        }
        if (!TryParse(d, text, out float value, out error))
            return false;

        lock (m_lock)
        {
            m_scene.StoreExtraSetting(d.Name, Format(value));
            Apply(d.Name, value);
        }
        return true;
    }

    /// <summary>Puts a setting back to its default. False when there is no such setting.</summary>
    public bool Unset(string name)
    {
        Definition d = Array.Find(s_definitions, x => x.Name == name);
        if (d is null)
            return false;

        lock (m_lock)
        {
            m_scene.RemoveExtraSetting(d.Name);
            Apply(d.Name, d.Default);
        }
        return true;
    }

    private void Apply(string name, float value)
    {
        m_values = new Dictionary<string, float>(m_values) { [name] = value };
        if (name == "health_regen_rate")
            m_scene.ForEachScenePresence(sp => sp.HealRate = value);   // child agents too: one may walk in later
    }

    private static string Format(float value) => value.ToString(CultureInfo.InvariantCulture);

    private static bool TryParse(Definition d, string text, out float value, out string error)
    {
        value = 0f;
        error = null;
        text = text?.Trim() ?? string.Empty;
        switch (d.Kind)
        {
            case Kind.Boolean:
                // The forms SL's region console takes, and 1 / 0
                switch (text.ToLowerInvariant())
                {
                    case "1": case "on": case "true": case "enabled":
                        value = 1f;
                        return true;
                    case "0": case "off": case "false": case "disabled":
                        return true;
                }
                error = $"{d.Name} must be on or off";
                return false;

            case Kind.Integer:
                if (int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out int number)
                    && number >= 0 && number <= (int)d.Max)
                {
                    value = number;
                    return true;
                }
                error = $"{d.Name} must be a whole number from 0 to {(int)d.Max}";
                return false;

            default:
                if (float.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out value)
                    && float.IsFinite(value) && value >= 0f && value <= d.Max)
                    return true;
                value = 0f;
                error = d.Max == float.MaxValue
                    ? $"{d.Name} must be a number, 0 or more"
                    : $"{d.Name} must be a number from 0 to {Format(d.Max)}";
                return false;
        }
    }
}
