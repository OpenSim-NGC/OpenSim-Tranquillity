/* Copyright (c) 2026 Legion Builds
 *
 * This Source Code Form is subject to the terms of the Mozilla Public
 * License, v. 2.0. If a copy of the MPL was not distributed with this
 * file, You can obtain one at https://mozilla.org/MPL/2.0/.
 */

using System.Collections;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Reflection;
using Nini.Config;
using OpenMetaverse;
using OpenSim.Capabilities.Handlers;
using OpenSim.Framework;
using OpenSim.Framework.Servers;
using OpenSim.Framework.Servers.HttpServer;
using OpenSim.Region.CoreModules.Framework;
using OpenSim.Services.Interfaces;
using OpenSim.Tests.Common;
using Xunit;

namespace OpenSim.Region.ClientStack.LindenCaps.Tests;

/// <summary>
/// The asset capabilities (GetTexture, GetMesh, GetMesh2, ViewerAsset) over a real local HTTP server, with an asset
/// service whose answers each test controls. A fetch that has not answered must not hold up other requests.
/// </summary>
// MainServer is process-wide and the module's worker pool and asset service are static.
[Collection("EventQueueMainServer")]
public class GetAssetsModuleTests : IClassFixture<GetAssetsModuleTests.AssetsRegion>, IDisposable
{
    public sealed class ControlledAssets : IAssetService
    {
        /// <summary>Assets answered at once, on the caller's thread.</summary>
        public readonly ConcurrentDictionary<string, AssetBase> InMemory = new();

        /// <summary>Fetches not yet answered, by asset id.</summary>
        public readonly ConcurrentDictionary<string, ConcurrentQueue<SimpleAssetRetrieved>> Held = new();

        public readonly ConcurrentDictionary<string, bool> Holds = new();

        /// <summary>Assets whose fetch throws.</summary>
        public readonly ConcurrentDictionary<string, bool> Broken = new();

        private int m_waiting;
        public int Waiting => Volatile.Read(ref m_waiting);

        public void Get(string id, string foreignAssetService, bool storeOnLocalGrid, SimpleAssetRetrieved callBack)
        {
            if (Broken.ContainsKey(id))
                throw new InvalidOperationException("the fetch failed");
            if (Holds.ContainsKey(id))
            {
                Held.GetOrAdd(id, _ => new()).Enqueue(callBack);
                Interlocked.Increment(ref m_waiting);
                return;
            }
            callBack(InMemory.TryGetValue(id, out AssetBase asset) ? asset : null);
        }

        public void Answer(string id, AssetBase asset)
        {
            Holds.TryRemove(id, out _);
            if (!Held.TryRemove(id, out var callbacks))
                return;
            while (callbacks.TryDequeue(out SimpleAssetRetrieved callback))
            {
                Interlocked.Decrement(ref m_waiting);
                callback(asset);
            }
        }

        public void AnswerAll()
        {
            Holds.Clear();
            foreach (string id in Held.Keys.ToArray())
                Answer(id, null);
        }

        public AssetBase Get(string id) => throw new NotSupportedException();
        public AssetBase Get(string id, string foreignAssetService, bool storeOnLocalGrid) => throw new NotSupportedException();
        public bool Get(string id, object sender, AssetRetrieved handler) => throw new NotSupportedException();
        public AssetMetadata GetMetadata(string id) => throw new NotSupportedException();
        public byte[] GetData(string id) => throw new NotSupportedException();
        public AssetBase GetCached(string id) => throw new NotSupportedException();
        public bool[] AssetsExist(string[] ids) => throw new NotSupportedException();
        public string Store(AssetBase asset) => throw new NotSupportedException();
        public bool UpdateContent(string id, byte[] data) => throw new NotSupportedException();
        public bool Delete(string id) => throw new NotSupportedException();
    }

    public sealed class AssetsRegion : IDisposable
    {
        public readonly ControlledAssets Assets = new();
        public readonly BaseHttpServer Server;
        public readonly PollServiceEventArgs Poll;
        public readonly uint Port;

        public AssetsRegion()
        {
            using (TcpListener probe = new(IPAddress.Loopback, 0))
            {
                probe.Start();
                Port = (uint)((IPEndPoint)probe.LocalEndpoint).Port;
                probe.Stop();
            }

            Server = new BaseHttpServer(Port, false, "", "", "");
            MainServer.Instance.AddHttpServer(Server);

            IConfigSource config = new IniConfigSource();
            config.AddConfig("Startup");
            config.AddConfig("ClientStack.LindenCaps").Set("Cap_GetTexture", "localhost");

            var scene = new SceneHelpers().SetupScene();
            scene.UnregisterModuleInterface(scene.RequestModuleInterface<IAssetService>());
            scene.RegisterModuleInterface<IAssetService>(Assets);

            CapabilitiesModule caps = new();
            GetAssetsModule module = new();
            SceneHelpers.SetupSceneModules(scene, config, caps, module);
            // After the scene: starting the server needs the console the scene helper sets up.
            Server.Start();

            caps.CreateCaps(UUID.Random(), 1);
            Assert.True(caps.GetCapsForUser(1u).TryGetPollHandler("GetTexture", out Poll));
            Server.AddPollServiceHTTPHandler(Poll);
        }

        public void Dispose()
        {
            Assets.AnswerAll();
            Server.Stop(true);
            MainServer.Instance.RemoveHttpServer(Port);
        }
    }

    private static readonly TimeSpan Cap = TimeSpan.FromSeconds(10);

    private readonly AssetsRegion m_region;
    private readonly ControlledAssets m_assets;
    private readonly HttpClient m_client = new() { Timeout = TimeSpan.FromSeconds(30) };

    public GetAssetsModuleTests(AssetsRegion region)
    {
        m_region = region;
        m_assets = region.Assets;
    }

    public void Dispose()
    {
        m_assets.AnswerAll();
        m_client.Dispose();
    }

    private static AssetBase Texture(string id, byte[] data) =>
        new(new UUID(id), "test", (sbyte)AssetType.Texture, UUID.Zero.ToString()) { Data = data };

    private string InMemory(byte[] data)
    {
        string id = UUID.Random().ToString();
        m_assets.InMemory[id] = Texture(id, data);
        return id;
    }

    private string Slow()
    {
        string id = UUID.Random().ToString();
        m_assets.Holds[id] = true;
        return id;
    }

    private Task<HttpResponseMessage> Ask(string id, string? range = null, CancellationToken? cancel = null)
    {
        HttpRequestMessage request = new(HttpMethod.Get,
            $"http://127.0.0.1:{m_region.Port}{m_region.Poll.Url}?texture_id={id}");
        if (range != null)
            request.Headers.Range = RangeHeaderValue.Parse(range);
        return m_client.SendAsync(request, cancel ?? TestContext.Current.CancellationToken);
    }

    private static async Task WaitFor(Func<bool> condition)
    {
        Stopwatch limit = Stopwatch.StartNew();
        while (!condition())
        {
            Assert.True(limit.Elapsed < Cap, "condition not reached");
            await Task.Delay(5, TestContext.Current.CancellationToken);
        }
    }

    private static async Task<HttpResponseMessage> Answered(Task<HttpResponseMessage> request)
    {
        Assert.True(await Task.WhenAny(request, Task.Delay(Cap, TestContext.Current.CancellationToken)) == request,
            "the request was not answered");
        return await request;
    }

    private static Task<byte[]> Body(HttpResponseMessage response) =>
        response.Content.ReadAsByteArrayAsync(TestContext.Current.CancellationToken);

    /// <summary>Holds <paramref name="count"/> fetches and returns once the asset service has all of them.</summary>
    private async Task<List<(string Id, Task<HttpResponseMessage> Request)>> HoldFetches(int count)
    {
        List<(string, Task<HttpResponseMessage>)> held = new();
        for (int i = 0; i < count; i++)
        {
            string id = Slow();
            held.Add((id, Ask(id)));
        }
        await WaitFor(() => m_assets.Waiting == count);
        return held;
    }

    /// <summary>Sends three requests whose fetches do not answer and returns once the server has all three.</summary>
    private async Task<List<(string Id, Task<HttpResponseMessage> Request)>> SendThreeSlow()
    {
        int received = 0;
        RequestMethod request = m_region.Poll.Request;
        m_region.Poll.Request = (id, req) =>
        {
            var reply = request(id, req);
            Interlocked.Increment(ref received);
            return reply;
        };
        List<(string, Task<HttpResponseMessage>)> sent = new();
        try
        {
            for (int i = 0; i < 3; i++)
            {
                string id = Slow();
                sent.Add((id, Ask(id)));
            }
            await WaitFor(() => Volatile.Read(ref received) == 3);
        }
        finally
        {
            m_region.Poll.Request = request;
        }
        return sent;
    }

    [Fact]
    public async Task ThreeFetchesThatDoNotAnswerDoNotHoldUpAnAssetInMemory()
    {
        await SendThreeSlow();
        byte[] data = { 1, 2, 3 };

        using HttpResponseMessage response = await Answered(Ask(InMemory(data)));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(data, await Body(response));
        await WaitFor(() => m_assets.Waiting == 3);
    }

    [Fact]
    public async Task AFetchAnsweredLaterIsServed()
    {
        var held = await HoldFetches(1);
        byte[] data = { 4, 5, 6 };

        m_assets.Answer(held[0].Id, Texture(held[0].Id, data));
        using HttpResponseMessage response = await Answered(held[0].Request);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(data, await Body(response));
    }

    [Fact]
    public async Task ARangeOfAFetchAnsweredLaterIsServed()
    {
        string id = Slow();
        Task<HttpResponseMessage> request = Ask(id, "bytes=2-4");
        await WaitFor(() => m_assets.Waiting == 1);

        m_assets.Answer(id, Texture(id, new byte[] { 0, 1, 2, 3, 4, 5, 6 }));
        using HttpResponseMessage response = await Answered(request);

        Assert.Equal(HttpStatusCode.PartialContent, response.StatusCode);
        Assert.Equal(new byte[] { 2, 3, 4 }, await Body(response));
        Assert.Equal("bytes 2-4/7", response.Content.Headers.ContentRange?.ToString());
    }

    [Fact]
    public async Task AnAssetNotFoundIsAnsweredNotFound()
    {
        using HttpResponseMessage atOnce = await Answered(Ask(UUID.Random().ToString()));
        var held = await HoldFetches(1);

        m_assets.Answer(held[0].Id, null);
        using HttpResponseMessage later = await Answered(held[0].Request);

        Assert.Equal(HttpStatusCode.NotFound, atOnce.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, later.StatusCode);
    }

    [Fact]
    public async Task ARequestDroppedWhileWaitingPublishesNothingAndLeavesNothing()
    {
        UUID dropped = UUID.Zero;
        RequestMethod request = m_region.Poll.Request;
        m_region.Poll.Request = (id, req) => { dropped = id; return request(id, req); };
        try
        {
            using CancellationTokenSource viewer = new();
            var id = Slow();
            Task<HttpResponseMessage> poll = Ask(id, cancel: viewer.Token);
            await WaitFor(() => m_assets.Waiting == 1);

            m_region.Poll.Drop(dropped, UUID.Zero);
            m_assets.Answer(id, Texture(id, new byte[] { 1 }));

            Assert.False(m_region.Poll.HasEvents(dropped, UUID.Zero));
            Assert.False(Keeps("responses", dropped));
            Assert.False(Keeps("dropedResponses", dropped));
            viewer.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => poll);
        }
        finally
        {
            m_region.Poll.Request = request;
        }
    }

    [Fact]
    public async Task ARequestDroppedAfterItsResponseIsReadyLeavesNothing()
    {
        UUID dropped = UUID.Zero;
        RequestMethod request = m_region.Poll.Request;
        HasEventsMethod hasEvents = m_region.Poll.HasEvents;
        m_region.Poll.Request = (id, req) => { dropped = id; return request(id, req); };
        // The server is kept from taking the response, as when the viewer goes away first.
        m_region.Poll.HasEvents = (_, _) => false;
        try
        {
            using CancellationTokenSource viewer = new();
            Task<HttpResponseMessage> poll = Ask(InMemory(new byte[] { 1 }), cancel: viewer.Token);
            await WaitFor(() => Keeps("responses", dropped));

            m_region.Poll.Drop(dropped, UUID.Zero);

            Assert.False(Keeps("responses", dropped));
            Assert.False(Keeps("dropedResponses", dropped));
            viewer.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => poll);
        }
        finally
        {
            m_region.Poll.Request = request;
            m_region.Poll.HasEvents = hasEvents;
        }
    }

    [Fact]
    public async Task PastTheLimitRequestsQueueAndRunAgainOnceFetchesAnswer()
    {
        // Up to the limit no worker is held. The next three are queued ahead of the request for the asset in
        // memory, and each worker that takes one is held.
        var held = await HoldFetches(GetAssetsHandler.MaxFetchesWaiting);
        held.AddRange(await SendThreeSlow());
        Task<HttpResponseMessage> queued = Ask(InMemory(new byte[] { 1 }));
        await Task.Delay(500, TestContext.Current.CancellationToken);
        Assert.False(queued.IsCompleted);

        m_assets.AnswerAll();
        using HttpResponseMessage response = await Answered(queued);
        foreach (var fetch in held)
            (await Answered(fetch.Request)).Dispose();
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        // The limit is free again: held fetches no longer hold the workers.
        await HoldFetches(3);
        using HttpResponseMessage after = await Answered(Ask(InMemory(new byte[] { 2 })));
        Assert.Equal(HttpStatusCode.OK, after.StatusCode);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(GetAssetsHandler.MaxFetchesWaiting)]
    public async Task AFetchThatThrowsIsAnsweredWithAServerError(int alreadyWaiting)
    {
        await HoldFetches(alreadyWaiting);
        string id = UUID.Random().ToString();
        m_assets.Broken[id] = true;

        using HttpResponseMessage response = await Answered(Ask(id));

        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
    }

    // Whether the capability's request handler still keeps something for a request.
    private bool Keeps(string field, UUID requestID)
    {
        object value = m_region.Poll.GetType()
            .GetField(field, BindingFlags.Instance | BindingFlags.NonPublic)!
            .GetValue(m_region.Poll)!;
        lock (value)
            return value is IDictionary kept ? kept.Contains(requestID) : ((HashSet<UUID>)value).Contains(requestID);
    }
}
