/* Copyright (c) 2026 PlaySim
 *
 * This Source Code Form is subject to the terms of the Mozilla Public
 * License, v. 2.0. If a copy of the MPL was not distributed with this
 * file, You can obtain one at https://mozilla.org/MPL/2.0/.
 */
using System.Reflection;
using OpenMetaverse;
using OpenSim.Framework;
using OpenSim.Region.CoreModules.ServiceConnectorsOut.Asset;
using OpenSim.Services.Interfaces;
using OpenSim.Tests.Common;
using Xunit;

namespace OpenSim.Region.CoreModules.ServiceConnectorsOut.Asset.Tests;

public class AssetCallbackTests
{
    private static void Set(RegionAssetConnector connector, string field, object value) =>
        typeof(RegionAssetConnector).GetField(field, BindingFlags.Instance | BindingFlags.NonPublic)!
            .SetValue(connector, value);

    private static ObjectJobEngine Worker(RegionAssetConnector connector)
    {
        var process = typeof(RegionAssetConnector).GetMethod("AssetRequestProcessor",
            BindingFlags.NonPublic | BindingFlags.Instance)!.CreateDelegate<WaitCallback>(connector);
        return new ObjectJobEngine(process, "AssetCallbackTest", 50);
    }

    private static TaskCompletionSource<AssetBase> Listener() =>
        new(TaskCreationOptions.RunContinuationsAsynchronously);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Get_FailedSoundRead_ReleasesBothListenersAndAllowsRetry(bool foreign)
    {
        var connector = new RegionAssetConnector();
        using var worker = Worker(connector);
        Set(connector, "m_localRequestsQueue", worker);
        Set(connector, "m_remoteRequestsQueue", worker);
        using var resume = new ManualResetEventSlim(false);
        var started = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var sound = new AssetBase(UUID.Random(), "sample", (sbyte)AssetType.Sound, UUID.Zero.ToString())
            { Data = [79, 103, 103, 83] };
        int reads = 0;
        Set(connector, "m_localConnector", StubProxy.Create<IAssetService>((method, args) =>
        {
            if (method.Name != "Get") return (false, null);
            if (Interlocked.Increment(ref reads) == 1)
            {
                started.TrySetResult(true);
                resume.Wait(TimeSpan.FromSeconds(30));
                throw new IOException("test asset service unavailable");
            }
            return (true, sound);
        }));
        string grid = foreign ? "https://example.invalid" : string.Empty;
        var first = Listener();
        var second = Listener();
        var retry = Listener();
        CancellationToken cancel = TestContext.Current.CancellationToken;
        var limit = TimeSpan.FromSeconds(5);
        try
        {
            connector.Get(sound.ID, grid, false, a => first.TrySetResult(a));
            await started.Task.WaitAsync(limit, cancel);
            connector.Get(sound.ID, grid, false, _ => throw new InvalidOperationException("closed listener"));
            connector.Get(sound.ID, this, (_, _, a) => second.TrySetResult(a));
        }
        finally
        {
            resume.Set();
        }
        Assert.Null(await first.Task.WaitAsync(limit, cancel));
        Assert.Null(await second.Task.WaitAsync(limit, cancel));
        Assert.Equal(1, reads);
        connector.Get(sound.ID, grid, false, a => retry.TrySetResult(a));
        Assert.Same(sound, await retry.Task.WaitAsync(limit, cancel));
        Assert.Equal(2, reads);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Get_StoppedQueue_ReturnsFailureAndNextWorkerCanLoad(bool legacy)
    {
        var connector = new RegionAssetConnector();
        var stopped = Worker(connector);
        stopped.Dispose();
        Set(connector, "m_localRequestsQueue", stopped);
        string id = UUID.Random().ToString();
        var failed = Listener();
        if (legacy)
            Assert.False(connector.Get(id, this, (_, _, a) => failed.TrySetResult(a)));
        else
            connector.Get(id, string.Empty, false, a => failed.TrySetResult(a));
        Assert.Null(await failed.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken));
        using var next = Worker(connector);
        Set(connector, "m_localRequestsQueue", next);
        var asset = new AssetBase(new UUID(id), "sound", (sbyte)AssetType.Sound, UUID.Zero.ToString())
            { Data = [79, 103, 103, 83] };
        Set(connector, "m_localConnector", StubProxy.Create<IAssetService>((_, _) => (true, asset)));
        var loaded = Listener();
        connector.Get(id, string.Empty, false, a => loaded.TrySetResult(a));
        Assert.Same(asset, await loaded.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Close_PendingSound_ReleasesListenersBeforeReadReturns()
    {
        var connector = new RegionAssetConnector();
        using var worker = Worker(connector);
        using var remote = Worker(connector);
        Set(connector, "m_localRequestsQueue", worker);
        Set(connector, "m_remoteRequestsQueue", remote);
        Set(connector, "m_Enabled", true);
        using var resume = new ManualResetEventSlim(false);
        var started = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var finished = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var failed = Listener();
        int calls = 0;
        Set(connector, "m_localConnector", StubProxy.Create<IAssetService>((method, args) =>
        {
            started.TrySetResult(true);
            resume.Wait(TimeSpan.FromSeconds(30));
            finished.TrySetResult(true);
            return (true, null!);
        }));
        CancellationToken cancel = TestContext.Current.CancellationToken;
        var limit = TimeSpan.FromSeconds(5);
        connector.Get(UUID.Random().ToString(), string.Empty, false, a =>
        {
            Interlocked.Increment(ref calls);
            failed.TrySetResult(a);
        });
        try
        {
            await started.Task.WaitAsync(limit, cancel);
            connector.Close();
            Assert.Null(await failed.Task.WaitAsync(limit, cancel));
        }
        finally
        {
            resume.Set();
        }
        await finished.Task.WaitAsync(limit, cancel);
        Assert.Equal(1, calls);
    }
}
