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

using OpenMetaverse;
using OpenSim.Framework;
using OpenSim.Region.CoreModules.World.Serialiser;
using OpenSim.Region.CoreModules.World.Terrain;
using OpenSim.Region.Framework.Scenes;
using OpenSim.Tests.Common;
using Xunit;

namespace OpenSim.Region.CoreModules.World.Archiver.Tests;

/// <summary>
/// "load oar" stops without loading when one of its options has a value that does not parse.
/// </summary>
[Collection("FireAndForgetMethod")]
public class LoadOarCommandTests : OpenSimTestCase
{
    private string m_dir = null!;

    public override void SetUp()
    {
        base.SetUp();
        Util.FireAndForgetMethod = FireAndForgetMethod.RegressionTest;
        m_dir = Path.Combine(Path.GetTempPath(), "load-oar-command-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(m_dir);
    }

    public override void Dispose()
    {
        Directory.Delete(m_dir, true);
        Util.FireAndForgetMethod = Util.DefaultFireAndForgetMethod;
        base.Dispose();
    }

    /// <summary>
    /// Saves a region with one object named "Archived Object" to a file and returns its path.
    /// </summary>
    private string SaveOar()
    {
        var archiver = new ArchiverModule();
        Scene source = new SceneHelpers().SetupScene();
        SceneHelpers.SetupSceneModules(source, archiver, new SerialiserModule(), new TerrainModule());
        source.AddNewSceneObject(SceneHelpers.CreateSceneObject(1, UUID.Random(), "Archived Object", 0x10), true);
        var saved = new ManualResetEvent(false);
        source.EventManager.OnOarFileSaved += (guid, message) => saved.Set();
        string path = Path.Combine(m_dir, "region.oar");
        archiver.ArchiveRegion(path, new Dictionary<string, object>());
        Assert.True(saved.WaitOne(60000), "the OAR was not saved");
        return path;
    }

    [Theory]
    [InlineData("--displacement", "<1,2>x")]
    [InlineData("--rotation", "ninety")]
    [InlineData("--rotation-center", "centre")]
    [InlineData("--bounding-origin", "origin")]
    [InlineData("--bounding-size", "size")]
    public void HandleLoadOarConsoleCommand_OptionThatDoesNotParse_DoesNotLoad(string option, string value)
    {
        string path = SaveOar();
        var archiver = new ArchiverModule();
        Scene target = new SceneHelpers().SetupScene();
        SceneHelpers.SetupSceneModules(target, archiver, new SerialiserModule(), new TerrainModule());
        target.AddNewSceneObject(SceneHelpers.CreateSceneObject(1, UUID.Random(), "Existing Object", 0x20), true);
        bool loaded = false;
        target.EventManager.OnOarFileLoaded += (guid, scenes, message) => loaded = true;

        archiver.HandleLoadOarConsoleCommand("", ["load", "oar", option, value, path]);

        Assert.False(loaded, "the OAR was loaded");
        SceneObjectGroup kept = Assert.Single(target.GetSceneObjectGroups());
        Assert.StartsWith("Existing Object", kept.Name);
    }

    [Fact]
    public void HandleLoadOarConsoleCommand_OptionThatParses_Loads()
    {
        string path = SaveOar();
        var archiver = new ArchiverModule();
        Scene target = new SceneHelpers().SetupScene();
        SceneHelpers.SetupSceneModules(target, archiver, new SerialiserModule(), new TerrainModule());
        target.AddNewSceneObject(SceneHelpers.CreateSceneObject(1, UUID.Random(), "Existing Object", 0x20), true);
        var loaded = new ManualResetEvent(false);
        target.EventManager.OnOarFileLoaded += (guid, scenes, message) => loaded.Set();

        archiver.HandleLoadOarConsoleCommand("", ["load", "oar", "--displacement", "<0,0,0>", path]);

        Assert.True(loaded.WaitOne(60000), "the OAR was not loaded");
        SceneObjectGroup replaced = Assert.Single(target.GetSceneObjectGroups());
        Assert.StartsWith("Archived Object", replaced.Name);
    }
}
