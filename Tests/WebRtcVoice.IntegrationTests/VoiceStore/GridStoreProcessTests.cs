/* Copyright (c) 2026 Legion Builds
 *
 * This Source Code Form is subject to the terms of the Mozilla Public
 * License, v. 2.0. If a copy of the MPL was not distributed with this
 * file, You can obtain one at https://mozilla.org/MPL/2.0/.
 */

/*
 * Integration tests of the call session service: the scenarios of StoreScenarios with every region talking over HTTP
 * to a grid server that carries the service, a separate process. (InProcessStoreScenarios, a unit test in
 * WebRtcVoiceRegionModule.Tests, runs the same scenarios inside one process.) They run only when
 * WEBRTC_VOICE_STORE_TEST_URL names the service's address and WEBRTC_VOICE_STORE_TEST_PASSWORD holds its HTTP
 * password, and are skipped otherwise.
 *
 * Variables for the process run:
 *   WEBRTC_VOICE_STORE_TEST_URL                 base address of the service, e.g. http://192.0.2.10:8924
 *   WEBRTC_VOICE_STORE_TEST_USER                HTTP user name (default "voice-store")
 *   WEBRTC_VOICE_STORE_TEST_PASSWORD            HTTP password
 *   WEBRTC_VOICE_STORE_TEST_SEAT_LEASE_SECONDS  the service's SeatLeaseSeconds; the seat lease test is skipped without it
 *
 * The service is shared and keeps what it is given, so every scenario uses new ids and never relies on an empty store.
 *
 * GridStoreRestartProof is run three times by whoever stops and starts the service in between.
 * WEBRTC_VOICE_STORE_TEST_PHASE selects the run and WEBRTC_VOICE_STORE_TEST_STATE names a file that carries the
 * ids from one run to the next:
 *   seed   the service is up: a group call with three seats and an avatar-to-avatar call are made, the ids are saved
 *   down   the service is stopped: new work is refused cleanly (no exception, the viewer is answered 503)
 *   after  the service was started again: it is empty, and the regions can seat their calls again
 */
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Threading;
using System.Threading.Tasks;
using Nini.Config;
using Xunit;
using OpenMetaverse;
using OpenMetaverse.StructuredData;
using osWebRtcVoice.NonSpatial;

namespace osWebRtcVoice.Tests
{
    /// <summary>The scenarios against a call session service in another process, over HTTP. Opt-in; see the file header.</summary>
    // The assembly-wide 10 s backstop is too short for a seat lease that has to run out in real time.
    public class GridStoreProcessTests : StoreScenarios, IAsyncLifetime
        {
        public const string UrlVariable = "WEBRTC_VOICE_STORE_TEST_URL";
        public const string UserVariable = "WEBRTC_VOICE_STORE_TEST_USER";
        public const string PasswordVariable = "WEBRTC_VOICE_STORE_TEST_PASSWORD";
        public const string LeaseVariable = "WEBRTC_VOICE_STORE_TEST_SEAT_LEASE_SECONDS";

        private static string Url => Environment.GetEnvironmentVariable(UrlVariable);
        private static string Password => Environment.GetEnvironmentVariable(PasswordVariable);
        private static string User => Environment.GetEnvironmentVariable(UserVariable) is { Length: > 0 } u ? u : "voice-store";

        /// <summary>True when the variables that name the service are set.</summary>
        public static bool Configured => !string.IsNullOrEmpty(Url) && !string.IsNullOrEmpty(Password);
        public void RequireService()
        {
            if (!Configured)
                Assert.Skip($"{UrlVariable} and {PasswordVariable} are not both set: the tests against a call session service process are opt-in");
        }

        protected override void Require(string need)
        {
            if (need == "lease" && !int.TryParse(Environment.GetEnvironmentVariable(LeaseVariable), out _))
                Assert.Skip($"{LeaseVariable} is not set: the seat lease test needs the service's SeatLeaseSeconds");
        }

        protected override IVoiceSessionService NewRegionClient()
        {
            IniConfigSource config = new IniConfigSource();
            IConfig c = config.AddConfig("WebRtcVoice");
            c.Set("AuthType", "BasicHttpAuthentication");
            c.Set("HttpAuthUsername", User);
            c.Set("HttpAuthPassword", Password);
            return new VoiceSessionServicesConnector(config, "WebRtcVoice", Url, 5000);
        }

        protected override void LetSeatLeaseRun(Action renewKept, Func<bool> gone)
        {
            int lease = int.Parse(Environment.GetEnvironmentVariable(LeaseVariable));
            Stopwatch clock = Stopwatch.StartNew();
            // The sweep that collects an expired seat runs every few seconds, so allow a generous margin.
            TimeSpan limit = TimeSpan.FromSeconds(lease + 60);
            int renewEvery = Math.Max(1, lease / 3);
            while (clock.Elapsed < limit)
            {
                renewKept();
                if (gone()) return;
                Thread.Sleep(TimeSpan.FromSeconds(renewEvery));
            }
            Assert.Fail($"the unrenewed seat was still held {limit.TotalSeconds:F0} s after it was taken");
        }

        public ValueTask InitializeAsync()
        {
            RequireService();
            return ValueTask.CompletedTask;
        }

        public ValueTask DisposeAsync()
        {
            return ValueTask.CompletedTask;
        }
    }

    /// <summary>What a region does while the service is stopped, and after it is started again. Opt-in; see the file header.</summary>
    public class GridStoreRestartProof : IAsyncLifetime
        {
        private const string PhaseVariable = "WEBRTC_VOICE_STORE_TEST_PHASE";
        private const string StateVariable = "WEBRTC_VOICE_STORE_TEST_STATE";

        private static string Phase => Environment.GetEnvironmentVariable(PhaseVariable);
        private static string StateFile => Environment.GetEnvironmentVariable(StateVariable);

        private sealed class Ids
        {
            public UUID Group, Alice, Bob, Carol, Dave, Origin;
        }

        private IVoiceSessionService _client;
        private GridNonSpatialSessions _region;
        private A2ACalls _calls;
        private void Connect()
        {
            if (!GridStoreProcessTests.Configured || string.IsNullOrEmpty(Phase) || string.IsNullOrEmpty(StateFile))
                Assert.Skip($"{PhaseVariable} and {StateVariable} are not set (with the service address and password): the restart proof is opt-in");
            IniConfigSource config = new IniConfigSource();
            IConfig c = config.AddConfig("WebRtcVoice");
            c.Set("AuthType", "BasicHttpAuthentication");
            c.Set("HttpAuthUsername", Environment.GetEnvironmentVariable(GridStoreProcessTests.UserVariable) is { Length: > 0 } u ? u : "voice-store");
            c.Set("HttpAuthPassword", Environment.GetEnvironmentVariable(GridStoreProcessTests.PasswordVariable));
            // The same wrapper a region puts around the client, with the breaker's usual settings.
            _client = new GuardedVoiceSessionService(
                new VoiceSessionServicesConnector(config, "WebRtcVoice", Environment.GetEnvironmentVariable(GridStoreProcessTests.UrlVariable), 3000),
                new SessionCircuitBreaker(5, TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(5)));
            _region = StoreScenarios.RegionOn(_client);
            _calls = new A2ACalls(() => _region);
        }

        private static Ids Load()
        {
            UUID[] v = File.ReadAllLines(StateFile).Select(l => new UUID(l.Trim())).ToArray();
            return new Ids { Group = v[0], Alice = v[1], Bob = v[2], Carol = v[3], Dave = v[4], Origin = v[5] };
        }

        private static OSDMap Request(string method, UUID session, UUID? other = null)
        {
            OSDMap m = new OSDMap { ["method"] = OSD.FromString(method), ["session-id"] = OSD.FromUUID(session) };
            if (other.HasValue) m["params"] = OSD.FromUUID(other.Value);
            return m;
        }

        [Fact(Timeout = 120000)]
        public void Run()
        {
            TestContext.Current.CancellationToken.ThrowIfCancellationRequested();
            switch (Phase)
            {
                case "seed": Seed(); break;
                case "down": Down(); break;
                case "after": After(); break;
                default: Assert.Fail($"{PhaseVariable} must be seed, down or after"); break;
            }
        }

        private void Seed()
        {
            Ids i = new Ids { Group = UUID.Random(), Alice = UUID.Random(), Bob = UUID.Random(), Carol = UUID.Random(), Dave = UUID.Random(), Origin = UUID.Random() };
            Assert.True(_region.Start(NonSpatialSessionType.Group, i.Alice, i.Group, i.Group, i.Origin).Ok);
            Assert.True(_region.Accept(i.Group, i.Bob, i.Origin).Ok);
            Assert.True(_region.Accept(i.Group, i.Carol, i.Origin).Ok);
            Assert.Equal(3, _region.Get(i.Group).SeatsHeld);
            {
                var assertedValue = _calls.Record(i.Alice, i.Dave, i.Origin, out _);
                TestAssert.WithMessage(() => Assert.NotNull(assertedValue), "the avatar-to-avatar call is taken");
            }
            File.WriteAllLines(StateFile, new[] { i.Group, i.Alice, i.Bob, i.Carol, i.Dave, i.Origin }.Select(u => u.ToString()));
        }

        private void Down()
        {
            Ids i = Load();
            SessionOutcome start = default;
            {
                var assertedValue = () => start = _region.Start(NonSpatialSessionType.Group, UUID.Random(), i.Group, i.Group, i.Origin);
                Assert.Null(Record.Exception(() =>
                {
                    assertedValue();
                }));
            }
            Assert.False(start.Ok);
            Assert.Equal(SessionOutcome.StoreUnavailable, start.Decision);

            SessionOutcome join = default;
            {
                var assertedValue = () => join = _region.Accept(i.Group, UUID.Random(), i.Origin);
                Assert.Null(Record.Exception(() =>
                {
                    assertedValue();
                }));
            }
            {
                var assertedValue = join.Decision;
                TestAssert.WithMessage(() => Assert.Equal(SessionOutcome.StoreUnavailable, assertedValue), "a new join is refused");
            }

            ChatSessionOutcome p2p = default;
            {
                var assertedValue = () => p2p = ChatSessionRequestLogic.Decide(Request(ChatSessionRequestLogic.MethodStartP2PVoice, UUID.Random(), UUID.Random()), UUID.Random(), _calls);
                Assert.Null(Record.Exception(() =>
                {
                    assertedValue();
                }));
            }
            {
                var assertedValue = p2p.Status;
                TestAssert.WithMessage(() => Assert.Equal(HttpStatusCode.ServiceUnavailable, assertedValue), "starting an avatar-to-avatar call is answered 503");
            }

            ChatSessionOutcome call = default;
            {
                var assertedValue = () => call = ChatSessionRequestLogic.Decide(Request(ChatSessionRequestLogic.MethodCall, A2ACalls.ComputeSessionId(i.Alice, i.Dave)), i.Alice, _calls);
                Assert.Null(Record.Exception(() =>
                {
                    assertedValue();
                }));
            }
            {
                var assertedValue = call.Status;
                TestAssert.WithMessage(() => Assert.Equal(HttpStatusCode.ServiceUnavailable, assertedValue), "joining one is answered 503, not 404: the store has not said the call is gone");
            }
        }

        private void After()
        {
            Ids i = Load();
            {
                var assertedValue = _region.Get(i.Group);
                TestAssert.WithMessage(() => Assert.Null(assertedValue), "the restarted service starts empty: the group call from before is gone");
            }
            ChatSessionOutcome gone = ChatSessionRequestLogic.Decide(Request(ChatSessionRequestLogic.MethodCall, A2ACalls.ComputeSessionId(i.Alice, i.Dave)), i.Alice, _calls);
            {
                var assertedValue = gone.Status;
                TestAssert.WithMessage(() => Assert.Equal(HttpStatusCode.NotFound, assertedValue), "and now the store answers that the call is gone");
            }

            SessionOutcome start = _region.Start(NonSpatialSessionType.Group, i.Alice, i.Group, i.Group, i.Origin);
            Assert.True(start.Ok, start.Decision);
            Assert.True(start.Created, "a region starts the call again, as a new session");
            Assert.True(start.StartedRinging);
            Assert.True(_region.Accept(i.Group, i.Bob, i.Origin).Ok, "and its members take their seats again");
            Assert.Equal(2, _region.Get(i.Group).SeatsHeld);
            Assert.NotNull(_calls.Record(i.Alice, i.Dave, i.Origin, out bool created));
            Assert.True(created, "the avatar-to-avatar call is taken again");
            Assert.True(_region.DepartRegion(i.Origin) >= 3, "the region's seats are released again");
        }

        public ValueTask InitializeAsync()
        {
            Connect();
            return ValueTask.CompletedTask;
        }

        public ValueTask DisposeAsync()
        {
            return ValueTask.CompletedTask;
        }
    }
}
