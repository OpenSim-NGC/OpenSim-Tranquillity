/* Copyright (c) 2026 Legion Builds
 *
 * This Source Code Form is subject to the terms of the Mozilla Public
 * License, v. 2.0. If a copy of the MPL was not distributed with this
 * file, You can obtain one at https://mozilla.org/MPL/2.0/.
 */

using Nini.Config;
using Nwc.XmlRpc;
using OpenSim.Framework.Servers.HttpServer;
using OpenSim.Server.Handlers.Grid;
using System.Collections;
using Xunit;

namespace OpenSim.Server.Handlers.Tests;

/// <summary>
/// A configuration with no [GridInfoService] section: grid info is served from guessed defaults.
/// </summary>
public class GridInfoMissingSectionTests
{
    private static IConfigSource Config()
    {
        IniConfigSource config = new();
        config.AddConfig("GridService");
        config.AddConfig("Network").Set("http_listener_port", "8002");
        return config;
    }

    [Fact]
    public void ConnectorStartsAndRegistersItsHandlers()
    {
        BaseHttpServer server = new(0);

        Exception? error = Record.Exception(() => new GridInfoServerInConnector(Config(), server, "GridInfoService"));

        Assert.Null(error);
        Assert.Contains("/get_grid_info", server.GetSimpleStreamHandlerKeys());
        Assert.Contains("/json_grid_info", server.GetSimpleStreamHandlerKeys());
        Assert.Contains("/get_grid_stats", server.GetSimpleStreamHandlerKeys());
        Assert.Contains("get_grid_info", server.GetXmlRpcHandlerKeys());
    }

    [Fact]
    public void ConnectorStartsWithNoGridServiceSection()
    {
        IniConfigSource config = new();
        config.AddConfig("GridInfoService").Set("login", "http://example.org:8002/");
        BaseHttpServer server = new(0);

        Exception? error = Record.Exception(() => new GridInfoServerInConnector(config, server, "GridInfoService"));

        Assert.Null(error);
        Assert.Contains("/get_grid_info", server.GetSimpleStreamHandlerKeys());
    }

    [Fact]
    public void GridInfoGuessesTheLoginAddressFromTheListenerPort()
    {
        GridInfoHandlers? handlers = null;

        Exception? error = Record.Exception(() => handlers = new GridInfoHandlers(Config()));

        Assert.Null(error);
        XmlRpcResponse response = handlers!.XmlRpcGridInfoMethod(new XmlRpcRequest(), null!);
        Hashtable data = (Hashtable)response.Value;
        Assert.Equal("http://127.0.0.1:8002/", data["login"]);
    }
}
