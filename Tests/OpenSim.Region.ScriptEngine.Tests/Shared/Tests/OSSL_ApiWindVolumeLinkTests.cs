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
using OpenSim.Region.CoreModules.World.Wind;
using OpenSim.Region.Framework.Interfaces;
using OpenSim.Region.Framework.Scenes;
using OpenSim.Region.ScriptEngine.Shared.Api;
using OpenSim.Region.ScriptEngine.Shared.Api.Interfaces;
using OpenSim.Region.ScriptEngine.Shared.ScriptBase;
using OpenSim.Tests.Common;

namespace OpenSim.Region.ScriptEngine.Shared.Tests
{
    /// <summary>
    /// A wind volume follows the prim whose script made it, across link and unlink, for osWindVolumeCreate as for
    /// iwWindVolumeCreate: the script still lists and removes it, and it ends with the object that now holds the prim.
    /// </summary>
    // OSSL_Api keeps its settings in statics read once; each test resets them before and after. The assembly runs its
    // tests one at a time, so the reset cannot race another class.
    public class OSSL_ApiWindVolumeLinkTests : OpenSimTestCase
    {
        private Scene m_scene = null!;
        private MockScriptEngine m_engine = null!;
        private UUID m_owner;
        private SceneObjectGroup m_group = null!;
        private SceneObjectPart m_prim = null!;

        private static void ResetOsslSharedState()
        {
            Type api = typeof(OSSL_Api);
            void Set(string name, object? value)
                => api.GetField(name, BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public)!.SetValue(null, value);
            Set("m_doneSharedInit", false);
            Set("m_OSFunctionsEnabled", false);
            Set("m_PermissionErrortoOwner", false);
            Set("m_MaxThreatLevel", ThreatLevel.VeryLow);
            Set("m_osslconfig", null);
            ((System.Collections.IDictionary)api.GetField("m_FunctionPerms", BindingFlags.Static | BindingFlags.NonPublic)!.GetValue(null)!).Clear();
        }

        public override void Dispose()
        {
            ResetOsslSharedState();
            base.Dispose();
        }

        private WindModule Setup()
        {
            ResetOsslSharedState();
            IConfigSource config = new IniConfigSource();
            config.AddConfig("XEngine").Set("Enabled", "true");
            IConfig ossl = config.AddConfig("OSSL");
            ossl.Set("DebuggerSafe", false);
            ossl.Set("AllowOSFunctions", "true");
            ossl.Set("OSFunctionThreatLevel", "Severe");
            config.AddConfig("Wind").Set("wind_plugin", "ConfigurableWind");
            config.AddConfig("Weather").Set("enabled", "true");

            m_scene = new SceneHelpers().SetupScene();
            SceneHelpers.SetupSceneModules(m_scene, config);
            m_engine = new MockScriptEngine();
            m_engine.Initialise(config);
            m_engine.AddRegion(m_scene);

            m_owner = TestHelpers.ParseTail(0x1);
            m_group = SceneHelpers.CreateSceneObject(1, m_owner, 0x10);
            m_scene.AddSceneObject(m_group);
            m_prim = m_group.RootPart;
            m_scene.Permissions.OnIssueEstateCommand += (user, ownerCommand) => user == m_owner;

            var module = new WindModule();
            module.Initialise(config);
            module.AddRegion(m_scene);
            return module;
        }

        private OSSL_Api Api(SceneObjectPart part)
        {
            var item = new TaskInventoryItem { ItemID = UUID.Random(), OwnerID = m_owner, Name = "wind volume script" };
            var api = new OSSL_Api();
            api.Initialize(m_engine, part, item);
            return api;
        }

        private static LSL_Types.list Volume()
            => new LSL_Types.list(
                (LSL_Types.LSLInteger)WindVolumeRules.WV_CENTER, new LSL_Types.Vector3(60, 128, 60),
                (LSL_Types.LSLInteger)WindVolumeRules.WV_RADIUS, new LSL_Types.LSLFloat(10),
                (LSL_Types.LSLInteger)WindVolumeRules.WV_VELOCITY, new LSL_Types.Vector3(5, 0, 0),
                (LSL_Types.LSLInteger)WindVolumeRules.WV_LIFETIME, new LSL_Types.LSLFloat(600));

        // The scripted prim's object is linked into another object, which becomes the linkset's root.
        private SceneObjectGroup LinkIntoAnother()
        {
            SceneObjectGroup target = SceneHelpers.AddSceneObject(m_scene, "target", m_owner);
            target.LinkToGroup(m_prim.ParentGroup);
            Assert.Same(target, m_prim.ParentGroup);
            return target;
        }

        // The scripted prim gets a child; the volume's script is in the child, which is then unlinked.
        private (SceneObjectGroup Old, SceneObjectPart Child) ChildOfTheScriptedObject()
        {
            SceneObjectGroup old = m_group;
            SceneObjectGroup extra = SceneHelpers.AddSceneObject(m_scene, "child", m_owner);
            UUID childId = extra.UUID;
            old.LinkToGroup(extra);
            return (old, m_scene.GetSceneObjectPart(childId));
        }

        private void Unlink(SceneObjectGroup old, SceneObjectPart child)
        {
            old.DelinkFromGroup(child.LocalId, true);
            Assert.NotSame(old, child.ParentGroup);
        }

        [Fact]
        public void AfterItsObjectIsLinkedIntoAnotherTheScriptListsAndRemovesItsVolume()
        {
            TestHelpers.InMethod();
            WindModule wind = Setup();
            var api = Api(m_group.RootPart);
            int handle = api.osWindVolumeCreate(Volume());
            Assert.True(handle >= 1, $"got {handle}");

            LinkIntoAnother();

            Assert.Equal(handle, (int)api.osWindVolumes().Data.Cast<LSL_Types.LSLInteger>().Select(i => i.value).FirstOrDefault());
            Assert.Equal(WindVolumeError.Ok, (int)api.osWindVolumeRemove(handle));
            Assert.Equal(0, wind.WindVolumes.Count);
        }

        [Fact]
        public void AfterItsPrimIsUnlinkedTheScriptListsAndRemovesItsVolume()
        {
            TestHelpers.InMethod();
            WindModule wind = Setup();
            var (old, child) = ChildOfTheScriptedObject();
            var api = Api(child);
            int handle = api.osWindVolumeCreate(Volume());
            Assert.True(handle >= 1, $"got {handle}");

            Unlink(old, child);

            Assert.Empty(Api(m_group.RootPart).osWindVolumes().Data);
            Assert.Equal(WindVolumeError.NotAllowed, (int)Api(m_group.RootPart).osWindVolumeRemove(handle));
            Assert.Equal(handle, (int)api.osWindVolumes().Data.Cast<LSL_Types.LSLInteger>().Select(i => i.value).FirstOrDefault());
            Assert.Equal(WindVolumeError.Ok, (int)api.osWindVolumeRemove(handle));
            Assert.Equal(0, wind.WindVolumes.Count);
        }

        [Fact]
        public void DeletingTheLinksetItsObjectWasLinkedIntoEndsTheVolume()
        {
            TestHelpers.InMethod();
            WindModule wind = Setup();
            Assert.True(Api(m_group.RootPart).osWindVolumeCreate(Volume()).value >= 1);

            SceneObjectGroup target = LinkIntoAnother();
            m_scene.DeleteSceneObject(target, false);

            Assert.Equal(0, wind.WindVolumes.Count);
        }

        [Fact]
        public void DeletingTheUnlinkedPrimEndsTheVolumeAndDeletingItsOldLinksetDoesNot()
        {
            TestHelpers.InMethod();
            WindModule wind = Setup();
            var (old, child) = ChildOfTheScriptedObject();
            Assert.True(Api(child).osWindVolumeCreate(Volume()).value >= 1);
            Unlink(old, child);

            m_scene.DeleteSceneObject(old, false);
            Assert.Equal(1, wind.WindVolumes.Count);

            m_scene.DeleteSceneObject(child.ParentGroup, false);
            Assert.Equal(0, wind.WindVolumes.Count);
        }
    }
}
