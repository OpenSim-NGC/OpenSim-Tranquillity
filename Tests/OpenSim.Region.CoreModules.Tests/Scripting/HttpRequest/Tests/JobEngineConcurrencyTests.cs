/* Copyright (c) 2026 Covey Stores
 *
 * This Source Code Form is subject to the terms of the Mozilla Public
 * License, v. 2.0. If a copy of the MPL was not distributed with this
 * file, You can obtain one at https://mozilla.org/MPL/2.0/.
 */

using OpenSim.Framework.Monitoring;
using Xunit;

namespace OpenSim.Region.CoreModules.Scripting.HttpRequest.Tests;

/// <summary>llHTTPRequest's engine starts another worker while the ones it has are busy, up to its concurrency.</summary>
public class JobEngineConcurrencyTests
{
    [Fact]
    public void QueueJob_WhileEveryWorkerIsBusy_StartsAnotherUpToTheConcurrency()
    {
        var engine = new JobEngine("test", "test", 100, 2);
        engine.Start();
        using ManualResetEventSlim release = new(), firstRuns = new(), secondRuns = new(), thirdRuns = new();
        try
        {
            engine.QueueJob("first", () => { firstRuns.Set(); release.Wait(TimeSpan.FromSeconds(20)); });
            Assert.True(firstRuns.Wait(5000, TestContext.Current.CancellationToken), "the first job never started");

            engine.QueueJob("second", () => { secondRuns.Set(); release.Wait(TimeSpan.FromSeconds(20)); });
            Assert.True(secondRuns.Wait(5000, TestContext.Current.CancellationToken), "the second job waited for the first");

            engine.QueueJob("third", thirdRuns.Set);
            Assert.False(thirdRuns.Wait(200, TestContext.Current.CancellationToken), "more jobs ran at once than the concurrency");
            Assert.Equal(2, engine.Workers);

            release.Set();
            Assert.True(thirdRuns.Wait(5000, TestContext.Current.CancellationToken), "the third job never ran");
        }
        finally
        {
            release.Set();
            engine.Stop();
        }
    }

    [Fact]
    public void QueueJob_AfterAJobThatThrew_IsNotCountedAsBusy()
    {
        var engine = new JobEngine("test", "test", 2000, 4);
        engine.Start();
        try
        {
            for (int i = 0; i < 3; i++)
            {
                using ManualResetEventSlim ran = new();
                engine.QueueJob("fails", () => { ran.Set(); throw new InvalidOperationException("on purpose"); });
                Assert.True(ran.Wait(5000, TestContext.Current.CancellationToken));
                Thread.Sleep(100);
            }

            Assert.Equal(1, engine.Workers);
        }
        finally
        {
            engine.Stop();
        }
    }
}
