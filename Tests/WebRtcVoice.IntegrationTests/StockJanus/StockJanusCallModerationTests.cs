/* Copyright (c) 2026 Legion Builds
 *
 * This Source Code Form is subject to the terms of the Mozilla Public
 * License, v. 2.0. If a copy of the MPL was not distributed with this
 * file, You can obtain one at https://mozilla.org/MPL/2.0/.
 */

/*
 * Opt-in integration tests (see StockJanusRegionTests.cs): a group call's voice moderation, heard. Real WebRTC peers
 * each play a tone into the call, and each measures what it receives. The same tests run against the stock
 * AudioBridge (WEBRTC_JANUS_TEST_PLUGIN unset) and against the slvoice mixer (janus.plugin.slvoice): the region asks
 * for the mute the plugin has, and the audio is what decides.
 *
 * The moderator and the members are made by a fake groups service on the scene: the officer holds Moderate Group
 * Chat, the others only the right to be in the call.
 */

using System;
using System.Collections.Generic;
using System.Reflection;
using System.Threading.Tasks;
using Xunit;
using OpenMetaverse;
using OpenMetaverse.StructuredData;
using OpenSim.Region.Framework.Interfaces;
using osWebRtcVoice.NonSpatial;
using osWebRtcVoice.Tests.StockJanus;

namespace osWebRtcVoice.Tests
{
    // The assembly-wide 10 s backstop is too short for a session with a real gateway and real peers.
    public class StockJanusCallModerationTests(RawJanus janus) : IAsyncLifetime, IClassFixture<RawJanus>
        {
        private static readonly UUID Officer = new UUID("a11ce000-0000-4000-8000-000000000001");
        private static readonly UUID Member = new UUID("b0b00000-0000-4000-8000-000000000002");
        private static readonly UUID Late = new UUID("c0de0000-0000-4000-8000-000000000003");
        // Another for each test, as it gives the call its room: who is left there by a test that failed is in nobody's way
        private readonly UUID Group = UUID.Random();
        private static readonly TimeSpan Settle = TimeSpan.FromSeconds(10);
        private const double OfficerHz = 440, MemberHz = 880, LateHz = 1320;

        private readonly RawJanus _janus = janus;
        private void RequireGateway() => StockJanusEnvironment.IgnoreUnlessConfigured();

        private static StockRegion NewRegion()
        {
            StockRegion region = StockRegion.Create((voice, _) =>
            {
                voice.Set("GroupVoiceEnabled", "true");
                voice.Set("CallModerationEnabled", "true");
                voice.Set("CallModerationRevalidateSeconds", "0");
            });
            FakeGroups.Powers.Clear();
            ulong inCall = GroupVoicePolicy.PowerJoinSession | GroupVoicePolicy.PowerVoice;
            FakeGroups.Powers[Officer] = inCall | CallModerationPolicy.PowerModerateChat;
            FakeGroups.Powers[Member] = inCall;
            FakeGroups.Powers[Late] = inCall;
            region.Scene.RegisterModuleInterface<IGroupsModule>(
                DispatchProxy.Create<IGroupsModule, FakeGroups>());
            foreach (UUID a in new[] { Officer, Member, Late })
                region.AddAvatar(a, StockRegion.InEstateChannelParcel);
            return region;
        }

        // The stock AudioBridge reports its participants to the gateway's API; the mixer's report is read differently,
        // so for it the peers are given a moment to be mixed in.
        private async Task InRoom(int room, int count)
        {
            if (StockJanusEnvironment.PluginName == "janus.plugin.audiobridge")
                Assert.True(await _janus.WaitForParticipantsAsync(room, count, Settle));
            else
                await Task.Delay(2500);
        }

        private OSDMap Chat(string method, OSDMap @params = null)
        {
            var m = new OSDMap
            {
                ["method"] = OSD.FromString(method),
                ["session-id"] = OSD.FromUUID(Group),
                ["alt_params"] = new OSDMap { ["preferred_voice_server_type"] = OSD.FromString("webrtc") },
            };
            if (@params is not null) m["params"] = @params;
            return m;
        }

        private OSDMap MuteUpdate(UUID target, bool muted) => Chat("mute update", new OSDMap
        {
            ["agent_id"] = OSD.FromUUID(target),
            ["mute_info"] = new OSDMap { ["voice"] = OSD.FromBoolean(muted) },
        });

        private OSDMap MuteAll(bool muted) => Chat("session update", new OSDMap
        {
            ["update_info"] = new OSDMap { ["moderated_mode"] = new OSDMap { ["voice"] = OSD.FromBoolean(muted) } },
        });

        /// <summary>The member calls the group (taking a seat) and joins the room with a tone.</summary>
        private async Task<Joined> JoinCall(StockRegion region, UUID agent, double hz)
        {
            CapAnswer call = await region.ChatSessionAsync(agent, Chat("call"));
            {
                var assertedValue = call.Status;
                TestAssert.WithMessage(() => Assert.Equal(200, assertedValue), "call: " + call.Body);
            }
            var creds = (OSDMap)call.Body["voice_credentials"];
            string channel = creds["channel_uri"].AsString(), token = creds["channel_credentials"].AsString();
            Joined j = await region.JoinAsync(agent, o => StockRegion.MultiagentBody(o, channel, token), hz);
            Assert.True(j.Answer.Provisioned, "joined: " + j.Answer.Body);
            return j;
        }

        private static async Task<List<Measurement>> Hear(Joined listener, params double[] hz)
        {
            await Task.Delay(1000);   // let the mix settle after a change
            List<Measurement> m = await listener.Peer.MeasureWindowsAsync(4, 0.5, hz);
            TestContext.Current.TestOutputHelper.WriteLine($"{listener.Agent} heard: " + Measurement.Describe(m, hz));
            return m;
        }

        [NeedsPlugin(JanusPluginKind.Any)]
        [Fact(Timeout = 300000)]
        public async Task AMutedMembersAudioStopsReachingTheOthers_AndUnmuteRestoresIt()
        {
            TestContext.Current.CancellationToken.ThrowIfCancellationRequested();
            StockJanusEnvironment.IgnoreUnlessPeerAvailable();
            using StockRegion region = NewRegion();
            using Joined officer = await JoinCall(region, Officer, OfficerHz);
            using Joined member = await JoinCall(region, Member, MemberHz);
            using Joined late = await JoinCall(region, Late, LateHz);
            await InRoom(officer.Answer.Room, 3);
            await Task.Delay(1500, TestContext.Current.CancellationToken);
            List<Measurement> before = await Hear(late, OfficerHz, MemberHz);
            Assert.True(Measurement.MedianShare(before, MemberHz) > 0.3, "precondition: the member is heard");
            Assert.True(Measurement.MedianShare(before, OfficerHz) > 0.3, "precondition: the officer is heard");

            CapAnswer muted = await region.ChatSessionAsync(Officer, MuteUpdate(Member, true));
            Assert.Equal(200, muted.Status);
            List<Measurement> afterMute = await Hear(late, OfficerHz, MemberHz);
            late.AssertDoesNotHear(afterMute, MemberHz, "the muted member is no longer heard", member);
            Assert.True(Measurement.MedianShare(afterMute, OfficerHz) > 0.5, "the others still are");
            List<Measurement> officerHears = await Hear(officer, MemberHz, LateHz);
            officer.AssertDoesNotHear(officerHears, MemberHz, "nor by the moderator", member);
            Assert.True(Measurement.MedianShare(officerHears, LateHz) > 0.5);

            CapAnswer unmuted = await region.ChatSessionAsync(Officer, MuteUpdate(Member, false));
            Assert.Equal(200, unmuted.Status);
            List<Measurement> afterUnmute = await Hear(late, OfficerHz, MemberHz);
            late.AssertHears(afterUnmute, MemberHz, 0.3, "unmute restores the member", officer, member);

            CapAnswer refused = await region.ChatSessionAsync(Late, MuteUpdate(Member, true));
            {
                var assertedValue = refused.Status;
                TestAssert.WithMessage(() => Assert.Equal(403, assertedValue), "a member without the power cannot mute");
            }
            await region.LogoutAsync(officer);
            await region.LogoutAsync(member);
            await region.LogoutAsync(late);
        }

        /// <summary>The checks above must not take a lost speaker for a muted one, also when its process just dies.</summary>
        [NeedsPlugin(JanusPluginKind.Any)]
        [Fact(Timeout = 120000)]
        public async Task ASpeakerWhoseConnectionIsGone_DoesNotCountAsMuted()
        {
            TestContext.Current.CancellationToken.ThrowIfCancellationRequested();
            StockJanusEnvironment.IgnoreUnlessPeerAvailable();
            using StockRegion region = NewRegion();
            using Joined officer = await JoinCall(region, Officer, OfficerHz);
            using Joined member = await JoinCall(region, Member, MemberHz);
            var silence = new List<Measurement> { new() { Power = { [MemberHz] = 0 } } };
            officer.AssertHearsNobody(silence, "both are connected", member);
            officer.AssertDoesNotHear(silence, MemberHz, "both are connected", member);

            member.Peer.Crash();
            for (int i = 0; i < 200 && member.Peer.ConnectionState == "connected"; i++)
                await Task.Delay(50, TestContext.Current.CancellationToken);

            Assert.Equal(AiortcPeer.Ended, member.Peer.ConnectionState);
            Assert.ThrowsAny<Xunit.Sdk.XunitException>(() => officer.AssertHearsNobody(silence, "one is gone", member));
            Assert.ThrowsAny<Xunit.Sdk.XunitException>(() => officer.AssertDoesNotHear(silence, MemberHz, "one is gone", member));
            await region.LogoutAsync(officer);
            await region.LogoutAsync(member);
        }

        [NeedsPlugin(JanusPluginKind.Any)]
        [Fact(Timeout = 300000)]
        public async Task TwoMembersWithTheSameAvatarName_MutingOneLeavesTheOtherHeard()
        {
            TestContext.Current.CancellationToken.ThrowIfCancellationRequested();
            StockJanusEnvironment.IgnoreUnlessPeerAvailable();
            using StockRegion region = NewRegion();
            // Every avatar a test scene makes is called the same thing, so the three here share one name. A mute names
            // the agent id the region set at join, never the name.
            {
                var assertedValue = region.Scene.GetScenePresence(Member).Name;
                TestAssert.WithMessage(() => Assert.Equal(region.Scene.GetScenePresence(Late).Name, assertedValue), "precondition: the two members share an avatar name");
            }
            using Joined officer = await JoinCall(region, Officer, OfficerHz);
            using Joined member = await JoinCall(region, Member, MemberHz);
            using Joined late = await JoinCall(region, Late, LateHz);
            await InRoom(officer.Answer.Room, 3);
            await Task.Delay(1500, TestContext.Current.CancellationToken);
            List<Measurement> before = await Hear(officer, MemberHz, LateHz);
            Assert.True(Measurement.MedianShare(before, MemberHz) > 0.2, "precondition: the first is heard");
            Assert.True(Measurement.MedianShare(before, LateHz) > 0.2, "precondition: the second is heard");

            CapAnswer muted = await region.ChatSessionAsync(Officer, MuteUpdate(Member, true));
            Assert.Equal(200, muted.Status);

            List<Measurement> after = await Hear(officer, MemberHz, LateHz);
            officer.AssertDoesNotHear(after, MemberHz, "the one muted is no longer heard", member);
            Assert.True(Measurement.MedianShare(after, LateHz) > 0.5, "the other, with the same name, still is");
            List<Measurement> lateHears = await Hear(late, OfficerHz, MemberHz);
            late.AssertDoesNotHear(lateHears, MemberHz, "nor by the other member", member);
            Assert.True(Measurement.MedianShare(lateHears, OfficerHz) > 0.5);
            await region.LogoutAsync(officer);
            await region.LogoutAsync(member);
            await region.LogoutAsync(late);
        }

        [NeedsPlugin(JanusPluginKind.Any)]
        [Fact(Timeout = 300000)]
        public async Task MuteAll_SilencesEveryoneButTheModerator_AndALaterJoinerIsSilent()
        {
            TestContext.Current.CancellationToken.ThrowIfCancellationRequested();
            StockJanusEnvironment.IgnoreUnlessPeerAvailable();
            using StockRegion region = NewRegion();
            using Joined officer = await JoinCall(region, Officer, OfficerHz);
            using Joined member = await JoinCall(region, Member, MemberHz);
            await InRoom(officer.Answer.Room, 2);
            await Task.Delay(1500, TestContext.Current.CancellationToken);
            Assert.True(Measurement.MedianShare(await Hear(officer, MemberHz), MemberHz) > 0.8, "precondition");

            CapAnswer all = await region.ChatSessionAsync(Officer, MuteAll(true));
            Assert.Equal(200, all.Status);
            List<Measurement> officerHears = await Hear(officer, MemberHz);
            officer.AssertHearsNobody(officerHears, "the officer hears nobody now", member);
            List<Measurement> memberHears = await Hear(member, OfficerHz);
            Assert.True(Measurement.MedianShare(memberHears, OfficerHz) > 0.8, "the moderator is still heard");

            using Joined late = await JoinCall(region, Late, LateHz);
            await InRoom(officer.Answer.Room, 3);
            List<Measurement> lateIsSilent = await Hear(officer, MemberHz, LateHz);
            officer.AssertHearsNobody(lateIsSilent, "whoever joins afterwards is silent", member, late);
            Assert.True(Measurement.MedianShare(await Hear(late, OfficerHz), OfficerHz) > 0.8, "and hears the moderator");

            CapAnswer none = await region.ChatSessionAsync(Officer, MuteAll(false));
            Assert.Equal(200, none.Status);
            List<Measurement> back = await Hear(officer, MemberHz, LateHz);
            officer.AssertHears(back, MemberHz, 0.3, "unmute all restores the member", member, late);
            officer.AssertHears(back, LateHz, 0.3, "and the later joiner", member, late);
            await region.LogoutAsync(officer);
            await region.LogoutAsync(member);
            await region.LogoutAsync(late);
        }

        public ValueTask InitializeAsync()
        {
            RequireGateway();
            return ValueTask.CompletedTask;
        }

        public ValueTask DisposeAsync()
        {
            return ValueTask.CompletedTask;
        }
    }
}
