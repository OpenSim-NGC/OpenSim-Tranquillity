/* Copyright (c) 2026 Legion Builds
 *
 * This Source Code Form is subject to the terms of the Mozilla Public
 * License, v. 2.0. If a copy of the MPL was not distributed with this
 * file, You can obtain one at https://mozilla.org/MPL/2.0/.
 */

using Nini.Config;
using OpenMetaverse;
using OpenMetaverse.StructuredData;
using OpenSim.Region.ClientStack.LindenCaps;
using OpenSim.Region.CoreModules.Avatar.Attachments;
using OpenSim.Region.CoreModules.Framework.InventoryAccess;
using OpenSim.Region.Framework.Scenes;
using OpenSim.Tests.Common;
using Xunit;

namespace OpenSim.Region.ClientStack.Linden.Tests;

/// <summary>AnimatedObjects["MaxAgentAnimatedObjectAttachments"] is the number the region enforces.</summary>
public class SimulatorFeaturesAnimatedAttachmentsTests
{
    [Theory]
    [InlineData(null, 3)]
    [InlineData("0", 0)]
    [InlineData("7", 7)]
    public void ViewersAreToldTheRegionsLimit(string setting, int expected)
    {
        var config = new IniConfigSource();
        config.AddConfig("Modules").Set("InventoryAccessModule", "BasicInventoryAccessModule");
        if (setting is not null)
            config.AddConfig("Attachments").Set("MaxAnimatedAttachments", setting);
        Scene scene = new SceneHelpers().SetupScene("Example Region", UUID.Random(), 1000, 1000, config);
        var features = new SimulatorFeaturesModule();
        SceneHelpers.SetupSceneModules(scene, config, features, new AttachmentsModule(), new BasicInventoryAccessModule());

        Assert.True(features.TryGetFeature("AnimatedObjects", out OSD value));
        Assert.Equal(expected, ((OSDMap)value)["MaxAgentAnimatedObjectAttachments"].AsInteger());
        Assert.Equal(150000, ((OSDMap)value)["AnimatedObjectMaxTris"].AsInteger());
    }
}
