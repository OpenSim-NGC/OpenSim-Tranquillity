/* Copyright (c) 2026 Tranquillity contributors
 *
 * This Source Code Form is subject to the terms of the Mozilla Public
 * License, v. 2.0. If a copy of the MPL was not distributed with this
 * file, You can obtain one at https://mozilla.org/MPL/2.0/.
 */

using System;
using OpenMetaverse;
using OpenSim.Region.Framework.Interfaces;
using OpenSim.Tests.Common;
using Phlox.ScriptEngine;
using Xunit;

namespace InWorldz.Phlox.Tests;

/// <summary>
/// Parcel experience lists: a parcel's own allow/block lists gate admission at that parcel,
/// on top of the estate lists. Estate block and parcel block both win; parcel allow admits
/// where the estate is silent.
/// </summary>
public class ExperienceParcelTests
{
    private static (SchedulerHarness H, PhloxExperienceAdapter Adapter, ExperienceWithdrawnTests.ChangingEstate Estate)
        Rig(UUID estateAllowed, UUID estateTrusted, UUID estateBlocked, UUID parcelAllowed, UUID parcelBlocked)
    {
        var h = new SchedulerHarness();
        UUID visitor = UUID.Random();
        var estate = ExperienceWithdrawnTests.ChangingEstate.Create(estateAllowed, visitor, out IExperienceModule module);
        estate.Allowed.Clear();
        estate.Trusted.Clear();
        estate.Blocked.Clear();
        estate.Allowed.Add(estateAllowed);
        estate.Trusted.Add(estateTrusted);
        estate.Blocked.Add(estateBlocked);
        h.Scene.RegisterModuleInterface(module);

        var land = new StripLand(h.Scene, (128, UUID.Random()), (256, UUID.Random()));
        land.Parcels[0].LandData.AllowedExperiences = new[] { parcelAllowed };
        land.Parcels[0].LandData.BlockedExperiences = new[] { parcelBlocked };
        h.Scene.LandChannel = land;

        var host = SceneHelpers.AddSceneObject(h.Scene, "host", UUID.Random()).RootPart;
        return (h, new PhloxExperienceAdapter(h.Scene, host), estate);
    }

    private static readonly Vector3 West = new(40, 128, 25);
    private static readonly Vector3 East = new(210, 128, 25);

    [Fact]
    public void ParcelAllowAdmitsWhereEstateIsSilent()
    {
        UUID estateAllowed = UUID.Random(), estateTrusted = UUID.Random(), estateBlocked = UUID.Random();
        UUID parcelAllowed = UUID.Random(), parcelBlocked = UUID.Random();
        var (_, adapter, _) = Rig(estateAllowed, estateTrusted, estateBlocked, parcelAllowed, parcelBlocked);

        Assert.True(adapter.IsAdmittedAt(West, parcelAllowed));
        Assert.False(adapter.IsAdmittedAt(East, parcelAllowed));
        Assert.True(adapter.IsAdmittedAt(East, estateAllowed));
        Assert.True(adapter.IsAdmittedAt(East, estateTrusted));
    }

    [Fact]
    public void ParcelBlockWinsOverEstateAllow()
    {
        UUID estateAllowed = UUID.Random(), estateTrusted = UUID.Random(), estateBlocked = UUID.Random();
        UUID parcelAllowed = UUID.Random(), parcelBlocked = UUID.Random();
        var (_, adapter, _) = Rig(estateAllowed, estateTrusted, estateBlocked, parcelAllowed, parcelBlocked);

        Assert.True(adapter.IsBlockedAt(West, parcelBlocked));
        Assert.False(adapter.IsBlockedAt(East, parcelBlocked));
        Assert.True(adapter.IsBlockedAt(East, estateBlocked));
        // Blocked on the parcel even though the estate allows it.
        var (_, adapter2, _) = Rig(estateAllowed, estateTrusted, estateBlocked, parcelAllowed, estateAllowed);
        Assert.True(adapter2.IsBlockedAt(West, estateAllowed));
    }

    [Fact]
    public void ParcelListsAreReadFromTheParcelAtThePosition()
    {
        UUID estateAllowed = UUID.Random(), estateTrusted = UUID.Random(), estateBlocked = UUID.Random();
        UUID parcelAllowed = UUID.Random(), parcelBlocked = UUID.Random();
        var (_, adapter, _) = Rig(estateAllowed, estateTrusted, estateBlocked, parcelAllowed, parcelBlocked);

        Assert.Equal(new[] { parcelAllowed }, adapter.GetParcelAllowedExperiences(West));
        Assert.Equal(new[] { parcelBlocked }, adapter.GetParcelBlockedExperiences(West));
        Assert.Empty(adapter.GetParcelAllowedExperiences(East));
        Assert.Empty(adapter.GetParcelBlockedExperiences(East));
    }
}
