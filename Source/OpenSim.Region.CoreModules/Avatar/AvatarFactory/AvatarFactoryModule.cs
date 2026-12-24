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

using System.Collections.Concurrent;
using System.Reflection;
using System.Timers;
using Nini.Config;
using OpenMetaverse;
using OpenSim.Framework;
using OpenSim.Framework.Monitoring;
using OpenSim.Region.Framework.Interfaces;
using OpenSim.Region.Framework.Scenes;
using OpenSim.Services.Interfaces;
using Microsoft.Extensions.Logging;
using PermissionMask = OpenSim.Framework.PermissionMask;

namespace OpenSim.Region.CoreModules.Avatar.AvatarFactory;

public class AvatarFactoryModule : IAvatarFactoryModule, INonSharedRegionModule
{
    private static readonly ILogger m_log = LoggerProvider.CreateLogger(MethodBase.GetCurrentMethod().DeclaringType);

    public const string BAKED_TEXTURES_REPORT_FORMAT = "    {0,-9}  {1}";

    private Scene m_scene = null;

    private int m_savetime = 5; // seconds to wait before saving changed appearance
    private int m_sendtime = 2; // seconds to wait before sending changed appearance

    private int m_checkTime = 500; // milliseconds to wait between checks for appearance updates
    private System.Timers.Timer m_updateTimer = new System.Timers.Timer();
    private ConcurrentDictionary<UUID,long> m_savequeue = new ConcurrentDictionary<UUID,long>();
    private ConcurrentDictionary<UUID,long> m_sendqueue = new ConcurrentDictionary<UUID,long>();
    private object m_updatesLock = new object();
    private int m_updatesbusy = 0;

    private readonly object m_setAppearanceLock = new object();

    public void WithAppearanceLock(Action commit)
    {
        lock (m_setAppearanceLock)
            commit();
    }

    #region Region Module interface

    public void Initialise(IConfigSource config)
    {

        IConfig appearanceConfig = config.Configs["Appearance"];
        if (appearanceConfig != null)
        {
            m_savetime = appearanceConfig.GetInt("DelayBeforeAppearanceSave", m_savetime);
            m_sendtime = appearanceConfig.GetInt("DelayBeforeAppearanceSend", m_sendtime);
            // m_log.LogInformation("[AVFACTORY] configured for {0} save and {1} send",m_savetime,m_sendtime);
        }

    }

    public void AddRegion(Scene scene)
    {
        if (m_scene == null)
            m_scene = scene;

        scene.RegisterModuleInterface<IAvatarFactoryModule>(this);
        scene.EventManager.OnNewClient += SubscribeToClientEvents;
        scene.EventManager.OnRemovePresence += FlushAppearanceSaveOnClose;
    }

    public void RemoveRegion(Scene scene)
    {
        if (scene == m_scene)
        {
            scene.UnregisterModuleInterface<IAvatarFactoryModule>(this);
            scene.EventManager.OnNewClient -= SubscribeToClientEvents;
            scene.EventManager.OnRemovePresence -= FlushAppearanceSaveOnClose;
        }

        m_scene = null;
    }

    /// <summary>
    /// Write a pending appearance change before the presence goes away.
    ///
    /// <para><b>The defect this closes.</b> <see cref="QueueAppearanceSave"/> defers the write by
    /// <c>m_savetime</c> seconds, and <see cref="SaveAppearance"/> resolves the <c>ScenePresence</c> only when the
    /// timer finally fires. If the agent left in between, the presence was gone and the write was skipped
    /// **silently**: the change stayed in memory and died with the presence. A detach followed by a logout inside
    /// the save window therefore left the stored appearance still wearing the garment, and the viewer put the item
    /// back on the next login. Wear is affected identically. This predates AIS and hits the legacy path just as
    /// hard: it is a property of the deferred save, not of whichever protocol requested the change.</para>
    ///
    /// <para><b>Why <c>OnRemovePresence</c> is the right hook.</b> <c>Scene.RemoveClient</c> raises it at
    /// <c>Scene.cs:3866</c>, while the presence is still in the scene graph: it is not removed until
    /// <c>m_sceneGraph.RemoveScenePresence</c> in the <c>finally</c> block at <c>:3898</c>, and not disposed until
    /// <c>:3905</c>. So <c>GetScenePresence</c> still resolves here — which is precisely what
    /// <see cref="SaveAppearance"/> needs and precisely what it lacks when the timer fires later. Nothing between
    /// the event and the removal changes appearance either: <c>DeRezAttachments</c> (<c>:3871</c>) saves the
    /// attachment *objects* and calls <c>ScenePresence.ClearAttachments</c>, which only empties the group list
    /// (<c>ScenePresence.cs:5488-5492</c>) and never touches <c>Appearance</c>.</para>
    ///
    /// <para><b>No extra write per session.</b> The queue is consulted, never forced: with nothing pending this
    /// writes nothing. A session that changed no appearance costs one dictionary lookup.</para>
    ///
    /// <para><b>Child agents are skipped.</b> A child agent's <c>Appearance</c> is a copy of state owned by
    /// whichever region holds the root, so writing it from here could publish a stale outfit over a newer one. On
    /// a teleport the source's root is converted by <c>ScenePresence.MakeChildAgent</c>, not by
    /// <c>RemoveClient</c>, and the appearance travels to the destination in the agent data — so skipping loses
    /// nothing and not skipping risks a stale overwrite.</para>
    /// </summary>
    private void FlushAppearanceSaveOnClose(UUID agentId)
    {
        // Only a genuinely pending change earns a write; an unchanged session must stay free.
        if (!m_savequeue.TryRemove(agentId, out _))
            return;

        ScenePresence sp = m_scene?.GetScenePresence(agentId);
        if (sp is null)
        {
            m_log.LogWarning(
                "[AVFACTORY]: pending appearance change for {AgentId} could not be flushed on close - no presence. The change is lost.",
                agentId);
            return;
        }

        if (sp.IsChildAgent)
            return;

        m_log.LogDebug("[AVFACTORY]: flushing pending appearance save for {AgentId} on close", agentId);
        SaveAppearance(new List<UUID> { agentId });
    }

    public void RegionLoaded(Scene scene)
    {
        m_updateTimer.Enabled = false;
        m_updateTimer.AutoReset = true;
        m_updateTimer.Interval = m_checkTime; // 500 milliseconds wait to start async ops
        m_updateTimer.Elapsed += new ElapsedEventHandler(HandleAppearanceUpdateTimer);
    }

    public void Close()
    {
    }

    public string Name
    {
        get { return "Default Avatar Factory"; }
    }

    public bool IsSharedModule
    {
        get { return false; }
    }

    public Type ReplaceableInterface
    {
        get { return null; }
    }


    private void SubscribeToClientEvents(IClientAPI client)
    {
        client.OnRequestWearables += Client_OnRequestWearables;
        client.OnSetAppearance += Client_OnSetAppearance;
        client.OnAvatarNowWearing += Client_OnAvatarNowWearing;
        //client.OnCachedTextureRequest += Client_OnCachedTextureRequest;
    }

    #endregion

    #region IAvatarFactoryModule

    /// </summary>
    /// <param name="sp"></param>
    /// <param name="texture"></param>
    /// <param name="visualParam"></param>
    public void SetAppearance(IScenePresence sp, AvatarAppearance appearance, WearableCacheItem[] cacheItems)
    {
        SetAppearance(sp, appearance.Texture, appearance.VisualParams, cacheItems);
    }


    public void SetAppearance(IScenePresence sp, Primitive.TextureEntry textureEntry, byte[] visualParams, Vector3 avSize, WearableCacheItem[] cacheItems)
    {
        lock (m_setAppearanceLock)
        {
            float oldoff = sp.Appearance.AvatarFeetOffset;
            Vector3 oldbox = sp.Appearance.AvatarBoxSize;

            SetAppearance(sp, textureEntry, visualParams, cacheItems);
            sp.Appearance.SetSize(avSize);

            float off = sp.Appearance.AvatarFeetOffset;
            Vector3 box = sp.Appearance.AvatarBoxSize;
            if (oldoff != off || oldbox != box)
                ((ScenePresence)sp).SetSize(box, off);
        }
    }

    /// <summary>
    /// Set appearance data (texture asset IDs and slider settings)
    /// </summary>
    /// <param name="sp"></param>
    /// <param name="texture"></param>
    /// <param name="visualParam"></param>
    public void SetAppearance(IScenePresence sp, Primitive.TextureEntry textureEntry, byte[] visualParams, WearableCacheItem[] cacheItems)
    {
//            m_log.LogDebug(
//                "[AVFACTORY]: start SetAppearance for {0}, te {1}, visualParams {2}",
//                sp.Name, textureEntry, visualParams);

        // TODO: This is probably not necessary any longer, just assume the
        // textureEntry set implies that the appearance transaction is complete
        bool changed = false;

        // Process the texture entry transactionally, this doesn't guarantee that Appearance is
        // going to be handled correctly but it does serialize the updates to the appearance
        lock (m_setAppearanceLock)
        {
            // Process the visual params, this may change height as well
            if (visualParams != null)
            {
                changed = sp.Appearance.SetVisualParams(visualParams);
            }

            // Process the baked texture array
            if (textureEntry != null)
            {
                m_log.LogDebug("[AVFACTORY]: Received texture update for {0} {1}", sp.Name, sp.UUID);

//                    WriteBakedTexturesReport(sp, m_log.DebugFormat);

                changed = sp.Appearance.SetTextureEntries(textureEntry) || changed;

                //WriteBakedTexturesReport(sp, m_log.DebugFormat);

                UpdateBakedTextureCache(sp, cacheItems);

                // This appears to be set only in the final stage of the appearance
                // update transaction. In theory, we should be able to do an immediate
                // appearance send and save here.
            }

            // NPC should send to clients immediately and skip saving appearance
            if (((ScenePresence)sp).PresenceType == PresenceType.Npc)
            {
                SendAppearance((ScenePresence)sp);
                return;
            }
            // save only if there were changes
            if (changed)
                QueueAppearanceSave(sp.ControllingClient.AgentId);
            QueueAppearanceSend(sp.ControllingClient.AgentId);
        }

        // m_log.LogWarning("[AVFACTORY]: complete SetAppearance for {0}:\n{1}",client.AgentId,sp.Appearance.ToString());
    }

    private void SendAppearance(ScenePresence sp)
    {
        // Send the appearance to everyone in the scene
        sp.SendAppearanceToAllOtherAgents();

        // Send animations back to the avatar as well
        if(sp.Animator != null)
            sp.Animator.SendAnimPack();
    }

    public bool SendAppearance(UUID agentId)
    {
        ScenePresence sp = m_scene.GetScenePresence(agentId);
        if (sp == null || sp.IsDeleted)
            return false;

        SendAppearance(sp);
        return true;
    }

    public Dictionary<BakeType, Primitive.TextureEntryFace> GetBakedTextureFaces(UUID agentId)
    {
        ScenePresence sp = m_scene.GetScenePresence(agentId);

        if (sp == null)
            return new Dictionary<BakeType, Primitive.TextureEntryFace>();

        return GetBakedTextureFaces(sp);
    }

    public WearableCacheItem[] GetCachedItems(UUID agentId)
    {
        ScenePresence sp = m_scene.GetScenePresence(agentId);
        WearableCacheItem[] items = sp.Appearance.WearableCacheItems;
        //foreach (WearableCacheItem item in items)
        //{

        //}
        return items;
    }

    public bool SaveBakedTextures(UUID agentId)
    {
        ScenePresence sp = m_scene.GetScenePresence(agentId);

        if (sp == null)
            return false;

        m_log.LogDebug(
            "[AV FACTORY]: Permanently saving baked textures for {0} in {1}",
            sp.Name, m_scene.RegionInfo.RegionName);

        Dictionary<BakeType, Primitive.TextureEntryFace> bakedTextures = GetBakedTextureFaces(sp);

        if (bakedTextures.Count == 0)
            return false;

        IAssetCache cache = sp.Scene.RequestModuleInterface<IAssetCache>();
        if(cache == null)
            return true; // no baked local caching so nothing to do

        foreach (BakeType bakeType in bakedTextures.Keys)
        {
            Primitive.TextureEntryFace bakedTextureFace = bakedTextures[bakeType];

            if (bakedTextureFace == null || bakedTextureFace.TextureID.Equals(AppearanceManager.DEFAULT_AVATAR_TEXTURE))
                continue;

            AssetBase asset;
            cache.Get(bakedTextureFace.TextureID.ToString(), out asset);

            if (asset != null && asset.Local)
            {
                // cache does not update asset contents
                cache.Expire(bakedTextureFace.TextureID.ToString());

                // Replace an HG ID with the simple asset ID so that we can persist textures for foreign HG avatars
                asset.ID = asset.FullID.ToString();

                asset.Description ="NPC BAKED";
                asset.Temporary = false;
                asset.Local = false;
                //asset.Flags &= ~AssetFlags.AvatarBake; // this can cause issues on older grids
                m_scene.AssetService.Store(asset);
            }

            if (asset == null)
            {
                m_log.LogWarning(
                    "[AV FACTORY]: Baked texture id {0} not found for bake {1} for avatar {2} in {3} when trying to save permanently",
                    bakedTextureFace.TextureID, bakeType, sp.Name, m_scene.RegionInfo.RegionName);
            }
        }
        return true;
    }

    /// <summary>
    /// Queue up a request to send appearance.
    /// </summary>
    /// <remarks>
    /// Makes it possible to accumulate changes without sending out each one separately.
    /// </remarks>
    /// <param name="agentId"></param>
    public void QueueAppearanceSend(UUID agentid)
    {
//            m_log.LogDebug("[AVFACTORY]: Queue appearance send for {0}", agentid);

        // 10000 ticks per millisecond, 1000 milliseconds per second
        long timestamp = DateTime.Now.Ticks + Convert.ToInt64(m_sendtime * 1000 * 10000);
        m_sendqueue[agentid] = timestamp;
        m_updateTimer.Start();
    }

    public void QueueAppearanceSave(UUID agentid)
    {
        // A child presence's appearance is a copy of the root's, carried for drawing. It is not authoritative
        // and must never reach the avatar service - see the guard in SaveAppearance for what happened when it did.
        var queueing = m_scene?.GetScenePresence(agentid);
        if (queueing is not null && queueing.IsChildAgent)
        {
            m_log.LogDebug(
                "[AVFACTORY]: not queueing an appearance save for {AgentId} in {Region}: child presence, the root region owns this appearance",
                agentid, m_scene.Name);
            return;
        }

//            m_log.LogDebug("[AVFACTORY]: Queueing appearance save for {0}", agentid);

        // 10000 ticks per millisecond, 1000 milliseconds per second
        long timestamp = DateTime.Now.Ticks + Convert.ToInt64(m_savetime * 1000 * 10000);
        m_savequeue[agentid] = timestamp;
        m_updateTimer.Start();
    }

    // called on textures update
    public bool UpdateBakedTextureCache(IScenePresence sp, WearableCacheItem[] cacheItems)
    {
        if(cacheItems == null || cacheItems.Length == 0)
            return false;

        // npcs dont have baked cache
        if (((ScenePresence)sp).IsNPC)
            return true;

        // uploaded baked textures will be in assets local cache
        IAssetCache cache = m_scene.RequestModuleInterface<IAssetCache>();

        int validDirtyBakes = 0;
        int hits = 0;

        // our main cacheIDs mapper is p.Appearance.WearableCacheItems
        bool hadSkirt = false;

        WearableCacheItem[] wearableCache = sp.Appearance.WearableCacheItems;
        if (wearableCache == null)
            wearableCache = WearableCacheItem.GetDefaultCacheItem();
        else
        {
            hadSkirt = wearableCache[19].CacheId.IsNotZero(); // .TextureID.IsNotZero();
        }

        HashSet<uint> updatedFaces = new HashSet<uint>();
        List<UUID> missing = new List<UUID>();

        // Process received baked textures
        for (int i = 0; i < cacheItems.Length; i++)
        {
            var curCacheItem = cacheItems[i];
            uint idx = curCacheItem.TextureIndex;
            if (idx >= AvatarAppearance.TEXTURE_COUNT)
            {
                hits++;
                continue;
            }

            updatedFaces.Add(idx);

            var wcacheidx = wearableCache[idx];
            wcacheidx.TextureAsset = null; // just in case
            Primitive.TextureEntryFace face = sp.Appearance.Texture.FaceTextures[idx];

            if (face == null || face.TextureID.IsZero() || face.TextureID.Equals(AppearanceManager.DEFAULT_AVATAR_TEXTURE))
            {
                wcacheidx.CacheId = UUID.Zero;
                wcacheidx.TextureID = UUID.Zero;
                if (idx == 19)
                {
                    hits++;
                    if(hadSkirt)
                        validDirtyBakes++;
                }
                continue;
            }

            if (cache != null)
            {
                AssetBase asb = null;
                cache.Get(face.TextureID.ToString(), out asb);
                wcacheidx.TextureAsset = asb;
            }

            if (wcacheidx.TextureAsset != null)
            {
                if (wcacheidx.TextureID.NotEqual(face.TextureID) ||
                        wcacheidx.CacheId.NotEqual(curCacheItem.CacheId))
                    validDirtyBakes++;

                wcacheidx.TextureID = face.TextureID;
                wcacheidx.CacheId = curCacheItem.CacheId;
                hits++;
            }
            else
            {
                wcacheidx.CacheId = UUID.Zero;
                wcacheidx.TextureID = UUID.Zero;
                missing.Add(face.TextureID);
                continue;
            }
        }

        // this may be a current fs bug
        for (int i = AvatarAppearance.BAKES_COUNT_PV7; i < AvatarAppearance.BAKE_INDICES.Length; i++)
        {
            uint idx = AvatarAppearance.BAKE_INDICES[i];
            if(updatedFaces.Contains(idx))
                continue;

            sp.Appearance.Texture.FaceTextures[idx] = null;

            var wcacheidx = wearableCache[idx];
            wcacheidx.CacheId = UUID.Zero;
            wcacheidx.TextureID = UUID.Zero;
            wcacheidx.TextureAsset = null;
        }

        sp.Appearance.WearableCacheItems = wearableCache;

        if (missing.Count > 0)
        {
            foreach (UUID id in missing)
                sp.ControllingClient.SendRebakeAvatarTextures(id);
        }

        bool changed = false;
        if (validDirtyBakes > 0 && hits == cacheItems.Length)
        {
            // if we got a full set of baked textures save all in BakedTextureModule
            IBakedTextureModule m_BakedTextureModule = m_scene.RequestModuleInterface<IBakedTextureModule>();
            if (m_BakedTextureModule != null)
            {
                m_log.LogDebug("[UpdateBakedCache] Uploading to Bakes Server: cache hits: {0} changed entries: {1} rebakes {2}",
                    hits.ToString(), validDirtyBakes.ToString(), missing.Count);

                m_BakedTextureModule.Store(sp.UUID, wearableCache);
                changed = true;
            }
        }
        else
            m_log.LogDebug("[UpdateBakedCache] cache hits: {0} changed entries: {1} rebakes {2}",
                    hits.ToString(), validDirtyBakes.ToString(), missing.Count);

        for (int iter = 0; iter < AvatarAppearance.BAKE_INDICES.Length; iter++)
        {
            int j = AvatarAppearance.BAKE_INDICES[iter];
            sp.Appearance.WearableCacheItems[j].TextureAsset = null;
//                m_log.LogDebug("[UpdateBCache] {" + iter + "/" +
//                                    sp.Appearance.WearableCacheItems[j].TextureIndex + "}: c-" +
//                                    sp.Appearance.WearableCacheItems[j].CacheId + ", t-" +
//                                    sp.Appearance.WearableCacheItems[j].TextureID);
        }

        return changed;
    }

    // called when we get a new root avatar
    public bool ValidateBakedTextureCache(IScenePresence sp)
    {
        if (((ScenePresence)sp).IsNPC)
            return true;

        // For an agent the region bakes for, the bake faces are the baking module's, which bakes every such agent
        // that becomes a root agent here (reusing the bakes it stored). A Hypergrid visitor's viewer bakes it, so
        // the check below stays for it. What follows checks the bakes a viewer made itself, by the
        // cache ids it sends, and server bakes carry none: the "fs junk" rule below took every Bakes on Mesh face
        // (left arm, left leg, aux 1 to 3) off an avatar teleporting into a region it had been in before, and
        // counted the cache good, so nothing baked them back.
        if (m_scene.RequestModuleInterface<IServerSideBakingRegion>()?.BakesFor(sp.UUID) == true)
            return true;

        int hits = 0;

        IAssetCache cache = m_scene.RequestModuleInterface<IAssetCache>();
        if (cache == null)
            return false;



        IBakedTextureModule bakedModule = m_scene.RequestModuleInterface<IBakedTextureModule>();

        lock (m_setAppearanceLock)
        {
            WearableCacheItem[] wearableCache = sp.Appearance.WearableCacheItems;
            var spAppearanceTextureFaceTextures = sp.Appearance.Texture.FaceTextures;

            /*
            // big debug
            m_log.LogDebug("[AVFACTORY]: ValidateBakedTextureCache start for {0} {1}", sp.Name, sp.UUID);
            for (int iter = 0; iter < AvatarAppearance.BAKE_INDICES.Length; iter++)
            {
                int j = AvatarAppearance.BAKE_INDICES[iter];
                Primitive.TextureEntryFace face = spAppearanceTextureFaceTextures[j];
                if (wearableCache == null)
                {
                    if (face != null)
                        m_log.LogDebug("[ValidateBakedCache] {" + iter + "/" + j + " t- " + face.TextureID);
                    else
                        m_log.LogDebug("[ValidateBakedCache] {" + iter + "/" + j + " t- No texture");
                }
                else
                {
                    if (face != null)
                        m_log.LogDebug("[ValidateBakedCache] {" + iter + "/" + j + " ft- " + face.TextureID +
                               "}: cc-" +
                                wearableCache[j].CacheId + ", ct-" +
                                wearableCache[j].TextureID
                            );
                    else
                        m_log.LogDebug("[ValidateBakedCache] {" + iter + "/" + j + " t - No texture" +
                                "}: cc-" +
                                wearableCache[j].CacheId + ", ct-" +
                                wearableCache[j].TextureID
                            );
                }
            }
            */

            bool wearableCacheValid = false;
            if (wearableCache == null)
            {
                wearableCache = WearableCacheItem.GetDefaultCacheItem();
            }
            else
            {
                wearableCacheValid = true;
                Primitive.TextureEntryFace face;
                for (int i = 0; i < AvatarAppearance.BAKE_INDICES.Length; i++)
                {
                    int idx = AvatarAppearance.BAKE_INDICES[i];

                    face = spAppearanceTextureFaceTextures[idx];
                    var wcacheidx = wearableCache[idx];

                    if (face == null || face.TextureID.Equals(AppearanceManager.DEFAULT_AVATAR_TEXTURE))
                    {
                        wcacheidx.CacheId = UUID.Zero;
                        wcacheidx.TextureID = AppearanceManager.DEFAULT_AVATAR_TEXTURE;
                        hits++;
                        continue;
                    }

                    if(face.TextureID.IsNotZero())
                    {
                        // fs junk
                        if (i >= AvatarAppearance.BAKES_COUNT_PV7 && wcacheidx.CacheId.IsZero())
                        {
                            spAppearanceTextureFaceTextures[idx] = null;
                            wcacheidx.CacheId = UUID.Zero;
                            wcacheidx.TextureID = AppearanceManager.DEFAULT_AVATAR_TEXTURE;
                            hits++;
                            continue;
                        }
                        if (face.TextureID.Equals(wcacheidx.TextureID))
                        {
                            if (cache.Check(wcacheidx.TextureID.ToString()))
                            {
                                hits++;
                                continue;
                            }
                        }
                    }
                    wcacheidx.CacheId = UUID.Zero;
                    wcacheidx.TextureID = AppearanceManager.DEFAULT_AVATAR_TEXTURE;
                    wearableCacheValid = false;
                }
            }

            bool checkExternal = false;
            if (!wearableCacheValid)
                checkExternal = bakedModule != null;

            if (checkExternal)
            {
                WearableCacheItem[] bakedModuleCache = null;
                hits = 0;

                // m_log.LogDebug("[ValidateBakedCache] local cache invalid, checking bakedModule");
                try
                {
                    bakedModuleCache = bakedModule.Get(sp.UUID);
                }
                catch (Exception e)
                {
                    m_log.LogError(e.ToString());
                    bakedModuleCache = null;
                }

                if (bakedModuleCache != null)
                {
                    m_log.LogDebug("[ValidateBakedCache] got bakedModule " + bakedModuleCache.Length + " cached textures");

                    for (int i = 0; i < bakedModuleCache.Length; i++)
                    {
                        var bacachei = bakedModuleCache[i];
                        int j = (int)bacachei.TextureIndex;
                        if (j < AvatarAppearance.TEXTURE_COUNT && bacachei.TextureAsset != null)
                        {
                            var wcachej = wearableCache[j];
                            wcachej.TextureID = bacachei.TextureID;
                            wcachej.CacheId = bacachei.CacheId;
                            wcachej.TextureAsset = bacachei.TextureAsset;
                            bacachei.TextureAsset.Temporary = true;
                            bacachei.TextureAsset.Local = true;
                            //bakedModuleCache[i].TextureAsset.Flags = AssetFlags.AvatarBake;
                            cache.Cache(bacachei.TextureAsset);
                        }
                    }

                    // force the ones we got
                    for (int i = 0; i < AvatarAppearance.BAKE_INDICES.Length; i++)
                    {
                        int idx = AvatarAppearance.BAKE_INDICES[i];
                        var wcacheidx = wearableCache[idx];
                        var faceTextureidx = spAppearanceTextureFaceTextures[idx];
                        if (wcacheidx.TextureAsset == null)
                        {
                            if(idx == 19)
                            {
                                faceTextureidx = null;
                                hits++;
                            }
                            else if(faceTextureidx == null || faceTextureidx.TextureID.Equals(AppearanceManager.DEFAULT_AVATAR_TEXTURE))
                                hits++;
                            wcacheidx.TextureID = AppearanceManager.DEFAULT_AVATAR_TEXTURE;
                            wcacheidx.CacheId = UUID.Zero;
                            continue;
                        }

                        Primitive.TextureEntryFace face = sp.Appearance.Texture.GetFace((uint)idx);
                        face.TextureID = wcacheidx.TextureID;
                        hits++;
                        wcacheidx.TextureAsset = null;
                    }
                }
            }

            sp.Appearance.WearableCacheItems = wearableCache;
        }

        // debug
        // m_log.LogDebug("[ValidateBakedCache]: Completed texture check for {0} {1} with {2} hits", sp.Name, sp.UUID, hits);
        /*
        for (int iter = 0; iter < AvatarAppearance.BAKE_INDICES.Length; iter++)
        {
            int j = AvatarAppearance.BAKE_INDICES[iter];
            m_log.LogDebug("[ValidateBakedCache] {" + iter + "/" +
                                sp.Appearance.WearableCacheItems[j].TextureIndex + "}: c-" +
                                sp.Appearance.WearableCacheItems[j].CacheId + ", t-" +
                                sp.Appearance.WearableCacheItems[j].TextureID);
        }
        */
        return (hits >= AvatarAppearance.BAKE_INDICES.Length); // skirt is optional
    }

    public int RequestRebake(IScenePresence sp, bool missingTexturesOnly)
    {
        if (((ScenePresence)sp).IsNPC)
            return 0;

        int texturesRebaked = 0;
        IAssetCache cache = m_scene.RequestModuleInterface<IAssetCache>();

        for (int i = 0; i < AvatarAppearance.BAKE_INDICES.Length; i++)
        {
            int idx = AvatarAppearance.BAKE_INDICES[i];
            Primitive.TextureEntryFace face = sp.Appearance.Texture.FaceTextures[idx];

            // if there is no texture entry, skip it
            if (face == null)
                continue;

            if (face.TextureID.IsZero() || face.TextureID.Equals(AppearanceManager.DEFAULT_AVATAR_TEXTURE))
                continue;

            if (missingTexturesOnly)
            {
                if (cache != null &&  cache.Check(face.TextureID.ToString()))
                {
                    continue;
                }
                else
                {
                    m_log.LogDebug(
                        "[AVFACTORY]: Missing baked texture {0} ({1}) for {2}, requesting rebake.",
                        face.TextureID, idx, sp.Name);
                }
            }
            else
            {
                m_log.LogDebug(
                    "[AVFACTORY]: Requesting rebake of {0} ({1}) for {2}.",
                    face.TextureID, idx, sp.Name);
            }

            texturesRebaked++;
            sp.ControllingClient.SendRebakeAvatarTextures(face.TextureID);
        }

        return texturesRebaked;
    }

    #endregion

    #region AvatarFactoryModule private methods

    private Dictionary<BakeType, Primitive.TextureEntryFace> GetBakedTextureFaces(ScenePresence sp)
    {
        if (sp.IsChildAgent)
            return new Dictionary<BakeType, Primitive.TextureEntryFace>();

        Dictionary<BakeType, Primitive.TextureEntryFace> bakedTextures
            = new Dictionary<BakeType, Primitive.TextureEntryFace>();

        AvatarAppearance appearance = sp.Appearance;
        Primitive.TextureEntryFace[] faceTextures = appearance.Texture.FaceTextures;

        foreach (int i in Enum.GetValues(typeof(BakeType)))
        {
            BakeType bakeType = (BakeType)i;
            if (bakeType == BakeType.NumberOfEntries)
                break;

            if (bakeType == BakeType.Unknown)
                continue;

            //m_log.LogDebug(
            //    "[AVFACTORY]: NPC avatar {0} has texture id {1} : {2}",
            //     acd.AgentID, i, acd.Appearance.Texture.FaceTextures[i]);

            int ftIndex = (int)AppearanceManager.BakeTypeToAgentTextureIndex(bakeType);
            Primitive.TextureEntryFace texture = faceTextures[ftIndex];    // this will be null if there's no such baked texture
            bakedTextures[bakeType] = texture;
        }

        return bakedTextures;
    }

    private void HandleAppearanceUpdateTimer(object sender, EventArgs ea)
    {
        if(Monitor.TryEnter(m_updatesLock))
        {
            UUID id;
            long now = DateTime.Now.Ticks;

            foreach (KeyValuePair<UUID, long> kvp in m_sendqueue)
            {
                long sendTime = kvp.Value;
                if (sendTime > now)
                continue;

                id = kvp.Key;
                m_sendqueue.TryRemove(id, out sendTime);
                SendAppearance(id);
            }

            if(m_updatesbusy == 0)
            {
                m_updatesbusy = -1;
                List<UUID> saves = new List<UUID>(m_savequeue.Count);
                foreach (KeyValuePair<UUID, long> kvp in m_savequeue)
                {
                    long sendTime = kvp.Value;
                    if (sendTime > now)
                        continue;

                    id = kvp.Key;
                    m_savequeue.TryRemove(id, out sendTime);
                        saves.Add(id);
                }

                m_updatesbusy = 0;
                if (saves.Count > 0)
                {
                    ++m_updatesbusy;
                    WorkManager.RunInThreadPool(
                        delegate
                        {
                            SaveAppearance(saves);
                            saves = null;
                            --m_updatesbusy;
                        }, null, string.Format("SaveAppearance ({0})", m_scene.Name));
                }
            }

            if (m_savequeue.Count == 0 && m_sendqueue.Count == 0)
                m_updateTimer.Stop();

             Monitor.Exit(m_updatesLock);
        }
    }

    private void SaveAppearance(List<UUID> ids)
    {
//            m_log.LogDebug("[AVFACTORY]: Saving appearance for avatar {0}", agentid);

        foreach(UUID id in ids)
        {
            ScenePresence sp = m_scene.GetScenePresence(id);
            if(sp == null)
            {
                // The presence went away between queueing and firing, so the change can no longer be read and is
                // lost. FlushAppearanceSaveOnClose exists to make this unreachable on a normal close; if it is
                // ever reached again, something closes a presence by a path that does not raise OnRemovePresence,
                // and that must not be silent a second time.
                m_log.LogWarning(
                    "[AVFACTORY]: dropping queued appearance save for {AgentId}: no presence when the save fired. The change is lost.",
                    id);
                continue;
            }
            if (sp.IsChildAgent)
            {
                // The authoritative write barrier. Everything below resolves items against THIS region's
                // inventory view and then writes the result to the avatar service; on a child presence that is a
                // write about an avatar another region owns, made from a presence that is only a copy. On
                // 2026-09-05 a save that ran on a non-root presence resolved four body-part items it could not
                // see, and the stored record lost skin, hair, eyes and shirt (slots 1-4).
                m_log.LogDebug(
                    "[AVFACTORY]: skipping appearance save for {AgentId} in {Region}: child presence",
                    id, m_scene.Name);
                continue;
            }

            // This could take awhile since it needs to pull inventory
            // We need to do it at the point of save so that there is a sufficient delay for any upload of new body part/shape
            // assets and item asset id changes to complete.
            // I don't think we need to worry about doing this within m_setAppearanceLock since the queueing avoids
            // multiple save requests.

            SetAppearanceAssets(id, sp.Appearance);

            m_scene.AvatarService.SetAppearance(id, sp.Appearance);

            // The appearance is now applied AND persisted: SetAppearanceAssets has resolved every worn item to
            // its asset id, and the avatar service has the result. This is the only point in the region where
            // both are true, which is why server-side baking triggers off it rather than off the arrival of a
            // change (Design Brief §4.6). The event existed unused since before this fork; this call is what
            // raises it.
            m_scene.EventManager.TriggerAvatarAppearanceChanged(sp);
        }
    }

    /// <summary>
    /// For a given set of appearance items, check whether the items are valid and add their asset IDs to
    /// appearance data.
    /// </summary>
    /// <param name='userID'></param>
    /// <param name='appearance'></param>
    private void SetAppearanceAssets(UUID userID, AvatarAppearance appearance)
    {
        IInventoryService invService = m_scene.InventoryService;

        if (invService.GetRootFolder(userID) != null)
        {
            for (int i = 0; i < appearance.Wearables.Length; i++)
            {
                for (int j = 0; j < appearance.Wearables[i].Count; j++)
                {
                    if (appearance.Wearables[i][j].ItemID.IsZero())
                    {
                        m_log.LogWarning(
                            "[AVFACTORY]: Wearable item {0}:{1} for user {2} unexpectedly UUID.Zero.  Ignoring.",
                            i, j, userID);

                        continue;
                    }

                    // Ignore ruth's assets
                    if (i < AvatarWearable.DefaultWearables.Length)
                    {
                        if (appearance.Wearables[i][j].ItemID == AvatarWearable.DefaultWearables[i][0].ItemID)
                            continue;
                    }

                    InventoryItemBase baseItem = invService.GetItem(userID, appearance.Wearables[i][j].ItemID);

                    if (baseItem != null)
                    {
                        appearance.Wearables[i].Add(appearance.Wearables[i][j].ItemID, baseItem.AssetID);
                    }
                    else
                    {
                        // KEEP the slot. The message this replaced said "setting to default" and the code
                        // then did something worse than that - it removed the wearable outright, so the slot went
                        // empty, and because the very next statement in SaveAppearance persists the whole
                        // appearance (and AvatarService.SetAvatar deletes every row before rewriting,
                        // AvatarService.cs:93), the slot vanished from the stored record altogether. An item id
                        // this region cannot resolve is a statement about the inventory lookup, not about what
                        // the avatar is wearing: a stale viewer cache, an inventory service that answered late or
                        // not at all, or an item from another grid will all produce it, and in each case the
                        // wearable the agent already has is the better answer than none.
                        //
                        // This is the same failure the merge in Client_OnAvatarNowWearing fixes for a different
                        // input. There the viewer LISTED fewer
                        // slots than were worn and the unlisted ones were dropped; here the slot IS listed and
                        // the item behind it cannot be resolved. That fix merges instead of replacing; this keeps
                        // instead of removing. Both leave the last known good wearable in place.
                        //
                        // Inherited from upstream unchanged (OpenSim-NGC develop a68d59f232,
                        // AvatarFactoryModule.cs:871-878).
                        m_log.LogWarning(
                            "[AVFACTORY]: agent {AgentId} slot {Slot} ({SlotIndex}) names item {ItemId}, which this region cannot resolve; keeping the wearable already in the slot and leaving it out of this save's asset resolution",
                            userID, (WearableType)i, i, appearance.Wearables[i][j].ItemID);
                    }
                }
            }
        }
        else
        {
            m_log.LogWarning("[AVFACTORY]: user {0} has no inventory, appearance isn't going to work", userID);
        }

        //IInventoryService invService = m_scene.InventoryService;
        //bool resetwearable = false;
        //if (invService.GetRootFolder(userID) != null)
        //{
        //    for (int i = 0; i < AvatarWearable.MAX_WEARABLES; i++)
        //    {
        //        for (int j = 0; j < appearance.Wearables[i].Count; j++)
        //        {
        //            // Check if the default wearables are not set
        //            if (appearance.Wearables[i][j].ItemID.IsZero())
        //            {
        //                switch ((WearableType) i)
        //                {
        //                    case WearableType.Eyes:
        //                    case WearableType.Hair:
        //                    case WearableType.Shape:
        //                    case WearableType.Skin:
        //                    //case WearableType.Underpants:
        //                        TryAndRepairBrokenWearable((WearableType)i, invService, userID, appearance);
        //                        resetwearable = true;
        //                        m_log.LogWarning("[AVFACTORY]: UUID.Zero Wearables, passing fake values.");
        //                        resetwearable = true;
        //                        break;
        //
        //                }
        //                continue;
        //            }
        //
        //            // Ignore ruth's assets except for the body parts! missing body parts fail avatar appearance on V1
        //            if (appearance.Wearables[i][j].ItemID == AvatarWearable.DefaultWearables[i][0].ItemID)
        //            {
        //                switch ((WearableType)i)
        //                {
        //                    case WearableType.Eyes:
        //                    case WearableType.Hair:
        //                    case WearableType.Shape:
        //                    case WearableType.Skin:
        //                    //case WearableType.Underpants:
        //                        TryAndRepairBrokenWearable((WearableType)i, invService, userID, appearance);
        //
        //                        m_log.LogWarning("[AVFACTORY]: {0} Default Wearables, passing existing values.", (WearableType)i);
        //                        resetwearable = true;
        //                        break;
        //
        //                }
        //                continue;
        //            }
        //
        //            InventoryItemBase baseItem = new InventoryItemBase(appearance.Wearables[i][j].ItemID, userID);
        //            baseItem = invService.GetItem(baseItem);
        //
        //            if (baseItem != null)
        //            {
        //                appearance.Wearables[i].Add(appearance.Wearables[i][j].ItemID, baseItem.AssetID);
        //                int unmodifiedWearableIndexForClosure = i;
        //                m_scene.AssetService.Get(baseItem.AssetID.ToString(), this,
        //                                                          delegate(string x, object y, AssetBase z)
        //                                                          {
        //                                                              if (z == null)
        //                                                              {
        //                                                                  TryAndRepairBrokenWearable(
        //                                                                      (WearableType)unmodifiedWearableIndexForClosure, invService,
        //                                                                      userID, appearance);
        //                                                              }
        //                                                          });
        //            }
        //            else
        //            {
        //                m_log.LogError(
        //                    "[AVFACTORY]: Can't find inventory item {0} for {1}, setting to default",
        //                    appearance.Wearables[i][j].ItemID, (WearableType)i);
        //
        //                TryAndRepairBrokenWearable((WearableType)i, invService, userID, appearance);
        //                resetwearable = true;
        //
        //            }
        //        }
        //    }
        //
        //    // I don't know why we have to test for this again...  but the above switches do not capture these scenarios for some reason....
        //    if (appearance.Wearables[(int) WearableType.Eyes] == null)
        //    {
        //        m_log.LogWarning("[AVFACTORY]: {0} Eyes are Null, passing existing values.", (WearableType.Eyes));
        //
        //        TryAndRepairBrokenWearable(WearableType.Eyes, invService, userID, appearance);
        //        resetwearable = true;
        //    }
        //    else
        //    {
        //        if (appearance.Wearables[(int) WearableType.Eyes][0].ItemID == UUID.Zero)
        //        {
        //            m_log.LogWarning("[AVFACTORY]: Eyes are UUID.Zero are broken, {0} {1}",
        //                             appearance.Wearables[(int) WearableType.Eyes][0].ItemID,
        //                             appearance.Wearables[(int) WearableType.Eyes][0].AssetID);
        //            TryAndRepairBrokenWearable(WearableType.Eyes, invService, userID, appearance);
        //            resetwearable = true;
        //
        //        }
        //
        //    }
        //    // I don't know why we have to test for this again...  but the above switches do not capture these scenarios for some reason....
        //    if (appearance.Wearables[(int)WearableType.Shape] == null)
        //    {
        //        m_log.LogWarning("[AVFACTORY]: {0} shape is Null, passing existing values.", (WearableType.Shape));
        //
        //        TryAndRepairBrokenWearable(WearableType.Shape, invService, userID, appearance);
        //        resetwearable = true;
        //    }
        //    else
        //    {
        //        if (appearance.Wearables[(int)WearableType.Shape][0].ItemID == UUID.Zero)
        //        {
        //            m_log.LogWarning("[AVFACTORY]: Shape is UUID.Zero and broken, {0} {1}",
        //                             appearance.Wearables[(int)WearableType.Shape][0].ItemID,
        //                             appearance.Wearables[(int)WearableType.Shape][0].AssetID);
        //            TryAndRepairBrokenWearable(WearableType.Shape, invService, userID, appearance);
        //            resetwearable = true;
        //
        //        }
        //
        //    }
        //    // I don't know why we have to test for this again...  but the above switches do not capture these scenarios for some reason....
        //    if (appearance.Wearables[(int)WearableType.Hair] == null)
        //    {
        //        m_log.LogWarning("[AVFACTORY]: {0} Hair is Null, passing existing values.", (WearableType.Hair));
        //
        //        TryAndRepairBrokenWearable(WearableType.Hair, invService, userID, appearance);
        //        resetwearable = true;
        //    }
        //    else
        //    {
        //        if (appearance.Wearables[(int)WearableType.Hair][0].ItemID == UUID.Zero)
        //        {
        //            m_log.LogWarning("[AVFACTORY]: Hair is UUID.Zero and broken, {0} {1}",
        //                             appearance.Wearables[(int)WearableType.Hair][0].ItemID,
        //                             appearance.Wearables[(int)WearableType.Hair][0].AssetID);
        //            TryAndRepairBrokenWearable(WearableType.Hair, invService, userID, appearance);
        //            resetwearable = true;
        //
        //        }
        //
        //    }
        //    // I don't know why we have to test for this again...  but the above switches do not capture these scenarios for some reason....
        //    if (appearance.Wearables[(int)WearableType.Skin] == null)
        //    {
        //        m_log.LogWarning("[AVFACTORY]: {0} Skin is Null, passing existing values.", (WearableType.Skin));
        //
        //        TryAndRepairBrokenWearable(WearableType.Skin, invService, userID, appearance);
        //        resetwearable = true;
        //    }
        //    else
        //    {
        //        if (appearance.Wearables[(int)WearableType.Skin][0].ItemID == UUID.Zero)
        //        {
        //            m_log.LogWarning("[AVFACTORY]: Skin is UUID.Zero and broken, {0} {1}",
        //                             appearance.Wearables[(int)WearableType.Skin][0].ItemID,
        //                             appearance.Wearables[(int)WearableType.Skin][0].AssetID);
        //            TryAndRepairBrokenWearable(WearableType.Skin, invService, userID, appearance);
        //            resetwearable = true;
        //
        //        }
        //
        //    }
        //    if (resetwearable)
        //    {
        //        ScenePresence presence = null;
        //        if (m_scene.TryGetScenePresence(userID, out presence))
        //        {
        //            presence.ControllingClient.SendWearables(presence.Appearance.Wearables,
        //                                                     presence.Appearance.Serial++);
        //        }
        //    }
        //
        //}
        //else
        //{
        //    m_log.LogWarning("[AVFACTORY]: user {0} has no inventory, appearance isn't going to work", userID);
        //}
    }

    private void TryAndRepairBrokenWearable(WearableType type, IInventoryService invService, UUID userID,AvatarAppearance appearance)
    {
        UUID defaultwearable = GetDefaultItem(type);
        if (!defaultwearable.IsZero())
        {
            UUID newInvItem = UUID.Random();
            InventoryItemBase itembase = new InventoryItemBase(newInvItem, userID)
                        {
                            AssetID = defaultwearable,
                            AssetType = (int)FolderType.BodyPart,
                            CreatorId = userID.ToString(),
                            //InvType = (int)InventoryType.Wearable,
                            Description = "Failed Wearable Replacement",
                            Folder = invService.GetFolderForType(userID, FolderType.BodyPart).ID,
                            Flags = (uint) type, Name = Enum.GetName(typeof (WearableType), type),
                            BasePermissions = (uint) PermissionMask.Copy,
                            CurrentPermissions = (uint) PermissionMask.Copy,
                            EveryOnePermissions = (uint) PermissionMask.Copy,
                            GroupPermissions = (uint) PermissionMask.Copy,
                            NextPermissions = (uint) PermissionMask.Copy
                        };
            invService.AddItem(itembase);
            UUID LinkInvItem = UUID.Random();
            itembase = new InventoryItemBase(LinkInvItem, userID)
                        {
                            AssetID = newInvItem,
                            AssetType = (int)AssetType.Link,
                            CreatorId = userID.ToString(),
                            InvType = (int) InventoryType.Wearable,
                            Description = "Failed Wearable Replacement",
                            Folder = invService.GetFolderForType(userID, FolderType.CurrentOutfit).ID,
                            Flags = (uint) type,
                            Name = Enum.GetName(typeof (WearableType), type),
                            BasePermissions = (uint) PermissionMask.Copy,
                            CurrentPermissions = (uint) PermissionMask.Copy,
                            EveryOnePermissions = (uint) PermissionMask.Copy,
                            GroupPermissions = (uint) PermissionMask.Copy,
                            NextPermissions = (uint) PermissionMask.Copy
                        };
            invService.AddItem(itembase);
            appearance.Wearables[(int)type] = new AvatarWearable(newInvItem, GetDefaultItem(type));
            ScenePresence presence = null;
            if (m_scene.TryGetScenePresence(userID, out presence))
            {
                m_scene.SendInventoryUpdate(presence.ControllingClient,
                            invService.GetFolderForType(userID, FolderType.CurrentOutfit), false, true);
            }
        }
    }

    private UUID GetDefaultItem(WearableType wearable)
    {
        // These are ruth
        UUID ret = UUID.Zero;
        switch (wearable)
        {
            case WearableType.Eyes:
                ret = new UUID("4bb6fa4d-1cd2-498a-a84c-95c1a0e745a7");
                break;
            case WearableType.Hair:
                ret = new UUID("d342e6c0-b9d2-11dc-95ff-0800200c9a66");
                break;
            case WearableType.Pants:
                ret = new UUID("00000000-38f9-1111-024e-222222111120");
                break;
            case WearableType.Shape:
                ret = new UUID("66c41e39-38f9-f75a-024e-585989bfab73");
                break;
            case WearableType.Shirt:
                ret = new UUID("00000000-38f9-1111-024e-222222111110");
                break;
            case WearableType.Skin:
                ret = new UUID("77c41e39-38f9-f75a-024e-585989bbabbb");
                break;
            case WearableType.Undershirt:
                ret = new UUID("16499ebb-3208-ec27-2def-481881728f47");
                break;
            case WearableType.Underpants:
                ret = new UUID("4ac2e9c7-3671-d229-316a-67717730841d");
                break;
        }

        return ret;
    }
    #endregion

    #region Client Event Handlers
    /// <summary>
    /// Tell the client for this scene presence what items it should be wearing now
    /// </summary>
    /// <param name="client"></param>
    private void Client_OnRequestWearables(IClientAPI client)
    {
        Util.FireAndForget(delegate(object x)
        {
            Thread.Sleep(4000);

            // m_log.LogDebug("[AVFACTORY]: Client_OnRequestWearables called for {0} ({1})", client.Name, client.AgentId);
            ScenePresence sp = m_scene.GetScenePresence(client.AgentId);
            if (sp != null)
                client.SendWearables(sp.Appearance.Wearables, sp.Appearance.Serial);
            else
                m_log.LogWarning("[AVFACTORY]: Client_OnRequestWearables unable to find presence for {0}", client.AgentId);
        }, null, "AvatarFactoryModule.OnClientRequestWearables");
    }

    /// <summary>
    /// Set appearance data (texture asset IDs and slider settings) received from a client
    /// </summary>
    /// <param name="client"></param>
    /// <param name="texture"></param>
    /// <param name="visualParam"></param>
    private void Client_OnSetAppearance(IClientAPI client, Primitive.TextureEntry textureEntry, byte[] visualParams, Vector3 avSize, WearableCacheItem[] cacheItems)
    {
        // m_log.LogWarning("[AVFACTORY]: Client_OnSetAppearance called for {0} ({1})", client.Name, client.AgentId);
        ScenePresence sp = m_scene.GetScenePresence(client.AgentId);
        if (sp != null)
            SetAppearance(sp, textureEntry, visualParams, avSize, cacheItems);
        else
            m_log.LogWarning("[AVFACTORY]: Client_OnSetAppearance unable to find presence for {0}", client.AgentId);
    }

    /// <summary>
    /// Update what the avatar is wearing using an item from their inventory.
    /// </summary>
    /// <param name="client"></param>
    /// <param name="e"></param>
    private void Client_OnAvatarNowWearing(IClientAPI client, AvatarWearingArgs e)
    {
        // m_log.LogWarning("[AVFACTORY]: Client_OnAvatarNowWearing called for {0} ({1})", client.Name, client.AgentId);
        ScenePresence sp = m_scene.GetScenePresence(client.AgentId);
        if (sp == null)
        {
            m_log.LogWarning("[AVFACTORY]: Client_OnAvatarNowWearing unable to find presence for {0}", client.AgentId);
            return;
        }

        // Merge the viewer's list INTO the existing wearables instead of
        // starting from an empty set. Historically this built a fresh AvatarAppearance with
        // copyWearables=false and filled only the slots the viewer mentioned, so any partial
        // AgentIsNowWearing (incomplete inventory fetch, bot, gateway) silently deleted every
        // wearable it did not list, and the loss was persisted and self-reinforcing.
        //
        // Semantics preserved from the old code for slots the viewer DID mention: the slot is
        // replaced by exactly the listed items, and an ItemID of UUID.Zero contributes nothing
        // (AvatarWearable.Add ignores Zero), so "type X, item Zero" still means "clear slot X".
        // Only unlisted slots change behaviour: they now keep their current contents.
        AvatarWearable[] merged = MergeNowWearing(sp.Appearance.Wearables, e.NowWearing, out bool changed);

        if (!changed)
        {
            // m_log.LogDebug("[AVFACTORY]: AgentIsNowWearing for {0} matches stored wearables; nothing to persist", client.AgentId);
            return;
        }

        lock (m_setAppearanceLock)
        {
            // Update only those fields that we have changed. This is important because the viewer
            // often sends AvatarIsWearing and SetAppearance packets at once, and AvatarIsWearing
            // shouldn't overwrite the changes made in SetAppearance.
            sp.Appearance.Wearables = merged;
            // We don't need to send the appearance here since the "iswearing" will trigger a new set
            // of visual param and baked texture changes. When those complete, the new appearance will be sent
            QueueAppearanceSave(client.AgentId);
        }
    }

    /// <summary>
    /// Apply an AgentIsNowWearing list to an existing wearable set.
    /// </summary>
    /// <remarks>
    /// Pure function; neither argument is mutated. Rules:
    /// <list type="bullet">
    /// <item>A wearable type that appears in <paramref name="nowWearing"/> is replaced by exactly the
    /// listed items for that type (in order, capped by <see cref="AvatarWearable.Add"/>). Asset ids are
    /// carried over from <paramref name="existing"/> for items already known in that slot; new items get
    /// <see cref="UUID.Zero"/> and are resolved later on save, as before.</item>
    /// <item>A listed item with <see cref="UUID.Zero"/> as its id contributes nothing, so a type listed only
    /// with Zero ends up empty. This is the historical meaning of Zero ("not wearing this type").</item>
    /// <item>A wearable type that does not appear in <paramref name="nowWearing"/> keeps its current items.</item>
    /// </list>
    /// </remarks>
    /// <param name="existing">The agent's current wearables. May be null (treated as empty).</param>
    /// <param name="nowWearing">The viewer's list.</param>
    /// <param name="changed">True if the returned set differs from <paramref name="existing"/> in any item id.</param>
    /// <returns>A new array; safe to assign to <see cref="AvatarAppearance.Wearables"/>.</returns>
    public static AvatarWearable[] MergeNowWearing(
        AvatarWearable[] existing, IEnumerable<AvatarWearingArgs.Wearable> nowWearing, out bool changed)
    {
        existing ??= Array.Empty<AvatarWearable>();

        int length = existing.Length;
        var listedTypes = new HashSet<int>();
        foreach (AvatarWearingArgs.Wearable wear in nowWearing)
        {
            listedTypes.Add(wear.Type);
            if (wear.Type >= length)
                length = wear.Type + 1;
        }

        AvatarWearable[] merged = new AvatarWearable[length];
        for (int i = 0; i < length; i++)
        {
            merged[i] = new AvatarWearable();
            if (listedTypes.Contains(i))
                continue;

            // Unlisted slot: keep what the agent already has.
            if (i < existing.Length && existing[i] != null)
            {
                for (int j = 0; j < existing[i].Count; j++)
                    merged[i].Add(existing[i][j].ItemID, existing[i][j].AssetID);
            }
        }

        foreach (AvatarWearingArgs.Wearable wear in nowWearing)
        {
            // Listed slot: exactly the listed items. Add() ignores UUID.Zero, so a Zero entry clears.
            UUID assetID = UUID.Zero;
            if (wear.Type < existing.Length && existing[wear.Type] != null)
                assetID = existing[wear.Type].GetAsset(wear.ItemID);
            merged[wear.Type].Add(wear.ItemID, assetID);
        }

        changed = !SameItemIds(existing, merged);
        return merged;
    }

    private static bool SameItemIds(AvatarWearable[] a, AvatarWearable[] b)
    {
        int length = Math.Max(a.Length, b.Length);
        for (int i = 0; i < length; i++)
        {
            int ca = (i < a.Length && a[i] != null) ? a[i].Count : 0;
            int cb = (i < b.Length && b[i] != null) ? b[i].Count : 0;
            if (ca != cb)
                return false;
            for (int j = 0; j < ca; j++)
            {
                if (a[i][j].ItemID != b[i][j].ItemID)
                    return false;
            }
        }
        return true;
    }

/*
    /// <summary>
    /// Respond to the cached textures request from the client
    /// </summary>
    /// <param name="client"></param>
    /// <param name="serial"></param>
    /// <param name="cachedTextureRequest"></param>
    private void Client_OnCachedTextureRequest(IClientAPI client, int serial, List<CachedTextureRequestArg> cachedTextureRequest)
    {
        // m_log.LogWarning("[AVFACTORY]: Client_OnCachedTextureRequest called for {0} ({1})", client.Name, client.AgentId);
        ScenePresence sp = m_scene.GetScenePresence(client.AgentId);

        List<CachedTextureResponseArg> cachedTextureResponse = new List<CachedTextureResponseArg>();
        foreach (CachedTextureRequestArg request in cachedTextureRequest)
        {
            UUID texture = UUID.Zero;
            int index = request.BakedTextureIndex;

            if (m_reusetextures)
            {
                Primitive.TextureEntryFace face = sp.Appearance.Texture.FaceTextures[index];
                if (face != null)
                    texture = face.TextureID;
            }

            CachedTextureResponseArg response = new CachedTextureResponseArg();
            response.BakedTextureIndex = index;
            response.BakedTextureID = texture;
            response.HostName = null;

            cachedTextureResponse.Add(response);
        }
        client.SendCachedTextureResponse(sp, serial, cachedTextureResponse);
    }
*/

    #endregion

    public void WriteBakedTexturesReport(IScenePresence sp, ReportOutputAction outputAction)
    {
        outputAction("For {0} in {1}", sp.Name, m_scene.RegionInfo.RegionName);
        outputAction(BAKED_TEXTURES_REPORT_FORMAT, "Bake Type", "UUID");

        Dictionary<BakeType, Primitive.TextureEntryFace> bakedTextures = GetBakedTextureFaces(sp.UUID);

        foreach (BakeType bt in bakedTextures.Keys)
        {
            string rawTextureID;

            if (bakedTextures[bt] == null)
            {
                rawTextureID = "not set";
            }
            else
            {
                if(bakedTextures[bt].TextureID == AppearanceManager.DEFAULT_AVATAR_TEXTURE)
                    rawTextureID = "not set";
                else
                {
                    rawTextureID = bakedTextures[bt].TextureID.ToString();

                    if (m_scene.AssetService.Get(rawTextureID) == null)
                        rawTextureID += " (not found)";
                    else
                        rawTextureID += " (uploaded)";
                }
            }

            outputAction(BAKED_TEXTURES_REPORT_FORMAT, bt, rawTextureID);
        }

        bool bakedTextureValid = m_scene.AvatarFactory.ValidateBakedTextureCache(sp);
        outputAction("{0} baked appearance texture is {1}", sp.Name, bakedTextureValid ? "OK" : "incomplete");
    }

    public void SetPreferencesHoverZ(UUID agentId, float val)
    {
        ScenePresence sp = m_scene.GetScenePresence(agentId);
        if (sp == null || sp.IsDeleted || sp.IsNPC || sp.IsInTransit)
            return;
        float last = sp.Appearance.AvatarPreferencesHoverZ;
        if(val != last)
        {
            sp.Appearance.AvatarPreferencesHoverZ = val;
            //sp.SendAppearanceToAgentNF(sp);
            QueueAppearanceSend(agentId);
        }
    }
}
