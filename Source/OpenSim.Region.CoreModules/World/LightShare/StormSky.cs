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
/// A built-in weather sky: the given day cycle with every sky darkened. The console shows it as the weather.
/// </summary>
public static class StormSky
{
    public static ViewerEnvironment From(ViewerEnvironment source)
    {
        var map = (OSDMap)source.ToOSD();
        var day = new DayCycle();
        day.FromOSD((OSDMap)map["day_cycle"]);
        day.Name = "Storm";

        foreach (SkyData sky in day.skyframes.Values)
        {
            sky.cloud_shadow = 0.9f;
            sky.cloud_color = new Vector3(0.18f, 0.19f, 0.22f);
            sky.cloud_scroll_rate = new Vector2(2.0f, 0.8f);
            sky.sunlight_color *= 0.25f;
            sky.ambient *= 0.45f;
            sky.haze_density = Math.Max(sky.haze_density, 2.0f);
        }

        map["day_cycle"] = day.ToOSD();
        var storm = new ViewerEnvironment();
        storm.FromOSD(map);
        return storm;
    }
}
