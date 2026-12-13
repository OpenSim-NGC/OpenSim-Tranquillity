/* Copyright (c) 2026 Legion Builds
 *
 * This Source Code Form is subject to the terms of the Mozilla Public
 * License, v. 2.0. If a copy of the MPL was not distributed with this
 * file, You can obtain one at https://mozilla.org/MPL/2.0/.
 */

using System.Collections.Generic;
using Nini.Config;
using OpenMetaverse;
using OpenSim.Framework;
using OpenSim.Region.CoreModules.Avatar.Chat;
using OpenSim.Region.CoreModules.World.Land;
using OpenSim.Region.Framework.Interfaces;
using OpenSim.Region.Framework.Scenes;
using OpenSim.Region.ScriptEngine.Shared.Api;
using OpenSim.Tests.Common;
using Xunit;

namespace OpenSim.Region.ScriptEngine.Shared.Tests
{
    /// <summary>
    /// llShout and llRegionSay on DEBUG_CHANNEL reach the chat module as object chat, as llSay and llWhisper do and as
    /// Phlox's chat does (Scene.SimChat with fromAgent false). The chat module then knows the speaking part: viewers
    /// get the object's owner, debug-channel chat goes to that owner only, and a worn attachment's shout is hidden
    /// from avatars outside a parcel that does not show its avatars.
    /// </summary>
    public class LSL_ApiChatTests : OpenSimTestCase
    {
        private const int DEBUG_CHANNEL = 0x7FFFFFFF;

        private readonly TestScene m_scene;
        private readonly ScenePresence m_owner;
        private readonly ScenePresence m_other;
        private readonly SceneObjectGroup m_group;
        private readonly LSL_Api m_api;
        private readonly List<(string Message, UUID OwnerID)> m_ownerHeard = new();
        private readonly List<(string Message, UUID OwnerID)> m_otherHeard = new();

        public LSL_ApiChatTests()
        {
            m_scene = new SceneHelpers().SetupScene();
            IConfigSource chatConfig = new IniConfigSource();
            chatConfig.AddConfig("Chat");
            SceneHelpers.SetupSceneModules(m_scene, chatConfig, new ChatModule());

            UUID ownerId = TestHelpers.ParseTail(0x11);
            m_owner = SceneHelpers.AddScenePresence(m_scene, ownerId);
            m_other = SceneHelpers.AddScenePresence(m_scene, TestHelpers.ParseTail(0x22));
            m_owner.AbsolutePosition = new Vector3(100, 128, 25);
            m_other.AbsolutePosition = new Vector3(150, 128, 25);

            m_group = SceneHelpers.AddSceneObject(m_scene, 1, ownerId, "chat-", 0x30);
            m_group.AbsolutePosition = new Vector3(101, 128, 25);

            IConfigSource engineConfig = new IniConfigSource();
            engineConfig.AddConfig("XEngine").Set("Enabled", "true");
            MockScriptEngine engine = new MockScriptEngine();
            engine.Initialise(engineConfig);
            engine.AddRegion(m_scene);
            m_api = new LSL_Api();
            m_api.Initialize(engine, m_group.RootPart, null);

            ((TestClient)m_owner.ControllingClient).OnReceivedChatMessage +=
                (msg, type, pos, name, from, owner, src, aud) => m_ownerHeard.Add((msg, owner));
            ((TestClient)m_other.ControllingClient).OnReceivedChatMessage +=
                (msg, type, pos, name, from, owner, src, aud) => m_otherHeard.Add((msg, owner));
        }

        [Fact]
        public void llShout_ChannelZero_CarriesTheObjectOwner()
        {
            m_api.llShout(0, "hello");

            Assert.Single(m_otherHeard);
            Assert.Equal(m_owner.UUID, m_otherHeard[0].OwnerID);
        }

        [Fact]
        public void llShout_DebugChannel_ReachesOnlyTheOwner()
        {
            m_api.llShout(DEBUG_CHANNEL, "debug shout");

            Assert.Single(m_ownerHeard);
            Assert.True(m_otherHeard.Count == 0, "the other avatar heard: " + string.Join(" | ", m_otherHeard));
        }

        [Fact]
        public void llRegionSay_DebugChannel_ReachesOnlyTheOwner()
        {
            m_api.llRegionSay(DEBUG_CHANNEL, "debug region say");

            Assert.Single(m_ownerHeard);
            Assert.True(m_otherHeard.Count == 0, "the other avatar heard: " + string.Join(" | ", m_otherHeard));
        }

        [Fact]
        public void llShout_FromWornAttachmentInHiddenParcel_IsNotHeardOutsideIt()
        {
            // x below 128 is a parcel that hides its avatars (SeeAVs off); the rest is a second parcel
            ILandObject hidden = new LandObject(UUID.Zero, false, m_scene);
            hidden.LandData.SeeAVs = false;
            ILandObject open = new LandObject(UUID.Zero, false, m_scene);
            m_scene.LandChannel = StubProxy.Create<ILandChannel>((method, args) =>
                method.Name == nameof(ILandChannel.GetLandObject) && args.Length == 2 && args[0] is float x
                    ? (true, x < 128f ? hidden : open)
                    : (false, null));
            m_group.IsAttachment = true;
            m_group.AttachedAvatar = m_owner.UUID;

            m_api.llShout(0, "worn shout");

            Assert.Single(m_ownerHeard);
            Assert.True(m_otherHeard.Count == 0, "the avatar outside the parcel heard: " + string.Join(" | ", m_otherHeard));
        }
    }
}
