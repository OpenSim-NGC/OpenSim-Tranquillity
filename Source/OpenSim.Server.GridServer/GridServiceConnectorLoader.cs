/*
 * Copyright (c) 2025, Tranquillity - OpenSimulator NGC
 * Utopia Skye LLC
 *
 * This Source Code Form is subject to the terms of the
 * Mozilla Public License, v. 2.0. If a copy of the MPL was not distributed
 * with this file, You can obtain one at http://mozilla.org/MPL/2.0/.
 */

using Nini.Config;
using Microsoft.Extensions.Logging;
using OpenSim.Framework.Servers.HttpServer;
using OpenSim.Server.Base;
using OpenSim.Server.Base.Hosting;
using OpenSim.Server.Handlers.Base;

namespace OpenSim.Server.GridServer;

/// <summary>
/// Default <see cref="IServiceConnectorLoader"/> implementation that mirrors the
/// legacy GridServer connector activation logic.
/// </summary>
public sealed class GridServiceConnectorLoader : IServiceConnectorLoader
{
    private readonly ILogger<GridServiceConnectorLoader> _logger;
    private readonly IMainServerAccessor _mainServerAccessor;

    private readonly ServiceReadiness _readiness;

    public GridServiceConnectorLoader(
        ILogger<GridServiceConnectorLoader> logger,
        IMainServerAccessor mainServerAccessor,
        ServiceReadiness readiness = null)
    {
        _logger = logger;
        _mainServerAccessor = mainServerAccessor;
        _readiness = readiness;
    }

    /// <summary>
    /// Splits a connector entry of the form <c>[[configName@]port/]connector</c>. The text before the first
    /// <c>/</c> is a prefix only when its port part is a number; otherwise the whole entry is the connector,
    /// which lets a full Linux path be used as it stands. Port 0 means the default server.
    /// </summary>
    public static (string ConfigName, uint Port, string Connector) ParseEntry(string entry)
    {
        int slash = entry.IndexOf('/');
        if (slash > 0)
        {
            string prefix = entry[..slash];
            int at = prefix.LastIndexOf('@');

            if (uint.TryParse(prefix[(at + 1)..], out uint port))
                return (at < 0 ? string.Empty : prefix[..at], port, entry[(slash + 1)..]);
        }

        return (string.Empty, 0, entry);
    }

    /// <inheritdoc/>
    public IReadOnlyList<IServiceConnector> LoadConnectors(IConfigSource config)
    {
        ArgumentNullException.ThrowIfNull(config);

        var connectors = new List<IServiceConnector>();

        IConfig serverConfig = config.Configs["Startup"];
        if (serverConfig == null)
            throw new InvalidOperationException("Startup config section missing in .ini file");

        string connList = serverConfig.GetString("ServiceConnectors", string.Empty);

        IConfig servicesConfig = config.Configs["ServiceList"];
        if (servicesConfig != null)
        {
            List<string> servicesList = new();
            if (!string.IsNullOrEmpty(connList))
                servicesList.Add(connList);

            foreach (string k in servicesConfig.GetKeys())
            {
                string v = servicesConfig.GetString(k);
                if (!string.IsNullOrEmpty(v))
                    servicesList.Add(v);
            }

            connList = string.Join(",", servicesList.ToArray());
        }

        string[] conns = connList.Split(new char[] { ',', ' ', '\n', '\r', '\t' });

        // The HTTP listeners are already running, so a connector's own paths answer while later connectors
        // are still loading. /ready answers 503 until every configured connector has loaded and 200 after.
        // It is registered on every listener a connector is bound to, so an operator finds it on the same
        // port as /get_grid_info or any other connector path.
        if (_readiness != null)
        {
            var registered = new HashSet<IHttpServer>();
            void RegisterOn(IHttpServer s)
            {
                if (registered.Add(s))
                    _readiness.Register(s);
            }

            RegisterOn(_mainServerAccessor.DefaultServer);
            foreach (string c in conns)
            {
                uint listenerPort = ParseEntry(c).Port;
                if (listenerPort != 0)
                    RegisterOn(_mainServerAccessor.GetHttpServer(listenerPort));
            }

            _readiness.Expect(conns.Where(c => !string.IsNullOrEmpty(c)));
        }

        foreach (string c in conns)
        {
            if (string.IsNullOrEmpty(c))
                continue;

            (string configName, uint port, string conn) = ParseEntry(c);

            // The class name when one is given, else the whole name. Split as LoadPlugin splits it: a full Windows
            // path has a ':' of its own.
            string library = conn;
            ServerUtils.SplitPluginName(ref library, out string className);
            string friendlyName = className.Length > 0 ? className : conn;

            IHttpServer server;

            if (port != 0)
                server = _mainServerAccessor.GetHttpServer(port);
            else
                server = _mainServerAccessor.DefaultServer;

            if (friendlyName == "LLLoginServiceInConnector")
                server.AddSimpleStreamHandler(new IndexPHPHandler(server));

            _logger.LogInformation("[SERVER]: Loading {FriendlyName} on port {Port}", friendlyName, server.Port);

            object[] modargs = new object[] { config, server, configName };
            IServiceConnector connector = ServerUtils.LoadPlugin<IServiceConnector>(conn, modargs);

            if (connector == null)
            {
                modargs = new object[] { config, server };
                connector = ServerUtils.LoadPlugin<IServiceConnector>(conn, modargs);
            }

            if (connector != null)
            {
                connectors.Add(connector);
                _logger.LogInformation("[SERVER]: {FriendlyName} loaded successfully", friendlyName);
                _readiness?.MarkLoaded(c);
            }
            else
            {
                _logger.LogError("[SERVER]: Failed to load {Conn}", conn);
                _readiness?.MarkFailed(c);
            }
        }

        return connectors;
    }
}
