/* Copyright (c) 2026 Covey Stores
 *
 * This Source Code Form is subject to the terms of the Mozilla Public
 * License, v. 2.0. If a copy of the MPL was not distributed with this
 * file, You can obtain one at https://mozilla.org/MPL/2.0/.
 */

using System.Reflection;
using Nini.Config;
using OpenMetaverse;
using OpenSim.Framework;
using OpenSim.Region.Framework.Interfaces;
using OpenSim.Region.Framework.Scenes;
using OpenSim.Region.ScriptEngine.Shared.Api;
using OpenSim.Region.ScriptEngine.Shared.Api.Interfaces;
using OpenSim.Tests.Common;

namespace OpenSim.Region.ScriptEngine.Shared.Tests
{
    /// <summary>
    /// osGetEconomyModule on YEngine: the name of the money module the region loaded, or an empty string when it has
    /// none. Threat level None, so it runs at the lowest OSSL threat level.
    /// </summary>
    // OSSL_Api keeps its settings in statics read once; each test resets them, as OSSL_ApiWeatherTests does. The
    // assembly runs its tests one at a time (LSL_ApiHttpTests.cs: DisableTestParallelization).
    public class OSSL_ApiEconomyModuleTests : OpenSimTestCase
    {
        private sealed class NamedMoneyModule(string name) : IMoneyModule, INonSharedRegionModule
        {
            public string Name => name;
            public Type? ReplaceableInterface => null;
            public void Initialise(IConfigSource source) { }
            public void Close() { }
            public void AddRegion(Scene scene) { }
            public void RemoveRegion(Scene scene) { }
            public void RegionLoaded(Scene scene) { }

            public bool ObjectGiveMoney(UUID objectID, UUID fromID, UUID toID, int amount, UUID txn, out string reason)
            {
                reason = string.Empty;
                return false;
            }

            public int GetBalance(UUID agentID) => 0;
            public bool UploadCovered(UUID agentID, int amount) => true;
            public bool AmountCovered(UUID agentID, int amount) => true;
            public void ApplyCharge(UUID agentID, int amount, MoneyTransactionType type, string extraData = "") { }
            public void ApplyUploadCharge(UUID agentID, int amount, string text) { }
            public void MoveMoney(UUID fromUser, UUID toUser, int amount, string text) { }
            public bool MoveMoney(UUID fromUser, UUID toUser, int amount, MoneyTransactionType type, string text) => false;
            public int UploadCharge => 0;
            public int GroupCreationCharge => 0;
            public event ObjectPaid OnObjectPaid { add { } remove { } }
        }

        private Scene m_scene = null!;
        private OSSL_Api m_api = null!;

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

        private void Setup(IMoneyModule? money)
        {
            ResetOsslSharedState();
            IConfigSource config = new IniConfigSource();
            config.AddConfig("XEngine").Set("Enabled", "true");
            IConfig ossl = config.AddConfig("OSSL");
            ossl.Set("DebuggerSafe", false);
            ossl.Set("AllowOSFunctions", "true");
            ossl.Set("OSFunctionThreatLevel", "None");

            m_scene = new SceneHelpers().SetupScene();
            SceneHelpers.SetupSceneModules(m_scene, config);
            var engine = new MockScriptEngine();
            engine.Initialise(config);
            engine.AddRegion(m_scene);
            if (money != null) m_scene.RegisterModuleInterface<IMoneyModule>(money);

            UUID owner = TestHelpers.ParseTail(0x1);
            SceneObjectGroup group = SceneHelpers.CreateSceneObject(1, owner, 0x10);
            m_scene.AddSceneObject(group);

            var item = new TaskInventoryItem { ItemID = UUID.Random(), OwnerID = owner, Name = "economy script" };
            m_api = new OSSL_Api();
            m_api.Initialize(engine, group.RootPart, item);
        }

        [Fact]
        public void OsGetEconomyModule_WithAMoneyModule_ReturnsItsName()
        {
            TestHelpers.InMethod();
            Setup(new NamedMoneyModule("DTLNSLMoneyModule"));

            string name = m_api.osGetEconomyModule();

            Assert.Equal("DTLNSLMoneyModule", name);
        }

        [Fact]
        public void OsGetEconomyModule_WithNoMoneyModule_ReturnsEmpty()
        {
            TestHelpers.InMethod();
            Setup(null);

            string name = m_api.osGetEconomyModule();

            Assert.Equal(string.Empty, name);
        }
    }
}
