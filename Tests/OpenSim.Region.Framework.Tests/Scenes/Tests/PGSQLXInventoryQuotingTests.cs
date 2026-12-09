/*
 * Copyright (c) 2025, Tranquillity - OpenSimulator NGC
 * Utopia Skye LLC
 *
 * This Source Code Form is subject to the terms of the
 * Mozilla Public License, v. 2.0. If a copy of the MPL was not distributed
 * with this file, You can obtain one at http://mozilla.org/MPL/2.0/.
 */

using System;
using Npgsql;
using OpenMetaverse;
using OpenSim.Data;
using OpenSim.Data.PGSQL;
using Xunit;
using PermissionMask = OpenSim.Framework.PermissionMask;

namespace OpenSim.Region.Framework.Scenes.Tests;

/// <summary>
/// Runs the PostgreSQL inventory statements that are written by hand rather than built by the generic table handler:
/// active gestures, asset permissions, folder move and folder version. The inventory columns are created with quoted
/// mixed-case names ("avatarID", "folderID"), and PostgreSQL folds an unquoted name to lower case, so each of these
/// statements must quote them.
///
/// Each test gets a new database on the server named by <see cref="PGSQLServerFactAttribute.EnvVar"/>, dropped when
/// it ends. It drops only its own connection pool, so the class runs in parallel with others.
/// </summary>
public class PGSQLXInventoryQuotingTests : IDisposable
{
    private Action m_cleanup;

    public void Dispose()
    {
        try { m_cleanup?.Invoke(); } catch { /* best effort */ }
        m_cleanup = null;
    }

    [PGSQLServerFact]
    public void PGSQL_GetActiveGestures_ReturnsOnlyTheActiveGestures()
    {
        string conn = NewDatabase();
        UUID agent = UUID.Random();
        XInventoryFolder folder = Folder(agent, UUID.Zero, "Gestures");
        XInventoryItem active = Item(agent, folder.folderID, (int)AssetType.Gesture, 1, UUID.Random(), 0);
        XInventoryItem inactive = Item(agent, folder.folderID, (int)AssetType.Gesture, 0, UUID.Random(), 0);
        XInventoryItem otherOwner = Item(UUID.Random(), folder.folderID, (int)AssetType.Gesture, 1, UUID.Random(), 0);

        PGSQLXInventoryData data = new PGSQLXInventoryData(conn, string.Empty);
        Assert.True(data.StoreFolder(folder));
        Assert.True(data.StoreItem(active));
        Assert.True(data.StoreItem(inactive));
        Assert.True(data.StoreItem(otherOwner));

        XInventoryItem gesture = Assert.Single(data.GetActiveGestures(agent));
        Assert.Equal(active.inventoryID, gesture.inventoryID);
    }

    [PGSQLServerFact]
    public void PGSQL_GetAssetPermissions_CombinesThePermissionsOfTheOwnersItems()
    {
        string conn = NewDatabase();
        UUID agent = UUID.Random();
        UUID asset = UUID.Random();
        XInventoryFolder folder = Folder(agent, UUID.Zero, "Objects");

        PGSQLXInventoryData data = new PGSQLXInventoryData(conn, string.Empty);
        Assert.True(data.StoreFolder(folder));
        Assert.True(data.StoreItem(Item(agent, folder.folderID, (int)AssetType.Animation, 0, asset, (int)PermissionMask.Copy)));
        Assert.True(data.StoreItem(Item(agent, folder.folderID, (int)AssetType.Animation, 0, asset, (int)PermissionMask.Transfer)));
        Assert.True(data.StoreItem(Item(UUID.Random(), folder.folderID, (int)AssetType.Animation, 0, asset, (int)PermissionMask.Modify)));

        Assert.Equal((int)(PermissionMask.Copy | PermissionMask.Transfer), data.GetAssetPermissions(agent, asset));
    }

    [PGSQLServerFact]
    public void PGSQL_MoveFolder_PutsTheFolderUnderTheNewParent()
    {
        string conn = NewDatabase();
        UUID agent = UUID.Random();
        XInventoryFolder root = Folder(agent, UUID.Zero, "My Inventory");
        XInventoryFolder trash = Folder(agent, root.folderID, "Trash");
        XInventoryFolder moved = Folder(agent, root.folderID, "Moved");

        PGSQLXInventoryData data = new PGSQLXInventoryData(conn, string.Empty);
        Assert.True(data.StoreFolder(root));
        Assert.True(data.StoreFolder(trash));
        Assert.True(data.StoreFolder(moved));

        Assert.True(data.MoveFolder(moved.folderID.ToString(), trash.folderID.ToString()));

        PGSQLXInventoryData reader = new PGSQLXInventoryData(conn, string.Empty);
        XInventoryFolder loaded = Assert.Single(reader.GetFolder("folderID", moved.folderID.ToString()));
        Assert.Equal(trash.folderID, loaded.parentFolderID);
    }

    [PGSQLServerFact]
    public void PGSQL_StoreItem_IncrementsTheFolderVersion()
    {
        string conn = NewDatabase();
        UUID agent = UUID.Random();
        XInventoryFolder folder = Folder(agent, UUID.Zero, "Notecards");

        PGSQLXInventoryData data = new PGSQLXInventoryData(conn, string.Empty);
        Assert.True(data.StoreFolder(folder));
        Assert.True(data.StoreItem(Item(agent, folder.folderID, (int)AssetType.Notecard, 0, UUID.Random(), 0)));
        Assert.True(data.StoreItem(Item(agent, folder.folderID, (int)AssetType.Notecard, 0, UUID.Random(), 0)));

        XInventoryFolder loaded = Assert.Single(data.GetFolder("folderID", folder.folderID.ToString()));
        Assert.Equal(folder.version + 2, loaded.version);
    }

    private static XInventoryFolder Folder(UUID agent, UUID parent, string name) =>
        new XInventoryFolder { folderID = UUID.Random(), agentID = agent, parentFolderID = parent, folderName = name, type = -1, version = 1 };

    private static XInventoryItem Item(UUID owner, UUID folder, int assetType, int flags, UUID asset, int currentPermissions) =>
        new XInventoryItem
        {
            inventoryID = UUID.Random(), avatarID = owner, parentFolderID = folder, assetID = asset,
            assetType = assetType, invType = assetType, flags = flags, inventoryName = "Item", inventoryDescription = "",
            inventoryCurrentPermissions = currentPermissions, creatorID = owner.ToString(), creationDate = 1700002000
        };

    /// <summary>Creates a new database on the PostgreSQL server and returns its connection string.</summary>
    private string NewDatabase()
    {
        string server = Environment.GetEnvironmentVariable(PGSQLServerFactAttribute.EnvVar);
        string name = "xinvquote_" + Guid.NewGuid().ToString("N");
        string admin = new NpgsqlConnectionStringBuilder(server) { Database = "postgres", Pooling = false }.ConnectionString;
        string conn = new NpgsqlConnectionStringBuilder(server) { Database = name }.ConnectionString;

        Admin(admin, $"CREATE DATABASE \"{name}\"");
        m_cleanup = () =>
        {
            using (NpgsqlConnection c = new NpgsqlConnection(conn))
                NpgsqlConnection.ClearPool(c);
            Admin(admin, $"DROP DATABASE IF EXISTS \"{name}\"");
        };
        return conn;
    }

    private static void Admin(string admin, string sql)
    {
        using NpgsqlConnection c = new NpgsqlConnection(admin);
        c.Open();
        using NpgsqlCommand cmd = new NpgsqlCommand(sql, c);
        cmd.ExecuteNonQuery();
    }
}
