/*
 * Copyright (c) Contributors, http://opensimulator.org/
 * See CONTRIBUTORS.TXT for a full list of copyright holders.
 *
 * Redistribution and use in source and binary forms, with or without
 * modification, are permitted provided that the following conditions are met:
 *     * Redistributions of source code must retain the above copyright
 *       notice, this list of conditions and the following disclaimer.
 *     * Redistributions in binary form must reproduce the above copyright
 *       notice, this list of conditions and the following disclaimer in the
 *       documentation and/or other materials provided with the distribution.
 *     * Neither the name of the OpenSimulator Project nor the
 *       names of its contributors may be used to endorse or promote products
 *       derived from this software without specific prior written permission.
 *
 * THIS SOFTWARE IS PROVIDED BY THE DEVELOPERS ``AS IS'' AND ANY
 * EXPRESS OR IMPLIED WARRANTIES, INCLUDING, BUT NOT LIMITED TO, THE IMPLIED
 * WARRANTIES OF MERCHANTABILITY AND FITNESS FOR A PARTICULAR PURPOSE ARE
 * DISCLAIMED. IN NO EVENT SHALL THE CONTRIBUTORS BE LIABLE FOR ANY
 * DIRECT, INDIRECT, INCIDENTAL, SPECIAL, EXEMPLARY, OR CONSEQUENTIAL DAMAGES
 * (INCLUDING, BUT NOT LIMITED TO, PROCUREMENT OF SUBSTITUTE GOODS OR SERVICES;
 * LOSS OF USE, DATA, OR PROFITS; OR BUSINESS INTERRUPTION) HOWEVER CAUSED AND
 * ON ANY THEORY OF LIABILITY, WHETHER IN CONTRACT, STRICT LIABILITY, OR TORT
 * (INCLUDING NEGLIGENCE OR OTHERWISE) ARISING IN ANY WAY OUT OF THE USE OF THIS
 * SOFTWARE, EVEN IF ADVISED OF THE POSSIBILITY OF SUCH DAMAGE.
 */
using Nini.Config;
using OpenMetaverse;
using OpenSim.Framework;
using OpenSim.Region.CoreModules.Framework.EntityTransfer;
using OpenSim.Region.CoreModules.ServiceConnectorsOut.Simulation;
using OpenSim.Tests.Common;
using Xunit;

namespace OpenSim.Region.Framework.Scenes.Tests;

/// <summary>
/// After a far teleport from A to C, A keeps its old copy of the avatar until C calls back (release) or ReleaseWait
/// runs out, then closes it. An avatar that teleports back to A in that time arrives in that same copy: the close
/// must leave it alone. It used to close it by the agent's id, killing the arrival ("closed in A before the viewer
/// finished arriving") or the avatar that had already arrived.
/// Region coordinates are ones no other test class uses: the grid data is shared between classes.
/// </summary>
public class TeleportBackDuringCloseTests : OpenSimTestCase
{
    public TeleportBackDuringCloseTests()
    {
        Util.FireAndForgetMethod = FireAndForgetMethod.RegressionTest;
    }

    public override void Dispose()
    {
        Util.FireAndForgetMethod = Util.DefaultFireAndForgetMethod;
        base.Dispose();
    }

    private static bool WaitUntil(Func<bool> condition, TimeSpan timeout)
    {
        long deadline = Environment.TickCount64 + (long)timeout.TotalMilliseconds;
        while (!condition())
        {
            if (Environment.TickCount64 > deadline)
                return false;
            Thread.Sleep(10);
        }
        return true;
    }

    [Theory]
    [InlineData(7840, false)]   // the viewer is back in A before the wait ends
    [InlineData(7860, true)]    // the viewer is still arriving in A when the wait ends
    public void AnAvatarThatTeleportsBackBeforeTheOldCopyIsClosedIsKept(uint x, bool slowArrival)
    {
        TestHelpers.InMethod();

        EntityTransferModule etmA = new(), etmC = new();
        LocalSimulationConnectorModule lscm = new();
        IConfigSource config = new IniConfigSource();
        IConfig modules = config.AddConfig("Modules");
        modules.Set("EntityTransferModule", etmA.Name);
        modules.Set("SimulationServices", lscm.Name);

        SceneHelpers sh = new();
        TestScene a = sh.SetupScene("backA", UUID.Random(), x, 7800);
        TestScene c = sh.SetupScene("backC", UUID.Random(), x + 10, 7800);
        SceneHelpers.SetupSceneModules(a, config, etmA);
        SceneHelpers.SetupSceneModules(c, config, etmC);
        SceneHelpers.SetupSceneModules(new Scene[] { a, c }, config, lscm);

        AgentCircuitData acd = SceneHelpers.GenerateAgentData(UUID.Random());
        TestClient client = new(acd, a);
        ScenePresence sp = SceneHelpers.AddScenePresence(a, client, acd);
        sp.AbsolutePosition = new Vector3(30, 31, 32);
        UUID agent = sp.UUID;

        // C never calls back: A's wait runs to ReleaseWait, as under load
        etmA.ReleaseWait = TimeSpan.FromSeconds(3);
        a.RootAgentWait = TimeSpan.FromSeconds(10);

        bool backInA = false;
        string failure = null;
        ManualResetEventSlim returned = new(false);

        // A to C: the viewer arrives in C, then at once teleports back to A
        client.OnTestClientSendRegionTeleport += (_, _, _, _, _, _) =>
        {
            TestClient inC = new(client.RequestClientInfo(), c);
            c.AddNewAgent(inC, PresenceType.User);

            // C to A: the viewer arrives in A through the copy A still holds
            inC.OnTestClientSendRegionTeleport += (_, _, _, _, _, _) =>
                ThreadPool.UnsafeQueueUserWorkItem(_ =>
                {
                    if (slowArrival)
                        Thread.Sleep(4000);   // past A's ReleaseWait
                    client.CompleteMovement();
                    etmC.AgentArrivedAtDestination(agent);
                }, null);

            ThreadPool.UnsafeQueueUserWorkItem(_ =>
            {
                try
                {
                    inC.CompleteMovement();
                    if (!WaitUntil(() => sp.IsChildAgent && !etmA.IsInTransit(agent), TimeSpan.FromSeconds(10)))
                    {
                        failure = "A did not let go of the avatar";
                        return;
                    }
                    c.RequestTeleportLocation(inC, a.RegionInfo.RegionHandle, new Vector3(40, 41, 42), Vector3.UnitX,
                        (uint)TeleportFlags.ViaLocation);
                    ScenePresence inA = a.GetScenePresence(agent);
                    backInA = inA is not null && !inA.IsChildAgent;
                }
                catch (Exception e)
                {
                    failure = e.ToString();
                }
                finally
                {
                    returned.Set();
                }
            }, null);
        };

        a.RequestTeleportLocation(client, c.RegionInfo.RegionHandle, new Vector3(10, 11, 12), Vector3.UnitX,
            (uint)TeleportFlags.ViaLocation);

        Assert.True(returned.Wait(TimeSpan.FromSeconds(30)), "the teleport back did not finish");
        Assert.Null(failure);
        Assert.True(backInA, "the teleport back to A failed");

        // A's close of its old copy has run by now (the first teleport's call has returned): the avatar is still in A
        ScenePresence after = a.GetScenePresence(agent);
        Assert.NotNull(after);
        Assert.Same(sp, after);
        Assert.False(after.IsChildAgent);
        Assert.False(after.IsDeleted);
        Assert.Equal(ScenePresenceState.Running, after.LifecycleState);
    }
}
