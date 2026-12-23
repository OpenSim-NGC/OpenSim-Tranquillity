/*
 * Copyright (c) 2026 Legion Builds
 *
 * This Source Code Form is subject to the terms of the
 * Mozilla Public License, v. 2.0. If a copy of the MPL was not distributed
 * with this file, You can obtain one at http://mozilla.org/MPL/2.0/.
 */

using System;
using OpenMetaverse;
using OpenSim.Framework;
using OpenSim.Services.Interfaces;
using Phlox.ScriptEngine;
using Xunit;

namespace InWorldz.Phlox.Tests;

/// <summary>
/// The synchronous key-value forms (llCreateKeyValueSL / llReadKeyValueSL / llUpdateKeyValueSL and
/// llClearKeyValue) against a dictionary-backed IExperienceService: empty values are stored values, not
/// missing keys; key limits count UTF-8 bytes, not characters; and a clear empties stores over one page.
/// </summary>
public class KeyValueSyncTests
{
    private const int KeyNotFound = 14;

    private sealed class Rig : IDisposable
    {
        public readonly SchedulerHarness H = new();
        public readonly KeyValueSlFormTests.FakeStore Store = new();
        public readonly UUID Experience = UUID.Random();
        public readonly LSLSystemAPI Api;

        public Rig()
        {
            H.Scene.RegisterModuleInterface<IExperienceService>(Store);
            var item = new TaskInventoryItem
            {
                ItemID = UUID.Random(), AssetID = UUID.Random(), Name = "script",
                Type = (int)AssetType.LSLText, InvType = (int)InventoryType.LSL,
                ExperienceID = Experience
            };
            H.Prim.Inventory.AddInventoryItem(item, false);
            Api = new LSLSystemAPI(H.Engine, H.Prim, H.Prim.LocalId, item.ItemID);
        }

        public void Dispose() => H.Dispose();
    }

    [Fact]
    public void ReadKeyValueSL_StoredEmptyValue_IsSuccessNotMissing()
    {
        using var r = new Rig();
        Assert.Equal("1,", r.Api.llCreateKeyValueSL("empty", ""));
        Assert.Equal("1,", r.Api.llReadKeyValueSL("empty"));
        Assert.Equal("0," + KeyNotFound, r.Api.llReadKeyValueSL("absent"));
    }

    [Fact]
    public void CreateKeyValueSL_MultiByteKeyOverByteLimit_IsRejected()
    {
        using var r = new Rig();
        // 600 two-byte characters: 600 chars, 1200 UTF-8 bytes, over the 1011-byte limit.
        string key = new string('é', 600);
        Assert.Equal("0,13", r.Api.llCreateKeyValueSL(key, "v")); // XP_ERROR_STORAGE_EXCEPTION (bad key)
        Assert.Equal(0, r.Store.GetKeyCount(r.Experience));
    }

    [Fact]
    public void ClearKeyValue_EmptiesStoreOverOnePage()
    {
        using var r = new Rig();
        for (int i = 0; i < 2500; i++)
            Assert.Equal("1,v", r.Api.llCreateKeyValueSL("k" + i, "v"));
        Assert.Equal(2500, r.Store.GetKeyCount(r.Experience));

        Assert.Equal(0, r.Api.llClearKeyValue());

        Assert.Equal(0, r.Store.GetKeyCount(r.Experience));
    }

    [Fact]
    public void ClearKeyValue_WithoutStore_Fails()
    {
        using var h = new SchedulerHarness();
        var item = new TaskInventoryItem
        {
            ItemID = UUID.Random(), AssetID = UUID.Random(), Name = "script",
            Type = (int)AssetType.LSLText, InvType = (int)InventoryType.LSL
        };
        h.Prim.Inventory.AddInventoryItem(item, false);
        var api = new LSLSystemAPI(h.Engine, h.Prim, h.Prim.LocalId, item.ItemID);

        Assert.Equal(-1, api.llClearKeyValue());
    }
}
