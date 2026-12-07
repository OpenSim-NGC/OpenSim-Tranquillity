/*
 * Copyright (c) 2026, Tranquillity - OpenSimulator NGC
 * Utopia Skye LLC
 *
 * This Source Code Form is subject to the terms of the
 * Mozilla Public License, v. 2.0. If a copy of the MPL was not distributed
 * with this file, You can obtain one at http://mozilla.org/MPL/2.0/.
 */

using System.Net;
using System.Text;
using Nini.Config;
using OpenMetaverse;
using OpenSim.Groups;
using OpenSim.Tests.Common;
using Xunit;
using Assert = Xunit.Assert;

namespace OpenSim.Server.Handlers.Tests;

/// <summary>
/// A region's requests that carry the groups key (<see cref="GroupsSecretKey.Header"/>) go only to the address they
/// were sent to: a redirect answer is an error, and the key is not sent on to the redirect's target.
/// </summary>
[Collection("LogCapture")]
public class GroupsRedirectTests
{
    private const string Key = "the groups key";

    /// <summary>A local HTTP server that hands each request to <paramref name="answer"/> and records its headers.</summary>
    private sealed class Server : IDisposable
    {
        private readonly HttpListener m_listener = new();
        private readonly CancellationTokenSource m_stop = new();
        public int Port { get; }
        public string Url => $"http://127.0.0.1:{Port}/";
        public readonly System.Collections.Concurrent.ConcurrentQueue<string> KeysSeen = new();
        public readonly ManualResetEventSlim Hit = new(false);

        public Server(Action<HttpListenerResponse> answer)
        {
            Port = FreePort();
            m_listener.Prefixes.Add(Url);
            m_listener.Start();
            _ = Task.Run(async () =>
            {
                while (!m_stop.IsCancellationRequested)
                {
                    HttpListenerContext ctx;
                    try { ctx = await m_listener.GetContextAsync(); }
                    catch { return; }
                    KeysSeen.Enqueue(ctx.Request.Headers[GroupsSecretKey.Header] ?? "(none)");
                    using (var drain = new MemoryStream())
                        ctx.Request.InputStream.CopyTo(drain);
                    answer(ctx.Response);
                    ctx.Response.Close();
                    Hit.Set();
                }
            });
        }

        public void Dispose()
        {
            m_stop.Cancel();
            m_listener.Stop();
            m_listener.Close();
            Hit.Dispose();
        }
    }

    private static int FreePort()
    {
        var l = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0);
        l.Start();
        int port = ((IPEndPoint)l.LocalEndpoint).Port;
        l.Stop();
        return port;
    }

    private static void Reply(HttpListenerResponse response, string body)
    {
        byte[] data = Encoding.UTF8.GetBytes(body);
        response.ContentType = "text/xml";
        response.ContentLength64 = data.Length;
        response.OutputStream.Write(data);
    }

    private static Server RedirectTo(Server target) => new(r =>
    {
        // 307 keeps the method and body, so a client that follows it posts the same request to the target
        r.StatusCode = (int)HttpStatusCode.TemporaryRedirect;
        r.RedirectLocation = target.Url + "groups";
    });

    [Fact]
    public void GroupsConnector_ServerAnswersWithRedirect_KeyIsNotSentToTheTarget()
    {
        using var target = new Server(r => Reply(r, "<?xml version=\"1.0\"?><ServerResponse><RESULT>NULL</RESULT></ServerResponse>"));
        using var redirector = RedirectTo(target);
        var config = new IniConfigSource();
        IConfig groups = config.AddConfig("Groups");
        groups.Set("GroupsServerURI", redirector.Url);
        groups.Set("SecretKey", Key);
        var connector = new GroupsServiceRemoteConnector(config);

        try
        {
            connector.GetGroupRecord(UUID.Random().ToString(), UUID.Random(), null!);
        }
        catch (HttpRequestException)
        {
            // the redirect answer is an error
        }

        Assert.Equal([Key], redirector.KeysSeen);
        Assert.Empty(target.KeysSeen);
    }

    [Fact]
    public void GroupsConnector_ServerAnswersDirectly_KeyIsSent()
    {
        using var server = new Server(r => Reply(r, "<?xml version=\"1.0\"?><ServerResponse><RESULT>NULL</RESULT></ServerResponse>"));
        var config = new IniConfigSource();
        IConfig groups = config.AddConfig("Groups");
        groups.Set("GroupsServerURI", server.Url);
        groups.Set("SecretKey", Key);
        var connector = new GroupsServiceRemoteConnector(config);

        ExtendedGroupRecord record = connector.GetGroupRecord(UUID.Random().ToString(), UUID.Random(), null!);

        Assert.Null(record);
        Assert.Equal([Key], server.KeysSeen);
    }

    [Fact]
    public void ChangeNotifier_RegionServerAnswersWithRedirect_KeyIsNotSentToTheTarget()
    {
        using var log = new LogCapture();
        using var target = new Server(r => Reply(r, "OK"));
        using var redirector = RedirectTo(target);
        using var notifier = new GroupsChangeNotifier(() => new[] { redirector.Url }, Key, gather: TimeSpan.FromMilliseconds(10));

        notifier.Changed(UUID.Random());

        // the notice ends either at the target (redirect followed) or with the redirect logged as a failure
        CancellationToken ct = TestContext.Current.CancellationToken;
        DateTime deadline = DateTime.UtcNow.AddSeconds(10);
        while (!target.Hit.IsSet && !log.Contains("could not tell") && DateTime.UtcNow < deadline)
            target.Hit.Wait(50, ct);
        Assert.True(target.Hit.IsSet || log.Contains("could not tell"), "the notice did not finish");
        Assert.Equal([Key], redirector.KeysSeen);
        Assert.Empty(target.KeysSeen);
    }
}
