/*
 * Copyright (c) 2026 Legion Builds
 *
 * This Source Code Form is subject to the terms of the Mozilla Public
 * License, v. 2.0. If a copy of the MPL was not distributed with this
 * file, You can obtain one at https://mozilla.org/MPL/2.0/.
 */

using Microsoft.Extensions.Logging;
using Nini.Config;
using OpenMetaverse;
using OpenSim.Framework;
using OpenSim.Framework.TrustedHypergrid;
using Xunit;

namespace OpenSim.TrustedHypergrid.Tests;

/// <summary>
/// What the runtime logs about the grid key file: the absolute path on load, and a warning when a key is generated
/// while the registry already holds grids. The logger factory is process-wide; this assembly runs its classes one at
/// a time (AssemblyInfo.cs).
/// </summary>
public class KeyFileLogTests : IDisposable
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

    private sealed class FakeLookup : IGridTrustLookup
    {
        public bool Rows;
        public bool TryResolveByFingerprint(string keyFingerprint, out UUID gridId, out int tier)
        {
            gridId = UUID.Zero;
            tier = GridTrustContext.TierOpen;
            return false;
        }
        public bool HasRegisteredGrids() => Rows;
    }

    private readonly Capture m_capture = new();
    private readonly ILoggerFactory m_previous;
    private readonly string m_dir = Path.Combine(AppContext.BaseDirectory, "keyfile-" + Guid.NewGuid().ToString("N"));

    public KeyFileLogTests()
    {
        m_previous = LoggerProvider.LoggerFactory;
        LoggerProvider.LoggerFactory = m_capture;
        Directory.CreateDirectory(m_dir);
    }

    public void Dispose()
    {
        LoggerProvider.LoggerFactory = m_previous;
        try { Directory.Delete(m_dir, true); } catch { /* best effort */ }
    }

    private IConfigSource Config(string keyFile)
    {
        IniConfigSource cfg = new();
        IConfig c = cfg.AddConfig(TrustedHypergridRuntime.ConfigSection);
        c.Set("Enabled", "true");
        c.Set("PrivateKeyFile", keyFile);
        return cfg;
    }

    private List<(LogLevel Level, string Text)> Lines(string contains)
    {
        lock (m_capture.Lines) return m_capture.Lines.Where(l => l.Text.Contains(contains)).ToList();
    }

    [Fact]
    public void Generating_WhileTheRegistryHoldsRows_WarnsOnceWithTheAbsolutePath()
    {
        string key = Path.Combine(m_dir, "key.ini");

        TrustedHypergridRuntime.FromConfig(Config(key), new FakeLookup { Rows = true });

        var warnings = Lines("new key").Where(l => l.Level == LogLevel.Warning).ToList();
        Assert.Single(warnings);
        Assert.Contains(Path.GetFullPath(key), warnings[0].Text);
        Assert.Contains("existing trust relationships", warnings[0].Text);
    }

    [Fact]
    public void Generating_WithAnEmptyRegistry_DoesNotWarn()
    {
        string key = Path.Combine(m_dir, "key.ini");

        TrustedHypergridRuntime.FromConfig(Config(key), new FakeLookup { Rows = false });

        Assert.Empty(Lines("new key"));
    }

    [Fact]
    public void Loading_WhileTheRegistryHoldsRows_DoesNotWarn()
    {
        string key = Path.Combine(m_dir, "key.ini");
        GridKeypair.Generate().Save(key);

        TrustedHypergridRuntime.FromConfig(Config(key), new FakeLookup { Rows = true });

        Assert.Empty(Lines("new key"));
    }

    [Fact]
    public void Loading_LogsTheAbsolutePathOfTheKeyFile()
    {
        string key = Path.Combine(m_dir, "..", Path.GetFileName(m_dir), "key.ini");   // not already in canonical form
        GridKeypair.Generate().Save(key);

        TrustedHypergridRuntime.FromConfig(Config(key), null);

        var loaded = Lines("loaded grid identity");
        Assert.Single(loaded);
        Assert.Contains(Path.GetFullPath(key), loaded[0].Text);
    }
}
