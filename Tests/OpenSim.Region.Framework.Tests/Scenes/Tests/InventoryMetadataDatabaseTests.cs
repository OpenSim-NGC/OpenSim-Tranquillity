/* Copyright (c) 2026 OpenSim contributors
 *
 * This Source Code Form is subject to the terms of the Mozilla Public
 * License, v. 2.0. If a copy of the MPL was not distributed with this
 * file, You can obtain one at https://mozilla.org/MPL/2.0/.
 */
using System.Data.Common;
using MySqlConnector;
using Nini.Config;
using Npgsql;
using OpenMetaverse;
using OpenSim.Region.Framework.Interfaces;
using OpenSim.Data.MySQL;
using OpenSim.Data.PGSQL;
using OpenSim.Framework;
using OpenSim.Region.Framework.Scenes.Tests;
using OpenSim.Services.InventoryService;
using OpenSim.Tests.Common;
using Xunit;

namespace OpenSim.Region.Framework.Tests;

public class InventoryMetadataDatabaseTests : OpenSimTestCase
{
    [MySQLServerFact]
    public void MySQL_InventoryAndTaskMetadata_PersistAcrossReaders() => RoundTrip(false);

    [PGSQLServerFact]
    public void PostgreSQL_InventoryAndTaskMetadata_PersistAcrossReaders() => RoundTrip(true);

    private static void RoundTrip(bool postgres)
    {
        string server = Environment.GetEnvironmentVariable(postgres ? PGSQLServerFactAttribute.EnvVar : MySQLServerFactAttribute.EnvVar);
        string database = "ais_metadata_" + Guid.NewGuid().ToString("N");
        string admin = postgres
            ? new NpgsqlConnectionStringBuilder(server) { Database = "postgres", Pooling = false }.ConnectionString
            : new MySqlConnectionStringBuilder(server) { Database = "", Pooling = false }.ConnectionString;
        string connection = postgres
            ? new NpgsqlConnectionStringBuilder(server) { Database = database, Pooling = false }.ConnectionString
            : new MySqlConnectionStringBuilder(server) { Database = database, Pooling = false }.ConnectionString;
        DbConnection OpenAdmin() => postgres ? new NpgsqlConnection(admin) : new MySqlConnection(admin);
        string quoted = postgres ? "\"" + database + "\"" : "`" + database + "`";
        Exec(OpenAdmin(), "CREATE DATABASE " + quoted);
        try
        {
            var config = new IniConfigSource();
            var section = config.AddConfig("InventoryService");
            section.Set("StorageProvider", postgres ? "OpenSim.Data.PGSQL.dll" : "OpenSim.Data.MySQL.dll");
            section.Set("ConnectionString", connection);
            var service = new XInventoryService(config);
            var owner = UUID.Random();
            Assert.True(service.CreateUserInventory(owner));
            var folder = service.GetFolderForType(owner, FolderType.Clothing);
            var thumbnail = UUID.Random();
            folder.ThumbnailID = thumbnail;
            folder.IsFavorite = true;
            Assert.True(service.UpdateFolder(folder));
            var item = new InventoryItemBase(UUID.Random(), owner)
            {
                Name = "Item", CreatorId = owner.ToString(), Folder = folder.ID,
                AssetID = UUID.Random(), ThumbnailID = thumbnail, IsFavorite = true,
                AssetType = (int)AssetType.Notecard, InvType = (int)InventoryType.Notecard,
            };
            Assert.True(service.AddItem(item));
            var orphan = (InventoryItemBase)item.Clone();
            orphan.ID = UUID.Random();
            orphan.Folder = UUID.Random();
            Assert.True(service.AddItem(orphan));
            var reader = new XInventoryService(config);
            Assert.Equal(thumbnail, reader.GetFolder(owner, folder.ID).ThumbnailID);
            Assert.True(reader.GetFolder(owner, folder.ID).IsFavorite);
            Assert.Equal(thumbnail, reader.GetItem(owner, item.ID).ThumbnailID);
            Assert.True(reader.GetItem(owner, item.ID).IsFavorite);
            Assert.Equal(orphan.ID, Assert.Single(reader.GetOrphanedItems(owner)).ID);

            ISimulationDataStore RegionStore()
            {
                if (!postgres) return new MySQLSimulationData(connection);
                var store = new PGSQLSimulationData();
                store.Initialise(connection);
                return store;
            }
            var group = SceneHelpers.CreateSceneObject(1, owner);
            var task = new TaskInventoryItem
            {
                ItemID = UUID.Random(), AssetID = item.AssetID, CreatorID = owner, OwnerID = owner,
                ParentID = group.UUID, ParentPartID = group.UUID, Name = "Task item", Description = "",
                Type = (int)AssetType.Notecard, InvType = (int)InventoryType.Notecard, ThumbnailID = thumbnail,
            };
            var region = UUID.Random();
            var store = RegionStore();
            store.StoreObject(group, region);
            store.StorePrimInventory(group.UUID, [task]);
            var loaded = Assert.Single(RegionStore().LoadObjects(region));
            Assert.Equal(thumbnail, loaded.RootPart.Inventory.GetInventoryItem(task.ItemID).ThumbnailID);

            // Upgrade an existing primitems row from the immediately preceding region schema.
            DbConnection OpenData() => postgres ? new NpgsqlConnection(connection) : new MySqlConnection(connection);
            Exec(OpenData(), "ALTER TABLE primitems DROP COLUMN " + (postgres ? "\"thumbnailID\"" : "thumbnailID"));
            Exec(OpenData(), "UPDATE migrations SET version = " + (postgres ? 62 : 71) + " WHERE name = 'RegionStore'");
            var upgraded = Assert.Single(RegionStore().LoadObjects(region)).RootPart.Inventory.GetInventoryItem(task.ItemID);
            Assert.Equal(UUID.Zero, upgraded.ThumbnailID);
            Assert.Equal(task.AssetID, upgraded.AssetID);
        }
        finally { Exec(OpenAdmin(), "DROP DATABASE IF EXISTS " + quoted); }
    }

    private static void Exec(DbConnection connection, string sql)
    {
        using (connection)
        {
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = sql;
            command.ExecuteNonQuery();
        }
    }
}
