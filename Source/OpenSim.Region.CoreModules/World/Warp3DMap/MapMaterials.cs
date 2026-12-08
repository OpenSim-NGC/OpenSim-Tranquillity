/*
 * Copyright (c) 2026, Tranquillity - OpenSimulator NGC
 * Utopia Skye LLC
 *
 * This Source Code Form is subject to the terms of the
 * Mozilla Public License, v. 2.0. If a copy of the MPL was not distributed
 * with this file, You can obtain one at http://mozilla.org/MPL/2.0/.
 */

using System.Collections.Concurrent;
using System.Text.Json;
using OpenMetaverse;
using OpenMetaverse.StructuredData;
using OpenSim.Framework;
using OpenSim.Region.Framework.Scenes;
using OpenSim.Services.Interfaces;

namespace OpenSim.Region.CoreModules.World.Warp3DMap;

/// <summary>
/// The colour a map tile draws for a GLTF (PBR) material: its base colour texture and base colour factor.
/// </summary>
internal static class MapMaterials
{
    /// <summary>A material's base colour, as the asset gives it. FromMaterial is false for a plain texture.</summary>
    public readonly record struct BaseColor(UUID Texture, Color4 Factor, bool FromMaterial = true);

    /// <summary>
    /// Reads the base colour of a material asset: an LLSD map whose "data" is the GLTF 2.0 JSON the viewer's material
    /// editor saves (LLGLTFMaterial). The texture is UUID.Zero when the material has none.
    /// </summary>
    public static bool TryReadBaseColor(byte[] asset, out BaseColor baseColor)
    {
        baseColor = new BaseColor(UUID.Zero, Color4.White);
        if (asset is null || asset.Length == 0)
            return false;

        string json;
        try
        {
            if (OSDParser.Deserialize(asset) is not OSDMap map || !map.TryGetValue("data", out OSD data))
                return false;
            json = data.AsString();
        }
        catch
        {
            return false;
        }
        if (string.IsNullOrEmpty(json))
            return false;

        try
        {
            using JsonDocument doc = JsonDocument.Parse(json);
            JsonElement root = doc.RootElement;
            if (!root.TryGetProperty("materials", out JsonElement materials) ||
                materials.ValueKind != JsonValueKind.Array || materials.GetArrayLength() == 0)
                return false;

            Color4 factor = Color4.White;
            UUID texture = UUID.Zero;
            if (materials[0].TryGetProperty("pbrMetallicRoughness", out JsonElement pbr))
            {
                if (pbr.TryGetProperty("baseColorFactor", out JsonElement f) &&
                    f.ValueKind == JsonValueKind.Array && f.GetArrayLength() >= 3)
                {
                    factor = new Color4(f[0].GetSingle(), f[1].GetSingle(), f[2].GetSingle(),
                        f.GetArrayLength() > 3 ? f[3].GetSingle() : 1f);
                }
                if (pbr.TryGetProperty("baseColorTexture", out JsonElement bct) &&
                    bct.TryGetProperty("index", out JsonElement index) &&
                    TryImageOfTexture(root, index.GetInt32(), out UUID image))
                {
                    texture = image;
                }
            }
            baseColor = new BaseColor(texture, factor);
            return true;
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException or FormatException)
        {
            return false;
        }
    }

    /// <summary>The asset id of textures[index]'s image: images[source].uri holds it.</summary>
    private static bool TryImageOfTexture(JsonElement root, int index, out UUID image)
    {
        image = UUID.Zero;
        if (!root.TryGetProperty("textures", out JsonElement textures) || textures.ValueKind != JsonValueKind.Array ||
            index < 0 || index >= textures.GetArrayLength() ||
            !textures[index].TryGetProperty("source", out JsonElement source))
            return false;
        int s = source.GetInt32();
        if (!root.TryGetProperty("images", out JsonElement images) || images.ValueKind != JsonValueKind.Array ||
            s < 0 || s >= images.GetArrayLength() ||
            !images[s].TryGetProperty("uri", out JsonElement uri))
            return false;
        return UUID.TryParse(uri.GetString(), out image) && image.IsNotZero();
    }

    /// <summary>
    /// What a terrain slot holds: a texture, or a material whose base colour stands in for one. The slot's PBR id
    /// (what current viewers draw) is tried first, then its legacy texture. An asset never changes, so what a PBR id
    /// turned out to be is kept in <paramref name="known"/> and not fetched again; a missing asset is not kept, as it
    /// may arrive later.
    /// </summary>
    public static BaseColor ResolveTerrainLayer(IAssetService assets, UUID pbr, UUID legacy,
        ConcurrentDictionary<UUID, BaseColor?> known)
    {
        if (pbr.IsZero() || assets is null)
            return new BaseColor(legacy, Color4.White, false);

        if (!known.TryGetValue(pbr, out BaseColor? found))
        {
            AssetBase asset = assets.Get(pbr.ToString());
            if (asset is null)
                return new BaseColor(legacy, Color4.White, false);
            if (asset.Type != (sbyte)AssetType.Material)
                found = new BaseColor(pbr, Color4.White, false);
            else
                found = TryReadBaseColor(asset.Data, out BaseColor material) ? material : null;
            known[pbr] = found;
        }
        return found ?? new BaseColor(legacy, Color4.White, false);
    }

    /// <summary>
    /// The base colour of a prim face that has a render material, with the face's override (if any) applied; null
    /// when the face has none or the material cannot be read.
    /// </summary>
    public static BaseColor? FaceBaseColor(IAssetService assets, SceneObjectPart part, int face,
        Dictionary<UUID, BaseColor?> cache)
    {
        UUID materialID = GltfMaterialOverride.GetRenderMaterial(part.Shape, face);
        if (materialID.IsZero())
            return null;

        if (!cache.TryGetValue(materialID, out BaseColor? found))
        {
            AssetBase asset = assets?.Get(materialID.ToString());
            found = asset is not null && TryReadBaseColor(asset.Data, out BaseColor bc) ? bc : null;
            cache[materialID] = found;
        }
        if (found is not BaseColor baseColor)
            return null;

        GltfMaterialOverride ovr = GltfMaterialOverride.Get(part.Shape, face);
        if (ovr is not null)
        {
            UUID? tex = ovr.GetTexture(GltfMaterialOverride.SLOT_BASE_COLOR);
            if (tex.HasValue)
                baseColor = baseColor with
                {
                    Texture = tex.Value == GltfMaterialOverride.NullTextureOverride ? UUID.Zero : tex.Value
                };
            if (ovr.BaseColor is Vector3 c)
                baseColor = baseColor with { Factor = new Color4(c.X, c.Y, c.Z, ovr.BaseAlpha ?? baseColor.Factor.A) };
            else if (ovr.BaseAlpha is float a)
                baseColor = baseColor with { Factor = new Color4(baseColor.Factor.R, baseColor.Factor.G, baseColor.Factor.B, a) };
        }
        return baseColor;
    }
}
