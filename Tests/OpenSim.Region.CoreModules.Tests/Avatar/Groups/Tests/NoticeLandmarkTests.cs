/* Copyright (c) 2026 Darkhearts
 *
 * This Source Code Form is subject to the terms of the Mozilla Public
 * License, v. 2.0. If a copy of the MPL was not distributed with this
 * file, You can obtain one at https://mozilla.org/MPL/2.0/.
 */
using System.Reflection;
using OpenMetaverse;
using OpenSim.Framework;
using OpenSim.Tests.Common;
using Xunit;
using V2 = OpenSim.Groups;
using Legacy = OpenSim.Region.OptionalModules.Avatar.XmlRpcGroups;
using Mask = OpenSim.Framework.PermissionMask;

namespace OpenSim.Region.CoreModules.Avatar.Groups.Tests;

public class NoticeLandmarkTests : OpenSimTestCase
{
    [Theory]
    [InlineData(false, false, true)]
    [InlineData(true, false, true)]
    [InlineData(false, true, true)]
    [InlineData(true, true, true)]
    [InlineData(false, true, false)]
    [InlineData(true, true, false)]
    [InlineData(true, true, true, false)]
    [InlineData(false, true, true, false)]
    public void OnInstantMessage_NoticeResponse_PreservesSourceItem(bool legacy, bool accept, bool copyable, bool transferable = true)
    {
        var scene = new SceneHelpers().SetupScene();
        var sender = UserAccountHelpers.CreateUserWithInventory(scene, 1);
        var recipient = UserAccountHelpers.CreateUserWithInventory(scene, 2);
        var client = (TestClient)SceneHelpers.AddScenePresence(scene, recipient).ControllingClient;
        var inventory = scene.InventoryService;
        var item = new InventoryItemBase(UUID.Random(), sender.PrincipalID)
        {
            Folder = inventory.GetFolderForType(sender.PrincipalID, FolderType.Landmark).ID,
            AssetID = UUID.Random(), Name = "Entrance", CreatorId = sender.PrincipalID.ToString(),
            AssetType = (int)AssetType.Landmark, InvType = (int)InventoryType.Landmark,
            BasePermissions = (uint)Mask.All, NextPermissions = (uint)Mask.Transfer
        };
        item.CurrentPermissions |= (uint)(Mask.Copy | Mask.Transfer);
        if (!copyable)
            item.CurrentPermissions &= ~(uint)Mask.Copy;
        if (!transferable)
            item.CurrentPermissions &= ~(uint)Mask.Transfer;
        Assert.True(inventory.AddItem(item));
        var originalFolder = item.Folder;
        var destination = inventory.GetFolderForType(recipient.PrincipalID, FolderType.Landmark);
        scene.Permissions.OnBypassPermissions += () => false;
        object module;
        object store;
        int lookups = 0;
        if (legacy)
        {
            var notice = new Legacy.GroupNoticeInfo { BinaryBucket = new byte[50] };
            sender.PrincipalID.GetBytes().CopyTo(notice.BinaryBucket, 18);
            item.ID.GetBytes().CopyTo(notice.BinaryBucket, 34);
            module = new Legacy.GroupsModule();
            store = StubProxy.Create<Legacy.IGroupsServicesConnector>((method, _) =>
            {
                lookups++;
                return (method.Name == "GetGroupNotice", notice);
            });
        }
        else
        {
            var notice = new V2.GroupNoticeInfo();
            notice.noticeData.AttachmentOwnerID = sender.PrincipalID.ToString();
            notice.noticeData.AttachmentItemID = item.ID;
            notice.noticeData.HasAttachment = true;
            module = new V2.GroupsModule();
            store = StubProxy.Create<V2.IGroupsServicesConnector>((method, _) =>
            {
                lookups++;
                return (method.Name == "GetGroupNotice", notice);
            });
        }
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
        module.GetType().GetField("m_groupData", flags)!.SetValue(module, store);
        var im = new GridInstantMessage
        {
            dialog = (byte)(accept ? InstantMessageDialog.GroupNoticeInventoryAccepted
                                    : InstantMessageDialog.GroupNoticeInventoryDeclined),
            imSessionID = Guid.NewGuid(), binaryBucket = destination.ID.GetBytes()
        };
        module.GetType().GetMethod("OnInstantMessage", flags)!.Invoke(module, new object[] { client, im });
        var original = inventory.GetItem(sender.PrincipalID, item.ID);
        Assert.NotNull(original);
        Assert.Equal(originalFolder, original.Folder);
        Assert.Equal(sender.PrincipalID, original.Owner);
        Assert.Equal(accept ? 1 : 0, lookups);
        var delivered = inventory.GetFolderContent(recipient.PrincipalID, destination.ID).Items;
        if (accept && copyable && transferable)
        {
            var copy = Assert.Single(delivered);
            Assert.NotEqual(item.ID, copy.ID);
            Assert.Equal(item.AssetID, copy.AssetID);
            Assert.Equal(recipient.PrincipalID, copy.Owner);
        }
        else Assert.Empty(delivered);
    }
}
