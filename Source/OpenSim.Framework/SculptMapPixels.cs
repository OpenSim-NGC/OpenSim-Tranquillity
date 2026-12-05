/* Copyright (c) 2026 PlaySim contributors
 *
 * This Source Code Form is subject to the terms of the Mozilla Public
 * License, v. 2.0. If a copy of the MPL was not distributed with this
 * file, You can obtain one at https://mozilla.org/MPL/2.0/.
 */

using SkiaSharp;

namespace OpenSim.Framework;

public static class SculptMapPixels
{
    /// <summary>Takes ownership of the decoded map. RGB stores vertex coordinates even where alpha is zero.</summary>
    public static SKBitmap MakeOpaque(SKBitmap decoded)
    {
        if (decoded is null || decoded.AlphaType == SKAlphaType.Opaque)
            return decoded;

        using (decoded)
        {
            var map = new SKBitmap(decoded.Width, decoded.Height, SKColorType.Rgba8888, SKAlphaType.Opaque);
            for (int y = 0; y < map.Height; y++)
                for (int x = 0; x < map.Width; x++)
                    map.SetPixel(x, y, decoded.GetPixel(x, y).WithAlpha(255));
            return map;
        }
    }
}
