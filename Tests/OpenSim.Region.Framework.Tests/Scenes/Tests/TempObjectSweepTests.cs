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

public class TempObjectSweepTests : OpenSimTestCase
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

    private static SceneObjectGroup AddExpiredTempObject(Scene scene, int tail)
    {
        SceneObjectGroup sog = SceneHelpers.CreateSceneObject(1, TestHelpers.ParseTail(0x1), tail);
        scene.AddSceneObject(sog);
        sog.RootPart.AddFlag(PrimFlags.TemporaryOnRez);
        sog.RootPart.Expires = DateTime.UtcNow.AddMinutes(-1);
        return sog;
    }

    [Fact]
    public void SweepThatThrows_DoesNotStopLaterSweeps()
    {
        IConfigSource config = new IniConfigSource();
        config.AddConfig("Startup").Set("UpdateTempCleaningEveryNSeconds", 1);
        TestScene scene = new SceneHelpers().SetupScene("sweep", UUID.Random(), 1000, 1000, config);
        ISimulationDataService real = scene.SimulationDataService;
        SetSceneField(scene, "m_SimulationDataService", StubProxy.Create<ISimulationDataService>((m, a) =>
            m.Name == nameof(ISimulationDataService.RemoveObject)
                ? throw new InvalidOperationException("storage unavailable")
                : (false, null)));
        AddExpiredTempObject(scene, 0x10);
        Record.Exception(() => scene.Update(2));

        SetSceneField(scene, "m_SimulationDataService", real);
        SceneObjectGroup later = AddExpiredTempObject(scene, 0x20);
        scene.Update(2);

        Assert.Null(scene.GetSceneObjectGroup(later.UUID));
    }
}
