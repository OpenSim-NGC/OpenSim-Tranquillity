/*
 * Copyright (c) 2025, Tranquillity - OpenSimulator NGC
 * Utopia Skye LLC
 *
 * This Source Code Form is subject to the terms of the
 * Mozilla Public License, v. 2.0. If a copy of the MPL was not distributed
 * with this file, You can obtain one at http://mozilla.org/MPL/2.0/.
 */

using System.Net;
using System.Reflection;
using Nini.Config;
using Microsoft.Extensions.Logging;
using OpenSim.Framework;
using OpenSim.Framework.Servers;
using OpenSim.Framework.Servers.HttpServer;

namespace OpenSim.Server.GridServer;

/// <summary>
/// Default <see cref="IGridHttpServerFactory"/> implementation. Contains the
/// listener-creation logic that previously lived inline in
/// <c>HttpServerBase.ReadConfig</c>/<c>Initialise</c>; the behaviour is preserved
/// and merely composed out of the inheritance chain. Configuration errors are
/// surfaced as exceptions instead of calling <c>Environment.Exit</c>.
/// </summary>
public sealed class GridHttpServerFactory : IGridHttpServerFactory
{
    private readonly ILogger<GridHttpServerFactory> _logger;

    public GridHttpServerFactory(ILogger<GridHttpServerFactory> logger)
    {
        _logger = logger;
    }

    /// <inheritdoc/>
    public void CreateAndStart(IConfigSource config, ICommandConsole console)
    {
        ArgumentNullException.ThrowIfNull(config);

        IConfig networkConfig = config.Configs["Network"];

        if (networkConfig == null)
            throw new InvalidOperationException("Section [Network] not found, server can't start");

        uint port = (uint)networkConfig.GetInt("port", 0);

        if (port == 0)
            throw new InvalidOperationException("No 'port' entry found in [Network].  Server can't start");

        bool ssl_main = networkConfig.GetBoolean("https_main", false);
        bool ssl_listener = networkConfig.GetBoolean("https_listener", false);
        bool ssl_external = networkConfig.GetBoolean("https_external", false);

        uint consolePort = (uint)networkConfig.GetInt("ConsolePort", 0);

        // [Network] bind_ip_address: every listener below, and the servers services open later through
        // MainServer.GetHttpServer (ConsolePort, a connector's own port), bind to it.
        IPAddress listenAddress = NetworkServersInfo.ParseBindAddress(networkConfig.GetString("bind_ip_address", string.Empty));
        MainServer.Instance.DefaultListenIPAddress = listenAddress;

        // With a certificate, the HTTP ports take HTTPS as well: the one below, and those opened later
        MainServer.Instance.CertificateForHttpPorts = networkConfig.GetString("cert_path", string.Empty).Length > 0 ? CertificateFiles(networkConfig) : null;

        BaseHttpServer httpServer;

        //
        // Make the base server according to the port, etc.
        // Then, check for https settings and add a server to MainServer.
        //
        if (!ssl_main)
        {
            httpServer = new BaseHttpServer(port);
            httpServer.AcceptHttpsToo(MainServer.Instance.CertificateForHttpPorts);
        }
        else
        {
            httpServer = new BaseHttpServer(port, ssl_main, CertificateFiles(networkConfig));
        }
        httpServer.ListenIPAddress = listenAddress;

        MainServer.Instance.AddHttpServer(httpServer);

        // If https_listener = true, then add an ssl listener on the https_port...
        if (ssl_listener == true)
        {
            uint https_port = (uint)networkConfig.GetInt("https_port", 0);
            if (https_port == 0)
                throw new InvalidOperationException("https_listener is on but no 'https_port' is set in [Network].  Server can't start");

            _logger.LogWarning("[SSL]: External flag is {SslExternal}", ssl_external);
            if (!ssl_external)
            {
                MainServer.Instance.AddHttpServer(new BaseHttpServer(https_port, ssl_listener, CertificateFiles(networkConfig)) { ListenIPAddress = listenAddress });
            }
            else
            {
                _logger.LogWarning("[SSL]: SSL port is active but no SSL is used because external SSL was requested.");
                MainServer.Instance.AddHttpServer(new BaseHttpServer(https_port) { ListenIPAddress = listenAddress });
            }
        }

        // Start every registered server and wire up the console.
        foreach (BaseHttpServer s in MainServer.Instance.Servers.Values)
            s.Start();

        MainServer.Instance.RegisterHttpConsoleCommands(console);

        MethodInfo mi = console.GetType().GetMethod(
            "SetServer", BindingFlags.Public | BindingFlags.Instance, null, new Type[] { typeof(BaseHttpServer) }, null);

        if (mi != null)
        {
            if (consolePort == 0)
                mi.Invoke(console, new object[] { MainServer.Instance.DefaultServer });
            else
                mi.Invoke(console, new object[] { MainServer.Instance.GetHttpServer(consolePort) });
        }
    }

    private static HttpsCertificateFiles CertificateFiles(IConfig networkConfig)
    {
        string path = networkConfig.GetString("cert_path", string.Empty);
        if (path.Length == 0)
            throw new InvalidOperationException("Path to X509 certificate is missing, server can't start.");

        return new HttpsCertificateFiles(path, networkConfig.GetString("cert_key_path", string.Empty), networkConfig.GetString("cert_pass", string.Empty));
    }
}
