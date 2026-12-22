/* Copyright (c) 2026 Legion Builds
 *
 * This Source Code Form is subject to the terms of the Mozilla Public
 * License, v. 2.0. If a copy of the MPL was not distributed with this
 * file, You can obtain one at https://mozilla.org/MPL/2.0/.
 */

using System;
using System.Collections.Generic;
using System.Reflection;
using OpenMetaverse;
using OpenSim.Framework;
using OpenSim.Region.Framework.Interfaces;
using OpenSim.Tests.Common;
using Xunit;

namespace OpenSim.Region.Framework.Scenes.Tests;

/// <summary>
/// SceneObjectGroup.ProcessBackup marked the group as saved before it called the data service. When the store
/// threw (a database timeout, say), the error was logged and the group stayed marked as saved, so no later backup,
/// not even the one at shutdown, wrote it again; after a restart the object, or its latest changes, was gone. Now a
/// group whose store fails stays marked as changed, and the next backup writes it.
///
/// The region's simulation data service is wrapped by a stand-in that throws from the calls the test chooses and
/// passes everything else to the real (in-memory) service.
/// </summary>
public class SceneObjectBackupFailedStoreTests : OpenSimTestCase
{
    [Fact]
    public void ProcessBackup_StoreObjectThrowsOnce_NextBackupStoresTheObject()
    {
        TestScene scene = new SceneHelpers().SetupScene();
        SceneObjectGroup sog = SceneHelpers.AddSceneObject(scene);
        sog.HasGroupChanged = true;
        FailingStore store = new(scene.SimulationDataService) { StoreObjectFailures = 1 };

        sog.ProcessBackup(store.Service, true);

        Assert.True(sog.HasGroupChanged, "the group is marked as saved after its store failed");
        Assert.DoesNotContain(Stored(scene), g => g.UUID == sog.UUID);

        sog.ProcessBackup(store.Service, true);

        Assert.Equal(1, store.ObjectsStored);
        Assert.Contains(Stored(scene), g => g.UUID == sog.UUID);
        Assert.False(sog.HasGroupChanged);
    }

    [Fact]
    public void ProcessBackup_StorePrimInventoryThrows_GroupStaysChanged()
    {
        TestScene scene = new SceneHelpers().SetupScene();
        SceneObjectGroup sog = SceneHelpers.AddSceneObject(scene);
        TaskInventoryHelpers.AddNotecard(scene.AssetService, sog.RootPart, "note", UUID.Random(), UUID.Random(), "text");
        sog.HasGroupChanged = true;
        FailingStore store = new(scene.SimulationDataService) { StorePrimInventoryFailures = 1 };

        sog.ProcessBackup(store.Service, true);

        Assert.True(sog.HasGroupChanged, "the group is marked as saved after its inventory store failed");

        sog.ProcessBackup(store.Service, true);

        Assert.Equal(1, store.InventoriesStored);
        Assert.False(sog.HasGroupChanged);
    }

    [Fact]
    public void ProcessBackup_StoreFailsAfterLink_KeepsForeignPrimsFlag()
    {
        TestScene scene = new SceneHelpers().SetupScene();
        SceneObjectGroup grp1 = SceneHelpers.AddSceneObject(scene);
        SceneObjectGroup grp2 = SceneHelpers.AddSceneObject(scene);
        grp1.RootPart.ClearUpdateSchedule();
        grp2.RootPart.ClearUpdateSchedule();
        grp1.LinkToGroup(grp2);
        Assert.True(grp1.GroupContainsForeignPrims);
        FailingStore store = new(scene.SimulationDataService) { StoreObjectFailures = 1 };

        grp1.ProcessBackup(store.Service, true);

        // The stored rows of the linked prim still carry their old group id until the linkset is written.
        Assert.True(grp1.GroupContainsForeignPrims, "the foreign prims flag is cleared after the store failed");
        Assert.True(grp1.HasGroupChanged);

        grp1.ProcessBackup(store.Service, true);

        Assert.False(grp1.GroupContainsForeignPrims);
        Assert.False(grp1.HasGroupChanged);
    }

    [Fact]
    public void ProcessBackup_GroupChangedDuringStore_StaysChanged()
    {
        TestScene scene = new SceneHelpers().SetupScene();
        SceneObjectGroup sog = SceneHelpers.AddSceneObject(scene);
        sog.HasGroupChanged = true;
        FailingStore store = new(scene.SimulationDataService) { DuringStoreObject = () => sog.HasGroupChanged = true };

        sog.ProcessBackup(store.Service, true);

        Assert.Equal(1, store.ObjectsStored);
        Assert.True(sog.HasGroupChanged, "a change made while the object was stored is marked as saved");
    }

    private static List<SceneObjectGroup> Stored(TestScene scene)
    {
        return scene.SimulationDataService.LoadObjects(scene.RegionInfo.RegionID);
    }

    /// <summary>
    /// The region's data service, except that StoreObject and StorePrimInventory throw the given number of times
    /// before they pass the call on.
    /// </summary>
    private sealed class FailingStore
    {
        private readonly ISimulationDataService m_inner;

        public FailingStore(ISimulationDataService inner)
        {
            m_inner = inner;
            Service = StubProxy.Create<ISimulationDataService>(Handle);
        }

        public ISimulationDataService Service { get; }
        public int StoreObjectFailures { get; set; }
        public int StorePrimInventoryFailures { get; set; }
        public Action DuringStoreObject { get; set; }
        public int ObjectsStored { get; private set; }
        public int InventoriesStored { get; private set; }

        private (bool Handled, object Result) Handle(MethodInfo method, object[] args)
        {
            if (method.Name == nameof(ISimulationDataService.StoreObject))
            {
                DuringStoreObject?.Invoke();
                if (StoreObjectFailures > 0)
                {
                    StoreObjectFailures--;
                    throw new InvalidOperationException("test store refuses the object");
                }
                m_inner.StoreObject((SceneObjectGroup)args[0], (UUID)args[1]);
                ObjectsStored++;
                return (true, null);
            }

            if (method.Name == nameof(ISimulationDataService.StorePrimInventory))
            {
                if (StorePrimInventoryFailures > 0)
                {
                    StorePrimInventoryFailures--;
                    throw new InvalidOperationException("test store refuses the inventory");
                }
                m_inner.StorePrimInventory((UUID)args[0], (ICollection<TaskInventoryItem>)args[1]);
                InventoriesStored++;
                return (true, null);
            }

            return (true, method.Invoke(m_inner, args));
        }
    }
}
