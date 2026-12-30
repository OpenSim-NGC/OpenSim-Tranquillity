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

/// <summary>
/// MaxAgentAttachments and AnimatedObjects["MaxAgentAnimatedObjectAttachments"] are the numbers the region enforces.
/// </summary>
public class SimulatorFeaturesAttachmentsTests
{
    [Theory]
    [InlineData(null, null, 38, 3)]
    [InlineData(null, "0", 38, 0)]
    [InlineData(null, "7", 38, 7)]
    [InlineData("60", null, 60, 3)]
    [InlineData("2", null, 2, 2)]
    public void ViewersAreToldTheRegionsLimits(string total, string animated, int expected, int expectedAnimated)
    {
        var config = new IniConfigSource();
        config.AddConfig("Modules").Set("InventoryAccessModule", "BasicInventoryAccessModule");
        IConfig attachments = config.AddConfig("Attachments");
        if (total is not null)
            attachments.Set("MaxAttachments", total);
        if (animated is not null)
            attachments.Set("MaxAnimatedAttachments", animated);
        Scene scene = new SceneHelpers().SetupScene("Example Region", UUID.Random(), 1000, 1000, config);
        var features = new SimulatorFeaturesModule();
        SceneHelpers.SetupSceneModules(scene, config, features, new AttachmentsModule(), new BasicInventoryAccessModule());

        Assert.True(features.TryGetFeature("MaxAgentAttachments", out OSD all));
        Assert.Equal(expected, all.AsInteger());
        Assert.True(features.TryGetFeature("AnimatedObjects", out OSD value));
        Assert.Equal(expectedAnimated, ((OSDMap)value)["MaxAgentAnimatedObjectAttachments"].AsInteger());
        Assert.Equal(150000, ((OSDMap)value)["AnimatedObjectMaxTris"].AsInteger());
    }
}
