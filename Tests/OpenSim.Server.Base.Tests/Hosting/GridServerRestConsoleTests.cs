/*
 * Copyright (c) 2026 Legion Builds
 *
 * This Source Code Form is subject to the terms of the
 * Mozilla Public License, v. 2.0. If a copy of the MPL was not distributed
 * with this file, You can obtain one at http://mozilla.org/MPL/2.0/.
 */

using System.Net;
using System.Net.Sockets;
using Microsoft.Extensions.Logging.Abstractions;
using Nini.Config;
using OpenSim.Framework;
using OpenSim.Framework.Console;
using OpenSim.Framework.Servers;
using OpenSim.Framework.Servers.HttpServer;
using OpenSim.Server.Base.Hosting;
using OpenSim.Server.GridServer;
using OpenSim.Server.Handlers.Base;
using Xunit;

namespace OpenSim.Server.Base.Tests.Hosting;

/// <summary>
/// The GridServer started with the REST console (<c>--console rest</c>) must accept the console user and password
/// from [Network] ConsoleUser and ConsolePass. These tests start the real <see cref="GridServerRuntime"/> and
/// <see cref="GridHttpServerFactory"/> with a <see cref="RemoteConsole"/>, as Program does, and talk to the
/// console over HTTP.
/// </summary>
[Collection("MainConsole")]
public sealed class GridServerRestConsoleTests
{
    private const string User = "console-user";
    private const string Pass = "console-pass";

    [Fact]
    public async Task RestConsole_StartSession_AcceptsConfiguredCredentials()
    {
        using var grid = StartGrid(out int port);
        using var http = new HttpClient { BaseAddress = new Uri($"http://127.0.0.1:{port}") };

        HttpResponseMessage response = await Post(http, "/StartSession", $"USER={User}&PASS={Pass}");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        string body = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        Assert.Contains("<SessionID>", body);
    }

    [Fact]
    public async Task RestConsole_StartSession_RefusesWrongPassword()
    {
        using var grid = StartGrid(out int port);
        using var http = new HttpClient { BaseAddress = new Uri($"http://127.0.0.1:{port}") };

        HttpResponseMessage response = await Post(http, "/StartSession", $"USER={User}&PASS=wrong");

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task RestConsole_SessionCommand_IsAcceptedInAnOpenSession()
    {
        using var grid = StartGrid(out int port);
        using var http = new HttpClient { BaseAddress = new Uri($"http://127.0.0.1:{port}") };

        HttpResponseMessage start = await Post(http, "/StartSession", $"USER={User}&PASS={Pass}");
        Assert.Equal(HttpStatusCode.OK, start.StatusCode);
        string xml = await start.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        int from = xml.IndexOf("<SessionID>", StringComparison.Ordinal) + "<SessionID>".Length;
        string id = xml.Substring(from, xml.IndexOf("</SessionID>", StringComparison.Ordinal) - from);

        HttpResponseMessage command = await Post(http, "/SessionCommand", $"ID={id}&COMMAND=show%20version");

        Assert.Equal(HttpStatusCode.OK, command.StatusCode);
    }

    private static Task<HttpResponseMessage> Post(HttpClient http, string path, string form)
    {
        var content = new StringContent(form, System.Text.Encoding.UTF8, "application/x-www-form-urlencoded");
        return http.PostAsync(path, content, TestContext.Current.CancellationToken);
    }

    private static RunningGrid StartGrid(out int port)
    {
        port = FreePort();

        var config = new IniConfigSource();
        config.AddConfig("Startup").Set("RegistryLocation", ".");
        IConfig network = config.AddConfig("Network");
        network.Set("port", port);
        network.Set("bind_ip_address", "127.0.0.1");
        network.Set("ConsoleUser", User);
        network.Set("ConsolePass", Pass);

        var console = new RemoteConsole("GridServer> ");
        var serverBase = new HostLifetimeServerBase { Console = console, Config = config };

        var runtime = new GridServerRuntime(
            NullLogger<GridServerRuntime>.Instance,
            serverBase,
            new ThrowingCoordinator(),
            new MainServerAccessor(),
            new NoMonitoring(),
            new NoConnectors(),
            new GridHttpServerFactory(NullLogger<GridHttpServerFactory>.Instance),
            new NoCertificates());

        runtime.Initialize();
        return new RunningGrid((uint)port);
    }

    private static int FreePort()
    {
        var probe = new TcpListener(IPAddress.Loopback, 0);
        probe.Start();
        int port = ((IPEndPoint)probe.LocalEndpoint).Port;
        probe.Stop();
        return port;
    }

    private sealed class RunningGrid : IDisposable
    {
        private readonly uint _port;
        public RunningGrid(uint port) => _port = port;

        // MainServer is process-wide: stop the listener and forget it so the next test starts clean.
        public void Dispose()
        {
            MainServer.Instance.Stop();
            MainServer.Instance.RemoveHttpServer(_port);
        }
    }

    private sealed class MainServerAccessor : IMainServerAccessor
    {
        public IHttpServer DefaultServer => MainServer.Instance.DefaultServer;
        public IHttpServer GetHttpServer(uint port) => MainServer.Instance.GetHttpServer(port);
        public void Stop() => MainServer.Instance.Stop();
    }

    private sealed class ThrowingCoordinator : IStartupFailureCoordinator
    {
        public void ThrowFatal(string message, Exception? exception = null) =>
            throw new InvalidOperationException(message, exception);

        public void RequestStop(string message, Exception? exception = null) { }
    }

    private sealed class NoMonitoring : IRuntimeMonitoringController
    {
        public void EnableWatchdog() { }
        public void DisableWatchdog() { }
        public void EnableMemoryWatchdog() { }
        public void DisableMemoryWatchdog() { }
        public void StopWorkManager() { }
    }

    private sealed class NoConnectors : IServiceConnectorLoader
    {
        public IReadOnlyList<IServiceConnector> LoadConnectors(IConfigSource config) => Array.Empty<IServiceConnector>();
    }

    private sealed class NoCertificates : IGridCertificateProvisioner
    {
        public void Provision(IConfig startupConfig) { }
    }
}
