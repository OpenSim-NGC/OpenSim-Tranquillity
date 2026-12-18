/*
 * This Source Code Form is subject to the terms of the Mozilla Public
 * License, v. 2.0. If a copy of the MPL was not distributed with this
 * file, You can obtain one at https://mozilla.org/MPL/2.0/.
 */

using Nini.Config;
using OpenMetaverse;
using OpenSim.Framework;
using OpenSim.Region.Framework.Scenes;
using OpenSim.Region.ScriptEngine.Shared.Api;
using OpenSim.Tests.Common;
using Xunit;

namespace OpenSim.Region.ScriptEngine.Shared.Tests
{
    /// <summary>
    /// YEngine's llGetAttachedList answers "NOT FOUND" and "NOT ON REGION" as SL spells them, so scripts written for SL
    /// that compare the first item with those strings work here too.
    /// </summary>
    public class LSL_ApiAttachedListTests : OpenSimTestCase
    {
        private Scene m_scene = null!;
        private LSL_Api m_api = null!;

        private void Build()
        {
            MockScriptEngine engine = new MockScriptEngine();
            m_scene = new SceneHelpers().SetupScene();
            SceneHelpers.SetupSceneModules(m_scene, new IniConfigSource(), engine);

            SceneObjectGroup host = SceneHelpers.AddSceneObject(m_scene, 1, TestHelpers.ParseTail(0x1), "host-", 0x100);
            TaskInventoryItem script = TaskInventoryHelpers.AddScript(m_scene.AssetService, host.RootPart);
            m_api = new LSL_Api();
            m_api.Initialize(engine, host.RootPart, script);
        }

        [Fact]
        public void NoSuchAvatar_IsNotFound()
        {
            Build();
            Assert.Equal("NOT FOUND", m_api.llGetAttachedList(TestHelpers.ParseTail(0x99).ToString()).GetStringItem(0));
            Assert.Equal("NOT FOUND", m_api.llGetAttachedList("not a key").GetStringItem(0));
        }

        [Fact]
        public void ChildAgent_IsNotOnRegion()
        {
            Build();
            ScenePresence sp = SceneHelpers.AddScenePresence(m_scene, TestHelpers.ParseTail(0x2));
            sp.MakeChildAgent(0);
            Assert.Equal("NOT ON REGION", m_api.llGetAttachedList(sp.UUID.ToString()).GetStringItem(0));
        }

        [Fact]
        public void AvatarHere_WithNoAttachments_IsAnEmptyList()
        {
            Build();
            ScenePresence sp = SceneHelpers.AddScenePresence(m_scene, TestHelpers.ParseTail(0x2));
            Assert.Equal(0, m_api.llGetAttachedList(sp.UUID.ToString()).Length);
        }
    }
}
