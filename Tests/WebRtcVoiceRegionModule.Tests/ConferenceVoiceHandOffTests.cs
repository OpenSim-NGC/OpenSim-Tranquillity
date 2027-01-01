/* Copyright (c) 2026 PlaySim contributors
 *
 * This Source Code Form is subject to the terms of the Mozilla Public
 * License, v. 2.0. If a copy of the MPL was not distributed with this
 * file, You can obtain one at https://mozilla.org/MPL/2.0/.
 */

using System.Collections.Generic;
using System.Net;
using System.Reflection;
using OpenMetaverse;
using OpenMetaverse.StructuredData;
using OpenSim.Framework.Servers.HttpServer;
using OpenSim.Region.Framework.Interfaces;
using OpenSim.Region.Framework.Scenes;
using OpenSim.Tests.Common;
using osWebRtcVoice.NonSpatial;
using static osWebRtcVoice.Tests.CrossProcessHarness;

namespace osWebRtcVoice.Tests
{
    public class ConferenceVoiceHandOffTests
    {
        private static readonly UUID Alice = new UUID("11111111-1111-1111-1111-111111111111");
        private static readonly UUID Bob = new UUID("22222222-2222-2222-2222-222222222222");

        private sealed class Owner : IChatSessionRequestOwner { }

        [Fact]
        public void ChatSessionCapability_FollowsTheRegisteredOwnerForThisScene()
        {
            Scene scene = new SceneHelpers().SetupScene();
            var voice = new WebRtcVoiceRegionModule();
            var owner = new Owner();

            bool Registers()
            {
                var caps = new OpenSim.Framework.Capabilities.Caps(new BaseHttpServer(9),
                    "sim.example.org", 9000, "/CAPS/" + UUID.Random(), Alice, "Test Region");
                voice.OnRegisterCaps(scene, Alice, caps);
                return caps.CapsHandlers.ContainsCap("ChatSessionRequest");
            }

            Assert.True(Registers());
            scene.RegisterModuleInterface<IChatSessionRequestOwner>(owner);
            Assert.False(Registers());
            scene.UnregisterModuleInterface<IChatSessionRequestOwner>(owner);
            Assert.True(Registers());
        }

        private static (WebRtcVoiceRegionModule Voice, Process Process) VoiceRegion()
        {
            Process p = new Process("Region One", 1000, 1000);
            WebRtcVoiceRegionModule module = new WebRtcVoiceRegionModule();
            SetPrivate(module, "m_a2aVoiceEnabled", true);
            SetPrivate(module, "m_nonSpatial", new NonSpatialVoiceSessionEngine(
                new InMemoryNonSpatialSessionStore(),
                new INonSpatialAdmission[] { new P2PAdmission(), new AdhocAdmission() }, "example-grid"));
            ((List<Scene>)GetPrivate(module, "m_scenes")).Add(p.Scene);
            p.AddRoot(Alice);
            p.AddRoot(Bob);
            return (module, p);
        }

        private static OSDMap StartP2PVoice(UUID from, UUID to) => new OSDMap
        {
            ["method"] = OSD.FromString("start p2p voice"),
            ["session-id"] = OSD.FromUUID(A2ACalls.ComputeSessionId(from, to)),
            ["params"] = OSD.FromUUID(to),
        };

        [Fact]
        public void DelegatedVoice_RejectsMissingPresenceAndRingsTheActivePeer()
        {
            var (voice, p) = VoiceRegion();
            IVoiceChatSessionHandler handler = voice;
            int Post(UUID from, OSDMap body)
            {
                var response = new TestOSHttpResponse();
                handler.ServeVoiceChatSession(from, p.Scene, body, response);
                return response.StatusCode;
            }

            Assert.Equal((int)HttpStatusCode.NotFound, Post(UUID.Random(), StartP2PVoice(Alice, Bob)));
            Assert.Equal((int)HttpStatusCode.OK, Post(Alice, StartP2PVoice(Alice, Bob)));
            OSDMap call = new()
            {
                ["method"] = OSD.FromString("call"),
                ["session-id"] = OSD.FromUUID(A2ACalls.ComputeSessionId(Alice, Bob)),
                ["alt_params"] = new OSDMap { ["preferred_voice_server_type"] = OSD.FromString("webrtc") },
            };
            Assert.Equal((int)HttpStatusCode.OK, Post(Alice, call));
            Assert.Equal(new[] { Bob }, p.Queue.Enqueued);
        }
    }
}
