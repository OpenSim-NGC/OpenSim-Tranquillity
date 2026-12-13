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
using OpenMetaverse;
using OpenSim.Framework;
using OpenSim.Framework.Serialization;
using OpenSim.Region.CoreModules.World.Serialiser;
using OpenSim.Region.CoreModules.World.Terrain;
using OpenSim.Region.Framework.Scenes;
using OpenSim.Tests.Common;
using Xunit;

namespace OpenSim.Region.CoreModules.World.Archiver.Tests;

/// <summary>
/// An archive member counts as part of a region, or as an object, asset, terrain, settings or parcel file, only
/// when its path starts with that prefix character for character. A character that a culture-aware comparison
/// ignores, such as U+0001, does not make a path match.
/// </summary>
[Collection("FireAndForgetMethod")]
public class ArchivePathPrefixTests : OpenSimTestCase
{
    private CultureInfo m_culture = null!;

    public override void SetUp()
    {
        base.SetUp();
        Util.FireAndForgetMethod = FireAndForgetMethod.RegressionTest;
        // Culture-aware string comparison follows the current culture; pin one so the result does not depend on the
        // machine running the test.
        m_culture = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = new CultureInfo("en-US");
    }

    public override void Dispose()
    {
        CultureInfo.CurrentCulture = m_culture;
        Util.FireAndForgetMethod = Util.DefaultFireAndForgetMethod;
        base.Dispose();
    }

    [Fact]
    public void GetRegionFromPath_ControlCharacterBeforeRegionsPrefix_IsNotARegionMember()
    {
        Scene scene = new SceneHelpers().SetupScene();
        var info = new DearchiveScenesInfo { MultiRegionFormat = true };
        info.StartRow();
        info.StartRegion();
        info.SetRegionOriginalID(UUID.Random().ToString());
        info.SetRegionDirectory("1_1_West");
        var simulatorScenes = new ArchiveScenesGroup();
        simulatorScenes.AddScene(scene);
        simulatorScenes.CalcSceneLocations();
        info.SetSimulatorScenes(scene, simulatorScenes);
        string path = "\u0001regions/1_1_West/x.txt";

        bool use = info.GetRegionFromPath(path, out Scene found, out string relativePath);

        Assert.True(use);
        Assert.Null(found);
        Assert.Equal(path, relativePath);
    }

    [Fact]
    public void GetRegionFromPath_RegionsPrefix_IsARegionMember()
    {
        Scene scene = new SceneHelpers().SetupScene();
        var info = new DearchiveScenesInfo { MultiRegionFormat = true };
        info.StartRow();
        info.StartRegion();
        info.SetRegionOriginalID(UUID.Random().ToString());
        info.SetRegionDirectory("1_1_West");
        var simulatorScenes = new ArchiveScenesGroup();
        simulatorScenes.AddScene(scene);
        simulatorScenes.CalcSceneLocations();
        info.SetSimulatorScenes(scene, simulatorScenes);

        bool use = info.GetRegionFromPath("regions/1_1_West/x.txt", out Scene found, out string relativePath);

        Assert.True(use);
        Assert.Same(scene, found);
        Assert.Equal("x.txt", relativePath);
    }

    [Fact]
    public void DearchiveRegion_ObjectMemberWithControlCharacterBeforePrefix_IsNotLoaded()
    {
        var saveArchiver = new ArchiverModule();
        Scene source = new SceneHelpers().SetupScene();
        SceneHelpers.SetupSceneModules(source, saveArchiver, new SerialiserModule(), new TerrainModule());
        source.AddNewSceneObject(SceneHelpers.CreateSceneObject(1, UUID.Random(), "Example Object", 0x10), true);
        var saved = new ManualResetEvent(false);
        source.EventManager.OnOarFileSaved += (guid, message) => saved.Set();
        var oar = new MemoryStream();
        saveArchiver.ArchiveRegion(oar, Guid.NewGuid());
        Assert.True(saved.WaitOne(60000), "the OAR was not saved");
        byte[] renamed = RenameMembers(oar.ToArray(), ArchiveConstants.OBJECTS_PATH, "\u0001" + ArchiveConstants.OBJECTS_PATH);

        var loadArchiver = new ArchiverModule();
        Scene target = new SceneHelpers().SetupScene();
        SceneHelpers.SetupSceneModules(target, loadArchiver, new SerialiserModule(), new TerrainModule());
        var loaded = new ManualResetEvent(false);
        string? loadMessage = null;
        target.EventManager.OnOarFileLoaded += (guid, scenes, message) => { loadMessage = message; loaded.Set(); };
        loadArchiver.DearchiveRegion(new MemoryStream(renamed));

        Assert.True(loaded.WaitOne(60000), "the OAR was not loaded");
        Assert.True(string.IsNullOrEmpty(loadMessage), loadMessage);
        Assert.Empty(target.GetSceneObjectGroups());
    }

    /// <summary>
    /// Copies a tar archive, giving every member whose path starts with <paramref name="prefix"/> the prefix
    /// <paramref name="replacement"/> instead.
    /// </summary>
    private static byte[] RenameMembers(byte[] tar, string prefix, string replacement)
    {
        var reader = new TarArchiveReader(new MemoryStream(tar));
        var output = new MemoryStream();
        var writer = new TarArchiveWriter(output);
        byte[] data;
        while ((data = reader.ReadEntry(out string path, out _)) is not null)
        {
            if (path.StartsWith(prefix, StringComparison.Ordinal))
                path = replacement + path.Substring(prefix.Length);
            writer.WriteFile(path, data);
        }
        reader.Close();
        writer.Close();
        return output.ToArray();
    }
}
