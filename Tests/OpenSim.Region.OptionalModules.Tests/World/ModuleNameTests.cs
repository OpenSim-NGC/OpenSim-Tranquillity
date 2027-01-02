/* Copyright (c) 2026 Legion Builds
 *
 * This Source Code Form is subject to the terms of the Mozilla Public
 * License, v. 2.0. If a copy of the MPL was not distributed with this
 * file, You can obtain one at https://mozilla.org/MPL/2.0/.
 */

using OpenSim.Region.OptionalModules.Agent.TextureSender;
using OpenSim.Region.OptionalModules.Asset;
using OpenSim.Region.OptionalModules.Avatar.Appearance;
using OpenSim.Region.OptionalModules.Avatar.Friends;

namespace OpenSim.Region.OptionalModules.Tests.World;

public class ModuleNameTests
{
    [Fact]
    public void TheConsoleInformationModulesHaveDistinctNames()
    {
        string[] names =
        [
            new AppearanceInfoModule().Name, new FriendsCommandsModule().Name,
            new AssetInfoModule().Name, new J2KDecoderCommandModule().Name
        ];

        Assert.Equal(names.Length, names.Distinct().Count());
    }
}
