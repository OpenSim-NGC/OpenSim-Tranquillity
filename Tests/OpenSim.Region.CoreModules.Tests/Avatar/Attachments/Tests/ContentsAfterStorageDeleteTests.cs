/* Copyright (c) 2026 KanikaBreed
 *
 * This Source Code Form is subject to the terms of the Mozilla Public
 * License, v. 2.0. If a copy of the MPL was not distributed with this
 * file, You can obtain one at https://mozilla.org/MPL/2.0/.
 */

using System.Reflection;
using Nini.Config;
using OpenMetaverse;
using OpenSim.Framework;
using OpenSim.Region.CoreModules.Framework.InventoryAccess;
using OpenSim.Region.Framework.Interfaces;
using OpenSim.Region.Framework.Scenes;
using OpenSim.Tests.Common;
using Xunit;

namespace OpenSim.Region.CoreModules.Avatar.Attachments.Tests;

/// <summary>
/// Making an object temporary, or wearing it from the ground, deletes its rows from the region store, those of its
/// contents included. When the object is stored again its contents have to be written again too, although they did
/// not change: otherwise the object comes back empty after a restart.
/// </summary>
public class ContentsAfterStorageDeleteTests : OpenSimTestCase
{
    private readonly Scene m_scene;
    private readonly ScenePresence m_sp;
    private readonly SceneObjectGroup m_so;
    private readonly ISimulationDataService m_store;
    private int m_contentsStored;

    public ContentsAfterStorageDeleteTests()
    {
        IConfigSource config = new IniConfigSource();
        config.AddConfig("Modules").Set("InventoryAccessModule", "BasicInventoryAccessModule");
        m_scene = new SceneHelpers().SetupScene();
        SceneHelpers.SetupSceneModules(m_scene, config, new AttachmentsModule(), new BasicInventoryAccessModule());
        m_sp = SceneHelpers.AddScenePresence(m_scene, TestHelpers.ParseTail(0x1));

        m_store = StubProxy.Create<ISimulationDataService>((MethodInfo method, object[] args) =>
        {
            if (method.Name == nameof(ISimulationDataService.StorePrimInventory))
                m_contentsStored++;
            return (true, method.Invoke(m_scene.SimulationDataService, args));
        });

        // Two prims with a notecard each, as the region stores load them at a start: nothing to save
        m_so = SceneHelpers.CreateSceneObject(2, m_sp.UUID, "box", 0x10);
        foreach (SceneObjectPart part in m_so.Parts)
        {
            part.Inventory.RestoreInventoryItems(new List<TaskInventoryItem>
            {
                new()
                {
                    Name = "note", ItemID = UUID.Random(), AssetID = UUID.Random(), OwnerID = m_sp.UUID,
                    ParentID = part.UUID, ParentPartID = part.UUID,
                    Type = (int)AssetType.Notecard, InvType = (int)InventoryType.Notecard,
                },
            });
        }
        Assert.True(m_scene.AddRestoredSceneObject(m_so, true, true));
        Assert.All(m_so.Parts, part => Assert.Single(part.Inventory.GetInventoryItems()));
    }

    [Fact]
    public void ProcessBackup_ObjectOnlyMoved_WritesNoContents()
    {
        Save();

        Assert.Equal(0, m_contentsStored);
    }

    [Fact]
    public void ProcessBackup_ObjectWasTemporary_WritesContentsAgain()
    {
        m_so.UpdateFlags(false, true, false, false);
        Assert.True(m_so.IsTemporary);
        m_so.UpdateFlags(false, false, false, false);
        Assert.False(m_so.IsTemporary);

        Save();

        Assert.Equal(2, m_contentsStored);
    }

    [Fact]
    public void ProcessBackup_ObjectWasWornAndDropped_WritesContentsAgain()
    {
        Assert.True(m_scene.AttachmentsModule.AttachObject(
            m_sp, m_so, (uint)AttachmentPoint.Chest, true, false, false, UUID.Zero));
        m_so.FromItemID = UUID.Random(); // a drop needs an inventory item; a temporary attachment cannot be dropped
        m_scene.AttachmentsModule.DetachSingleAttachmentToGround(m_sp, m_so.LocalId);
        Assert.Equal(UUID.Zero, m_so.AttachedAvatar);

        Save();

        Assert.Equal(2, m_contentsStored);
    }

    private void Save()
    {
        m_so.HasGroupChanged = true;
        m_so.ProcessBackup(m_store, true);
    }
}
