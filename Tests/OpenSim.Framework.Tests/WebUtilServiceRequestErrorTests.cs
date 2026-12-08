/*
 * Copyright (c) 2026, Tranquillity - OpenSimulator NGC
 * Utopia Skye LLC
 *
 * This Source Code Form is subject to the terms of the
 * Mozilla Public License, v. 2.0. If a copy of the MPL was not distributed
 * with this file, You can obtain one at http://mozilla.org/MPL/2.0/.
 */

using System.Net;
using System.Net.Sockets;
using OpenMetaverse.StructuredData;

namespace OpenSim.Framework.Tests;

/// <summary>
/// The "Message" WebUtil.ServiceOSDRequest returns for a failed request. The simulation connector passes it on as a
/// teleport refusal, so a viewer read the exception text: the host and port of a refused connection, or the HTTP
/// client's timeout. A failure without an HTTP status now returns a fixed text; an HTTP status is still reported.
/// </summary>
public class WebUtilServiceRequestErrorTests
{
    private const string ConnectionFailed = "Service request failed: connection failed";

    private static int FreePort()
    {
        TcpListener probe = new(IPAddress.Loopback, 0);
        probe.Start();
        int port = ((IPEndPoint)probe.LocalEndpoint).Port;
        probe.Stop();
        return port;
    }

    [Fact]
    public void ServiceOSDRequest_ConnectionRefused_MessageHasNoAddress()
    {
        int port = FreePort();

        OSDMap result = WebUtil.ServiceOSDRequest($"http://127.0.0.1:{port}/agent/", new OSDMap(), "POST", 5000, false, false);

        Assert.False(result["Success"].AsBoolean());
        Assert.Equal(ConnectionFailed, result["Message"].AsString());
    }

    [Fact]
    public void ServiceOSDRequest_NoAnswerBeforeTimeout_MessageHasNoTimeout()
    {
        // Connections complete in the listener's backlog, but nothing ever answers.
        TcpListener silent = new(IPAddress.Loopback, 0);
        silent.Start();
        try
        {
            int port = ((IPEndPoint)silent.LocalEndpoint).Port;

            OSDMap result = WebUtil.ServiceOSDRequest($"http://127.0.0.1:{port}/agent/", new OSDMap(), "POST", 300, false, false);

            Assert.False(result["Success"].AsBoolean());
            Assert.Equal(ConnectionFailed, result["Message"].AsString());
        }
        finally
        {
            silent.Stop();
        }
    }

    [Fact]
    public async Task ServiceOSDRequest_HttpErrorStatus_MessageKeepsStatus()
    {
        int port = FreePort();
        using HttpListener listener = new();
        listener.Prefixes.Add($"http://127.0.0.1:{port}/");
        listener.Start();
        Task answer = Task.Run(async () =>
        {
            HttpListenerContext ctx = await listener.GetContextAsync();
            ctx.Response.StatusCode = (int)HttpStatusCode.MethodNotAllowed;
            ctx.Response.Close();
        }, TestContext.Current.CancellationToken);

        OSDMap result = WebUtil.ServiceOSDRequest($"http://127.0.0.1:{port}/agent/", new OSDMap(), "QUERYACCESS", 5000, false, false);
        await answer.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);

        Assert.False(result["Success"].AsBoolean());
        Assert.StartsWith("Service request failed: [405] ", result["Message"].AsString());
    }
}
