/*
 * Copyright (c) 2025, Tranquillity - OpenSimulator NGC
 * Utopia Skye LLC
 *
 * This Source Code Form is subject to the terms of the
 * Mozilla Public License, v. 2.0. If a copy of the MPL was not distributed
 * with this file, You can obtain one at http://mozilla.org/MPL/2.0/.
 */

using System.Collections;
using System.Net;
using Nini.Config;
using Nwc.XmlRpc;
using OpenMetaverse;
using OpenSim.Framework.Servers.HttpServer;
using OpenSim.Server.Handlers.Login;
using OpenSim.Services.Interfaces;
using Xunit;
using Assert = Xunit.Assert;

namespace OpenSim.Server.Handlers.Tests;

/// <summary>
/// A grid server can take logins on two ports, one with HTTP and one with HTTPS. The login level an administrator sets
/// has to hold for both, or a grid closed for maintenance stays open on the other port.
/// </summary>
public class LoginOnTwoPortsTests
{
    private static IConfigSource Settings()
    {
        IniConfigSource config = new();
        config.AddConfig("LoginService").Set("LocalServiceModule", "OpenSim.Server.Handlers.Tests.dll:LoginLevelKeeper");
        return config;
    }

    /// <summary>Sets the login level through a port, and gives the one that held before.</summary>
    private static int SetLevel(BaseHttpServer port, int level)
    {
        Hashtable request = new() { ["first"] = "Grid", ["last"] = "Admin", ["passwd"] = "x", ["level"] = level.ToString() };
        XmlRpcResponse response = port.GetXmlRPCHandler("set_login_level")(
            new XmlRpcRequest("set_login_level", new ArrayList { request }), new IPEndPoint(IPAddress.Loopback, 1));
        return (int)((Hashtable)response.Value)["before"]!;
    }

    private static BaseHttpServer Port(IConfigSource config)
    {
        BaseHttpServer server = new(9);     // never started: only its handlers are used
        _ = new LLLoginServiceInConnector(config, server, string.Empty);
        return server;
    }

    [Fact]
    public void TheLoginLevelHoldsForBothPorts()
    {
        IConfigSource config = Settings();
        BaseHttpServer http = Port(config), https = Port(config);

        Assert.Equal(0, SetLevel(http, 200));

        Assert.Equal(200, SetLevel(https, 0));
    }

    [Fact]
    public void ServersWithTheirOwnSettingsHaveTheirOwnLevel()
    {
        BaseHttpServer one = Port(Settings()), other = Port(Settings());

        SetLevel(one, 200);

        Assert.Equal(0, SetLevel(other, 100));
    }
}

/// <summary>Loaded by name, which needs a public type that is not nested.</summary>
public class LoginLevelKeeper : ILoginService
{
    private int m_level;

    public LoginLevelKeeper(IConfigSource config)
    {
    }

    public LoginResponse Login(string firstName, string lastName, string passwd, string startLocation, UUID scopeID,
        string clientVersion, string channel, string mac, string id0, IPEndPoint clientIP) => throw new NotSupportedException();

    public Hashtable SetLevel(string firstName, string lastName, string passwd, int level, IPEndPoint clientIP)
    {
        Hashtable answer = new() { ["before"] = m_level };
        m_level = level;
        return answer;
    }
}
