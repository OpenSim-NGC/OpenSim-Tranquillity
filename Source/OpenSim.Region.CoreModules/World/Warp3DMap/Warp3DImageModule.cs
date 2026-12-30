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

using System.Reflection;

using CoreJ2K;
using CoreJ2K.Configuration;
using SkiaSharp;
using Nini.Config;
using Warp3D;

using OpenSim.Framework;
using OpenSim.Region.Framework.Interfaces;
using OpenSim.Region.Framework.Scenes;

using OpenMetaverse;
using OpenMetaverse.Rendering;
using OpenMetaverse.StructuredData;

using Microsoft.Extensions.Logging;
using WarpRenderer = Warp3D.Warp3D;

namespace OpenSim.Region.CoreModules.World.Warp3DMap;

public class Warp3DImageModule : IMapImageGenerator, INonSharedRegionModule
{
    // MapColorWater's default (#1D475F), drawn 85% opaque over the terrain under it.
    private static readonly Color4 WATER_COLOR = new Color4(29, 72, 96, 216);
//        private static readonly Color4 WATER_COLOR = new Color4(29, 72, 96, 128);

    private static readonly ILogger m_log = LoggerProvider.CreateLogger(MethodBase.GetCurrentMethod().DeclaringType);

#pragma warning disable 414
    private static string LogHeader = "[WARP 3D IMAGE MODULE]";
#pragma warning restore 414

    internal Scene m_scene;
    private IRendering m_primMesher;
    internal IJ2KDecoder m_imgDecoder;

    // caches per rendering 
    private Dictionary<UUID, warp_Texture> m_warpTextures;
    private Dictionary<UUID, int> m_colors;
    private Dictionary<UUID, MapMaterials.BaseColor?> m_materials;
    // what each terrain slot's PBR id turned out to be (a texture or a material), kept across renders
    private readonly System.Collections.Concurrent.ConcurrentDictionary<UUID, MapMaterials.BaseColor?> m_terrainLayers = new();

    private bool m_drawPrimVolume = true;   // true if should render the prims on the tile
    private bool m_textureTerrain = true;   // true if to create terrain splatting texture
    private bool m_textureAverageTerrain = false; // replace terrain textures by their average color
    private bool m_texturePrims = true;     // true if should texture the rendered prims
    private float m_texturePrimSize = 48f;  // size of prim before we consider texturing it
    private bool m_renderMeshes = false;    // true if to render meshes rather than just bounding boxes
    private bool m_drawPlants = true;       // true if to draw trees and grass
    private int m_supersample = 2;          // a map tile is rendered this many times larger, then reduced
    private float m_hillShade = 0.55f;      // strength of the terrain's slope shading, 0 for none
    private Color4 m_waterColor = WATER_COLOR;
    private readonly object m_renderLock = new();

    private const float m_cameraHeight = 4096f;
    private float m_renderMinHeight = 0f;
    private float m_renderMaxHeight = 4096f;

    private bool m_Enabled = false;

    #region Region Module interface

    public void Initialise(IConfigSource source)
    {
        string[] configSections = new string[] { "Map", "Startup" };

        if (Util.GetConfigVarFromSections<string>(
            source, "MapImageModule", configSections, "MapImageModule") != "Warp3DImageModule")
            return;

        m_Enabled = true;

        m_drawPrimVolume =
            Util.GetConfigVarFromSections<bool>(source, "DrawPrimOnMapTile", configSections, m_drawPrimVolume);
        m_textureTerrain =
            Util.GetConfigVarFromSections<bool>(source, "TextureOnMapTile", configSections, m_textureTerrain);
        m_textureAverageTerrain =
            Util.GetConfigVarFromSections<bool>(source, "AverageTextureColorOnMapTile", configSections, m_textureAverageTerrain);
        if (m_textureAverageTerrain)
            m_textureTerrain = true;
        m_texturePrims =
            Util.GetConfigVarFromSections<bool>(source, "TexturePrims", configSections, m_texturePrims);
        m_texturePrimSize =
            Util.GetConfigVarFromSections<float>(source, "TexturePrimSize", configSections, m_texturePrimSize);
        m_renderMeshes =
            Util.GetConfigVarFromSections<bool>(source, "RenderMeshes", configSections, m_renderMeshes);
        m_drawPlants =
            Util.GetConfigVarFromSections<bool>(source, "DrawPlantsOnMapTile", configSections, m_drawPlants);
        m_supersample = Math.Clamp(
            Util.GetConfigVarFromSections<int>(source, "MapTileSupersample", configSections, m_supersample), 1, 4);
        m_hillShade = Math.Clamp(
            Util.GetConfigVarFromSections<float>(source, "MapTileHillShade", configSections, m_hillShade), 0f, 1.5f);
        string water = Util.GetConfigVarFromSections<string>(source, "MapColorWater", configSections, string.Empty);
        if (!string.IsNullOrWhiteSpace(water) && SKColor.TryParse(water, out SKColor wc))
            m_waterColor = new Color4(wc.Red / 255f, wc.Green / 255f, wc.Blue / 255f, WATER_COLOR.A);

        m_renderMaxHeight = Util.GetConfigVarFromSections<float>(source, "RenderMaxHeight", configSections, m_renderMaxHeight);
        m_renderMinHeight = Util.GetConfigVarFromSections<float>(source, "RenderMinHeight", configSections, m_renderMinHeight);
        /*
        m_cameraHeight = Util.GetConfigVarFromSections<float>(m_config, "RenderCameraHeight", configSections, m_cameraHeight);

        if (m_cameraHeight < 250f)
            m_cameraHeight = 250f;
        else if (m_cameraHeight > 4096f)
            m_cameraHeight = 4096f;
        */
        if (m_renderMaxHeight < 100f)
            m_renderMaxHeight = 100f;
        else if (m_renderMaxHeight > m_cameraHeight - 10f)
            m_renderMaxHeight = m_cameraHeight - 10f;

        if (m_renderMinHeight < 0f)
            m_renderMinHeight = 0f;
        else if (m_renderMinHeight > m_renderMaxHeight - 10f)
            m_renderMinHeight = m_renderMaxHeight - 10f;
    }

    public void AddRegion(Scene scene)
    {
        if (!m_Enabled)
            return;

        m_scene = scene;

        List<string> renderers = RenderingLoader.ListRenderers(Util.ExecutingDirectory());
        string preferredRenderer = SelectPrimMesherFile(renderers);
        if (preferredRenderer != null)
        {
            m_primMesher = RenderingLoader.LoadRenderer(preferredRenderer);
            m_log.LogInformation("[MAPTILE]: Loaded prim mesher " + preferredRenderer);
        }
        else
            m_log.LogInformation("[MAPTILE]: No prim mesher loaded, prim rendering will be disabled");

        m_scene.RegisterModuleInterface<IMapImageGenerator>(this);
    }

    // Picks the Meshmerizer renderer (proper faceted mesh + UVs) rather than relying on
    // directory-scan ordering, which can otherwise select the bounding-box-only Simple renderer
    // and leave prims untextured.
    private static string SelectPrimMesherFile(List<string> renderers)
    {
        if (renderers.Count == 0)
            return null;

        foreach (string f in renderers)
        {
            if (System.IO.Path.GetFileName(f).IndexOf("Meshmerizer", StringComparison.OrdinalIgnoreCase) >= 0)
                return f;
        }

        return renderers[0];
    }

    public void RegionLoaded(Scene scene)
    {
        if (!m_Enabled)
            return;

        m_imgDecoder = m_scene.RequestModuleInterface<IJ2KDecoder>();
    }

    public void RemoveRegion(Scene scene)
    {
    }

    public void Close()
    {
    }

    public string Name
    {
        get { return "Warp3DImageModule"; }
    }

    public Type ReplaceableInterface
    {
        get { return null; }
    }

    #endregion

    #region IMapImageGenerator Members

    private Vector3 cameraPos;
    private Vector3 cameraDir;
    private int viewWidth = 256;
    private int viewHeight = 256;
    private float fov;
    private bool orto;
    private float orthoWidth = 256;
    private float orthoHeight = 256;
    private int terrainScale = 1;

    public SKBitmap CreateMapTile()
    {
        // One render at a time: the camera, the size and the texture caches below belong to the render in progress.
        lock (m_renderLock)
        {
            int regionX = (int)m_scene.RegionInfo.RegionSizeX;
            int regionY = (int)m_scene.RegionInfo.RegionSizeY;
            int ss = m_supersample;
            // keep the render under 4096 pixels a side
            while (ss > 1 && (regionX * ss > 4096 || regionY * ss > 4096))
                ss--;

            viewWidth = regionX * ss;
            viewHeight = regionY * ss;
            orthoWidth = regionX;
            orthoHeight = regionY;
            terrainScale = ss;

            cameraPos = new Vector3(regionX * 0.5f, regionY * 0.5f, m_cameraHeight);
            cameraDir = -Vector3.UnitZ;
            orto = true;

            SKBitmap tile;
            try
            {
                tile = RenderMap(regionX, regionY, ss);
            }
            catch (OutOfMemoryException e)
            {
                m_log.LogError(e, "[MAPTILE]: Insufficient memory to finish map for {0}", m_scene.Name);
                return null;
            }
            if (tile is null)
                return null;

            if (ss > 1)
            {
                using SKBitmap large = tile;
                tile = Downsample(large, ss);
            }

            // WorldMapModule's export-map reads this copy back
            string filename = "MAP-" + m_scene.RegionInfo.RegionID.ToString() + ".png";
            try
            {
                using (SKImage img = SKImage.FromBitmap(tile))
                using (SKData data = img.Encode(SKEncodedImageFormat.Png, 100))
                    File.WriteAllBytes(filename, data.ToArray());
            }
            catch { }
            return tile;
        }
    }

    public SKBitmap CreateViewImage(Vector3 camPos, Vector3 camDir, float pfov, int width, int height, bool useTextures)
    {
        lock (m_renderLock)
        {
            cameraPos = camPos;
            cameraDir = camDir;
            viewWidth = width;
            viewHeight = height;
            terrainScale = 1;
            fov = pfov;
            orto = false;

            return GenImage();
        }
    }

    /// <summary>
    /// Reduces a render <paramref name="factor"/> times in each direction, each pixel the mean of the factor x factor
    /// block it covers: the supersampled render's antialiasing.
    /// </summary>
    internal static unsafe SKBitmap Downsample(SKBitmap large, int factor)
    {
        int w = large.Width / factor;
        int h = large.Height / factor;
        SKBitmap small = new(w, h, SKColorType.Rgb888x, SKAlphaType.Opaque);
        using SKBitmap src = large.ColorType == SKColorType.Rgb888x ? null : large.Copy(SKColorType.Rgb888x);
        SKBitmap from = src ?? large;
        byte* sp = (byte*)from.GetPixels();
        byte* dp = (byte*)small.GetPixels();
        int sstride = from.RowBytes;
        int dstride = small.RowBytes;
        int n = factor * factor;
        for (int y = 0; y < h; y++)
        {
            byte* drow = dp + y * dstride;
            for (int x = 0; x < w; x++, drow += 4)
            {
                int c0 = 0, c1 = 0, c2 = 0;
                for (int j = 0; j < factor; j++)
                {
                    byte* srow = sp + (y * factor + j) * sstride + x * factor * 4;
                    for (int i = 0; i < factor; i++, srow += 4)
                    {
                        c0 += srow[0];
                        c1 += srow[1];
                        c2 += srow[2];
                    }
                }
                drow[0] = (byte)(c0 / n);
                drow[1] = (byte)(c1 / n);
                drow[2] = (byte)(c2 / n);
                drow[3] = 255;
            }
        }
        return small;
    }

    // Build a dense map in sections. Every section uses the full-region camera and raster
    // coordinates, so clipped triangles, textures and transparency agree across the joins.
    internal int MaxPartsPerPass { get; set; } = 512;
    internal Action<int, int, int> ObservePass { get; set; }
    // Mesh assets decode to the same local vertices and indices for every instance at a given LOD.
    // Bound both the slot count and geometry retained between passes.
    private sealed record MeshEntry(UUID Asset, DetailLevel Detail, FacetedMesh Mesh);
    private sealed class SectionResources(warp_Material terrain)
    {
        public readonly warp_Material Terrain = terrain;
        public readonly MeshEntry[] Meshes = new MeshEntry[64];
        public readonly Dictionary<UUID, warp_Texture> Textures = new();
    }

    private SectionResources m_sectionResources;

    private readonly record struct MapPart(SceneObjectPart Part, SKRect Bounds);

    private SKBitmap RenderMap(int width, int height, int scale)
    {
        if (!m_drawPrimVolume)
            return GenImage();

        List<MapPart> visible = new();
        m_scene.ForEachSOG(group =>
        {
            foreach (SceneObjectPart part in group.Parts)
            {
                Vector3 pos = part.GetWorldPosition();
                if (pos.Z < m_renderMinHeight || pos.Z > m_renderMaxHeight)
                    continue;

                // A sphere encloses the rotated box. The extra margin includes the offset
                // crowns of Linden trees and rasterizer edge rounding.
                float radius = part.Scale.Length() * 0.5f + 2f;
                visible.Add(new(part, new SKRect(pos.X - radius, height - pos.Y - radius,
                    pos.X + radius, height - pos.Y + radius)));
            }
        });
        if (visible.Count <= MaxPartsPerPass)
            return GenImage(visible);

        SKBitmap result = new(viewWidth, viewHeight, SKColorType.Rgb888x, SKAlphaType.Opaque);
        try
        {
            using SKCanvas canvas = new(result);
            m_sectionResources = new(CreateTerrainMaterial(TerrainGridWidth()));
            if (RenderSection(new SKRectI(0, 0, width, height), visible, scale, canvas))
                return result;
        }
        catch
        {
            result.Dispose();
            throw;
        }
        finally
        {
            m_sectionResources = null;
        }
        result.Dispose();
        return null;
    }

    private bool RenderSection(SKRectI area, List<MapPart> candidates, int scale, SKCanvas canvas)
    {
        var parts = candidates.FindAll(p => p.Bounds.IntersectsWith(area));
        if (parts.Count > MaxPartsPerPass && Math.Max(area.Width, area.Height) > 32)
        {
            SKRectI first = area, second = area;
            if (area.Width >= area.Height)
                first.Right = second.Left = area.Left + area.Width / 2;
            else
                first.Bottom = second.Top = area.Top + area.Height / 2;
            return RenderSection(first, parts, scale, canvas)
                && RenderSection(second, parts, scale, canvas);
        }

        using SKBitmap pass = GenImage(parts, area);
        if (pass is null)
            return false;
        using var image = SKImage.FromBitmap(pass);
        canvas.DrawImage(image, area.Left * scale, area.Top * scale, SKSamplingOptions.Default);
        return true;
    }

    private SKBitmap GenImage(List<MapPart> parts = null, SKRectI? area = null)
    {
        WarpRenderer renderer = new WarpRenderer();

        int width = area?.Width * terrainScale ?? viewWidth;
        int height = area?.Height * terrainScale ?? viewHeight;
        if (!renderer.CreateScene(width, height))
            return null;

        try
        {
            m_colors = new();
            m_warpTextures = m_sectionResources?.Textures ?? new();
            m_materials = new();

            #region Camera

            warp_Vector pos = ConvertVector(ref cameraPos);
            warp_Vector lookat = ConvertVector(cameraPos + cameraDir);

            if (orto)
                renderer.Scene.defaultCamera.setOrthographic(true, orthoWidth, orthoHeight);
            else
                renderer.Scene.defaultCamera.setFov(fov);

            if (area is SKRectI viewport)
                renderer.Scene.defaultCamera.setViewport(viewWidth, viewHeight,
                    viewport.Left * terrainScale, viewport.Top * terrainScale);
            renderer.Scene.defaultCamera.setPos(pos);
            renderer.Scene.defaultCamera.lookAt(lookat);
            #endregion Camera

            renderer.Scene.setAmbient(warp_Color.getColor(192, 191, 173));
            renderer.Scene.addLight("Light1", new warp_Light(new warp_Vector(0f, 1f, 8f), warp_Color.White, 0, 200, 20));

            CreateWater(renderer);
            CreateTerrain(renderer, area);
            if (m_drawPrimVolume)
            {
                if (parts is null)
                    CreateAllPrims(renderer);
                else
                {
                    // Dense stacks can exceed the limit even in a single pixel.
                    // Keep only the color and depth buffers between batches, drawing
                    // lower layers first so upper transparent faces see their backdrop.
                    int limit = Math.Max(1, MaxPartsPerPass);
                    IEnumerable<MapPart> ordered = parts.Count > limit
                        ? parts.OrderBy(p => p.Part.GetWorldPosition().Z) : parts;
                    int count = 0;
                    foreach (var part in ordered)
                    {
                        if (count == limit)
                        {
                            ObservePass?.Invoke(width, height, count);
                            if (!renderer.Render())
                                return null;
                            renderer.Scene.renderPipeline.PreserveBuffers = true;
                            foreach (warp_Object obj in renderer.Scene.objectData.Values)
                                obj.destroy();
                            renderer.Scene.removeAllObjects();
                            renderer.Scene.materialData.Clear();
                            m_materials.Clear();
                            count = 0;
                        }
                        CreateMapPart(renderer, part.Part);
                        count++;
                    }
                    ObservePass?.Invoke(width, height, count);
                }
            }

            bool complete = renderer.Render();
            SKBitmap skbitmap = complete ? renderer.Scene.getImage() as SKBitmap : null;
            if (!complete)
                m_log.LogError("[MAPTILE]: 3D render failed for {0}; discarding incomplete image", m_scene.Name);
            return skbitmap;
        }
        finally
        {
            renderer.Scene.destroy();
            renderer.Reset();
            m_colors = null;
            m_warpTextures = null;
            m_materials = null;
        }
    }

    // A map tile draws a texture at no more than 256 pixels (warp_Texture reduces it to that), a colour average
    // needs a few dozen: decode no more than that.
    private const int TEXTURE_DECODE_SIZE = 256;
    private const int AVERAGE_DECODE_SIZE = 32;

    // Helper: convert J2K bytes to SKBitmap via CoreJ2K, at a resolution whose larger side is at least minSize
    private SKBitmap J2kBytesToSKBitmap(byte[] j2kData, int minSize = int.MaxValue)
    {
        if (minSize != int.MaxValue)
            return MapJ2k.Decode(j2kData, minSize);
        try
        {
            var j2k = J2kImage.FromBytes(j2kData);
            if (j2k == null) return null;
            // CoreJ2K.Skia only registers an image creator for SKBitmap, not SKImage.
            return j2k.As<SKBitmap>();
        }
        catch { return null; }
    }

    public byte[] WriteJpeg2000Image()
    {
        try
        {
            using SKBitmap sk = CreateMapTile();
            if (sk == null)
                return null;

            // JPEG 2000, encoded as the legacy MapImageModule encodes its tiles
            return J2kImage.ToBytes(sk, new J2KEncoderConfiguration()
                .WithQuality(0.85)
                .WithTiles(t => t.SetSize(sk.Width, sk.Height))
                .WithWavelet(w => w.UseIrreversible97().WithDecompositionLevels(7))
                .WithProgression(p => p.WithOrder(ProgressionOrder.RPCL)));
        }
        catch (Exception e)
        {
            // JPEG2000 encoder failed
            m_log.LogError(e, "[WARP 3D IMAGE MODULE]: Failed generating terrain map: ");
        }

        return null;
    }

    #endregion

    #region Rendering Methods

    // Add a water plane to the renderer.
    private void CreateWater(WarpRenderer renderer)
    {
        float waterHeight = (float)m_scene.RegionInfo.RegionSettings.WaterHeight;

        renderer.AddPlane("Water", m_scene.RegionInfo.RegionSizeX * 0.5f, false);
        renderer.Scene.sceneobject("Water").setPos(m_scene.RegionInfo.RegionSizeX * 0.5f,
                                                   waterHeight,
                                                   m_scene.RegionInfo.RegionSizeY * 0.5f);

        warp_Material waterMaterial = new warp_Material(ConvertColor(m_waterColor));
        renderer.Scene.addMaterial("WaterMat", waterMaterial);
        renderer.SetObjectMaterial("Water", "WaterMat");
    }

    private int TerrainGridWidth()
    {
        ITerrainChannel map = m_scene.Heightmap;
        return 1 << Math.Min(8, Util.intLog2((uint)Math.Max(map.Width, map.Height)));
    }

    private void CreateTerrain(WarpRenderer renderer, SKRectI? section)
    {
        ITerrainChannel terrain = m_scene.Heightmap;
        int width = (int)m_scene.RegionInfo.RegionSizeX;
        int height = (int)m_scene.RegionInfo.RegionSizeY;
        int gridWidth = TerrainGridWidth();
        float step = (float)width / gridWidth;
        int gridHeight = (int)(height / step);
        int lastVertexRow = (int)MathF.Ceiling(height / step);
        float invWidth = 1f / (gridWidth * step);
        float invHeight = 1f / (gridHeight * step);

        int left = 0, bottom = 0, right = gridWidth, top = gridHeight;
        if (section is SKRectI area)
        {
            // One cell on either side supplies the neighbouring triangles used for vertex normals.
            // A second covers raster rounding. Map Y runs in the opposite direction to world Y.
            left = Math.Max(0, (int)MathF.Floor(area.Left / step) - 2);
            right = Math.Min(gridWidth, (int)MathF.Ceiling(area.Right / step) + 2);
            bottom = Math.Max(0, (int)MathF.Floor((height - area.Bottom) / step) - 2);
            top = Math.Min(gridHeight, (int)MathF.Ceiling((height - area.Top) / step) + 2);
        }

        int stride = right - left + 1;
        int vertexTop = section.HasValue ? top : lastVertexRow;
        warp_Object obj = new(stride * (vertexTop - bottom + 1) + (section.HasValue ? 2 : 0),
            2 * (right - left) * (top - bottom));
        for (int row = bottom; row <= vertexTop; row++)
        {
            float y = row * step;
            int sampleY = (int)(y >= height ? y - step : y);
            float v = y >= height ? 1f : y * invHeight;
            for (int col = left; col <= right; col++)
            {
                float x = col * step;
                int sampleX = (int)(col == gridWidth ? x - step : x);
                obj.addVertex(x, terrain[sampleX, sampleY], y, col == gridWidth ? 1f : x * invWidth, v);
            }
        }

        for (int row = bottom; row < top; row++)
        {
            for (int col = left; col < right; col++)
            {
                int v = (row - bottom) * stride + col - left;
                obj.addTriangle(v, v + 1, v + stride);
                obj.addTriangle(v + stride + 1, v + stride, v + 1);
            }
        }

        if (section.HasValue)
        {
            // Warp3D selects the texture mip from the projected bounds of all vertices. Two
            // unconnected corners retain the full terrain footprint without drawing extra faces.
            obj.addVertex(0f, 0f, 0f);
            obj.addVertex(width, 0f, lastVertexRow * step);
        }

        warp_Material material = m_sectionResources?.Terrain ?? CreateTerrainMaterial(gridWidth);
        obj.setMaterial(material);
        renderer.Scene.addObject("Terrain", obj);
        renderer.Scene.addMaterial("TerrainMat", material);
    }

    private warp_Material CreateTerrainMaterial(int twidth)
    {
        ITerrainChannel terrain = m_scene.Heightmap;
        OpenSim.Framework.RegionSettings regionInfo = m_scene.RegionInfo.RegionSettings;

        // PBR-capable viewers only update TerrainPBRn, leaving the legacy TerrainTextureN fields
        // stale, so PBR must take precedence when set. Fall back to the legacy fields otherwise.
        // Each slot holds a texture or a GLTF material; a material is drawn by its base colour texture and factor.
        MapMaterials.BaseColor[] layers =
        {
            MapMaterials.ResolveTerrainLayer(m_scene.AssetService, regionInfo.TerrainPBR1, regionInfo.TerrainTexture1,
                m_terrainLayers),
            MapMaterials.ResolveTerrainLayer(m_scene.AssetService, regionInfo.TerrainPBR2, regionInfo.TerrainTexture2,
                m_terrainLayers),
            MapMaterials.ResolveTerrainLayer(m_scene.AssetService, regionInfo.TerrainPBR3, regionInfo.TerrainTexture3,
                m_terrainLayers),
            MapMaterials.ResolveTerrainLayer(m_scene.AssetService, regionInfo.TerrainPBR4, regionInfo.TerrainTexture4,
                m_terrainLayers),
        };
        UUID[] textureIDs = new UUID[4];
        SKColor[] tints = new SKColor[4];
        SKColor?[] solids = new SKColor?[4];
        for (int i = 0; i < 4; i++)
        {
            Color4 f = layers[i].Factor;
            SKColor factor = new((byte)(Math.Clamp(f.R, 0f, 1f) * 255f), (byte)(Math.Clamp(f.G, 0f, 1f) * 255f),
                (byte)(Math.Clamp(f.B, 0f, 1f) * 255f));
            textureIDs[i] = layers[i].Texture;
            tints[i] = factor;
            if (layers[i].FromMaterial && layers[i].Texture.IsZero())
                solids[i] = factor;
        }

        float[] startHeights = new float[4]
        {
            (float)regionInfo.Elevation1SW,
            (float)regionInfo.Elevation1NW,
            (float)regionInfo.Elevation1SE,
            (float)regionInfo.Elevation1NE
        };

        float[] heightRanges = new float[4]
        {
            (float)regionInfo.Elevation2SW,
            (float)regionInfo.Elevation2NW,
            (float)regionInfo.Elevation2SE,
            (float)regionInfo.Elevation2NE
        };

        // The texture follows the render's resolution: a supersampled tile gets a larger one, with detail textures
        // to match.
        int texSize = Math.Min(twidth * terrainScale, 1024);
        int detailSize = 16 * Math.Clamp(terrainScale, 1, 4);
        warp_Texture texture;
        using (SKBitmap skImage = TerrainSplat.Splat(terrain, textureIDs, startHeights, heightRanges,
                    m_scene.RegionInfo.WorldLocX, m_scene.RegionInfo.WorldLocY,
                    m_scene.AssetService, m_imgDecoder, m_textureTerrain, m_textureAverageTerrain,
                    texSize, texSize, detailSize, tints, solids))
        {
            TerrainSplat.ApplyHillShade(skImage, terrain, m_hillShade);
            texture = new warp_Texture(skImage);
        }

        return new warp_Material(texture);
    }

    private void CreateAllPrims(WarpRenderer renderer)
    {
        m_scene.ForEachSOG(
            delegate (SceneObjectGroup group)
            {
                foreach (SceneObjectPart child in group.Parts)
                {
                    CreateMapPart(renderer, child);
                }
            }
        );
    }

    private void CreateMapPart(WarpRenderer renderer, SceneObjectPart child)
    {
        try
        {
            // plants need no prim mesher
            if (MapPlants.IsPlant((PCode)child.Shape.PCode))
            {
                if (m_drawPlants)
                    CreatePlant(renderer, child);
            }
            else if (m_primMesher is not null)
                CreatePrim(renderer, child);
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            m_log.LogWarning($"[Warp3D] failed to render prim {child.Name} at {child.GetWorldPosition()}: {e.Message}");
        }
    }

    private void UVPlanarMap(ref Vertex v, ref Vector3 scale, out float tu, out float tv)
    {
        Vector3 scaledPos = v.Position * scale;
        float d = v.Normal.X;
        if (d >= 0.5f)
        {
            tu = 2f * scaledPos.Y;
            tv = scaledPos.X * v.Normal.Z - scaledPos.Z * v.Normal.X;
        }
        else if( d <= -0.5f)
        {
            tu = -2f * scaledPos.Y;
            tv = -scaledPos.X * v.Normal.Z + scaledPos.Z * v.Normal.X;
        }
        else if (v.Normal.Y > 0f)
        {
            tu = -2f * scaledPos.X;
            tv = scaledPos.Y * v.Normal.Z - scaledPos.Z * v.Normal.Y;
        }
        else 
        {
            tu = 2f * scaledPos.X;
            tv = -scaledPos.Y * v.Normal.Z + scaledPos.Z * v.Normal.Y;
        }

        tv *= 2f;
    }

    private static readonly UUID InvPrimMagicTexture = new UUID("e97cf410-8e61-7005-ec06-629eba4cd1fb");
    // A world map is drawn from above at one output pixel per metre. Supersampling smooths
    // edges, but should not cause small objects to load the most detailed mesh in the asset.
    internal static DetailLevel? MapMeshDetail(Vector3 scale, warp_Matrix rotation)
    {
        // Warp uses Y for height. Project the rotated box onto the map's two horizontal axes.
        float width = MathF.Abs(rotation.m00) * scale.X + MathF.Abs(rotation.m01) * scale.Z + MathF.Abs(rotation.m02) * scale.Y;
        float height = MathF.Abs(rotation.m20) * scale.X + MathF.Abs(rotation.m21) * scale.Z + MathF.Abs(rotation.m22) * scale.Y;
        return MathF.Max(width, height) switch
        {
            < 1f => null,
            < 8f => DetailLevel.Low,
            < 24f => DetailLevel.Medium,
            < 80f => DetailLevel.High,
            _ => DetailLevel.Highest
        };
    }

    private void CreatePrim(WarpRenderer renderer, SceneObjectPart prim)
    {
        if ((PCode)prim.Shape.PCode != PCode.Prim)
            return;

        Vector3 ppos = prim.GetWorldPosition();
        if (ppos.Z < m_renderMinHeight || ppos.Z > m_renderMaxHeight)
            return;

        warp_Vector primPos = ConvertVector(ref ppos);
        warp_Matrix m = warp_Matrix.quaternionMatrix(ConvertQuaternion(prim.GetWorldRotation()));

        Vector3 primScale = prim.Scale;
        DetailLevel lod;
        if (orto)
        {
            var mapDetail = MapMeshDetail(primScale, m);
            if (!mapDetail.HasValue)
                return;
            lod = mapDetail.Value;
        }
        else
        {
            float screenFactor = renderer.Scene.EstimateBoxProjectedArea(primPos, ConvertVector(primScale), m);
            if (screenFactor < 0)
                return;
            int p2 = Math.Clamp((int)(MathF.Log2(screenFactor) * 0.25f - 1), 0, 3);
            lod = (DetailLevel)(3 - p2);
        }

        FacetedMesh renderMesh = null;
        Primitive omvPrim = prim.Shape.ToOmvPrimitive(prim.OffsetPosition, prim.RotationOffset);

        if (m_renderMeshes && omvPrim.Sculpt is not null && omvPrim.Sculpt.SculptTexture.IsNotZero())
            renderMesh = GetSculptMesh(prim, omvPrim, lod);

        // If not a mesh or sculptie, try the regular mesher
        renderMesh ??= m_primMesher.GenerateFacetedMesh(omvPrim, lod);

        if (renderMesh is null)
            return;

        Primitive.TextureEntry te = prim.Shape.Textures;
        if (te is null)
            return;

        string primID = prim.UUID.ToString();
        // TexturePrimSize: a prim whose diagonal is smaller is drawn in its textures' average colours
        bool texturePrim = primScale.LengthSquared() > m_texturePrimSize * m_texturePrimSize;

        float rc = 0;
        float rs = 0;

        for (int i = 0; i < renderMesh.Faces.Count; i++)
        {
            Primitive.TextureEntryFace teFace = te.GetFace((uint)i);

            Color4 faceColor = teFace.RGBA;
            UUID faceTexture = teFace.TextureID;
            // A face with a render material (PBR) shows the material's base colour, not its legacy texture
            if (MapMaterials.FaceBaseColor(m_scene.AssetService, prim, i, m_materials) is MapMaterials.BaseColor pbrColor)
            {
                faceColor = pbrColor.Factor;
                faceTexture = pbrColor.Texture;
            }
            if (faceColor.A == 0)
                continue;

            if (faceColor.A == 1.0f && InvPrimMagicTexture.Equals(teFace.TextureID))
                    break;

            warp_Material faceMaterial;
            if (m_texturePrims)
            {
                faceMaterial = GetOrCreateMaterial(renderer, faceColor, faceTexture, !texturePrim, prim);
                if (faceMaterial is null)
                    continue;
                if ((faceMaterial.getColor() & warp_Color.MASKALPHA) == 0)
                    continue;
            }
            else
                faceMaterial = GetOrCreateMaterial(renderer, faceColor);

            Face face = renderMesh.Faces[i];
            warp_Object faceObj = new(face.Vertices.Count, face.Indices.Count / 3);
            faceObj.setMaterial(faceMaterial);
            if (faceMaterial.getTexture() is null)
            {
                // uv map details dont not matter for color;
                for (int j = 0; j < face.Vertices.Count; j++)
                {
                    warp_Vector pos = ConvertVector(face.Vertices[j].Position);
                    warp_Vertex vert = new warp_Vertex(pos, face.Vertices[j].TexCoord.X, face.Vertices[j].TexCoord.Y);
                    faceObj.addVertex(vert);
                }
            }
            else
            {
                float tu;
                float tv;
                float offsetu = teFace.OffsetU + 0.5f;
                float offsetv = teFace.OffsetV + 0.5f;
                float scaleu = teFace.RepeatU;
                float scalev = teFace.RepeatV;
                float rotation = teFace.Rotation;
                if (rotation != 0)
                {
                    rc = MathF.Cos(rotation);
                    rs = MathF.Sin(rotation);
                }

                for (int j = 0; j < face.Vertices.Count; j++)
                {
                    if(teFace.TexMapType == MappingType.Planar)
                    {
                        Vertex v = face.Vertices[j];
                        UVPlanarMap(ref v, ref primScale, out tu, out tv);
                    }
                    else
                    {
                        tu = face.Vertices[j].TexCoord.X - 0.5f;
                        tv = 0.5f - face.Vertices[j].TexCoord.Y;
                    }

                    warp_Vector pos = ConvertVector(face.Vertices[j].Position);
                    if (rotation != 0)
                    {
                        float tur = tu * rc - tv * rs;
                        float tvr = tu * rs + tv * rc;
                        faceObj.addVertex(new warp_Vertex(pos, tur * scaleu + offsetu, tvr * scalev + offsetv));
                    }
                    else
                    {
                        faceObj.addVertex(new warp_Vertex(pos, tu * scaleu + offsetu, tv * scalev + offsetv));
                    }
                }
            }

            for (int j = 0; j < face.Indices.Count; j += 3)
            {
                faceObj.addTriangle(
                    face.Indices[j + 0],
                    face.Indices[j + 1],
                    face.Indices[j + 2]);
            }

            faceObj.scaleSelf(primScale.X, primScale.Z, primScale.Y);
            faceObj.transform(m);
            faceObj.setPos(primPos);

            renderer.Scene.addObject(primID + i.ToString(), faceObj);
        }
    }

    private FacetedMesh GetSculptMesh(SceneObjectPart part, Primitive primitive, DetailLevel detail)
    {
        UUID id = primitive.Sculpt.SculptTexture;
        bool meshAsset = primitive.Sculpt.Type == SculptType.Mesh;
        int slot = 0;
        if (meshAsset && m_sectionResources is not null)
        {
            slot = (int)((uint)HashCode.Combine(id, detail) % (uint)m_sectionResources.Meshes.Length);
            if (m_sectionResources.Meshes[slot] is { } hit && hit.Asset == id && hit.Detail == detail)
                return hit.Mesh;
        }

        AssetBase asset = m_scene.AssetService.Get(id.ToString());
        if (asset is null)
        {
            m_log.LogWarning("[Warp3D] failed to get mesh or sculpt asset {0} of prim {1} at {2}",
                id.ToString(), part.Name, part.GetWorldPosition().ToString());
            return null;
        }

        if (meshAsset)
        {
            FacetedMesh.TryDecodeFromBytes(asset.Data, detail, out FacetedMesh mesh, true);
            if (mesh is not null && m_sectionResources is not null &&
                mesh.Faces.Count <= 256 && mesh.Faces.Sum(f => (long)f.Vertices.Count) <= 8192 &&
                mesh.Faces.Sum(f => (long)f.Indices.Count) <= 24576)
                m_sectionResources.Meshes[slot] = new(id, detail, mesh);
            return mesh;
        }

        using SKBitmap bitmap = J2kBytesToSKBitmap(asset.Data);
        if (bitmap is not null)
            return m_primMesher.GenerateFacetedSculptMesh(primitive, bitmap, detail);
        m_log.LogWarning("[Warp3D] failed to decode sculpt texture {0} of prim {1} at {2}",
            id.ToString(), part.Name, part.GetWorldPosition().ToString());
        return null;
    }

    private int GetFaceColor(UUID textureID)
    {
        int color;
        Color4 ctmp = Color4.White;

        if (textureID.IsZero())
            return warp_Color.White;

        if (!m_colors.TryGetValue(textureID, out color))
        {
            bool fetched = false;

            // Attempt to fetch the texture metadata
            string cacheName = "MAPCLR" + textureID.ToString();
            AssetBase metadata = m_scene.AssetService.GetCached(cacheName);
            if (metadata != null)
            {
                OSDMap map = null;
                try { map = OSDParser.Deserialize(metadata.Data) as OSDMap; } catch { }

                if (map != null)
                {
                    ctmp = map["X-RGBA"].AsColor4();
                    fetched = true;
                }
            }

            if (!fetched)
            {
                // Fetch the texture, decode and get the average color,
                // then save it to a temporary metadata asset
                AssetBase textureAsset = m_scene.AssetService.Get(textureID.ToString());
                if (textureAsset != null)
                {
                    int width, height;
                    ctmp = GetAverageColor(textureAsset.FullID, textureAsset.Data, out width, out height);

                    OSDMap data = new OSDMap { { "X-RGBA", OSD.FromColor4(ctmp) } };
                    metadata = new AssetBase
                    {
                        Data = System.Text.Encoding.UTF8.GetBytes(OSDParser.SerializeJsonString(data)),
                        Description = "Metadata for texture color" + textureID.ToString(),
                        Flags = AssetFlags.Collectable,
                        FullID = UUID.Zero,
                        ID = cacheName,
                        Local = true,
                        Temporary = true,
                        Name = String.Empty,
                        Type = (sbyte)AssetType.Unknown
                    };
                    m_scene.AssetService.Store(metadata);
                }
                else
                {
                    ctmp = new Color4(0.5f, 0.5f, 0.5f, 1.0f);
                }
            }
            color = ConvertColor(ctmp);
            m_colors[textureID] = color;
        }

        return color;
    }

    private warp_Material GetOrCreateMaterial(WarpRenderer renderer, Color4 color)
    {
        string name = color.ToString();

        // warp_Scene.addMaterial() throws if the key already exists, so reuse a previously added material.
        warp_Material material = renderer.Scene.material(name);
        if (material is null)
        {
            material = new warp_Material(ConvertColor(color));
            renderer.Scene.addMaterial(name, material);
        }
        return material;
    }

    public warp_Material GetOrCreateMaterial(WarpRenderer renderer, Color4 faceColor, UUID textureID, bool useAverageTextureColor, SceneObjectPart sop)
    {
        int color = ConvertColor(faceColor);
        string materialName = "MAPMAT" + textureID.ToString() + color.ToString() + (useAverageTextureColor ? "A" : "T");

        // warp_Scene.addMaterial() throws if the key already exists, so reuse a previously added material.
        warp_Material mat = renderer.Scene.material(materialName);
        if (mat is not null)
            return mat;

        mat = new warp_Material();
        if (textureID.IsZero())
        {
            // no texture: the face is its colour
        }
        else if (useAverageTextureColor)
        {
            // GetFaceColor keeps the average in the asset cache, so the texture is decoded at most once
            color = warp_Color.multiply(color, GetFaceColor(textureID));
        }
        else
        {
            warp_Texture texture = GetTexture(textureID, sop);
            if (texture is not null)
                mat.setTexture(texture);
            else
                color = warp_Color.multiply(color, warp_Color.Grey);
        }

        mat.setColor(color);
        renderer.Scene.addMaterial(materialName, mat);

        return mat;
    }

    // Leaf colours by texture, shared by all regions: the Linden species have only a few textures.
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<UUID, int> s_plantColors = new();

    /// <summary>
    /// A Linden tree or grass, drawn as a rounded crown in its species' leaf colour: the mean of the leaf texture's
    /// visible pixels, or the species' fallback colour when that texture is missing.
    /// </summary>
    private void CreatePlant(WarpRenderer renderer, SceneObjectPart prim)
    {
        Vector3 ppos = prim.GetWorldPosition();
        if (ppos.Z < m_renderMinHeight || ppos.Z > m_renderMaxHeight)
            return;

        PCode pcode = (PCode)prim.Shape.PCode;
        (UUID leaves, SKColor fallback) = MapPlants.Get(pcode, prim.Shape.State);
        if (!s_plantColors.TryGetValue(leaves, out int color))
        {
            SKColor? mean = null;
            AssetBase asset = m_scene.AssetService.Get(leaves.ToString());
            if (asset?.Data is not null)
            {
                using SKBitmap bmp = J2kBytesToSKBitmap(asset.Data, 64);
                if (bmp is not null)
                    mean = MapPlants.VisibleMean(bmp);
            }
            if (mean is SKColor found)
            {
                color = warp_Color.getColor(found.Red, found.Green, found.Blue);
                s_plantColors[leaves] = color;
            }
            else
            {
                // not cached: the texture may be there next time
                color = warp_Color.getColor(fallback.Red, fallback.Green, fallback.Blue);
            }
        }

        Vector3 scale = prim.Scale;
        float width = MathF.Max(MathF.Max(scale.X, scale.Y), 0.5f);
        float height = MathF.Max(scale.Z, 0.2f);
        string name = "plant" + prim.UUID.ToString();

        if (pcode == PCode.Grass)
        {
            // a low patch in the leaf colour
            Vector3 at = ppos;
            AddPlantPart(renderer, name, color, 1f, at, width, MathF.Min(height, 1f) * 0.5f);
            return;
        }

        // A crown on the upper part of the tree: a darker body, and a lighter top towards the north-west light,
        // so a tree reads as a lit crown rather than a flat disc of the ground's own green.
        Vector3 centre = ppos;
        centre.Z += height * 0.6f;
        AddPlantPart(renderer, name, color, 0.7f, centre, width, height * 0.7f);
        Vector3 top = centre + new Vector3(-0.12f * width, 0.12f * width, 0.15f * height);
        AddPlantPart(renderer, name + "t", color, 1.15f, top, width * 0.6f, height * 0.5f);
    }

    private static void AddPlantPart(WarpRenderer renderer, string name, int color, float brightness, Vector3 at,
        float width, float height)
    {
        int c = warp_Color.getColor(
            (int)Math.Min(warp_Color.getRed(color) * brightness, 255f),
            (int)Math.Min(warp_Color.getGreen(color) * brightness, 255f),
            (int)Math.Min(warp_Color.getBlue(color) * brightness, 255f));
        string materialName = "MAPPLANT" + c.ToString();
        warp_Material mat = renderer.Scene.material(materialName);
        if (mat is null)
        {
            mat = new warp_Material(c);
            renderer.Scene.addMaterial(materialName, mat);
        }
        warp_Object part = warp_ObjectFactory.SPHERE(0.5f, 10);
        part.scaleSelf(width, height, width);
        part.setMaterial(mat);
        part.setPos(ConvertVector(ref at));
        renderer.Scene.addObject(name, part);
    }

    private warp_Texture GetTexture(UUID id, SceneObjectPart sop)
    {
        if (id.IsZero())
            return null;
        if (m_warpTextures.TryGetValue(id, out warp_Texture ret))
            return ret;

        AssetBase asset = m_scene.AssetService.Get(id.ToString());
        if (asset is not null)
        {
            try
            {
                using SKBitmap skImg = J2kBytesToSKBitmap(asset.Data, TEXTURE_DECODE_SIZE);
                if (skImg != null)
                {
                    // Create warp_Texture directly from SKBitmap with reduction level 8 (reduce textures size to 256 * 256)
                    ret = new warp_Texture(skImg, 8);
                }
            }
            catch (Exception e)
            {
                m_log.LogWarning("[Warp3D]: Failed to decode texture {0} for prim {1} at {2}, exception {3}", id.ToString(), sop.Name, sop.GetWorldPosition().ToString(), e.Message);
            }
        }
        else
            m_log.LogWarning("[Warp3D]: missing texture {0} data for prim {1} at {2}",
                id.ToString(), sop.Name, sop.GetWorldPosition().ToString());

        // A section can reuse its neighbours' decoded textures. At 256x256 plus mip levels,
        // 64 entries retain at most about 22 MiB between sections of this render.
        if (m_sectionResources is not null && m_warpTextures.Count >= 64)
            m_warpTextures.Clear();
        m_warpTextures[id] = ret;
        return ret;
    }

    #endregion Rendering Methods

    #region Static Helpers
    // Note: axis change.
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
    private static warp_Vector ConvertVector(float x, float y, float z)
    {
        return new warp_Vector(x, z, y);
    }

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
    private static warp_Vector ConvertVector(Vector3 vector)
    {
        return new warp_Vector(vector.X, vector.Z, vector.Y);
    }

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
    private static warp_Vector ConvertVector(ref Vector3 vector)
    {
        return new warp_Vector(vector.X, vector.Z, vector.Y);
    }

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
    private static warp_Quaternion ConvertQuaternion(Quaternion quat)
    {
        return new warp_Quaternion(quat.X, quat.Z, quat.Y, -quat.W);
    }

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
    private static int ConvertColor(Color4 color)
    {
        int c = warp_Color.getColor((byte)(color.R * 255f), (byte)(color.G * 255f), (byte)(color.B * 255f), (byte)(color.A * 255f));
        return c;
    }

    private static Vector3 SurfaceNormal(Vector3 c1, Vector3 c2, Vector3 c3)
    {
        Vector3 normal = Vector3.Cross(c2 - c1, c3 - c1);
        normal.Normalize();

        return normal;
    }

    // width and height are those of the decoded image, a reduced resolution of the texture
    public Color4 GetAverageColor(UUID textureID, byte[] j2kData, out int width, out int height)
    {
        ulong r = 0;
        ulong g = 0;
        ulong b = 0;
        ulong a = 0;
        // pixelBytes not required when using managed copies

        try
        {
            SKBitmap sk = J2kBytesToSKBitmap(j2kData, AVERAGE_DECODE_SIZE);
            if (sk == null)
            {
                width = 0;
                height = 0;
                return new Color4(0.5f, 0.5f, 0.5f, 1.0f);
            }

            if (sk.ColorType != SKColorType.Bgra8888)
            {
                using SKBitmap decoded = sk;
                sk = decoded.Copy(SKColorType.Bgra8888);
            }
            using SKBitmap bgra = sk;
            width = sk.Width;
            height = sk.Height;

            IntPtr pixels = sk.GetPixels();
            int rowBytes = sk.RowBytes;
            int npixels = width * height;

            // Copy pixels into managed array and iterate safely
            byte[] buf = new byte[rowBytes * height];
            System.Runtime.InteropServices.Marshal.Copy(pixels, buf, 0, buf.Length);
            for (int y = 0; y < height; y++)
            {
                int rowStart = y * rowBytes;
                for (int x = 0; x < width; x++)
                {
                    int idx = rowStart + x * 4;
                    b += buf[idx + 0];
                    g += buf[idx + 1];
                    r += buf[idx + 2];
                    a += buf[idx + 3];
                }
            }

            double invtotalPixels = 1.0/(255.0 * width * height);
            double rm = r * invtotalPixels;
            double gm = g * invtotalPixels;
            double bm = b * invtotalPixels;
            double am = a * invtotalPixels;
            return new Color4((float)rm, (float)gm, (float)bm, (float)am);
        }
        catch (Exception ex)
        {
            m_log.LogWarning(
                "[WARP 3D IMAGE MODULE]: Error decoding JPEG2000 texture {0} ({1} bytes): {2}",
                textureID, j2kData.Length, ex.Message);

            width = 0;
            height = 0;
            return new Color4(0.5f, 0.5f, 0.5f, 1.0f);
        }
    }

    #endregion Static Helpers
}

public static class ImageUtils
{
    /// <summary>
    /// Performs bilinear interpolation between four values
    /// </summary>
    /// <param name="v00">First, or top left value</param>
    /// <param name="v01">Second, or top right value</param>
    /// <param name="v10">Third, or bottom left value</param>
    /// <param name="v11">Fourth, or bottom right value</param>
    /// <param name="xPercent">Interpolation value on the X axis, between 0.0 and 1.0</param>
    /// <param name="yPercent">Interpolation value on fht Y axis, between 0.0 and 1.0</param>
    /// <returns>The bilinearly interpolated result</returns>
    public static float Bilinear(float v00, float v01, float v10, float v11, float xPercent, float yPercent)
    {
        return Utils.Lerp(Utils.Lerp(v00, v01, xPercent), Utils.Lerp(v10, v11, xPercent), yPercent);
    }

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
    public static float Bilinear(float[] v, float xPercent, float yPercent)
    {
        return Utils.Lerp(Utils.Lerp(v[0], v[2], xPercent), Utils.Lerp(v[1], v[3], xPercent), yPercent);
    }
}
