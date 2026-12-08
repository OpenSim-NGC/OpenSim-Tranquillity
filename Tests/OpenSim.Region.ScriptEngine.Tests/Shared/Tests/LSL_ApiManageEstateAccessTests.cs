/*
 * Copyright (c) 2026, Tranquillity - OpenSimulator NGC
 * Utopia Skye LLC
 *
 * This Source Code Form is subject to the terms of the
 * Mozilla Public License, v. 2.0. If a copy of the MPL was not distributed
 * with this file, You can obtain one at http://mozilla.org/MPL/2.0/.
 */

using System;
using System.Linq;
using Nini.Config;
using OpenMetaverse;

using OpenSim.Framework;
using OpenSim.Region.CoreModules.World.Estate;
using OpenSim.Region.Framework.Scenes;
using OpenSim.Region.ScriptEngine.Shared.Api;
using OpenSim.Region.ScriptEngine.Shared.ScriptBase;
using OpenSim.Services.Interfaces;
using OpenSim.Tests.Common;

namespace OpenSim.Region.ScriptEngine.Shared.Tests
{
    /// <summary>
    /// YEngine's llManageEstateAccess bans and unbans by the estate's ban list, whatever the estate's DenyAnonymous
    /// and DenyMinors rules say about the avatar, and stores each change and raises the estate change as the estate
    /// tools do, so it survives a restart and reaches the estate's other regions.
    /// </summary>
    public class LSL_ApiManageEstateAccessTests : OpenSimTestCase
    {
        private Scene m_scene = null!;
        private LSL_Api m_api = null!;
        private EstateSettings m_estate = null!;
        private int m_stores;
        private int m_changes;

        private void Build(bool denyAnonymous, bool denyMinors)
        {
            MockScriptEngine engine = new MockScriptEngine();
            m_scene = new SceneHelpers().SetupScene();
            SceneHelpers.SetupSceneModules(m_scene, new IniConfigSource(), engine);
            m_scene.Permissions.OnIsAdministrator += _ => false;   // an empty test scene is otherwise god-mode for all

            m_scene.RegisterModuleInterface<IEstateDataService>(StubProxy.Create<IEstateDataService>((m, a) =>
            {
                if (m.Name == nameof(IEstateDataService.StoreEstateSettings))
                    m_stores++;
                return (false, null!);
            }));

            EstateManagementModule estateModule = new EstateManagementModule();
            estateModule.Initialise(new IniConfigSource());
            estateModule.AddRegion(m_scene);
            estateModule.OnEstateInfoChange += region => m_changes++;

            UUID owner = TestHelpers.ParseTail(0x1);
            m_estate = m_scene.RegionInfo.EstateSettings;
            m_estate.EstateOwner = owner;
            m_estate.DenyAnonymous = denyAnonymous;
            m_estate.DenyMinors = denyMinors;

            SceneObjectGroup host = SceneHelpers.AddSceneObject(m_scene, 1, owner, "host-", 0x100);
            TaskInventoryItem script = TaskInventoryHelpers.AddScript(m_scene.AssetService, host.RootPart);
            m_api = new LSL_Api();
            m_api.Initialize(engine, host.RootPart, script);
        }

        /// <summary>An avatar with an account and no user flags: neither payment info on file nor age verified.</summary>
        private UUID Stranger(int tail)
        {
            return UserAccountHelpers.CreateUserWithInventory(m_scene, TestHelpers.ParseTail(tail)).PrincipalID;
        }

        private bool HasBan(UUID id)
        {
            return m_estate.EstateBans.Any(b => b.BannedUserID == id);
        }

        [Theory]
        [InlineData(false, false)]
        [InlineData(true, false)]
        [InlineData(false, true)]
        [InlineData(true, true)]
        public void BannedAgentAdd_Stranger_AddsTheBanAndStoresTheEstate(bool denyAnonymous, bool denyMinors)
        {
            Build(denyAnonymous, denyMinors);
            UUID stranger = Stranger(0x10);

            int result = m_api.llManageEstateAccess(ScriptBaseClass.ESTATE_ACCESS_BANNED_AGENT_ADD, stranger.ToString());

            Assert.Equal(1, result);
            Assert.True(HasBan(stranger), "the ban is not on the estate's ban list");
            Assert.Equal(1, m_stores);
            Assert.Equal(1, m_changes);
        }

        [Fact]
        public void BannedAgentAdd_AlreadyBanned_ReturnsTrueWithoutStoringAgain()
        {
            Build(true, false);
            UUID stranger = Stranger(0x10);
            m_api.llManageEstateAccess(ScriptBaseClass.ESTATE_ACCESS_BANNED_AGENT_ADD, stranger.ToString());

            int result = m_api.llManageEstateAccess(ScriptBaseClass.ESTATE_ACCESS_BANNED_AGENT_ADD, stranger.ToString());

            Assert.Equal(1, result);
            Assert.Single(m_estate.EstateBans);
            Assert.Equal(1, m_stores);
        }

        [Fact]
        public void BannedAgentRemove_StrangerWithNoBanOnDenyAnonymousEstate_ReturnsFalse()
        {
            Build(true, false);
            UUID stranger = Stranger(0x10);

            int result = m_api.llManageEstateAccess(ScriptBaseClass.ESTATE_ACCESS_BANNED_AGENT_REMOVE, stranger.ToString());

            Assert.Equal(0, result);
            Assert.Equal(0, m_stores);
            Assert.Equal(0, m_changes);
        }

        [Fact]
        public void BannedAgentRemove_BannedOnDenyAnonymousEstate_RemovesTheBanAndStoresTheEstate()
        {
            Build(true, false);
            UUID stranger = Stranger(0x10);
            m_estate.AddBan(new EstateBan { EstateID = m_estate.EstateID, BannedUserID = stranger });

            int result = m_api.llManageEstateAccess(ScriptBaseClass.ESTATE_ACCESS_BANNED_AGENT_REMOVE, stranger.ToString());

            Assert.Equal(1, result);
            Assert.False(HasBan(stranger));
            Assert.Equal(1, m_stores);
            Assert.Equal(1, m_changes);
        }

        [Fact]
        public void AllowedAgentAdd_Stranger_StoresTheEstate()
        {
            Build(false, false);
            UUID stranger = Stranger(0x10);

            int result = m_api.llManageEstateAccess(ScriptBaseClass.ESTATE_ACCESS_ALLOWED_AGENT_ADD, stranger.ToString());

            Assert.Equal(1, result);
            Assert.True(m_estate.HasAccess(stranger));
            Assert.Equal(1, m_stores);
            Assert.Equal(1, m_changes);
        }
    }
}
