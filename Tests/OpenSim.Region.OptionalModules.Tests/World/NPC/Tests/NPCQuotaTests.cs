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

namespace OpenSim.Region.OptionalModules.World.NPC.Tests;

public class NPCQuotaTests : OpenSimTestCase
{
    [Fact]
    public void RootNpcCount_DoesNotIncludeHumanAvatars()
    {
        TestScene scene = new SceneHelpers().SetupScene();
        SceneHelpers.AddScenePresence(scene, TestHelpers.ParseTail(0x1));
        SceneHelpers.AddScenePresence(scene, TestHelpers.ParseTail(0x2));

        Assert.Equal(2, scene.GetRootAgentCount());
        Assert.Equal(0, scene.GetRootNPCCount());
    }
}
