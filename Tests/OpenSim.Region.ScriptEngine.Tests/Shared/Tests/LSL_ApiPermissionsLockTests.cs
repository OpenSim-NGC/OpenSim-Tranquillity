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
using Nini.Config;
using OpenMetaverse;
using OpenSim.Framework;
using OpenSim.Region.Framework.Scenes;
using OpenSim.Region.ScriptEngine.Shared.Api;
using OpenSim.Region.ScriptEngine.Shared.ScriptBase;
using OpenSim.Tests.Common;
using Xunit;

namespace OpenSim.Region.ScriptEngine.Shared.Tests
{
    /// <summary>
    /// A script's permission grant is kept on its item in the prim's inventory, under the inventory's write lock. The
    /// item can be gone by the time the grant is written: the script was removed while its question was open, or
    /// during the call. The write must then leave the lock released, or the next lock this thread takes on the prim's
    /// inventory logs "already holds the write lock" and gives up that hold.
    /// </summary>
    public class LSL_ApiPermissionsLockTests : OpenSimTestCase
    {
        private const int TakeControls = ScriptBaseClass.PERMISSION_TAKE_CONTROLS;
        private const int Debit = ScriptBaseClass.PERMISSION_DEBIT;

        private readonly TestScene m_scene;
        private readonly ScenePresence m_owner;
        private readonly SceneObjectGroup m_group;
        private readonly TaskInventoryItem m_item;
        private readonly LSL_Api m_api;
        private readonly MockScriptEngine m_engine;

        public LSL_ApiPermissionsLockTests()
        {
            m_scene = new SceneHelpers().SetupScene();
            UUID ownerId = TestHelpers.ParseTail(0x11);
            m_owner = SceneHelpers.AddScenePresence(m_scene, ownerId);
            m_group = SceneHelpers.AddSceneObject(m_scene, 1, ownerId, "perms-", 0x30);
            m_item = TaskInventoryHelpers.AddScript(m_scene.AssetService, m_group.RootPart);

            IConfigSource engineConfig = new IniConfigSource();
            engineConfig.AddConfig("XEngine").Set("Enabled", "true");
            m_engine = new MockScriptEngine();
            m_engine.Initialise(engineConfig);
            m_engine.AddRegion(m_scene);
            m_api = new LSL_Api();
            m_api.Initialize(m_engine, m_group.RootPart, m_item);
            m_engine.RegisterApi(m_item.ItemID, "LSL", m_api);
        }

        private TaskInventoryDictionary Inventory => m_group.RootPart.TaskInventory;

        private int PostedPermissionEvents()
        {
            lock (m_engine.PostedEvents)
                return m_engine.PostedEvents.TryGetValue(m_item.ItemID, out var events)
                    ? events.FindAll(e => e.EventName == "run_time_permissions").Count
                    : 0;
        }

        private void WearByOwner()
        {
            m_group.IsAttachment = true;
            m_group.AttachedAvatar = m_owner.UUID;
        }

        [Fact]
        public void ImplicitGrantIsKept()
        {
            WearByOwner();

            m_api.llRequestPermissions(m_owner.UUID.ToString(), TakeControls);

            Assert.Equal(m_owner.UUID, m_item.PermsGranter);
            Assert.Equal(TakeControls, m_item.PermsMask);
            Assert.False(Inventory.IsWriteLockedByMe());
            Assert.Equal(1, PostedPermissionEvents());
        }

        /// <summary>
        /// The core ends the grant and gives the controls back (an avatar blocks an experience) after llTakeControls looked
        /// at the grant: the script must not hold controls that it could not release.
        /// </summary>
        [Fact]
        public void ControlsAreNotKeptWhenTheGrantEndsMeanwhile()
        {
            WearByOwner();
            m_api.llRequestPermissions(m_owner.UUID.ToString(), TakeControls);
            var client = (TestClient)m_owner.ControllingClient;
            client.OnSendTakeControls = () =>
            {
                client.OnSendTakeControls = null;
                m_item.PermsGranter = UUID.Zero;
                m_item.PermsMask = 0;
                m_owner.UnRegisterControlEventsToScript(m_group.RootPart.LocalId, m_item.ItemID);
            };

            m_api.llTakeControls(1, 1, 0);

            Assert.Null(client.OnSendTakeControls);
            Assert.False(m_owner.HasScriptControls(m_item.ItemID));

            m_api.llRequestPermissions(m_owner.UUID.ToString(), TakeControls);
            m_api.llTakeControls(1, 1, 0);
            Assert.True(m_owner.HasScriptControls(m_item.ItemID));
        }

        [Fact]
        public void ImplicitGrantForARemovedScriptLeavesTheLockReleased()
        {
            WearByOwner();
            m_group.RootPart.Inventory.RemoveInventoryItem(m_item.ItemID);

            m_api.llRequestPermissions(m_owner.UUID.ToString(), TakeControls);

            Assert.False(Inventory.IsWriteLockedByMe());
            Assert.Equal(0, PostedPermissionEvents());
        }

        [Fact]
        public void NoQuestionIsAskedForARemovedScript()
        {
            m_group.RootPart.Inventory.RemoveInventoryItem(m_item.ItemID);

            m_api.llRequestPermissions(m_owner.UUID.ToString(), Debit);

            Assert.Empty(((TestClient)m_owner.ControllingClient).ScriptQuestions);
            Assert.False(Inventory.IsWriteLockedByMe());
        }

        [Fact]
        public void AnsweredQuestionIsKept()
        {
            m_api.llRequestPermissions(m_owner.UUID.ToString(), Debit);
            TestClient client = (TestClient)m_owner.ControllingClient;
            Assert.Single(client.ScriptQuestions);

            client.FireScriptAnswer(m_group.RootPart.UUID, m_item.ItemID, Debit);

            Assert.Equal(m_owner.UUID, m_item.PermsGranter);
            Assert.Equal(Debit, m_item.PermsMask);
            Assert.False(Inventory.IsWriteLockedByMe());
        }

        [Fact]
        public void AnswerAfterTheScriptWasRemovedLeavesTheLockReleased()
        {
            m_api.llRequestPermissions(m_owner.UUID.ToString(), Debit);
            m_group.RootPart.Inventory.RemoveInventoryItem(m_item.ItemID);

            TestClient client = (TestClient)m_owner.ControllingClient;
            client.FireScriptAnswer(m_group.RootPart.UUID, m_item.ItemID, Debit);

            Assert.False(Inventory.IsWriteLockedByMe());
            Assert.Equal(0, PostedPermissionEvents());
        }
    }
}
