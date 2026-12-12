/*
 * Copyright (c) 2026 Legion Builds
 *
 * This Source Code Form is subject to the terms of the
 * Mozilla Public License, v. 2.0. If a copy of the MPL was not distributed
 * with this file, You can obtain one at http://mozilla.org/MPL/2.0/.
 */

using System.Runtime.Loader;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace OpenSim.Framework.Tests;

/// <summary>
/// A plugin discovery loads every DLL it probes into a load context of its own, and those contexts are never freed.
/// Every discovery in a process that scans the same folder for the same shared contracts used to load all of them
/// again. These tests pin that a DLL is loaded once per folder and set of shared contracts, whoever asks, and that
/// what is found does not change.
/// </summary>
// The load context count is process-wide, so these tests run alone.
[CollectionDefinition("PluginDiscoveryReuse", DisableParallelization = true)]
public class PluginDiscoveryReuseCollection;

[Collection("PluginDiscoveryReuse")]
public class PluginDiscoveryReuseTests : IDisposable
{
    private const int Copies = 3;
    private readonly string m_dir;
    private readonly ILogger m_log = NullLogger.Instance;

    public PluginDiscoveryReuseTests()
    {
        // Copies of this test assembly under names the probe accepts. Each holds one plugin type, ProbePlugin.
        m_dir = Path.Combine(Path.GetTempPath(), "discovery-reuse-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(m_dir);
        string source = typeof(PluginDiscoveryReuseTests).Assembly.Location;
        for (int i = 0; i < Copies; i++)
            File.Copy(source, Path.Combine(m_dir, $"OpenSim.DiscoveryProbe{i}.dll"));
    }

    public void Dispose()
    {
        // The probe DLLs stay loaded for the life of the process, so the folder is left for the test run's temp cleanup.
    }

    public sealed class ProbePlugin : IPlugin
    {
        public string Version => "1.0.0.0";
        public string Name => "ProbePlugin";
        public void Initialise() { }
        public void Dispose() { }
    }

    private static int Contexts() => AssemblyLoadContext.All.Count();

    private IReadOnlyList<PluginExtensionNode> Scan(Type hint)
    {
        using var discovery = new DotNetCorePluginsDiscovery(m_log);
        discovery.Initialize(m_dir);
        return discovery.GetExtensionNodes("/Test/Probe", hint);
    }

    [Fact]
    public void ASecondDiscoveryOfTheSameFolderLoadsNothingAgain()
    {
        Scan(typeof(IPlugin));
        int contexts = Contexts();

        Scan(typeof(IPluginRegistryProvider));
        Scan(typeof(IPlugin));

        Assert.Equal(contexts, Contexts());
    }

    [Fact]
    public void ARepeatedScanByTheSameDiscoveryLoadsNothingAgain()
    {
        using var discovery = new DotNetCorePluginsDiscovery(m_log);
        discovery.Initialize(m_dir);
        discovery.GetExtensionNodes("/Test/Probe", typeof(IPlugin));
        int contexts = Contexts();

        discovery.Initialize(m_dir);
        discovery.GetExtensionNodes("/Test/Probe", typeof(IPlugin));

        Assert.Equal(contexts, Contexts());
    }

    [Fact]
    public void ADiscoveryDisposedEarlierDoesNotMakeALaterOneLoadAgain()
    {
        Scan(typeof(IPlugin));
        int contexts = Contexts();

        IReadOnlyList<PluginExtensionNode> later = Scan(typeof(IPlugin));

        Assert.Equal(contexts, Contexts());
        Assert.Single(later);
    }

    [Fact]
    public void TheSameAssembliesAndPluginsAreFoundInTheSameOrder()
    {
        IReadOnlyList<PluginExtensionNode> first = Scan(typeof(IPlugin));
        IReadOnlyList<PluginExtensionNode> second = Scan(typeof(IPlugin));

        // The three copies hold one plugin type by name; discovery reports a type once.
        Assert.Single(first);
        Assert.Equal(first.Select(n => n.Path), second.Select(n => n.Path));
        Assert.Equal(first.Select(n => n.TypeObject), second.Select(n => n.TypeObject));
        Assert.All(first, n => Assert.Equal(typeof(ProbePlugin).FullName, n.TypeName));
        Assert.All(first, n => Assert.IsAssignableFrom<IPlugin>(n.CreateInstance()));
    }

    [Fact]
    public void ADifferentSetOfSharedContractsStillGetsLoadContextsOfItsOwn()
    {
        Scan(typeof(IPlugin));
        int contexts = Contexts();

        // A hint from another assembly changes which types are shared with the host, so the plugins must not reuse
        // the copies that were loaded against the other set.
        Scan(typeof(ILogger));

        Assert.True(Contexts() > contexts, "a different shared set must load its own copies");
    }

    [Fact]
    public void ADllThatChangedOnDiskIsLoadedAgain()
    {
        Scan(typeof(IPlugin));
        int contexts = Contexts();
        string path = Path.Combine(m_dir, "OpenSim.DiscoveryProbe0.dll");
        File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddMinutes(5));

        Scan(typeof(IPlugin));

        Assert.True(Contexts() > contexts, "a file with another timestamp is a different assembly");
    }
}
