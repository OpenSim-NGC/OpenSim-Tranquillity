/*
 * Copyright (c) 2026 OpenSim contributors
 *
 * This Source Code Form is subject to the terms of the
 * Mozilla Public License, v. 2.0. If a copy of the MPL was not distributed
 * with this file, You can obtain one at http://mozilla.org/MPL/2.0/.
 */

using Nini.Config;
using OpenSim.ApplicationPlugins.RemoteController;
using OpenSim.Framework.Servers;
using OpenSim.Framework.Servers.HttpServer;
using OpenSim.Region.Framework.Interfaces;
using OpenSim.Tests.Common;

namespace OpenSim.Server.Handlers.Tests;

/// <summary>
/// [RemoteAdmin] enabled_methods = admin_region_query|admin_shutdown| admin_broadcast (a space after a bar), or a
/// name that is not a method, stopped the region server at start with "FATAL ... KeyNotFoundException: The given key
/// ' admin_broadcast' was not present".
/// </summary>
public sealed class RemoteAdminEnabledMethodsTests
{
    private static List<string> Initialise(string enabledMethods)
    {
        // An HTTP server that is never started: the plugin only registers its handlers on it.
        uint port = (uint)Random.Shared.Next(40000, 60000);
        while (MainServer.Instance.ContainsHttpServer(port))
            port++;
        BaseHttpServer server = new(port);
        MainServer.Instance.AddHttpServer(server);
        try
        {
            IniConfigSource config = new();
            IConfig remoteAdmin = config.AddConfig("RemoteAdmin");
            remoteAdmin.Set("enabled", "true");
            remoteAdmin.Set("port", port.ToString());
            remoteAdmin.Set("access_password", "not-used-here");
            remoteAdmin.Set("enabled_methods", enabledMethods);
            IOpenSimBase application = StubProxy.Create<IOpenSimBase>((m, a) => m.Name switch
            {
                nameof(IOpenSimBase.GetVersionText) => (true, "test"),
                "get_ConfigSource" => (true, config),
                _ => (false, null),
            });

            new RemoteAdminPlugin().Initialise(application);

            return server.GetXmlRpcHandlerKeys();
        }
        finally
        {
            MainServer.Instance.RemoveHttpServer(port);
        }
    }

    [Xunit.Fact]
    public void Initialise_SpacesAroundNames_EnablesEachMethod()
    {
        List<string> enabled = Initialise("admin_region_query|admin_shutdown| admin_broadcast |admin_get_agents ");

        Xunit.Assert.Contains("admin_region_query", enabled);
        Xunit.Assert.Contains("admin_shutdown", enabled);
        Xunit.Assert.Contains("admin_broadcast", enabled);
        Xunit.Assert.Contains("admin_get_agents", enabled);
        Xunit.Assert.DoesNotContain("admin_create_user", enabled);
    }

    [Xunit.Fact]
    public void Initialise_NameThatIsNotAMethod_IsSkippedAndTheRestEnabled()
    {
        List<string> enabled = Initialise("admin_region_query|admin_no_such_method||admin_shutdown");

        Xunit.Assert.Contains("admin_region_query", enabled);
        Xunit.Assert.Contains("admin_shutdown", enabled);
        Xunit.Assert.DoesNotContain("admin_no_such_method", enabled);
        Xunit.Assert.DoesNotContain("", enabled);
    }

    [Xunit.Fact]
    public void Initialise_AllWithSpaces_EnablesEveryMethod()
    {
        List<string> enabled = Initialise(" all ");

        Xunit.Assert.Contains("admin_region_query", enabled);
        Xunit.Assert.Contains("admin_create_user", enabled);
        Xunit.Assert.Contains("admin_save_oar", enabled);
    }
}
