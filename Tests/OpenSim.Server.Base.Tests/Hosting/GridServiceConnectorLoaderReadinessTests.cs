/*
 * Copyright (c) 2026 Legion Builds
 *
 * This Source Code Form is subject to the terms of the
 * Mozilla Public License, v. 2.0. If a copy of the MPL was not distributed
 * with this file, You can obtain one at http://mozilla.org/MPL/2.0/.
 */

using Microsoft.Extensions.Logging.Abstractions;
using Nini.Config;
using OpenSim.Framework.Servers.HttpServer;
using OpenSim.Server.Base.Hosting;
using OpenSim.Server.GridServer;
using OpenSim.Server.Handlers.Base;
using Xunit;

namespace OpenSim.Server.Base.Tests.Hosting;

/// <summary>A connector that records whether the server reported ready while the connector was loading.</summary>
public sealed class ReadinessProbeConnector : IServiceConnector
{
    public static List<bool> ReadyWhileLoading { get; } = new();
    public static ServiceReadiness Readiness;

    public ReadinessProbeConnector(IConfigSource config, IHttpServer server, string configName)
    {
        lock (ReadyWhileLoading)
            ReadyWhileLoading.Add(Readiness.IsReady);
    }
}

// The probe connector keeps its result in static fields, so these tests do not run beside each other.
[Collection("ReadinessProbeConnector")]
public class GridServiceConnectorLoaderReadinessTests
{
    private static string Probe =>
        typeof(ReadinessProbeConnector).Assembly.Location + ":" + nameof(ReadinessProbeConnector);

    private static IniConfigSource ConfigWith(params string[] connectors)
    {
        var config = new IniConfigSource();
        config.AddConfig("Startup").Set("ServiceConnectors", string.Join(",", connectors));
        return config;
    }

    private static (GridServiceConnectorLoader Loader, ServiceReadiness Readiness, BaseHttpServer Server) Build()
    {
        var server = new BaseHttpServer(9001);
        var readiness = new ServiceReadiness();
        ReadinessProbeConnector.Readiness = readiness;
        lock (ReadinessProbeConnector.ReadyWhileLoading)
            ReadinessProbeConnector.ReadyWhileLoading.Clear();
        var loader = new GridServiceConnectorLoader(
            NullLogger<GridServiceConnectorLoader>.Instance, new OneServer(server), readiness);
        return (loader, readiness, server);
    }

    [Fact]
    public void LoadConnectors_WhileEachConnectorLoads_ReportsNotReadyThenReadyAfterTheLast()
    {
        var (loader, readiness, server) = Build();

        loader.LoadConnectors(ConfigWith(Probe));

        Assert.Equal([false], ReadinessProbeConnector.ReadyWhileLoading);
        Assert.True(readiness.IsReady);
        Assert.Contains("/ready", server.GetSimpleStreamHandlerKeys());
    }

    [Fact]
    public void LoadConnectors_WhenOneOfTheConnectorsFailsToLoad_NeverReportsReady()
    {
        var (loader, readiness, _) = Build();

        loader.LoadConnectors(ConfigWith(Probe, "missing-connector.dll:NoSuchConnector"));

        Assert.False(readiness.IsReady);
    }

    [Fact]
    public void LoadConnectors_WithConnectorsOnAnotherPort_AnswersReadyOnThatPortToo()
    {
        var defaultServer = new BaseHttpServer(9003);
        var loginServer = new BaseHttpServer(9004);
        var readiness = new ServiceReadiness();
        ReadinessProbeConnector.Readiness = readiness;
        var loader = new GridServiceConnectorLoader(
            NullLogger<GridServiceConnectorLoader>.Instance,
            new TwoServers(defaultServer, 9004, loginServer), readiness);

        loader.LoadConnectors(ConfigWith(Probe, "9004/" + Probe));

        Assert.Contains("/ready", defaultServer.GetSimpleStreamHandlerKeys());
        Assert.Contains("/ready", loginServer.GetSimpleStreamHandlerKeys());
        Assert.True(readiness.IsReady);
    }

    [Fact]
    public void LoadConnectors_WithoutReadinessTracker_LoadsAsBefore()
    {
        var server = new BaseHttpServer(9002);
        var loader = new GridServiceConnectorLoader(
            NullLogger<GridServiceConnectorLoader>.Instance, new OneServer(server));
        ReadinessProbeConnector.Readiness = new ServiceReadiness();

        var connectors = loader.LoadConnectors(ConfigWith(Probe));

        Assert.Single(connectors);
        Assert.DoesNotContain("/ready", server.GetSimpleStreamHandlerKeys());
    }

    private sealed class TwoServers(IHttpServer defaultServer, uint port, IHttpServer other) : IMainServerAccessor
    {
        public IHttpServer DefaultServer => defaultServer;

        public IHttpServer GetHttpServer(uint p) => p == port ? other : defaultServer;

        public void Stop()
        {
        }
    }

    private sealed class OneServer(IHttpServer server) : IMainServerAccessor
    {
        public IHttpServer DefaultServer => server;

        public IHttpServer GetHttpServer(uint port) => server;

        public void Stop()
        {
        }
    }
}
