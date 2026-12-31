/* Copyright (c) 2026 Legion Builds
 *
 * This Source Code Form is subject to the terms of the Mozilla Public
 * License, v. 2.0. If a copy of the MPL was not distributed with this
 * file, You can obtain one at https://mozilla.org/MPL/2.0/.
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
    /// <summary>The scenarios with every region sharing one service object in this process.</summary>
    public class InProcessStoreScenarios : StoreScenarios, IAsyncLifetime
        {
        private readonly NonSpatialIdentityTests.FakeClock _clock = new NonSpatialIdentityTests.FakeClock();
        private const int LeaseSeconds = 10;
        private VoiceSessionService _service;
        public void NewStore()
            => _service = new VoiceSessionService("example-grid", clock: _clock.Get, seatLease: TimeSpan.FromSeconds(LeaseSeconds));

        protected override IVoiceSessionService NewRegionClient() => _service;

        protected override void LetSeatLeaseRun(Action renewKept, Func<bool> gone)
        {
            _clock.Now += TimeSpan.FromSeconds(LeaseSeconds / 2 + 1);
            renewKept();
            _clock.Now += TimeSpan.FromSeconds(LeaseSeconds / 2 + 1);
            _service.Sweep();
            Assert.True(gone());
        }

        public ValueTask InitializeAsync()
        {
            NewStore();
            return ValueTask.CompletedTask;
        }

        public ValueTask DisposeAsync()
        {
            return ValueTask.CompletedTask;
        }
    }
}
