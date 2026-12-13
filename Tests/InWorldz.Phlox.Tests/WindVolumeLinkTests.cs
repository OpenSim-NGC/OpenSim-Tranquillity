/* Copyright (c) 2026 Legion Builds
 *
 * This Source Code Form is subject to the terms of the Mozilla Public
 * License, v. 2.0. If a copy of the MPL was not distributed with this
 * file, You can obtain one at https://mozilla.org/MPL/2.0/.
 */

using InWorldz.Phlox.Types;
using Nini.Config;
using OpenMetaverse;
using OpenSim.Region.CoreModules.World.Wind;
using OpenSim.Region.Framework.Interfaces;
using OpenSim.Region.Framework.Scenes;
using OpenSim.Tests.Common;
using Phlox.ScriptEngine;
using Xunit;

namespace InWorldz.Phlox.Tests;

/// <summary>
/// A wind volume follows the prim whose script made it: after that prim's object is linked into another linkset, or the
/// prim is unlinked from its own, the script still lists and removes the volume, and it ends with the object that now
/// holds the prim.
/// </summary>
public class WindVolumeLinkTests
{
    private static LSLSystemAPI Api(SchedulerHarness h, SceneObjectPart part)
        => new LSLSystemAPI(h.Engine, part, part.LocalId, UUID.Random());

    private static SchedulerHarness Harness()
        => new SchedulerHarness(cfg => cfg.AddConfig("OSSL").Set("OSFunctionThreatLevel", "Severe"));

    private static WindModule Wind(SchedulerHarness h)
    {
        var config = new IniConfigSource();
        config.AddConfig("Wind").Set("wind_plugin", "ConfigurableWind");
        config.AddConfig("Weather").Set("enabled", "true");
        var module = new WindModule();
        module.Initialise(config);
        module.AddRegion(h.Scene);
        UUID owner = h.Prim.OwnerID;
        h.Scene.Permissions.OnIssueEstateCommand += (user, ownerCommand) => user == owner;
        return module;
    }

    private static LSLList Volume()
        => new LSLList(new List<object>
        {
            WindVolumeRules.WV_CENTER, new Vector3(60, 128, 60), WindVolumeRules.WV_RADIUS, 10f,
            WindVolumeRules.WV_VELOCITY, new Vector3(5, 0, 0), WindVolumeRules.WV_LIFETIME, 600f,
        });

    // The harness prim's object is linked into another object, which becomes the linkset's root.
    private static SceneObjectGroup LinkIntoAnother(SchedulerHarness h)
    {
        SceneObjectGroup target = SceneHelpers.AddSceneObject(h.Scene, "target", h.Prim.OwnerID);
        target.LinkToGroup(h.Prim.ParentGroup);
        Assert.Same(target, h.Prim.ParentGroup);
        return target;
    }

    // The harness prim gets a child; the volume's script is in the child, which is then unlinked.
    private static (SceneObjectGroup Old, SceneObjectPart Child) ChildOfTheHarnessObject(SchedulerHarness h)
    {
        SceneObjectGroup old = h.Prim.ParentGroup;
        SceneObjectGroup extra = SceneHelpers.AddSceneObject(h.Scene, "child", h.Prim.OwnerID);
        UUID childId = extra.UUID;
        old.LinkToGroup(extra);
        return (old, h.Scene.GetSceneObjectPart(childId));
    }

    private static void Unlink(SchedulerHarness h, SceneObjectGroup old, SceneObjectPart child)
    {
        old.DelinkFromGroup(child.LocalId, true);
        Assert.NotSame(old, child.ParentGroup);
    }

    [Fact]
    public void AfterItsObjectIsLinkedIntoAnotherTheScriptListsAndRemovesItsVolume()
    {
        using var h = Harness();
        WindModule wind = Wind(h);
        var api = Api(h, h.Prim);
        int handle = api.iwWindVolumeCreate(Volume());
        Assert.True(handle >= 1, $"got {handle}");

        LinkIntoAnother(h);

        Assert.Equal(handle, api.iwWindVolumes().Data.FirstOrDefault());
        Assert.Equal(WindVolumeError.Ok, api.iwWindVolumeRemove(handle));
        Assert.Equal(0, wind.WindVolumes.Count);
    }

    [Fact]
    public void AfterItsPrimIsUnlinkedTheScriptListsAndRemovesItsVolume()
    {
        using var h = Harness();
        WindModule wind = Wind(h);
        var (old, child) = ChildOfTheHarnessObject(h);
        var api = Api(h, child);
        int handle = api.iwWindVolumeCreate(Volume());
        Assert.True(handle >= 1, $"got {handle}");

        Unlink(h, old, child);

        Assert.Empty(Api(h, h.Prim).iwWindVolumes().Data);
        Assert.Equal(WindVolumeError.NotAllowed, Api(h, h.Prim).iwWindVolumeRemove(handle));
        Assert.Equal(handle, api.iwWindVolumes().Data.FirstOrDefault());
        Assert.Equal(WindVolumeError.Ok, api.iwWindVolumeRemove(handle));
        Assert.Equal(0, wind.WindVolumes.Count);
    }

    [Fact]
    public void DeletingTheLinksetItsObjectWasLinkedIntoEndsTheVolume()
    {
        using var h = Harness();
        WindModule wind = Wind(h);
        Assert.True(Api(h, h.Prim).iwWindVolumeCreate(Volume()) >= 1);

        SceneObjectGroup target = LinkIntoAnother(h);
        h.Scene.DeleteSceneObject(target, false);

        Assert.Equal(0, wind.WindVolumes.Count);
    }

    [Fact]
    public void DeletingTheUnlinkedPrimEndsTheVolumeAndDeletingItsOldLinksetDoesNot()
    {
        using var h = Harness();
        WindModule wind = Wind(h);
        var (old, child) = ChildOfTheHarnessObject(h);
        Assert.True(Api(h, child).iwWindVolumeCreate(Volume()) >= 1);
        Unlink(h, old, child);

        h.Scene.DeleteSceneObject(old, false);
        Assert.Equal(1, wind.WindVolumes.Count);

        h.Scene.DeleteSceneObject(child.ParentGroup, false);
        Assert.Equal(0, wind.WindVolumes.Count);
    }
}
