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
using OpenSim.Framework.Servers;
using OpenSim.Framework.Servers.HttpServer;
using OpenSim.Region.CoreModules.Framework;
using OpenSim.Region.CoreModules.Framework.EntityTransfer;
using OpenSim.Region.CoreModules.ServiceConnectorsOut.Simulation;
using OpenSim.Services.Interfaces;
using OpenSim.Tests.Common;
using Xunit;

using GridRegion = OpenSim.Services.Interfaces.GridRegion;

namespace OpenSim.Region.Framework.Scenes.Tests;

/// <summary>
/// A logout while a neighbour is still creating the avatar's child agent. The logout closes every region the
/// avatar knows, the pending neighbour included, but that close can reach the neighbour before the neighbour has
/// stored the child's circuit: the close finds nothing and the circuit stored afterwards stays. The region that
/// asked for the child closes it again once the creation has answered. Region coordinates are ones no other test
/// class uses: the grid data is shared between classes.
/// </summary>
public class LogoutPendingChildAgentTests : OpenSimTestCase
{
    public LogoutPendingChildAgentTests()
    {
        // Run asynchronous work on the calling thread: the logout's closes are sent when the close returns.
        Util.FireAndForgetMethod = FireAndForgetMethod.RegressionTest;

        // a server (never started) for the regions' capabilities, so that closing an agent can remove its caps;
        // OpenSimTestCase removes it again before the next test
        MainServer.Instance.AddHttpServer(new BaseHttpServer(99995));
    }

    public override void Dispose()
    {
        Util.FireAndForgetMethod = Util.DefaultFireAndForgetMethod;
    }

    private sealed class Rig
    {
        public TestScene A, B;
        public EntityTransferModule EtmA;
        public ScenePresence Presence;
        public UUID User;
        public readonly List<ulong> Informs = new();
        public int ClosesToB;

        /// <summary>Runs before region A's next CreateAgent to B is passed on; cleared when it runs.</summary>
        public Action BeforeCreateAgentAtB;

        /// <summary>The answer region A sees for its next CreateAgent to B, once B has handled it; null keeps B's.</summary>
        public bool? AnswerSeenFromB;
    }

    /// <summary>
    /// A with a root avatar and B next to it. A reaches the other regions through a service that passes every call
    /// to the local connector and lets the test act just before a creation reaches B.
    /// </summary>
    private static Rig Build(uint x, uint y)
    {
        Rig rig = new() { User = UUID.Random() };
        rig.EtmA = new EntityTransferModule();
        LocalSimulationConnectorModule lscm = new();

        IConfigSource config = new IniConfigSource();
        IConfig modules = config.AddConfig("Modules");
        modules.Set("EntityTransferModule", rig.EtmA.Name);
        modules.Set("SimulationServices", lscm.Name);

        // One helper per region: a helper gives its regions one circuit table, and here each region must have its own.
        rig.A = new SceneHelpers().SetupScene("lpcA", UUID.Random(), x, y);
        rig.B = new SceneHelpers().SetupScene("lpcB", UUID.Random(), x + 1, y);

        // Registered first, so the local connector's own registration for A is skipped.
        rig.A.RegisterModuleInterface(StubProxy.Create<ISimulationService>((method, args) =>
            (true, Forward(rig, lscm, method, args))));

        // Each helper has its own grid: tell A's grid about B, as one grid would.
        rig.A.GridService.RegisterRegion(rig.A.RegionInfo.ScopeID, new GridRegion(rig.B.RegionInfo));

        SceneHelpers.SetupSceneModules(new Scene[] { rig.A, rig.B }, config, lscm);
        SceneHelpers.SetupSceneModules(rig.A, config, new CapabilitiesModule(), rig.EtmA);
        SceneHelpers.SetupSceneModules(rig.B, config, new CapabilitiesModule(), new EntityTransferModule());

        AgentCircuitData acd = SceneHelpers.GenerateAgentData(rig.User);
        TestClient client = new(acd, rig.A);
        client.OnTestClientInformClientOfNeighbour += (handle, _) =>
        {
            lock (rig.Informs)
                rig.Informs.Add(handle);
        };

        rig.Presence = SceneHelpers.AddScenePresence(rig.A, client, acd);
        rig.Presence.AbsolutePosition = new Vector3(30, 31, 32);
        rig.A.Update(4);
        rig.B.Update(4);

        // Make B a neighbour the avatar does not have yet, so the next check asks B for a child.
        rig.B.CloseAgent(rig.User, false);
        Dictionary<ulong, string> known = rig.Presence.KnownRegions;
        known.Remove(rig.B.RegionInfo.RegionHandle);
        rig.Presence.KnownRegions = known;
        lock (rig.Informs)
            rig.Informs.Clear();
        rig.ClosesToB = 0;
        return rig;
    }

    private static object Forward(Rig rig, ISimulationService inner, MethodInfo method, object[] args)
    {
        bool toB = args.Length > 1 && args[method.Name == "CreateAgent" ? 1 : 0] is GridRegion destination
            && destination.RegionID == rig.B.RegionInfo.RegionID;

        if (toB && method.Name == "CreateAgent")
        {
            Action before = rig.BeforeCreateAgentAtB;
            rig.BeforeCreateAgentAtB = null;
            before?.Invoke();
        }
        else if (toB && method.Name == "CloseAgent")
            Interlocked.Increment(ref rig.ClosesToB);

        object result = method.Invoke(inner, args);

        if (toB && method.Name == "CreateAgent" && rig.AnswerSeenFromB is bool seen)
        {
            rig.AnswerSeenFromB = null;
            if (!seen)
                args[5] = "the request timed out";
            return seen;
        }
        return result;
    }

    /// <summary>The viewer logs out, as LLUDPServer's logout handler closes it.</summary>
    private static void LogOut(Rig rig) => rig.A.CloseAgent(rig.User, false);

    [Fact]
    public void CheckChildAgents_LogoutBeforeNeighbourStoresCircuit_ClosesChildOnce()
    {
        TestHelpers.InMethod();
        Rig rig = Build(7900, 7900);
        rig.BeforeCreateAgentAtB = () => LogOut(rig);

        rig.EtmA.CheckChildAgents(rig.Presence);

        Assert.True(rig.Presence.IsDeleted, "the logout did not remove the avatar from A");
        Assert.Null(rig.B.AuthenticateHandler.GetAgentCircuitData(rig.User));
        // One close from the logout, which found nothing, and one after the creation.
        Assert.Equal(2, rig.ClosesToB);
        lock (rig.Informs)
            Assert.Empty(rig.Informs);
    }

    [Fact]
    public void CheckChildAgents_LogoutAndCreationAnswerLost_ClosesChild()
    {
        TestHelpers.InMethod();
        Rig rig = Build(7910, 7900);
        rig.BeforeCreateAgentAtB = () => LogOut(rig);
        rig.AnswerSeenFromB = false;

        rig.EtmA.CheckChildAgents(rig.Presence);

        Assert.Null(rig.B.AuthenticateHandler.GetAgentCircuitData(rig.User));
        Assert.Equal(2, rig.ClosesToB);
        lock (rig.Informs)
            Assert.Empty(rig.Informs);
    }

    [Fact]
    public void CheckChildAgents_AvatarStillInRegion_KeepsChildAndInformsViewer()
    {
        TestHelpers.InMethod();
        Rig rig = Build(7920, 7900);

        rig.EtmA.CheckChildAgents(rig.Presence);

        Assert.NotNull(rig.B.AuthenticateHandler.GetAgentCircuitData(rig.User));
        Assert.Equal(0, rig.ClosesToB);
        lock (rig.Informs)
            Assert.Equal(new[] { rig.B.RegionInfo.RegionHandle }, rig.Informs);
    }
}
