/* Copyright (c) 2026 Legion Builds
 *
 * This Source Code Form is subject to the terms of the Mozilla Public
 * License, v. 2.0. If a copy of the MPL was not distributed with this
 * file, You can obtain one at https://mozilla.org/MPL/2.0/.
 */

using OpenMetaverse;

namespace OpenSimNGC.Appearance.Baking;

/// <summary>
/// The avatar's body size from its visual parameters, computed the way the viewer computes it
/// (<c>LLAvatarAppearance::computeBodySize</c>, llavatarappearance.cpp) and the way Linden Lab's own server-side
/// appearance utility does (<c>LLProcessParams::process</c>, llprocessparams.cpp). A viewer sends this size in
/// <c>AgentSetAppearance</c> when it bakes; where the region bakes, no viewer sends it, so the region computes it.
///
/// <para>
/// The size depends on ten joints of the base skeleton. Each <c>param_skeleton</c> parameter adds its weight times
/// its <c>scale</c> to a joint's scale and its weight times its <c>offset</c> to the joint's position
/// (<c>LLPolySkeletalDistortion::apply</c>; the weight is the default when the parameter does not apply to the
/// avatar's sex). Joint offsets from rigged mesh attachments are not included: they need the mesh assets.
/// </para>
/// </summary>
public static class AvatarBodySize
{
    /// <summary>The viewer's <c>DEFAULT_AGENT_DEPTH</c> (indra_constants.h), the X of every body size.</summary>
    public const float Depth = 0.45f;

    /// <summary>The viewer's <c>DEFAULT_AGENT_WIDTH</c> (indra_constants.h), the Y of every body size.</summary>
    public const float Width = 0.60f;

    /// <summary>
    /// <c>pos</c> and <c>scale</c> of the joints the size reads, from the viewer's
    /// <c>indra/newview/character/avatar_skeleton.xml</c> (identical in the Linden Lab viewer and Firestorm).
    /// </summary>
    private static readonly Dictionary<string, (Vector3 Pos, Vector3 Scale)> BaseJoints = new()
    {
        ["mPelvis"] = (new Vector3(0.000f, 0.000f, 1.067f), Vector3.One),
        ["mTorso"] = (new Vector3(0.000f, 0.000f, 0.084f), Vector3.One),
        ["mChest"] = (new Vector3(-0.015f, 0.000f, 0.205f), Vector3.One),
        ["mNeck"] = (new Vector3(-0.010f, 0.000f, 0.251f), Vector3.One),
        ["mHead"] = (new Vector3(0.000f, 0.000f, 0.076f), Vector3.One),
        ["mSkull"] = (new Vector3(0.000f, 0.000f, 0.079f), Vector3.One),
        ["mHipLeft"] = (new Vector3(0.034f, 0.127f, -0.041f), Vector3.One),
        ["mKneeLeft"] = (new Vector3(-0.001f, -0.046f, -0.491f), Vector3.One),
        ["mAnkleLeft"] = (new Vector3(-0.029f, 0.001f, -0.468f), Vector3.One),
        ["mFootLeft"] = (new Vector3(0.112f, 0.000f, -0.061f), Vector3.One),
    };

    /// <summary>
    /// The size from a VisualParams block in the order of <see cref="VisualParamEncoder.SendList"/>, each byte read
    /// back the way a viewer reads it (<see cref="Utils.ByteToFloat(byte, float, float)"/>). Null when the block is
    /// not one byte per parameter of the table.
    /// </summary>
    public static Vector3? FromVisualParams(AvatarLad lad, IReadOnlyList<byte> visualParams)
    {
        ArgumentNullException.ThrowIfNull(lad);
        if (visualParams is null) return null;
        var list = VisualParamEncoder.SendList(lad);
        if (visualParams.Count != list.Count) return null;
        var values = new Dictionary<int, float>(list.Count);
        for (var i = 0; i < list.Count; i++) values[list[i].Id] = Utils.ByteToFloat(visualParams[i], list[i].Min, list[i].Max);
        return Compute(lad, values);
    }

    /// <summary>The size from parameter values by id. Parameters not given take their default or their driver's value.</summary>
    public static Vector3 Compute(AvatarLad lad, IReadOnlyDictionary<int, float> values)
    {
        ArgumentNullException.ThrowIfNull(lad);
        // A driver not given still drives at its default, as in the viewer: "Head Size" (682) defaults to 0.5, which
        // sets the skeleton parameter 655 below zero.
        var given = new Dictionary<int, float>(values);
        foreach (var def in lad.Params.Values)
            if (def.Driven.Count > 0) given.TryAdd(def.Id, def.Default);
        var view = new BakeParameterView(lad, Array.Empty<BakeWearable>(), given);
        var pos = BaseJoints.ToDictionary(j => j.Key, j => j.Value.Pos);
        var scale = BaseJoints.ToDictionary(j => j.Key, j => j.Value.Scale);
        foreach (var def in lad.Params.Values)
        {
            if (def.Bones.Count == 0) continue;
            var w = view.EffectiveWeight(def, null);
            if (w == 0f) continue;
            foreach (var b in def.Bones)
            {
                if (!pos.ContainsKey(b.Bone)) continue;
                scale[b.Bone] += b.Scale * w;
                pos[b.Bone] += b.Offset * w;
            }
        }

        // LLAvatarAppearance::computeBodySize, term for term.
        var pelvisToFoot = pos["mHipLeft"].Z * scale["mPelvis"].Z
                           - pos["mKneeLeft"].Z * scale["mHipLeft"].Z
                           - pos["mAnkleLeft"].Z * scale["mKneeLeft"].Z
                           - pos["mFootLeft"].Z * scale["mAnkleLeft"].Z;
        var height = pelvisToFoot
                     + MathF.Sqrt(2f) * (pos["mSkull"].Z * scale["mHead"].Z)
                     + pos["mHead"].Z * scale["mNeck"].Z
                     + pos["mNeck"].Z * scale["mChest"].Z
                     + pos["mChest"].Z * scale["mTorso"].Z
                     + pos["mTorso"].Z * scale["mPelvis"].Z;
        return new Vector3(Depth, Width, height);
    }
}
