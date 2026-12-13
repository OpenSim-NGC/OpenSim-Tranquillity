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
using OpenSim.Region.CoreModules.World.Terrain;
using OpenSim.Region.Framework.Scenes;
using OpenSim.Tests.Common;
using Xunit;

namespace OpenSim.Region.CoreModules.Terrain.Tests;

/// <summary>
/// LoadFromStream picks a loader only when the file name ends with the loader's extension character for
/// character. The OAR loader passes archive member names here.
/// </summary>
public class TerrainLoadFromStreamTests : OpenSimTestCase
{
    private CultureInfo m_culture = null!;

    public override void SetUp()
    {
        base.SetUp();
        // Culture-aware string comparison follows the current culture; pin one so the result does not depend on the
        // machine running the test.
        m_culture = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = new CultureInfo("en-US");
    }

    public override void Dispose()
    {
        CultureInfo.CurrentCulture = m_culture;
        base.Dispose();
    }

    [Theory]
    [InlineData("terrains/a.r32​")]
    [InlineData("terrains/a.r­32")]
    [InlineData("terrains/a.r32\u0000")]
    public void LoadFromStream_ExtensionMatchesOnlyIgnoringCharacters_IsRefused(string name)
    {
        TerrainModule tm = new TerrainModule();
        Scene scene = new SceneHelpers().SetupScene();
        SceneHelpers.SetupSceneModules(scene, tm);
        using var stream = new MemoryStream(new byte[256 * 256 * 4]);

        Assert.Throws<TerrainException>(() => tm.LoadFromStream(name, stream));
    }

    [Fact]
    public void LoadFromStream_R32Extension_LoadsTheHeightmap()
    {
        TerrainModule tm = new TerrainModule();
        Scene scene = new SceneHelpers().SetupScene();
        SceneHelpers.SetupSceneModules(scene, tm);
        var data = new byte[256 * 256 * 4];
        BitConverter.GetBytes(42f).CopyTo(data, 0);
        using var stream = new MemoryStream(data);

        tm.LoadFromStream("terrains/a.r32", stream);

        Assert.Equal(42f, scene.Heightmap[0, 0]);
    }
}
