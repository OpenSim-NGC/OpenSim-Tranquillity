/*
 * Copyright (c) 2025, Tranquillity - OpenSimulator NGC
 * Utopia Skye LLC
 *
 * This Source Code Form is subject to the terms of the
 * Mozilla Public License, v. 2.0. If a copy of the MPL was not distributed
 * with this file, You can obtain one at http://mozilla.org/MPL/2.0/.
 */

using OpenMetaverse;
using OpenSim.Framework;
using OpenSim.Region.CoreModules.World.Estate;
using OpenSim.Region.Framework.Scenes;
using OpenSim.Tests.Common;
using Xunit;
using RegionFlags = OpenMetaverse.RegionFlags;

namespace OpenSim.Region.CoreModules.World.Land.Tests;

/// <summary>
/// ParcelProperties carries the estate's access restrictions (RegionDenyAnonymous, RegionDenyIdentified,
/// RegionDenyTransacted, RegionDenyAgeUnverified). LLClientView reads them from the region flags it is given, so
/// those flags must hold the estate's deny bits.
/// </summary>
public class ParcelPropertiesRegionDenyTests : OpenSimTestCase
{
    private const uint DenyBits = (uint)(RegionFlags.DenyAnonymous | RegionFlags.DenyIdentified
        | RegionFlags.DenyTransacted | RegionFlags.DenyAgeUnverified);

    private static uint SentRegionFlags(bool deny)
    {
        Scene scene = new SceneHelpers().SetupScene();
        EstateSettings es = scene.RegionInfo.EstateSettings;
        es.DenyAnonymous = deny;
        es.DenyIdentified = deny;
        es.DenyTransacted = deny;
        es.DenyMinors = deny;

        LandManagementModule lmm = new LandManagementModule();
        SceneHelpers.SetupSceneModules(scene, new EstateManagementModule(), lmm);
        scene.loadAllLandObjectsFromStorage(scene.RegionInfo.RegionID);

        TestClient client = (TestClient)SceneHelpers.AddScenePresence(scene, TestHelpers.ParseTail(0x1)).ControllingClient;
        lmm.GetLandObject(0, 0).SendLandProperties(0, false, 0, client);
        return client.LastSentLandRegionFlags;
    }

    [Fact]
    public void SendLandProperties_EstateDeniesAccess_RegionFlagsCarryTheDenyBits()
    {
        uint flags = SentRegionFlags(true);

        Assert.True((flags & DenyBits) == DenyBits,
            $"the region flags sent with ParcelProperties lack the estate's deny bits: 0x{flags:x}");
    }

    [Fact]
    public void SendLandProperties_EstateDeniesNothing_RegionFlagsCarryNoDenyBits()
    {
        uint flags = SentRegionFlags(false);

        Assert.Equal(0u, flags & DenyBits);
    }
}
