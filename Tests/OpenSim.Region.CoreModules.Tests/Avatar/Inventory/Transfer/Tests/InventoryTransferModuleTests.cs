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
using Nini.Config;
using Xunit;

using OpenSim.Framework;
using OpenSim.Region.CoreModules.Avatar.InstantMessage;
using OpenSim.Region.CoreModules.Framework.InventoryAccess;
using OpenSim.Region.Framework.Interfaces;
using OpenSim.Region.Framework.Scenes;
using OpenSim.Services.Interfaces;
using OpenSim.Tests.Common;

namespace OpenSim.Region.CoreModules.Avatar.Inventory.Transfer.Tests;

public class InventoryTransferModuleTests : OpenSimTestCase
{
    protected TestScene m_scene = null!;

    private readonly RecordingTransfer m_router = new();

    public override void SetUp()
    {
        base.SetUp();

        IConfigSource config = new IniConfigSource();
        config.AddConfig("Messaging");
        config.Configs["Messaging"].Set("InventoryTransferModule", "InventoryTransferModule");

        m_scene = new SceneHelpers().SetupScene();
        m_scene.RegisterModuleInterface<IMessageTransferModule>(m_router);
        SceneHelpers.SetupSceneModules(m_scene, config, new InventoryTransferModule());
    }

    private sealed class DuringAssetTransfer(Action<InventoryItemBase> onTransfer) : BasicInventoryAccessModule
    {
        public override void TransferInventoryAssets(InventoryItemBase item, UUID sender, UUID receiver)
        {
            onTransfer(item);
        }
    }

    private sealed class RecordingTransfer : MessageTransferModule
    {
        public List<GridInstantMessage> Offers { get; } = new();

        public override void SendInstantMessage(GridInstantMessage im, MessageResultNotification result, bool ToRootOnly = false)
        {
            Offers.Add(im);
            result(true);
        }
    }

    [Theory]
    [InlineData(false, false, false)]
    [InlineData(true, false, false)]
    [InlineData(false, true, false)]
    [InlineData(true, true, false)]
    [InlineData(false, false, true)]
    public void OfferUsesCurrentSessionAfterAssetTransfer(bool folder, bool reconnect, bool senderLeaves)
    {
        UserAccount sender = UserAccountHelpers.CreateUserWithInventory(m_scene, 1);
        UserAccount recipient = UserAccountHelpers.CreateUserWithInventory(m_scene, 2);
        TestClient giver = (TestClient)SceneHelpers.AddScenePresence(m_scene, sender).ControllingClient;
        ScenePresence original = SceneHelpers.AddScenePresence(m_scene, recipient);
        TestClient previous = (TestClient)original.ControllingClient;
        List<GridInstantMessage> localOffers = new();
        previous.OnReceivedInstantMessage += _ => Assert.Fail("The old session received an offer");

        // Reproduce logout inside the synchronous asset copy, without timers or network calls.
        m_scene.RegisterModuleInterface<IInventoryAccessModule>(new DuringAssetTransfer(copy =>
        {
            previous.Logout();
            Assert.Null(original.ControllingClient);
            if (senderLeaves)
                giver.Logout();
            if (reconnect)
            {
                ScenePresence current = SceneHelpers.AddScenePresence(m_scene, recipient);
                ((TestClient)current.ControllingClient).OnReceivedInstantMessage += localOffers.Add;
            }
        }));

        UUID itemId = UUID.Random();
        UUID sourceId = itemId;
        if (folder)
            sourceId = UserInventoryHelpers.CreateInventoryFolder(m_scene.InventoryService, sender.PrincipalID, "Gift", true).ID;

        InventoryItemBase item = UserInventoryHelpers.CreateInventoryItem(
            m_scene, "Box", itemId, UUID.Random(), sender.PrincipalID, InventoryType.Object);
        if (folder)
        {
            item.Folder = sourceId;
            Assert.True(m_scene.InventoryService.MoveItems(sender.PrincipalID, new List<InventoryItemBase> { item }));
        }

        byte[] bucket = new byte[folder ? 34 : 17];
        bucket[0] = (byte)(folder ? AssetType.Folder : AssetType.Object);
        sourceId.ToBytes(bucket, 1);
        if (folder)
        {
            bucket[17] = (byte)AssetType.Object;
            itemId.ToBytes(bucket, 18);
        }

        giver.HandleImprovedInstantMessage(new GridInstantMessage(
            m_scene, sender.PrincipalID, giver.Name, recipient.PrincipalID,
            (byte)InstantMessageDialog.InventoryOffered, false, "gift", UUID.Random(),
            false, Vector3.Zero, bucket, true));

        Assert.Empty(reconnect ? m_router.Offers : localOffers);
        GridInstantMessage offer = Assert.Single(reconnect ? localOffers : m_router.Offers);
        UUID copyId = new UUID(offer.binaryBucket, 1);
        Assert.Equal(copyId.Guid, offer.imSessionID);
        Assert.NotEqual(sourceId, copyId);
        Assert.Equal(bucket[0], offer.binaryBucket[0]);
        Assert.Equal(17, offer.binaryBucket.Length);
        InventoryItemBase received = UserInventoryHelpers.GetInventoryItem(
            m_scene.InventoryService, recipient.PrincipalID, folder ? "Gift/Box" : "Objects/Box");
        Assert.Equal(item.AssetID, received.AssetID);
        Assert.Equal(copyId, folder ? received.Folder : received.ID);
        Assert.Single(m_scene.InventoryService.GetFolderContent(recipient.PrincipalID, received.Folder).Items);
    }

    [Fact]
    public void MissingRecipientInventoryKeepsNoCopyOriginal()
    {
        UserAccount sender = UserAccountHelpers.CreateUserWithInventory(m_scene, 1);
        InventoryItemBase item = UserInventoryHelpers.CreateInventoryItem(
            m_scene, "Box", sender.PrincipalID, InventoryType.Object);
        item.CurrentPermissions &= ~(uint)OpenMetaverse.PermissionMask.Copy;
        Assert.True(m_scene.InventoryService.UpdateItem(item));
        m_scene.Permissions.OnBypassPermissions += () => false;

        // Invalidate the selected folder during transfer. The recipient has no fallback root.
        m_scene.RegisterModuleInterface<IInventoryAccessModule>(
            new DuringAssetTransfer(pending => pending.Folder = UUID.Zero));
        InventoryItemBase copy = m_scene.GiveInventoryItem(
            UUID.Random(), sender.PrincipalID, item.ID, UUID.Random(), out string message);

        Assert.NotNull(m_scene.InventoryService.GetItem(sender.PrincipalID, item.ID));
        Assert.Null(copy);
        Assert.False(string.IsNullOrEmpty(message));
    }

    private sealed class RefusingInventory(IConfigSource config) :
        OpenSim.Services.InventoryService.XInventoryService(config)
    {
        public UUID Sender;
        public int Deletions;
        public bool Acknowledge;
        public bool RefuseRollback;
        public override bool DeleteItems(UUID owner, List<UUID> ids)
        {
            Deletions++;
            if (owner == Sender) return Acknowledge;
            return !RefuseRollback && base.DeleteItems(owner, ids);
        }
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public void RefusedSourceDeleteReconcilesSavedGift(bool acknowledge, bool refuseRollback)
    {
        var config = new IniConfigSource();
        config.AddConfig("InventoryService").Set("StorageProvider", "OpenSim.Tests.Common.dll");
        var inventory = new RefusingInventory(config) { Acknowledge = acknowledge, RefuseRollback = refuseRollback };
        m_scene.SetInventoryService(inventory);
        var sender = UserAccountHelpers.CreateUserWithInventory(m_scene, 1);
        var recipient = UserAccountHelpers.CreateUserWithInventory(m_scene, 2);
        inventory.Sender = sender.PrincipalID;
        var item = UserInventoryHelpers.CreateInventoryItem(m_scene, "Box", inventory.Sender, InventoryType.Object);
        item.CurrentPermissions &= ~(uint)OpenMetaverse.PermissionMask.Copy;
        Assert.True(inventory.UpdateItem(item));
        m_scene.Permissions.OnBypassPermissions += () => false;

        var gift = m_scene.GiveInventoryItem(recipient.PrincipalID, inventory.Sender, item.ID, out string message);

        Assert.Null(gift);
        Assert.False(string.IsNullOrEmpty(message));
        Assert.Equal(2, inventory.Deletions);
        Assert.NotNull(inventory.GetItem(inventory.Sender, item.ID));
        var copies = UserInventoryHelpers.GetInventoryItems(inventory, recipient.PrincipalID, "Objects/Box");
        if (refuseRollback)
        {
            Assert.Single(copies);
            Assert.Contains("support", message);
        }
        else
            Assert.Empty(copies);
    }

    [Fact]
    public void ConfirmedNoCopyGiveMovesOriginalExactlyOnce()
    {
        UserAccount sender = UserAccountHelpers.CreateUserWithInventory(m_scene, 1);
        UserAccount recipient = UserAccountHelpers.CreateUserWithInventory(m_scene, 2);
        InventoryItemBase item = UserInventoryHelpers.CreateInventoryItem(
            m_scene, "Box", sender.PrincipalID, InventoryType.Object);
        item.CurrentPermissions &= ~(uint)OpenMetaverse.PermissionMask.Copy;
        Assert.True(m_scene.InventoryService.UpdateItem(item));
        m_scene.Permissions.OnBypassPermissions += () => false;

        InventoryItemBase copy = m_scene.GiveInventoryItem(
            recipient.PrincipalID, sender.PrincipalID, item.ID, out string message);

        Assert.Null(message);
        Assert.NotNull(copy);
        Assert.Null(m_scene.InventoryService.GetItem(sender.PrincipalID, item.ID));
        InventoryItemBase saved = Assert.Single(
            m_scene.InventoryService.GetFolderContent(recipient.PrincipalID, copy.Folder).Items);
        Assert.Equal(copy.ID, saved.ID);
        Assert.Equal(item.AssetID, saved.AssetID);
    }

    [Fact]
    public void TestAcceptGivenItem()
    {
//            TestHelpers.EnableLogging();

        UUID initialSessionId = TestHelpers.ParseTail(0x10);
        UUID itemId = TestHelpers.ParseTail(0x100);
        UUID assetId = TestHelpers.ParseTail(0x200);

        UserAccount ua1
            = UserAccountHelpers.CreateUserWithInventory(m_scene, "User", "One", TestHelpers.ParseTail(0x1), "pw");
        UserAccount ua2
            = UserAccountHelpers.CreateUserWithInventory(m_scene, "User", "Two", TestHelpers.ParseTail(0x2), "pw");

        ScenePresence giverSp = SceneHelpers.AddScenePresence(m_scene, ua1);
        TestClient giverClient = (TestClient)giverSp.ControllingClient;

        ScenePresence receiverSp = SceneHelpers.AddScenePresence(m_scene, ua2);
        TestClient receiverClient = (TestClient)receiverSp.ControllingClient;

        // Create the object to test give
        InventoryItemBase originalItem
            = UserInventoryHelpers.CreateInventoryItem(
                m_scene, "givenObj", itemId, assetId, giverSp.UUID, InventoryType.Object);

        byte[] giveImBinaryBucket = new byte[17];
        byte[] itemIdBytes = itemId.GetBytes();
        Array.Copy(itemIdBytes, 0, giveImBinaryBucket, 1, itemIdBytes.Length);

        GridInstantMessage giveIm
            = new GridInstantMessage(
                m_scene,
                giverSp.UUID,
                giverSp.Name,
                receiverSp.UUID,
                (byte)InstantMessageDialog.InventoryOffered,
                false,
                "inventory offered msg",
                initialSessionId,
                false,
                Vector3.Zero,
                giveImBinaryBucket,
                true);

        giverClient.HandleImprovedInstantMessage(giveIm);

        // These details might not all be correct.
        GridInstantMessage acceptIm
            = new GridInstantMessage(
                m_scene,
                receiverSp.UUID,
                receiverSp.Name,
                giverSp.UUID,
                (byte)InstantMessageDialog.InventoryAccepted,
                false,
                "inventory accepted msg",
                initialSessionId,
                false,
                Vector3.Zero,
                null,
                true);

        receiverClient.HandleImprovedInstantMessage(acceptIm);

        // Test for item remaining in the giver's inventory (here we assume a copy item)
        // TODO: Test no-copy items.
        InventoryItemBase originalItemAfterGive
            = UserInventoryHelpers.GetInventoryItem(m_scene.InventoryService, giverSp.UUID, "Objects/givenObj");

        // TODO: Fix this assertion
        // TODO: Assert.Equal(,); - incomplete assertion

        // Test for item successfully making it into the receiver's inventory
        InventoryItemBase receivedItem
            = UserInventoryHelpers.GetInventoryItem(m_scene.InventoryService, receiverSp.UUID, "Objects/givenObj");

        // TODO: Fix this assertion
        Assert.NotEqual(originalItem.ID, receivedItem.ID);

        // Test that on a delete, item still exists and is accessible for the giver.
        m_scene.InventoryService.DeleteItems(receiverSp.UUID, new List<UUID>() { receivedItem.ID });

        InventoryItemBase originalItemAfterDelete
            = UserInventoryHelpers.GetInventoryItem(m_scene.InventoryService, giverSp.UUID, "Objects/givenObj");

        // TODO: Fix this assertion

        // TODO: Test scenario where giver deletes their item first.
    }

    /// <summary>
    /// Test user rejection of a given item.
    /// </summary>
    /// <remarks>
    /// A rejected item still ends up in the user's trash folder.
    /// </remarks>
    [Fact]
    public void TestRejectGivenItem()
    {
//            TestHelpers.EnableLogging();

        UUID initialSessionId = TestHelpers.ParseTail(0x10);
        UUID itemId = TestHelpers.ParseTail(0x100);
        UUID assetId = TestHelpers.ParseTail(0x200);

        UserAccount ua1
            = UserAccountHelpers.CreateUserWithInventory(m_scene, "User", "One", TestHelpers.ParseTail(0x1), "pw");
        UserAccount ua2
            = UserAccountHelpers.CreateUserWithInventory(m_scene, "User", "Two", TestHelpers.ParseTail(0x2), "pw");

        ScenePresence giverSp = SceneHelpers.AddScenePresence(m_scene, ua1);
        TestClient giverClient = (TestClient)giverSp.ControllingClient;

        ScenePresence receiverSp = SceneHelpers.AddScenePresence(m_scene, ua2);
        TestClient receiverClient = (TestClient)receiverSp.ControllingClient;

        // Create the object to test give
        InventoryItemBase originalItem
            = UserInventoryHelpers.CreateInventoryItem(
                m_scene, "givenObj", itemId, assetId, giverSp.UUID, InventoryType.Object);

        GridInstantMessage? receivedIm = null;
        receiverClient.OnReceivedInstantMessage += im => receivedIm = im;

        byte[] giveImBinaryBucket = new byte[17];
        byte[] itemIdBytes = itemId.GetBytes();
        Array.Copy(itemIdBytes, 0, giveImBinaryBucket, 1, itemIdBytes.Length);

        GridInstantMessage giveIm
            = new GridInstantMessage(
                m_scene,
                giverSp.UUID,
                giverSp.Name,
                receiverSp.UUID,
                (byte)InstantMessageDialog.InventoryOffered,
                false,
                "inventory offered msg",
                initialSessionId,
                false,
                Vector3.Zero,
                giveImBinaryBucket,
                true);

        giverClient.HandleImprovedInstantMessage(giveIm);

        // These details might not all be correct.
        // Session ID is now the created item ID (!)
        Assert.NotNull(receivedIm);
        GridInstantMessage rejectIm
            = new GridInstantMessage(
                m_scene,
                receiverSp.UUID,
                receiverSp.Name,
                giverSp.UUID,
                (byte)InstantMessageDialog.InventoryDeclined,
                false,
                "inventory declined msg",
                new UUID(receivedIm.imSessionID),
                false,
                Vector3.Zero,
                null,
                true);

        receiverClient.HandleImprovedInstantMessage(rejectIm);

        // Test for item remaining in the giver's inventory (here we assume a copy item)
        // TODO: Test no-copy items.
        InventoryItemBase originalItemAfterGive
            = UserInventoryHelpers.GetInventoryItem(m_scene.InventoryService, giverSp.UUID, "Objects/givenObj");

        // TODO: Fix this assertion
        // TODO: Assert.Equal(,); - incomplete assertion

        // Test for item successfully making it into the receiver's inventory
        InventoryItemBase receivedItem
            = UserInventoryHelpers.GetInventoryItem(m_scene.InventoryService, receiverSp.UUID, "Trash/givenObj");

        InventoryFolderBase trashFolder
            = m_scene.InventoryService.GetFolderForType(receiverSp.UUID, FolderType.Trash);

        // TODO: Fix this assertion
        Assert.NotEqual(originalItem.ID, receivedItem.ID);
        // TODO: Assert.Equal(,); - incomplete assertion

        // Test that on a delete, item still exists and is accessible for the giver.
        m_scene.InventoryService.PurgeFolder(trashFolder);

        InventoryItemBase originalItemAfterDelete
            = UserInventoryHelpers.GetInventoryItem(m_scene.InventoryService, giverSp.UUID, "Objects/givenObj");

        // TODO: Fix this assertion
    }

    [Fact]
    public void TestAcceptGivenFolder()
    {
        TestHelpers.InMethod();
//            TestHelpers.EnableLogging();

        UUID initialSessionId = TestHelpers.ParseTail(0x10);
        UUID folderId = TestHelpers.ParseTail(0x100);

        UserAccount ua1
            = UserAccountHelpers.CreateUserWithInventory(m_scene, "User", "One", TestHelpers.ParseTail(0x1), "pw");
        UserAccount ua2
            = UserAccountHelpers.CreateUserWithInventory(m_scene, "User", "Two", TestHelpers.ParseTail(0x2), "pw");

        ScenePresence giverSp = SceneHelpers.AddScenePresence(m_scene, ua1);
        TestClient giverClient = (TestClient)giverSp.ControllingClient;

        ScenePresence receiverSp = SceneHelpers.AddScenePresence(m_scene, ua2);
        TestClient receiverClient = (TestClient)receiverSp.ControllingClient;

        InventoryFolderBase originalFolder
            = UserInventoryHelpers.CreateInventoryFolder(
                m_scene.InventoryService, giverSp.UUID, folderId, "f1", true);

        byte[] giveImBinaryBucket = new byte[17];
        giveImBinaryBucket[0] = (byte)AssetType.Folder;
        byte[] itemIdBytes = folderId.GetBytes();
        Array.Copy(itemIdBytes, 0, giveImBinaryBucket, 1, itemIdBytes.Length);

        GridInstantMessage giveIm
            = new GridInstantMessage(
                m_scene,
                giverSp.UUID,
                giverSp.Name,
                receiverSp.UUID,
                (byte)InstantMessageDialog.InventoryOffered,
                false,
                "inventory offered msg",
                initialSessionId,
                false,
                Vector3.Zero,
                giveImBinaryBucket,
                true);

        giverClient.HandleImprovedInstantMessage(giveIm);

        // These details might not all be correct.
        GridInstantMessage acceptIm
            = new GridInstantMessage(
                m_scene,
                receiverSp.UUID,
                receiverSp.Name,
                giverSp.UUID,
                (byte)InstantMessageDialog.InventoryAccepted,
                false,
                "inventory accepted msg",
                initialSessionId,
                false,
                Vector3.Zero,
                null,
                true);

        receiverClient.HandleImprovedInstantMessage(acceptIm);

        // Test for item remaining in the giver's inventory (here we assume a copy item)
        // TODO: Test no-copy items.
        InventoryFolderBase originalFolderAfterGive
            = UserInventoryHelpers.GetInventoryFolder(m_scene.InventoryService, giverSp.UUID, "f1");

        // TODO: Fix this assertion
        // TODO: Assert.Equal(,); - incomplete assertion

        // Test for item successfully making it into the receiver's inventory
        InventoryFolderBase receivedFolder
            = UserInventoryHelpers.GetInventoryFolder(m_scene.InventoryService, receiverSp.UUID, "f1");

        // TODO: Fix this assertion
        Assert.NotEqual(originalFolder.ID, receivedFolder.ID);

        // Test that on a delete, item still exists and is accessible for the giver.
        m_scene.InventoryService.DeleteFolders(receiverSp.UUID, new List<UUID>() { receivedFolder.ID });

        InventoryFolderBase originalFolderAfterDelete
            = UserInventoryHelpers.GetInventoryFolder(m_scene.InventoryService, giverSp.UUID, "f1");

        // TODO: Fix this assertion

        // TODO: Test scenario where giver deletes their item first.
    }

    /// <summary>
    /// Test user rejection of a given item.
    /// </summary>
    /// <remarks>
    /// A rejected item still ends up in the user's trash folder.
    /// </remarks>
    [Fact]
    public void TestRejectGivenFolder()
    {
        TestHelpers.InMethod();
//            TestHelpers.EnableLogging();

        UUID initialSessionId = TestHelpers.ParseTail(0x10);
        UUID folderId = TestHelpers.ParseTail(0x100);

        UserAccount ua1
            = UserAccountHelpers.CreateUserWithInventory(m_scene, "User", "One", TestHelpers.ParseTail(0x1), "pw");
        UserAccount ua2
            = UserAccountHelpers.CreateUserWithInventory(m_scene, "User", "Two", TestHelpers.ParseTail(0x2), "pw");

        ScenePresence giverSp = SceneHelpers.AddScenePresence(m_scene, ua1);
        TestClient giverClient = (TestClient)giverSp.ControllingClient;

        ScenePresence receiverSp = SceneHelpers.AddScenePresence(m_scene, ua2);
        TestClient receiverClient = (TestClient)receiverSp.ControllingClient;

        // Create the folder to test give
        InventoryFolderBase originalFolder
            = UserInventoryHelpers.CreateInventoryFolder(
                m_scene.InventoryService, giverSp.UUID, folderId, "f1", true);

        GridInstantMessage? receivedIm = null;
        receiverClient.OnReceivedInstantMessage += im => receivedIm = im;

        byte[] giveImBinaryBucket = new byte[17];
        giveImBinaryBucket[0] = (byte)AssetType.Folder;
        byte[] itemIdBytes = folderId.GetBytes();
        Array.Copy(itemIdBytes, 0, giveImBinaryBucket, 1, itemIdBytes.Length);

        GridInstantMessage giveIm
            = new GridInstantMessage(
                m_scene,
                giverSp.UUID,
                giverSp.Name,
                receiverSp.UUID,
                (byte)InstantMessageDialog.InventoryOffered,
                false,
                "inventory offered msg",
                initialSessionId,
                false,
                Vector3.Zero,
                giveImBinaryBucket,
                true);

        giverClient.HandleImprovedInstantMessage(giveIm);

        // These details might not all be correct.
        // Session ID is now the created item ID (!)
        Assert.NotNull(receivedIm);
        GridInstantMessage rejectIm
            = new GridInstantMessage(
                m_scene,
                receiverSp.UUID,
                receiverSp.Name,
                giverSp.UUID,
                (byte)InstantMessageDialog.InventoryDeclined,
                false,
                "inventory declined msg",
                new UUID(receivedIm.imSessionID),
                false,
                Vector3.Zero,
                null,
                true);

        receiverClient.HandleImprovedInstantMessage(rejectIm);

        // Test for item remaining in the giver's inventory (here we assume a copy item)
        // TODO: Test no-copy items.
        InventoryFolderBase originalFolderAfterGive
            = UserInventoryHelpers.GetInventoryFolder(m_scene.InventoryService, giverSp.UUID, "f1");

        // TODO: Fix this assertion
        // TODO: Assert.Equal(,); - incomplete assertion

        // Test for folder successfully making it into the receiver's inventory
        InventoryFolderBase receivedFolder
            = UserInventoryHelpers.GetInventoryFolder(m_scene.InventoryService, receiverSp.UUID, "Trash/f1");

        InventoryFolderBase trashFolder
            = m_scene.InventoryService.GetFolderForType(receiverSp.UUID, FolderType.Trash);

        // TODO: Fix this assertion
        Assert.NotEqual(originalFolder.ID, receivedFolder.ID);
        // TODO: Assert.Equal(,); - incomplete assertion

        // Test that on a delete, item still exists and is accessible for the giver.
        m_scene.InventoryService.PurgeFolder(trashFolder);

        InventoryFolderBase originalFolderAfterDelete
            = UserInventoryHelpers.GetInventoryFolder(m_scene.InventoryService, giverSp.UUID, "f1");

        // TODO: Fix this assertion
    }
}