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

using System.Globalization;
using OpenSim.Framework;
using OpenSim.Framework.Serialization;
using OpenSim.Region.CoreModules.World.Serialiser;
using OpenSim.Region.Framework.Scenes;
using OpenSim.Services.Interfaces;
using OpenSim.Tests.Common;
using OpenMetaverse;
using Xunit;

namespace OpenSim.Region.CoreModules.Avatar.Inventory.Archiver.Tests;

/// <summary>
/// An IAR member counts as an inventory or asset file only when its path starts with that prefix character for
/// character. A character that a culture-aware comparison ignores, such as U+0001, does not make a path match, so
/// such a member is skipped like any other unknown member.
/// </summary>
public class InventoryArchivePathPrefixTests : InventoryArchiveTestCase
{
    private CultureInfo m_culture = null!;

    public override void SetUp()
    {
        base.SetUp();
        // Culture-aware string comparison follows the current culture; pin one so the result does not depend on the
        // machine running the test.
        m_culture = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = new CultureInfo("en-US");
    }

    public override void Dispose()
    {
        CultureInfo.CurrentCulture = m_culture;
        base.Dispose();
    }

    [Fact]
    public void DearchiveInventory_CopyOfEachInventoryMemberWithControlCharacterBeforePrefix_IsIgnored()
    {
        var archiverModule = new InventoryArchiverModule();
        Scene scene = new SceneHelpers().SetupScene();
        SceneHelpers.SetupSceneModules(scene, new SerialiserModule(), archiverModule);
        UserAccountHelpers.CreateUserWithInventory(scene, m_uaMT, "meowfood");
        UUID root = scene.InventoryService.GetRootFolder(m_uaMT.PrincipalID).ID;
        int before = CountItems(scene.InventoryService, root);
        byte[] withCopies = AddRenamedCopies(m_iarStreamBytes, ArchiveConstants.INVENTORY_PATH, "\u0001" + ArchiveConstants.INVENTORY_PATH);

        archiverModule.DearchiveInventory(UUID.Random(), m_uaMT.FirstName, m_uaMT.LastName, "/", "meowfood", new MemoryStream(withCopies));

        Assert.NotNull(InventoryArchiveUtils.FindItemByPath(scene.InventoryService, m_uaMT.PrincipalID, m_item1Name));
        Assert.NotNull(InventoryArchiveUtils.FindItemByPath(scene.InventoryService, m_uaMT.PrincipalID, m_coaItemName));
        Assert.Equal(before + 2, CountItems(scene.InventoryService, root));
    }

    [Fact]
    public void DearchiveInventory_InventoryPrefix_LoadsTheItem()
    {
        var archiverModule = new InventoryArchiverModule();
        Scene scene = new SceneHelpers().SetupScene();
        SceneHelpers.SetupSceneModules(scene, new SerialiserModule(), archiverModule);
        UserAccountHelpers.CreateUserWithInventory(scene, m_uaMT, "meowfood");

        archiverModule.DearchiveInventory(UUID.Random(), m_uaMT.FirstName, m_uaMT.LastName, "/", "meowfood", new MemoryStream(m_iarStreamBytes));

        Assert.NotNull(InventoryArchiveUtils.FindItemByPath(scene.InventoryService, m_uaMT.PrincipalID, m_item1Name));
    }

    private int CountItems(IInventoryService inventory, UUID folderID)
    {
        InventoryCollection content = inventory.GetFolderContent(m_uaMT.PrincipalID, folderID);
        int count = content.Items.Count;
        foreach (InventoryFolderBase folder in content.Folders)
            count += CountItems(inventory, folder.ID);
        return count;
    }

    /// <summary>
    /// Copies a tar archive, writing before every member whose path starts with <paramref name="prefix"/> a copy of
    /// it whose path has the prefix <paramref name="replacement"/> instead.
    /// </summary>
    private static byte[] AddRenamedCopies(byte[] tar, string prefix, string replacement)
    {
        var reader = new TarArchiveReader(new MemoryStream(tar));
        var output = new MemoryStream();
        var writer = new TarArchiveWriter(output);
        byte[] data;
        while ((data = reader.ReadEntry(out string path, out _)) is not null)
        {
            if (path.StartsWith(prefix, StringComparison.Ordinal))
                writer.WriteFile(replacement + path.Substring(prefix.Length), data);
            writer.WriteFile(path, data);
        }
        reader.Close();
        writer.Close();
        return output.ToArray();
    }
}
