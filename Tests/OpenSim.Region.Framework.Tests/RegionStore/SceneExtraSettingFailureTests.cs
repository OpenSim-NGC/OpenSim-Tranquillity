/* Copyright (c) 2026 Legion Builds
 *
 * This Source Code Form is subject to the terms of the Mozilla Public
 * License, v. 2.0. If a copy of the MPL was not distributed with this
 * file, You can obtain one at https://mozilla.org/MPL/2.0/.
 */

using System;
using OpenSim.Data.Null;
using OpenSim.Region.Framework.Scenes.Tests;
using OpenSim.Tests.Common;
using Xunit;

namespace OpenSim.Region.Framework.RegionStore.Tests;

/// <summary>
/// A region's extra setting whose write to the data store fails keeps the value it had, so that the same call made
/// again writes to the store again.
/// </summary>
public class SceneExtraSettingFailureTests : OpenSimTestCase
{
    private const string Name = "example_setting";

    private readonly SceneHelpers _helpers = new();
    private readonly TestScene _scene;
    private readonly NullDataService _data;

    public SceneExtraSettingFailureTests()
    {
        _scene = _helpers.SetupScene();
        _data = (NullDataService)_helpers.SimDataService;
    }

    private bool IsStored(out string value) => _data.GetExtra(_scene.RegionInfo.RegionID).TryGetValue(Name, out value);

    [Fact]
    public void StoreExtraSetting_WhenTheWriteFails_KeepsTheOldValueAndARetryWritesIt()
    {
        _scene.StoreExtraSetting(Name, "first");
        _data.ExtraWriteFailure = new InvalidOperationException("store unreachable");

        Assert.Throws<InvalidOperationException>(() => _scene.StoreExtraSetting(Name, "second"));
        Assert.Equal("first", _scene.GetExtraSetting(Name));

        _data.ExtraWriteFailure = null;
        _scene.StoreExtraSetting(Name, "second");

        Assert.Equal("second", _scene.GetExtraSetting(Name));
        Assert.True(IsStored(out string stored));
        Assert.Equal("second", stored);
    }

    [Fact]
    public void RemoveExtraSetting_WhenTheWriteFails_KeepsTheValueAndARetryRemovesIt()
    {
        _scene.StoreExtraSetting(Name, "first");
        _data.ExtraWriteFailure = new InvalidOperationException("store unreachable");

        Assert.Throws<InvalidOperationException>(() => _scene.RemoveExtraSetting(Name));
        Assert.Equal("first", _scene.GetExtraSetting(Name));

        _data.ExtraWriteFailure = null;
        _scene.RemoveExtraSetting(Name);

        Assert.Equal(string.Empty, _scene.GetExtraSetting(Name));
        Assert.False(IsStored(out _));
    }
}
