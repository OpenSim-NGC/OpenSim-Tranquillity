/* Copyright (c) 2026 Legion Builds
 *
 * This Source Code Form is subject to the terms of the Mozilla Public
 * License, v. 2.0. If a copy of the MPL was not distributed with this
 * file, You can obtain one at https://mozilla.org/MPL/2.0/.
 */

using OpenMetaverse;
using OpenSim.Region.CoreModules.World.Wind;
using OpenSim.Region.Framework.Interfaces;
using Xunit;

namespace OpenSim.Region.CoreModules.World.Wind.Tests;

/// <summary>
/// The store matches a volume to the object that holds its creating prim now, so the per-object cap and the console
/// follow a link or an unlink.
/// </summary>
public class WindVolumeCreatorPrimTests
{
    private readonly UUID m_prim = UUID.Random();
    private readonly UUID m_before = UUID.Random();
    private readonly UUID m_after = UUID.Random();
    private UUID m_holder;

    private WindVolumeStore Store(WindVolumeLimits? limits = null)
    {
        m_holder = m_before;
        return new WindVolumeStore(true, limits ?? new WindVolumeLimits(), () => 1000)
        {
            ObjectOfPrim = prim => prim == m_prim ? m_holder : UUID.Zero,
        };
    }

    private static WindVolumeSpec Spec() => new()
    {
        Shape = WindVolumeShape.Sphere, Center = new Vector3(60, 128, 60), Radius = 10f, FalloffStart = 1f,
        LifetimeSeconds = 600f, Velocity = new Vector3(5, 0, 0),
    };

    [Fact]
    public void ListRemoveAndRemoveByCreatorFollowThePrimToItsNewObject()
    {
        WindVolumeStore store = Store();
        int handle = store.Create(m_before, m_prim, UUID.Random(), Spec());
        m_holder = m_after;

        Assert.Empty(store.List(m_before));
        Assert.Equal(handle, Assert.Single(store.List(m_after)).Id);
        Assert.Equal(WindVolumeError.NotAllowed, store.Remove(handle, m_before));
        Assert.Equal(1, store.RemoveByCreator(m_after));
    }

    [Fact]
    public void TheObjectCapCountsTheVolumesOfThePrimsTheObjectHolds()
    {
        WindVolumeStore store = Store(new WindVolumeLimits { MaxVolumesObject = 1 });
        Assert.True(store.Create(m_before, m_prim, UUID.Random(), Spec()) >= 1);
        m_holder = m_after;

        Assert.Equal(WindVolumeError.ObjectFull, store.Create(m_after, UUID.Random(), UUID.Random(), Spec()));
        Assert.True(store.Create(m_before, UUID.Random(), UUID.Random(), Spec()) >= 1);
    }

    [Fact]
    public void TheConsoleShowsAndClearsByTheObjectThatHoldsThePrimNow()
    {
        WindVolumeStore store = Store();
        store.Create(m_before, m_prim, UUID.Random(), Spec());
        m_holder = m_after;
        var lines = new List<string>();

        WindVolumeConsole.List(store, "Test Region", 1000, lines.Add);
        Assert.Contains(lines, l => l.Contains(m_after.ToString()));

        Assert.Equal(1, WindVolumeConsole.Clear(store, "Test Region", new[] { "object", m_after.ToString() }, lines.Add));
    }
}
