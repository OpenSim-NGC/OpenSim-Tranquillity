/*
 * Copyright (c) 2026 Legion Builds
 *
 * This Source Code Form is subject to the terms of the
 * Mozilla Public License, v. 2.0. If a copy of the MPL was not distributed
 * with this file, You can obtain one at http://mozilla.org/MPL/2.0/.
 */

using System.Net;
using System.Text;
using OpenSim.Server.Base;
using OpenSim.Tests.Common;
using Xunit;

namespace OpenSim.Server.Base.Tests.Hosting;

public class ServiceReadinessTests
{
    private static readonly string[] Connectors = ["Assets", "Inventory", "UserAccounts"];

    private static (int Status, string Body) Ask(ServiceReadiness readiness)
    {
        var response = new TestOSHttpResponse();
        readiness.HandleRequest(null!, response);
        return (response.StatusCode, Encoding.UTF8.GetString(response.RawBuffer));
    }

    [Fact]
    public void Status_BeforeConnectorsAreDeclared_IsNotReady()
    {
        var readiness = new ServiceReadiness();

        var (status, body) = Ask(readiness);

        Assert.Equal((int)HttpStatusCode.ServiceUnavailable, status);
        Assert.Equal("not ready", body);
    }

    [Fact]
    public void Status_WhileSomeConnectorsAreStillLoading_IsNotReady()
    {
        var readiness = new ServiceReadiness();
        readiness.Expect(Connectors);
        readiness.MarkLoaded("Assets");
        readiness.MarkLoaded("Inventory");

        var (status, _) = Ask(readiness);

        Assert.Equal((int)HttpStatusCode.ServiceUnavailable, status);
        Assert.False(readiness.IsReady);
    }

    [Fact]
    public void Status_AfterTheLastConnectorLoads_IsReady()
    {
        var readiness = new ServiceReadiness();
        readiness.Expect(Connectors);
        readiness.MarkLoaded("Assets");
        readiness.MarkLoaded("Inventory");
        Assert.Equal((int)HttpStatusCode.ServiceUnavailable, Ask(readiness).Status);

        readiness.MarkLoaded("UserAccounts");

        var (status, body) = Ask(readiness);
        Assert.Equal((int)HttpStatusCode.OK, status);
        Assert.Equal("ready", body);
    }

    [Fact]
    public void Status_WhenAConnectorFailedToLoad_IsNeverReady()
    {
        var readiness = new ServiceReadiness();
        readiness.Expect(Connectors);
        readiness.MarkLoaded("Assets");
        readiness.MarkFailed("Inventory");
        readiness.MarkLoaded("UserAccounts");

        Assert.Equal((int)HttpStatusCode.ServiceUnavailable, Ask(readiness).Status);
        Assert.False(readiness.IsReady);
    }

    [Fact]
    public void Status_WhenAFailedConnectorLoadsLater_StaysNotReady()
    {
        var readiness = new ServiceReadiness();
        readiness.Expect(Connectors);
        readiness.MarkFailed("Inventory");
        readiness.MarkLoaded("Assets");
        readiness.MarkLoaded("Inventory");
        readiness.MarkLoaded("UserAccounts");

        Assert.False(readiness.IsReady);
    }

    [Fact]
    public void ReadyLog_WhenEveryConnectorLoads_IsWrittenOnceAndOnlyThen()
    {
        var lines = new List<string>();
        var readiness = new ServiceReadiness(lines.Add);
        readiness.Expect(Connectors);
        readiness.MarkLoaded("Assets");
        readiness.MarkLoaded("Inventory");
        Assert.Empty(lines);

        readiness.MarkLoaded("UserAccounts");
        readiness.MarkLoaded("UserAccounts");

        Assert.Single(lines);
        Assert.Contains("3", lines[0]);
    }

    [Fact]
    public void ReadyLog_WhenAConnectorFailed_IsNeverWritten()
    {
        var lines = new List<string>();
        var readiness = new ServiceReadiness(lines.Add);
        readiness.Expect(Connectors);
        readiness.MarkLoaded("Assets");
        readiness.MarkFailed("Inventory");
        readiness.MarkLoaded("UserAccounts");

        Assert.Empty(lines);
    }

    [Fact]
    public void Status_WithNoConnectorsConfigured_IsReadyOnceDeclared()
    {
        var readiness = new ServiceReadiness();
        Assert.False(readiness.IsReady);

        readiness.Expect([]);

        Assert.True(readiness.IsReady);
    }

    [Fact]
    public void Status_WhenConnectorsLoadBeforeTheyAreDeclared_IsReadyOnlyAfterDeclaration()
    {
        var readiness = new ServiceReadiness();
        readiness.MarkLoaded("Assets");
        Assert.False(readiness.IsReady);

        readiness.Expect(["Assets"]);

        Assert.True(readiness.IsReady);
    }
}
