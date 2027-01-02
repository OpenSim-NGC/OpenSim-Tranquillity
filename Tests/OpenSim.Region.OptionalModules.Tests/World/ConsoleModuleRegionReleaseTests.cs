/* Copyright (c) 2026 Legion Builds
 *
 * This Source Code Form is subject to the terms of the Mozilla Public
 * License, v. 2.0. If a copy of the MPL was not distributed with this
 * file, You can obtain one at https://mozilla.org/MPL/2.0/.
 */

using System.Reflection;
using OpenSim.Framework;
using OpenSim.Framework.Console;
using OpenSim.Region.Framework.Interfaces;
using OpenSim.Region.Framework.Scenes;
using OpenSim.Region.OptionalModules.Agent.TextureSender;
using OpenSim.Region.OptionalModules.Asset;
using OpenSim.Region.OptionalModules.Avatar.Friends;
using OpenSim.Region.OptionalModules.Avatar.SitStand;
using OpenSim.Tests.Common;

namespace OpenSim.Region.OptionalModules.Tests.World;

/// <summary>
/// The console keeps a command's module for the life of the process, so a module that still holds a region after it
/// was removed keeps the whole closed scene in memory.
/// </summary>
public class ConsoleModuleRegionReleaseTests : OpenSimTestCase
{
    [Theory]
    [InlineData(typeof(SitStandCommandModule))]
    [InlineData(typeof(J2KDecoderCommandModule))]
    [InlineData(typeof(AssetInfoModule))]
    [InlineData(typeof(FriendsCommandsModule))]
    public void ARemovedRegionIsNotKept(Type moduleType)
    {
        MainConsole.Instance ??= new MockConsole();
        Scene scene = new SceneHelpers().SetupScene();
        var module = (IRegionModuleBase)Activator.CreateInstance(moduleType);
        module.AddRegion(scene);
        ((dynamic)module).RegionLoaded(scene);

        module.RemoveRegion(scene);

        var holding = moduleType.GetFields(BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public)
                                .Where(f => ReferenceEquals(f.GetValue(module), scene))
                                .Select(f => f.Name);
        Assert.Empty(holding);
    }
}
