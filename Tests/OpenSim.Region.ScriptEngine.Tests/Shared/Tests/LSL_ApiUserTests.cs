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
using System.Threading;
using Nini.Config;
using Xunit;
using OpenMetaverse;
using OpenSim.Framework;
using OpenSim.Region.CoreModules.Framework.UserManagement;
using OpenSim.Region.CoreModules.ServiceConnectorsOut.Presence;
using OpenSim.Region.Framework.Scenes;
using OpenSim.Region.ScriptEngine.Shared.Api;
using OpenSim.Region.ScriptEngine.Shared.ScriptBase;
using OpenSim.Services.Interfaces;
using OpenSim.Tests.Common;

namespace OpenSim.Region.ScriptEngine.Shared.Tests
{
    public class LSL_ApiUserTests : OpenSimTestCase
    {
        private Scene m_scene;
        private MockScriptEngine m_engine;

        public override void SetUp()
        {
            base.SetUp();

            m_engine = new MockScriptEngine();

            m_scene = new SceneHelpers().SetupScene();
            // llRequestAgentData looks users up through IUserManagement, and answers nothing without it.
            IniConfigSource config = new IniConfigSource();
            config.AddConfig("Modules");
            SceneHelpers.SetupSceneModules(m_scene, config, m_engine, new UserManagementModule());
        }

        // llRequestAgentData(DATA_ONLINE) answers at once for an avatar in the region (the fast local path,
        // RequestWithImediatePost). For anyone else it asks the presence service on the dataserver's work
        // pool and posts the dataserver event when the answer comes, caching it for
        // LlRequestAgentDataCacheTimeoutMs; so an offline answer arrives after the call returns.
        [Fact]
        public void TestLlRequestAgentDataOnline()
        {
            TestHelpers.InMethod();

            // Not ParseTail(0x1): other tests in the assembly log that user in, and the presence service the test
            // scenes share would still report them online.
            UUID userId = UUID.Random();

            UserAccount ua1 = UserAccountHelpers.CreateUserWithInventory(m_scene, userId);

            SceneObjectPart part = SceneHelpers.AddSceneObject(m_scene).RootPart;
            TaskInventoryItem scriptItem = TaskInventoryHelpers.AddScript(m_scene.AssetService, part);

            LSL_Api apiGrp1 = new LSL_Api();
            apiGrp1.Initialize(m_engine, part, scriptItem);
            apiGrp1.LlRequestAgentDataCacheTimeoutMs = 20;

            // Not in the region and not online: the presence service's answer, posted from the work pool.
            apiGrp1.llRequestAgentData(userId.ToString(), ScriptBaseClass.DATA_ONLINE);
            Assert.Equal(0, WaitForOnlineReply(scriptItem.ItemID));

            // In the region: answered at once.
            ScenePresence sp = SceneHelpers.AddScenePresence(m_scene, ua1);
            apiGrp1.llRequestAgentData(userId.ToString(), ScriptBaseClass.DATA_ONLINE);
            Assert.Equal(1, WaitForOnlineReply(scriptItem.ItemID));

            // Gone again, once the cached answer has expired: offline.
            m_scene.CloseAgent(userId, false);
            Thread.Sleep(apiGrp1.LlRequestAgentDataCacheTimeoutMs + 50);
            apiGrp1.llRequestAgentData(userId.ToString(), ScriptBaseClass.DATA_ONLINE);
            Assert.Equal(0, WaitForOnlineReply(scriptItem.ItemID));
        }

        // An avatar in another region is online. Its "Only friends and groups know I'm online" is not consulted, and SL
        // ignores it too (main grid, 25 December 2026).
        [Fact]
        public void LlRequestAgentDataOnline_AnAvatarInAnotherRegion_IsOnline()
        {
            UUID userId = UUID.Random();
            UserAccountHelpers.CreateUserWithInventory(m_scene, userId);
            UUID session = UUID.Random();
            ((LocalPresenceServicesConnector)m_scene.PresenceService).m_PresenceService.LoginAgent(userId.ToString(), session, UUID.Random());
            m_scene.PresenceService.ReportAgent(session, UUID.Random());
            SceneObjectPart part = SceneHelpers.AddSceneObject(m_scene).RootPart;
            TaskInventoryItem scriptItem = TaskInventoryHelpers.AddScript(m_scene.AssetService, part);
            LSL_Api api = new();
            api.Initialize(m_engine, part, scriptItem);

            api.llRequestAgentData(userId.ToString(), ScriptBaseClass.DATA_ONLINE);

            Assert.Equal(1, WaitForOnlineReply(scriptItem.ItemID));
        }

        // The simulator can hold an avatar as unknown, after an account lookup that failed for example. The presence service
        // having a session for it is answer enough; without one the script still gets no event, as for a key that is nobody's.
        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public void LlRequestAgentDataOnline_AnAvatarTheSimulatorDoesNotKnow_IsAnsweredWhenItHasASession(bool online)
        {
            UUID userId = UUID.Random();
            UUID session = UUID.Random();
            if (online)
            {
                ((LocalPresenceServicesConnector)m_scene.PresenceService).m_PresenceService.LoginAgent(userId.ToString(), session, UUID.Random());
                m_scene.PresenceService.ReportAgent(session, UUID.Random());
            }
            SceneObjectPart part = SceneHelpers.AddSceneObject(m_scene).RootPart;
            TaskInventoryItem scriptItem = TaskInventoryHelpers.AddScript(m_scene.AssetService, part);
            LSL_Api api = new();
            api.Initialize(m_engine, part, scriptItem);
            FireAndForgetMethod before = Util.FireAndForgetMethod;
            Util.FireAndForgetMethod = FireAndForgetMethod.RegressionTest;   // the lookup runs inside the call
            try
            {
                api.llRequestAgentData(userId.ToString(), ScriptBaseClass.DATA_ONLINE);
            }
            finally
            {
                Util.FireAndForgetMethod = before;
            }

            if (online)
                Assert.Equal(1, WaitForOnlineReply(scriptItem.ItemID));
            else
                Assert.False(m_engine.PostedEvents.ContainsKey(scriptItem.ItemID));
        }

        /// <summary>
        /// Waits up to 10 s for the one dataserver event a DATA_ONLINE request posts, returns its answer
        /// (0 or 1), and clears the posted events.
        /// </summary>
        private int WaitForOnlineReply(UUID itemId)
        {
            DateTime deadline = DateTime.UtcNow.AddSeconds(10);
            while (true)
            {
                lock (m_engine.PostedEvents)
                {
                    if (m_engine.PostedEvents.TryGetValue(itemId, out List<EventParams>? events) && events is { Count: > 0 })
                    {
                        Assert.Single(events);
                        Assert.Equal("dataserver", events[0].EventName);
                        string response = events[0].Params[1].ToString()
                            ?? throw new InvalidOperationException("Dataserver response was null.");
                        int answer = int.Parse(response);
                        m_engine.PostedEvents.Clear();
                        return answer;
                    }
                }
                Assert.True(DateTime.UtcNow < deadline, "no dataserver event within 10 s");
                Thread.Sleep(10);
            }
        }

        // SL: "TRUE ... if the object has no group and the argument is NULL_KEY" (https://wiki.secondlife.com/wiki/LlSameGroup).
        [Theory]
        [InlineData(false, 1)]
        [InlineData(true, 0)]
        public void LlSameGroup_NullKey_IsTrueOnlyWithoutAGroup(bool hasGroup, int expected)
        {
            SceneObjectGroup so = SceneHelpers.AddSceneObject(m_scene);
            so.RootPart.GroupID = hasGroup ? UUID.Random() : UUID.Zero;
            LSL_Api api = new();
            api.Initialize(m_engine, so.RootPart, TaskInventoryHelpers.AddScript(m_scene.AssetService, so.RootPart));

            Assert.Equal(expected, api.llSameGroup(ScriptBaseClass.NULL_KEY).value);
        }

        // SL: OBJECT_ACCOUNT_LEVEL is -1 for anything but an avatar (https://wiki.secondlife.com/wiki/LlGetObjectDetails).
        [Fact]
        public void LlGetObjectDetails_AccountLevelOfAnObject_IsMinusOne()
        {
            SceneObjectGroup so = SceneHelpers.AddSceneObject(m_scene);
            LSL_Api api = new();
            api.Initialize(m_engine, so.RootPart, TaskInventoryHelpers.AddScript(m_scene.AssetService, so.RootPart));

            LSL_Types.list details = api.llGetObjectDetails(so.UUID.ToString(),
                new LSL_Types.list(new LSL_Types.LSLInteger(ScriptBaseClass.OBJECT_ACCOUNT_LEVEL)));

            Assert.Equal(-1, ((LSL_Types.LSLInteger)details.Data[0]).value);
        }

        // [LL-Functions] SameGroupNullKey and AccountLevelAvatarsOnly, both off: the results from before those two fixes.
        [Fact]
        public void WithTheirSettingsOff_NullKeyIsNeverTheSameGroupAndAnObjectsAccountLevelIsOne()
        {
            Nini.Config.IConfig llFunctions = m_engine.ConfigSource.AddConfig("LL-Functions");
            llFunctions.Set("SameGroupNullKey", false);
            llFunctions.Set("AccountLevelAvatarsOnly", false);
            SceneObjectGroup so = SceneHelpers.AddSceneObject(m_scene);
            so.RootPart.GroupID = UUID.Zero;
            LSL_Api api = new();
            api.Initialize(m_engine, so.RootPart, TaskInventoryHelpers.AddScript(m_scene.AssetService, so.RootPart));

            LSL_Types.list details = api.llGetObjectDetails(so.UUID.ToString(),
                new LSL_Types.list(new LSL_Types.LSLInteger(ScriptBaseClass.OBJECT_ACCOUNT_LEVEL)));

            Assert.Equal(0, api.llSameGroup(ScriptBaseClass.NULL_KEY).value);
            Assert.Equal(1, ((LSL_Types.LSLInteger)details.Data[0]).value);
        }
    }
}
