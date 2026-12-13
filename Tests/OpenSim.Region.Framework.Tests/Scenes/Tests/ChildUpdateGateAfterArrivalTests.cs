/*
 * Copyright (c) 2026, Tranquillity - OpenSimulator NGC
 * Utopia Skye LLC
 *
 * This Source Code Form is subject to the terms of the
 * Mozilla Public License, v. 2.0. If a copy of the MPL was not distributed
 * with this file, You can obtain one at http://mozilla.org/MPL/2.0/.
 */

using System.Reflection;
using Nini.Config;
using OpenMetaverse;
using OpenSim.Framework;
using OpenSim.Region.CoreModules.Framework;
using OpenSim.Region.CoreModules.Framework.EntityTransfer;
using OpenSim.Region.CoreModules.ServiceConnectorsOut.Simulation;
using OpenSim.Services.Interfaces;
using OpenSim.Tests.Common;
using Xunit;

using GridRegion = OpenSim.Services.Interfaces.GridRegion;

namespace OpenSim.Region.Framework.Scenes.Tests;

/// <summary>
/// After an avatar arrives, ScenePresence.SendInitialData stamps the time of the last child agent update and of the
/// last reprioritization. The gates in CheckForSignificantMovement (2 s between child agent updates) and
/// checkRePrioritization (the reprioritization interval) must hold from that stamp. The stamps were set 10 s and
/// 15 s in the future, and Util.EnvironmentTickCountSubtract turns a negative difference into about 2^30 ms, so
/// neither gate held after arrival. Region coordinates are ones no other test class uses: the grid data is shared
/// between classes.
/// </summary>
public class ChildUpdateGateAfterArrivalTests : OpenSimTestCase
{
    private static readonly FieldInfo NeedInitialData =
        typeof(ScenePresence).GetField("NeedInitialData", BindingFlags.NonPublic | BindingFlags.Instance);
    private static readonly FieldInfo ReprioritizationLastPosition =
        typeof(ScenePresence).GetField("m_reprioritizationLastPosition", BindingFlags.NonPublic | BindingFlags.Instance);

    public ChildUpdateGateAfterArrivalTests()
    {
        // Run asynchronous work on the calling thread: the arrival's work is done when the update returns.
        Util.FireAndForgetMethod = FireAndForgetMethod.RegressionTest;
    }

    public override void Dispose()
    {
        Util.FireAndForgetMethod = Util.DefaultFireAndForgetMethod;
    }

    private sealed class Rig
    {
        public TestScene A, B;
        public ScenePresence Presence;
        public TestClient Client;
        public int PositionUpdatesToB;
        public int ArrivedAt;
    }

    /// <summary>
    /// A with a root avatar and B next to it. A reaches B through a service
    /// that passes every call to the local connector and counts the child agent position updates sent to B.
    /// The viewer then finishes arriving in A: SendInitialData runs and opens the child agent in B.
    /// </summary>
    private static Rig Arrive(uint x, uint y)
    {
        Rig rig = new();
        LocalSimulationConnectorModule lscm = new();
        EntityTransferModule etmA = new();

        IConfigSource config = new IniConfigSource();
        IConfig modules = config.AddConfig("Modules");
        modules.Set("EntityTransferModule", etmA.Name);
        modules.Set("SimulationServices", lscm.Name);

        SceneHelpers sh = new();
        rig.A = sh.SetupScene("cugA", UUID.Random(), x, y);
        rig.B = sh.SetupScene("cugB", UUID.Random(), x + 1, y);

        // Registered first, so the local connector's own registration for A is skipped.
        rig.A.RegisterModuleInterface(StubProxy.Create<ISimulationService>((method, args) =>
        {
            if (method.Name == "UpdateAgent" && args[0] is GridRegion destination
                && destination.RegionID == rig.B.RegionInfo.RegionID && args[1] is AgentPosition)
                Interlocked.Increment(ref rig.PositionUpdatesToB);
            return (true, method.Invoke(lscm, args));
        }));

        SceneHelpers.SetupSceneModules(new Scene[] { rig.A, rig.B }, config, lscm);
        SceneHelpers.SetupSceneModules(rig.A, config, new CapabilitiesModule(), etmA);
        SceneHelpers.SetupSceneModules(rig.B, config, new CapabilitiesModule(), new EntityTransferModule());

        AgentCircuitData acd = SceneHelpers.GenerateAgentData(UUID.Random());
        rig.Client = new TestClient(acd, rig.A);
        rig.Presence = SceneHelpers.AddScenePresence(rig.A, rig.Client, acd);
        rig.Presence.AbsolutePosition = new Vector3(128, 128, 30);

        rig.ArrivedAt = Util.EnvironmentTickCount();
        rig.Presence.RegionHandShakeReply(rig.Client);
        for (int i = 0; i < 10 && (int)NeedInitialData.GetValue(rig.Presence) > 0; i++)
            rig.Presence.Update();
        Assert.Equal(-1, (int)NeedInitialData.GetValue(rig.Presence));
        // SendInitialData opened the child agent in B.
        Assert.Contains(rig.B.RegionInfo.RegionHandle, rig.Presence.KnownRegionHandles);

        rig.PositionUpdatesToB = 0;
        return rig;
    }

    /// <summary>The test only shows the gate while the gate's time has not run out since the arrival.</summary>
    private static void SkipIfSlowerThan(Rig rig, float gateMs)
    {
        if (Util.EnvironmentTickCountSubtract(rig.ArrivedAt) >= gateMs - 250)
            Assert.Skip("the arrival took too long to show the gate");
    }

    [Fact]
    public void CheckForSignificantMovement_MoveJustAfterArrival_ChildUpdateWaitsForGate()
    {
        TestHelpers.InMethod();
        Rig rig = Arrive(7950, 7950);

        // 20 m: more than the 10 m a child agent position update needs, less than the 32 m of a neighbour check.
        rig.Presence.AbsolutePosition = new Vector3(148, 128, 30);
        rig.Presence.Update();

        SkipIfSlowerThan(rig, ScenePresence.CHILDUPDATES_TIME);
        Assert.Equal(0, rig.PositionUpdatesToB);
    }

    [Fact]
    public void CheckRePrioritization_MoveJustAfterArrival_WaitsForInterval()
    {
        TestHelpers.InMethod();
        Rig rig = Arrive(7960, 7950);
        Vector3 arrival = (Vector3)ReprioritizationLastPosition.GetValue(rig.Presence);

        // Farther than any reprioritization distance (at least 32 m).
        Vector3 moved = new(228, 128, 30);
        rig.Presence.AbsolutePosition = moved;
        rig.Presence.Update();

        SkipIfSlowerThan(rig, rig.A.ReprioritizationInterval);
        Assert.Equal(arrival, (Vector3)ReprioritizationLastPosition.GetValue(rig.Presence));
    }
}
