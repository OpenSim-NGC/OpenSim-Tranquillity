/* Copyright (c) 2026 Legion Builds
 *
 * This Source Code Form is subject to the terms of the Mozilla Public
 * License, v. 2.0. If a copy of the MPL was not distributed with this
 * file, You can obtain one at https://mozilla.org/MPL/2.0/.
 */

using System.Reflection;
using Microsoft.Extensions.Logging;
using Nini.Config;
using OpenSim.Framework;
using OpenSim.Framework.ServiceAuth;
using OpenSim.Framework.Servers.HttpServer;
using OpenSim.Framework.TrustedHypergrid;
using OpenSim.Server.Handlers.Base;

namespace OpenSim.Server.Handlers.Hypergrid;

/// <summary>
/// Lets a region server on the grid's private network ask this grid to sign its outbound get_region with the grid key, so the
/// key stays with Robust. Off unless <c>[TrustedHypergrid] RegionSigning = true</c>, and even then it registers only on the
/// private port and only with <c>AuthType = BasicHttpAuthentication</c> in its own section; otherwise it logs one warning
/// naming what is missing and registers nothing.
/// </summary>
public class RegionSigningServiceConnector : ServiceConnector
{
    private static readonly ILogger m_log = LoggerProvider.CreateLogger(MethodBase.GetCurrentMethod().DeclaringType);

    public const string DefaultSection = "RegionSigningService";

    public RegionSigningServiceConnector(IConfigSource config, IHttpServer server, string configName)
        : base(config, server, configName)
    {
        string section = string.IsNullOrEmpty(configName) ? DefaultSection : configName;

        IConfig trust = config.Configs[TrustedHypergridRuntime.ConfigSection];
        if (trust == null || !trust.GetBoolean("RegionSigning", false))
            return;

        string authType = config.Configs[section]?.GetString("AuthType", string.Empty) ?? string.Empty;
        if (authType != "BasicHttpAuthentication")
        {
            m_log.LogWarning("[TRUSTED HG]: region signing is not registered: [{0}] AuthType must be BasicHttpAuthentication (it is \"{1}\")", section, authType);
            return;
        }

        string user = Util.GetConfigVarFromSections<string>(config, "HttpAuthUsername", new[] { "Network", section }, string.Empty);
        string pass = Util.GetConfigVarFromSections<string>(config, "HttpAuthPassword", new[] { "Network", section }, string.Empty);
        if (string.IsNullOrEmpty(user) || string.IsNullOrEmpty(pass))
        {
            m_log.LogWarning("[TRUSTED HG]: region signing is not registered: [{0}] needs HttpAuthUsername and HttpAuthPassword (with AuthType = BasicHttpAuthentication)", section);
            return;
        }

        string privatePort = config.Configs["Const"]?.GetString("PrivatePort", string.Empty) ?? string.Empty;
        if (!uint.TryParse(privatePort, out uint port) || port != server.Port)
        {
            m_log.LogWarning("[TRUSTED HG]: region signing is not registered: it must be listed on the private port ([Const] PrivatePort is \"{0}\", this service is on {1})", privatePort, server.Port);
            return;
        }

        IServiceAuth auth = ServiceAuth.Create(config, section);
        server.AddStreamHandler(new RegionSigningHandler(auth, () =>
        {
            TrustedHypergridRuntime rt = TrustedHypergridHooks.Runtime;
            return rt != null && rt.Enabled ? rt.Signer : null;
        }));
        m_log.LogInformation("[TRUSTED HG]: region signing service registered on private port {0}", port);
    }
}
