/*
 * Copyright (c) 2026, Tranquillity - OpenSimulator NGC
 * Utopia Skye LLC
 *
 * This Source Code Form is subject to the terms of the
 * Mozilla Public License, v. 2.0. If a copy of the MPL was not distributed
 * with this file, You can obtain one at http://mozilla.org/MPL/2.0/.
 */

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using OpenMetaverse;
using OpenSim.Framework;
using OpenSim.Region.Framework.Scenes;
using Xunit;

namespace OpenSim.Tests.Common;

/// <summary>
/// A physical, scriptless object that carries damage falls on an object that handles damage. Run with each physics
/// engine: the engine has to report the hit although no script asked for the bullet's collisions.
/// </summary>
public static class BulletHelpers
{
    public static void ABulletWithoutAScriptDamagesWhatItHits(Scene scene, bool damageSetWhilePhysical)
    {
        scene.RegionInfo.RegionSettings.AllowDamage = true;
        SceneObjectGroup target = Box(scene, "target", new Vector3(128f, 128f, 40f), 4f);
        target.RootPart.SetScriptEvents(UUID.Random(), (ulong)scriptEvents.final_damage);
        Assert.True(target.IsDamageable);

        List<DamageEntry> landed = new();
        scene.EventManager.OnObjectDamageApplied += (hit, batch) =>
        {
            Assert.Same(target, hit);
            lock (landed)
                landed.AddRange(batch);
        };

        SceneObjectGroup bullet = Box(scene, "bullet", new Vector3(128f, 128f, 44f), 0.5f);
        bullet.RootPart.CollisionSoundType = -1;   // llCollisionSound("", 0): with sounds on, collisions are reported anyway
        if (!damageSetWhilePhysical)
            bullet.SetCollisionDamage(35f, 6);
        bullet.ScriptSetPhysicsStatus(true);
        if (damageSetWhilePhysical)
            bullet.SetCollisionDamage(35f, 6);

        // ubODE steps by the clock, so this runs in real time; the fall takes under a second
        Stopwatch clock = Stopwatch.StartNew();
        while (!bullet.IsDeleted && clock.ElapsedMilliseconds < 20000)
        {
            scene.PhysicsScene.Simulate(0.0909f);
            Thread.Sleep(20);
        }

        Assert.True(bullet.IsDeleted, "the bullet was not spent; it is at " + bullet.AbsolutePosition);
        // the damage is applied outside the physics step
        while (clock.ElapsedMilliseconds < 25000)
        {
            lock (landed)
            {
                if (landed.Count > 0)
                    break;
            }
            Thread.Sleep(10);
        }
        lock (landed)
        {
            DamageEntry d = Assert.Single(landed);
            Assert.Equal((bullet.UUID, 35f, 6), (d.SourceObject, d.Amount, d.DamageType));
        }
    }

    private static SceneObjectGroup Box(Scene scene, string name, Vector3 at, float size)
    {
        SceneObjectGroup sog = new(SceneHelpers.CreateSceneObjectPart(name, UUID.Random(), UUID.Random()));
        sog.RootPart.Shape = PrimitiveBaseShape.CreateBox();
        sog.RootPart.Scale = new Vector3(size, size, size);
        sog.AbsolutePosition = at;
        scene.AddNewSceneObject(sog, false);
        return sog;
    }
}
