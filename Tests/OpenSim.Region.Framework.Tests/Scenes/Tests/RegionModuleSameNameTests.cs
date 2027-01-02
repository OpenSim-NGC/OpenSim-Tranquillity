/* Copyright (c) 2026 Legion Builds
 *
 * This Source Code Form is subject to the terms of the Mozilla Public
 * License, v. 2.0. If a copy of the MPL was not distributed with this
 * file, You can obtain one at https://mozilla.org/MPL/2.0/.
 */

using Nini.Config;
using OpenSim.ApplicationPlugins.RegionModulesController;
using OpenSim.Region.Framework.Interfaces;
using OpenSim.Tests.Common;
using Xunit;

namespace OpenSim.Region.Framework.Scenes.Tests;

/// <summary>
/// A region's module table is keyed by module name, and RemoveRegionFromModules tells only the modules in that
/// table that the region is going. Two different modules with one name must therefore both be kept.
/// </summary>
public class RegionModuleSameNameTests : OpenSimTestCase
{
    private sealed class NamedModule(string name) : ISharedRegionModule
    {
        public int Removed { get; private set; }
        public string Name => name;
        public Type ReplaceableInterface => null;
        public void Initialise(IConfigSource source) { }
        public void PostInitialise() { }
        public void Close() { }
        public void AddRegion(Scene scene) { }
        public void RemoveRegion(Scene scene) => Removed++;
        public void RegionLoaded(Scene scene) { }
    }

    [Fact]
    public void ModulesSharingANameAreBothToldOfTheRemovalOnce()
    {
        Scene scene = new SceneHelpers().SetupScene();
        NamedModule first = new("Same Name"), second = new("Same Name"), third = new("Same Name");
        scene.AddRegionModule(first.Name, first);
        scene.AddRegionModule(second.Name, second);
        scene.AddRegionModule(third.Name, third);

        new RegionModulesControllerPlugin().RemoveRegionFromModules(scene);

        Assert.Equal(1, first.Removed);
        Assert.Equal(1, second.Removed);
        Assert.Equal(1, third.Removed);
    }

    [Fact]
    public void ALookupByNameStillFindsTheFirst()
    {
        Scene scene = new SceneHelpers().SetupScene();
        NamedModule first = new("Same Name"), second = new("Same Name");
        scene.AddRegionModule(first.Name, first);
        scene.AddRegionModule(second.Name, second);

        Assert.Same(first, scene.RegionModules["Same Name"]);
        Assert.Contains(second, scene.RegionModules.Values);
    }

    [Fact]
    public void TheSameModuleAddedTwiceStaysOneEntry()
    {
        Scene scene = new SceneHelpers().SetupScene();
        NamedModule first = new("Same Name"), second = new("Same Name");
        int before = scene.RegionModules.Count;
        scene.AddRegionModule(first.Name, first);
        scene.AddRegionModule(first.Name, first);
        scene.AddRegionModule(second.Name, second);
        scene.AddRegionModule(second.Name, second);

        Assert.Equal(before + 2, scene.RegionModules.Count);
        new RegionModulesControllerPlugin().RemoveRegionFromModules(scene);
        Assert.Equal(1, first.Removed);
        Assert.Equal(1, second.Removed);
    }
}
