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

namespace OpenSim.Region.Framework.Interfaces;

public interface IEnvironmentModule
{
    void StoreOnRegion(ViewerEnvironment VEnv);
    void ResetEnvironmentSettings(UUID regionUUID);
    void FromLightShare(RegionLightShareData wl);
    RegionLightShareData ToLightShare();
    byte[] GetDefaultAssetData(int type);
    UUID GetDefaultAsset(int type);
    void WindlightRefresh(int interpolate, bool notforparcel = true);
    void WindlightRefreshForced(IScenePresence sp, int interpolate);

    ViewerEnvironment GetRegionEnvironment();

    /// <summary>
    /// Show viewers the caller's environment as the weather, in place of the stored region and parcel
    /// environments. Held in memory only: nothing is stored, and every environment save made through the viewer
    /// capabilities is refused until the weather is cleared. False, with the sky left as it was, when the setter is
    /// not the estate owner, an estate manager or a god, or when a saved preset cannot be removed.
    /// </summary>
    bool SetWeatherOverlay(UUID setter, ViewerEnvironment sky, int transition);

    /// <summary>
    /// Show a built-in weather preset by name, as <see cref="SetWeatherOverlay"/> does, and save the choice for the
    /// region so that it shows again after a restart, until the weather is cleared or another sky is set. False,
    /// with the sky left as it was, when there is no preset of that name, the setter lacks the rights or the choice
    /// cannot be saved.
    /// </summary>
    bool SetWeatherPreset(UUID setter, string name, int transition);

    /// <summary>
    /// Show viewers the stored environments again. Same rights as <see cref="SetWeatherOverlay"/>. False, with the
    /// sky left as it was, without them or when a saved preset cannot be removed.
    /// </summary>
    bool ClearWeatherOverlay(UUID setter, int transition);

    /// <summary>What viewers are shown in place of the stored environments, or null without weather.</summary>
    ViewerEnvironment Weather { get; }

    /// <summary>The parcel environment version to tell a viewer: -1 (use the region's) while weather shows.</summary>
    int ViewerParcelEnvironmentVersion(int storedVersion);

    float GetRegionDayFractionTime();
    int GetRegionDayLength();
    int GetRegionDayOffset();
    Vector3 GetRegionSunDir(float altitude);
    Quaternion GetRegionSunRot(float altitude);
    Vector3 GetRegionMoonDir(float altitude);
    Quaternion GetRegionMoonRot(float altitude);
    int GetDayLength(Vector3 pos);
    int GetDayOffset(Vector3 pos);
    Vector3 GetSunDir(Vector3 pos);
    Quaternion GetSunRot(Vector3 pos);
    Vector3 GetMoonDir(Vector3 pos);
    Quaternion GetMoonRot(Vector3 pos);
}
