/* Copyright (c) 2026 Legion Builds
 *
 * This Source Code Form is subject to the terms of the Mozilla Public
 * License, v. 2.0. If a copy of the MPL was not distributed with this
 * file, You can obtain one at https://mozilla.org/MPL/2.0/.
 */

/*
 * The scenarios that need more than one region, run two ways from one set of assertions:
 *
 *  - InProcessStoreScenarios (this project): every region talks to one VoiceSessionService in this process, time is
 *    a test clock. A unit test: it needs nothing running.
 *  - GridStoreProcessTests (WebRtcVoice.IntegrationTests): every region talks over HTTP to a call session service in
 *    another process.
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
    public abstract class StoreScenarios
    {
        /// <summary>A region's connection to the service. Each call makes a new client, as each region process has its own.</summary>
        protected abstract IVoiceSessionService NewRegionClient();

        /// <summary>Runs before a scenario; a fixture that cannot run says so here.</summary>
        protected virtual void Require(string need) { }

        /// <summary>
        /// Lets the seat lease run out. <paramref name="renewKept"/> renews the seat that must survive; it is called
        /// at least once in each lease period. Returns when <paramref name="gone"/> is true or fails the test.
        /// </summary>
        protected abstract void LetSeatLeaseRun(Action renewKept, Func<bool> gone);

        private GridNonSpatialSessions NewRegion() => RegionOn(NewRegionClient());

        /// <summary>A region's sessions on <paramref name="service"/>, with every kind of call admitted.</summary>
        internal static GridNonSpatialSessions RegionOn(IVoiceSessionService service)
            => new GridNonSpatialSessions(service, new INonSpatialAdmission[]
            {
                new P2PAdmission(),
                new AdhocAdmission(),
                new GroupAdmission((agent, group) => true, (agent, group) => true),
            });

        private static UUID[] Agents(int n) => Enumerable.Range(0, n).Select(_ => UUID.Random()).ToArray();

        // ---- the seat cap is counted once for every region ------------------------------------------

        [Fact(Timeout = 60000)]
        public void TheSeatCapHoldsAcrossTwoRegions()
        {
            TestContext.Current.CancellationToken.ThrowIfCancellationRequested();
            GridNonSpatialSessions a = NewRegion(), b = NewRegion();
            UUID regionA = UUID.Random(), regionB = UUID.Random(), group = UUID.Random();

            SessionOutcome started = a.Start(NonSpatialSessionType.Group, UUID.Random(), group, group, regionA);
            Assert.True(started.Ok, started.Decision);

            int accepted = 0, refused = 0;
            UUID[] members = Agents(60);
            for (int i = 0; i < members.Length; i++)
            {
                SessionOutcome o = (i % 2 == 0 ? a : b).Accept(group, members[i], i % 2 == 0 ? regionA : regionB);
                if (o.Ok) accepted++;
                else if (o.Decision == SessionOutcome.Capacity) refused++;
            }

            {
                var assertedValue = accepted;
                TestAssert.WithMessage(() => Assert.Equal(NonSpatialCaps.DefaultConferenceCap - 1, assertedValue), "49 more seats after the creator");
            }
            {
                var assertedValue = refused;
                TestAssert.WithMessage(() => Assert.Equal(members.Length - accepted, assertedValue), "everyone else is told the room is full");
            }
            Assert.Equal(NonSpatialCaps.DefaultConferenceCap, a.Get(group).SeatsHeld);
            {
                var assertedValue = b.Get(group).SeatsHeld;
                TestAssert.WithMessage(() => Assert.Equal(NonSpatialCaps.DefaultConferenceCap, assertedValue), "both regions see the one count");
            }
        }

        // ---- a group is rung once ---------------------------------------------------------------------

        [Fact(Timeout = 60000)]
        public void AGroupRingsOnce_WhoeverJoinsFromWhichRegion()
        {
            TestContext.Current.CancellationToken.ThrowIfCancellationRequested();
            GridNonSpatialSessions a = NewRegion(), b = NewRegion();
            UUID regionA = UUID.Random(), regionB = UUID.Random(), group = UUID.Random();

            SessionOutcome opened = a.Start(NonSpatialSessionType.Group, UUID.Random(), group, group, regionA);
            SessionOutcome joined = b.Accept(group, UUID.Random(), regionB);
            SessionOutcome joinedAgain = b.Start(NonSpatialSessionType.Group, UUID.Random(), group, group, regionB);

            Assert.True(opened.StartedRinging, "the opener's region rings the group");
            Assert.True(joined.Ok, joined.Decision);
            Assert.False(joined.StartedRinging, "a join from another region does not ring it again");
            Assert.False(joinedAgain.StartedRinging);
        }

        // ---- two regions racing -----------------------------------------------------------------------

        [Fact(Timeout = 60000)]
        public async Task TwoRegionsRacingToStartOneGroupCallGetOneSession()
        {
            TestContext.Current.CancellationToken.ThrowIfCancellationRequested();
            GridNonSpatialSessions[] regions = { NewRegion(), NewRegion() };
            UUID[] origin = { UUID.Random(), UUID.Random() };
            UUID group = UUID.Random();
            const int attempts = 32;
            using Barrier gate = new Barrier(attempts);
            UUID[] callers = Agents(attempts);
            Task<SessionOutcome>[] tasks = Enumerable.Range(0, attempts).Select(i => Task.Factory.StartNew(() =>
            {
                gate.SignalAndWait(TestContext.Current.CancellationToken);
                return regions[i % 2].Start(NonSpatialSessionType.Group, callers[i], group, group, origin[i % 2]);
            }, TaskCreationOptions.LongRunning)).ToArray();
            SessionOutcome[] results = await Task.WhenAll(tasks);

            Assert.True(results.All(t => t.Ok), string.Join(",", results.Select(t => t.Decision).Distinct()));
            {
                var assertedValue = results.Count(t => t.Created);
                TestAssert.WithMessage(() => Assert.Equal(1, assertedValue), "one start made the session");
            }
            {
                var assertedValue = results.Count(t => t.StartedRinging);
                TestAssert.WithMessage(() => Assert.Equal(1, assertedValue), "one start rang the group");
            }
            {
                var assertedValue = regions[0].Get(group).SeatsHeld;
                TestAssert.WithMessage(() => Assert.Equal(1, assertedValue), "a start seats only the one that made the session");
            }
        }

        [Fact(Timeout = 60000)]
        public async Task TwoRegionsRetryingOneConferenceStartGetOneSession()
        {
            TestContext.Current.CancellationToken.ThrowIfCancellationRequested();
            GridNonSpatialSessions[] regions = { NewRegion(), NewRegion() };
            UUID[] origin = { UUID.Random(), UUID.Random() };
            UUID creator = UUID.Random(), temp = UUID.Random();
            const int attempts = 32;
            using Barrier gate = new Barrier(attempts);
            Task<SessionOutcome>[] tasks = Enumerable.Range(0, attempts).Select(i => Task.Factory.StartNew(() =>
            {
                gate.SignalAndWait(TestContext.Current.CancellationToken);
                return regions[i % 2].StartAdhoc(creator, temp, origin[i % 2]);
            }, TaskCreationOptions.LongRunning)).ToArray();
            SessionOutcome[] results = await Task.WhenAll(tasks);

            Assert.True(results.All(t => t.Ok), string.Join(",", results.Select(t => t.Decision).Distinct()));
            Assert.Single(results.Select(t => t.Session.SessionId).Distinct());
            Assert.Single(results, t => t.Created);
        }

        // ---- a region restarting, and a seat nobody renews ----------------------------------------------

        [Fact(Timeout = 60000)]
        public void ARestartedRegionReleasesItsSeatsAndNoOthers()
        {
            TestContext.Current.CancellationToken.ThrowIfCancellationRequested();
            GridNonSpatialSessions a = NewRegion(), b = NewRegion();
            UUID regionA = UUID.Random(), regionB = UUID.Random(), group = UUID.Random();
            UUID alice = UUID.Random(), bob = UUID.Random(), onB = UUID.Random();
            a.Start(NonSpatialSessionType.Group, alice, group, group, regionA);
            a.Accept(group, bob, regionA);
            b.Accept(group, onB, regionB);

            int released = a.DepartRegion(regionA);

            {
                var assertedValue = released;
                TestAssert.WithMessage(() => Assert.Equal(2, assertedValue), "the creator's seat and Bob's, both taken from region A");
            }
            NonSpatialVoiceSession s = b.Get(group);
            Assert.Equal(1, s.SeatsHeld);
            Assert.True(s.Find(onB).HoldsSeat, "region B's seat is untouched");
            Assert.Equal(DepartureReason.PresenceLost, s.Find(bob).Departure);
            {
                var assertedValue = b.DepartRegion(regionA);
                TestAssert.WithMessage(() => Assert.Equal(0, assertedValue), "a second release finds nothing left");
            }
        }

        [Fact(Timeout = 60000)]
        public void ASeatNobodyRenews_IsReleasedWhenItsLeaseRunsOut_AndARenewedSeatIsKept()
        {
            TestContext.Current.CancellationToken.ThrowIfCancellationRequested();
            Require("lease");
            GridNonSpatialSessions a = NewRegion();
            UUID regionA = UUID.Random(), group = UUID.Random(), alice = UUID.Random(), bob = UUID.Random();
            a.Start(NonSpatialSessionType.Group, alice, group, group, regionA);
            a.Accept(group, bob, regionA);

            LetSeatLeaseRun(
                () => a.RenewSeats(new List<SeatKey> { new SeatKey(group, alice) }),
                () => !a.Get(group).Find(bob).HoldsSeat);

            NonSpatialVoiceSession s = a.Get(group);
            Assert.True(s.Find(alice).HoldsSeat, "renewed, so kept");
            Assert.False(s.Find(bob).HoldsSeat, "never renewed, so released");
            Assert.Equal(DepartureReason.PresenceLost, s.Find(bob).Departure);
        }

        // ---- a ring is judged by the service ------------------------------------------------------------

        private sealed class Conference
        {
            public GridNonSpatialSessions Sender, Receiver;
            public UUID SessionId, Alice, Bob, Carol, Dave, SenderRegion, ReceiverRegion;
            public string Token, RoomKey;
        }

        /// <summary>Alice starts a conference on the sender region inviting Bob and Carol; the sender marks them invited, as it does before it rings.</summary>
        private Conference NewConference(bool markInvited)
        {
            Conference c = new Conference
            {
                Sender = NewRegion(), Receiver = NewRegion(),
                Alice = UUID.Random(), Bob = UUID.Random(), Carol = UUID.Random(), Dave = UUID.Random(),
                SenderRegion = UUID.Random(), ReceiverRegion = UUID.Random(),
            };
            SessionOutcome started = c.Sender.StartAdhoc(c.Alice, UUID.Random(), c.SenderRegion, new List<UUID> { c.Bob, c.Carol });
            Assert.True(started.Ok, started.Decision);
            c.SessionId = started.Session.SessionId;
            c.RoomKey = started.Session.RoomKey;
            c.Token = c.Sender.IssueToken(c.SessionId, c.Alice);
            if (markInvited) c.Sender.MarkInvited(c.SessionId, new[] { c.Bob, c.Carol });
            return c;
        }

        [Fact(Timeout = 60000)]
        public void ARingVerifiesOnceAndOnlyForWhatWasSent()
        {
            TestContext.Current.CancellationToken.ThrowIfCancellationRequested();
            Conference c = NewConference(markInvited: true);
            const NonSpatialSessionType adhoc = NonSpatialSessionType.Adhoc;

            SessionOutcome genuine = c.Receiver.VerifyRing(c.SessionId, c.Bob, c.Alice, adhoc);
            Assert.True(genuine.Ok, genuine.Decision);
            {
                var assertedValue = genuine.Session.Token;
                TestAssert.WithMessage(() => Assert.Equal(c.Token, assertedValue), "an invited target is given the credential");
            }

            SessionOutcome replay = c.Receiver.VerifyRing(c.SessionId, c.Bob, c.Alice, adhoc);
            Assert.False(replay.Ok);
            Assert.Equal("refused-ring-used", replay.Decision);

            Assert.Equal("refused-target-not-invited", c.Receiver.VerifyRing(c.SessionId, c.Dave, c.Alice, adhoc).Decision);
            Assert.Equal("refused-caller-not-seated", c.Receiver.VerifyRing(c.SessionId, c.Carol, c.Dave, adhoc).Decision);
            Assert.Equal("refused-session-type-mismatch", c.Receiver.VerifyRing(c.SessionId, c.Carol, c.Alice, NonSpatialSessionType.Group).Decision);
            Assert.True(c.Receiver.VerifyRing(c.SessionId, c.Carol, c.Alice, adhoc).Ok, "the refusals did not use Carol's ring up");
        }

        [Fact(Timeout = 60000)]
        public void ARingForASessionThatDoesNotExist_IsRefused_AndNothingIsCreated()
        {
            TestContext.Current.CancellationToken.ThrowIfCancellationRequested();
            Conference c = NewConference(markInvited: true);
            UUID nothing = UUID.Random();

            SessionOutcome o = c.Receiver.VerifyRing(nothing, c.Bob, c.Alice, NonSpatialSessionType.Adhoc);

            Assert.False(o.Ok);
            Assert.Equal(SessionOutcome.NoSuchSession, o.Decision);
            {
                var assertedValue = c.Receiver.Get(nothing);
                TestAssert.WithMessage(() => Assert.Null(assertedValue), "the forged ring made no session");
            }
        }

        [Fact(Timeout = 60000)]
        public void ARingBeforeTheSenderMarkedTheTarget_IsRefused()
        {
            TestContext.Current.CancellationToken.ThrowIfCancellationRequested();
            Conference c = NewConference(markInvited: false);

            Assert.Equal("refused-target-not-invited", c.Receiver.VerifyRing(c.SessionId, c.Bob, c.Alice, NonSpatialSessionType.Adhoc).Decision);
        }

        // ---- the conference text key goes only to seated members ----------------------------------------

        [Fact(Timeout = 60000)]
        public void TheConferenceTextKeyGoesOnlyToSeatedMembers()
        {
            TestContext.Current.CancellationToken.ThrowIfCancellationRequested();
            Conference c = NewConference(markInvited: true);
            Assert.True(c.Receiver.Accept(c.SessionId, c.Bob, c.ReceiverRegion).Ok);

            string first = c.Sender.CarrierKey(c.SessionId, c.Alice);
            string second = c.Receiver.CarrierKey(c.SessionId, c.Bob);

            Assert.True(first.Length >= CarrierAuth.MinSecretLength);
            {
                var assertedValue = second;
                TestAssert.WithMessage(() => Assert.Equal(first, assertedValue), "every seated member has the same key, from whichever region");
            }
            {
                var assertedValue = c.Receiver.CarrierKey(c.SessionId, c.Carol);
                TestAssert.WithMessage(() => Assert.Null(assertedValue), "invited, not seated");
            }
            {
                var assertedValue = c.Receiver.CarrierKey(c.SessionId, c.Dave);
                TestAssert.WithMessage(() => Assert.Null(assertedValue), "not in the conference");
            }
            {
                var assertedValue = c.Receiver.CarrierKey(UUID.Random(), c.Alice);
                TestAssert.WithMessage(() => Assert.Null(assertedValue), "no such conference");
            }

            SessionOutcome other = c.Sender.StartAdhoc(c.Alice, UUID.Random(), c.SenderRegion);
            {
                var assertedValue = c.Sender.CarrierKey(other.Session.SessionId, c.Alice);
                TestAssert.WithMessage(() => Assert.NotEqual(first, assertedValue), "each conference has its own key");
            }

            c.Receiver.Depart(c.SessionId, c.Bob, DepartureReason.VoiceTeardown);
            {
                var assertedValue = NewRegion().CarrierKey(c.SessionId, c.Bob);
                TestAssert.WithMessage(() => Assert.Null(assertedValue), "a member who left no longer has it (asked of a region that has not kept it)");
            }
        }

        // ---- the time one provision step takes ----------------------------------------------------------

        /// <summary>The numbers are reported, not held to a tight bound: where the service runs changes them.</summary>
        [Fact(Timeout = 60000)]
        public void TheTimeOfAJoinAndAReadIsReported()
        {
            TestContext.Current.CancellationToken.ThrowIfCancellationRequested();
            GridNonSpatialSessions region = NewRegion();
            UUID origin = UUID.Random();
            const int groups = 6, perGroup = 40;
            List<double> joins = new List<double>(), reads = new List<double>();
            for (int g = 0; g < groups; g++)
            {
                UUID group = UUID.Random();
                Assert.True(region.Start(NonSpatialSessionType.Group, UUID.Random(), group, group, origin).Ok);
                for (int i = 0; i < perGroup; i++)
                {
                    UUID agent = UUID.Random();
                    Stopwatch w = Stopwatch.StartNew();
                    SessionOutcome o = region.Accept(group, agent, origin);
                    joins.Add(w.Elapsed.TotalMilliseconds);
                    Assert.True(o.Ok, o.Decision);
                    w.Restart();
                    Assert.NotNull(region.Get(group, agent));
                    reads.Add(w.Elapsed.TotalMilliseconds);
                }
            }

            string joinLine = Describe("join", joins), readLine = Describe("read", reads);
            TestContext.Current.TestOutputHelper.WriteLine(joinLine);
            TestContext.Current.TestOutputHelper.WriteLine(readLine);
            Assert.True(Percentile(joins, 0.95) < 2000, "a sanity bound only: " + joinLine);
        }

        private static double Percentile(List<double> values, double p)
        {
            List<double> sorted = values.OrderBy(v => v).ToList();
            return sorted[Math.Min(sorted.Count - 1, (int)Math.Ceiling(p * sorted.Count) - 1)];
        }

        private static string Describe(string what, List<double> ms)
            => $"[STORE TIMING] {what}: n={ms.Count} median={Percentile(ms, 0.5):F2} ms p95={Percentile(ms, 0.95):F2} ms max={ms.Max():F2} ms";
    }
}
