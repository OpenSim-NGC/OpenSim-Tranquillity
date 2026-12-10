/*
 * Copyright (c) Contributors, http://opensimulator.org/
 * See CONTRIBUTORS.TXT for a full list of copyright holders.
 *
 * Redistribution and use in source and binary forms, with or without
 * modification, are permitted provided that the following conditions are met:
 *     * Redistributions of source code must retain the above copyright
 *       notice, this list of conditions and the following disclaimer.
 *     * Redistributions in binary form must reproduce the above copyright
 *       notice, this list of conditions and the following disclaimer in the
 *       documentation and/or other materials provided with the distribution.
 *     * Neither the name of the OpenSimulator Project nor the
 *       names of its contributors may be used to endorse or promote products
 *       derived from this software without specific prior written permission.
 *
 * THIS SOFTWARE IS PROVIDED BY THE DEVELOPERS ``AS IS'' AND ANY
 * EXPRESS OR IMPLIED WARRANTIES, INCLUDING, BUT NOT LIMITED TO, THE IMPLIED
 * WARRANTIES OF MERCHANTABILITY AND FITNESS FOR A PARTICULAR PURPOSE ARE
 * DISCLAIMED. IN NO EVENT SHALL THE CONTRIBUTORS BE LIABLE FOR ANY
 * DIRECT, INDIRECT, INCIDENTAL, SPECIAL, EXEMPLARY, OR CONSEQUENTIAL DAMAGES
 * (INCLUDING, BUT NOT LIMITED TO, PROCUREMENT OF SUBSTITUTE GOODS OR SERVICES;
 * LOSS OF USE, DATA, OR PROFITS; OR BUSINESS INTERRUPTION) HOWEVER CAUSED AND
 * ON ANY THEORY OF LIABILITY, WHETHER IN CONTRACT, STRICT LIABILITY, OR TORT
 * (INCLUDING NEGLIGENCE OR OTHERWISE) ARISING IN ANY WAY OUT OF THE USE OF THIS
 * SOFTWARE, EVEN IF ADVISED OF THE POSSIBILITY OF SUCH DAMAGE.
 */

using OpenMetaverse;
using OpenSim.Framework;
using OpenSim.Tests.Common;
using Xunit;

namespace OpenSim.Region.Framework.Scenes.Tests;

/// <summary>
/// A prim's inventory lock (TaskInventoryDictionary) is not re-entrant: a thread that holds the write lock and asks
/// for it again, for reading or writing, gives up its hold and logs "already holds the write lock". So nothing that
/// can read the inventory may be called while an inventory writer holds the lock. These tests check that the changed
/// event, which script engines answer by reading the prim, goes out after the lock is released.
/// </summary>
public class TaskInventoryLockTests : OpenSimTestCase
{
    private readonly TestScene m_scene;
    private readonly SceneObjectPart m_part;
    private readonly TaskInventoryItem m_script;
    private readonly TaskInventoryItem m_otherScript;
    private readonly TaskInventoryItem m_notecard;

    public TaskInventoryLockTests()
    {
        m_scene = new SceneHelpers().SetupScene();
        UUID owner = TestHelpers.ParseTail(0x1);
        SceneObjectGroup group = SceneHelpers.AddSceneObject(m_scene, 1, owner, "inv-lock-", 0x10);
        m_part = group.RootPart;
        m_script = TaskInventoryHelpers.AddScript(m_scene.AssetService, m_part, "a", "default { changed(integer c) { } }");
        m_otherScript = TaskInventoryHelpers.AddScript(m_scene.AssetService, m_part, "b", "default { changed(integer c) { } }");
        m_notecard = TaskInventoryHelpers.AddNotecard(
            m_scene.AssetService, m_part, "note", TestHelpers.ParseTail(0x50), TestHelpers.ParseTail(0x51), "text");
        // The changed event is only fired for a prim with a script that handles it
        m_part.SetScriptEvents(m_script.ItemID, (ulong)scriptEvents.changed);
    }

    /// <summary>Record, in each changed event, whether this thread held the lock and what reading the prim gave.</summary>
    private List<(bool Held, TaskInventoryItem Read)> WatchChanged()
    {
        var seen = new List<(bool, TaskInventoryItem)>();
        m_scene.EventManager.OnScriptChangedEvent += (localID, change, data) =>
            seen.Add((m_part.TaskInventory.IsWriteLockedByMe(), m_part.Inventory.GetInventoryItem(m_script.ItemID)));
        return seen;
    }

    [Fact]
    public void UpdateFiresChangedAfterTheLockIsReleased()
    {
        var seen = WatchChanged();
        TaskInventoryItem update = (TaskInventoryItem)m_notecard.Clone();
        update.Description = "changed";

        Assert.True(m_part.Inventory.UpdateInventoryItem(update));

        var (held, read) = Assert.Single(seen);
        Assert.False(held);
        Assert.Same(m_script, read);
        Assert.False(m_part.TaskInventory.IsWriteLockedByMe());
        Assert.Equal("changed", m_part.Inventory.GetInventoryItem(m_notecard.ItemID).Description);
    }

    [Fact]
    public void UpdateOfAMissingItemReleasesTheLock()
    {
        var seen = WatchChanged();
        TaskInventoryItem stranger = (TaskInventoryItem)m_notecard.Clone();
        stranger.ItemID = TestHelpers.ParseTail(0x99);

        Assert.False(m_part.Inventory.UpdateInventoryItem(stranger));

        Assert.Empty(seen);
        Assert.False(m_part.TaskInventory.IsWriteLockedByMe());
    }

    [Fact]
    public void RemoveFiresChangedAfterTheLockIsReleased()
    {
        var seen = WatchChanged();

        Assert.Equal((int)InventoryType.Notecard, m_part.Inventory.RemoveInventoryItem(m_notecard.ItemID));

        var (held, read) = Assert.Single(seen);
        Assert.False(held);
        Assert.Same(m_script, read);
        Assert.False(m_part.TaskInventory.IsWriteLockedByMe());
        Assert.Null(m_part.Inventory.GetInventoryItem(m_notecard.ItemID));
    }

    /// <summary>
    /// Script engines are told of a script's removal while the lock is still held: they rely on the removal and
    /// the call being one step to anything that takes the lock (PhloxEngine.OnRemoveScript).
    /// </summary>
    [Fact]
    public void RemovingAScriptTellsTheEnginesUnderTheLockAndThenFiresChanged()
    {
        var seen = WatchChanged();
        var removals = new List<(UUID Item, bool Held)>();
        m_scene.EventManager.OnRemoveScript += (localID, itemID) =>
            removals.Add((itemID, m_part.TaskInventory.IsWriteLockedByMe()));

        Assert.Equal((int)InventoryType.LSL, m_part.Inventory.RemoveInventoryItem(m_otherScript.ItemID));

        Assert.Equal((m_otherScript.ItemID, true), Assert.Single(removals));
        Assert.False(Assert.Single(seen).Held);
        Assert.False(m_part.TaskInventory.IsWriteLockedByMe());
    }

    [Fact]
    public void RemoveOfAMissingItemReleasesTheLock()
    {
        Assert.Equal(-1, m_part.Inventory.RemoveInventoryItem(TestHelpers.ParseTail(0x99)));
        Assert.False(m_part.TaskInventory.IsWriteLockedByMe());
    }

    [Fact]
    public void RestoreSkipsANullEntryAndReleasesTheLock()
    {
        var note = new TaskInventoryItem { ItemID = TestHelpers.ParseTail(0x60), Name = "restored", InvType = (int)InventoryType.Notecard };

        m_part.Inventory.RestoreInventoryItems(new List<TaskInventoryItem> { null, note });

        Assert.False(m_part.TaskInventory.IsWriteLockedByMe());
        Assert.Same(note, m_part.Inventory.GetInventoryItem(note.ItemID));
    }

    [Fact]
    public void OwnerAndGroupChangesReleaseTheLock()
    {
        m_part.Inventory.ChangeInventoryOwner(TestHelpers.ParseTail(0x2));
        Assert.False(m_part.TaskInventory.IsWriteLockedByMe());
        Assert.Equal(TestHelpers.ParseTail(0x2), m_part.Inventory.GetInventoryItem(m_notecard.ItemID).OwnerID);

        m_part.Inventory.ChangeInventoryGroup(TestHelpers.ParseTail(0x3));
        Assert.False(m_part.TaskInventory.IsWriteLockedByMe());
        Assert.Equal(TestHelpers.ParseTail(0x3), m_part.Inventory.GetInventoryItem(m_notecard.ItemID).GroupID);
    }
}
