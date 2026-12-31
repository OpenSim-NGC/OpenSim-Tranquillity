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

using System.Threading;
using System.Threading.Tasks;
using System.Reflection;
using OpenSim.Framework;
using OpenSim.Region.CoreModules.Framework.EntityTransfer;
using OpenSim.Region.CoreModules.Framework.InventoryAccess;
using OpenSim.Region.CoreModules.ServiceConnectorsOut.Simulation;
using OpenSim.Region.CoreModules.World.Permissions;
using OpenSim.Region.Framework.Interfaces;
using OpenSim.Region.PhysicsModules.BasicPhysics;
using OpenSim.Region.PhysicsModules.SharedBase;
using OpenSim.Services.Interfaces;
using OpenSim.Tests.Common;

namespace OpenSim.Region.Framework.Scenes.Tests
{
    /// <summary>
    /// Tests derez of scene objects.
    /// </summary>
    /// <remarks>
    /// This is at a level above the SceneObjectBasicTests, which act on the scene directly.
    /// TODO: These tests are incomplete - need to test more kinds of derez (e.g. return object).
    /// </remarks>
    public class SceneObjectDeRezTests : OpenSimTestCase
    {
        public SceneObjectDeRezTests()
        {
            // Don't allow tests to be bamboozled by asynchronous events.  Execute everything on the same thread.
            // This facility was added after the original async delete tests were written, so it may be possible now
            // to not bother explicitly disabling their async (since everything will be running sync).
            Util.FireAndForgetMethod = FireAndForgetMethod.RegressionTest;
        }

        public override void Dispose()
        {
            // We must set this back afterwards, otherwise later tests will fail since they're expecting multiple
            // threads.  Possibly, later tests should be rewritten so none of them require async stuff (which regression
            // tests really shouldn't).
            Util.FireAndForgetMethod = Util.DefaultFireAndForgetMethod;
        }

        /// <summary>
        /// Test deleting an object from a scene.
        /// </summary>
        [Fact]
        public void TestDeRezSceneObject()
        {
            TestHelpers.InMethod();

            UUID userId = UUID.Parse("10000000-0000-0000-0000-000000000001");

            TestScene scene = new SceneHelpers().SetupScene();
            IConfigSource configSource = new IniConfigSource();
            IConfig config = configSource.AddConfig("Startup");
            config.Set("serverside_object_permissions", true);
            SceneHelpers.SetupSceneModules(scene, configSource, new object[] { new DefaultPermissionsModule() });
            IClientAPI client = SceneHelpers.AddScenePresence(scene, userId).ControllingClient;

            // Turn off the timer on the async sog deleter - we'll crank it by hand for this test.
            AsyncSceneObjectGroupDeleter sogd = scene.SceneObjectGroupDeleter;
            sogd.Enabled = false;

            SceneObjectGroup so = SceneHelpers.AddSceneObject(scene, "so1", userId);
            uint soLocalId = so.LocalId;

            List<uint> localIds = new List<uint>();
            localIds.Add(so.LocalId);
            scene.DeRezObjects(client, localIds, UUID.Zero, DeRezAction.Delete, UUID.Zero);

            // Without an inventory module there is no delivery, so the object stays live.
            SceneObjectPart retrievedPart = scene.GetSceneObjectPart(so.LocalId);
            Assert.Same(so, retrievedPart.ParentGroup);

            sogd.InventoryDeQueueAndDelete();

            Assert.Same(so, scene.GetSceneObjectPart(so.LocalId)?.ParentGroup);
        }

        [Fact]
        public void DeRezObjects_UnknownLocalId_KillsItForTheRequesterOnly()
        {
            UUID userId = UUID.Parse("10000000-0000-0000-0000-000000000001");
            UUID otherId = UUID.Parse("10000000-0000-0000-0000-000000000002");

            TestScene scene = new SceneHelpers().SetupScene();
            IConfigSource configSource = new IniConfigSource();
            IConfig config = configSource.AddConfig("Startup");
            config.Set("serverside_object_permissions", true);
            SceneHelpers.SetupSceneModules(scene, configSource, new object[] { new DefaultPermissionsModule() });
            TestClient client = (TestClient)SceneHelpers.AddScenePresence(scene, userId).ControllingClient;
            TestClient other = (TestClient)SceneHelpers.AddScenePresence(scene, otherId).ControllingClient;

            uint ghostId = 0x7fff0001;
            Assert.Null(scene.GetSceneObjectPart(ghostId));
            client.ReceivedKills.Clear();
            other.ReceivedKills.Clear();

            scene.DeRezObjects(client, new List<uint> { ghostId }, UUID.Zero, DeRezAction.Delete, UUID.Zero);

            Assert.Equal(new List<uint> { ghostId }, client.ReceivedKills);
            Assert.Empty(other.ReceivedKills);
        }

        [Fact]
        public void DeRezObjects_RootAlreadyBeingDeleted_KillsItForTheRequesterOnly()
        {
            UUID userId = UUID.Parse("10000000-0000-0000-0000-000000000001");
            UUID otherId = UUID.Parse("10000000-0000-0000-0000-000000000002");

            TestScene scene = new SceneHelpers().SetupScene();
            IConfigSource configSource = new IniConfigSource();
            IConfig config = configSource.AddConfig("Startup");
            config.Set("serverside_object_permissions", true);
            SceneHelpers.SetupSceneModules(scene, configSource, new object[] { new DefaultPermissionsModule() });
            TestClient client = (TestClient)SceneHelpers.AddScenePresence(scene, userId).ControllingClient;
            TestClient other = (TestClient)SceneHelpers.AddScenePresence(scene, otherId).ControllingClient;

            // No inventory access module: the deleter cannot copy the object to inventory, so the group stays
            // registered and live rather than being marked deleted without a delivery.
            AsyncSceneObjectGroupDeleter sogd = scene.SceneObjectGroupDeleter;
            sogd.Enabled = false;

            SceneObjectGroup so = SceneHelpers.AddSceneObject(scene, "so1", userId);
            uint soLocalId = so.LocalId;
            scene.DeRezObjects(client, new List<uint> { soLocalId }, UUID.Zero, DeRezAction.Delete, UUID.Zero);
            Assert.False(so.IsDeleted);
            Assert.Same(so, scene.SceneGraph.GetGroupByPrim(soLocalId));

            // Exercise the already-deleted path explicitly after checking the failed delivery above.
            so.DeleteGroupFromScene(false);
            client.ReceivedKills.Clear();
            other.ReceivedKills.Clear();

            scene.DeRezObjects(client, new List<uint> { soLocalId }, UUID.Zero, DeRezAction.Delete, UUID.Zero);

            Assert.Equal(new List<uint> { soLocalId }, client.ReceivedKills);
            Assert.Empty(other.ReceivedKills);
        }

        [Fact]
        public void DeRezObjects_ChildPrimDoesNotKillOrDeleteGroup()
        {
            UUID userId = UUID.Parse("10000000-0000-0000-0000-000000000001");
            UUID otherId = UUID.Parse("10000000-0000-0000-0000-000000000002");

            TestScene scene = new SceneHelpers().SetupScene();
            IConfigSource configSource = new IniConfigSource();
            IConfig config = configSource.AddConfig("Startup");
            config.Set("serverside_object_permissions", true);
            SceneHelpers.SetupSceneModules(scene, configSource, new object[] { new DefaultPermissionsModule() });
            TestClient client = (TestClient)SceneHelpers.AddScenePresence(scene, userId).ControllingClient;
            TestClient other = (TestClient)SceneHelpers.AddScenePresence(scene, otherId).ControllingClient;
            scene.SceneObjectGroupDeleter.Enabled = false;
            SceneObjectGroup so = SceneHelpers.AddSceneObject(scene, 2, userId, "linkset", 0x10);
            uint childId = so.Parts[1].LocalId;
            client.ReceivedKills.Clear();
            other.ReceivedKills.Clear();

            scene.DeRezObjects(client, new List<uint> { childId }, UUID.Zero, DeRezAction.Delete, UUID.Zero);

            Assert.DoesNotContain(childId, client.ReceivedKills);
            Assert.Empty(other.ReceivedKills);
            Assert.False(so.IsDeleted);
            Assert.Same(so, scene.SceneGraph.GetGroupByPrim(childId));
        }

        private static SceneObjectGroup AddAttachment(TestScene scene, UUID ownerId)
        {
            SceneObjectGroup so = SceneHelpers.AddSceneObject(scene, "att1", ownerId);
            so.IsAttachment = true;
            so.AttachedAvatar = ownerId;
            so.AttachmentPoint = (uint)AttachmentPoint.Chest;
            return so;
        }

        [Theory]
        [InlineData(DeRezAction.Delete)]
        [InlineData(DeRezAction.Return)]
        public void DeRezObjects_GodOnAnotherAvatarsAttachmentWithoutPermissionsModule_LeavesItAttached(DeRezAction action)
        {
            UUID godId = UUID.Parse("10000000-0000-0000-0000-000000000001");
            UUID ownerId = UUID.Parse("20000000-0000-0000-0000-000000000001");

            // No permissions module: every permission check answers yes.
            TestScene scene = new SceneHelpers().SetupScene();
            ScenePresence god = SceneHelpers.AddScenePresence(scene, godId);
            god.IsGod = true;
            SceneHelpers.AddScenePresence(scene, ownerId);
            scene.SceneObjectGroupDeleter.Enabled = false;
            SceneObjectGroup so = AddAttachment(scene, ownerId);

            scene.DeRezObjects(god.ControllingClient, new List<uint> { so.LocalId }, UUID.Zero, action, UUID.Zero);

            Assert.False(so.IsDeleted, $"a god's {action} removed an attachment from its wearer");
        }

        [Theory]
        [InlineData(DeRezAction.Delete)]
        [InlineData(DeRezAction.Return)]
        public void DeRezObjects_GodOnAnotherAvatarsAttachmentWithDefaultPermissions_LeavesItAttached(DeRezAction action)
        {
            UUID godId = UUID.Parse("10000000-0000-0000-0000-000000000001");
            UUID ownerId = UUID.Parse("20000000-0000-0000-0000-000000000001");

            TestScene scene = new SceneHelpers().SetupScene();
            IConfigSource configSource = new IniConfigSource();
            IConfig config = configSource.AddConfig("Startup");
            config.Set("serverside_object_permissions", true);
            SceneHelpers.SetupSceneModules(scene, configSource, new object[] { new DefaultPermissionsModule() });
            ScenePresence god = SceneHelpers.AddScenePresence(scene, godId);
            god.IsGod = true;
            SceneHelpers.AddScenePresence(scene, ownerId);
            scene.SceneObjectGroupDeleter.Enabled = false;
            SceneObjectGroup so = AddAttachment(scene, ownerId);

            scene.DeRezObjects(god.ControllingClient, new List<uint> { so.LocalId }, UUID.Zero, action, UUID.Zero);

            Assert.False(so.IsDeleted);
        }

        [Fact]
        public void DeRezObjects_NonGodOnAnotherAvatarsAttachment_LeavesItAttached()
        {
            UUID userId = UUID.Parse("10000000-0000-0000-0000-000000000001");
            UUID ownerId = UUID.Parse("20000000-0000-0000-0000-000000000001");

            TestScene scene = new SceneHelpers().SetupScene();
            ScenePresence user = SceneHelpers.AddScenePresence(scene, userId);
            SceneHelpers.AddScenePresence(scene, ownerId);
            scene.SceneObjectGroupDeleter.Enabled = false;
            SceneObjectGroup so = AddAttachment(scene, ownerId);

            scene.DeRezObjects(user.ControllingClient, new List<uint> { so.LocalId }, UUID.Zero, DeRezAction.Delete, UUID.Zero);

            Assert.False(so.IsDeleted);
        }

        [Fact]
        public void DeRezObjects_ReturnOfAnAttachmentWithoutAClient_LeavesItAttached()
        {
            UUID ownerId = UUID.Parse("20000000-0000-0000-0000-000000000001");

            TestScene scene = new SceneHelpers().SetupScene();
            SceneHelpers.AddScenePresence(scene, ownerId);
            scene.SceneObjectGroupDeleter.Enabled = false;
            SceneObjectGroup so = AddAttachment(scene, ownerId);

            scene.DeRezObjects(null!, new List<uint> { so.LocalId }, UUID.Zero, DeRezAction.Return, UUID.Zero, false);

            Assert.False(so.IsDeleted);
        }

        /// <summary>
        /// Test that child and root agents correctly receive KillObject notifications.
        /// </summary>
        [Fact]
        public void TestDeRezSceneObjectToAgents()
        {
            TestHelpers.InMethod();
//            TestHelpers.EnableLogging();

            SceneHelpers sh = new SceneHelpers();
            TestScene sceneA = sh.SetupScene("sceneA", TestHelpers.ParseTail(0x100), 1000, 1000);
            TestScene sceneB = sh.SetupScene("sceneB", TestHelpers.ParseTail(0x200), 1000, 999);

            // We need this so that the creation of the root client for userB in sceneB can trigger the creation of a child client in sceneA
            LocalSimulationConnectorModule lscm = new LocalSimulationConnectorModule();
            EntityTransferModule etmB = new EntityTransferModule();
            IConfigSource config = new IniConfigSource();
            IConfig modulesConfig = config.AddConfig("Modules");
            modulesConfig.Set("EntityTransferModule", etmB.Name);
            modulesConfig.Set("SimulationServices", lscm.Name);
            SceneHelpers.SetupSceneModules(new Scene[] { sceneA, sceneB }, config, lscm);
            SceneHelpers.SetupSceneModules(sceneB, config, etmB);

            // We need this for derez
            //SceneHelpers.SetupSceneModules(sceneA, new PermissionsModule());

            UserAccount uaA = UserAccountHelpers.CreateUserWithInventory(sceneA, "Andy", "AAA", 0x1, "");
            UserAccount uaB = UserAccountHelpers.CreateUserWithInventory(sceneA, "Brian", "BBB", 0x2, "");

            TestClient clientA = (TestClient)SceneHelpers.AddScenePresence(sceneA, uaA).ControllingClient;

            // This is the more long-winded route we have to take to get a child client created for userB in sceneA
            // rather than just calling AddScenePresence() as for userA
            AgentCircuitData acd = SceneHelpers.GenerateAgentData(uaB);
            TestClient clientB = new TestClient(acd, sceneB);
            List<TestClient> childClientsB = new List<TestClient>();
            EntityTransferHelpers.SetupInformClientOfNeighbourTriggersNeighbourClientCreate(clientB, childClientsB);

            SceneHelpers.AddScenePresence(sceneB, clientB, acd);

            SceneObjectGroup so = SceneHelpers.AddSceneObject(sceneA);
            uint soLocalId = so.LocalId;

            sceneA.DeleteSceneObject(so, false);
        }

        /// <summary>
        /// Test deleting an object from a scene where the deleter is not the owner
        /// </summary>
        /// <remarks>
        /// This test assumes that the deleter is not a god.
        /// </remarks>
        [Fact]
        public void TestDeRezSceneObjectNotOwner()
        {
            TestHelpers.InMethod();
//            TestHelpers.EnableLogging();

            UUID userId = UUID.Parse("10000000-0000-0000-0000-000000000001");
            UUID objectOwnerId = UUID.Parse("20000000-0000-0000-0000-000000000001");

            TestScene scene = new SceneHelpers().SetupScene();
            IConfigSource configSource = new IniConfigSource();
            IConfig config = configSource.AddConfig("Startup");
            config.Set("serverside_object_permissions", true);
            SceneHelpers.SetupSceneModules(scene, configSource, new object[] { new DefaultPermissionsModule() });
            IClientAPI client = SceneHelpers.AddScenePresence(scene, userId).ControllingClient;

            // Turn off the timer on the async sog deleter - we'll crank it by hand for this test.
            AsyncSceneObjectGroupDeleter sogd = scene.SceneObjectGroupDeleter;
            sogd.Enabled = false;

            SceneObjectPart part
                = new SceneObjectPart(objectOwnerId, PrimitiveBaseShape.Default, Vector3.Zero, Quaternion.Identity, Vector3.Zero);
            part.Name = "obj1";
            scene.AddNewSceneObject(new SceneObjectGroup(part), false);
            List<uint> localIds = new List<uint>();
            localIds.Add(part.LocalId);

            scene.DeRezObjects(client, localIds, UUID.Zero, DeRezAction.Delete, UUID.Zero);
            sogd.InventoryDeQueueAndDelete();

            // Object should still be in the scene.
            SceneObjectPart retrievedPart = scene.GetSceneObjectPart(part.LocalId);
            Assert.Equal(part.UUID, retrievedPart.UUID);
        }

        /// <summary>
        /// Test deleting an object asynchronously to user inventory.
        /// </summary>
        [Fact]
        public async Task TestDeleteSceneObjectAsyncToUserInventory()
        {
            TestHelpers.InMethod();
//            TestHelpers.EnableLogging();

            UUID agentId = UUID.Parse("00000000-0000-0000-0000-000000000001");
            string myObjectName = "Fred";

            TestScene scene = new SceneHelpers().SetupScene();

            IConfigSource configSource = new IniConfigSource();
            IConfig config = configSource.AddConfig("Modules");
            config.Set("InventoryAccessModule", "BasicInventoryAccessModule");
            BlockingInventoryAccessModule inventoryAccess = new();
            SceneHelpers.SetupSceneModules(
                scene, configSource, new object[] { inventoryAccess });

            SceneHelpers.SetupSceneModules(scene, new object[] { });

            // Exercise the normal drain path; the blocking module holds the first copy open for the duplicate assertion.
            scene.SceneObjectGroupDeleter.Enabled = true;

            SceneObjectGroup so = SceneHelpers.AddSceneObject(scene, myObjectName, agentId);

            UserAccount ua = UserAccountHelpers.CreateUserWithInventory(scene, agentId);
            InventoryFolderBase folder1
                = UserInventoryHelpers.CreateInventoryFolder(scene.InventoryService, ua.PrincipalID, "folder1", false);

            TestClient client = (TestClient)SceneHelpers.AddScenePresence(scene, agentId).ControllingClient;
            Task firstRequest = Task.Run(() =>
                scene.DeRezObjects(client, new List<uint>() { so.LocalId }, UUID.Zero, DeRezAction.Take, folder1.ID),
                TestContext.Current.CancellationToken);
            try
            {
                Assert.True(inventoryAccess.Entered.Wait(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken));
                Assert.True(so.IsDeletePending);

                // A second request while delivery is pending must not enqueue another copy or send a kill.
                client.ReceivedKills.Clear();
                scene.DeRezObjects(client, new List<uint>() { so.LocalId }, UUID.Zero, DeRezAction.Take, folder1.ID);
                Assert.Equal(1, inventoryAccess.Calls);
                Assert.DoesNotContain(so.LocalId, client.ReceivedKills);
            }
            finally
            {
                inventoryAccess.Release.Set();
            }
            await firstRequest.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);

            Assert.True(so.IsDeleted);

            SceneObjectPart retrievedPart2 = scene.GetSceneObjectPart(so.LocalId);
            Assert.Null(retrievedPart2);

//            SceneSetupHelpers.DeleteSceneObjectAsync(scene, part, DeRezAction.Take, userInfo.RootFolder.ID, client);

            InventoryItemBase retrievedItem
                = UserInventoryHelpers.GetInventoryItem(
                    scene.InventoryService, ua.PrincipalID, "folder1/" + myObjectName);

            // Check that we now have the taken part in our inventory
            Assert.NotNull(retrievedItem);
            Assert.Single(scene.InventoryService.GetFolderItems(ua.PrincipalID, folder1.ID));

            // Check that the taken part has actually disappeared
//            SceneObjectPart retrievedPart = scene.GetSceneObjectPart(part.LocalId);
//            Assert.Null(retrievedPart);
        }

        [Fact]
        public async Task DeleteToInventory_ATakeThatOverlapsAPendingOneStillTakesItsOtherObjects()
        {
            UUID userId = UUID.Parse("10000000-0000-0000-0000-000000000001");
            TestScene scene = new SceneHelpers().SetupScene();
            IConfigSource configSource = new IniConfigSource();
            configSource.AddConfig("Modules").Set("InventoryAccessModule", "BasicInventoryAccessModule");
            BlockingInventoryAccessModule inventoryAccess = new();
            SceneHelpers.SetupSceneModules(scene, configSource, new object[] { inventoryAccess });
            UserAccountHelpers.CreateUserWithInventory(scene, userId);
            TestClient client = (TestClient)SceneHelpers.AddScenePresence(scene, userId).ControllingClient;
            scene.SceneObjectGroupDeleter.Enabled = true;
            SceneObjectGroup first = SceneHelpers.AddSceneObject(scene, "first", userId);
            SceneObjectGroup second = SceneHelpers.AddSceneObject(scene, "second", userId);

            Task pending = Task.Run(() => scene.SceneObjectGroupDeleter.DeleteToInventory(
                DeRezAction.Take, UUID.Zero, new List<SceneObjectGroup> { first }, client, true),
                TestContext.Current.CancellationToken);
            try
            {
                Assert.True(inventoryAccess.Entered.Wait(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken));
                scene.SceneObjectGroupDeleter.DeleteToInventory(
                    DeRezAction.Take, UUID.Zero, new List<SceneObjectGroup> { first, second }, client, true);
                Assert.True(second.IsDeletePending);
            }
            finally
            {
                inventoryAccess.Release.Set();
            }
            await pending.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);

            Assert.Equal(2, inventoryAccess.Calls);
            Assert.Null(scene.SceneGraph.GetGroupByPrim(first.LocalId));
            Assert.Null(scene.SceneGraph.GetGroupByPrim(second.LocalId));
        }

        [Fact]
        public void DeRezObjects_DuplicateIdsAreProcessedOnce()
        {
            UUID userId = UUID.Parse("10000000-0000-0000-0000-000000000001");
            TestScene scene = new SceneHelpers().SetupScene();
            IConfigSource configSource = new IniConfigSource();
            IConfig config = configSource.AddConfig("Modules");
            config.Set("InventoryAccessModule", "BasicInventoryAccessModule");
            RecordingInventoryAccessModule inventoryAccess = new();
            SceneHelpers.SetupSceneModules(scene, configSource, new object[] { inventoryAccess });
            TestClient client = (TestClient)SceneHelpers.AddScenePresence(scene, userId).ControllingClient;
            scene.SceneObjectGroupDeleter.Enabled = false;
            SceneObjectGroup so = SceneHelpers.AddSceneObject(scene, "so1", userId);

            scene.DeRezObjects(client, new List<uint> { so.LocalId, so.LocalId }, UUID.Zero, DeRezAction.Take, UUID.Zero);

            Assert.Equal(1, inventoryAccess.Calls);
            Assert.Equal(1, inventoryAccess.LastGroupCount);
            Assert.True(so.IsDeleted);
        }

        [Fact]
        public void DeRezObjects_ChildBeforeRootStillDerezzesGroupOnce()
        {
            UUID userId = UUID.Parse("10000000-0000-0000-0000-000000000001");
            TestScene scene = new SceneHelpers().SetupScene();
            IConfigSource configSource = new IniConfigSource();
            IConfig config = configSource.AddConfig("Modules");
            config.Set("InventoryAccessModule", "BasicInventoryAccessModule");
            RecordingInventoryAccessModule inventoryAccess = new();
            SceneHelpers.SetupSceneModules(scene, configSource, new object[] { inventoryAccess });
            TestClient client = (TestClient)SceneHelpers.AddScenePresence(scene, userId).ControllingClient;
            scene.SceneObjectGroupDeleter.Enabled = false;
            SceneObjectGroup so = SceneHelpers.AddSceneObject(scene, 2, userId, "linkset", 0x10);
            uint childId = so.Parts[1].LocalId;

            scene.DeRezObjects(client, new List<uint> { childId, so.LocalId }, UUID.Zero, DeRezAction.Take, UUID.Zero);

            Assert.Equal(1, inventoryAccess.Calls);
            Assert.Equal(1, inventoryAccess.LastGroupCount);
            Assert.True(so.IsDeleted);
        }

        [Fact]
        public void DeRezObjects_PreUnlinkDeletionFailureStillCompletesDeletion()
        {
            // A physics failure during dismantle must not strand a registered,
            // script-less group next to its persisted inventory copy: deletion
            // completes (logged) and the group leaves the scene graph.
            UUID userId = UUID.Parse("10000000-0000-0000-0000-000000000001");
            TestScene scene = new SceneHelpers().SetupScene();
            ThrowingPhysicsScene physics = new();
            scene.PhysicsScene = physics;
            IConfigSource configSource = new IniConfigSource();
            IConfig config = configSource.AddConfig("Modules");
            config.Set("InventoryAccessModule", "BasicInventoryAccessModule");
            RecordingInventoryAccessModule inventoryAccess = new();
            SceneHelpers.SetupSceneModules(scene, configSource, new object[] { inventoryAccess });
            TestClient client = (TestClient)SceneHelpers.AddScenePresence(scene, userId).ControllingClient;
            scene.SceneObjectGroupDeleter.Enabled = false;
            SceneObjectGroup so = SceneHelpers.AddSceneObject(scene, "physical", userId);
            Assert.NotNull(so.RootPart.PhysActor);

            scene.DeRezObjects(client, new List<uint> { so.LocalId }, UUID.Zero, DeRezAction.Take, UUID.Zero);

            Assert.True(physics.Removals > 0, "the physics failure was not reached");
            Assert.False(so.IsDeletePending);
            Assert.True(so.IsDeleted);
            Assert.Null(scene.SceneGraph.GetGroupByPrim(so.LocalId));
        }

        [Fact]
        public void DeRezObjects_PostUnlinkDeletionFailureLeavesGroupDeleted()
        {
            UUID userId = UUID.Parse("10000000-0000-0000-0000-000000000001");
            TestScene scene = new SceneHelpers().SetupScene();
            IConfigSource configSource = new IniConfigSource();
            IConfig config = configSource.AddConfig("Modules");
            config.Set("InventoryAccessModule", "BasicInventoryAccessModule");
            RecordingInventoryAccessModule inventoryAccess = new();
            SceneHelpers.SetupSceneModules(scene, configSource, new object[] { inventoryAccess });
            TestClient client = (TestClient)SceneHelpers.AddScenePresence(scene, userId).ControllingClient;
            scene.SceneObjectGroupDeleter.Enabled = false;
            SceneObjectGroup so = SceneHelpers.AddSceneObject(scene, "physical", userId);
            ISimulationDataService inner = scene.SimulationDataService;
            int removals = 0;
            ISimulationDataService throwing = StubProxy.Create<ISimulationDataService>((method, args) =>
            {
                if (method.Name == nameof(ISimulationDataService.RemoveObject))
                {
                    removals++;
                    throw new InvalidOperationException("injected post-unlink failure");
                }
                return (true, method.Invoke(inner, args));
            });
            FieldInfo field = typeof(Scene).GetField("m_SimulationDataService", BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.NotNull(field);
            field.SetValue(scene, throwing);
            client.ReceivedKills.Clear();

            scene.DeRezObjects(client, new List<uint> { so.LocalId }, UUID.Zero, DeRezAction.Take, UUID.Zero);

            // The database failed after the object left the scene, and the viewers are still told that it is gone.
            Assert.Equal(1, removals);
            Assert.Contains(so.LocalId, client.ReceivedKills);
            Assert.True(so.IsDeleted);
            Assert.False(so.IsDeletePending);
            Assert.Null(scene.SceneGraph.GetGroupByPrim(so.LocalId));
        }

        [Fact]
        public void FailedInventoryCopyLeavesObjectLiveAndClearsPending()
        {
            UUID userId = UUID.Parse("10000000-0000-0000-0000-000000000001");
            TestScene scene = new SceneHelpers().SetupScene();
            IConfigSource configSource = new IniConfigSource();
            IConfig config = configSource.AddConfig("Modules");
            config.Set("InventoryAccessModule", "BasicInventoryAccessModule");
            SceneHelpers.SetupSceneModules(scene, configSource, new object[] { new FailingInventoryAccessModule() });
            TestClient client = (TestClient)SceneHelpers.AddScenePresence(scene, userId).ControllingClient;
            scene.SceneObjectGroupDeleter.Enabled = false;
            SceneObjectGroup so = SceneHelpers.AddSceneObject(scene, "so1", userId);

            scene.DeRezObjects(client, new List<uint> { so.LocalId }, UUID.Zero, DeRezAction.Take, UUID.Zero);

            Assert.False(so.IsDeletePending);
            Assert.False(so.IsDeleted);
            Assert.Same(so, scene.GetSceneObjectPart(so.LocalId)?.ParentGroup);
            // what changed while it was marked deleted was not sent, so the viewers get all of it again
            Assert.Equal(PrimUpdateFlags.FullUpdate, so.RootPart.UpdateFlag & PrimUpdateFlags.FullUpdate);
        }

        /// <summary>
        /// One take after the other fails. Whoever looks at any moment must not take the object for one that is gone.
        /// </summary>
        [Fact]
        public void AnObjectWhoseTakesFailIsNeverDeletedForGood()
        {
            SceneObjectGroup so = SceneHelpers.AddSceneObject(new SceneHelpers().SetupScene());
            const BindingFlags NonPublic = BindingFlags.Instance | BindingFlags.NonPublic;
            Action begin = typeof(SceneObjectGroup).GetMethod("BeginDelivery", NonPublic).CreateDelegate<Action>(so);
            Action<bool> end = typeof(SceneObjectGroup).GetMethod("EndDelivery", NonPublic).CreateDelegate<Action<bool>>(so);
            bool done = false;
            using ManualResetEventSlim taking = new();
            Thread taker = new(() =>
            {
                while (!Volatile.Read(ref done))
                {
                    begin();
                    end(true);
                    taking.Set();
                }
            }) { IsBackground = true };
            int gone = 0;

            taker.Start();
            Assert.True(taking.Wait(30_000));
            for (long until = Environment.TickCount64 + 200; Environment.TickCount64 < until;)
                if (so.IsDeletedForGood)
                    gone++;
            Volatile.Write(ref done, true);
            taker.Join();

            Assert.Equal(0, gone);
            begin();
            end(false);
            Assert.True(so.IsDeletedForGood);
        }

        private sealed class ThrowingPhysicsScene : BasicScene
        {
            public int Removals { get; private set; }

            public override void RemovePrim(PhysicsActor prim)
            {
                Removals++;
                throw new InvalidOperationException("injected deletion failure");
            }
        }

        private sealed class RecordingInventoryAccessModule : BasicInventoryAccessModule
        {
            public int Calls { get; private set; }
            public int LastGroupCount { get; private set; }

            public override List<InventoryItemBase> CopyToInventory(
                DeRezAction action, UUID folderID, List<SceneObjectGroup> objectGroups,
                IClientAPI remoteClient, bool asAttachment)
            {
                Calls++;
                LastGroupCount = objectGroups.Count;
                return new() { new InventoryItemBase() };
            }
        }

        private sealed class FailingInventoryAccessModule : BasicInventoryAccessModule
        {
            public override List<InventoryItemBase> CopyToInventory(
                DeRezAction action, UUID folderID, List<SceneObjectGroup> objectGroups,
                IClientAPI remoteClient, bool asAttachment)
            {
                // any earlier update is dropped by now, as the object is marked deleted
                foreach (SceneObjectGroup g in objectGroups)
                    g.RootPart.UpdateFlag = PrimUpdateFlags.None;
                return new() { null };
            }
        }

        private sealed class BlockingInventoryAccessModule : BasicInventoryAccessModule
        {
            private int m_calls;

            public readonly ManualResetEventSlim Entered = new();
            public readonly ManualResetEventSlim Release = new();
            public int Calls => Volatile.Read(ref m_calls);

            public override List<InventoryItemBase> CopyToInventory(
                DeRezAction action, UUID folderID, List<SceneObjectGroup> objectGroups,
                IClientAPI remoteClient, bool asAttachment)
            {
                Interlocked.Increment(ref m_calls);
                Entered.Set();
                Release.Wait(TimeSpan.FromSeconds(30));
                return base.CopyToInventory(action, folderID, objectGroups, remoteClient, asAttachment);
            }
        }
    }
}
