/* Copyright (c) 2026 Utopia Skye, LLC
 *
 * This Source Code Form is subject to the terms of the Mozilla Public
 * License, v. 2.0. If a copy of the MPL was not distributed with this
 * file, You can obtain one at https://mozilla.org/MPL/2.0/.
 */

using Nini.Config;
using OpenMetaverse;
using OpenSim.Framework;
using OpenSim.Services.InventoryService;
using Xunit;

namespace OpenSim.Region.CoreModules.Tests.Security;

public class InventoryServiceSecurityTests
{
    private static XInventoryService CreateService()
    {
        IniConfigSource config = new();
        config.AddConfig("InventoryService")
            .Set("StorageProvider", "OpenSim.Tests.Common.dll:TestXInventoryDataPlugin");
        return new XInventoryService(config);
    }

    [Fact]
    public void ItemQueriesAndMutations_UseSuppliedPrincipal_RejectCrossUserRequests()
    {
        XInventoryService service = CreateService();
        UUID owner = UUID.Random();
        UUID other = UUID.Random();
        UUID itemId = UUID.Random();
        UUID destinationId = UUID.Random();
        Assert.True(service.CreateUserInventory(owner));
        UUID folderId = service.GetRootFolder(owner).ID;
        Assert.True(service.AddFolder(new InventoryFolderBase
        {
            ID = destinationId,
            ParentID = folderId,
            Owner = owner,
            Type = (short)FolderType.None
        }));
        InventoryItemBase item = new(itemId, owner)
        {
            Folder = folderId,
            AssetID = UUID.Random(),
            AssetType = (int)AssetType.Object,
            InvType = (int)InventoryType.Object,
            CreatorIdentification = owner.ToString(),
            Name = "secure item"
        };
        Assert.True(service.AddItem(item));

        Assert.Null(service.GetItem(other, itemId));
        Assert.False(service.MoveItems(other, [new InventoryItemBase(itemId, owner) { Folder = destinationId }]));
        Assert.False(service.DeleteItems(other, [itemId]));
        Assert.NotNull(service.GetItem(owner, itemId));
        Assert.Equal(folderId, service.GetItem(owner, itemId).Folder);
        Assert.True(service.DeleteItems(owner, [itemId]));
        Assert.False(service.DeleteItems(owner, [itemId]));
    }
}
