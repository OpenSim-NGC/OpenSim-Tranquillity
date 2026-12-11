/* Copyright (c) 2026 OpenSim contributors
 *
 * This Source Code Form is subject to the terms of the Mozilla Public
 * License, v. 2.0. If a copy of the MPL was not distributed with this
 * file, You can obtain one at https://mozilla.org/MPL/2.0/.
 */

using System.Reflection;
using OpenSim.Framework;
using OpenSim.Region.CoreModules.World.Serialiser;
using OpenSim.Region.CoreModules.World.Terrain;
using OpenSim.Region.Framework.Scenes;
using OpenSim.Tests.Common;
using Xunit;

namespace OpenSim.Region.CoreModules.World.Archiver.Tests;

/// <summary>
/// "save oar" while the region restarts wrote an OAR with no terrain and no objects, said "Finished writing out OAR",
/// and left it in place of any earlier file of that name. Loading it would wipe a region.
/// </summary>
[Collection("FireAndForgetMethod")]
public class ArchiveSaveFailureTests : OpenSimTestCase
{
    private readonly string m_dir = Path.Combine(Path.GetTempPath(), "oarsave-" + Guid.NewGuid().ToString("N"));

    public override void SetUp()
    {
        base.SetUp();
        Util.FireAndForgetMethod = FireAndForgetMethod.RegressionTest;
        Directory.CreateDirectory(m_dir);
    }

    public override void Dispose()
    {
        Util.FireAndForgetMethod = Util.DefaultFireAndForgetMethod;
        if (Directory.Exists(m_dir))
            Directory.Delete(m_dir, true);
        base.Dispose();
    }

    private sealed record Region(Scene Scene, ArchiverModule Archiver, List<string> SavedMessages);

    private static Region MakeRegion(bool withTerrain)
    {
        var archiver = new ArchiverModule();
        Scene scene = new SceneHelpers().SetupScene();
        if (withTerrain)
            SceneHelpers.SetupSceneModules(scene, archiver, new SerialiserModule(), new TerrainModule());
        else
            SceneHelpers.SetupSceneModules(scene, archiver, new SerialiserModule());
        var messages = new List<string>();
        scene.EventManager.OnOarFileSaved += (_, message) => messages.Add(message);
        return new Region(scene, archiver, messages);
    }

    private static void SetShuttingDown(Scene scene)
        => typeof(Scene).GetField("m_shuttingDown", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(scene, true);

    [Fact]
    public void SaveOar_RegionClosing_WritesNoFileAndReportsTheFailure()
    {
        Region region = MakeRegion(withTerrain: true);
        SetShuttingDown(region.Scene);
        string path = Path.Combine(m_dir, "closing.oar");

        Assert.Throws<InvalidOperationException>(
            () => region.Archiver.ArchiveRegion(path, Guid.NewGuid(), new Dictionary<string, object>()));

        Assert.Empty(Directory.GetFiles(m_dir));
        string message = Assert.Single(region.SavedMessages);
        Assert.Contains("closing", message);
    }

    /// <summary>The terrain module is gone, as it is part way through a region restart.</summary>
    [Fact]
    public void SaveOar_TerrainModuleGone_LeavesTheEarlierFileAsItWas()
    {
        Region region = MakeRegion(withTerrain: false);
        string path = Path.Combine(m_dir, "backup.oar");
        byte[] earlier = [1, 2, 3, 4, 5];
        File.WriteAllBytes(path, earlier);

        Assert.ThrowsAny<Exception>(
            () => region.Archiver.ArchiveRegion(path, Guid.NewGuid(), new Dictionary<string, object>()));

        Assert.Equal(earlier, File.ReadAllBytes(path));
        Assert.Equal([path], Directory.GetFiles(m_dir));
        Assert.NotEqual(string.Empty, Assert.Single(region.SavedMessages));
    }

    [Fact]
    public void SaveOarCommand_TerrainModuleGone_IsAnErrorNotAnException()
    {
        Region region = MakeRegion(withTerrain: false);
        string path = Path.Combine(m_dir, "console.oar");

        Exception? error = Record.Exception(
            () => region.Archiver.HandleSaveOarConsoleCommand("archiver", ["save", "oar", path]));

        Assert.Null(error);
        Assert.False(File.Exists(path));
    }

    [Fact]
    public void SaveOarCommand_FolderDoesNotExist_IsAnErrorNotAnException()
    {
        Region region = MakeRegion(withTerrain: true);
        string path = Path.Combine(m_dir, "no-such-folder", "x.oar");

        Exception? error = Record.Exception(
            () => region.Archiver.HandleSaveOarConsoleCommand("archiver", ["save", "oar", path]));

        Assert.Null(error);
    }

    /// <summary>The error named the temporary "x.oar.part" file, not the folder that is missing.</summary>
    [Fact]
    public void SaveOar_FolderDoesNotExist_TheErrorNamesTheFolder()
    {
        Region region = MakeRegion(withTerrain: true);
        string folder = Path.Combine(m_dir, "no-such-folder");

        Exception error = Assert.ThrowsAny<Exception>(
            () => region.Archiver.ArchiveRegion(Path.Combine(folder, "x.oar"), Guid.NewGuid(), new Dictionary<string, object>()));

        Assert.Contains(folder + " does not exist", error.Message);
        Assert.DoesNotContain(".part", error.Message);
    }

    [Fact]
    public void SaveOar_ToAFile_ReplacesTheEarlierFileAndLeavesNoPartFile()
    {
        Region region = MakeRegion(withTerrain: true);
        string path = Path.Combine(m_dir, "good.oar");
        File.WriteAllBytes(path, [1, 2, 3]);

        region.Archiver.ArchiveRegion(path, Guid.NewGuid(), new Dictionary<string, object>());

        Assert.Equal(string.Empty, Assert.Single(region.SavedMessages));
        Assert.Equal([path], Directory.GetFiles(m_dir));
        Assert.True(new FileInfo(path).Length > 100);

        // It loads back.
        var loader = new ArchiverModule();
        Scene target = new SceneHelpers().SetupScene();
        SceneHelpers.SetupSceneModules(target, loader, new SerialiserModule(), new TerrainModule());
        string? loadMessage = null;
        target.EventManager.OnOarFileLoaded += (_, _, message) => loadMessage = message;
        loader.DearchiveRegion(path);
        Assert.Equal(string.Empty, loadMessage);
    }
}
