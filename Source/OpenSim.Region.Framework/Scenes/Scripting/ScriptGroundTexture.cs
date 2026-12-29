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

using OpenMetaverse;
using OpenSim.Framework;
using OpenSim.Region.Framework.Interfaces;

namespace OpenSim.Region.Framework.Scenes.Scripting;

/// <summary>
/// llSetGroundTexture (https://wiki.secondlife.com/wiki/LlSetGroundTexture): a list of TERRAIN_* codes, each followed
/// by its values. A script engine passes the list as int, float, string and Vector3.
/// </summary>
public static class ScriptGroundTexture
{
    private const int Detail1 = 0;
    private const int Detail4 = 3;
    private const int HeightRangeSW = 4;
    private const int HeightRangeNE = 7;
    private const int PbrScale1 = 8;
    private const int PbrOffset4 = 19;
    private const int PbrRotation1 = 12;
    private const int PbrRotation4 = 15;

    private static readonly int[] s_groundTypes = [(int)AssetType.Texture, (int)AssetType.Material];

    private static readonly UUID[] s_defaults =
    [
        RegionSettings.DEFAULT_TERRAIN_TEXTURE_1, RegionSettings.DEFAULT_TERRAIN_TEXTURE_2,
        RegionSettings.DEFAULT_TERRAIN_TEXTURE_3, RegionSettings.DEFAULT_TERRAIN_TEXTURE_4
    ];

    /// <summary>
    /// Changes the region's ground, saves it and tells the viewers. The list is read to its end first: an error in it
    /// changes nothing. The owner has to be an estate owner or manager, or a god. Returns what to say on the debug
    /// channel, or null.
    /// </summary>
    public static string Apply(SceneObjectPart host, IReadOnlyList<object> changes)
    {
        Scene scene = host.ParentGroup.Scene;
        if (!scene.RegionInfo.EstateSettings.IsEstateManagerOrOwner(host.OwnerID) && !scene.Permissions.IsGod(host.OwnerID))
            return "requires estate manager permissions";

        List<Action<RegionSettings>> settings = [];
        string notice = null;

        int i = 0;
        while (i < changes.Count)
        {
            if (changes[i] is not int code)
                return $"parameter {i} must be a TERRAIN_* constant";
            i++;

            switch (code)
            {
                case >= Detail1 and <= Detail4:
                    if (i >= changes.Count || changes[i] is not string texture)
                        return $"TERRAIN_DETAIL_{code + 1} needs the name or the key of a texture or material";
                    if (!TryFindTexture(host, scene, texture, s_defaults[code], out UUID id, out bool material))
                        return $"TERRAIN_DETAIL_{code + 1}: no texture or material '{texture}' in the object";
                    i++;
                    settings.Add(rs => SetLayer(rs, code, id, material));
                    break;

                case >= HeightRangeSW and <= HeightRangeNE:
                    if (i + 1 >= changes.Count || !TryNumber(changes[i], out float low) || !TryNumber(changes[i + 1], out float high))
                        return $"parameter {i - 1} (TERRAIN_HEIGHT_RANGE_*) needs two finite floats, low and high";
                    i += 2;
                    settings.Add(rs => SetHeights(rs, code, low, high));
                    break;

                case >= PbrScale1 and <= PbrOffset4:
                    bool rotation = code is >= PbrRotation1 and <= PbrRotation4;
                    if (i >= changes.Count || (rotation ? !TryNumber(changes[i], out _) : changes[i] is not Vector3))
                        return $"parameter {i - 1} (TERRAIN_PBR_*) needs a {(rotation ? "float" : "vector")}";
                    i++;
                    notice = "the scale, rotation and offset of ground materials (TERRAIN_PBR_*) are not supported";
                    break;

                default:
                    return $"unknown parameter {code} at {i - 1}";
            }
        }

        if (settings.Count == 0)
            return notice;

        RegionSettings region = scene.RegionInfo.RegionSettings;
        foreach (Action<RegionSettings> set in settings)
            set(region);
        region.Save();

        IEstateModule estate = scene.RequestModuleInterface<IEstateModule>();
        estate?.TriggerRegionInfoChange();
        estate?.sendRegionHandshakeToAll();
        return notice;
    }

    private static bool TryNumber(object value, out float number)
    {
        number = value switch { float f => f, int n => n, _ => float.NaN };
        return float.IsFinite(number);
    }

    // NULL_KEY and an empty string are the layer's default texture.
    private static bool TryFindTexture(SceneObjectPart host, Scene scene, string texture, UUID layerDefault, out UUID id, out bool material)
    {
        material = false;
        id = layerDefault;
        if (texture.Length == 0)
            return true;

        if (UUID.TryParse(texture, out UUID key))
        {
            if (key.IsNotZero())
            {
                id = key;
                material = scene.AssetService?.GetMetadata(key.ToString())?.Type == (sbyte)AssetType.Material;
            }
            return true;
        }

        TaskInventoryItem item = host.Inventory.GetInventoryItem(texture, s_groundTypes);
        if (item is null)
            return false;
        id = item.AssetID;
        material = item.Type == (int)AssetType.Material;
        return true;
    }

    // A texture is for every viewer. A material is for the viewers that can draw one; the others keep the texture the
    // layer had.
    private static void SetLayer(RegionSettings region, int layer, UUID id, bool material)
    {
        switch (layer)
        {
            case 0:
                region.TerrainPBR1 = id;
                if (!material) region.TerrainTexture1 = id;
                break;
            case 1:
                region.TerrainPBR2 = id;
                if (!material) region.TerrainTexture2 = id;
                break;
            case 2:
                region.TerrainPBR3 = id;
                if (!material) region.TerrainTexture3 = id;
                break;
            case 3:
                region.TerrainPBR4 = id;
                if (!material) region.TerrainTexture4 = id;
                break;
        }
    }

    // SW, SE, NW, NE: not the order of the estate tools
    private static void SetHeights(RegionSettings region, int code, float low, float high)
    {
        switch (code - HeightRangeSW)
        {
            case 0:
                region.Elevation1SW = low;
                region.Elevation2SW = high;
                break;
            case 1:
                region.Elevation1SE = low;
                region.Elevation2SE = high;
                break;
            case 2:
                region.Elevation1NW = low;
                region.Elevation2NW = high;
                break;
            case 3:
                region.Elevation1NE = low;
                region.Elevation2NE = high;
                break;
        }
    }
}
