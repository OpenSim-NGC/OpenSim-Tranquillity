/* Copyright (c) 2026 OpenSim contributors
 *
 * This Source Code Form is subject to the terms of the Mozilla Public
 * License, v. 2.0. If a copy of the MPL was not distributed with this
 * file, You can obtain one at https://mozilla.org/MPL/2.0/.
 */
using OpenMetaverse;
using OpenSim.Region.ClientStack.LindenCaps.AIS;
using OpenSim.Tests.Common;
using Xunit;

namespace OpenSim.Region.ClientStack.LindenCaps.AIS.Tests;

public class AisTransactionsTests
{
    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now = DateTimeOffset.UtcNow;
        public override DateTimeOffset GetUtcNow() => Now;
    }

    [Fact]
    public void ConcurrentRetry_PendingReceiptDoesNotRunAgainOrExpire()
    {
        var clock = new Clock();
        var cache = new AisTransactions(clock);
        var id = UUID.Random();
        var response = new TestOSHttpResponse();
        Assert.Equal(AisTransactions.Result.Started, cache.Begin(id, "same request", response));
        clock.Now += AisTransactions.Lifetime;
        Assert.Equal(AisTransactions.Result.Busy, cache.Begin(id, "same request", response));
        cache.Complete(id, new TestOSHttpResponse { StatusCode = 500, ContentType = "application/llsd+xml", RawBuffer = [1, 2] });

        Assert.Equal(AisTransactions.Result.Replayed, cache.Begin(id, "same request", response));
        Assert.Equal(500, response.StatusCode);
        Assert.Equal(new byte[] { 1, 2 }, response.RawBuffer);
        clock.Now += AisTransactions.Lifetime;
        Assert.Equal(AisTransactions.Result.Started, cache.Begin(id, "new request", response));
    }

    [Fact]
    public void Abandon_PendingReceipt_LetsTheSameTransactionStartAgain()
    {
        var cache = new AisTransactions();
        var id = UUID.Random();
        var response = new TestOSHttpResponse();
        Assert.Equal(AisTransactions.Result.Started, cache.Begin(id, "same request", response));

        cache.Abandon(id);

        Assert.Equal(AisTransactions.Result.Started, cache.Begin(id, "same request", response));
    }

    [Fact]
    public void Abandon_CompletedReceipt_IsKept()
    {
        var cache = new AisTransactions();
        var id = UUID.Random();
        var response = new TestOSHttpResponse();
        cache.Begin(id, "same request", response);
        cache.Complete(id, new TestOSHttpResponse { StatusCode = 200, ContentType = "application/llsd+xml", RawBuffer = [1] });

        cache.Abandon(id);

        Assert.Equal(AisTransactions.Result.Replayed, cache.Begin(id, "same request", response));
    }

    [Fact]
    public void OversizedReceipt_RetainsTombstoneInsteadOfRepeatingMutation()
    {
        var cache = new AisTransactions();
        var id = UUID.Random();
        var response = new TestOSHttpResponse();
        Assert.Equal(AisTransactions.Result.Started, cache.Begin(id, "request", response));
        cache.Complete(id, new TestOSHttpResponse { RawBuffer = new byte[AisTransactions.MaxBytes + 1] });

        Assert.Equal(AisTransactions.Result.ResultTooLarge, cache.Begin(id, "request", response));
        Assert.Equal(AisTransactions.Result.Conflict, cache.Begin(id, "different", response));
    }

    [Fact]
    public void Capacity_DoesNotEvictReceiptsWithinRetryWindow()
    {
        var cache = new AisTransactions();
        var response = new TestOSHttpResponse();
        for (int i = 0; i < AisTransactions.MaxReceipts; i++)
        {
            var id = UUID.Random();
            Assert.Equal(AisTransactions.Result.Started, cache.Begin(id, "request", response));
            cache.Complete(id, new TestOSHttpResponse { RawBuffer = [1] });
        }
        Assert.Equal(AisTransactions.Result.Busy, cache.Begin(UUID.Random(), "request", response));
    }
}
