/*
 * Copyright (c) 2026 Legion Builds
 *
 * This Source Code Form is subject to the terms of the
 * Mozilla Public License, v. 2.0. If a copy of the MPL was not distributed
 * with this file, You can obtain one at http://mozilla.org/MPL/2.0/.
 */

using System.Buffers;
using System.Text;
using OpenMetaverse.StructuredData;

namespace OpenSim.Region.ClientStack.LindenCaps;

/// <summary>
/// Names for the pieces of an uploaded mesh model.
/// </summary>
public static class MeshUploadNames
{
    /// <summary>
    /// Longest name, in UTF-8 bytes, that a prim keeps for the name it sends to viewers
    /// (SceneObjectPart.Name builds that name with osUTF8(value, 63), which counts bytes and never splits a character).
    /// </summary>
    public const int MaxNameBytes = 63;

    /// <summary>
    /// The name for one piece of an uploaded model. The viewer sends each piece's name as the "mesh_name" of its
    /// entry in the upload's instance_list (the node or object name in the file the resident chose), and every piece,
    /// the root included, takes it once cleaned. A piece with no usable mesh_name (key missing, value null,
    /// undefined, not a string, or empty after cleaning) is named after the upload: the root with its name, any other
    /// piece after the upload, a "#" and its position in the instance list.
    /// </summary>
    /// <param name="assetName">The name of the upload (already carries "TEST-" for a free test upload).</param>
    /// <param name="isRoot">True for the first piece that is kept, which becomes the root prim.</param>
    /// <param name="instance">The piece's entry of instance_list.</param>
    /// <param name="index">The piece's position in instance_list.</param>
    public static string PieceName(string assetName, bool isRoot, OSDMap instance, int index)
    {
        if (instance is not null
            && instance.TryGetValue("mesh_name", out OSD value)
            && value is not null
            && value.Type == OSDType.String)
        {
            string name = CleanName(value.AsString());
            if (name.Length > 0)
                return name;
        }

        return isRoot ? assetName : assetName + "#" + index.ToString();
    }

    /// <summary>
    /// <paramref name="text"/> without control characters or unpaired surrogates, trimmed, and cut to
    /// <see cref="MaxNameBytes"/> UTF-8 bytes without splitting a character. Empty when nothing is left.
    /// Zero-width characters are kept: no other name handling in the server strips them.
    /// </summary>
    public static string CleanName(string text)
    {
        if (string.IsNullOrEmpty(text))
            return string.Empty;

        ReadOnlySpan<char> rest = text.Trim();
        var sb = new StringBuilder(rest.Length);
        int bytes = 0;
        while (!rest.IsEmpty)
        {
            // an unpaired surrogate is skipped, as osUTF8 skips it
            if (Rune.DecodeFromUtf16(rest, out Rune rune, out int used) == OperationStatus.Done
                && !Rune.IsControl(rune))
            {
                int size = rune.Utf8SequenceLength;
                if (bytes + size > MaxNameBytes)
                    break;

                bytes += size;
                sb.Append(rest[..used]);
            }

            rest = rest[used..];
        }

        return sb.ToString().Trim();
    }
}
