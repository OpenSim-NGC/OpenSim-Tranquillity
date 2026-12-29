/*
 * Copyright (c) 2025, Tranquillity - OpenSimulator NGC
 * Utopia Skye LLC
 *
 * This Source Code Form is subject to the terms of the
 * Mozilla Public License, v. 2.0. If a copy of the MPL was not distributed
 * with this file, You can obtain one at http://mozilla.org/MPL/2.0/.
 */

using System;
using System.Collections.Generic;
using OpenMetaverse;
using OpenSim.Data.Null;
using OpenSim.Framework;
using OpenSim.Region.Framework.Interfaces;
using OpenSim.Tests.Common;
using Xunit;

namespace OpenSim.Region.Framework.Scenes.Tests;

/// <summary>
/// An object the database refused stays to be saved. The mark that it had changed was cleared before the store and not
/// set again when the store failed, so the change was saved only if somebody happened to change the object again, and a
/// region restart brought back the object as it was before.
/// </summary>
public class SceneObjectFailedSaveTests : OpenSimTestCase
{
    private readonly TestScene m_scene = new SceneHelpers().SetupScene();
    private readonly RefusingStore m_store = new();

    [Fact]
    public void AnObjectWhoseSaveFailedIsSavedByALaterBackup()
    {
        SceneObjectGroup sog = SavedObject();
        sog.RootPart.Description = "edited";
        sog.HasGroupChanged = true;

        m_store.RefuseObjects = true;
        Backup();
        Assert.Equal(1, m_store.Refused);
        Assert.True(sog.HasGroupChanged);
        Assert.Equal("", m_store.Saved[sog.UUID]);

        // The database is back. Nobody touches the object again; the region shuts down, or the next backup is due.
        m_store.RefuseObjects = false;
        Backup();
        Assert.Equal("edited", m_store.Saved[sog.UUID]);
        Assert.False(sog.HasGroupChanged);
    }

    [Fact]
    public void AnObjectWhoseContentsCouldNotBeSavedIsSavedByALaterBackup()
    {
        SceneObjectGroup sog = SavedObject();
        TaskInventoryItem item = TaskInventoryHelpers.AddNotecard(m_scene.AssetService, sog.RootPart, "note", UUID.Random(), UUID.Random(), "text");

        m_store.RefuseContents = true;
        Backup();
        Assert.True(sog.HasGroupChanged);

        m_store.RefuseContents = false;
        Backup();
        Assert.Contains(item.ItemID, m_store.SavedItems);
        Assert.False(sog.HasGroupChanged);
    }

    /// <summary>
    /// The parts of a linked object that was not stored are still under their old object in the database, which a
    /// delete has to know: it removes the rows by the object they are under.
    /// </summary>
    [Fact]
    public void ALinkedObjectWhoseSaveFailedStillKnowsItsPartsAreStoredElsewhere()
    {
        SceneObjectGroup sog = SavedObject();
        SceneObjectGroup other = SavedObject();
        sog.LinkToGroup(other);
        Assert.True(sog.GroupContainsForeignPrims);

        m_store.RefuseObjects = true;
        Backup();
        Assert.True(sog.GroupContainsForeignPrims);

        m_store.RefuseObjects = false;
        Backup();
        Assert.False(sog.GroupContainsForeignPrims);
    }

    /// <summary>The backup that runs all the time waits before it tries again, as it waits after a change.</summary>
    [Fact]
    public void AFailedSaveIsNotTriedAgainAtOnce()
    {
        SceneObjectGroup sog = SavedObject();
        sog.HasGroupChanged = true;
        m_store.RefuseObjects = true;
        Backup();

        m_scene.EventManager.TriggerOnBackup(m_store, false);
        Assert.Equal(1, m_store.Refused);

        m_scene.m_dontPersistBefore = -1;
        m_scene.m_persistAfter = -1;
        Backup();   // refused again, and the wait is now over at once
        m_scene.EventManager.TriggerOnBackup(m_store, false);
        Assert.Equal(3, m_store.Refused);
    }

    private SceneObjectGroup SavedObject()
    {
        SceneObjectGroup sog = SceneHelpers.AddSceneObject(m_scene, "object", UUID.Random());
        sog.HasGroupChanged = true;
        Backup();
        Assert.False(sog.HasGroupChanged);
        return sog;
    }

    // As at a shutdown: everything that is still to be saved, whatever the time since it changed
    private void Backup() => m_scene.EventManager.TriggerOnBackup(m_store, true);

    private sealed class RefusingStore : NullDataService, ISimulationDataService
    {
        public bool RefuseObjects, RefuseContents;
        public int Refused;
        public readonly Dictionary<UUID, string> Saved = new();
        public readonly HashSet<UUID> SavedItems = new();

        void ISimulationDataService.StoreObject(SceneObjectGroup obj, UUID regionUUID)
        {
            Refuse(RefuseObjects);
            Saved[obj.UUID] = obj.RootPart.Description;
        }

        void ISimulationDataService.StorePrimInventory(UUID primID, ICollection<TaskInventoryItem> items)
        {
            Refuse(RefuseContents);
            foreach (TaskInventoryItem item in items)
                SavedItems.Add(item.ItemID);
        }

        private void Refuse(bool refuse)
        {
            if (!refuse)
                return;
            Refused++;
            throw new InvalidOperationException("the test's database refuses this");
        }
    }
}
