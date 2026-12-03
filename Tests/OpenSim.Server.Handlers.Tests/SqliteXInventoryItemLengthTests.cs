/*
 * Copyright (c) 2025, Tranquillity - OpenSimulator NGC
 * Utopia Skye LLC
 *
 * This Source Code Form is subject to the terms of the
 * Mozilla Public License, v. 2.0. If a copy of the MPL was not distributed
 * with this file, You can obtain one at http://mozilla.org/MPL/2.0/.
 */

using OpenMetaverse;
using OpenSim.Data;
using OpenSim.Data.SQLite;
using Xunit;
using Assert = Xunit.Assert;

namespace OpenSim.Server.Handlers.Tests;

/// <summary>
/// SQLiteXInventoryData.StoreItem shortens a name past 64 UTF-16 units and a description past 128. A character
/// outside the Basic Multilingual Plane (an emoji) is two units; a cut between them would leave a lone high
/// surrogate, which SQLite stores as UTF-8 and reads back as U+FFFD. A SQLite store keeps one connection per table
/// type for the process, so every test here shares one database, with items of its own.
/// </summary>
[Collection("SQLite stores")]
public class SqliteXInventoryItemLengthTests
{
    private const string Emoji = "\U0001F600";

    private static readonly string s_dir = Environment.GetEnvironmentVariable("SQLITE_QUERY_TEST_DIR")
        is { Length: > 0 } dir ? dir : AppContext.BaseDirectory;
    private static readonly System.Lazy<SQLiteXInventoryData> s_store = new(() => new SQLiteXInventoryData(
        "Data Source=" + Path.Combine(s_dir, "xinventory-" + Guid.NewGuid().ToString("N") + ".db") + ";Version=3",
        string.Empty));

    private static XInventoryItem Item(string name, string description) => new()
    {
        inventoryID = UUID.Random(),
        assetID = UUID.Random(),
        avatarID = UUID.Random(),
        parentFolderID = UUID.Random(),
        creatorID = UUID.Random().ToString(),
        inventoryName = name,
        inventoryDescription = description,
    };

    private static XInventoryItem StoreAndReadBack(XInventoryItem item)
    {
        UUID id = item.inventoryID;
        Assert.True(s_store.Value.StoreItem(item));
        return Assert.Single(s_store.Value.GetItems(["inventoryID"], [id.ToString()]));
    }

    [Fact]
    public void StoreItem_NameWithEmojiAcrossTheLimit_DropsTheEmojiWhole()
    {
        string kept = new('a', 63);

        XInventoryItem stored = StoreAndReadBack(Item(kept + Emoji + "tail", "description"));

        Assert.Equal(kept, stored.inventoryName);
    }

    [Fact]
    public void StoreItem_DescriptionWithEmojiAcrossTheLimit_DropsTheEmojiWhole()
    {
        string kept = new('b', 127);

        XInventoryItem stored = StoreAndReadBack(Item("name", kept + Emoji + "tail"));

        Assert.Equal(kept, stored.inventoryDescription);
    }

    [Fact]
    public void StoreItem_EmojiEndingAtTheLimit_IsKept()
    {
        string name = new string('a', 62) + Emoji;
        string description = new string('b', 126) + Emoji;

        XInventoryItem stored = StoreAndReadBack(Item(name + "tail", description + "tail"));

        Assert.Equal(name, stored.inventoryName);
        Assert.Equal(description, stored.inventoryDescription);
    }
}
