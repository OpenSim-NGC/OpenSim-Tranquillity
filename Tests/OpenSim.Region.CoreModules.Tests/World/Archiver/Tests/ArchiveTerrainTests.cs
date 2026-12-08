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
using OpenSim.Framework.Serialization;
using OpenSim.Region.CoreModules.World.Serialiser;
using OpenSim.Region.CoreModules.World.Terrain;
using OpenSim.Region.Framework.Scenes;
using OpenSim.Tests.Common;
using Xunit;

namespace OpenSim.Region.CoreModules.World.Archiver.Tests;

/// <summary>
/// A region's terrain survives an OAR save and load whatever its height.
/// </summary>
[Collection("FireAndForgetMethod")]
public class ArchiveTerrainTests : OpenSimTestCase
{
    public override void SetUp()
    {
        base.SetUp();
        Util.FireAndForgetMethod = FireAndForgetMethod.RegressionTest;
    }

    public override void Dispose()
    {
        Util.FireAndForgetMethod = Util.DefaultFireAndForgetMethod;
        base.Dispose();
    }

    [Theory]
    [InlineData(4094.5f)]
    [InlineData(4095f)]
    [InlineData(4100f)]
    [InlineData(50000f)]
    public void SaveAndLoadOar_TerrainCellAtHeight_KeepsTheHeight(float height)
    {
        var saveArchiver = new ArchiverModule();
        Scene source = new SceneHelpers().SetupScene();
        SceneHelpers.SetupSceneModules(source, saveArchiver, new SerialiserModule(), new TerrainModule());
        source.Heightmap[10, 20] = height;
        var saved = new ManualResetEvent(false);
        string? saveMessage = null;
        source.EventManager.OnOarFileSaved += (guid, message) => { saveMessage = message; saved.Set(); };
        var oar = new MemoryStream();
        saveArchiver.ArchiveRegion(oar, Guid.NewGuid());
        Assert.True(saved.WaitOne(60000), "the OAR was not saved");
        Assert.True(string.IsNullOrEmpty(saveMessage), saveMessage);
        Assert.Equal(256 * 256 * 4, TerrainMemberLength(oar.ToArray()));

        var loadArchiver = new ArchiverModule();
        Scene target = new SceneHelpers().SetupScene();
        SceneHelpers.SetupSceneModules(target, loadArchiver, new SerialiserModule(), new TerrainModule());
        var loaded = new ManualResetEvent(false);
        string? loadMessage = null;
        target.EventManager.OnOarFileLoaded += (guid, scenes, message) => { loadMessage = message; loaded.Set(); };
        loadArchiver.DearchiveRegion(new MemoryStream(oar.ToArray()));

        Assert.True(loaded.WaitOne(60000), "the OAR was not loaded");
        Assert.True(string.IsNullOrEmpty(loadMessage), loadMessage);
        Assert.Equal(height, target.Heightmap[10, 20]);
    }

    private static int TerrainMemberLength(byte[] tar)
    {
        var reader = new TarArchiveReader(new MemoryStream(tar));
        try
        {
            byte[] data;
            while ((data = reader.ReadEntry(out string path, out _)) is not null)
            {
                if (path.StartsWith(ArchiveConstants.TERRAINS_PATH, StringComparison.Ordinal))
                    return data.Length;
            }
            return -1;
        }
        finally
        {
            reader.Close();
        }
    }
}
