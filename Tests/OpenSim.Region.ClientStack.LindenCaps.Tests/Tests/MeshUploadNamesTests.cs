/*
 * Copyright (c) 2026 Legion Builds
 *
 * This Source Code Form is subject to the terms of the
 * Mozilla Public License, v. 2.0. If a copy of the MPL was not distributed
 * with this file, You can obtain one at http://mozilla.org/MPL/2.0/.
 */

using System.Text;
using OpenMetaverse.StructuredData;
using Xunit;

namespace OpenSim.Region.ClientStack.LindenCaps.Tests;

/// <summary>
/// Mesh model upload: the viewer sends each piece's name as instance_list[n]["mesh_name"]. Every piece, the root
/// included, takes its mesh_name once it has been cleaned (control characters dropped, trimmed, cut to the 63 UTF-8
/// bytes a prim name keeps). A piece with no usable mesh_name is named after the upload: the root with its name, any
/// other piece after the upload, a "#" and its position in the instance list.
/// </summary>
public class MeshUploadNamesTests
{
    private static OSDMap Instance(string meshName = null)
    {
        var map = new OSDMap();
        if (meshName != null)
            map["mesh_name"] = OSD.FromString(meshName);
        return map;
    }

    private static OSDMap InstanceWith(OSD value)
    {
        var map = new OSDMap();
        map["mesh_name"] = value;
        return map;
    }

    [Fact]
    public void PieceName_RootWithMeshName_UsesMeshName()
    {
        Assert.Equal("Seat", MeshUploadNames.PieceName("Chair", true, Instance("Seat"), 0));
    }

    [Fact]
    public void PieceName_ChildWithMeshName_UsesMeshName()
    {
        Assert.Equal("Leg_Front", MeshUploadNames.PieceName("Chair", false, Instance("Leg_Front"), 2));
    }

    [Fact]
    public void PieceName_KeyAbsent_FallsBack()
    {
        Assert.Equal("Chair", MeshUploadNames.PieceName("Chair", true, Instance(), 0));
        Assert.Equal("Chair#3", MeshUploadNames.PieceName("Chair", false, Instance(), 3));
    }

    [Fact]
    public void PieceName_UndefinedValue_FallsBack()
    {
        Assert.Equal("Chair", MeshUploadNames.PieceName("Chair", true, InstanceWith(new OSD()), 0));
        Assert.Equal("Chair#1", MeshUploadNames.PieceName("Chair", false, InstanceWith(new OSD()), 1));
    }

    [Fact]
    public void PieceName_NullValue_FallsBack()
    {
        Assert.Equal("Chair", MeshUploadNames.PieceName("Chair", true, InstanceWith(null), 0));
        Assert.Equal("Chair#1", MeshUploadNames.PieceName("Chair", false, InstanceWith(null), 1));
    }

    [Fact]
    public void PieceName_NullInstance_FallsBack()
    {
        Assert.Equal("Chair", MeshUploadNames.PieceName("Chair", true, null, 0));
        Assert.Equal("Chair#2", MeshUploadNames.PieceName("Chair", false, null, 2));
    }

    [Fact]
    public void PieceName_NonStringValue_FallsBack()
    {
        OSD[] values =
        [
            OSD.FromInteger(7),
            OSD.FromBoolean(true),
            OSD.FromReal(1.5),
            new OSDArray { OSD.FromString("Leg") },
            new OSDMap { ["name"] = OSD.FromString("Leg") },
        ];

        foreach (OSD value in values)
        {
            Assert.Equal("Chair", MeshUploadNames.PieceName("Chair", true, InstanceWith(value), 0));
            Assert.Equal("Chair#5", MeshUploadNames.PieceName("Chair", false, InstanceWith(value), 5));
        }
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("\t\r\n")]
    [InlineData("\u0001\u0002")]
    public void PieceName_EmptyAfterCleaning_FallsBack(string meshName)
    {
        Assert.Equal("Chair", MeshUploadNames.PieceName("Chair", true, Instance(meshName), 0));
        Assert.Equal("Chair#4", MeshUploadNames.PieceName("Chair", false, Instance(meshName), 4));
    }

    [Fact]
    public void PieceName_MeshNameIsTrimmed()
    {
        Assert.Equal("Leg", MeshUploadNames.PieceName("Chair", false, Instance("  Leg \t"), 1));
        Assert.Equal("Seat", MeshUploadNames.PieceName("Chair", true, Instance("  Seat "), 0));
    }

    [Fact]
    public void PieceName_ControlCharactersAreDropped()
    {
        Assert.Equal("LegFront", MeshUploadNames.PieceName("Chair", false, Instance("Leg\u0000\r\n\u0007Front"), 1));
    }

    [Fact]
    public void PieceName_ZeroWidthCharactersAreKept()
    {
        // Nothing else that names an object strips them, so neither does this.
        string name = "Leg\u200BFront";
        Assert.Equal(name, MeshUploadNames.PieceName("Chair", false, Instance(name), 1));
    }

    [Fact]
    public void PieceName_OverLongAscii_IsCutTo63Bytes()
    {
        string name = MeshUploadNames.PieceName("Chair", true, Instance(new string('a', 200)), 0);
        Assert.Equal(new string('a', 63), name);
    }

    [Fact]
    public void PieceName_TwoByteCharacters_AreCutByBytesNotCharacters()
    {
        // 32 x 2 bytes = 64 bytes: 31 characters (62 bytes) fit, the 32nd would make 64.
        string name = MeshUploadNames.PieceName("Chair", false, Instance(new string('\u00E9', 32)), 1);
        Assert.Equal(new string('\u00E9', 31), name);
        Assert.True(Encoding.UTF8.GetByteCount(name) <= 63);
    }

    [Fact]
    public void PieceName_ThreeByteCharacters_FillExactly63Bytes()
    {
        string name = MeshUploadNames.PieceName("Chair", false, Instance(new string('\u4E2D', 30)), 1);
        Assert.Equal(new string('\u4E2D', 21), name);
        Assert.Equal(63, Encoding.UTF8.GetByteCount(name));
    }

    [Fact]
    public void PieceName_FourByteCharacter_IsNotSplit()
    {
        string emoji = "\U0001F600";
        string name = MeshUploadNames.PieceName("Chair", false, Instance(new string('a', 60) + emoji), 1);
        Assert.Equal(new string('a', 60), name);

        name = MeshUploadNames.PieceName("Chair", false, Instance(new string('a', 59) + emoji), 1);
        Assert.Equal(new string('a', 59) + emoji, name);
    }

    [Fact]
    public void PieceName_LoneSurrogate_IsDropped()
    {
        Assert.Equal("LegFront", MeshUploadNames.PieceName("Chair", false, Instance("Leg\uD800Front"), 1));
    }

    [Fact]
    public void PieceName_LoneSurrogateAtEitherEnd_IsDropped()
    {
        // built here: xUnit would replace a lone surrogate in InlineData with U+FFFD
        Assert.Equal("Leg", MeshUploadNames.PieceName("Chair", false, Instance("Leg" + '\uD800'), 1));
        Assert.Equal("Leg", MeshUploadNames.PieceName("Chair", false, Instance('\uDC00' + "Leg"), 1));
    }

    [Fact]
    public void PieceName_LeadingControlCharacterBeforeSpace_IsCleaned()
    {
        Assert.Equal("Leg", MeshUploadNames.PieceName("Chair", false, Instance("\u0001 Leg"), 1));
    }

    [Fact]
    public void PieceName_EndingInSpaceAfterCut_IsTrimmedAgain()
    {
        string name = MeshUploadNames.PieceName("Chair", false, Instance(new string('a', 62) + "  tail"), 1);
        Assert.Equal(new string('a', 62), name);
    }

    [Fact]
    public void PieceName_TestUpload_RootAndUnnamedPiecesKeepPrefix_NamedPiecesUseMeshName()
    {
        Assert.Equal("Seat", MeshUploadNames.PieceName("TEST-Chair", true, Instance("Seat"), 0));
        Assert.Equal("TEST-Chair", MeshUploadNames.PieceName("TEST-Chair", true, Instance(), 0));
        Assert.Equal("TEST-Chair#1", MeshUploadNames.PieceName("TEST-Chair", false, Instance(), 1));
        Assert.Equal("Leg", MeshUploadNames.PieceName("TEST-Chair", false, Instance("Leg"), 2));
    }

    [Fact]
    public void PieceName_SinglePieceUpload_UsesMeshNameOrUploadName()
    {
        Assert.Equal("Cube.001", MeshUploadNames.PieceName("Chair", true, Instance("Cube.001"), 0));
        Assert.Equal("Chair", MeshUploadNames.PieceName("Chair", true, Instance(), 0));
    }
}
