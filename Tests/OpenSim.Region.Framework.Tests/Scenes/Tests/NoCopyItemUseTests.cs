/*
 * Copyright (c) 2026, Tranquillity - OpenSimulator NGC
 * Utopia Skye LLC
 *
 * This Source Code Form is subject to the terms of the
 * Mozilla Public License, v. 2.0. If a copy of the MPL was not distributed
 * with this file, You can obtain one at http://mozilla.org/MPL/2.0/.
 */

using Nini.Config;

using OpenMetaverse;

using OpenSim.Framework;
using OpenSim.Region.CoreModules.Framework.InventoryAccess;
using OpenSim.Region.CoreModules.World.Permissions;
using OpenSim.Region.Framework.Scenes;
using OpenSim.Tests.Common;

using PermissionMask = OpenSim.Framework.PermissionMask;

namespace OpenSim.Region.Framework.Tests;

/// <summary>
/// A no-copy item is used once: given away by one request, or rezzed from a prim's inventory by one request, and only
/// after it has been removed from the inventory it came from.
/// </summary>
public class NoCopyItemUseTests : OpenSimTestCase
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(30);

    private const uint NoCopy = (uint)(PermissionMask.Move | PermissionMask.Modify | PermissionMask.Transfer);
    private const uint Copyable = NoCopy | (uint)PermissionMask.Copy;

    private readonly Scene m_scene;
    private readonly UUID m_sender = TestHelpers.ParseTail(0x1);
    private readonly UUID m_recipient = TestHelpers.ParseTail(0x2);
    private readonly InventoryServiceGate m_gate;

    public NoCopyItemUseTests()
    {
        IConfigSource config = new IniConfigSource();
        config.AddConfig("Modules").Set("InventoryAccessModule", "BasicInventoryAccessModule");
        m_scene = new SceneHelpers().SetupScene();
        SceneHelpers.SetupSceneModules(m_scene, config, new DefaultPermissionsModule(), new BasicInventoryAccessModule());

        UserAccountHelpers.CreateUserWithInventory(m_scene, m_sender);
        UserAccountHelpers.CreateUserWithInventory(m_scene, m_recipient);
        m_gate = InventoryServiceGate.Install(m_scene);
    }

    private InventoryItemBase AddObjectItem(string name, uint perms)
    {
        SceneObjectGroup so = SceneHelpers.CreateSceneObject(1, m_sender, name, 0x100);
        // The object carries the same permissions as its item, as it does after a take.
        foreach (SceneObjectPart part in so.Parts)
            part.BaseMask = part.OwnerMask = part.NextOwnerMask = perms;
        AssetBase asset = AssetHelpers.CreateAsset(UUID.Random(), so);
        m_scene.AssetService.Store(asset);

        InventoryItemBase item = new()
        {
            ID = UUID.Random(),
            Name = name,
            Owner = m_sender,
            CreatorId = m_sender.ToString(),
            AssetID = asset.FullID,
            AssetType = (int)AssetType.Object,
            InvType = (int)InventoryType.Object,
            Folder = m_scene.InventoryService.GetFolderForType(m_sender, FolderType.Object).ID,
            BasePermissions = perms,
            CurrentPermissions = perms,
            NextPermissions = perms,
        };
        Assert.True(m_scene.AddInventoryItem(item));
        return item;
    }

    private int ItemsNamed(UUID owner, string name)
        => m_scene.InventoryService
            .GetFolderItems(owner, m_scene.InventoryService.GetFolderForType(owner, FolderType.Object).ID)
            .Count(i => i.Name == name);

    private InventoryItemBase Give(UUID itemId)
        => m_scene.GiveInventoryItem(m_recipient, m_sender, itemId, out string _);

    [Fact]
    public async Task GiveInventoryItem_TwoRequestsForOneNoCopyItem_GivesOneCopy()
    {
        InventoryItemBase item = AddObjectItem("nocopy-give", NoCopy);

        m_gate.HoldReads(item.ID, 2);
        Task<InventoryItemBase> first = Task.Run(() => Give(item.ID), TestContext.Current.CancellationToken);
        Task<InventoryItemBase> second = Task.Run(() => Give(item.ID), TestContext.Current.CancellationToken);
        bool met = SpinWait.SpinUntil(() => m_gate.Arrived >= 2 || first.IsCompleted || second.IsCompleted, Timeout);
        m_gate.Open();
        Assert.True(met, "neither request reached the item");
        InventoryItemBase[] given = await Task.WhenAll(first, second).WaitAsync(Timeout, TestContext.Current.CancellationToken);

        Assert.Equal(1, given.Count(g => g is not null));
        Assert.Equal(1, ItemsNamed(m_recipient, item.Name));
        Assert.Equal(0, ItemsNamed(m_sender, item.Name));
    }

    [Fact]
    public void GiveInventoryItem_NoCopyItemThatCannotBeRemoved_IsRefused()
    {
        InventoryItemBase item = AddObjectItem("nocopy-give-stuck", NoCopy);
        m_gate.FailDeletes = true;

        InventoryItemBase given = m_scene.GiveInventoryItem(m_recipient, m_sender, item.ID, out string message);

        Assert.Null(given);
        Assert.NotNull(message);
        Assert.Equal(0, ItemsNamed(m_recipient, item.Name));
        Assert.Equal(1, ItemsNamed(m_sender, item.Name));
    }

    [Fact]
    public void GiveInventoryItem_NoCopyItem_MovesToTheRecipient()
    {
        InventoryItemBase item = AddObjectItem("nocopy-give-ok", NoCopy);

        InventoryItemBase given = Give(item.ID);

        Assert.NotNull(given);
        Assert.Equal(1, ItemsNamed(m_recipient, item.Name));
        Assert.Equal(0, ItemsNamed(m_sender, item.Name));
    }

    [Fact]
    public void GiveInventoryItem_CopyableItemWhenDeletesFail_IsGiven()
    {
        InventoryItemBase item = AddObjectItem("copy-give", Copyable);
        m_gate.FailDeletes = true;

        InventoryItemBase given = Give(item.ID);

        Assert.NotNull(given);
        Assert.Equal(1, ItemsNamed(m_recipient, item.Name));
        Assert.Equal(1, ItemsNamed(m_sender, item.Name));
    }

    private (SceneObjectPart host, TaskInventoryItem item) AddPrimWithObjectItem(string name, uint perms)
    {
        SceneObjectGroup host = SceneHelpers.AddSceneObject(m_scene, 1, m_sender, "host", 0x200);
        SceneObjectGroup content = SceneHelpers.CreateSceneObject(1, m_sender, name, 0x300);
        AssetBase asset = AssetHelpers.CreateAsset(UUID.Random(), content);
        m_scene.AssetService.Store(asset);

        TaskInventoryItem item = new()
        {
            Name = name,
            ItemID = UUID.Random(),
            AssetID = asset.FullID,
            OwnerID = m_sender,
            Type = (int)AssetType.Object,
            InvType = (int)InventoryType.Object,
            BasePermissions = perms,
            CurrentPermissions = perms,
            NextPermissions = perms,
        };
        host.RootPart.Inventory.AddInventoryItem(item, true);
        return (host.RootPart, item);
    }

    private int InWorld(string name)
        => m_scene.GetSceneObjectGroups().Count(g => g.Name == name);

    /// <summary>
    /// llRezObject finds the item and then rezzes it on another thread, so a second rez can hold the item after the
    /// first has removed it from the prim.
    /// </summary>
    [Fact]
    public void RezObject_NoCopyTaskItemAlreadyRezzed_IsRefused()
    {
        var (host, item) = AddPrimWithObjectItem("nocopy-task", NoCopy);
        Vector3 pos = host.AbsolutePosition + new Vector3(1, 0, 0);

        List<SceneObjectGroup> first = m_scene.RezObject(host, item, pos, null, Vector3.Zero, 0, false);
        List<SceneObjectGroup> second = m_scene.RezObject(host, item, pos, null, Vector3.Zero, 0, false);

        Assert.NotNull(first);
        Assert.Null(second);
        Assert.Equal(1, InWorld(item.Name));
        Assert.Null(host.Inventory.GetInventoryItem(item.ItemID));
    }

    [Fact]
    public void ScriptRezObject_NoCopyTaskItemAlreadyRezzed_IsRefused()
    {
        var (host, item) = AddPrimWithObjectItem("nocopy-task-params", NoCopy);
        Vector3 pos = host.AbsolutePosition + new Vector3(1, 0, 0);

        SceneObjectGroup first = m_scene.ScriptRezObject(host, item, UUID.Random(), pos, null, Vector3.Zero, 0, false);
        SceneObjectGroup second = m_scene.ScriptRezObject(host, item, UUID.Random(), pos, null, Vector3.Zero, 0, false);

        Assert.NotNull(first);
        Assert.Null(second);
        Assert.Equal(1, InWorld(item.Name));
    }

    [Fact]
    public void RezObject_CopyableTaskItemTwice_RezzesBoth()
    {
        var (host, item) = AddPrimWithObjectItem("copy-task", Copyable);
        Vector3 pos = host.AbsolutePosition + new Vector3(1, 0, 0);

        Assert.NotNull(m_scene.RezObject(host, item, pos, null, Vector3.Zero, 0, false));
        Assert.NotNull(m_scene.RezObject(host, item, pos, null, Vector3.Zero, 0, false));

        Assert.Equal(2, InWorld(item.Name));
        Assert.NotNull(host.Inventory.GetInventoryItem(item.ItemID));
    }
}
