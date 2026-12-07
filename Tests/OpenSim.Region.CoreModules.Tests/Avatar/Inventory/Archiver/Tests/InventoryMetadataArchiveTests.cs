/* Copyright (c) 2026 OpenSim contributors
 *
 * This Source Code Form is subject to the terms of the Mozilla Public
 * License, v. 2.0. If a copy of the MPL was not distributed with this
 * file, You can obtain one at https://mozilla.org/MPL/2.0/.
 */

using OpenMetaverse;
using OpenSim.Framework;
using OpenSim.Framework.Serialization;
using OpenSim.Tests.Common;
using OpenSim.Services.Interfaces;
using Xunit;

namespace OpenSim.Region.CoreModules.Avatar.Inventory.Archiver.Tests;

public class InventoryMetadataArchiveTests : OpenSimTestCase
{
    [Fact]
    public async Task InventoryArchive_ThumbnailsFavoritesAndFolderType_SurviveImport()
    {
        var scene = new SceneHelpers().SetupScene();
        var owner = UUID.Random();
        var recipient = UUID.Random();
        scene.InventoryService.CreateUserInventory(owner);
        scene.InventoryService.CreateUserInventory(recipient);
        var thumbnail = UUID.Random();
        var asset = new AssetBase(thumbnail, "Thumbnail", (sbyte)AssetType.Texture, owner.ToString()) { Data = [1, 2, 3] };
        scene.AssetService.Store(asset);
        var folder = new InventoryFolderBase(UUID.Random(), "Folder", owner, (short)FolderType.Outfit,
            scene.InventoryService.GetRootFolder(owner).ID, 1) { ThumbnailID = thumbnail, IsFavorite = true };
        Assert.True(scene.InventoryService.AddFolder(folder));
        var item = new InventoryItemBase(UUID.Random(), owner)
        {
            Name = "Thumbnail texture", CreatorId = owner.ToString(), AssetID = thumbnail, Folder = folder.ID,
            AssetType = (int)AssetType.Texture, InvType = (int)InventoryType.Texture,
            ThumbnailID = thumbnail, IsFavorite = true, CurrentPermissions = (uint)OpenSim.Framework.PermissionMask.All,
            BasePermissions = (uint)OpenSim.Framework.PermissionMask.All,
        };
        Assert.True(scene.InventoryService.AddItem(item));
        var module = new InventoryArchiverModule();
        var completion = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        module.OnInventoryArchiveSaved += (_, succeeded, _, _, _, error, _, _) =>
        {
            if (error is not null) completion.TrySetException(error);
            else completion.TrySetResult(succeeded);
        };
        using var output = new MemoryStream();
        var save = new InventoryArchiveWriteRequest(UUID.Random(), module, scene,
            new UserAccount { PrincipalID = owner }, "Folder", output);
        save.Execute(new Dictionary<string, object>(), scene.UserAccountService);
        Assert.True(await completion.Task.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken));
        byte[] archive = output.ToArray();
        var paths = new List<string>();
        using (var input = new MemoryStream(archive))
        {
            var tar = new TarArchiveReader(input);
            while (tar.ReadEntry(out var path, out _) is not null) paths.Add(path);
            tar.Close();
        }
        Assert.Contains(paths, path => path.StartsWith(ArchiveConstants.INVENTORY_METADATA_PATH));
        Assert.Contains(paths, path => path.StartsWith(ArchiveConstants.ASSETS_PATH + thumbnail));
        using var loadStream = new MemoryStream(archive);
        var load = new InventoryArchiveReadRequest(UUID.Random(), null, scene.InventoryService, scene.AssetService,
            scene.UserAccountService, new UserAccount { PrincipalID = recipient }, "/", loadStream, false);

        load.Execute();

        var restored = Assert.Single(scene.InventoryService.GetInventorySkeleton(recipient), f => f.Name == "Folder");
        Assert.Equal(thumbnail, restored.ThumbnailID);
        Assert.True(restored.IsFavorite);
        Assert.Equal((short)FolderType.Outfit, restored.Type);
        var restoredItem = Assert.Single(scene.InventoryService.GetFolderItems(recipient, restored.ID));
        Assert.Equal(thumbnail, restoredItem.ThumbnailID);
        Assert.True(restoredItem.IsFavorite);
    }
}
