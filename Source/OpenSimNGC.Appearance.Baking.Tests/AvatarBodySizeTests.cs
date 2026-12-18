/* Copyright (c) 2026 Legion Builds
 *
 * This Source Code Form is subject to the terms of the Mozilla Public
 * License, v. 2.0. If a copy of the MPL was not distributed with this
 * file, You can obtain one at https://mozilla.org/MPL/2.0/.
 */

using OpenMetaverse;
using Xunit;

namespace OpenSimNGC.Appearance.Baking.Tests;

/// <summary>
/// The body size is the viewer's <c>LLAvatarAppearance::computeBodySize</c> over avatar_skeleton.xml with the
/// <c>param_skeleton</c> deformations of avatar_lad.xml applied. The expected values below are worked by hand from
/// those two files.
/// </summary>
public class AvatarBodySizeTests
{
    private static AvatarLad Lad => AvatarLad.Embedded;

    private const float Sqrt2 = 1.41421356f;

    /// <summary>
    /// sqrt(2) x skull height x head scale at the default "Head Size" (682) of 0.5, which drives 655 to -0.075: the
    /// head scales by 1 - 0.075 and the skull moves by -0.075 x 0.1.
    /// </summary>
    private const float HeadTerm = Sqrt2 * (0.079f - 0.0075f) * 0.925f;

    /// <summary>The base skeleton: hip to foot 0.979, and 0.616 plus the head term from the pelvis up.</summary>
    private const float BaseHeight = 0.979f + 0.616f + HeadTerm;

    [Fact]
    public void Compute_DefaultValues_IsTheBaseSkeletonHeight()
    {
        var size = AvatarBodySize.Compute(Lad, new Dictionary<int, float>());

        Assert.Equal(AvatarBodySize.Depth, size.X);
        Assert.Equal(AvatarBodySize.Width, size.Y);
        Assert.Equal(BaseHeight, size.Z, 0.0001f);
    }

    /// <summary>"Height" (33) scales the neck by 0.02, the chest and torso by 0.05 and the hip and knee by 0.1 per unit.</summary>
    [Fact]
    public void Compute_HeightSlider_ScalesTheLegAndSpineJoints()
    {
        var size = AvatarBodySize.Compute(Lad, new Dictionary<int, float> { [33] = 1f });

        var expected = -0.041f + 0.491f * 1.1f + 0.468f * 1.1f + 0.061f
                       + HeadTerm + 0.076f * 1.02f + 0.251f * 1.05f + 0.205f * 1.05f + 0.084f;
        Assert.Equal(expected, size.Z, 0.0001f);
    }

    /// <summary>
    /// Driven parameters count: "Heel Height" (198) drives Shoe_Heels (197), which lowers the foot 0.08, and "Head
    /// Size" (682) drives 655, which scales the head and raises the skull.
    /// </summary>
    [Fact]
    public void Compute_DriverParameters_ApplyTheirDrivenSkeletonParameters()
    {
        var heels = AvatarBodySize.Compute(Lad, new Dictionary<int, float> { [198] = 1f });
        var head = AvatarBodySize.Compute(Lad, new Dictionary<int, float> { [682] = 1f });

        Assert.Equal(BaseHeight + 0.08f, heels.Z, 0.0001f);
        Assert.Equal(BaseHeight - HeadTerm + Sqrt2 * (0.079f + 0.1f * 0.1f) * 1.1f, head.Z, 0.0001f);
    }

    /// <summary>The block is read as a viewer reads it: Height's byte 195 is 0.98824, Head Size's byte 127 is 0.49804.</summary>
    [Fact]
    public void FromVisualParams_TransmittedBlock_ReadsEachByteLikeAViewer()
    {
        var list = VisualParamEncoder.SendList(Lad);
        var block = VisualParamEncoder.Encode(Lad, new (WearableKind, IReadOnlyDictionary<int, float>)[]
        {
            (WearableKind.Shape, new Dictionary<int, float> { [33] = 1f }),
        }, null).Bytes;

        var size = AvatarBodySize.FromVisualParams(Lad, block);

        var values = list.ToDictionary(p => p.Id, p => Utils.ByteToFloat(block[list.IndexOf(p)], p.Min, p.Max));
        Assert.Equal(195, block[VisualParamEncoder.IndexOf(Lad, 33)]);
        Assert.NotNull(size);
        Assert.Equal(AvatarBodySize.Compute(Lad, values), size.Value);
        Assert.Equal(1.8072f, size.Value.Z, 0.0001f);
    }

    [Fact]
    public void FromVisualParams_BlockOfAnotherLength_IsNull()
    {
        Assert.Null(AvatarBodySize.FromVisualParams(Lad, new byte[218]));
    }
}
