/* Copyright (c) 2026 Covey Stores
 *
 * This Source Code Form is subject to the terms of the Mozilla Public
 * License, v. 2.0. If a copy of the MPL was not distributed with this
 * file, You can obtain one at https://mozilla.org/MPL/2.0/.
 */

namespace OpenSim.Framework.Tests;

public class ObjectJobEngineConcurrencyTests
{
    [Fact]
    public void Enqueue_WhileEveryThreadIsBusy_StartsAnotherUpToTheConcurrency()
    {
        using ManualResetEventSlim release = new(), firstRuns = new(), secondRuns = new(), thirdRuns = new();
        using var engine = new ObjectJobEngine(o =>
        {
            ((ManualResetEventSlim)o!).Set();
            release.Wait(TimeSpan.FromSeconds(20));
        }, "test", 100, 2);
        try
        {
            engine.Enqueue(firstRuns);
            Assert.True(firstRuns.Wait(5000, TestContext.Current.CancellationToken), "the first job never started");

            engine.Enqueue(secondRuns);
            Assert.True(secondRuns.Wait(5000, TestContext.Current.CancellationToken), "the second job waited for the first");

            engine.Enqueue(thirdRuns);
            Assert.False(thirdRuns.Wait(200, TestContext.Current.CancellationToken), "more jobs ran at once than the concurrency");

            release.Set();
            Assert.True(thirdRuns.Wait(5000, TestContext.Current.CancellationToken), "the third job never ran");
        }
        finally
        {
            release.Set();
        }
    }
}
