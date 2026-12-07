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

using System.Collections.Generic;
using System.Text;
using OpenMetaverse;
using OpenSim.Framework;
using OpenSim.Region.Framework.Scenes;
using OpenSim.Services.Interfaces;
using OpenSim.Tests.Common;

namespace OpenSim.Region.Framework.Scenes.Tests
{
    public class UuidGathererTests : OpenSimTestCase
    {
        protected IAssetService m_assetService;
        protected UuidGatherer m_uuidGatherer;

        protected static string noteBase = @"Linden text version 2\n{\nLLEmbeddedItems version 1\n
{\ncount 0\n}\nText length xxx\n"; // len does not matter on this test
        public UuidGathererTests()
        {
            // FIXME: We don't need a full scene here - it would be enough to set up the asset service.
            Scene scene = new SceneHelpers().SetupScene();
            m_assetService = scene.AssetService;
            m_uuidGatherer = new UuidGatherer(m_assetService);
        }

        [Fact]
        public void TestCorruptAsset()
        {
            TestHelpers.InMethod();

            UUID corruptAssetUuid = UUID.Parse("00000000-0000-0000-0000-000000000666");
            AssetBase corruptAsset
                = AssetHelpers.CreateAsset(corruptAssetUuid, AssetType.Notecard, noteBase + "CORRUPT ASSET", UUID.Zero);
            m_assetService.Store(corruptAsset);

            m_uuidGatherer.AddForInspection(corruptAssetUuid);
            m_uuidGatherer.GatherAll();

            // We count the uuid as gathered even if the asset itself is corrupt.
            Assert.Single(m_uuidGatherer.GatheredUuids);
        }

        /// <summary>
        /// Test requests made for non-existent assets while we're gathering
        /// </summary>
        [Fact]
        public void TestMissingAsset()
        {
            TestHelpers.InMethod();

            UUID missingAssetUuid = UUID.Parse("00000000-0000-0000-0000-000000000666");

            m_uuidGatherer.AddForInspection(missingAssetUuid);
            m_uuidGatherer.GatherAll();

            Assert.Empty(m_uuidGatherer.GatheredUuids);
        }

        [Fact]
        public void TestNotecardAsset()
        {
            TestHelpers.InMethod();
            // TestHelpers.EnableLogging();

            UUID ownerId = TestHelpers.ParseTail(0x10);
            UUID embeddedId = TestHelpers.ParseTail(0x20);
            UUID secondLevelEmbeddedId = TestHelpers.ParseTail(0x21);
            UUID missingEmbeddedId = TestHelpers.ParseTail(0x22);
            UUID ncAssetId = TestHelpers.ParseTail(0x30);

            AssetBase ncAsset
                = AssetHelpers.CreateNotecardAsset(
                    ncAssetId, string.Format("{0}Hello{1}World{2}", noteBase, embeddedId, missingEmbeddedId));
            m_assetService.Store(ncAsset);

            AssetBase embeddedAsset
                = AssetHelpers.CreateNotecardAsset(embeddedId, string.Format("{0}{1} We'll meet again.", noteBase, secondLevelEmbeddedId));
            m_assetService.Store(embeddedAsset);

            AssetBase secondLevelEmbeddedAsset
                = AssetHelpers.CreateNotecardAsset(secondLevelEmbeddedId, noteBase + "Don't know where, don't know when.");
            m_assetService.Store(secondLevelEmbeddedAsset);

            m_uuidGatherer.AddForInspection(ncAssetId);
            m_uuidGatherer.GatherAll();

            // foreach (UUID key in m_uuidGatherer.GatheredUuids.Keys)
            // System.Console.WriteLine("key : {0}", key);

            Assert.Equal(3, m_uuidGatherer.GatheredUuids.Count);
            Assert.True(m_uuidGatherer.GatheredUuids.ContainsKey(ncAssetId));
            Assert.True(m_uuidGatherer.GatheredUuids.ContainsKey(embeddedId));
            Assert.True(m_uuidGatherer.GatheredUuids.ContainsKey(secondLevelEmbeddedId));
        }

        /// <summary>
        /// An object asset lists the animations its prims play (SOPAnims): a count, then for each an animation id
        /// and a length-prefixed name. Every one of them is gathered, not only the first.
        /// </summary>
        [Fact]
        public void EveryAnimationAnObjectPlaysIsGathered()
        {
            // A prim starts an animation only when it is in a scene.
            Scene scene = new SceneHelpers().SetupScene();
            SceneObjectGroup so = SceneHelpers.CreateSceneObject(1, TestHelpers.ParseTail(0x10), "animated", 0x50);
            scene.AddNewSceneObject(so, false);
            UUID[] animations = { TestHelpers.ParseTail(0x51), TestHelpers.ParseTail(0x52), TestHelpers.ParseTail(0x53) };
            Assert.True(so.RootPart.AddAnimation(animations[0], "wave"));
            Assert.True(so.RootPart.AddAnimation(animations[1], "a longer animation name"));
            Assert.True(so.RootPart.AddAnimation(animations[2], "x"));

            UUID assetId = TestHelpers.ParseTail(0x60);
            scene.AssetService.Store(AssetHelpers.CreateAsset(assetId, so));

            UuidGatherer gatherer = new(scene.AssetService);
            gatherer.AddForInspection(assetId);
            gatherer.GatherAll();

            foreach (UUID animation in animations)
                Assert.True(gatherer.GatheredUuids.TryGetValue(animation, out sbyte type) && type == (sbyte)AssetType.Animation,
                    $"animation {animation} not gathered");
        }

        /// <summary>
        /// An object read from its serialized asset (an object in inventory, as an IAR export gathers it) gives up
        /// the thumbnail texture of each task item, as the live object does.
        /// </summary>
        [Fact]
        public void SerializedObject_TaskItemThumbnail_IsGatheredAsATexture()
        {
            Scene scene = new SceneHelpers().SetupScene();
            SceneObjectGroup so = SceneHelpers.CreateSceneObject(1, TestHelpers.ParseTail(0x10), "boxed", 0x70);
            UUID thumbnail = TestHelpers.ParseTail(0x71);
            so.RootPart.Inventory.AddInventoryItem(new TaskInventoryItem
            {
                ItemID = TestHelpers.ParseTail(0x72),
                AssetID = TestHelpers.ParseTail(0x73),
                Name = "notecard",
                Type = (int)AssetType.Notecard,
                InvType = (int)InventoryType.Notecard,
                ThumbnailID = thumbnail,
            }, false);

            UUID assetId = TestHelpers.ParseTail(0x74);
            scene.AssetService.Store(AssetHelpers.CreateAsset(assetId, so));

            UuidGatherer gatherer = new(scene.AssetService);
            gatherer.AddForInspection(assetId);
            gatherer.GatherAll();

            Assert.True(gatherer.GatheredUuids.TryGetValue(thumbnail, out sbyte type) && type == (sbyte)AssetType.Texture,
                "the task item's thumbnail was not gathered from the serialized object");
        }

        [Fact]
        public void TestTaskItems()
        {
            TestHelpers.InMethod();
            // TestHelpers.EnableLogging();

            UUID ownerId = TestHelpers.ParseTail(0x10);

            SceneObjectGroup soL0 = SceneHelpers.CreateSceneObject(1, ownerId, "l0", 0x20);
            SceneObjectGroup soL1 = SceneHelpers.CreateSceneObject(1, ownerId, "l1", 0x21);
            SceneObjectGroup soL2 = SceneHelpers.CreateSceneObject(1, ownerId, "l2", 0x22);

            TaskInventoryHelpers.AddScript(
                m_assetService, soL2.RootPart, TestHelpers.ParseTail(0x33), TestHelpers.ParseTail(0x43), "l3-script", "gibberish");

            TaskInventoryHelpers.AddSceneObject(
                m_assetService, soL1.RootPart, "l2-item", TestHelpers.ParseTail(0x32), soL2, TestHelpers.ParseTail(0x42));
            TaskInventoryHelpers.AddSceneObject(
                m_assetService, soL0.RootPart, "l1-item", TestHelpers.ParseTail(0x31), soL1, TestHelpers.ParseTail(0x41));

            m_uuidGatherer.AddForInspection(soL0);
            m_uuidGatherer.GatherAll();

//                        foreach (UUID key in m_uuidGatherer.GatheredUuids.Keys)
//                            System.Console.WriteLine("key : {0}", key);

            // We expect to see the default prim texture and the assets of the contained task items
            Assert.Equal(4, m_uuidGatherer.GatheredUuids.Count);
            Assert.True(m_uuidGatherer.GatheredUuids.ContainsKey(new UUID(Constants.DefaultTexture)));
            Assert.True(m_uuidGatherer.GatheredUuids.ContainsKey(TestHelpers.ParseTail(0x41)));
            Assert.True(m_uuidGatherer.GatheredUuids.ContainsKey(TestHelpers.ParseTail(0x42)));
            Assert.True(m_uuidGatherer.GatheredUuids.ContainsKey(TestHelpers.ParseTail(0x43)));
        }
    }
}