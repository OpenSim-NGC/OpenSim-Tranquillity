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

using System.Net;
using System.Reflection;
using OpenMetaverse;
using OpenSim.Framework;
using OpenSim.Framework.Servers.HttpServer;
using OpenSim.Services.Interfaces;

using Microsoft.Extensions.Logging;

namespace OpenSim.Capabilities.Handlers;

public class GetAssetsHandler
{
    private static readonly ILogger m_log = LoggerProvider.CreateLogger(MethodBase.GetCurrentMethod().DeclaringType);

    private static readonly Dictionary<string, AssetType> queryTypes = new()
    {
        {"texture_id", AssetType.Texture},
        {"sound_id", AssetType.Sound},
        {"callcard_id", AssetType.CallingCard},
        {"landmark_id", AssetType.Landmark},
        {"script_id", AssetType.LSLText},
        {"clothing_id", AssetType.Clothing},
        {"object_id", AssetType.Object},
        {"notecard_id", AssetType.Notecard},
        {"lsltext_id", AssetType.LSLText},
        {"lslbyte_id", AssetType.LSLBytecode},
        {"txtr_tga_id", AssetType.TextureTGA},
        {"bodypart_id", AssetType.Bodypart},
        {"snd_wav_id", AssetType.SoundWAV},
        {"img_tga_id", AssetType.ImageTGA},
        {"jpeg_id", AssetType.ImageJPEG},
        {"animatn_id", AssetType.Animation},
        {"gesture_id", AssetType.Gesture},
        {"mesh_id", AssetType.Mesh},
        {"settings_id", AssetType.Settings},
        {"material_id", AssetType.Material}
    };

    /// <summary>
    /// The most fetches <see cref="BeginHandle"/> leaves waiting without holding a thread. Past it the caller's
    /// thread is held until the fetch answers, so further requests stay in the caller's queue.
    /// </summary>
    public const int MaxFetchesWaiting = 128;

    private IAssetService m_assetService;
    private int m_fetchesWaiting;

    /// <summary>What a request that passed the checks asks for.</summary>
    private readonly record struct Wanted(UUID AssetID, string AssetStr, AssetType Type, string Range);

    public GetAssetsHandler(IAssetService assService)
    {
        m_assetService = assService;
    }

    /// <summary>Answer a request, holding the calling thread until the asset has been fetched.</summary>
    public void Handle(OSHttpRequest req, OSHttpResponse response, string serviceURL = null)
    {
        if (TryReadRequest(req, response, out Wanted wanted))
            Respond(Fetch(wanted, serviceURL), wanted, response);
    }

    /// <summary>
    /// Answer a request without holding the calling thread while the asset is fetched.
    /// <paramref name="completed"/> is called once, when <paramref name="response"/> is ready: before this
    /// returns, or later on the thread the asset service answers on.
    /// </summary>
    public void BeginHandle(OSHttpRequest req, OSHttpResponse response, string serviceURL, Action completed)
    {
        if (!TryReadRequest(req, response, out Wanted wanted))
        {
            completed();
            return;
        }

        if (Interlocked.Increment(ref m_fetchesWaiting) > MaxFetchesWaiting)
        {
            Interlocked.Decrement(ref m_fetchesWaiting);
            try
            {
                Respond(Fetch(wanted, serviceURL), wanted, response);
            }
            catch (Exception e)
            {
                Fail(wanted, response, e);
            }
            completed();
            return;
        }

        int answered = 0;
        void Answer(AssetBase asset, Exception failure)
        {
            if (Interlocked.Exchange(ref answered, 1) != 0)
                return;
            Interlocked.Decrement(ref m_fetchesWaiting);
            try
            {
                if (failure is null)
                    Respond(asset, wanted, response);
            }
            catch (Exception e)
            {
                failure = e;
            }
            if (failure is not null)
                Fail(wanted, response, failure);
            completed();
        }

        try
        {
            m_assetService.Get(wanted.AssetID.ToString(), serviceURL, false, a => Answer(a, null));
        }
        catch (Exception e)
        {
            Answer(null, e);
        }
    }

    // An answer is owed even so: the request would otherwise wait until the viewer gives up.
    private static void Fail(in Wanted wanted, OSHttpResponse response, Exception failure)
    {
        m_log.LogError(failure, "[GETASSET]: request for asset {AssetID} failed", wanted.AssetStr);
        response.StatusCode = (int)HttpStatusCode.InternalServerError;
    }

    // Returns false when the response is already complete and there is nothing to fetch.
    private bool TryReadRequest(OSHttpRequest req, OSHttpResponse response, out Wanted wanted)
    {
        wanted = default;
        response.ContentType = "text/plain";

        if (m_assetService == null)
        {
            //m_log.LogWarning("[GETASSET]: no service"); 
            response.StatusCode = (int)HttpStatusCode.ServiceUnavailable;
            response.KeepAlive = false;
            return false;
        }

        response.StatusCode = (int)HttpStatusCode.BadRequest;

        var queries = req.QueryAsDictionary;
        if(queries.Count == 0)
            return false;

        AssetType type = AssetType.Unknown;
        string assetStr = string.Empty;
        foreach (KeyValuePair<string,string> kvp in queries)
        {
            if (queryTypes.TryGetValue(kvp.Key, out type))
            {
                assetStr = kvp.Value;
                break;
            }
        }

        if(type == AssetType.Unknown)
        {
            //m_log.LogWarning("[GETASSET]: Unknown type: " + query);
            m_log.LogWarning("[GETASSET]: Unknown type");
            response.StatusCode = (int)HttpStatusCode.NotFound;
            return false;
        }

        if (string.IsNullOrEmpty(assetStr))
            return false;

        if(!UUID.TryParse(assetStr, out UUID assetID))
            return false;

        wanted = new Wanted(assetID, assetStr, type, req.Headers["range"]);
        return true;
    }

    private AssetBase Fetch(in Wanted wanted, string serviceURL)
    {
        ManualResetEventSlim done = new ManualResetEventSlim(false);
        AssetBase asset = null;
        m_assetService.Get(wanted.AssetID.ToString(), serviceURL, false, (AssetBase a) =>
            {
                asset = a;
                done.Set();
            });

        done.Wait();
        done.Dispose();
        done = null;
        return asset;
    }

    private void Respond(AssetBase asset, in Wanted wanted, OSHttpResponse response)
    {
        AssetType type = wanted.Type;
        string assetStr = wanted.AssetStr;

        if (asset == null)
        {
            // m_log.LogWarning("[GETASSET]: not found: " + query + " " + assetStr);
            response.StatusCode = (int)HttpStatusCode.NotFound;
            return;
        }

        int len = asset.Data.Length;

        if (len == 0)
        {
            m_log.LogWarning("[GETASSET]: asset with empty data: " + assetStr + " type " + asset.Type.ToString());
            response.StatusCode = (int)HttpStatusCode.NotFound;
            return;
        }

        if (asset.Type != (sbyte)type)
        {
            // A region's four terrain slots (RegionHandshake TerrainDetail0-3) hold either textures or GLTF materials,
            // so viewers fetch each one both ways and keep whichever loads (Firestorm/SL LLTerrainMaterials::
            // setDetailAssetID). A texture asked for as a material is that probe on every login: answer not found,
            // quietly, instead of sending the whole texture again for the viewer to fail to parse. Other mismatches
            // stay tolerated, since asset types in grid databases are often wrong.
            if (type == AssetType.Material && asset.Type == (sbyte)AssetType.Texture)
            {
                response.StatusCode = (int)HttpStatusCode.NotFound;
                return;
            }
            m_log.LogWarning("[GETASSET]: asset with wrong type: " + assetStr + " " + asset.Type.ToString() + " != " + ((sbyte)type).ToString());
            //response.StatusCode = (int)HttpStatusCode.NotFound;
            //return;
        }

        // range request
        if (Util.TryParseHttpRange(wanted.Range, out int start, out int end))
        {
            // viewers do send broken start, then flag good assets as bad
            if (start >= len)
            {
                //m_log.LogWarning("[GETASSET]: bad start: " + range);
                response.StatusCode = (int)HttpStatusCode.OK;
            }
            else
            {
                if (end == -1)
                    end = len - 1;
                else
                    end = Utils.Clamp(end, 0, len - 1);

                start = Utils.Clamp(start, 0, end);
                len = end - start + 1;

                //m_log.LogDebug("Serving " + start + " to " + end + " of " + texture.Data.Length + " bytes for texture " + texture.ID);
                response.AddHeader("Content-Range", string.Format("bytes {0}-{1}/{2}", start, end, asset.Data.Length));
                response.StatusCode = (int)HttpStatusCode.PartialContent;
                response.RawBufferStart = start;
            }
        }
        else
            response.StatusCode = (int)HttpStatusCode.OK;

        response.ContentType = asset.Metadata.ContentType;
        response.RawBuffer = asset.Data;
        response.RawBufferLen = len;
        if (type == AssetType.Mesh || type == AssetType.Texture)
            response.Priority = 2;
        else
            response.Priority = 1;
    }
}