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

public class DelinkMixedBatchTests : OpenSimTestCase
{
    [Fact]
    public void FullySeparatedLinkset_DoesNotStopTheNextRootBeingDelinked()
    {
        TestScene scene = new SceneHelpers().SetupScene();
        UUID owner = TestHelpers.ParseTail(0x1);
        SceneObjectGroup a = SceneHelpers.CreateSceneObject(2, owner, "a_", 0x10);
        SceneObjectGroup b = SceneHelpers.CreateSceneObject(2, owner, "b_", 0x20);
        scene.AddSceneObject(a);
        scene.AddSceneObject(b);
        SceneObjectPart bRoot = b.RootPart;
        SceneObjectPart bChild = b.Parts[1];
        IClientAPI client = SceneHelpers.AddScenePresence(scene, owner).ControllingClient;

        scene.DelinkObjects(new List<uint> { a.RootPart.LocalId, a.Parts[1].LocalId, bRoot.LocalId }, client);

        Assert.NotEqual(bRoot.ParentGroup.UUID, bChild.ParentGroup.UUID);
        Assert.Equal(1, bRoot.ParentGroup.PrimCount);
    }
}
