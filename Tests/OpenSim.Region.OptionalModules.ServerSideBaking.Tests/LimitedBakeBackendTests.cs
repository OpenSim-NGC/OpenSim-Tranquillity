/* Copyright (c) 2026 Legion Builds
 *
 * This Source Code Form is subject to the terms of the Mozilla Public
 * License, v. 2.0. If a copy of the MPL was not distributed with this
 * file, You can obtain one at https://mozilla.org/MPL/2.0/.
 */

using System.Text;
using OpenMetaverse;
using OpenSim.Region.OptionalModules.Avatar.ServerSideBaking;
using OpenSimNGC.Appearance.Baking;
using Xunit;

namespace OpenSim.Region.OptionalModules.ServerSideBaking.Tests;

/// <summary>
/// Many avatars arriving at once (a region start, a restart) all baked at the same time: GBs of memory and every
/// core busy, and many of those bakes were the same one. <see cref="LimitedBakeBackend"/> makes an equal bake once
/// and runs at most a set number of different ones at once.
/// </summary>
public class LimitedBakeBackendTests
{
    private static readonly AvatarBakeCompositor Compositor = new();

    /// <summary>A backend that counts its bakes, records how many ran at once, and can hold them until released.</summary>
    private sealed class CountingBackend : IBakeBackend
    {
        private int m_running;
        public int Calls;
        public int Peak;
        public ManualResetEventSlim Gate = new(true);
        public Func<int, Exception?> Fail = _ => null;

        public Task<IReadOnlyList<BakeResult>> BakeAsync(BakeRequest r, CancellationToken ct)
        {
            int call = Interlocked.Increment(ref Calls);
            int now = Interlocked.Increment(ref m_running);
            int peak;
            while (now > (peak = Volatile.Read(ref Peak)) && Interlocked.CompareExchange(ref Peak, now, peak) != peak) { }
            try
            {
                Gate.Wait(TimeSpan.FromSeconds(10));
                if (Fail(call) is { } e) throw e;
                IReadOnlyList<BakeResult> results = new[]
                {
                    new BakeResult(BakeChannel.Head, Encoding.ASCII.GetBytes("bake " + call), "hash", new FidelityReport([], [], [], [])),
                };
                return Task.FromResult(results);
            }
            finally
            {
                Interlocked.Decrement(ref m_running);
            }
        }
    }

    /// <summary>A request for one outfit: a shape (its asset id is in every channel's hash) and the textures that arrived.</summary>
    private static BakeRequest Outfit(UUID shape, params UUID[] arrived) => new(
        new[] { new WearableInput(shape, 0, "not a wearable") },
        new Dictionary<int, float>(),
        arrived.ToDictionary(id => id, id => new TextureInput(id, new byte[] { 1 })),
        1024);

    private static Task<IReadOnlyList<BakeResult>> OnAThread(LimitedBakeBackend b, BakeRequest r) =>
        Task.Factory.StartNew(() => b.BakeAsync(r, CancellationToken.None).GetAwaiter().GetResult(),
            CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);

    private static void WaitFor(Func<bool> condition)
    {
        var until = DateTime.UtcNow.AddSeconds(10);
        while (!condition())
        {
            Assert.True(DateTime.UtcNow < until, "timed out");
            Thread.Sleep(5);
        }
    }

    [Fact]
    public void EqualRequestsMadeAtOnceAreBakedOnceAndShareTheResult()
    {
        var inner = new CountingBackend();
        inner.Gate.Reset();
        var b = new LimitedBakeBackend(inner, Compositor, 4);
        var shape = UUID.Random();

        var first = OnAThread(b, Outfit(shape));
        WaitFor(() => inner.Calls == 1);
        var others = Enumerable.Range(0, 5).Select(_ => OnAThread(b, Outfit(shape))).ToList();
        WaitFor(() => b.Shared == 5);
        inner.Gate.Set();

        var all = new[] { first }.Concat(others).Select(t => t.Result).ToList();
        Assert.Equal(1, inner.Calls);
        Assert.All(all, r => Assert.Same(all[0], r));
    }

    [Fact]
    public void NoMoreDifferentBakesRunAtOnceThanTheLimit()
    {
        var inner = new CountingBackend();
        inner.Gate.Reset();
        var b = new LimitedBakeBackend(inner, Compositor, 2);

        var bakes = Enumerable.Range(0, 6).Select(_ => OnAThread(b, Outfit(UUID.Random()))).ToList();
        // Running counts a bake from when it takes a slot, a moment before it calls the inner backend, so wait for
        // the calls themselves; with the gate closed nothing moves on from there
        WaitFor(() => inner.Calls == 2 && b.Waiting == 4);
        Assert.Equal(2, b.Running);
        inner.Gate.Set();
        Task.WaitAll(bakes.ToArray(), TimeSpan.FromSeconds(10));

        Assert.All(bakes, t => Assert.True(t.IsCompletedSuccessfully));
        Assert.Equal(6, inner.Calls);
        Assert.Equal(2, inner.Peak);
    }

    [Fact]
    public void AnEqualRequestSoonAfterIsAnsweredWithoutBakingAgain()
    {
        // an avatar that moves on before its bake is stored asks for it again in the next region
        var inner = new CountingBackend();
        var b = new LimitedBakeBackend(inner, Compositor, 4);
        var shape = UUID.Random();

        var first = b.BakeAsync(Outfit(shape), CancellationToken.None).Result;
        var again = b.BakeAsync(Outfit(shape), CancellationToken.None).Result;

        Assert.Equal(1, inner.Calls);
        Assert.Same(first, again);
        Assert.Equal(1, b.Shared);
    }

    [Fact]
    public void RequestsThatDifferInWhatArrivedOrWhatIsWornAreEachBaked()
    {
        var inner = new CountingBackend();
        var b = new LimitedBakeBackend(inner, Compositor, 4);
        var shape = UUID.Random();
        var tex = UUID.Random();

        b.BakeAsync(Outfit(shape, tex), CancellationToken.None).Wait();
        b.BakeAsync(Outfit(shape), CancellationToken.None).Wait();              // the texture did not arrive this time
        b.BakeAsync(Outfit(UUID.Random(), tex), CancellationToken.None).Wait(); // another shape
        b.BakeAsync(Outfit(shape, tex) with { Channels = new[] { BakeChannel.Head } }, CancellationToken.None).Wait();

        Assert.Equal(4, inner.Calls);
        Assert.Equal(0, b.Shared);
    }

    [Fact]
    public void WhenTheBakeAnEqualRequestWaitsOnFailsTheWaiterBakesOnItsOwn()
    {
        var inner = new CountingBackend { Fail = call => call == 1 ? new ArgumentException("corrupt texture") : null };
        inner.Gate.Reset();
        var b = new LimitedBakeBackend(inner, Compositor, 4);
        var shape = UUID.Random();

        var first = OnAThread(b, Outfit(shape));
        WaitFor(() => inner.Calls == 1);
        var waiter = OnAThread(b, Outfit(shape));
        WaitFor(() => b.Shared == 1);
        inner.Gate.Set();

        var e = Assert.Throws<AggregateException>(() => first.Wait(TimeSpan.FromSeconds(10)));
        Assert.IsType<ArgumentException>(e.InnerException);
        Assert.Single(waiter.Result);
        Assert.Equal(2, inner.Calls);
        Assert.Equal(0, b.Shared);

        // a failed bake is not kept for the next request either
        inner.Fail = _ => new ArgumentException("still corrupt");
        Assert.Throws<ArgumentException>(() => b.BakeAsync(Outfit(UUID.Random()), CancellationToken.None).GetAwaiter().GetResult());
    }

    [Fact]
    public void AWaitingBakeCanBeCancelled()
    {
        var inner = new CountingBackend();
        inner.Gate.Reset();
        var b = new LimitedBakeBackend(inner, Compositor, 1);
        var running = OnAThread(b, Outfit(UUID.Random()));
        WaitFor(() => b.Running == 1);

        using var cts = new CancellationTokenSource();
        var waiting = Task.Factory.StartNew(() => b.BakeAsync(Outfit(UUID.Random()), cts.Token).GetAwaiter().GetResult(),
            CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
        WaitFor(() => b.Waiting == 1);
        cts.Cancel();

        var e = Assert.Throws<AggregateException>(() => waiting.Wait(TimeSpan.FromSeconds(10)));
        Assert.IsAssignableFrom<OperationCanceledException>(e.InnerException);
        inner.Gate.Set();
        Assert.Single(running.Result);
        Assert.Equal(1, inner.Calls);
    }

    [Fact]
    public void WhenTheBakeOthersWaitOnIsCancelledOneWaiterBakesAndTheRestShareIt()
    {
        // the avatar whose bake the others waited on logs out: one of them makes the bake, not each of them
        var inner = new CountingBackend();
        inner.Gate.Reset();
        var b = new LimitedBakeBackend(inner, Compositor, 1);
        var blocker = OnAThread(b, Outfit(UUID.Random()));
        WaitFor(() => b.Running == 1);

        var shape = UUID.Random();
        using var cts = new CancellationTokenSource();
        var owner = Task.Factory.StartNew(() => b.BakeAsync(Outfit(shape), cts.Token).GetAwaiter().GetResult(),
            CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
        WaitFor(() => b.Waiting == 1);
        var waiters = Enumerable.Range(0, 3).Select(_ => OnAThread(b, Outfit(shape))).ToList();
        WaitFor(() => b.Shared == 3);

        cts.Cancel();
        var e = Assert.Throws<AggregateException>(() => owner.Wait(TimeSpan.FromSeconds(10)));
        Assert.IsAssignableFrom<OperationCanceledException>(e.InnerException);
        WaitFor(() => b.Waiting >= 1);
        inner.Gate.Set();

        Assert.True(Task.WaitAll(waiters.ToArray(), TimeSpan.FromSeconds(10)));
        Assert.Single(blocker.Result);
        Assert.Equal(2, inner.Calls);
        Assert.All(waiters, t => Assert.Same(waiters[0].Result, t.Result));
        Assert.Equal(2, b.Shared);
    }

    [Fact]
    public void AWaiterWhoseOwnTokenIsCancelledIsNotCountedAsShared()
    {
        var inner = new CountingBackend();
        inner.Gate.Reset();
        var b = new LimitedBakeBackend(inner, Compositor, 4);
        var shape = UUID.Random();
        var first = OnAThread(b, Outfit(shape));
        WaitFor(() => inner.Calls == 1);

        using var cts = new CancellationTokenSource();
        var waiter = Task.Factory.StartNew(() => b.BakeAsync(Outfit(shape), cts.Token).GetAwaiter().GetResult(),
            CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
        WaitFor(() => b.Shared == 1);
        cts.Cancel();

        var e = Assert.Throws<AggregateException>(() => waiter.Wait(TimeSpan.FromSeconds(10)));
        Assert.IsAssignableFrom<OperationCanceledException>(e.InnerException);
        Assert.Equal(0, b.Shared);
        inner.Gate.Set();
        Assert.Single(first.Result);
        Assert.Equal(1, inner.Calls);
    }

    [Theory]
    [InlineData(1, 1)]
    [InlineData(4, 1)]
    [InlineData(8, 2)]
    [InlineData(16, 4)]
    [InlineData(64, 16)]
    public void TheDefaultLimitIsAQuarterOfTheCoresAtLeastOne(int cores, int limit)
        => Assert.Equal(limit, LimitedBakeBackend.DefaultMaxConcurrent(cores));
}
