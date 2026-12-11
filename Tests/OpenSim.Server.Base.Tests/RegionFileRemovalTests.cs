/*
 * Copyright (c) 2026 OpenSim contributors
 *
 * This Source Code Form is subject to the terms of the
 * Mozilla Public License, v. 2.0. If a copy of the MPL was not distributed
 * with this file, You can obtain one at http://mozilla.org/MPL/2.0/.
 */

using System.Runtime.CompilerServices;
using Nini.Config;
using OpenMetaverse;
using OpenSim.Framework;
using OpenSim.Region.Framework.Scenes;
using OpenSim.Server.RegionServer;
using OpenSim.Tests.Common;
using Xunit;

namespace OpenSim.Server.Base.Tests;

/// <summary>
/// "delete-region" and RemoteAdmin admin_delete_region closed the region but left it in its region file, so it was
/// loaded again at the next start. The section was "removed" by name, which the config collection ignores, and the
/// error went to an empty catch. A region that RemoteAdmin had saved to a file did not even know its file.
/// </summary>
public sealed class RegionFileRemovalTests : IDisposable
{
    private readonly string m_dir = Path.Combine(Path.GetTempPath(), "regionfile-" + Guid.NewGuid().ToString("N"));

    public RegionFileRemovalTests() => Directory.CreateDirectory(m_dir);

    public void Dispose() => Directory.Delete(m_dir, true);

    private static OpenSimBase Application(SceneHelpers helpers)
    {
        OpenSimBase application = (OpenSimBase)RuntimeHelpers.GetUninitializedObject(typeof(OpenSimBase));
        typeof(RegionApplicationBase).GetProperty(nameof(RegionApplicationBase.SceneManager))!
            .SetValue(application, helpers.SceneManager);
        return application;
    }

    private string WriteRegionsIni(params string[] names)
    {
        string path = Path.Combine(m_dir, "Regions.ini");
        File.WriteAllLines(path, names.SelectMany((name, i) => new[]
        {
            $"[{name}]",
            $"RegionUUID = {UUID.Random()}",
            $"Location = {1000 + i},1000",
            "InternalAddress = 127.0.0.1",
            $"InternalPort = {9910 + i}",
            "",
        }));
        return path;
    }

    [Fact]
    public void RemoveRegion_RegionInASharedIni_TakesOutOnlyItsSection()
    {
        string path = WriteRegionsIni("Alpha", "Throwaway", "Gamma");
        SceneHelpers helpers = new();
        Scene scene = helpers.SetupScene("Throwaway", UUID.Random(), 1001, 1000);
        scene.RegionInfo.RegionFile = path;

        Application(helpers).RemoveRegion(scene, true);

        IniConfigSource after = new(path);
        Assert.Null(after.Configs["Throwaway"]);
        Assert.NotNull(after.Configs["Alpha"]);
        Assert.NotNull(after.Configs["Gamma"]);
        Assert.Equal("9912", after.Configs["Gamma"].GetString("InternalPort"));
    }

    [Fact]
    public void RemoveRegion_LastRegionInItsIni_DeletesTheFile()
    {
        string path = WriteRegionsIni("Throwaway");
        SceneHelpers helpers = new();
        Scene scene = helpers.SetupScene("Throwaway", UUID.Random(), 1001, 1000);
        scene.RegionInfo.RegionFile = path;

        Application(helpers).RemoveRegion(scene, true);

        Assert.False(File.Exists(path));
    }

    /// <summary>A region created by RemoteAdmin admin_create_region with persist: its file is written by
    /// SaveRegionToFile.</summary>
    [Fact]
    public void RemoveRegion_RegionSavedToAFile_DeletesThatFile()
    {
        string path = Path.Combine(m_dir, "1032x1032-region.ini");
        SceneHelpers helpers = new();
        Scene scene = helpers.SetupScene("RaNew", UUID.Random(), 1032, 1032);
        scene.RegionInfo.SaveRegionToFile("dynamic region", path);
        Assert.True(File.Exists(path));

        Application(helpers).RemoveRegion(scene, true);

        Assert.False(File.Exists(path));
    }

    [Fact]
    public void RemoveRegion_WithoutCleanup_LeavesTheFile()
    {
        string path = WriteRegionsIni("Alpha", "Throwaway");
        SceneHelpers helpers = new();
        Scene scene = helpers.SetupScene("Throwaway", UUID.Random(), 1001, 1000);
        scene.RegionInfo.RegionFile = path;

        Application(helpers).RemoveRegion(scene, false);

        Assert.NotNull(new IniConfigSource(path).Configs["Throwaway"]);
    }
}
