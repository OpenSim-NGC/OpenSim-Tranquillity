/* Copyright (c) 2026 Legion Builds
 *
 * This Source Code Form is subject to the terms of the Mozilla Public
 * License, v. 2.0. If a copy of the MPL was not distributed with this
 * file, You can obtain one at https://mozilla.org/MPL/2.0/.
 */

using System.Reflection;
using Nini.Config;
using OpenMetaverse;
using OpenSim.Framework;
using OpenSim.Region.Framework.Interfaces;
using OpenSim.Region.Framework.Scenes;
using OpenSim.Services.Interfaces;
using OpenSim.Tests.Common;
using Xunit;

namespace OpenSim.Region.Framework.Scenes.Tests;

public class TelehubRandomSpawnTests : OpenSimTestCase
{
    [Fact]
    public void RandomRouting_UsesEverySpawnPoint()
    {
        IConfigSource config = new IniConfigSource();
        config.AddConfig("Startup").Set("SpawnPointRouting", "random");
        TestScene scene = new SceneHelpers().SetupScene("telehub", UUID.Random(), 1000, 1000, config);
        SceneObjectGroup telehub = SceneHelpers.AddSceneObject(scene);
        telehub.AbsolutePosition = new Vector3(128, 128, 30);
        for (int distance = 2; distance <= 6; distance += 2)
            scene.RegionInfo.RegionSettings.AddSpawnPoint(new SpawnPoint { Distance = distance });
        ScenePresence sp = SceneHelpers.AddScenePresence(scene, TestHelpers.ParseTail(0x1));
        typeof(ScenePresence).GetField("m_teleportFlags", BindingFlags.Instance | BindingFlags.NonPublic)
            .SetValue(sp, TeleportFlags.ViaLocation);
        MethodInfo route = typeof(ScenePresence).GetMethod("CheckAndAdjustTelehub",
            BindingFlags.Instance | BindingFlags.NonPublic);

        HashSet<Vector3> arrivals = new();
        for (int i = 0; i < 300; i++)
        {
            object[] args = { telehub, new Vector3(10, 10, 30), false };
            Assert.True((bool)route.Invoke(sp, args));
            // The position was set here, so the region must not search for ground above it.
            Assert.True((bool)args[2], "positionChanged is not set");
            arrivals.Add((Vector3)args[1]);
        }

        Assert.Equal(3, arrivals.Count);
    }
}
