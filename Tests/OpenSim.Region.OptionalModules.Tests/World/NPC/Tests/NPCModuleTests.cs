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

using System;
using System.Collections.Generic;
using System.Reflection;
using Nini.Config;
using Xunit;
using OpenMetaverse;
using OpenSim.Framework;
using OpenSim.Region.CoreModules.Avatar.Attachments;
using OpenSim.Region.CoreModules.Avatar.AvatarFactory;
using OpenSim.Region.CoreModules.Framework.InventoryAccess;
using OpenSim.Region.CoreModules.Framework.UserManagement;
using OpenSim.Region.CoreModules.ServiceConnectorsOut.Avatar;
using OpenSim.Region.Framework.Interfaces;
using OpenSim.Region.Framework.Scenes;
using OpenSim.Services.AvatarService;
using OpenSim.Tests.Common;

namespace OpenSim.Region.OptionalModules.World.NPC.Tests
{
    public class NPCModuleTests : OpenSimTestCase
    {
        private TestScene m_scene;
        private AvatarFactoryModule m_afMod;
        private UserManagementModule m_umMod;
        private AttachmentsModule m_attMod;
        private NPCModule m_npcMod;

        // Was [TestFixtureSetUp]: run before each test (SetUp), undone in Dispose.
        private void FixtureInit()
        {
            // Don't allow tests to be bamboozled by asynchronous events.  Execute everything on the same thread.
            Util.FireAndForgetMethod = FireAndForgetMethod.None;
        }

        public override void SetUp()
        {
            base.SetUp();
            FixtureInit();
        }

        public override void Dispose()
        {
            // We must set this back afterwards, otherwise later tests will fail since they're expecting multiple
            // threads.  Possibly, later tests should be rewritten not to worry about such things.
            Util.FireAndForgetMethod = Util.DefaultFireAndForgetMethod;
            base.Dispose();
        }

        /// <summary>
        /// Run frames until the NPC stops moving to its target (at most <paramref name="maxFrames"/>). The test used
        /// to run a fixed 10 or 20 frames, from when a flying NPC moved to a target at flying speed; it now moves at
        /// walking speed (ScenePresence.MoveToTarget, AgentControlNormalVel), about 0.37 m a frame.
        /// </summary>
        private void UpdateUntilArrived(ScenePresence npc, int maxFrames = 200)
        {
            for (int i = 0; i < maxFrames && npc.MovingToTarget; i++)
                m_scene.Update(1);
        }

        /// <summary>Each component within <paramref name="tolerance"/> (was NUnit's QuaternionToleranceConstraint).</summary>
        private static void AssertQuaternionNear(Quaternion expected, Quaternion actual, double tolerance)
        {
            Assert.Equal(expected.X, actual.X, tolerance);
            Assert.Equal(expected.Y, actual.Y, tolerance);
            Assert.Equal(expected.Z, actual.Z, tolerance);
            Assert.Equal(expected.W, actual.W, tolerance);
        }

        private void SetUpScene()
        {
            SetUpScene(256, 256);
        }

        private void SetUpScene(uint sizeX, uint sizeY)
        {
            IConfigSource config = new IniConfigSource();
            config.AddConfig("NPC");
            config.Configs["NPC"].Set("Enabled", "true");
            config.AddConfig("Modules");
            config.Configs["Modules"].Set("InventoryAccessModule", "BasicInventoryAccessModule");

            m_afMod = new AvatarFactoryModule();
            m_umMod = new UserManagementModule();
            m_attMod = new AttachmentsModule();
            m_npcMod = new NPCModule();

            m_scene = new SceneHelpers().SetupScene("test scene", UUID.Random(), 1000, 1000, sizeX, sizeY, config);
            SceneHelpers.SetupSceneModules(m_scene, config, m_afMod, m_umMod, m_attMod, m_npcMod, new BasicInventoryAccessModule());
        }

        [Fact]
        public void TestCreate()
        {
            TestHelpers.InMethod();

            SetUpScene();

            ScenePresence sp = SceneHelpers.AddScenePresence(m_scene, TestHelpers.ParseTail(0x1));
//            ScenePresence originalAvatar = scene.GetScenePresence(originalClient.AgentId);

            // 8 is the index of the first baked texture in AvatarAppearance
            UUID originalFace8TextureId = TestHelpers.ParseTail(0x10);
            Primitive.TextureEntry originalTe = new Primitive.TextureEntry(UUID.Zero);
            Primitive.TextureEntryFace originalTef = originalTe.CreateFace(8);
            originalTef.TextureID = originalFace8TextureId;

            // We also need to add the texture to the asset service, otherwise the AvatarFactoryModule will tell
            // ScenePresence.SendInitialData() to reset our entire appearance.
            m_scene.AssetService.Store(AssetHelpers.CreateNotecardAsset(originalFace8TextureId));

            m_afMod.SetAppearance(sp, originalTe, null, new WearableCacheItem[0] );

            UUID npcId = m_npcMod.CreateNPC("John", "Smith", new Vector3(128, 128, 30), UUID.Zero, true, m_scene, sp.Appearance);

            ScenePresence npc = m_scene.GetScenePresence(npcId);

            Assert.NotNull(npc);
            Assert.Equal(originalFace8TextureId, npc.Appearance.Texture.FaceTextures[8].TextureID);
            Assert.Equal(string.Format("{0} {1}", npc.Firstname, npc.Lastname), m_umMod.GetUserName(npc.UUID));

            IClientAPI client;
            Assert.True(m_scene.TryGetClient(npcId, out client));

            // Have to account for both SP and NPC.
            Assert.Equal(2, m_scene.AuthenticateHandler.GetAgentCircuits().Count);
        }

        [Fact]
        public void TestRemove()
        {
            TestHelpers.InMethod();

            SetUpScene();

            ScenePresence sp = SceneHelpers.AddScenePresence(m_scene, TestHelpers.ParseTail(0x1));
//            ScenePresence originalAvatar = scene.GetScenePresence(originalClient.AgentId);

            Vector3 startPos = new Vector3(128, 128, 30);
            UUID npcId = m_npcMod.CreateNPC("John", "Smith", startPos, UUID.Zero, true, m_scene, sp.Appearance);

            m_npcMod.DeleteNPC(npcId, m_scene);

            ScenePresence deletedNpc = m_scene.GetScenePresence(npcId);

            Assert.Null(deletedNpc);
            IClientAPI client;
            Assert.False(m_scene.TryGetClient(npcId, out client));

            // Have to account for SP still present.
            Assert.Single(m_scene.AuthenticateHandler.GetAgentCircuits());
        }

        [Fact]
        public void TestCreateWithAttachments()
        {
            TestHelpers.InMethod();
//            TestHelpers.EnableLogging();

            SetUpScene();

            UUID userId = TestHelpers.ParseTail(0x1);
            UserAccountHelpers.CreateUserWithInventory(m_scene, userId);
            ScenePresence sp = SceneHelpers.AddScenePresence(m_scene, userId);

            UUID attItemId = TestHelpers.ParseTail(0x2);
            UUID attAssetId = TestHelpers.ParseTail(0x3);
            string attName = "att";

            UserInventoryHelpers.CreateInventoryItem(m_scene, attName, attItemId, attAssetId, sp.UUID, InventoryType.Object);

            m_attMod.RezSingleAttachmentFromInventory(sp, attItemId, (uint)AttachmentPoint.Chest);

            UUID npcId = m_npcMod.CreateNPC("John", "Smith", new Vector3(128, 128, 30), UUID.Zero, true, m_scene, sp.Appearance);

            ScenePresence npc = m_scene.GetScenePresence(npcId);

            // Check scene presence status
            Assert.True(npc.HasAttachments());
            List<SceneObjectGroup> attachments = npc.GetAttachments();
            Assert.Single(attachments);
            SceneObjectGroup attSo = attachments[0];

            // Just for now, we won't test the name since this is (wrongly) the asset part name rather than the item
            // name.  TODO: Do need to fix ultimately since the item may be renamed before being passed on to an NPC.
//            Assert.That(attSo.Name, Is.EqualTo(attName));

            Assert.Equal((byte)AttachmentPoint.Chest, attSo.AttachmentPoint);
            Assert.True(attSo.IsAttachment);
            Assert.False(attSo.UsesPhysics);
            Assert.False(attSo.IsTemporary);
            Assert.Equal(npc.UUID, attSo.OwnerID);
        }

        [Fact]
        public void TestCreateWithMultiAttachments()
        {
            TestHelpers.InMethod();
//            TestHelpers.EnableLogging();

            SetUpScene();
//            m_attMod.DebugLevel = 1;

            UUID userId = TestHelpers.ParseTail(0x1);
            UserAccountHelpers.CreateUserWithInventory(m_scene, userId);
            ScenePresence sp = SceneHelpers.AddScenePresence(m_scene, userId);

            InventoryItemBase att1Item
                = UserInventoryHelpers.CreateInventoryItem(
                    m_scene, "att1", TestHelpers.ParseTail(0x2), TestHelpers.ParseTail(0x3), sp.UUID, InventoryType.Object);
            InventoryItemBase att2Item
                = UserInventoryHelpers.CreateInventoryItem(
                    m_scene, "att2", TestHelpers.ParseTail(0x12), TestHelpers.ParseTail(0x13), sp.UUID, InventoryType.Object);

            m_attMod.RezSingleAttachmentFromInventory(sp, att1Item.ID, (uint)AttachmentPoint.Chest);
            m_attMod.RezSingleAttachmentFromInventory(sp, att2Item.ID, (uint)AttachmentPoint.Chest | 0x80);

            UUID npcId = m_npcMod.CreateNPC("John", "Smith", new Vector3(128, 128, 30), UUID.Zero, true, m_scene, sp.Appearance);

            ScenePresence npc = m_scene.GetScenePresence(npcId);

            // Check scene presence status
            Assert.True(npc.HasAttachments());
            List<SceneObjectGroup> attachments = npc.GetAttachments();
            Assert.Equal(2, attachments.Count);

            // Just for now, we won't test the name since this is (wrongly) the asset part name rather than the item
            // name.  TODO: Do need to fix ultimately since the item may be renamed before being passed on to an NPC.
//            Assert.That(attSo.Name, Is.EqualTo(attName));

            TestAttachedObject(attachments[0], AttachmentPoint.Chest, npc.UUID);
            TestAttachedObject(attachments[1], AttachmentPoint.Chest, npc.UUID);

            // Attached objects on the same point must have different FromItemIDs to be shown to other avatars, at least
            // on Singularity 1.8.5.  Otherwise, only one (the first ObjectUpdate sent) appears.
            Assert.NotEqual(attachments[0].FromItemID, attachments[1].FromItemID);
        }

        private void TestAttachedObject(SceneObjectGroup attSo, AttachmentPoint attPoint, UUID ownerId)
        {
            Assert.Equal((byte)attPoint, attSo.AttachmentPoint);
            Assert.True(attSo.IsAttachment);
            Assert.False(attSo.UsesPhysics);
            Assert.False(attSo.IsTemporary);
            Assert.Equal(ownerId, attSo.OwnerID);
        }

        [Fact]
        public void TestLoadAppearance()
        {
            TestHelpers.InMethod();

            SetUpScene();

            UUID userId = TestHelpers.ParseTail(0x1);
            UserAccountHelpers.CreateUserWithInventory(m_scene, userId);
            ScenePresence sp = SceneHelpers.AddScenePresence(m_scene, userId);

            UUID npcId = m_npcMod.CreateNPC("John", "Smith", new Vector3(128, 128, 30), UUID.Zero, true, m_scene, sp.Appearance);

            // Now add the attachment to the original avatar and use that to load a new appearance
            // TODO: Could also run tests loading from a notecard though this isn't much different for our purposes here
            UUID attItemId = TestHelpers.ParseTail(0x2);
            UUID attAssetId = TestHelpers.ParseTail(0x3);
            string attName = "att";

            UserInventoryHelpers.CreateInventoryItem(m_scene, attName, attItemId, attAssetId, sp.UUID, InventoryType.Object);

            m_attMod.RezSingleAttachmentFromInventory(sp, attItemId, (uint)AttachmentPoint.Chest);

            m_npcMod.SetNPCAppearance(npcId, sp.Appearance, m_scene);

            ScenePresence npc = m_scene.GetScenePresence(npcId);

            // Check scene presence status
            Assert.True(npc.HasAttachments());
            List<SceneObjectGroup> attachments = npc.GetAttachments();
            Assert.Single(attachments);
            SceneObjectGroup attSo = attachments[0];

            // Just for now, we won't test the name since this is (wrongly) the asset part name rather than the item
            // name.  TODO: Do need to fix ultimately since the item may be renamed before being passed on to an NPC.
//            Assert.That(attSo.Name, Is.EqualTo(attName));

            Assert.Equal((byte)AttachmentPoint.Chest, attSo.AttachmentPoint);
            Assert.True(attSo.IsAttachment);
            Assert.False(attSo.UsesPhysics);
            Assert.False(attSo.IsTemporary);
            Assert.Equal(npc.UUID, attSo.OwnerID);
        }

        [Fact]
        public void TestMove()
        {
            TestHelpers.InMethod();
//            TestHelpers.EnableLogging();

            SetUpScene();

            ScenePresence sp = SceneHelpers.AddScenePresence(m_scene, TestHelpers.ParseTail(0x1));
//            ScenePresence originalAvatar = scene.GetScenePresence(originalClient.AgentId);

            Vector3 startPos = new Vector3(128, 128, 30);
            UUID npcId = m_npcMod.CreateNPC("John", "Smith", startPos, UUID.Zero, true, m_scene, sp.Appearance);

            ScenePresence npc = m_scene.GetScenePresence(npcId);
            Assert.Equal(startPos, npc.AbsolutePosition);

            // For now, we'll make the scene presence fly to simplify this test, but this needs to change.
            npc.Flying = true;

            m_scene.Update(1);
            Assert.Equal(startPos, npc.AbsolutePosition);

            Vector3 targetPos = startPos + new Vector3(0, 10, 0);
            m_npcMod.MoveToTarget(npc.UUID, m_scene, targetPos, false, false, false);

            Assert.Equal(startPos, npc.AbsolutePosition);
            //Assert.That(npc.Rotation, Is.EqualTo(new Quaternion(0, 0, 0.7071068f, 0.7071068f)));
            AssertQuaternionNear(new Quaternion(0, 0, 0.7071068f, 0.7071068f), npc.Rotation, 0.000001);

            m_scene.Update(1);

            // We should really check the exact figure.
            Assert.Equal(startPos.X, npc.AbsolutePosition.X);
            Assert.True((npc.AbsolutePosition.Y) > (startPos.Y));
            Assert.Equal(startPos.Z, npc.AbsolutePosition.Z);
            Assert.True((npc.AbsolutePosition.Z) < (targetPos.X));

            UpdateUntilArrived(npc);

            double distanceToTarget = Util.GetDistanceTo(npc.AbsolutePosition, targetPos);
            Assert.True((distanceToTarget) < (1), "NPC not within 1 unit of target position on first move");
            Assert.Equal(targetPos, npc.AbsolutePosition);
            Assert.Equal((uint)AgentManager.ControlFlags.NONE, npc.AgentControlFlags);

            // Try a second movement
            startPos = npc.AbsolutePosition;
            targetPos = startPos + new Vector3(10, 0, 0);
            m_npcMod.MoveToTarget(npc.UUID, m_scene, targetPos, false, false, false);

            Assert.Equal(startPos, npc.AbsolutePosition);
//            Assert.That(npc.Rotation, Is.EqualTo(new Quaternion(0, 0, 0, 1)));
            AssertQuaternionNear(new Quaternion(0, 0, 0, 1), npc.Rotation, 0.000001);

            m_scene.Update(1);

            // We should really check the exact figure.
            Assert.True((npc.AbsolutePosition.X) > (startPos.X));
            Assert.True((npc.AbsolutePosition.X) < (targetPos.X));
            Assert.Equal(startPos.Y, npc.AbsolutePosition.Y);
            Assert.Equal(startPos.Z, npc.AbsolutePosition.Z);

            UpdateUntilArrived(npc);

            distanceToTarget = Util.GetDistanceTo(npc.AbsolutePosition, targetPos);
            Assert.True((distanceToTarget) < (1), "NPC not within 1 unit of target position on second move");
            Assert.Equal(targetPos, npc.AbsolutePosition);
        }

        [Fact]
        public void TestMoveInVarRegion()
        {
            TestHelpers.InMethod();
//            TestHelpers.EnableLogging();

            SetUpScene(512, 512);

            ScenePresence sp = SceneHelpers.AddScenePresence(m_scene, TestHelpers.ParseTail(0x1));
//            ScenePresence originalAvatar = scene.GetScenePresence(originalClient.AgentId);

            Vector3 startPos = new Vector3(128, 246, 30);
            UUID npcId = m_npcMod.CreateNPC("John", "Smith", startPos, UUID.Zero, true, m_scene, sp.Appearance);

            ScenePresence npc = m_scene.GetScenePresence(npcId);
            Assert.Equal(startPos, npc.AbsolutePosition);

            // For now, we'll make the scene presence fly to simplify this test, but this needs to change.
            npc.Flying = true;

            m_scene.Update(1);
            Assert.Equal(startPos, npc.AbsolutePosition);

            Vector3 targetPos = startPos + new Vector3(0, 20, 0);
            m_npcMod.MoveToTarget(npc.UUID, m_scene, targetPos, false, false, false);

            Assert.Equal(startPos, npc.AbsolutePosition);
            //Assert.That(npc.Rotation, Is.EqualTo(new Quaternion(0, 0, 0.7071068f, 0.7071068f)));
            AssertQuaternionNear(new Quaternion(0, 0, 0.7071068f, 0.7071068f), npc.Rotation, 0.000001);

            m_scene.Update(1);

            // We should really check the exact figure.
            Assert.Equal(startPos.X, npc.AbsolutePosition.X);
            Assert.True((npc.AbsolutePosition.Y) > (startPos.Y));
            Assert.Equal(startPos.Z, npc.AbsolutePosition.Z);
            Assert.True((npc.AbsolutePosition.Z) < (targetPos.X));

            UpdateUntilArrived(npc);

            double distanceToTarget = Util.GetDistanceTo(npc.AbsolutePosition, targetPos);
            Assert.True((distanceToTarget) < (1), "NPC not within 1 unit of target position on first move");
            Assert.Equal(targetPos, npc.AbsolutePosition);
            Assert.Equal((uint)AgentManager.ControlFlags.NONE, npc.AgentControlFlags);
        }

        [Fact]
        public void TestSitAndStandWithSitTarget()
        {
            TestHelpers.InMethod();

            SetUpScene();

            ScenePresence sp = SceneHelpers.AddScenePresence(m_scene, TestHelpers.ParseTail(0x1));

            Vector3 startPos = new Vector3(128, 128, 30);
            UUID npcId = m_npcMod.CreateNPC("John", "Smith", startPos, UUID.Zero, true, m_scene, sp.Appearance);

            ScenePresence npc = m_scene.GetScenePresence(npcId);
            SceneObjectPart part = SceneHelpers.AddSceneObject(m_scene).RootPart;

            part.SitTargetPosition = new Vector3(0, 0, 1);
            m_npcMod.Sit(npc.UUID, part.UUID, m_scene);

            Assert.Equal(npcId, part.SitTargetAvatar);
            Assert.Equal(part.LocalId, npc.ParentID);
//            Assert.That(
//                npc.AbsolutePosition,
//                Is.EqualTo(part.AbsolutePosition + part.SitTargetPosition + ScenePresence.SIT_TARGET_ADJUSTMENT));

            m_npcMod.Stand(npc.UUID, m_scene);

            Assert.Equal(UUID.Zero, part.SitTargetAvatar);
            Assert.Equal(0u, npc.ParentID);
        }

        [Fact]
        public void TestSitAndStandWithNoSitTarget()
        {
            TestHelpers.InMethod();
//            TestHelpers.EnableLogging();

            SetUpScene();

            ScenePresence sp = SceneHelpers.AddScenePresence(m_scene, TestHelpers.ParseTail(0x1));

            // FIXME: To get this to work for now, we are going to place the npc right next to the target so that
            // the autopilot doesn't trigger
            Vector3 startPos = new Vector3(1, 1, 1);

            UUID npcId = m_npcMod.CreateNPC("John", "Smith", startPos, UUID.Zero, true, m_scene, sp.Appearance);

            ScenePresence npc = m_scene.GetScenePresence(npcId);
            SceneObjectPart part = SceneHelpers.AddSceneObject(m_scene).RootPart;

            m_npcMod.Sit(npc.UUID, part.UUID, m_scene);

            Assert.Equal(UUID.Zero, part.SitTargetAvatar);
            Assert.Equal(part.LocalId, npc.ParentID);

            // We should really be using the NPC size but this would mean preserving the physics actor since it is
            // removed on sit.
            Assert.Equal(part.AbsolutePosition + new Vector3(0, 0, sp.PhysicsActor.Size.Z / 2), npc.AbsolutePosition);

            m_npcMod.Stand(npc.UUID, m_scene);

            Assert.Equal(UUID.Zero, part.SitTargetAvatar);
            Assert.Equal(0u, npc.ParentID);
        }
    }
}
