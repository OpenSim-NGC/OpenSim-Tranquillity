/* Copyright (c) 2026 OpenSim contributors
 *
 * This Source Code Form is subject to the terms of the Mozilla Public
 * License, v. 2.0. If a copy of the MPL was not distributed with this
 * file, You can obtain one at https://mozilla.org/MPL/2.0/.
 */

using OpenMetaverse;
using OpenSim.Framework;
using OpenSim.Framework.Serialization;
using OpenSim.Framework.Serialization.External;
using OpenSim.Region.Framework.Scenes;
using OpenSim.Services.Interfaces;
using OpenSim.Tests.Common;
using Xunit;

namespace OpenSim.Region.CoreModules.Avatar.Inventory.Archiver.Tests;

/// <summary>
/// IARs written by other tools often have no directory entries: the folders only appear in the item paths.
/// </summary>
public class InventoryArchiveFolderLayoutTests : OpenSimTestCase
{
    [Fact]
    public void Execute_ArchiveWithoutDirectoryEntries_PutsEveryItemInItsOwnFolder()
    {
        Scene scene = new SceneHelpers().SetupScene();
        UserAccount user = UserAccountHelpers.CreateUserWithInventory(scene);
        string outer = InventoryArchiveWriteRequest.CreateArchiveFolderName("Outer", UUID.Random());
        string inner = InventoryArchiveWriteRequest.CreateArchiveFolderName("Inner", UUID.Random());
        byte[] archive = BuildArchive(scene, writer =>
        {
            WriteItem(scene, writer, outer + inner, "first inner");
            WriteItem(scene, writer, outer + inner, "second inner");
            WriteItem(scene, writer, outer, "outer item");
        });

        Load(scene, user, archive);

        Assert.NotNull(InventoryArchiveUtils.FindItemByPath(scene.InventoryService, user.PrincipalID, "Outer/Inner/first inner"));
        Assert.NotNull(InventoryArchiveUtils.FindItemByPath(scene.InventoryService, user.PrincipalID, "Outer/Inner/second inner"));
        Assert.NotNull(InventoryArchiveUtils.FindItemByPath(scene.InventoryService, user.PrincipalID, "Outer/outer item"));
        Assert.Null(InventoryArchiveUtils.FindItemByPath(scene.InventoryService, user.PrincipalID, "first inner"));
        Assert.Null(InventoryArchiveUtils.FindItemByPath(scene.InventoryService, user.PrincipalID, "Outer/first inner"));
    }

    [Fact]
    public void Execute_FirstItemOfNewSubfolderUnderExistingFolder_LandsInTheSubfolder()
    {
        // The case seen live: a directory entry creates the outer folder, then the first item of a new
        // subfolder is read before any other entry of that subfolder.
        Scene scene = new SceneHelpers().SetupScene();
        UserAccount user = UserAccountHelpers.CreateUserWithInventory(scene);
        string outer = InventoryArchiveWriteRequest.CreateArchiveFolderName("Outer", UUID.Random());
        string empty = InventoryArchiveWriteRequest.CreateArchiveFolderName("Empty", UUID.Random());
        string inner = InventoryArchiveWriteRequest.CreateArchiveFolderName("Inner", UUID.Random());
        byte[] archive = BuildArchive(scene, writer =>
        {
            writer.WriteDir(ArchiveConstants.INVENTORY_PATH + outer + empty);
            WriteItem(scene, writer, outer + inner, "nocopy note");
            WriteItem(scene, writer, outer + inner, "nomod script");
        });

        Load(scene, user, archive);

        Assert.NotNull(InventoryArchiveUtils.FindItemByPath(scene.InventoryService, user.PrincipalID, "Outer/Inner/nocopy note"));
        Assert.NotNull(InventoryArchiveUtils.FindItemByPath(scene.InventoryService, user.PrincipalID, "Outer/Inner/nomod script"));
        Assert.Null(InventoryArchiveUtils.FindItemByPath(scene.InventoryService, user.PrincipalID, "Outer/nocopy note"));
    }

    [Fact]
    public void Execute_FolderNameWithoutId_ItsSubfolderIsMadeOnceAndHoldsItsItems()
    {
        // "Plain" has no __<id> suffix, so it is not recreated; its contents go in Outer. The folder below it must
        // still be made once, not again for each item.
        Scene scene = new SceneHelpers().SetupScene();
        UserAccount user = UserAccountHelpers.CreateUserWithInventory(scene);
        string outer = InventoryArchiveWriteRequest.CreateArchiveFolderName("Outer", UUID.Random());
        string inner = InventoryArchiveWriteRequest.CreateArchiveFolderName("Inner", UUID.Random());
        byte[] archive = BuildArchive(scene, writer =>
        {
            WriteItem(scene, writer, outer + "Plain/" + inner, "first");
            WriteItem(scene, writer, outer + "Plain/" + inner, "second");
            WriteItem(scene, writer, outer + "Plain/" + inner, "third");
        });

        Load(scene, user, archive);

        InventoryFolderBase outerFolder = InventoryArchiveUtils.FindFolderByPath(
            scene.InventoryService, user.PrincipalID, "Outer");
        Assert.NotNull(outerFolder);
        Assert.Single(scene.InventoryService.GetFolderContent(user.PrincipalID, outerFolder.ID).Folders,
            f => f.Name == "Inner");
        Assert.NotNull(InventoryArchiveUtils.FindItemByPath(scene.InventoryService, user.PrincipalID, "Outer/Inner/first"));
        Assert.NotNull(InventoryArchiveUtils.FindItemByPath(scene.InventoryService, user.PrincipalID, "Outer/Inner/second"));
        Assert.NotNull(InventoryArchiveUtils.FindItemByPath(scene.InventoryService, user.PrincipalID, "Outer/Inner/third"));
    }

    [Fact]
    public void ReplicateArchivePathToUserInventory_NewPath_ReturnsTheDeepestCreatedFolder()
    {
        Scene scene = new SceneHelpers().SetupScene();
        UserAccount user = UserAccountHelpers.CreateUserWithInventory(scene);
        string path = InventoryArchiveWriteRequest.CreateArchiveFolderName("A", UUID.Random())
            + InventoryArchiveWriteRequest.CreateArchiveFolderName("B", UUID.Random());
        var request = new InventoryArchiveReadRequest(UUID.Random(), null, scene.InventoryService, scene.AssetService,
            scene.UserAccountService, user, null, (Stream)null!, false);

        InventoryFolderBase folder = request.ReplicateArchivePathToUserInventory(
            path, scene.InventoryService.GetRootFolder(user.PrincipalID),
            new Dictionary<string, InventoryFolderBase>(), new Dictionary<UUID, InventoryNodeBase>());

        Assert.Equal("B", folder.Name);
        Assert.Equal("A", scene.InventoryService.GetFolder(user.PrincipalID, folder.ParentID).Name);
    }

    private static void Load(Scene scene, UserAccount user, byte[] archive)
    {
        using var stream = new MemoryStream(archive);
        new InventoryArchiveReadRequest(UUID.Random(), null, scene.InventoryService, scene.AssetService,
            scene.UserAccountService, user, "/", stream, false).Execute();
    }

    private static byte[] BuildArchive(Scene scene, Action<TarArchiveWriter> writeEntries)
    {
        var output = new MemoryStream();
        var writer = new TarArchiveWriter(output);
        writer.WriteFile(ArchiveConstants.CONTROL_FILE_PATH, "<archive major_version=\"0\" minor_version=\"3\" />");
        writeEntries(writer);
        writer.Close();
        return output.ToArray();
    }

    private static void WriteItem(Scene scene, TarArchiveWriter writer, string folderPath, string name)
    {
        var item = new InventoryItemBase(UUID.Random(), UUID.Random())
        {
            Name = name,
            CreatorId = UUID.Random().ToString(),
            AssetID = UUID.Random(),
            AssetType = (int)AssetType.Notecard,
            InvType = (int)InventoryType.Notecard,
        };
        string xml = UserInventoryItemSerializer.Serialize(item, new Dictionary<string, object>(), scene.UserAccountService);
        writer.WriteFile(
            ArchiveConstants.INVENTORY_PATH + folderPath + InventoryArchiveWriteRequest.CreateArchiveItemName(item), xml);
    }
}
