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
using OpenSim.Region.CoreModules.Avatar.Attachments;
using OpenSim.Region.CoreModules.World.Permissions;
using OpenSim.Region.Framework.Scenes;
using OpenSim.Services.Interfaces;
using OpenSim.Tests.Common;

using Xunit;

using PermissionMask = OpenSim.Framework.PermissionMask;

namespace OpenSim.Region.CoreModules.Framework.InventoryAccess.Tests;

/// <summary>
/// A no-copy item in a user's inventory is used once: rezzed, worn or dropped by one request, and only after it has
/// been removed from inventory where the operation uses it up.
/// </summary>
public class NoCopyItemUseTests : OpenSimTestCase
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(30);

    private const uint NoCopy = (uint)(PermissionMask.Move | PermissionMask.Modify | PermissionMask.Transfer);
    private const uint Copyable = NoCopy | (uint)PermissionMask.Copy;

    private readonly Scene m_scene;
    private readonly ScenePresence m_sp;
    private readonly BasicInventoryAccessModule m_iam = new();
    private readonly InventoryServiceGate m_gate;

    public NoCopyItemUseTests()
    {
        IConfigSource config = new IniConfigSource();
        config.AddConfig("Modules").Set("InventoryAccessModule", "BasicInventoryAccessModule");
        m_scene = new SceneHelpers().SetupScene();
        SceneHelpers.SetupSceneModules(m_scene, config, new DefaultPermissionsModule(), new AttachmentsModule(), m_iam);

        UserAccount user = UserAccountHelpers.CreateUserWithInventory(m_scene, TestHelpers.ParseTail(0x1));
        m_sp = SceneHelpers.AddScenePresence(m_scene, user);
        m_gate = InventoryServiceGate.Install(m_scene);
    }

    private InventoryItemBase AddObjectItem(string name, uint perms)
    {
        SceneObjectGroup so = SceneHelpers.CreateSceneObject(1, m_sp.UUID, name, 0x100);
        // The object carries the same permissions as its item, as it does after a take.
        foreach (SceneObjectPart part in so.Parts)
            part.BaseMask = part.OwnerMask = part.NextOwnerMask = perms;
        AssetBase asset = AssetHelpers.CreateAsset(UUID.Random(), so);
        m_scene.AssetService.Store(asset);

        InventoryItemBase item = new()
        {
            ID = UUID.Random(),
            Name = name,
            Owner = m_sp.UUID,
            CreatorId = m_sp.UUID.ToString(),
            AssetID = asset.FullID,
            AssetType = (int)AssetType.Object,
            InvType = (int)InventoryType.Object,
            Folder = m_scene.InventoryService.GetFolderForType(m_sp.UUID, FolderType.Object).ID,
            BasePermissions = perms,
            CurrentPermissions = perms,
            NextPermissions = perms,
        };
        Assert.True(m_scene.AddInventoryItem(item));
        return item;
    }

    private SceneObjectGroup Rez(UUID itemId)
        => m_iam.RezObject(m_sp.ControllingClient, itemId, UUID.Zero, new Vector3(128, 128, 30), new Vector3(128, 128, 30),
            UUID.Zero, 1, false, false, false, UUID.Zero, false);

    private int InWorld(string name)
        => m_scene.GetSceneObjectGroups().Count(g => g.Name == name && !g.IsAttachment);

    private int Worn(UUID itemId)
        => m_sp.GetAttachments().Count(g => g.FromItemID == itemId);

    private bool InInventory(UUID itemId)
        => m_scene.InventoryService.GetItem(m_sp.UUID, itemId) is not null;

    /// <summary>
    /// Run two calls of <paramref name="use"/> for one item, with both known to have reached their first read of the
    /// item before either goes on (or one to have been refused before it read the item).
    /// </summary>
    private async Task<T[]> RunTogether<T>(UUID itemId, Func<T> use)
    {
        m_gate.HoldReads(itemId, 2);
        Task<T> first = Task.Run(use, TestContext.Current.CancellationToken);
        Task<T> second = Task.Run(use, TestContext.Current.CancellationToken);
        bool met = SpinWait.SpinUntil(() => m_gate.Arrived >= 2 || first.IsCompleted || second.IsCompleted, Timeout);
        m_gate.Open();
        Assert.True(met, "neither request reached the item");
        return await Task.WhenAll(first, second).WaitAsync(Timeout, TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task RezObject_TwoRequestsForOneNoCopyItem_RezzesOneObject()
    {
        InventoryItemBase item = AddObjectItem("nocopy-rez", NoCopy);

        SceneObjectGroup[] rezzed = await RunTogether(item.ID, () => Rez(item.ID));

        Assert.Equal(1, rezzed.Count(r => r is not null));
        Assert.Equal(1, InWorld(item.Name));
        Assert.False(InInventory(item.ID));
    }

    [Fact]
    public async Task RezObject_TwoRequestsForOneCopyableItem_RezzesBoth()
    {
        InventoryItemBase item = AddObjectItem("copy-rez", Copyable);

        SceneObjectGroup[] rezzed = await RunTogether(item.ID, () => Rez(item.ID));

        Assert.Equal(2, rezzed.Count(r => r is not null));
        Assert.Equal(2, InWorld(item.Name));
        Assert.True(InInventory(item.ID));
    }

    [Fact]
    public void RezObject_NoCopyItemThatCannotBeRemoved_IsRefused()
    {
        InventoryItemBase item = AddObjectItem("nocopy-stuck", NoCopy);
        m_gate.FailDeletes = true;

        SceneObjectGroup rezzed = Rez(item.ID);

        Assert.Null(rezzed);
        Assert.Equal(0, InWorld(item.Name));
        Assert.True(InInventory(item.ID));
    }

    [Fact]
    public async Task RezSingleAttachmentFromInventory_TwoRequestsForOneItem_WearsOneObject()
    {
        InventoryItemBase item = AddObjectItem("nocopy-wear", NoCopy);
        uint appendToChest = 0x80 | (uint)AttachmentPoint.Chest;

        ISceneEntity[] worn = await RunTogether(item.ID,
            () => m_scene.AttachmentsModule.RezSingleAttachmentFromInventory(m_sp, item.ID, appendToChest));

        Assert.Equal(1, worn.Count(w => w is not null));
        Assert.Equal(1, Worn(item.ID));
        Assert.True(InInventory(item.ID));
    }

    [Fact]
    public void DetachSingleAttachmentToGround_NoCopyItemThatCannotBeRemoved_StaysAttached()
    {
        InventoryItemBase item = AddObjectItem("nocopy-drop", NoCopy);
        var so = (SceneObjectGroup)m_scene.AttachmentsModule.RezSingleAttachmentFromInventory(
            m_sp, item.ID, (uint)AttachmentPoint.Chest);
        Assert.NotNull(so);
        m_gate.FailDeletes = true;

        m_scene.AttachmentsModule.DetachSingleAttachmentToGround(m_sp, so.LocalId);

        Assert.Equal(m_sp.UUID, so.AttachedAvatar);
        Assert.Equal(1, Worn(item.ID));
        Assert.Equal(0, InWorld(item.Name));
        Assert.True(InInventory(item.ID));
    }

    [Fact]
    public void DetachSingleAttachmentToGround_NoCopyItemAlreadyRezzed_StaysAttached()
    {
        InventoryItemBase item = AddObjectItem("nocopy-worn-rez", NoCopy);
        var so = (SceneObjectGroup)m_scene.AttachmentsModule.RezSingleAttachmentFromInventory(
            m_sp, item.ID, (uint)AttachmentPoint.Chest);
        Assert.NotNull(so);
        Assert.NotNull(Rez(item.ID));
        Assert.False(InInventory(item.ID));

        m_scene.AttachmentsModule.DetachSingleAttachmentToGround(m_sp, so.LocalId);

        Assert.Equal(m_sp.UUID, so.AttachedAvatar);
        Assert.Equal(1, InWorld(item.Name));
    }

    [Fact]
    public void DetachSingleAttachmentToGround_CopyableItem_IsDroppedAndRemovedFromInventory()
    {
        InventoryItemBase item = AddObjectItem("copy-drop", Copyable);
        var so = (SceneObjectGroup)m_scene.AttachmentsModule.RezSingleAttachmentFromInventory(
            m_sp, item.ID, (uint)AttachmentPoint.Chest);
        Assert.NotNull(so);

        m_scene.AttachmentsModule.DetachSingleAttachmentToGround(m_sp, so.LocalId);

        Assert.Equal(UUID.Zero, so.AttachedAvatar);
        Assert.Equal(1, InWorld(item.Name));
        Assert.False(InInventory(item.ID));
    }

    [Fact]
    public void DetachSingleAttachmentToGround_NoCopyItem_IsDroppedAndRemovedFromInventory()
    {
        InventoryItemBase item = AddObjectItem("nocopy-drop-ok", NoCopy);
        var so = (SceneObjectGroup)m_scene.AttachmentsModule.RezSingleAttachmentFromInventory(
            m_sp, item.ID, (uint)AttachmentPoint.Chest);
        Assert.NotNull(so);

        m_scene.AttachmentsModule.DetachSingleAttachmentToGround(m_sp, so.LocalId);

        Assert.Equal(UUID.Zero, so.AttachedAvatar);
        Assert.Equal(1, InWorld(item.Name));
        Assert.False(InInventory(item.ID));
    }
}
