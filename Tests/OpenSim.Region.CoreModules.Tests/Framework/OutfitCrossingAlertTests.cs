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

namespace OpenSim.Region.CoreModules.Framework.EntityTransfer.Tests;

public class OutfitCrossingAlertTests : OpenSimTestCase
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
    public void RefusedOutfit_OnCrossing_TellsTheViewer()
    {
        IConfigSource config = new IniConfigSource();
        config.AddConfig("Modules").Set("EntityTransferModule", "BasicEntityTransferModule");
        TestScene scene = new SceneHelpers().SetupScene();
        EntityTransferModule etm = new();
        SceneHelpers.SetupSceneModules(scene, config, etm);
        ScenePresence sp = SceneHelpers.AddScenePresence(scene, TestHelpers.ParseTail(0x1));
        sp.Appearance.SetWearable(AvatarAppearance.MAXWEARABLE_PV7, new AvatarWearable(UUID.Random(), UUID.Random()));
        List<string> alerts = new();
        ((TestClient)sp.ControllingClient).OnReceivedAlertMessage += alerts.Add;

        SetSceneField(scene, "m_GridService", StubProxy.Create<IGridService>((m, a) =>
            m.Name == nameof(IGridService.GetRegionByPosition)
                ? (true, new GridRegion { RegionName = "Next", RegionLocX = 256256, RegionLocY = 256000 })
                : (false, null)));
        SetSceneField(scene, "m_simulationService", StubProxy.Create<ISimulationService>((m, a) =>
        {
            if (m.Name != nameof(ISimulationService.QueryAccess))
                return (false, null);
            ((EntityTransferContext)a[6]).OutboundVersion = 0.7f;
            a[7] = string.Empty;
            return (true, true);
        }));

        etm.CrossAsync(sp, false);

        Assert.Single(alerts);
    }
}
