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
/// <c>[Network] AuthType = TrustedGridAuthentication</c> arms the gatekeeper as it always has. [Network] holds a
/// single AuthType, so services with no AuthType of their own run without HTTP authentication; one startup warning
/// names them and points to <c>[GatekeeperService]</c> as the place to set the value. A service with its own
/// AuthType keeps it.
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
        cfg.AddConfig("GridInfoService");          // no AuthType of its own
        cfg.AddConfig("GatekeeperService");
        return cfg;
    }

    private static List<IServiceAuth> Authenticators(IServiceAuth auth)
        => auth == null ? new List<IServiceAuth>() : ((CompoundAuthentication)auth).GetAuthentors();

    private List<(LogLevel Level, string Text)> NetworkLines()
    {
        lock (m_capture.Lines)
            return m_capture.Lines.Where(l => l.Text.Contains("[Network]")).ToList();
    }

    [Fact]
    public void NetworkTrustedGrid_ArmsTheGatekeeper()
    {
        Assert.True(TrustedGridAuthentication.IsConfigured(BasicBehindNetworkTrustedGrid(), "GatekeeperService"));
    }

    [Fact]
    public void GatekeeperSectionTrustedGrid_ArmsTheGatekeeper_AndOtherSectionsWithoutItAreNot()
    {
        IniConfigSource cfg = new IniConfigSource();
        cfg.AddConfig("GatekeeperService").Set("AuthType", "TrustedGridAuthentication");
        cfg.AddConfig("AssetService");

        Assert.True(TrustedGridAuthentication.IsConfigured(cfg, "GatekeeperService"));
        Assert.False(TrustedGridAuthentication.IsConfigured(cfg, "AssetService"));
    }

    [Fact]
    public void ServiceWithItsOwnBasic_KeepsBasic_UnderNetworkTrustedGrid()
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
    public void ServiceWithoutItsOwnAuthType_RunsWithoutHttpAuthentication_UnderNetworkTrustedGrid()
    {
        IConfigSource cfg = BasicBehindNetworkTrustedGrid();

        List<IServiceAuth> chain = Authenticators(ServiceAuth.Create(cfg, "MapImageService"));
        Assert.DoesNotContain(chain, a => a is BasicHttpAuthentication);
    }

    [Fact]
    public void NetworkTrustedGrid_LogsExactlyOneWarning_NamingTheServicesWithoutAnAuthType()
    {
        IConfigSource cfg = BasicBehindNetworkTrustedGrid();

        foreach (string section in BasicSections)
            ServiceAuth.Create(cfg, section);
        ServiceAuth.Create(cfg, "MapImageService");

        List<(LogLevel Level, string Text)> lines = NetworkLines();
        Assert.Single(lines);
        Assert.Equal(LogLevel.Warning, lines[0].Level);
        Assert.Contains("MapImageService", lines[0].Text);
        Assert.Contains("GridInfoService", lines[0].Text);
        Assert.Contains("[GatekeeperService]", lines[0].Text);
        foreach (string withOwn in BasicSections)
            Assert.DoesNotContain(withOwn, lines[0].Text);
    }

    [Fact]
    public void NetworkTrustedGrid_NoServiceWithoutAnAuthType_LogsNoWarning()
    {
        IniConfigSource cfg = new IniConfigSource();
        cfg.AddConfig("Network").Set("AuthType", "TrustedGridAuthentication");
        cfg.AddConfig("AssetService").Set("AuthType", "BasicHttpAuthentication");
        cfg.AddConfig("GatekeeperService");

        ServiceAuth.Create(cfg, "AssetService");

        Assert.Empty(NetworkLines());
    }

    [Fact]
    public void GatekeeperSectionTrustedGrid_LogsNoWarning()
    {
        IniConfigSource cfg = new IniConfigSource();
        cfg.AddConfig("GatekeeperService").Set("AuthType", "TrustedGridAuthentication");
        cfg.AddConfig("Network").Set("AuthType", "BasicHttpAuthentication");

        ServiceAuth.Create(cfg, "AssetService");

        Assert.Empty(NetworkLines());
    }
}
