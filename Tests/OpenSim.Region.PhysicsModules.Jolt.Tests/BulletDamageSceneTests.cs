/* Copyright (c) 2026 Legion Builds
 *
 * This Source Code Form is subject to the terms of the Mozilla Public
 * License, v. 2.0. If a copy of the MPL was not distributed with this
 * file, You can obtain one at https://mozilla.org/MPL/2.0/.
 */

using OpenMetaverse;
using OpenSim.Framework;
using OpenSim.Region.Framework.Scenes;
using OpenSim.Tests.Common;
using Xunit;
using static OpenSim.Region.PhysicsModules.Jolt.Tests.MeshShapesTodayTests;

namespace OpenSim.Region.PhysicsModules.Jolt.Tests;

/// <summary>
/// Object damage by collision with Jolt; BulletDamageTests has the same for ubODE and BulletSim. Serial with the other
/// native tests.
/// </summary>
[Collection(JoltNativeSerial.Name)]
[DeleteScratchFolders]
public class BulletDamageSceneTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_bullet_without_a_script_damages_what_it_hits(bool damageSetWhilePhysical)
    {
        JoltScene jolt = NewScene(Scratch());
        try
        {
            TestScene scene = new SceneHelpers().SetupScene();
            scene.PhysicsScene = jolt;
            BulletHelpers.ABulletWithoutAScriptDamagesWhatItHits(scene, damageSetWhilePhysical);
        }
        finally
        {
            jolt.Dispose();
        }
    }
}
