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
using GridRegion = OpenSim.Services.Interfaces.GridRegion;

namespace OpenSim.Region.Framework.Scenes.Tests;

public class CloseChildAgentConnectionsTests : OpenSimTestCase
{
    public override void SetUp()
    {
        base.SetUp();
        Util.FireAndForgetMethod = FireAndForgetMethod.None;
    }

    public override void Dispose()
    {
        Util.FireAndForgetMethod = Util.DefaultFireAndForgetMethod;
        base.Dispose();
    }

    private static void SetSceneField(Scene scene, string name, object value)
        => typeof(Scene).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic).SetValue(scene, value);

    [Fact]
    public void MissingNeighbour_DoesNotStopTheClosesAfterIt()
    {
        TestScene scene = new SceneHelpers().SetupScene();
        List<string> closed = new();
        SetSceneField(scene, "m_GridService", StubProxy.Create<IGridService>((m, a) =>
            m.Name == nameof(IGridService.GetRegionByHandle) && (ulong)a[1] == 2UL
                ? (true, new GridRegion { RegionName = "Present" })
                : (false, null)));
        SetSceneField(scene, "m_simulationService", StubProxy.Create<ISimulationService>((m, a) =>
        {
            if (m.Name != nameof(ISimulationService.CloseAgent))
                return (false, null);
            closed.Add(((GridRegion)a[0]).RegionName);
            return (true, true);
        }));

        scene.SceneGridService.SendCloseChildAgentConnections(UUID.Random(), "auth", new List<ulong> { 1UL, 2UL });

        Assert.Equal(new[] { "Present" }, closed);
    }
}
