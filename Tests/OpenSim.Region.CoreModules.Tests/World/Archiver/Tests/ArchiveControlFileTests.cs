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

using System.Text;
using OpenSim.Framework.Serialization;
using OpenSim.Region.Framework.Scenes;
using OpenSim.Tests.Common;
using Xunit;

namespace OpenSim.Region.CoreModules.World.Archiver.Tests;

/// <summary>
/// The OAR control file is read the same way whether or not its elements are separated by whitespace.
/// </summary>
public class ArchiveControlFileTests : OpenSimTestCase
{
    private const string RegionA = "11111111-1111-1111-1111-111111111111";
    private const string RegionB = "22222222-2222-2222-2222-222222222222";

    private static DearchiveScenesInfo Load(string controlFile)
    {
        Scene scene = new SceneHelpers().SetupScene();
        var request = new ArchiveReadRequest(scene, Stream.Null, Guid.NewGuid(), new Dictionary<string, object>());
        return request.LoadControlFile(ArchiveConstants.CONTROL_FILE_PATH, Encoding.ASCII.GetBytes(controlFile), new DearchiveScenesInfo());
    }

    [Fact]
    public void LoadControlFile_CompactSingleRegion_ReadsEveryElement()
    {
        string xml =
            "<?xml version=\"1.0\" encoding=\"utf-16\"?><archive major_version=\"1\" minor_version=\"0\">" +
            "<creation_info><datetime>1700000000</datetime><id>" + RegionA + "</id></creation_info>" +
            "<assets_included>True</assets_included>" +
            "<region_info><size_in_meters>512,512</size_in_meters></region_info></archive>";

        DearchiveScenesInfo info = Load(xml);

        Assert.Equal(1700000000, info.LoadedCreationDateTime);
        Assert.Equal(RegionA, info.DefaultOriginalID);
        Assert.Equal(1, info.GetScenesCount());
    }

    [Fact]
    public void LoadControlFile_CompactMultiRegion_ReadsEveryRegion()
    {
        string xml =
            "<?xml version=\"1.0\" encoding=\"utf-16\"?><archive major_version=\"1\" minor_version=\"0\">" +
            "<creation_info><datetime>1700000000</datetime></creation_info>" +
            "<assets_included>True</assets_included><regions>" +
            "<row><region><id>" + RegionA + "</id><dir>1_1_West</dir><size_in_meters>256,256</size_in_meters></region>" +
            "<region><id>" + RegionB + "</id><dir>2_1_East</dir><size_in_meters>256,256</size_in_meters></region></row>" +
            "</regions></archive>";

        DearchiveScenesInfo info = Load(xml);

        Assert.True(info.MultiRegionFormat);
        Assert.Equal(2, info.GetScenesCount());
    }

    [Fact]
    public void LoadControlFile_IndentedMultiRegion_ReadsEveryRegion()
    {
        string xml = """
            <?xml version="1.0" encoding="utf-16"?>
            <archive major_version="1" minor_version="0">
              <creation_info>
                <datetime>1700000000</datetime>
              </creation_info>
              <assets_included>True</assets_included>
              <regions>
                <row>
                  <region>
                    <id>11111111-1111-1111-1111-111111111111</id>
                    <dir>1_1_West</dir>
                    <size_in_meters>256,256</size_in_meters>
                  </region>
                  <region>
                    <id>22222222-2222-2222-2222-222222222222</id>
                    <dir>2_1_East</dir>
                    <size_in_meters>256,256</size_in_meters>
                  </region>
                </row>
              </regions>
            </archive>
            """;

        DearchiveScenesInfo info = Load(xml);

        Assert.Equal(1700000000, info.LoadedCreationDateTime);
        Assert.True(info.MultiRegionFormat);
        Assert.Equal(2, info.GetScenesCount());
    }
}
