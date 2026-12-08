/*
 * Copyright (c) 2026 Legion Builds
 *
 * This Source Code Form is subject to the terms of the
 * Mozilla Public License, v. 2.0. If a copy of the MPL was not distributed
 * with this file, You can obtain one at http://mozilla.org/MPL/2.0/.
 */

using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.Extensions.Logging;
using Nini.Config;
using OpenSim.Framework;
using OpenSim.Framework.ServiceAuth;
using Xunit;

namespace OpenSim.TrustedHypergrid.Tests;

/// <summary>
/// <c>AuthType = TrustedGridAuthentication</c> is honoured only from <c>[GatekeeperService]</c>. Set under
/// <c>[Network]</c> it must not displace the Basic HTTP auth other services are configured with; it is ignored
/// and one warning names the right section.
/// </summary>
public class AuthTypeScopeTests : IDisposable
{
    private sealed class Capture : ILoggerFactory
    {
        public readonly List<(LogLevel Level, string Text)> Lines = new();
        public ILogger CreateLogger(string category) => new L(this);
        public void AddProvider(ILoggerProvider provider) { }
        public void Dispose() { }

        private sealed class L : ILogger
        {
            private readonly Capture m_c;
            public L(Capture c) => m_c = c;
            public IDisposable BeginScope<TState>(TState state) where TState : notnull => null;
            public bool IsEnabled(LogLevel logLevel) => true;
            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception exception,
                Func<TState, Exception, string> formatter)
            { lock (m_c.Lines) m_c.Lines.Add((logLevel, formatter(state, exception))); }
        }
    }

    private static readonly string[] BasicSections =
        { "AssetService", "InventoryService", "GridService", "UserAccountService", "PresenceService" };

    private readonly Capture m_capture = new();
    private readonly ILoggerFactory m_previous;

    public AuthTypeScopeTests()
    {
        m_previous = LoggerProvider.LoggerFactory;
        LoggerProvider.LoggerFactory = m_capture;
        TrustedGridAuthentication.ResetWarningForTesting();
    }

    public void Dispose()
    {
        LoggerProvider.LoggerFactory = m_previous;
        TrustedGridAuthentication.ResetWarningForTesting();
    }

    private static IConfigSource BasicBehindNetworkTrustedGrid()
    {
        IniConfigSource cfg = new IniConfigSource();
        IConfig net = cfg.AddConfig("Network");
        net.Set("AuthType", "TrustedGridAuthentication");
        net.Set("HttpAuthUsername", "svc");
        net.Set("HttpAuthPassword", "example-secret");
        foreach (string s in BasicSections)
            cfg.AddConfig(s).Set("AuthType", "BasicHttpAuthentication");
        cfg.AddConfig("MapImageService");          // no AuthType of its own
        cfg.AddConfig("GatekeeperService");
        return cfg;
    }

    private static List<IServiceAuth> Authenticators(IServiceAuth auth)
        => auth == null ? new List<IServiceAuth>() : ((CompoundAuthentication)auth).GetAuthentors();

    [Fact]
    public void NetworkTrustedGrid_EveryBasicService_StillGetsBasic_AndNoTrustedGridAuthenticator()
    {
        IConfigSource cfg = BasicBehindNetworkTrustedGrid();

        foreach (string section in BasicSections)
        {
            List<IServiceAuth> chain = Authenticators(ServiceAuth.Create(cfg, section));
            Assert.Contains(chain, a => a is BasicHttpAuthentication);
            Assert.DoesNotContain(chain, a => a is TrustedGridAuthentication);
        }
    }

    [Fact]
    public void NetworkTrustedGrid_ServiceWithoutOwnAuthType_GetsNoTrustedGridAuthenticator()
    {
        IConfigSource cfg = BasicBehindNetworkTrustedGrid();

        Assert.DoesNotContain(Authenticators(ServiceAuth.Create(cfg, "MapImageService")), a => a is TrustedGridAuthentication);
    }

    [Fact]
    public void NetworkTrustedGrid_IsNotConfiguredForTheGatekeeper()
    {
        Assert.False(TrustedGridAuthentication.IsConfigured(BasicBehindNetworkTrustedGrid(), "GatekeeperService"));
    }

    [Fact]
    public void GatekeeperSectionTrustedGrid_IsHonoured_OtherSectionsAreNot()
    {
        IniConfigSource cfg = new IniConfigSource();
        cfg.AddConfig("GatekeeperService").Set("AuthType", "TrustedGridAuthentication");
        cfg.AddConfig("AssetService").Set("AuthType", "TrustedGridAuthentication");

        Assert.True(TrustedGridAuthentication.IsConfigured(cfg, "GatekeeperService"));
        Assert.False(TrustedGridAuthentication.IsConfigured(cfg, "AssetService"));
        Assert.DoesNotContain(Authenticators(ServiceAuth.Create(cfg, "AssetService")), a => a is TrustedGridAuthentication);
    }

    [Fact]
    public void NetworkTrustedGrid_LogsExactlyOneWarning_NamingGatekeeperService()
    {
        IConfigSource cfg = BasicBehindNetworkTrustedGrid();

        foreach (string section in BasicSections)
            ServiceAuth.Create(cfg, section);
        ServiceAuth.Create(cfg, "MapImageService");

        List<(LogLevel Level, string Text)> lines;
        lock (m_capture.Lines)
            lines = m_capture.Lines.Where(l => l.Text.Contains("[Network]")).ToList();
        Assert.Single(lines);
        Assert.Equal(LogLevel.Warning, lines[0].Level);
        Assert.Contains("[GatekeeperService]", lines[0].Text);
    }

    [Fact]
    public void GatekeeperSectionTrustedGrid_LogsNoWarning()
    {
        IniConfigSource cfg = new IniConfigSource();
        cfg.AddConfig("GatekeeperService").Set("AuthType", "TrustedGridAuthentication");
        cfg.AddConfig("Network").Set("AuthType", "BasicHttpAuthentication");

        ServiceAuth.Create(cfg, "AssetService");

        lock (m_capture.Lines)
            Assert.DoesNotContain(m_capture.Lines, l => l.Text.Contains("[Network]"));
    }
}
