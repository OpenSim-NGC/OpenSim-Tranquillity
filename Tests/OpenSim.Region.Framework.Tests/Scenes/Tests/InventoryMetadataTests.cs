/* Copyright (c) 2026 OpenSim contributors
 *
 * This Source Code Form is subject to the terms of the Mozilla Public
 * License, v. 2.0. If a copy of the MPL was not distributed with this
 * file, You can obtain one at https://mozilla.org/MPL/2.0/.
 */

using System.Data.SQLite;
using System.Reflection;
using System.Runtime.CompilerServices;
using Nini.Config;
using OpenMetaverse;
using OpenSim.Data;
using OpenSim.Data.SQLite;
using OpenSim.Framework;
using OpenSim.Framework.Serialization.External;
using OpenSim.Server.Handlers.Inventory;
using OpenSim.Services.Connectors;
using OpenSim.Services.InventoryService;
using OpenSim.Tests.Common;
using Xunit;

namespace OpenSim.Region.Framework.Tests;

public class InventoryMetadataTests : OpenSimTestCase
{
    private sealed class TestInventoryService(IConfigSource config) : XInventoryService(config)
    {
        public bool SeedItem(InventoryItemBase item) => m_Database.StoreItem(ConvertFromOpenSim(item));
    }

    private static TestInventoryService Service()
    {
        var config = new IniConfigSource();
        var inventory = config.AddConfig("InventoryService");
        inventory.Set("StorageProvider", "OpenSim.Tests.Common.dll");
        inventory.Set("ConnectionString", string.Empty);
        return new TestInventoryService(config);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void UpdateFolder_OmittedMetadataPreservesAndExplicitValuesClear(bool systemFolder)
    {
        var service = Service();
        var owner = UUID.Random();
        service.CreateUserInventory(owner);
        var root = service.GetRootFolder(owner);
        var folder = systemFolder ? service.GetFolderForType(owner, FolderType.Clothing)
            : new InventoryFolderBase(UUID.Random(), "Folder", owner, -1, root.ID, 1);
        if (!systemFolder) Assert.True(service.AddFolder(folder));
        var thumbnail = UUID.Random();
        folder.ThumbnailID = thumbnail;
        folder.IsFavorite = true;
        Assert.True(service.UpdateFolder(folder));

        var legacy = new InventoryFolderBase(folder.ID, folder.Name, owner, folder.Type, folder.ParentID, folder.Version);
        Assert.True(service.UpdateFolder(legacy));
        var stored = service.GetFolder(owner, folder.ID);
        Assert.Equal(thumbnail, stored.ThumbnailID);
        Assert.True(stored.IsFavorite);

        stored.ThumbnailID = UUID.Zero;
        stored.IsFavorite = false;
        Assert.True(service.UpdateFolder(stored));
        var cleared = service.GetFolder(owner, folder.ID);
        Assert.Equal(UUID.Zero, cleared.ThumbnailID);
        Assert.False(cleared.IsFavorite);
    }

    [Fact]
    public void UpdateItem_OmittedMetadataPreservesAndExplicitValuesClear()
    {
        var service = Service();
        var owner = UUID.Random();
        service.CreateUserInventory(owner);
        var item = Item(owner, service.GetRootFolder(owner).ID);
        item.ThumbnailID = UUID.Random();
        item.IsFavorite = true;
        Assert.True(service.AddItem(item));

        var legacy = service.GetItem(owner, item.ID);
        legacy.ThumbnailID = null;
        legacy.IsFavorite = null;
        legacy.Name = "renamed by older region";
        Assert.True(service.UpdateItem(legacy));
        var stored = service.GetItem(owner, item.ID);
        Assert.Equal(item.ThumbnailID, stored.ThumbnailID);
        Assert.True(stored.IsFavorite);
        Assert.Equal(legacy.Name, stored.Name);

        stored.ThumbnailID = UUID.Zero;
        stored.IsFavorite = false;
        Assert.True(service.UpdateItem(stored));
        var cleared = service.GetItem(owner, item.ID);
        Assert.Equal(UUID.Zero, cleared.ThumbnailID);
        Assert.False(cleared.IsFavorite);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void InventoryWire_MetadataRoundTripsAndOldMessagesRemainUnspecified(bool folder)
    {
        InventoryNodeBase node = folder
            ? new InventoryFolderBase(UUID.Random(), "folder", UUID.Random(), -1, UUID.Random(), 1)
            : Item(UUID.Random(), UUID.Random());
        node.ThumbnailID = UUID.Random();
        node.IsFavorite = true;
        var suffix = folder ? "Folder" : "Item";
        var handler = RuntimeHelpers.GetUninitializedObject(typeof(XInventoryConnectorPostHandler));
        var encode = typeof(XInventoryConnectorPostHandler).GetMethod("Encode" + suffix, BindingFlags.Instance | BindingFlags.NonPublic);
        var serverRead = typeof(XInventoryConnectorPostHandler).GetMethod("Build" + suffix, BindingFlags.Instance | BindingFlags.NonPublic);
        var clientRead = typeof(XInventoryServicesConnector).GetMethod("Build" + suffix, BindingFlags.Static | BindingFlags.NonPublic);
        var data = (Dictionary<string, object>)encode.Invoke(handler, [node]);

        foreach (var reader in new Func<InventoryNodeBase>[]
        {
            () => (InventoryNodeBase)serverRead.Invoke(handler, [data]),
            () => (InventoryNodeBase)clientRead.Invoke(null, [data]),
        })
        {
            var read = reader();
            Assert.Equal(node.ThumbnailID, read.ThumbnailID);
            Assert.True(read.IsFavorite);
        }

        data.Remove("ThumbnailID");
        data.Remove("IsFavorite");
        var oldServer = (InventoryNodeBase)clientRead.Invoke(null, [data]);
        var oldRegion = (InventoryNodeBase)serverRead.Invoke(handler, [data]);
        Assert.Null(oldServer.ThumbnailID);
        Assert.Null(oldServer.IsFavorite);
        Assert.Null(oldRegion.ThumbnailID);
        Assert.Null(oldRegion.IsFavorite);
    }

    [Fact]
    public void ItemArchive_MetadataSurvivesRoundTrip()
    {
        var item = Item(UUID.Random(), UUID.Random());
        item.ThumbnailID = UUID.Random();
        item.IsFavorite = true;

        var xml = UserInventoryItemSerializer.Serialize(item, new Dictionary<string, object>(), null);
        var read = UserInventoryItemSerializer.Deserialize(xml);

        Assert.Equal(item.ThumbnailID, read.ThumbnailID);
        Assert.True(read.IsFavorite);
    }

    [Fact]
    public void SQLiteStore_MetadataSurvivesNewReader()
    {
        var connectionString = $"FullUri=file:metadata_{Guid.NewGuid():N}?mode=memory&cache=shared;";
        using var anchor = new SQLiteConnection(connectionString);
        anchor.Open();
        var store = new SQLiteXInventoryData(connectionString, string.Empty);
        var owner = UUID.Random();
        var thumbnail = UUID.Random();
        var folder = new XInventoryFolder
        {
            folderID = UUID.Random(), agentID = owner, folderName = "Folder", type = -1, version = 1,
            thumbnailID = thumbnail, isFavorite = 1,
        };
        var item = new XInventoryItem
        {
            inventoryID = UUID.Random(), avatarID = owner, parentFolderID = folder.folderID,
            inventoryName = "Item", inventoryDescription = "", creatorID = owner.ToString(),
            thumbnailID = thumbnail, isFavorite = 1,
        };
        Assert.True(store.StoreFolder(folder));
        Assert.True(store.StoreItem(item));

        var reader = new SQLiteXInventoryData(connectionString, string.Empty);
        var readFolder = Assert.Single(reader.GetFolder("folderID", folder.folderID.ToString()));
        var readItem = Assert.Single(reader.GetItems(["inventoryID"], [item.inventoryID.ToString()]));
        Assert.Equal(thumbnail, readFolder.thumbnailID);
        Assert.Equal(1, readFolder.isFavorite);
        Assert.Equal(thumbnail, readItem.thumbnailID);
        Assert.Equal(1, readItem.isFavorite);
    }

    [Fact]
    public void SQLiteMigration_ExistingRowsDefaultToNoMetadata()
    {
        using var connection = new SQLiteConnection("Data Source=:memory:");
        connection.Open();
        var migration = new Migration(connection, typeof(SQLiteXInventoryData).Assembly, "XInventoryStore");
        migration.Update();
        using var command = connection.CreateCommand();
        foreach (string table in new[] { "inventoryitems", "inventoryfolders" })
        {
            foreach (string column in new[] { "thumbnailID", "isFavorite" })
            {
                command.CommandText = $"ALTER TABLE {table} DROP COLUMN {column}";
                command.ExecuteNonQuery();
            }
            string id = table == "inventoryitems" ? "inventoryID" : "folderID";
            command.CommandText = $"INSERT INTO {table} ({id}) VALUES ('{UUID.Random()}')";
            command.ExecuteNonQuery();
        }
        command.CommandText = "UPDATE migrations SET version = 3 WHERE name = 'XInventoryStore'";
        command.ExecuteNonQuery();

        new Migration(connection, typeof(SQLiteXInventoryData).Assembly, "XInventoryStore").Update();

        foreach (string table in new[] { "inventoryitems", "inventoryfolders" })
        {
            command.CommandText = $"SELECT thumbnailID, isFavorite FROM {table}";
            using var reader = command.ExecuteReader();
            Assert.True(reader.Read());
            Assert.Equal(UUID.Zero.ToString(), reader.GetString(0));
            Assert.Equal(0, reader.GetInt32(1));
        }
    }

    [Fact]
    public void TaskThumbnail_DatabaseXmlAndOlderUpdatesPreserveMetadata()
    {
        var connectionString = $"FullUri=file:task_thumbnail_{Guid.NewGuid():N}?mode=memory&cache=shared;";
        using var anchor = new SQLiteConnection(connectionString);
        anchor.Open();
        var scene = new SceneHelpers().SetupScene();
        var group = SceneHelpers.AddSceneObject(scene, 1, UUID.Random(), "Box", 0x10);
        var part = group.RootPart;
        var thumbnail = UUID.Random();
        var item = new TaskInventoryItem
        {
            ItemID = UUID.Random(), AssetID = UUID.Random(), OwnerID = part.OwnerID, CreatorID = part.OwnerID,
            ParentID = part.UUID, ParentPartID = part.UUID, Name = "Item", Description = "",
            Type = (int)AssetType.Notecard, InvType = (int)InventoryType.Notecard, ThumbnailID = thumbnail,
        };
        part.Inventory.AddInventoryItem(item, false);
        var legacy = (TaskInventoryItem)item.Clone();
        legacy.ThumbnailID = null;
        legacy.Name = "Renamed";
        Assert.True(part.Inventory.UpdateInventoryItem(legacy, false));
        Assert.Equal(thumbnail, part.Inventory.GetInventoryItem(item.ItemID).ThumbnailID);

        var region = UUID.Random();
        var store = new SQLiteSimulationData(connectionString);
        try
        {
            store.StoreObject(group, region);
            store.StorePrimInventory(part.UUID, [legacy]);
        }
        finally { store.Dispose(); }
        var reader = new SQLiteSimulationData(connectionString);
        try
        {
            var restored = Assert.Single(reader.LoadObjects(region));
            Assert.Equal(thumbnail, restored.RootPart.Inventory.GetInventoryItem(item.ItemID).ThumbnailID);
        }
        finally { reader.Dispose(); }
        var xml = OpenSim.Region.Framework.Scenes.Serialization.SceneObjectSerializer.ToXml2Format(group);
        var roundtrip = OpenSim.Region.Framework.Scenes.Serialization.SceneObjectSerializer.FromXml2Format(xml);
        Assert.Equal(thumbnail, roundtrip.RootPart.Inventory.GetInventoryItem(item.ItemID).ThumbnailID);
    }

    private sealed class Xfer : OpenSim.Region.Framework.Interfaces.IXfer
    {
        public byte[] Data;
        public bool AddNewFile(string name, byte[] data) { Data = data; return true; }
    }

    [Fact]
    public void TaskThumbnail_ViewerFileIncludesThumbnailAndScriptRuntime()
    {
        var scene = new SceneHelpers().SetupScene();
        var owner = UUID.Random();
        var group = SceneHelpers.AddSceneObject(scene, 1, owner, "Box", 0x10);
        var item = TaskInventoryHelpers.AddScript(scene.AssetService, group.RootPart, "Script", "default { }");
        item.ThumbnailID = UUID.Random();
        item.Flags = ScriptCompileTargets.LslOnLuauFlag;
        var xfer = new Xfer();

        group.RootPart.Inventory.RequestInventoryFile(new TestClient(SceneHelpers.GenerateAgentData(owner), scene), xfer);

        var line = Assert.Single(System.Text.Encoding.UTF8.GetString(xfer.Data).Split('\n'), line => line.TrimStart().StartsWith("metadata\t"));
        var xml = line.TrimStart()["metadata\t".Length..];
        var map = Assert.IsType<OpenMetaverse.StructuredData.OSDMap>(OpenMetaverse.StructuredData.OSDParser.DeserializeLLSDXml(xml));
        Assert.Equal(item.ThumbnailID, Assert.IsType<OpenMetaverse.StructuredData.OSDMap>(map["thumbnail"])["asset_id"].AsUUID());
        Assert.Equal("luau", Assert.IsType<OpenMetaverse.StructuredData.OSDMap>(map["script"])["runtime"].AsString());
    }

    [Theory]
    [InlineData((short)-1, (short)47)]
    [InlineData((short)47, (short)-1)]
    [InlineData((short)-1, (short)26)]
    [InlineData((short)26, (short)54)]
    public void UpdateFolder_UnprotectedTypeChange_IsPersisted(short before, short after)
    {
        var service = Service();
        var owner = UUID.Random();
        service.CreateUserInventory(owner);
        var folder = new InventoryFolderBase(UUID.Random(), "Folder", owner, before, service.GetRootFolder(owner).ID, 1);
        Assert.True(service.AddFolder(folder));
        folder.Type = after;

        Assert.True(service.UpdateFolder(folder));
        Assert.Equal(after, service.GetFolder(owner, folder.ID).Type);
    }

    private static InventoryItemBase Item(UUID owner, UUID folder) => new(UUID.Random(), owner)
    {
        Name = "Item", Folder = folder, CreatorId = owner.ToString(), CreatorData = "", Description = "",
        AssetID = UUID.Random(), AssetType = (int)AssetType.Notecard, InvType = (int)InventoryType.Notecard,
    };

    [Fact]
    public void GetOrphanedItems_ReturnsOnlyOwnedItemsWithMissingParents()
    {
        var service = Service();
        var owner = UUID.Random();
        var other = UUID.Random();
        service.CreateUserInventory(owner);
        service.CreateUserInventory(other);
        var root = service.GetRootFolder(owner);
        var missing = Item(owner, UUID.Random());
        var zero = Item(owner, UUID.Zero);
        var foreignParent = Item(owner, service.GetRootFolder(other).ID);
        Assert.True(service.AddItem(Item(owner, root.ID)));
        foreach (var item in new[] { missing, zero, foreignParent, Item(other, UUID.Random()) })
        {
            Assert.False(service.AddItem(item));
            Assert.True(service.SeedItem(item));
        }

        var orphans = ((OpenSim.Services.Interfaces.IInventoryService)service).GetOrphanedItems(owner);

        Assert.Equivalent(new[] { missing.ID, zero.ID, foreignParent.ID }, orphans.Select(item => item.ID).ToArray(), true);
        Assert.All(orphans, item => Assert.Equal(owner, item.Owner));
    }
}
