/*
 * Copyright (c) 2026 Legion Builds
 *
 * This Source Code Form is subject to the terms of the Mozilla Public
 * License, v. 2.0. If a copy of the MPL was not distributed with this
 * file, You can obtain one at https://mozilla.org/MPL/2.0/.
 */

using OpenMetaverse;
using OpenMetaverse.StructuredData;
using OpenSim.Framework;

namespace OpenSim.Region.CoreModules.World.LightShare;

/// <summary>
/// The storm sky shown over a region's stored environments: the day cycle in force with every sky darkened.
/// </summary>
public static class StormSky
{
    // Every storm sky has these cloud values, so a frame can be recognised without its name.
    private const float CloudShadow = 0.9f;
    private static readonly Vector3 CloudColor = new(0.18f, 0.19f, 0.22f);

    /// <summary>
    /// Part of the storm's day cycle and sky frame names. A viewer's environment editor reads the storm through the
    /// same capability as the display and sends those names back when it saves, so a save that carries this is
    /// refused.
    /// </summary>
    public const string Mark = "Storm overlay";

    public static ViewerEnvironment From(ViewerEnvironment source)
    {
        var map = (OSDMap)source.ToOSD();
        var day = new DayCycle();
        day.FromOSD((OSDMap)map["day_cycle"]);
        day.Name = Mark;

        foreach (SkyData sky in day.skyframes.Values)
        {
            sky.cloud_shadow = CloudShadow;
            sky.cloud_color = CloudColor;
            sky.cloud_scroll_rate = new Vector2(2.0f, 0.8f);
            sky.sunlight_color *= 0.25f;
            sky.ambient *= 0.45f;
            sky.haze_density = Math.Max(sky.haze_density, 2.0f);
        }

        OSDMap cycle = day.ToOSD();
        var frames = (OSDMap)cycle["frames"];
        var renamed = new Dictionary<string, string>();
        foreach (string name in day.skyframes.Keys)
        {
            renamed[name] = $"{Mark}: {name}";
            OSD frame = frames[name];
            frames.Remove(name);
            frames[renamed[name]] = frame;
        }
        foreach (OSD track in (OSDArray)cycle["tracks"])
        {
            foreach (OSD entry in (OSDArray)track)
            {
                if (entry is OSDMap key && renamed.TryGetValue(key["key_name"].AsString(), out string newName))
                    key["key_name"] = newName;
            }
        }

        map["day_cycle"] = cycle;
        // Above any stored version, so a viewer does not take the storm for the sky it already holds.
        map["env_version"] = 0x7000000 | Random.Shared.Next(0x1000000);

        var storm = new ViewerEnvironment();
        storm.FromOSD(map);
        return storm;
    }

    /// <summary>
    /// True when the data carries <see cref="Mark"/> in a map key or a string, or holds a sky with the storm's
    /// clouds: a sky frame has no name of its own, so one filed under a new key is known only by its values.
    /// </summary>
    public static bool IsCarriedBy(OSD osd)
    {
        switch (osd)
        {
            case OSDString text:
                return text.AsString().Contains(Mark, StringComparison.Ordinal);
            // foreach, not LINQ: OSDMap and OSDArray have no usable generic enumerator.
            case OSDMap map:
                if (HasStormClouds(map))
                    return true;
                foreach (KeyValuePair<string, OSD> pair in map)
                {
                    if (pair.Key.Contains(Mark, StringComparison.Ordinal) || IsCarriedBy(pair.Value))
                        return true;
                }
                return false;
            case OSDArray array:
                foreach (OSD item in array)
                {
                    if (IsCarriedBy(item))
                        return true;
                }
                return false;
            default:
                return false;
        }
    }

    private static bool HasStormClouds(OSDMap map)
    {
        if (!map.TryGetValue("cloud_shadow", out OSD shadow) || !map.TryGetValue("cloud_color", out OSD value)
            || value is not OSDArray color || color.Count < 3)
        {
            return false;
        }

        return Near(shadow, CloudShadow) && Near(color[0], CloudColor.X) && Near(color[1], CloudColor.Y)
            && Near(color[2], CloudColor.Z);
    }

    private static bool Near(OSD value, float expected) => Math.Abs((float)value.AsReal() - expected) < 0.001f;
}
