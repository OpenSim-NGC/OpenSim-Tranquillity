/*
 * Copyright (c) 2026 Legion Builds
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

using System.Reflection;

using Nini.Config;
using OpenMetaverse;

using OpenSim.Framework;
using OpenSim.Region.ClientStack.LindenCaps;
using OpenSim.Region.CoreModules.World.Land;
using OpenSim.Region.Framework.Interfaces;
using OpenSim.Region.Framework.Scenes;
using OpenSim.Services.Interfaces;
using OpenSim.Tests.Common;
using Xunit;

namespace OpenSim.Region.ClientStack.Linden.Tests
{
    /// <summary>
    /// An avatar blocking an Experience ends the permission grants it gave to that Experience's scripts, whichever
    /// script engine runs them. SL wiki, experience_permissions_denied: the event is raised when "The agent has
    /// blocked the experience from the experience profile", with XP_ERROR_NOT_PERMITTED (4).
    /// </summary>
    // No test reaches a network service. Test grouping: each test builds its own scene and stand-ins and touches no
    // process-wide state (the class does not derive from OpenSimTestCase, which clears MainServer), so it runs in
    // parallel.
    public class ExperienceBlockGrantTests
    {
        /// <summary>The mask YEngine records for an Experience grant (LSL_Api.cs, llRequestExperiencePermissions).</summary>
        private const int YEngineExperienceMask = 408628;

        /// <summary>
        /// The permissions an Experience grants, as SL lists them for llRequestExperiencePermissions:
        /// PERMISSION_TAKE_CONTROLS | PERMISSION_TRIGGER_ANIMATION | PERMISSION_ATTACH | PERMISSION_TRACK_CAMERA |
        /// PERMISSION_CONTROL_CAMERA | PERMISSION_TELEPORT.
        /// </summary>
        private const int SLExperienceMask = 0x1C34;

        private const int XP_ERROR_NOT_PERMITTED = 4;
        private const int XP_ERROR_NOT_PERMITTED_LAND = 17;

        private readonly UUID m_blocked = UUID.Random();
        private readonly UUID m_other = UUID.Random();

        private readonly TestScene m_scene;
        private readonly StubExperienceService m_service;
        private readonly ExperienceModule m_module;
        private readonly ScenePresence m_avatar;
        private readonly RecordingEngine m_engineA;
        private readonly RecordingEngine m_engineB;
        private readonly List<(UUID partId, UUID itemId, UUID granter, UUID experience, int mask, int reason)> m_revoked = new();

        public ExperienceBlockGrantTests()
        {
            m_scene = new SceneHelpers().SetupScene();

            IExperienceService service = StubExperienceService.Create();
            m_service = (StubExperienceService)(object)service;
            m_scene.RegisterModuleInterface(service);
            m_engineA = RecordingEngine.Create("EngineA");
            m_engineB = RecordingEngine.Create("EngineB");
            m_scene.StackModuleInterface<IScriptModule>((IScriptModule)(object)m_engineA);
            m_scene.StackModuleInterface<IScriptModule>((IScriptModule)(object)m_engineB);

            IConfigSource config = new IniConfigSource();
            config.AddConfig("Experience");
            config.Configs["Experience"].Set("Enabled", "true");

            m_module = new ExperienceModule();
            SceneHelpers.SetupSceneModules(m_scene, config, m_module);

            // What its arrival starts on another thread is done here, before a test begins
            FireAndForgetMethod threads = Util.FireAndForgetMethod;
            Util.FireAndForgetMethod = FireAndForgetMethod.None;
            try
            {
                m_avatar = SceneHelpers.AddScenePresence(m_scene, UUID.Random());
            }
            finally
            {
                Util.FireAndForgetMethod = threads;
            }
            Assert.Equal(2, m_service.Fetches);   // for the new client, and as it became a root agent

            m_scene.EventManager.OnExperiencePermissionsRevoked +=
                (partId, itemId, granter, experience, mask, reason) => m_revoked.Add((partId, itemId, granter, experience, mask, reason));
        }

        [Fact]
        public void AGrantWithAnotherMaskEndsWhenTheAvatarBlocksTheExperience()
        {
            var (_, item) = AddScript(m_blocked, m_avatar.UUID, SLExperienceMask);

            Assert.True(m_module.SetExperiencePermissions(m_avatar.UUID, m_blocked, false));

            Assert.Equal(UUID.Zero, item.PermsGranter);
            Assert.Equal(0, item.PermsMask);
            foreach (RecordingEngine engine in new[] { m_engineA, m_engineB })
            {
                var post = Assert.Single(engine.Posts);
                Assert.Equal(item.ItemID, post.itemId);
                Assert.Equal("experience_permissions_denied", post.name);
                Assert.Equal(new object[] { m_avatar.UUID.ToString(), XP_ERROR_NOT_PERMITTED }, post.args);
            }
        }

        /// <summary>The script holds the avatar's movement keys. Without the grant it could not let go of them itself.</summary>
        [Fact]
        public void ABlockGivesTheControlsBackToTheAvatar()
        {
            var (part, item) = AddScript(m_blocked, m_avatar.UUID, YEngineExperienceMask);
            var (otherPart, other) = AddScript(m_other, m_avatar.UUID, SLExperienceMask);
            m_avatar.RegisterControlEventsToScript(1, 1, 0, part.LocalId, item.ItemID);
            m_avatar.RegisterControlEventsToScript(1, 1, 0, otherPart.LocalId, other.ItemID);

            m_module.SetExperiencePermissions(m_avatar.UUID, m_blocked, false);

            Assert.False(m_avatar.HasScriptControls(item.ItemID));
            Assert.True(m_avatar.HasScriptControls(other.ItemID));
        }

        [Fact]
        public void TheSignalIsRaisedOncePerScriptWithTheGrantItLost()
        {
            var (partA, itemA) = AddScript(m_blocked, m_avatar.UUID, SLExperienceMask);
            // PERMISSION_TAKE_CONTROLS | PERMISSION_TRIGGER_ANIMATION, in another object
            var (partB, itemB) = AddScript(m_blocked, m_avatar.UUID, 0x14);

            m_module.SetExperiencePermissions(m_avatar.UUID, m_blocked, false);

            Assert.Equal(2, m_revoked.Count);
            Assert.Single(m_revoked, r => r.itemId == itemA.ItemID);
            Assert.Single(m_revoked, r => r.itemId == itemB.ItemID);
            Assert.Contains((partA.UUID, itemA.ItemID, m_avatar.UUID, m_blocked, SLExperienceMask, XP_ERROR_NOT_PERMITTED), m_revoked);
            Assert.Contains((partB.UUID, itemB.ItemID, m_avatar.UUID, m_blocked, 0x14, XP_ERROR_NOT_PERMITTED), m_revoked);
        }

        [Fact]
        public void TheSignalComesAfterTheGrantIsClearedAndTheScriptIsTold()
        {
            var (_, item) = AddScript(m_blocked, m_avatar.UUID, SLExperienceMask);
            int maskSeen = -1;
            int postsSeen = -1;
            m_scene.EventManager.OnExperiencePermissionsRevoked += (partId, itemId, granter, experience, mask, reason) =>
            {
                maskSeen = item.PermsMask;
                postsSeen = m_engineA.Posts.Count + m_engineB.Posts.Count;
            };

            m_module.SetExperiencePermissions(m_avatar.UUID, m_blocked, false);

            Assert.Equal(0, maskSeen);
            Assert.Equal(2, postsSeen);
        }

        [Fact]
        public void GrantsFromAnotherAvatarOrForAnotherExperienceAreUntouched()
        {
            UUID otherAvatar = UUID.Random();
            var (_, fromOtherAvatar) = AddScript(m_blocked, otherAvatar, SLExperienceMask);
            var (_, otherExperience) = AddScript(m_other, m_avatar.UUID, SLExperienceMask);
            // A script in no Experience holding the avatar's ordinary grant.
            var (_, noExperience) = AddScript(UUID.Zero, m_avatar.UUID, 0x14);
            // YEngine's grant for another Experience the estate allows and the avatar allowed stays, as before.
            m_scene.RegionInfo.EstateSettings.AllowedExperiences = new[] { m_other };
            m_module.SetExperiencePermissions(m_avatar.UUID, m_other, true);
            var (_, otherExperienceYEngine) = AddScript(m_other, m_avatar.UUID, YEngineExperienceMask);

            m_module.SetExperiencePermissions(m_avatar.UUID, m_blocked, false);

            AssertGrant(fromOtherAvatar, otherAvatar, SLExperienceMask);
            AssertGrant(otherExperience, m_avatar.UUID, SLExperienceMask);
            AssertGrant(noExperience, m_avatar.UUID, 0x14);
            AssertGrant(otherExperienceYEngine, m_avatar.UUID, YEngineExperienceMask);
            Assert.Empty(m_engineA.Posts);
            Assert.Empty(m_engineB.Posts);
            Assert.Empty(m_revoked);
        }

        // ── a script's grant, in one step with the check for a block ──

        private ExperiencePermission Grant(UUID experience, bool save, Action grant)
            => m_module.GrantUnlessBlocked(m_scene.RegionInfo.RegionID, m_avatar.UUID, experience, save, grant);

        [Fact]
        public void AYesIsSavedAndKnownBeforeTheScriptGetsItsGrant()
        {
            var saved = new List<ExperiencePermission>();
            m_service.Update = (_, permission) => { saved.Add(permission); return true; };
            int grants = 0;

            Assert.Equal(ExperiencePermission.Allowed, Grant(m_other, true, () =>
            {
                grants++;
                Assert.Equal(new[] { ExperiencePermission.Allowed }, saved);
                Assert.Equal(ExperiencePermission.Allowed, m_module.GetExperiencePermission(m_avatar.UUID, m_other));
            }));
            Assert.Equal(1, grants);
        }

        [Fact]
        public void AGrantWithNoNewAnswerNeedsOneThatIsStoredAndSavesNothing()
        {
            m_service.Update = (_, _) => throw new InvalidOperationException("nothing may be saved");
            Assert.Equal(ExperiencePermission.None, Grant(m_other, false, () => Assert.Fail("granted")));

            m_service.Fetch = _ => new Dictionary<UUID, bool> { [m_other] = true };
            int grants = 0;
            Assert.Equal(ExperiencePermission.Allowed, Grant(m_other, false, () => grants++));
            Assert.Equal(1, grants);
            Assert.Equal(ExperiencePermission.Allowed, m_module.GetExperiencePermission(m_avatar.UUID, m_other));
        }

        /// <summary>The avatar forgets the Experience after the script's request found it allowed.</summary>
        [Fact]
        public void AnExperienceForgottenMeanwhileGrantsNothing()
        {
            m_module.SetExperiencePermissions(m_avatar.UUID, m_other, true);
            m_module.ForgetExperiencePermissions(m_avatar.UUID, m_other);

            Assert.Equal(ExperiencePermission.None, Grant(m_other, false, () => Assert.Fail("granted")));
        }

        [Fact]
        public void ABlockEndsTheGrantsInEveryRegionOfTheSimulator()
        {
            var second = new SceneHelpers().SetupScene();
            second.RegisterModuleInterface<IExperienceService>((IExperienceService)(object)m_service);
            m_module.AddRegion(second);
            m_module.RegionLoaded(second);
            var (_, here) = AddScript(m_blocked, m_avatar.UUID, SLExperienceMask);
            var (_, item) = AddScript(second, m_blocked, m_avatar.UUID, SLExperienceMask);
            var (_, other) = AddScript(second, m_other, m_avatar.UUID, SLExperienceMask);
            Assert.Null(second.GetScenePresence(m_avatar.UUID));

            Assert.True(m_module.SetExperiencePermissions(m_avatar.UUID, m_blocked, false));

            AssertGrant(here, UUID.Zero, 0);
            AssertGrant(item, UUID.Zero, 0);
            AssertGrant(other, m_avatar.UUID, SLExperienceMask);
        }

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public void ABlockSetInAnotherSimulatorStays(bool save)
        {
            // The module here doesn't know it yet
            m_service.Fetch = _ => new Dictionary<UUID, bool> { [m_blocked] = false };
            m_service.Update = (_, _) => throw new InvalidOperationException("nothing may be saved");
            var (_, earlier) = AddScript(m_blocked, m_avatar.UUID, SLExperienceMask);

            Assert.Equal(ExperiencePermission.Blocked, Grant(m_blocked, save, () => Assert.Fail("granted")));
            Assert.Equal(ExperiencePermission.Blocked, m_module.GetExperiencePermission(m_avatar.UUID, m_blocked));
            AssertGrant(earlier, UUID.Zero, 0);
        }

        /// <summary>
        /// The avatar was away, blocked the Experience there, and comes back: as a new client, or over a border while its
        /// child agent was still here.
        /// </summary>
        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public void ABlockSetInAnotherSimulatorEndsTheGrantsHereWhenTheAvatarReturns(bool newClient)
        {
            var (_, item) = AddScript(m_blocked, m_avatar.UUID, SLExperienceMask);
            var (_, other) = AddScript(m_other, m_avatar.UUID, SLExperienceMask);
            m_service.Fetch = _ => new Dictionary<UUID, bool> { [m_blocked] = false, [m_other] = true };

            if (newClient)
                m_scene.EventManager.TriggerOnNewClient(m_avatar.ControllingClient);
            else
                m_scene.EventManager.TriggerOnMakeRootAgent(m_avatar);

            Assert.True(SpinWait.SpinUntil(() => m_revoked.Count != 0, 10000), "the grant stays");
            AssertGrant(item, UUID.Zero, 0);
            AssertGrant(other, m_avatar.UUID, SLExperienceMask);
            Assert.Equal(new object[] { m_avatar.UUID.ToString(), XP_ERROR_NOT_PERMITTED }, Assert.Single(m_engineA.Posts).args);
        }

        [Fact]
        public void AnAnswerThatCannotBeReadOrSavedGrantsNothing()
        {
            void None() => Assert.Equal(ExperiencePermission.None, Grant(m_other, true, () => Assert.Fail("granted")));
            m_service.Update = (_, _) => false;
            None();
            m_service.Update = (_, _) => throw new InvalidOperationException("service down");
            None();
            m_service.Update = (_, _) => true;
            m_service.Fetch = _ => null;
            None();
            m_service.Fetch = _ => throw new InvalidOperationException("service down");
            None();

            Assert.Equal(ExperiencePermission.None, m_module.GetExperiencePermission(m_avatar.UUID, m_other));
        }

        [Fact]
        public void ARegionTheModuleDoesNotServeGrantsNothing()
            => Assert.Equal(ExperiencePermission.None,
                m_module.GrantUnlessBlocked(UUID.Random(), m_avatar.UUID, m_other, true, () => Assert.Fail("granted")));

        /// <summary>
        /// The avatar blocks the Experience while its earlier yes is being handled: before the save, or between the grant
        /// and the message to the script. The block waits, then ends the whole grant, and the script hears of it last.
        /// </summary>
        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void ABlockSetWhileAGrantIsMadeEndsIt(bool afterTheSave)
        {
            ExperiencePermission stored = ExperiencePermission.None;
            m_service.Update = (_, permission) => { stored = permission; return true; };
            var (_, item) = AddScript(m_blocked, UUID.Zero, 0);
            var block = new Thread(() => m_module.SetExperiencePermissions(m_avatar.UUID, m_blocked, false)) { IsBackground = true };
            void Block()
            {
                block.Start();
                Assert.True(SpinWait.SpinUntil(() => (block.ThreadState & (ThreadState.WaitSleepJoin | ThreadState.Stopped)) != 0, 10000));
                Thread.Sleep(50);
                Assert.True((block.ThreadState & ThreadState.WaitSleepJoin) != 0, "the block did not wait");
            }
            m_service.Fetch = _ =>
            {
                if (!afterTheSave) Block();
                return new Dictionary<UUID, bool>();
            };

            Assert.Equal(ExperiencePermission.Allowed, Grant(m_blocked, true, () =>
            {
                item.PermsGranter = m_avatar.UUID;
                item.PermsMask = SLExperienceMask;
                if (afterTheSave) Block();
                ((IScriptModule)(object)m_engineA).PostScriptEvent(item.ItemID, "experience_permissions", new object[] { m_avatar.UUID.ToString() });
            }));

            Assert.True(block.Join(10000));
            Assert.Equal(ExperiencePermission.Blocked, stored);
            Assert.Equal(ExperiencePermission.Blocked, m_module.GetExperiencePermission(m_avatar.UUID, m_blocked));
            Assert.Equal(UUID.Zero, item.PermsGranter);
            Assert.Equal(0, item.PermsMask);
            Assert.Equal(new[] { "experience_permissions", "experience_permissions_denied" }, m_engineA.Posts.Select(p => p.name));
            Assert.Single(m_revoked);
        }

        [Fact]
        public void AnExperienceAllowedAgainWhileItsBlockEndsGrantsKeepsTheNewGrant()
        {
            AddScript(m_blocked, m_avatar.UUID, SLExperienceMask);
            var (_, item) = AddScript(m_blocked, UUID.Zero, 0);
            var allow = new Thread(() =>
            {
                m_module.SetExperiencePermissions(m_avatar.UUID, m_blocked, true);
                Grant(m_blocked, true, () =>
                {
                    item.PermsGranter = m_avatar.UUID;
                    item.PermsMask = SLExperienceMask;
                });
            }) { IsBackground = true };
            bool waited = false;
            m_scene.EventManager.OnExperiencePermissionsRevoked += (_, itemId, _, _, _, _) =>
            {
                if (itemId == item.ItemID || waited)
                    return;
                allow.Start();
                Assert.True(SpinWait.SpinUntil(() => (allow.ThreadState & (ThreadState.WaitSleepJoin | ThreadState.Stopped)) != 0, 10000));
                Thread.Sleep(50);
                waited = (allow.ThreadState & ThreadState.WaitSleepJoin) != 0;
            };

            m_module.SetExperiencePermissions(m_avatar.UUID, m_blocked, false);

            Assert.True(allow.Join(10000));
            Assert.True(waited);
            AssertGrant(item, m_avatar.UUID, SLExperienceMask);
        }

        /// <summary>The block finds the avatar's grant while an engine replaces it with another avatar's.</summary>
        [Fact]
        public void ABlockLeavesAGrantThatAnotherAvatarGivesAtThatMoment()
        {
            var (_, item) = AddScript(m_blocked, m_avatar.UUID, SLExperienceMask);
            UUID another = UUID.Random();
            var block = new Thread(() => m_module.SetExperiencePermissions(m_avatar.UUID, m_blocked, false)) { IsBackground = true };
            lock (item)
            {
                block.Start();
                Assert.True(SpinWait.SpinUntil(() => (block.ThreadState & (ThreadState.WaitSleepJoin | ThreadState.Stopped)) != 0, 10000));
                Thread.Sleep(50);
                item.PermsGranter = another;
                item.PermsMask = SLExperienceMask;
            }
            Assert.True(block.Join(10000));

            AssertGrant(item, another, SLExperienceMask);
            Assert.Empty(m_engineA.Posts);
            Assert.Empty(m_revoked);
        }

        /// <param name="mask">An Experience's grant in one of the engines, whole or after the controls or the camera went.</param>
        /// <param name="ordinaryMask">From llRequestPermissions: PERMISSION_DEBIT, or some of what an Experience gives.</param>
        [Theory]
        [InlineData(SLExperienceMask, 0x2)]
        [InlineData(SLExperienceMask & ~0x4, 0x4)]
        [InlineData(YEngineExperienceMask, 0x14)]
        [InlineData(YEngineExperienceMask & ~0x804, 0x414)]
        public void ForgettingWhatWasAllowedEndsTheGrantsAndLeavesTheRest(int mask, int ordinaryMask)
        {
            var saved = new List<ExperiencePermission>();
            m_module.SetExperiencePermissions(m_avatar.UUID, m_blocked, true);
            m_service.Update = (_, permission) => { saved.Add(permission); return true; };
            m_service.Fetch = _ => new Dictionary<UUID, bool> { [m_blocked] = true };
            var (_, item) = AddScript(m_blocked, m_avatar.UUID, mask);
            var (_, other) = AddScript(m_other, m_avatar.UUID, mask);
            var (_, ordinary) = AddScript(m_blocked, m_avatar.UUID, ordinaryMask);

            Assert.True(m_module.ForgetUnlessBlocked(m_scene.RegionInfo.RegionID, m_avatar.UUID, m_blocked));

            Assert.Equal(new[] { ExperiencePermission.None }, saved);
            Assert.Equal(ExperiencePermission.None, m_module.GetExperiencePermission(m_avatar.UUID, m_blocked));
            AssertGrant(item, UUID.Zero, 0);
            AssertGrant(other, m_avatar.UUID, mask);
            AssertGrant(ordinary, m_avatar.UUID, ordinaryMask);
        }

        [Theory]
        [InlineData("blocked", ExperiencePermission.Blocked)]
        [InlineData("not read", ExperiencePermission.Allowed)]
        [InlineData("read fails", ExperiencePermission.Allowed)]
        [InlineData("not saved", ExperiencePermission.Allowed)]
        [InlineData("another region", ExperiencePermission.Allowed)]
        public void WhatCannotBeForgottenStays(string why, ExperiencePermission known)
        {
            m_module.SetExperiencePermissions(m_avatar.UUID, m_blocked, true);
            var (_, item) = AddScript(m_blocked, m_avatar.UUID, SLExperienceMask);
            m_service.Fetch = _ => why switch
            {
                "not read" => null,
                "read fails" => throw new InvalidOperationException("service down"),
                // A block set in another simulator, which this one doesn't know yet
                _ => new Dictionary<UUID, bool> { [m_blocked] = why != "blocked" },
            };
            m_service.Update = (_, _) => why == "not saved" ? false : throw new InvalidOperationException("nothing may be saved");

            Assert.False(m_module.ForgetUnlessBlocked(why == "another region" ? UUID.Random() : m_scene.RegionInfo.RegionID, m_avatar.UUID, m_blocked));

            Assert.Equal(known, m_module.GetExperiencePermission(m_avatar.UUID, m_blocked));
            if (why == "blocked")
                AssertGrant(item, UUID.Zero, 0);
            else
                AssertGrant(item, m_avatar.UUID, SLExperienceMask);
        }

        [Fact]
        public void AllowingAnExperienceEndsNoGrant()
        {
            var (_, item) = AddScript(m_blocked, m_avatar.UUID, SLExperienceMask);

            m_module.SetExperiencePermissions(m_avatar.UUID, m_blocked, true);

            AssertGrant(item, m_avatar.UUID, SLExperienceMask);
            Assert.Empty(m_engineA.Posts);
            Assert.Empty(m_revoked);
        }

        /// <summary>
        /// The avatar was a child agent here, from the start or since it left again right after it came. A script sees it
        /// walk in, and asks before the region has said that it arrived.
        /// </summary>
        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public void WhatWasAllowedOnAnEarlierVisitIsNotTakenOnArrival(bool wasHere)
        {
            m_service.Fetch = _ => new() { [m_blocked] = true };
            ScenePresence avatar;
            if (wasHere)
            {
                avatar = m_avatar;
                object store = typeof(ExperienceModule).GetMethod("PermissionsStoreLock", BindingFlags.NonPublic | BindingFlags.Instance)!
                    .Invoke(m_module, new object[] { avatar.UUID });
                int before = m_service.Fetches;
                lock (store)   // the reading for its arrival waits, and comes after it has left
                {
                    m_scene.EventManager.TriggerOnMakeRootAgent(avatar);
                    avatar.IsChildAgent = true;
                    m_scene.EventManager.TriggerOnMakeChildAgent(avatar);
                }
                Assert.True(SpinWait.SpinUntil(() => m_service.Fetches == before + 1, 10000));
                lock (store) { }   // the reading is done
            }
            else
                avatar = SceneHelpers.AddChildScenePresence(m_scene, UUID.Random());
            Assert.Equal(ExperiencePermission.Allowed, m_module.GetExperiencePermission(avatar.UUID, m_blocked));
            m_service.Fetch = _ => new() { [m_blocked] = false };

            avatar.IsChildAgent = false;
            Assert.Equal(ExperiencePermission.Blocked,
                m_module.GrantUnlessBlocked(m_scene.RegionInfo.RegionID, avatar.UUID, m_blocked, false, () => Assert.Fail("granted")));
        }

        /// <summary>The avatar leaves at any other moment: the event says so.</summary>
        [Fact]
        public void WhatIsKnownIsOldFromWhenTheAvatarLeaves()
        {
            m_module.SetExperiencePermissions(m_avatar.UUID, m_blocked, true);
            m_scene.EventManager.TriggerOnMakeChildAgent(m_avatar);
            m_service.Fetch = _ => new() { [m_blocked] = false };

            Assert.Equal(ExperiencePermission.Blocked, Grant(m_blocked, false, () => Assert.Fail("granted")));
        }

        /// <summary>While the avatar stays, its yes is not read again for every script.</summary>
        [Fact]
        public void AnAvatarThatIsHereIsReadOnce()
        {
            m_module.SetExperiencePermissions(m_avatar.UUID, m_other, true);
            int before = m_service.Fetches;
            Assert.Equal(ExperiencePermission.Allowed, Grant(m_other, false, () => { }));
            Assert.Equal(before, m_service.Fetches);
        }

        [Theory]
        [InlineData(true, 200)]
        [InlineData(false, 500)]
        public void TheViewerIsToldOfABlockOnlyWhenItWasSaved(bool saved, int status)
        {
            m_service.Update = (_, _) => saved;
            byte[] body = System.Text.Encoding.UTF8.GetBytes(
                $"<llsd><map><key>{m_blocked}</key><map><key>permission</key><string>Block</string></map></map></llsd>");
            var response = new TestOSHttpResponse();

            typeof(ExperienceModule).GetMethod("HandlePutExperiencePreferences", BindingFlags.NonPublic | BindingFlags.Instance)!
                .Invoke(m_module, new object[] { m_scene, PutRequest.Create(body), response, m_avatar.UUID });

            Assert.Equal(status, response.StatusCode);
            Assert.Equal(saved, System.Text.Encoding.UTF8.GetString(response.RawBuffer).Contains(m_blocked.ToString()));
        }

        public class PutRequest : DispatchProxy
        {
            private byte[] m_body;

            public static OpenSim.Framework.Servers.HttpServer.IOSHttpRequest Create(byte[] body)
            {
                var request = DispatchProxy.Create<OpenSim.Framework.Servers.HttpServer.IOSHttpRequest, PutRequest>();
                ((PutRequest)(object)request).m_body = body;
                return request;
            }

            protected override object Invoke(MethodInfo targetMethod, object[] args)
                => targetMethod.Name == "get_InputStream" ? new MemoryStream(m_body) : throw new NotSupportedException(targetMethod.Name);
        }

        /// <summary>What a script asks the service itself: it is known here from then on, and a block found there ends the grants.</summary>
        [Theory]
        [InlineData(false, ExperiencePermission.Blocked)]
        [InlineData(true, ExperiencePermission.Allowed)]
        [InlineData(null, ExperiencePermission.None)]
        public void WhatIsStoredIsReadWhateverIsKnownHere(bool? stored, ExperiencePermission expected)
        {
            m_module.SetExperiencePermissions(m_avatar.UUID, m_blocked, true);
            var (_, item) = AddScript(m_blocked, m_avatar.UUID, SLExperienceMask);
            m_service.Fetch = _ => stored == null ? new() : new() { [m_blocked] = stored.Value };

            Assert.Equal(expected, m_module.ReadPermission(m_scene.RegionInfo.RegionID, m_avatar.UUID, m_blocked));

            bool blocked = stored == false;
            Assert.Equal(expected, m_module.GetExperiencePermission(m_avatar.UUID, m_blocked));
            AssertGrant(item, blocked ? UUID.Zero : m_avatar.UUID, blocked ? 0 : SLExperienceMask);
        }

        /// <summary>A blocked avatar's visits make scripts ask again and again: the region's objects are not searched each time.</summary>
        [Fact]
        public void ABlockThatIsKnownDoesNotSearchTheObjectsAgain()
        {
            m_module.SetExperiencePermissions(m_avatar.UUID, m_blocked, false);
            m_service.Fetch = _ => new() { [m_blocked] = false };
            var (_, item) = AddScript(m_blocked, m_avatar.UUID, SLExperienceMask);   // a search would find it

            Assert.Equal(ExperiencePermission.Blocked, m_module.ReadPermission(m_scene.RegionInfo.RegionID, m_avatar.UUID, m_blocked));

            AssertGrant(item, m_avatar.UUID, SLExperienceMask);
        }

        [Theory]
        [InlineData("not read")]
        [InlineData("read fails")]
        [InlineData("another region")]
        public void WhatCannotBeReadIsNoAnswer(string why)
        {
            var (_, item) = AddScript(m_blocked, m_avatar.UUID, SLExperienceMask);
            m_service.Fetch = _ => why switch
            {
                "not read" => null,
                "read fails" => throw new InvalidOperationException("service down"),
                _ => new() { [m_blocked] = false },
            };

            Assert.Null(m_module.ReadPermission(why == "another region" ? UUID.Random() : m_scene.RegionInfo.RegionID, m_avatar.UUID, m_blocked));

            AssertGrant(item, m_avatar.UUID, SLExperienceMask);
        }

        /// <summary>
        /// A block known here was forgotten on another simulator (and the reading on the avatar's return failed). Once that
        /// is read, the avatar's next yes counts.
        /// </summary>
        [Fact]
        public void ABlockForgottenElsewhereDoesNotRefuseTheNextYes()
        {
            Assert.True(m_module.SetExperiencePermissions(m_avatar.UUID, m_blocked, false));
            m_service.Fetch = _ => new();

            Assert.Equal(ExperiencePermission.None, m_module.ReadPermission(m_scene.RegionInfo.RegionID, m_avatar.UUID, m_blocked));

            bool granted = false;
            Assert.Equal(ExperiencePermission.Allowed,
                m_module.GrantUnlessBlocked(m_scene.RegionInfo.RegionID, m_avatar.UUID, m_blocked, true, () => granted = true));
            Assert.True(granted);
        }

        /// <summary>
        /// After a block the avatar's other YEngine grants are looked at too. While that goes on, the avatar allows the
        /// Experience again and a script gets a new grant.
        /// </summary>
        [Fact]
        public void AGrantMadeWhileTheOthersAreLookedAtStays()
        {
            m_scene.RegionInfo.EstateSettings.AllowedExperiences = new[] { m_blocked };
            var (_, before) = AddScript(m_blocked, UUID.Zero, 0);
            var (_, notAllowed) = AddScript(m_other, m_avatar.UUID, YEngineExperienceMask);
            var (_, after) = AddScript(m_blocked, UUID.Zero, 0);
            m_scene.EventManager.OnExperiencePermissionsRevoked += (_, _, _, experience, _, _) =>
            {
                Assert.Equal(m_other, experience);
                m_module.SetExperiencePermissions(m_avatar.UUID, m_blocked, true);
                foreach (TaskInventoryItem item in new[] { before, after })   // whichever comes later in the scan counts
                {
                    item.PermsGranter = m_avatar.UUID;
                    item.PermsMask = YEngineExperienceMask;
                }
            };

            m_module.SetExperiencePermissions(m_avatar.UUID, m_blocked, false);

            AssertGrant(notAllowed, UUID.Zero, 0);
            AssertGrant(before, m_avatar.UUID, YEngineExperienceMask);
            AssertGrant(after, m_avatar.UUID, YEngineExperienceMask);
        }

        [Fact]
        public void YEnginesExperienceGrantEndsOnABlockAsBefore()
        {
            var (part, item) = AddScript(m_blocked, m_avatar.UUID, YEngineExperienceMask);
            // As before, a block also re-checks the avatar's other YEngine Experience grants: one for an Experience
            // the estate does not allow ends too.
            var (_, notAllowed) = AddScript(m_other, m_avatar.UUID, YEngineExperienceMask);

            m_module.SetExperiencePermissions(m_avatar.UUID, m_blocked, false);

            Assert.Equal(UUID.Zero, item.PermsGranter);
            Assert.Equal(0, item.PermsMask);
            Assert.Equal(UUID.Zero, notAllowed.PermsGranter);
            Assert.Equal(0, notAllowed.PermsMask);
            foreach (RecordingEngine engine in new[] { m_engineA, m_engineB })
            {
                Assert.Equal(2, engine.Posts.Count);
                Assert.All(engine.Posts, p =>
                {
                    Assert.Equal("experience_permissions_denied", p.name);
                    Assert.Equal(new object[] { m_avatar.UUID.ToString(), XP_ERROR_NOT_PERMITTED }, p.args);
                });
                Assert.Single(engine.Posts, p => p.itemId == item.ItemID);
                Assert.Single(engine.Posts, p => p.itemId == notAllowed.ItemID);
            }
            Assert.Contains((part.UUID, item.ItemID, m_avatar.UUID, m_blocked, YEngineExperienceMask, XP_ERROR_NOT_PERMITTED), m_revoked);
            Assert.Equal(2, m_revoked.Count);
        }

        [Fact]
        public void EnteringAParcelEndsOnlyYEnginesExperienceGrantAsBeforeAndSignalsIt()
        {
            var (part, yengine) = AddScript(m_blocked, m_avatar.UUID, YEngineExperienceMask);
            var (_, other) = AddScript(m_blocked, m_avatar.UUID, SLExperienceMask);

            m_scene.EventManager.TriggerAvatarEnteringNewParcel(m_avatar, 1, m_scene.RegionInfo.RegionID);

            Assert.Equal(UUID.Zero, yengine.PermsGranter);
            Assert.Equal(0, yengine.PermsMask);
            AssertGrant(other, m_avatar.UUID, SLExperienceMask);
            var post = Assert.Single(m_engineA.Posts);
            Assert.Equal(yengine.ItemID, post.itemId);
            Assert.Equal(new object[] { m_avatar.UUID.ToString(), XP_ERROR_NOT_PERMITTED_LAND }, post.args);
            var revoked = Assert.Single(m_revoked);
            Assert.Equal((part.UUID, yengine.ItemID, m_avatar.UUID, m_blocked, YEngineExperienceMask, XP_ERROR_NOT_PERMITTED_LAND), revoked);
        }

        /// <summary>
        /// The default TestLandChannel hands out a fresh LandObject per lookup, so parcel edits made
        /// through it are invisible to the module. Swap in one channel holding a single parcel.
        /// </summary>
        private SingleParcelLand UseSingleParcel()
        {
            var land = new SingleParcelLand(m_scene);
            m_scene.LandChannel = land;
            return land;
        }

        private sealed class SingleParcelLand : ILandChannel
        {
            public readonly LandObject Parcel;

            public SingleParcelLand(Scene scene)
            {
                Parcel = new LandObject(UUID.Zero, false, scene);
            }

            public float BanLineSafeHeight => 100f;
            public List<ILandObject> AllParcels() => new() { Parcel };
            public List<ILandObject> ParcelsNearPoint(Vector3 position) => new() { Parcel };
            public ILandObject GetLandObject(Vector3 position) => Parcel;
            public ILandObject GetLandObject(int x, int y) => Parcel;
            public ILandObject GetLandObject(float x, float y) => Parcel;
            public ILandObject GetLandObjectClippedXY(float x, float y) => Parcel;
            public ILandObject GetLandObject(int localID) => Parcel;
            public ILandObject GetLandObject(UUID ID) => Parcel;
            public void Clear(bool setupDefaultParcel) { }
            public bool IsForcefulBansAllowed() => false;
            public void UpdateLandObject(int localID, LandData data) { }
            public void SendParcelsOverlay(IClientAPI client) { }
            public void ReturnObjectsInParcel(int localID, uint returnType, UUID[] agentIDs, UUID[] taskIDs, IClientAPI remoteClient) { }
            public void setParcelObjectMaxOverride(overrideParcelMaxPrimCountDelegate overrideDel) { }
            public void setSimulatorObjectMaxOverride(overrideSimulatorMaxPrimCountDelegate overrideDel) { }
            public void SetParcelOtherCleanTime(IClientAPI remoteClient, int localID, int otherCleanTime) { }
            public void Join(int start_x, int start_y, int end_x, int end_y, UUID attempting_user_id) { }
            public void Subdivide(int start_x, int start_y, int end_x, int end_y, UUID attempting_user_id) { }
            public void sendClientInitialLandInfo(IClientAPI remoteClient, bool overlay) { }
            public void ClearAllEnvironments() { }
        }

        private LandData LandAtAvatar()
            => m_scene.LandChannel.GetLandObject(m_avatar.AbsolutePosition).LandData;

        [Fact]
        public void ParcelAllowKeepsAGrantOnParcelEntryWhenTheEstateDoesNotAllow()
        {
            UseSingleParcel();
            var (_, item) = AddScript(m_blocked, m_avatar.UUID, YEngineExperienceMask);
            m_module.SetExperiencePermissions(m_avatar.UUID, m_blocked, true);
            LandAtAvatar().AllowedExperiences = new[] { m_blocked };

            m_scene.EventManager.TriggerAvatarEnteringNewParcel(m_avatar, 1, m_scene.RegionInfo.RegionID);

            AssertGrant(item, m_avatar.UUID, YEngineExperienceMask);
            Assert.Empty(m_revoked);
        }

        [Fact]
        public void ParcelBlockEndsAGrantOnParcelEntryEvenWhenTheEstateAllows()
        {
            UseSingleParcel();
            var (_, item) = AddScript(m_blocked, m_avatar.UUID, YEngineExperienceMask);
            m_module.SetExperiencePermissions(m_avatar.UUID, m_blocked, true);
            m_scene.RegionInfo.EstateSettings.AllowedExperiences = new[] { m_blocked };
            LandAtAvatar().BlockedExperiences = new[] { m_blocked };

            m_scene.EventManager.TriggerAvatarEnteringNewParcel(m_avatar, 1, m_scene.RegionInfo.RegionID);

            Assert.Equal(UUID.Zero, item.PermsGranter);
            Assert.Equal(0, item.PermsMask);
            Assert.Single(m_revoked);
        }

        [Fact]
        public void EstateBlockEndsAGrantOnParcelEntryEvenWhenTheEstateAllows()
        {
            var (_, item) = AddScript(m_blocked, m_avatar.UUID, YEngineExperienceMask);
            m_module.SetExperiencePermissions(m_avatar.UUID, m_blocked, true);
            m_scene.RegionInfo.EstateSettings.AllowedExperiences = new[] { m_blocked };
            m_scene.RegionInfo.EstateSettings.BlockedExperiences = new[] { m_blocked };

            m_scene.EventManager.TriggerAvatarEnteringNewParcel(m_avatar, 1, m_scene.RegionInfo.RegionID);

            Assert.Equal(UUID.Zero, item.PermsGranter);
            Assert.Equal(0, item.PermsMask);
            Assert.Single(m_revoked);
        }

        [Fact]
        public void LegacyFlagEightAccessListEntryStillAllowsOnParcelEntry()
        {
            UseSingleParcel();
            var (_, item) = AddScript(m_blocked, m_avatar.UUID, YEngineExperienceMask);
            m_module.SetExperiencePermissions(m_avatar.UUID, m_blocked, true);
            LandAtAvatar().ParcelAccessList.Add(new LandAccessEntry
            {
                AgentID = m_blocked,
                Flags = (AccessList)ExperienceModule.ACCESS_LIST_ALLOWED,
                Expires = 0
            });

            m_scene.EventManager.TriggerAvatarEnteringNewParcel(m_avatar, 1, m_scene.RegionInfo.RegionID);

            AssertGrant(item, m_avatar.UUID, YEngineExperienceMask);
            Assert.Empty(m_revoked);
        }

        [Fact]
        public void IsExperienceAllowedAtFollowsEstateParcelAndConsent()
        {
            UseSingleParcel();
            Assert.True(m_module.SetExperiencePermissions(m_avatar.UUID, m_blocked, true));

            // Consented, but no allow list names it anywhere.
            Assert.False(m_module.IsExperienceAllowedAt(m_scene, m_avatar.UUID, m_blocked, m_avatar.AbsolutePosition));

            // Estate allow admits.
            m_scene.RegionInfo.EstateSettings.AllowedExperiences = new[] { m_blocked };
            Assert.True(m_module.IsExperienceAllowedAt(m_scene, m_avatar.UUID, m_blocked, m_avatar.AbsolutePosition));

            // Parcel allow admits even with the estate list empty.
            m_scene.RegionInfo.EstateSettings.AllowedExperiences = Array.Empty<UUID>();
            LandAtAvatar().AllowedExperiences = new[] { m_blocked };
            Assert.True(m_module.IsExperienceAllowedAt(m_scene, m_avatar.UUID, m_blocked, m_avatar.AbsolutePosition));

            // A parcel block wins over the parcel allow.
            LandAtAvatar().BlockedExperiences = new[] { m_blocked };
            Assert.False(m_module.IsExperienceAllowedAt(m_scene, m_avatar.UUID, m_blocked, m_avatar.AbsolutePosition));

            // Without the avatar's consent nothing admits.
            LandAtAvatar().BlockedExperiences = Array.Empty<UUID>();
            Assert.True(m_module.SetExperiencePermissions(m_avatar.UUID, m_blocked, false));
            Assert.False(m_module.IsExperienceAllowedAt(m_scene, m_avatar.UUID, m_blocked, m_avatar.AbsolutePosition));
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void EnteringAParcelThatAllowsWhatTheEstateBlocksEndsTheGrant(bool estateBlocks)
        {
            var (_, item) = AddScript(m_blocked, m_avatar.UUID, YEngineExperienceMask);
            Assert.True(m_module.SetExperiencePermissions(m_avatar.UUID, m_blocked, true));
            ILandObject parcel = m_scene.LandChannel.GetLandObject(m_avatar.AbsolutePosition);
            m_scene.LandChannel = StubProxy.Create<ILandChannel>((method, _) =>
                method.Name == nameof(ILandChannel.GetLandObject) ? (true, (object)parcel) : (false, null));
            parcel.LandData.ParcelAccessList.Add(
                new LandAccessEntry { AgentID = m_blocked, Flags = (AccessList)ExperienceModule.ACCESS_LIST_ALLOWED });
            if (estateBlocks)
                m_scene.RegionInfo.EstateSettings.BlockedExperiences = new[] { m_blocked };

            m_scene.EventManager.TriggerAvatarEnteringNewParcel(m_avatar, 1, m_scene.RegionInfo.RegionID);

            if (estateBlocks)
                AssertGrant(item, UUID.Zero, 0);
            else
                AssertGrant(item, m_avatar.UUID, YEngineExperienceMask);
        }

        [Fact]
        public void ABlockSetWhileTheAvatarsPermissionsAreReadIsKept()
        {
            Thread block = null;
            bool blockDoneOrWaiting = false;
            m_service.Fetch = avatar =>
            {
                // The store read its rows before the block. The block is either done before they arrive, or waits
                block = new Thread(() => m_module.SetExperiencePermissions(avatar, m_blocked, false));
                block.Start();
                blockDoneOrWaiting = SpinWait.SpinUntil(() => (block.ThreadState & (ThreadState.Stopped | ThreadState.WaitSleepJoin)) != 0, 10_000);
                return new Dictionary<UUID, bool> { [m_blocked] = true };
            };

            Connect(m_avatar.UUID);

            Assert.True(blockDoneOrWaiting);
            Assert.True(block.Join(10_000));
            Assert.Equal(ExperiencePermission.Blocked, m_module.GetExperiencePermission(m_avatar.UUID, m_blocked));
        }

        [Fact]
        public void AnAvatarWhosePermissionsCannotBeReadKeepsOnlyItsBlocks()
        {
            m_service.Fetch = _ => new Dictionary<UUID, bool> { [m_blocked] = false, [m_other] = true };
            Connect(m_avatar.UUID);
            Assert.Equal(ExperiencePermission.Allowed, m_module.GetExperiencePermission(m_avatar.UUID, m_other));

            m_service.Fetch = _ => throw new InvalidOperationException("no database");
            Connect(m_avatar.UUID);

            Assert.Equal(ExperiencePermission.None, m_module.GetExperiencePermission(m_avatar.UUID, m_other));
            Assert.Equal(ExperiencePermission.Blocked, m_module.GetExperiencePermission(m_avatar.UUID, m_blocked));
        }

        [Fact]
        public void ABlockOutsideEveryParcelEndsOnlyTheGrantsOfThatExperience()
        {
            var (_, item) = AddScript(m_blocked, m_avatar.UUID, SLExperienceMask);
            var (_, other) = AddScript(m_other, m_avatar.UUID, YEngineExperienceMask);
            var detached = new List<UUID>();
            Wear(m_blocked, detached.Add);
            Wear(m_other, detached.Add);
            m_scene.LandChannel = StubProxy.Create<ILandChannel>((method, _) =>
                (method.Name == nameof(ILandChannel.GetLandObject), null));

            Assert.True(m_module.SetExperiencePermissions(m_avatar.UUID, m_blocked, false));

            AssertGrant(item, UUID.Zero, 0);
            AssertGrant(other, m_avatar.UUID, YEngineExperienceMask);
            Assert.Equal(new[] { m_blocked }, detached);
        }

        [Fact]
        public void ABlockEndsTheGrantWhenTheParcelIsGone()
        {
            var (_, item) = AddScript(m_blocked, m_avatar.UUID, SLExperienceMask);
            int detached = 0;
            Wear(m_blocked, _ => detached++);
            ILandObject parcel = m_scene.LandChannel.GetLandObject(m_avatar.AbsolutePosition);
            parcel.LandData.ParcelAccessList = null;    // reading the parcel fails
            m_scene.LandChannel = StubProxy.Create<ILandChannel>((method, _) =>
                (method.Name == nameof(ILandChannel.GetLandObject), parcel));

            Record.Exception(() => m_module.SetExperiencePermissions(m_avatar.UUID, m_blocked, false));

            AssertGrant(item, UUID.Zero, 0);
            Assert.Equal(1, detached);
        }

        [Fact]
        public void ABlockDetachesAfterEveryGrantHasEnded()
        {
            // The block also ends this one, of another Experience, which no estate or parcel allows
            var (_, other) = AddScript(m_other, m_avatar.UUID, YEngineExperienceMask);
            var masksWhenDetached = new List<int>();
            Wear(m_blocked, _ => masksWhenDetached.Add(other.PermsMask));

            Assert.True(m_module.SetExperiencePermissions(m_avatar.UUID, m_blocked, false));

            Assert.Equal(new[] { 0 }, masksWhenDetached);
        }

        /// <summary>The avatar wears an object that the Experience attached; detached() gets the Experience when it comes off.</summary>
        private void Wear(UUID experience, Action<UUID> detached)
        {
            SceneObjectGroup worn = SceneHelpers.AddSceneObject(m_scene, "worn", m_avatar.UUID);
            worn.IsAttachment = true;
            worn.AttachedAvatar = m_avatar.UUID;
            worn.AttachmentPoint = 1;
            worn.AttachedExperienceID = experience;
            m_avatar.AddAttachment(worn);
            m_scene.AttachmentsModule = StubProxy.Create<IAttachmentsModule>((method, args) =>
            {
                if (method.Name == nameof(IAttachmentsModule.DetachSingleAttachmentToInv))
                    detached(((SceneObjectGroup)args[1]).AttachedExperienceID);
                return (true, null);
            });
        }

        /// <summary>
        /// The avatar allowed the Experience on another simulator, and comes back with what that put on it. What is known here
        /// is from before, so it stays on until the service says otherwise.
        /// </summary>
        [Theory]
        [InlineData(true, true, false)]
        [InlineData(false, true, true)]
        [InlineData(null, true, true)]
        [InlineData("fails", true, false)]
        [InlineData(true, false, true)]
        public void WhatAnArrivingAvatarWearsWaitsForItsAnswers(object stored, bool land, bool comesOff)
        {
            if (land)
                m_scene.RegionInfo.EstateSettings.AllowedExperiences = new[] { m_blocked };
            m_scene.EventManager.TriggerOnMakeChildAgent(m_avatar);
            int detached = 0, checks = 0;
            void Detached(UUID experience) { if (experience == m_blocked) detached++; else checks++; }
            Wear(m_blocked, Detached);
            Wear(m_other, Detached);   // no land allows it, so it comes off in each check; the stub leaves it on the avatar
            using var asked = new ManualResetEventSlim();
            using var answer = new ManualResetEventSlim();
            m_service.Fetch = _ =>
            {
                asked.Set();
                Assert.True(answer.Wait(10000));
                return stored switch
                {
                    bool allowed => new() { [m_blocked] = allowed },
                    null => new(),
                    _ => throw new InvalidOperationException("service down")
                };
            };

            m_scene.EventManager.TriggerOnMakeRootAgent(m_avatar);
            Assert.True(asked.Wait(10000));
            m_scene.EventManager.TriggerAvatarEnteringNewParcel(m_avatar, 1, m_scene.RegionInfo.RegionID);
            Assert.Equal((land ? 0 : 1, 1), (detached, checks));

            answer.Set();
            Assert.True(SpinWait.SpinUntil(() => Volatile.Read(ref checks) == 2, 10000), "no check after the answer");
            Assert.Equal(comesOff, detached > 0);
        }

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public void WhatArrivesAfterTheAvatarComesOffWhereItCannotRun(bool allowed)
        {
            m_service.Fetch = _ => new() { [m_blocked] = true };
            m_module.SetExperiencePermissions(m_avatar.UUID, m_blocked, true);
            if (allowed)
                m_scene.RegionInfo.EstateSettings.AllowedExperiences = new[] { m_blocked };
            int detached = 0;
            Wear(m_blocked, _ => detached++);

            m_module.CheckAttachments(m_avatar);

            Assert.Equal(allowed ? 0 : 1, detached);
        }

        /// <summary>
        /// The check at the arrival and the one for the attachments that came later can run at once. While the first thing
        /// comes off, another check begins: it leaves that one alone, and what it takes off is not taken off again.
        /// </summary>
        [Theory]
        [InlineData("arrival")]
        [InlineData("land")]
        public void TwoChecksAtOnceTakeEachAttachmentOffOnce(string first)
        {
            var off = new List<UUID>();
            Wear(m_blocked, null);
            Wear(m_other, null);
            m_scene.AttachmentsModule = StubProxy.Create<IAttachmentsModule>((method, args) =>
            {
                if (method.Name == nameof(IAttachmentsModule.DetachSingleAttachmentToInv) && off.Count < 5)
                {
                    var attachment = (SceneObjectGroup)args[1];
                    off.Add(attachment.AttachedExperienceID);
                    m_module.CheckAttachments(m_avatar);
                    m_avatar.RemoveAttachment(attachment);
                }
                return (true, null);
            });

            if (first == "land")
                m_scene.EventManager.TriggerExperienceLandChanged(m_scene);
            else
                m_module.CheckAttachments(m_avatar);

            Assert.Equal(new[] { m_blocked, m_other }, off);
            Assert.Empty(m_avatar.GetAttachments());
        }

        [Fact]
        public void AnAttachmentThatCannotComeOffDoesNotKeepTheOthersOn()
        {
            var off = new List<UUID>();
            Wear(m_blocked, null);
            Wear(m_other, experience =>
            {
                off.Add(experience);
                if (experience == m_blocked)
                    throw new InvalidOperationException("gone meanwhile");
            });

            m_module.CheckAttachments(m_avatar);

            Assert.Equal(new[] { m_blocked, m_other }, off);
        }

        private void Connect(UUID avatar) =>
            m_scene.EventManager.TriggerOnNewClient(StubProxy.Create<IClientAPI>((method, _) =>
                method.Name == "get_AgentId" ? (true, (object)avatar) : (false, null)));

        public class RecordingAttachments : DispatchProxy
        {
            public readonly List<SceneObjectGroup> Detached = new();
            protected override object Invoke(MethodInfo method, object[] args)
            {
                if (method.Name != nameof(IAttachmentsModule.DetachSingleAttachmentToInv))
                    throw new NotSupportedException(method.Name);
                var wearer = (IScenePresence)args[0];
                var group = (SceneObjectGroup)args[1];
                Assert.Equal(wearer.UUID, group.AttachedAvatar);
                Detached.Add(group);
                return null;
            }
        }

        [Fact]
        public void LeavingAllowedLandDetachesOnlyTheWearersScopedAttachmentInItsOwnRegion()
        {
            var otherAvatar = SceneHelpers.AddScenePresence(m_scene, UUID.Random());
            SceneObjectGroup Wear(ScenePresence wearer, UUID experience)
            {
                var group = SceneHelpers.AddSceneObject(m_scene, "worn", wearer.UUID);
                group.IsAttachment = true;
                group.AttachedAvatar = wearer.UUID;
                group.AttachmentPoint = 1;
                group.AttachedExperienceID = experience;
                wearer.AddAttachment(group);
                return group;
            }
            var mine = Wear(m_avatar, m_blocked);
            Wear(otherAvatar, m_blocked);
            Wear(m_avatar, UUID.Zero);
            var recorder = DispatchProxy.Create<IAttachmentsModule, RecordingAttachments>();
            m_scene.AttachmentsModule = recorder;
            var detached = ((RecordingAttachments)(object)recorder).Detached;

            Assert.True(m_module.SetExperiencePermissions(m_avatar.UUID, m_blocked, true));
            m_scene.RegionInfo.EstateSettings.AllowedExperiences = new[] { m_blocked };
            m_scene.EventManager.TriggerAvatarEnteringNewParcel(m_avatar, 1, m_scene.RegionInfo.RegionID);
            Assert.Empty(detached);
            m_scene.RegionInfo.EstateSettings.AllowedExperiences = Array.Empty<UUID>();

            var second = new SceneHelpers().SetupScene();
            second.RegisterModuleInterface<IExperienceService>(StubExperienceService.Create());
            m_module.AddRegion(second);
            m_module.RegionLoaded(second);
            m_scene.EventManager.TriggerAvatarEnteringNewParcel(m_avatar, 1, m_scene.RegionInfo.RegionID);
            Assert.Same(mine, Assert.Single(detached));
        }

        /// <summary>The avatar is on the parcel at x 10, the script on the one at x 200.</summary>
        private (LandData avatars, LandData scripts) TwoParcels()
        {
            LandData west = new LandData { LocalID = 1 }, east = new LandData { LocalID = 2 };
            ILandObject Parcel(LandData land)
                => StubProxy.Create<ILandObject>((method, _) => method.Name == "get_LandData" ? (true, (object)land) : (false, null));
            ILandObject inWest = Parcel(west), inEast = Parcel(east);
            m_scene.LandChannel = StubProxy.Create<ILandChannel>((method, args) =>
                method.Name == nameof(ILandChannel.GetLandObject) && args[0] is Vector3 position
                    ? (true, position.X < 128 ? inWest : inEast) : (false, null));
            m_avatar.AbsolutePosition = new Vector3(10, 10, 30);
            return (west, east);
        }

        /// <summary>The lists of the estate, or of one parcel, are edited while the avatar stands still.</summary>
        [Theory]
        [InlineData("estate withdraws", true)]
        [InlineData("estate blocks", true)]
        [InlineData("avatar's parcel blocks", true)]
        [InlineData("script's parcel blocks", true)]
        [InlineData("another Experience", false)]
        public void AnEditOfTheLandsListsCountsAtOnce(string what, bool ends)
        {
            var (avatars, scripts) = TwoParcels();
            m_scene.RegionInfo.EstateSettings.AllowedExperiences = new[] { m_blocked };
            var (part, item) = AddScript(m_blocked, m_avatar.UUID, YEngineExperienceMask);
            part.ParentGroup.AbsolutePosition = new Vector3(200, 10, 30);
            m_avatar.RegisterControlEventsToScript(1, 1, 0, part.LocalId, item.ItemID);
            m_scene.EventManager.TriggerExperienceLandChanged(m_scene);
            AssertGrant(item, m_avatar.UUID, YEngineExperienceMask);

            switch (what)
            {
                case "estate withdraws": m_scene.RegionInfo.EstateSettings.AllowedExperiences = Array.Empty<UUID>(); break;
                case "estate blocks": m_scene.RegionInfo.EstateSettings.BlockedExperiences = new[] { m_blocked }; break;
                case "avatar's parcel blocks": avatars.BlockedExperiences = new[] { m_blocked }; break;
                case "script's parcel blocks": scripts.BlockedExperiences = new[] { m_blocked }; break;
                default: scripts.BlockedExperiences = new[] { m_other }; break;
            }
            m_scene.EventManager.TriggerExperienceLandChanged(m_scene);

            AssertGrant(item, ends ? UUID.Zero : m_avatar.UUID, ends ? 0 : YEngineExperienceMask);
            Assert.Equal(!ends, m_avatar.HasScriptControls(item.ItemID));
            if (ends)
                Assert.Equal(new object[] { m_avatar.UUID.ToString(), XP_ERROR_NOT_PERMITTED_LAND }, Assert.Single(m_engineA.Posts).args);
            else
                Assert.Empty(m_engineA.Posts);
        }

        /// <summary>An estate's edit reaches each of its regions as a reading of the settings.</summary>
        [Fact]
        public void TheEstateReadAgainCountsAtOnce()
        {
            m_scene.RegionInfo.EstateSettings.AllowedExperiences = new[] { m_blocked };
            var (_, item) = AddScript(m_blocked, m_avatar.UUID, YEngineExperienceMask);
            m_scene.RegisterModuleInterface(StubProxy.Create<IEstateDataService>((method, _) =>
                method.Name == nameof(IEstateDataService.LoadEstateSettings) ? (true, new EstateSettings { BlockedExperiences = new[] { m_blocked } }) : (false, null)));

            m_scene.ReloadEstateData();

            AssertGrant(item, UUID.Zero, 0);
        }

        /// <summary>Only what YEngine got from an Experience, whole or after the controls or the camera went.</summary>
        [Theory]
        [InlineData(YEngineExperienceMask, true)]
        [InlineData(YEngineExperienceMask & ~0x4, true)]
        [InlineData(YEngineExperienceMask & ~0x800, true)]
        [InlineData(YEngineExperienceMask & ~0x804, true)]
        [InlineData(0x14, false)]
        [InlineData(SLExperienceMask, false)]
        public void AnEditOfTheLandsListsEndsOnlyAnExperiencesGrant(int mask, bool ends)
        {
            var (_, item) = AddScript(m_blocked, m_avatar.UUID, mask);
            UUID away = UUID.Random();
            var (_, ofOneWhoLeft) = AddScript(m_blocked, away, mask);

            m_scene.EventManager.TriggerExperienceLandChanged(m_scene);

            AssertGrant(item, ends ? UUID.Zero : m_avatar.UUID, ends ? 0 : mask);
            AssertGrant(ofOneWhoLeft, ends ? UUID.Zero : away, ends ? 0 : mask);
        }

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public void AnEditOfTheLandsListsTakesOffWhatTheExperiencePutOn(bool blocks)
        {
            var (avatars, scripts) = TwoParcels();
            m_scene.RegionInfo.EstateSettings.AllowedExperiences = new[] { m_blocked };
            var detached = new List<UUID>();
            Wear(m_blocked, detached.Add);

            (blocks ? avatars : scripts).BlockedExperiences = new[] { m_blocked };
            m_scene.EventManager.TriggerExperienceLandChanged(m_scene);

            Assert.Equal(blocks ? new[] { m_blocked } : Array.Empty<UUID>(), detached);
        }

        /// <summary>The service's database can't be asked for a list of none.</summary>
        [Fact]
        public void ExperiencesThatAreAllKnownAreNotAskedFor()
        {
            m_service.Infos = new[] { new ExperienceInfo { public_id = m_other, name = "Example" } };
            Assert.Equal("Example", Assert.Single(m_module.GetExperienceInfos(new[] { m_other }, false)).name);
            m_service.Infos = null;   // asking the service fails now

            Assert.Equal("Example", Assert.Single(m_module.GetExperienceInfos(new[] { m_other }, false)).name);
            Assert.Empty(m_module.GetExperienceInfos(Array.Empty<UUID>(), false));
        }

        /// <summary>The group's power is read from the avatar's presence, which is in one region of the simulator.</summary>
        [Fact]
        public void AGroupsExperienceAdminIsLookedUpInTheGivenRegion()
        {
            UUID group = UUID.Random();
            m_service.Infos = new[] { new ExperienceInfo { public_id = m_other, owner_id = UUID.Random(), group_id = group } };
            ((TestClient)m_avatar.ControllingClient).GroupMemberships[group] = (ulong)GroupPowers.ExperienceAdmin;
            var second = new SceneHelpers().SetupScene();
            second.RegisterModuleInterface<IExperienceService>((IExperienceService)(object)m_service);
            m_module.AddRegion(second);
            m_module.RegionLoaded(second);

            Assert.True(m_module.IsExperienceAdmin(m_scene.RegionInfo.RegionID, m_avatar.UUID, m_other));
            Assert.False(m_module.IsExperienceAdmin(second.RegionInfo.RegionID, m_avatar.UUID, m_other));
            Assert.False(m_module.IsExperienceAdmin(UUID.Random(), m_avatar.UUID, m_other));
            Assert.False(m_module.IsExperienceAdmin(m_scene.RegionInfo.RegionID, UUID.Random(), m_other));
        }

        private (SceneObjectPart part, TaskInventoryItem item) AddScript(UUID experience, UUID granter, int mask)
            => AddScript(m_scene, experience, granter, mask);

        private static (SceneObjectPart part, TaskInventoryItem item) AddScript(Scene scene, UUID experience, UUID granter, int mask)
        {
            SceneObjectPart part = SceneHelpers.AddSceneObject(scene, "Test Object", UUID.Random()).RootPart;
            var item = new TaskInventoryItem
            {
                ItemID = UUID.Random(),
                AssetID = UUID.Random(),
                Name = "Test Script",
                Type = (int)AssetType.LSLText,
                InvType = (int)InventoryType.LSL,
                ExperienceID = experience,
                PermsGranter = granter,
                PermsMask = mask,
            };
            part.Inventory.AddInventoryItem(item, false);
            return (part, part.Inventory.GetInventoryItem(item.ItemID));
        }

        private static void AssertGrant(TaskInventoryItem item, UUID granter, int mask)
        {
            Assert.Equal(granter, item.PermsGranter);
            Assert.Equal(mask, item.PermsMask);
        }

        /// <summary>IExperienceService stand-in: stores every permission change, knows no Experience.</summary>
        public class StubExperienceService : DispatchProxy
        {
            public Func<UUID, Dictionary<UUID, bool>> Fetch = _ => new Dictionary<UUID, bool>();
            public Func<UUID, ExperiencePermission, bool> Update = (_, _) => true;
            public ExperienceInfo[] Infos;
            public volatile int Fetches;

            public static IExperienceService Create() => DispatchProxy.Create<IExperienceService, StubExperienceService>();

            protected override object Invoke(MethodInfo targetMethod, object[] args)
            {
                if (targetMethod.Name == nameof(IExperienceService.FetchExperiencePermissions))
                    Interlocked.Increment(ref Fetches);
                return targetMethod.Name switch
                {
                    nameof(IExperienceService.FetchExperiencePermissions) => Fetch((UUID)args[0]),
                    nameof(IExperienceService.UpdateExperiencePermissions) => Update((UUID)args[1], (ExperiencePermission)args[2]),
                    nameof(IExperienceService.GetExperienceInfos) when Infos != null => Infos,
                    _ => throw new NotSupportedException(targetMethod.Name),
                };
            }
        }

        /// <summary>A script engine stand-in that records the events posted to it.</summary>
        public class RecordingEngine : DispatchProxy
        {
            public string Name;
            public readonly List<(UUID itemId, string name, object[] args)> Posts = new();

            public static RecordingEngine Create(string name)
            {
                var engine = (RecordingEngine)(object)DispatchProxy.Create<IScriptModule, RecordingEngine>();
                engine.Name = name;
                return engine;
            }

            protected override object Invoke(MethodInfo targetMethod, object[] args)
            {
                switch (targetMethod.Name)
                {
                    case nameof(IScriptModule.PostScriptEvent):
                        Posts.Add(((UUID)args[0], (string)args[1], (object[])args[2]));
                        return true;
                    case "get_" + nameof(IScriptModule.ScriptEngineName):
                        return Name;
                }
                Type ret = targetMethod.ReturnType;
                return ret == typeof(void) || !ret.IsValueType ? null : Activator.CreateInstance(ret);
            }
        }
    }
}
