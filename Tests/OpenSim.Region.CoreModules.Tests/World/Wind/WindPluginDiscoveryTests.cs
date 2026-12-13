/*
 * Copyright (c) 2026 Legion Builds
 *
 * This Source Code Form is subject to the terms of the
 * Mozilla Public License, v. 2.0. If a copy of the MPL was not distributed
 * with this file, You can obtain one at http://mozilla.org/MPL/2.0/.
 */

using System.Runtime.Loader;
using Microsoft.Extensions.Logging;
using Nini.Config;
using OpenMetaverse;
using OpenSim.Framework;
using OpenSim.Region.CoreModules.World.Wind;
using OpenSim.Region.Framework.Scenes;
using OpenSim.Tests.Common;
using Xunit;

namespace OpenSim.Region.CoreModules.Tests.World.Wind;

/// <summary>
/// The wind plugin types are found once per process: a scan loads every probed DLL into a load context of its own,
/// and those are never freed. Each region still gets plugin instances of its own, with its own wind state.
/// </summary>
// The log capture swaps the process's logger factory and the load context count is process-wide; this assembly runs
// its tests one at a time (AssemblyInfo.cs), so no collection is needed.
public class WindPluginDiscoveryTests : OpenSimTestCase
{
    private readonly ILoggerFactory m_previousFactory = LoggerProvider.LoggerFactory;
    private readonly Capture m_capture = new Capture();

    public WindPluginDiscoveryTests()
    {
        LoggerProvider.LoggerFactory = m_capture;
    }

    public override void Dispose()
    {
        LoggerProvider.LoggerFactory = m_previousFactory;
        base.Dispose();
    }

    private sealed class Capture : ILoggerFactory
    {
        private readonly List<(LogLevel Level, string Text)> m_lines = new();

        public ILogger CreateLogger(string category) => new L(this);
        public void AddProvider(ILoggerProvider provider) { }
        public void Dispose() { }

        public int Count(LogLevel level, string start)
        {
            lock (m_lines) return m_lines.Count(l => l.Level == level && l.Text.StartsWith(start, StringComparison.Ordinal));
        }

        private sealed class L : ILogger
        {
            private readonly Capture m_c;
            public L(Capture c) => m_c = c;
            public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
            public bool IsEnabled(LogLevel logLevel) => true;
            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
            {
                lock (m_c.m_lines) m_c.m_lines.Add((logLevel, formatter(state, exception)));
            }
        }
    }

    private static (WindModule Module, TestScene Scene) NewRegion(string plugin = "SimpleRandomWind")
    {
        TestScene scene = new SceneHelpers().SetupScene("Wind discovery test region", UUID.Random(), 1000, 1000, 256, 256, new IniConfigSource());
        scene.RegionInfo.RegionSettings.WaterHeight = 0f;
        IniConfigSource config = new IniConfigSource();
        config.AddConfig("Wind").Set("wind_plugin", plugin);
        var module = new WindModule();
        module.Initialise(config);
        module.AddRegion(scene);
        return (module, scene);
    }

    [Fact]
    public void FurtherRegionsLoadNoAssembliesAgain()
    {
        NewRegion();
        int contexts = AssemblyLoadContext.All.Count();

        NewRegion();
        NewRegion();
        NewRegion();

        Assert.Equal(contexts, AssemblyLoadContext.All.Count());
    }

    [Fact]
    public void ThePluginFolderIsScannedAtMostOnceForManyRegions()
    {
        for (int i = 0; i < 4; i++)
            NewRegion();

        Assert.InRange(m_capture.Count(LogLevel.Information, "[PLUGINS]: Discovery summary [/OpenSim/WindModule]"), 0, 1);
    }

    [Fact]
    public void EveryRegionStillReportsThePluginsItHas()
    {
        NewRegion();
        int found = m_capture.Count(LogLevel.Information, "[WIND] Found Plugin:");

        NewRegion();

        Assert.True(found >= 3, $"found {found} plugins");
        Assert.Equal(2 * found, m_capture.Count(LogLevel.Information, "[WIND] Found Plugin:"));
        Assert.Equal(2, m_capture.Count(LogLevel.Information, "[WIND] Discovery summary path=/OpenSim/WindModule"));
    }

    [Fact]
    public void EachRegionHasItsOwnPluginInstance()
    {
        (WindModule first, _) = NewRegion();
        (WindModule second, _) = NewRegion();
        float untouched = second.WindParamGet("SimpleRandomWind", "strength");

        first.WindParamSet("SimpleRandomWind", "strength", untouched + 4f);

        Assert.Equal(untouched + 4f, first.WindParamGet("SimpleRandomWind", "strength"));
        Assert.Equal(untouched, second.WindParamGet("SimpleRandomWind", "strength"));
    }

    [Fact]
    public void RemovingARegionLeavesTheOthersAndLaterRegionsWithWind()
    {
        (WindModule first, TestScene firstScene) = NewRegion("ZephyrWind");
        (WindModule second, _) = NewRegion("ZephyrWind");

        first.RemoveRegion(firstScene);
        (WindModule third, _) = NewRegion("ZephyrWind");

        Assert.Equal("ZephyrWind", second.WindActiveModelPluginName);
        Assert.Equal("ZephyrWind", third.WindActiveModelPluginName);
    }

    [Theory]
    [InlineData("SimpleRandomWind")]
    [InlineData("ConfigurableWind")]
    [InlineData("ZephyrWind")]
    public void TheConfiguredPluginIsChosenInEveryRegion(string plugin)
    {
        (WindModule first, _) = NewRegion(plugin);
        (WindModule second, _) = NewRegion(plugin);

        Assert.Equal(plugin, first.WindActiveModelPluginName);
        Assert.Equal(plugin, second.WindActiveModelPluginName);
    }

    [Fact]
    public void AnUnknownPluginIsReportedByEveryRegion()
    {
        NewRegion("NoSuchWind");
        NewRegion("NoSuchWind");

        Assert.Equal(2, m_capture.Count(LogLevel.Error, "[WIND] Could not find specified wind plug-in: NoSuchWind"));
        Assert.Equal(2, m_capture.Count(LogLevel.Error, "[WIND] Defaulting to no wind."));
    }
}
