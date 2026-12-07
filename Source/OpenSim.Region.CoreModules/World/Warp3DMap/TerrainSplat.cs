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

using SkiaSharp;
using CoreJ2K;
using OpenMetaverse;
using OpenSim.Framework;
using OpenSim.Region.Framework.Interfaces;
using OpenSim.Services.Interfaces;

using Microsoft.Extensions.Logging;

namespace OpenSim.Region.CoreModules.World.Warp3DMap;

public static class TerrainSplat
{
    #region Constants

    private static readonly UUID DIRT_DETAIL = new UUID("0bc58228-74a0-7e83-89bc-5c23464bcec5");
    private static readonly UUID GRASS_DETAIL = new UUID("63338ede-0037-c4fd-855b-015d77112fc8");
    private static readonly UUID MOUNTAIN_DETAIL = new UUID("303cd381-8560-7579-23f1-f0a880799740");
    private static readonly UUID ROCK_DETAIL = new UUID("53a2f406-4895-1d13-d541-d2e3b86bc19c");

    private static readonly UUID[] DEFAULT_TERRAIN_DETAIL = new UUID[]
    {
        DIRT_DETAIL,
        GRASS_DETAIL,
        MOUNTAIN_DETAIL,
        ROCK_DETAIL
    };

    private static readonly SKColor[] DEFAULT_TERRAIN_COLOR = new SKColor[]
    {
        new SKColor(164, 136, 117, 255),
        new SKColor(65, 87, 47, 255),
        new SKColor(157, 145, 131, 255),
        new SKColor(125, 128, 130, 255)
    };

    private static readonly UUID TERRAIN_CACHE_MAGIC = new UUID("2c0c7ef2-56be-4eb8-aacb-76712c535b4b");

    #endregion Constants

    private static readonly ILogger m_log = LoggerProvider.CreateLogger(System.Reflection.MethodBase.GetCurrentMethod().DeclaringType.Name);
    private static string LogHeader = "[WARP3D TERRAIN SPLAT]";

    /// <summary>
    /// Builds a composited terrain texture given the region texture
    /// and heightmap settings
    /// </summary>
    /// <param name="terrain">Terrain heightmap</param>
    /// <param name="regionInfo">Region information including terrain texture parameters</param>
    /// <returns>A 256x256 square RGB texture ready for rendering</returns>
    /// <remarks>Based on the algorithm described at http://opensimulator.org/wiki/Terrain_Splatting
    /// Note we create a 256x256 dimension texture even if the actual terrain is larger.
    /// </remarks>

public static SKBitmap Splat(ITerrainChannel terrain, UUID[] textureIDs,
            float[] startHeights, float[] heightRanges,
            uint regionPositionX, uint regionPositionY,
            IAssetService assetService, IJ2KDecoder decoder,
            bool textureTerrain, bool averagetextureTerrain,
            int twidth, int theight, int detailSize = 16,
            SKColor[] layerTints = null, SKColor?[] solidLayers = null)
    {
        // layerTints: a colour each layer's texture is multiplied by (a GLTF material's base colour factor).
        // solidLayers: a layer drawn in one colour, with no texture (a material without a base colour texture).
        // detailSize: pixels of a detail texture's one repeat, which covers 16 m of terrain; a power of two.
        if (detailSize < 16 || (detailSize & (detailSize - 1)) != 0)
            detailSize = 16;
        int detailMask = detailSize - 1;

        SKBitmap[] detailTexture = new SKBitmap[4];

        byte[] mapColorsRed = new byte[4];
        byte[] mapColorsGreen = new byte[4];
        byte[] mapColorsBlue = new byte[4];

        bool usecolors = false;

        if (textureTerrain)
        {
            // Swap empty terrain textureIDs with default IDs
            for(int i = 0; i < textureIDs.Length; i++)
            {
                if(textureIDs[i].IsZero())
                    textureIDs[i] = DEFAULT_TERRAIN_DETAIL[i];
            }

            #region Texture Fetching

            if(assetService != null)
            {
                for(int i = 0; i < 4; i++)
                {
                    if (solidLayers is not null && i < solidLayers.Length && solidLayers[i] is SKColor solid)
                    {
                        detailTexture[i] = new SKBitmap(detailSize, detailSize, SKColorType.Rgb888x, SKAlphaType.Opaque);
                        detailTexture[i].Erase(solid);
                        continue;
                    }

                    // asset cache indexes are strings
                    string cacheName = (detailSize == 16 ? "MAP" : "MAP" + detailSize.ToString() + "-") + textureIDs[i].ToString();

                    // Try to fetch a cached copy of the decoded/resized version of this texture
                    AssetBase asset = assetService.GetCached(cacheName);

                    if(asset != null)
                    {
                        try
                        {
                            using(MemoryStream stream = new MemoryStream(asset.Data))
                                detailTexture[i] = SKBitmap.Decode(stream);

                            // A PNG decodes as RGBA: convert, or the cached copy is never used.
                            if(detailTexture[i] is not null && detailTexture[i].ColorType != SKColorType.Rgb888x)
                            {
                                using(SKBitmap decoded = detailTexture[i])
                                    detailTexture[i] = decoded.Copy(SKColorType.Rgb888x);
                            }

                            if(detailTexture[i] == null ||
                               detailTexture[i].ColorType != SKColorType.Rgb888x ||
                               detailTexture[i].Width != detailSize || detailTexture[i].Height != detailSize)
                            {
                                detailTexture[i]?.Dispose();
                                detailTexture[i] = null;
                            }
                        }
                        catch(Exception ex)
                        {
                            m_log.LogWarning("Failed to decode cached terrain patch texture " + textureIDs[i] + "): " + ex.Message);
                        }
                    }

                    if(detailTexture[i] == null)
                    {
                        // Try to fetch the original JPEG2000 texture, resize if needed, and cache as PNG
                        asset = assetService.Get(textureIDs[i].ToString());
                        if(asset != null)
                        {
                            try
                            {
                                var j2k = J2kImage.FromBytes(asset.Data);
                                if (j2k != null)
                                {
                                    // CoreJ2K.Skia only registers an image creator for SKBitmap, not SKImage.
                                    detailTexture[i] = j2k.As<SKBitmap>();
                                }
                            }
                            catch(Exception ex)
                            {
                                m_log.LogWarning("Failed to decode terrain texture " + asset.ID + ": " + ex.Message);
                            }
                        }

                        if(detailTexture[i] != null)
                        {
                            if (detailTexture[i].ColorType != SKColorType.Rgb888x ||
                               detailTexture[i].Width != detailSize || detailTexture[i].Height != detailSize)
                            {
                                using(SKBitmap origBitmap = detailTexture[i])
                                    detailTexture[i] = SkiaImageUtils.ResizeImageSolid(origBitmap, detailSize, detailSize);
                            }

                            // Save the decoded and resized texture to the cache
                            using(SKImage image = SKImage.FromBitmap(detailTexture[i]))
                            using(SKData encoded = image.Encode(SKEncodedImageFormat.Png, 100))
                            {
                                // Cache a PNG copy of this terrain texture
                                AssetBase newAsset = new AssetBase
                                {
                                    Data = encoded.ToArray(),
                                    Description = "PNG",
                                    Flags = AssetFlags.Collectable,
                                    FullID = UUID.Zero,
                                    ID = cacheName,
                                    Local = true,
                                    Name = String.Empty,
                                    Temporary = true,
                                    Type = (sbyte)AssetType.Unknown
                                };
                                newAsset.Metadata.ContentType = "image/png";
                                assetService.Store(newAsset);
                            }
                        }
                    }
                }
            }

            #endregion Texture Fetching

            if (layerTints is not null)
            {
                for (int i = 0; i < 4 && i < layerTints.Length; i++)
                {
                    SKColor t = layerTints[i];
                    if (detailTexture[i] is null || (t.Red == 255 && t.Green == 255 && t.Blue == 255) ||
                        (solidLayers is not null && i < solidLayers.Length && solidLayers[i].HasValue))
                        continue;
                    SKBitmap d = detailTexture[i];
                    for (int y = 0; y < d.Height; y++)
                        for (int x = 0; x < d.Width; x++)
                        {
                            SKColor c = d.GetPixel(x, y);
                            d.SetPixel(x, y, new SKColor((byte)(c.Red * t.Red / 255), (byte)(c.Green * t.Green / 255),
                                (byte)(c.Blue * t.Blue / 255)));
                        }
                }
            }
            if(averagetextureTerrain)
            {
                for(int t = 0; t < 4; t++)
                {
                    usecolors = true;
                    if(detailTexture[t] == null)
                    {
                        mapColorsRed[t] = DEFAULT_TERRAIN_COLOR[t].Red;
                        mapColorsGreen[t] = DEFAULT_TERRAIN_COLOR[t].Green;
                        mapColorsBlue[t] = DEFAULT_TERRAIN_COLOR[t].Blue;
                        continue;
                    }

                    int npixeis = 0;
                    int cR = 0;
                    int cG = 0;
                    int cB = 0;

                    IntPtr pixelsAddr = detailTexture[t].GetPixels();
                    int rowBytes = detailTexture[t].RowBytes;
                    npixeis = detailTexture[t].Height * detailTexture[t].Width;
                    int ylen = detailTexture[t].Height * rowBytes;

                    unsafe
                    {
                        for(int y = 0; y < ylen; y += rowBytes)
                        {
                            byte* ptrc = (byte*)pixelsAddr + y;
                            for(int x = 0; x < detailTexture[t].Width; ++x, ptrc += 4)
                            {
                                cB += ptrc[0];
                                cG += ptrc[1];
                                cR += ptrc[2];
                            }
                        }
                    }
                    detailTexture[t].Dispose();

                    mapColorsRed[t] = (byte)Math.Clamp(cR / npixeis, 0, 255);
                    mapColorsGreen[t] = (byte)Math.Clamp(cG / npixeis, 0, 255);
                    mapColorsBlue[t] = (byte)Math.Clamp(cB / npixeis, 0, 255);
                }
            }
            else
            {
                // Fill in any missing textures with a solid color
                for (int i = 0; i < 4; i++)
                {
                    if (detailTexture[i] == null)
                    {
                        m_log.LogDebug("{0} Missing terrain texture for layer {1}. Filling with solid default color", LogHeader, i);

                        // Create a solid color texture for this layer
                        detailTexture[i] = new SKBitmap(detailSize, detailSize, SKColorType.Rgb888x, SKAlphaType.Opaque);
                        using(SKCanvas canvas = new SKCanvas(detailTexture[i]))
                        using(SKPaint paint = new SKPaint { Color = DEFAULT_TERRAIN_COLOR[i], Style = SKPaintStyle.Fill })
                        {
                            canvas.DrawRect(0, 0, detailSize, detailSize, paint);
                        }
                    }
                    else
                    {
                        if(detailTexture[i].Width != detailSize || detailTexture[i].Height != detailSize)
                        {
                            using(SKBitmap origBitmap = detailTexture[i])
                                detailTexture[i] = SkiaImageUtils.ResizeImageSolid(origBitmap, detailSize, detailSize);
                        }
                    }
                }
            }
        }
        else
        {
            usecolors = true;
            for(int t = 0; t < 4; t++)
            {
                mapColorsRed[t] = DEFAULT_TERRAIN_COLOR[t].Red;
                mapColorsGreen[t] = DEFAULT_TERRAIN_COLOR[t].Green;
                mapColorsBlue[t] = DEFAULT_TERRAIN_COLOR[t].Blue;
            }
        }
        
        #region Layer Map

        // Terrain metres per output pixel. A float division: an output larger than the heightmap has less than one.
        float xFactor = (float)terrain.Width / twidth;
        float yFactor = (float)terrain.Height / theight;
        // Detail texture pixels per terrain metre.
        float detailPerMetre = detailSize / 16f;

        #endregion Layer Map

        #region Texture Compositing

        SKBitmap output = new SKBitmap(twidth, theight, SKColorType.Rgb888x, SKAlphaType.Opaque);
        IntPtr outputAddr = output.GetPixels();
        int outputStride = output.RowBytes;

        // Unsafe work as we access the pixel data directly
        float invtwitdthMinus1 = 1.0f / (twidth - 1);
        float invtheightMinus1 = 1.0f / (theight - 1);
        int ty;
        int tx;
        float pctx;
        float pcty;
        float height;
        float layer;
        float layerDiff;
        int l0;
        uint yglobalpos;

        if(usecolors)
        {
            float a;
            float b;
            int l1;
            unsafe
            {
                byte* ptrO;
                for(int y = 0; y < theight; ++y)
                {
                    pcty = y * invtheightMinus1;
                    ptrO = (byte*)outputAddr + y * outputStride;
                    ty = (int)(y * yFactor);
                    yglobalpos = (uint)ty + regionPositionY;

                    for(int x = 0; x < twidth; ++x, ptrO += 4)
                    {
                        tx = (int)(x * xFactor);
                        pctx = x * invtwitdthMinus1;
                        height = (float)terrain[tx, ty];
                        layer = getLayerTex(height, pctx, pcty,
                            (uint)tx + regionPositionX, yglobalpos,
                            startHeights, heightRanges);

                        // Select two textures
                        l0 = (int)layer;
                        layerDiff = layer - l0;
                        if (l0 >= 2)
                            l1 = 3;
                        else
                            l1 = l0 + 1;

                        a = mapColorsBlue[l0];
                        b = mapColorsBlue[l1];
                        ptrO[0] = (byte)(a + layerDiff * (b - a));

                        a = mapColorsGreen[l0];
                        b = mapColorsGreen[l1];
                        ptrO[1] = (byte)(a + layerDiff * (b - a));

                        a = mapColorsRed[l0];
                        b = mapColorsRed[l1];
                        ptrO[2] = (byte)(a + layerDiff * (b - a));
                    }
                }
            }
        }
        else
        {
            float aB;
            float aG;
            float aR;
            float bB;
            float bG;
            float bR;

            unsafe
            {
                // Get handles to all of the texture data arrays
                IntPtr[] pixelAddrs = new IntPtr[]
                {
                    detailTexture[0].GetPixels(),
                    detailTexture[1].GetPixels(),
                    detailTexture[2].GetPixels(),
                    detailTexture[3].GetPixels()
                };

                int[] strides = new int[]
                {
                    detailTexture[0].RowBytes,
                    detailTexture[1].RowBytes,
                    detailTexture[2].RowBytes,
                    detailTexture[3].RowBytes
                };

                byte* ptr;
                byte* ptrO;
                for (int y = 0; y < theight; y++)
                {
                    pcty = y * invtheightMinus1;
                    ty = (int)(y * yFactor);
                    int ypatch = ((int)(y * yFactor * detailPerMetre) & detailMask) * strides[0];
                    yglobalpos = (uint)ty + regionPositionY;
                    ptrO = (byte*)outputAddr + y * outputStride;

                    for (int x = 0; x < twidth; x++, ptrO += 4)
                    {
                        tx = (int)(x * xFactor);
                        pctx = x * invtwitdthMinus1;
                        height = (float)terrain[tx, ty];
                        layer = getLayerTex(height, pctx, pcty,
                            (uint)tx + regionPositionX, yglobalpos,
                            startHeights, heightRanges);

                        // Select two textures
                        l0 = (int)layer;
                        layerDiff = layer - l0;

                        int patchOffset = ((int)(x * xFactor * detailPerMetre) & detailMask) * 4 + ypatch;

                        ptr = (byte*)pixelAddrs[l0] + patchOffset;
                        aB = ptr[0];
                        aG = ptr[1];
                        aR = ptr[2];

                        if(l0 >= 2)
                            l0 = 3;
                        else
                            l0++;

                        ptr = (byte*)pixelAddrs[l0] + patchOffset;
                        bB = ptr[0];
                        bG = ptr[1];
                        bR = ptr[2];

                        // Interpolate between the two selected textures
                        ptrO[0] = (byte)(aB + layerDiff * (bB - aB));
                        ptrO[1] = (byte)(aG + layerDiff * (bG - aG));
                        ptrO[2] = (byte)(aR + layerDiff * (bR - aR));
                    }
                }
            }

            for(int i = 0; i < detailTexture.Length; i++)
                if(detailTexture[i] != null)
                    detailTexture[i].Dispose();
        }

        #endregion Texture Compositing

        return output;
    }

    /// <summary>
    /// Shades a terrain texture by the slope under each pixel, as a map's hillshade does: ground facing a sun in the
    /// north-west, 45 degrees up, is lighter and ground facing away is darker; flat ground keeps its colour.
    /// </summary>
    /// <param name="texture">The terrain texture, covering the whole heightmap; row 0 is the south edge.</param>
    /// <param name="strength">0 leaves the texture alone; 1 shades by the full ratio of a slope's light to flat
    /// ground's.</param>
    public static unsafe void ApplyHillShade(SKBitmap texture, ITerrainChannel terrain, float strength)
    {
        if (texture is null || terrain is null || strength <= 0f)
            return;

        int width = texture.Width;
        int height = texture.Height;
        int tw = terrain.Width;
        int th = terrain.Height;
        if (width == 0 || height == 0 || tw < 2 || th < 2 || texture.BytesPerPixel != 4)
            return;

        // The direction towards the sun: azimuth 315 degrees (north-west), 45 degrees above the horizon.
        const float lx = -0.5f;
        const float ly = 0.5f;
        const float lz = 0.70710678f;
        const float invFlat = 1f / lz;

        float xFactor = (float)tw / width;
        float yFactor = (float)th / height;
        byte* pixels = (byte*)texture.GetPixels();
        int stride = texture.RowBytes;

        for (int y = 0; y < height; y++)
        {
            int ty = Math.Min((int)(y * yFactor), th - 1);
            int y0 = Math.Max(ty - 1, 0);
            int y1 = Math.Min(ty + 1, th - 1);
            float invdy = 1f / (y1 - y0);
            byte* row = pixels + y * stride;
            for (int x = 0; x < width; x++, row += 4)
            {
                int tx = Math.Min((int)(x * xFactor), tw - 1);
                int x0 = Math.Max(tx - 1, 0);
                int x1 = Math.Min(tx + 1, tw - 1);

                float nx = -((float)terrain[x1, ty] - (float)terrain[x0, ty]) / (x1 - x0);
                float ny = -((float)terrain[tx, y1] - (float)terrain[tx, y0]) * invdy;
                float light = (nx * lx + ny * ly + lz) / MathF.Sqrt(nx * nx + ny * ny + 1f);
                if (light < 0f)
                    light = 0f;

                float f = 1f + strength * (light * invFlat - 1f);
                f = Math.Clamp(f, 0.55f, 1.15f);
                row[0] = (byte)Math.Min(row[0] * f, 255f);
                row[1] = (byte)Math.Min(row[1] * f, 255f);
                row[2] = (byte)Math.Min(row[2] * f, 255f);
            }
        }
    }

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
    private static float getLayerTex(float height, float pctX, float pctY, uint X, uint Y,
         float[] startHeights, float[] heightRanges)
    {
        // Use bilinear interpolation between the four corners of start height and
        // height range to select the current values at this position
        float startHeight = ImageUtils.Bilinear(startHeights, pctX, pctY);
        if (float.IsNaN(startHeight))
            return 0;

        startHeight = Utils.Clamp(startHeight, 0f, 255f);

        float heightRange = ImageUtils.Bilinear(heightRanges, pctX, pctY);
        heightRange = Utils.Clamp(heightRange, 0f, 255f);
        if(heightRange == 0f)
            return 0;

        // Generate two frequencies of perlin noise based on our global position
        // The magic values were taken from http://opensimulator.org/wiki/Terrain_Splatting
        float sX = X * 0.20319f;
        float sY = Y * 0.20319f;

        float noise = Perlin.noise2(sX * 0.222222f, sY * 0.222222f) * 13.0f;
        noise += Perlin.turbulence2(sX, sY, 2f) * 4.5f;

        // Combine the current height, generated noise, start height, and height range parameters, then scale all of it
        float layer = ((height + noise - startHeight) / heightRange) * 4f;
        return Utils.Clamp(layer, 0f, 3f);
    }
}
