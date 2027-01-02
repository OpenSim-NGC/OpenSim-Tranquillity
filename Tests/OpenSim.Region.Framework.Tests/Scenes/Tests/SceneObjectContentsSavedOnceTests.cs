/* Copyright (c) 2026 Legion Builds
 *
 * This Source Code Form is subject to the terms of the Mozilla Public
 * License, v. 2.0. If a copy of the MPL was not distributed with this
 * file, You can obtain one at https://mozilla.org/MPL/2.0/.
 */

using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using OpenMetaverse;
using OpenSim.Framework;
using OpenSim.Region.Framework.Interfaces;
using OpenSim.Tests.Common;
using Xunit;

namespace OpenSim.Region.Framework.Scenes.Tests;

/// <summary>
/// A scene backup stores a copy of the object. The copy's "contents changed" flag was cleared when its contents were
/// stored, but the live prim's flag was not, so after one change to a prim's contents every later backup of the
/// object wrote all of them again. The live flag is now cleared once the contents are stored, and only then: a change
/// made while the store runs, or a store that fails, leaves it set.
/// </summary>
public class SceneObjectContentsSavedOnceTests : OpenSimTestCase
{
    [Fact]
    public void ProcessBackup_SecondSaveWithoutContentsChange_WritesNoContents()
    {
        TestScene scene = new SceneHelpers().SetupScene();
        SceneObjectGroup sog = SetupObjectWithNotecard(scene);
        RecordingStore store = new(scene.SimulationDataService);
        Save(sog, store);

        Save(sog, store);

        Assert.Equal(2, store.ObjectsStored);
        Assert.Single(store.Inventories);
    }

    [Fact]
    public void ProcessBackup_ContentsChangedDuringStore_AreWrittenByTheNextSaveOnly()
    {
        TestScene scene = new SceneHelpers().SetupScene();
        SceneObjectGroup sog = SetupObjectWithNotecard(scene);
        RecordingStore store = new(scene.SimulationDataService);
        store.DuringStorePrimInventory = () =>
        {
            store.DuringStorePrimInventory = null;
            AddNotecard(scene, sog, "second");
        };

        Save(sog, store);
        Save(sog, store);
        Save(sog, store);

        Assert.Equal(2, store.Inventories.Count);
        Assert.Equal(new[] { "first" }, store.Inventories[0]);
        Assert.Equal(new[] { "first", "second" }, store.Inventories[1]);
    }

    [Fact]
    public void ProcessBackup_ContentsStoreFails_AreWrittenByTheNextSaveOnly()
    {
        TestScene scene = new SceneHelpers().SetupScene();
        SceneObjectGroup sog = SetupObjectWithNotecard(scene);
        RecordingStore store = new(scene.SimulationDataService) { StorePrimInventoryFailures = 1 };

        Save(sog, store);
        Save(sog, store);
        Save(sog, store);

        Assert.Equal(new[] { "first" }, Assert.Single(store.Inventories));
    }

    [Fact]
    public void ProcessInventoryBackup_StoreThrowsOnTheLivePrim_ContentsAreStillToBeWritten()
    {
        TestScene scene = new SceneHelpers().SetupScene();
        SceneObjectGroup sog = SetupObjectWithNotecard(scene);
        RecordingStore store = new(scene.SimulationDataService) { StorePrimInventoryFailures = 1 };
        Assert.ThrowsAny<Exception>(() => sog.RootPart.Inventory.ProcessInventoryBackup(store.Service));

        sog.RootPart.Inventory.ProcessInventoryBackup(store.Service);

        Assert.Single(store.Inventories);
    }

    [Fact]
    public void ProcessBackup_ItemPermissionsCutForNextOwner_AreWritten()
    {
        TestScene scene = new SceneHelpers().SetupScene();
        SceneObjectGroup sog = SetupObjectWithNotecard(scene);
        RecordingStore store = new(scene.SimulationDataService);
        Save(sog, store);

        sog.RootPart.Inventory.ApplyNextOwnerPermissions();
        Save(sog, store);

        Assert.Equal(2, store.Inventories.Count);
    }

    private static SceneObjectGroup SetupObjectWithNotecard(TestScene scene)
    {
        SceneObjectGroup sog = SceneHelpers.AddSceneObject(scene);
        AddNotecard(scene, sog, "first");
        return sog;
    }

    private static void AddNotecard(TestScene scene, SceneObjectGroup sog, string name)
    {
        TaskInventoryHelpers.AddNotecard(scene.AssetService, sog.RootPart, name, UUID.Random(), UUID.Random(), "text");
    }

    /// <summary>One backup of the object, after a change to the object itself so that it is due.</summary>
    private static void Save(SceneObjectGroup sog, RecordingStore store)
    {
        sog.HasGroupChanged = true;
        sog.ProcessBackup(store.Service, true);
    }

    /// <summary>
    /// The region's data service, recording the contents each StorePrimInventory call writes. It can fail such a call
    /// or run something while it is in progress.
    /// </summary>
    private sealed class RecordingStore
    {
        private readonly ISimulationDataService m_inner;

        public RecordingStore(ISimulationDataService inner)
        {
            m_inner = inner;
            Service = StubProxy.Create<ISimulationDataService>(Handle);
        }

        public ISimulationDataService Service { get; }
        public int StorePrimInventoryFailures { get; set; }
        public Action DuringStorePrimInventory { get; set; }
        public int ObjectsStored { get; private set; }
        public List<string[]> Inventories { get; } = new();

        private (bool Handled, object Result) Handle(MethodInfo method, object[] args)
        {
            if (method.Name == nameof(ISimulationDataService.StoreObject))
                ObjectsStored++;

            if (method.Name == nameof(ISimulationDataService.StorePrimInventory))
            {
                if (StorePrimInventoryFailures > 0)
                {
                    StorePrimInventoryFailures--;
                    throw new InvalidOperationException("test store refuses the contents");
                }
                string[] names = ((ICollection<TaskInventoryItem>)args[1]).Select(i => i.Name).Order().ToArray();
                DuringStorePrimInventory?.Invoke();
                Inventories.Add(names);
            }

            return (true, method.Invoke(m_inner, args));
        }
    }
}
