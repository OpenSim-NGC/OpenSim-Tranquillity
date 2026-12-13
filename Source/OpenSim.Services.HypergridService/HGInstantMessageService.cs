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

using OpenSim.Framework;
using OpenSim.Services.Interfaces;
using OpenSim.Services.Connectors.InstantMessage;
using OpenSim.Services.Connectors.Hypergrid;
using GridRegion = OpenSim.Services.Interfaces.GridRegion;
using OpenSim.Server.Base;

using OpenMetaverse;
using Nini.Config;

using Microsoft.Extensions.Logging;

namespace OpenSim.Services.HypergridService;

/// <summary>
/// HG IM Service
/// </summary>
public class HGInstantMessageService : IInstantMessage
{
    private static readonly ILogger m_log = LoggerProvider.CreateLogger( MethodBase.GetCurrentMethod().DeclaringType);

    static bool m_Initialized = false;

    protected static IGridService m_GridService;
    protected static IPresenceService m_PresenceService;
    protected static IUserAgentService m_UserAgentService;
    protected static IOfflineIMService m_OfflineIMService;

    protected static IInstantMessageSimConnector m_IMSimConnector;
    protected static readonly ExpiringCacheOS<UUID, string> m_UserLocationMap = new ExpiringCacheOS<UUID, string>(10000);
    protected static readonly ExpiringCacheOS<UUID, string> m_RegionsCache = new ExpiringCacheOS<UUID, string>(60000);

    // Successful lookups are cached above; failures were cached nowhere, so every
    // message to an unlocatable HG user paid the full UserAgentService HTTP timeout
    // again. A group notice fans out one message per online member, each handled on
    // its own Robust worker thread, so a group holding several members on an
    // unreachable grid could hold the whole pool in 10-second waits - which is what
    // made presence and teleports stall grid-wide while notices were being sent.
    protected static readonly ExpiringCacheOS<UUID, bool> m_UserLocateFailed = new ExpiringCacheOS<UUID, bool>(10000);

    // Deliberately shorter than the 120s success TTL: a user whose home grid comes
    // back is worth re-probing sooner than one we have already reached.
    private const int LOCATE_FAIL_TTL = 60;

    // A hard ceiling on the number of threads the locate path may hold at once.
    // The negative cache above stops the SECOND message to an unreachable user from
    // paying anything, but one fan-out to a group holding many DISTINCT unreachable
    // members still pays once for each, all at the same time - so the cache alone
    // does not bound what a single notice can cost. Past this ceiling a lookup is
    // refused outright rather than queued: a queued locate still owns the Robust
    // worker thread that presence and teleport need, which is the whole complaint.
    private static int m_MaxConcurrentLocates = 8;
    private static SemaphoreSlim m_LocateGate = new SemaphoreSlim(8, 8);

    private static bool m_ForwardOfflineGroupMessages;
    private static bool m_InGatekeeper;
    private string m_messageKey;

    public HGInstantMessageService(IConfigSource config) : this(config, null)
    {
    }

    public HGInstantMessageService(IConfigSource config, IInstantMessageSimConnector imConnector)
    {
        if (imConnector != null)
            m_IMSimConnector = imConnector;

        if (!m_Initialized)
        {
            m_Initialized = true;

            IConfig serverConfig = config.Configs["HGInstantMessageService"];
            if (serverConfig == null)
                throw new Exception("No section HGInstantMessageService in config file");

            string gridService = serverConfig.GetString("GridService", string.Empty);
            if (string.IsNullOrEmpty(gridService))
                throw new Exception("[HG IM SERVICE]: GridService not set in [HGInstantMessageService]");
            string presenceService = serverConfig.GetString("PresenceService", string.Empty);
            if (string.IsNullOrEmpty(presenceService))
                throw new Exception("[HG IM SERVICE]: PresenceService not set in [HGInstantMessageService]");
            string userAgentService = serverConfig.GetString("UserAgentService", string.Empty);
            if (string.IsNullOrEmpty(userAgentService))
                m_log.LogWarning("[HG IM SERVICE]: UserAgentService not set in [HGInstantMessageService]");

            object[] args = [ config ];
            try
            {
                m_GridService = ServerUtils.LoadPlugin<IGridService>(gridService, args);
            }
            catch
            {
                throw new Exception("[HG IM SERVICE]: Unable to load GridService");
            }

            try
            {
                m_PresenceService = ServerUtils.LoadPlugin<IPresenceService>(presenceService, args);
            }
            catch
            {
                throw new Exception("[HG IM SERVICE]: Unable to load PresenceService");
            }

            try
            {
                m_UserAgentService = ServerUtils.LoadPlugin<IUserAgentService>(userAgentService, args);
            }
            catch
            {
                m_log.LogWarning("[HG IM SERVICE]: Unable to load UserAgentService");
            }

            m_InGatekeeper = serverConfig.GetBoolean("InGatekeeper", false);

            // Both of these exist to stop a group notice holding Robust worker threads
            // while a dead home grid times out. The timeout is this connector's, and
            // deliberately not the 10s the rest of its calls get: those are on login
            // and teleport paths, where a slow answer still beats no answer, and
            // locate_user from here is the only call made from a message fan-out.
            int locateTimeout = serverConfig.GetInt("LocateUserTimeout", 4000);
            if (locateTimeout > 0)
                UserAgentServiceConnector.LocateUserTimeoutMs = locateTimeout;

            int maxLocates = serverConfig.GetInt("MaxConcurrentLocates", 8);
            if (maxLocates > 0)
            {
                m_MaxConcurrentLocates = maxLocates;
                m_LocateGate = new SemaphoreSlim(maxLocates, maxLocates);
            }

            m_log.LogInformation(
                "[HG IM SERVICE]: locate_user timeout {0}ms, at most {1} lookups in flight",
                UserAgentServiceConnector.LocateUserTimeoutMs, m_MaxConcurrentLocates);

            IConfig cnf = config.Configs["Messaging"];
            if (cnf == null)
            {
                m_log.LogDebug("[HG IM SERVICE]: Starting (without [MEssaging])");
                return;
            }

            m_messageKey = cnf.GetString("MessageKey", string.Empty);
            m_ForwardOfflineGroupMessages = cnf.GetBoolean("ForwardOfflineGroupMessages", false);

            if (m_InGatekeeper)
            {
                m_log.LogDebug("[HG IM SERVICE]: Starting In Robust GateKeeper");

                string offlineIMService = cnf.GetString("OfflineIMService", string.Empty);
                if (offlineIMService != string.Empty)
                    m_OfflineIMService = ServerUtils.LoadPlugin<IOfflineIMService>(offlineIMService, args);
            }
            else
                m_log.LogDebug("[HG IM SERVICE]: Starting");
        }
    }

    public bool IncomingInstantMessage(GridInstantMessage im)
    {
        //m_log.LogDebug("[HG IM SERVICE]: Received message from {0} to {1}", im.fromAgentID, im.toAgentID);
        //UUID toAgentID = new UUID(im.toAgentID);

        bool success = false;
        if (m_IMSimConnector != null)
        {
            //m_log.LogDebug("[XXX] SendIMToRegion local im connector");
            success = m_IMSimConnector.SendInstantMessage(im);
        }
        else
        {
            success = TrySendInstantMessage(im, "", true, false);
        }

        // Only the gatekeeper keeps messages for offline residents. A message it has kept is
        // delivered as far as the sending grid is concerned, so the sender is not told the
        // resident is not logged in; one it could not keep is still answered as undelivered.
        if (!success && m_InGatekeeper)
            success = UndeliveredMessage(im);

        return success;
    }

    public bool OutgoingInstantMessage(GridInstantMessage im, string url, bool foreigner)
    {
        //m_log.LogDebug("[HG IM SERVICE]: Sending message from {0} to {1}@{2}", im.fromAgentID, im.toAgentID, url);
        return TrySendInstantMessage(im, url, true, foreigner);
    }

    protected bool TrySendInstantMessage(GridInstantMessage im, string foreignerkurl, bool firstTime, bool foreigner)
    {
        UUID toAgentID = new UUID(im.toAgentID);
        string url = null;

        // first try cache
        if (m_UserLocationMap.TryGetValue(toAgentID, out url))
        {
            if (ForwardIMToGrid(url, im, toAgentID))
                return true;
        }

        // try the provided url (for a foreigner)
        if(!string.IsNullOrEmpty(foreignerkurl))
        {
            if (ForwardIMToGrid(foreignerkurl, im, toAgentID))
                return true;
        }

        //try to find it in local grid
        PresenceInfo[] presences = m_PresenceService.GetAgents(new string[] { toAgentID.ToString() });
        if (presences != null && presences.Length > 0)
        {
            foreach (PresenceInfo p in presences)
            {
                if (!p.RegionID.IsZero())
                {
                    //m_log.LogDebug("[XXX]: Found presence in {0}", p.RegionID);
                    // stupid service does not cache region, even in region code
                    if(m_RegionsCache.TryGetValue(p.RegionID, out url))
                        break;

                    GridRegion reginfo = m_GridService.GetRegionByUUID(UUID.Zero, p.RegionID);
                    if (reginfo != null)
                    {
                        url = reginfo.ServerURI;
                        m_RegionsCache.AddOrUpdate(p.RegionID, url, 300);
                        break;
                    }
                }
            }
        }

        if (string.IsNullOrEmpty(url) && !foreigner && m_UserAgentService != null)
        {
            // Let's check with the UAS if the user is elsewhere in HG
            if (m_UserLocateFailed.ContainsKey(toAgentID))
            {
                // Recent attempt already failed. Returning now costs nothing; calling
                // again would block this thread for the UAS timeout to learn the same
                // thing, and that cost is what takes the grid down under a notice fan-out.
                m_log.LogDebug(
                    "[HG IM SERVICE]: Skipping LocateUser for {0}, a recent attempt failed", toAgentID);
            }
            else if (!m_LocateGate.Wait(0))
            {
                // Refused, not queued: there are already m_MaxConcurrentLocates lookups in
                // flight, and waiting behind them would hold this thread for exactly the
                // reason the ceiling exists. The message is returned as undeliverable, the
                // same as an unlocated user, so the caller stores it offline where it can.
                // Not entered in the negative cache - the destination was never asked, so
                // nothing was learned about it.
                LogRefusedLocate(toAgentID);
            }
            else
            {
                m_log.LogDebug("[HG IM SERVICE]: User is not present. Checking location with User Agent service");
                try
                {
                    url = m_UserAgentService.LocateUser(toAgentID);
                }
                catch (Exception e)
                {
                    // One line and no stack trace: under a fan-out this fires once per
                    // unreachable member and the stack is identical every time, so the
                    // trace buys nothing and buries the rest of the log.
                    m_log.LogWarning("[HG IM SERVICE]: LocateUser for {0} failed: {1}", toAgentID, e.Message);
                    url = string.Empty;
                }
                finally
                {
                    m_LocateGate.Release();
                }

                // An empty answer is as expensive to obtain as a thrown one, so both count.
                if (string.IsNullOrEmpty(url))
                    m_UserLocateFailed.AddOrUpdate(toAgentID, true, LOCATE_FAIL_TTL);
            }
        }

        if (string.IsNullOrEmpty(url))
        {
            m_log.LogDebug("[HG IM SERVICE]: Unable to locate user {0}", toAgentID);
            return false;
        }

        // check if we've tried this before..
        if (!string.IsNullOrEmpty(foreignerkurl) && url.Equals(foreignerkurl, StringComparison.InvariantCultureIgnoreCase))
        {
            // m_log.LogError("[GRID INSTANT MESSAGE]: Unable to deliver an instant message");
            m_log.LogDebug("[HG IM SERVICE]: Unable to send to user {0}, at {1}", toAgentID, foreignerkurl);
            return false;
        }

        // ok, the user is around somewhere. Let's send back the reply with "success"
        // even though the IM may still fail. Just don't keep the caller waiting for
        // the entire time we're trying to deliver the IM
        return ForwardIMToGrid(url, im, toAgentID);
    }

    // A large group notice can be refused hundreds of times in a second, so the warning is
    // rate limited: the first refusal in a window is logged with the recipient, and the
    // next line after the window closes reports how many more were refused meanwhile.
    private const long REFUSAL_LOG_INTERVAL_MS = 30000;
    private static long m_NextRefusalLog;
    private static int m_RefusedSinceLog;

    private static void LogRefusedLocate(UUID toAgentID)
    {
        long now = Environment.TickCount64;
        long due = Interlocked.Read(ref m_NextRefusalLog);
        if (now < due || Interlocked.CompareExchange(ref m_NextRefusalLog, now + REFUSAL_LOG_INTERVAL_MS, due) != due)
        {
            Interlocked.Increment(ref m_RefusedSinceLog);
            return;
        }

        int earlier = Interlocked.Exchange(ref m_RefusedSinceLog, 0);
        m_log.LogWarning(
            "[HG IM SERVICE]: Refusing to locate {0}: {1} lookups already in flight; returned as undeliverable ({2} more refused in the last {3}s)",
            toAgentID, m_MaxConcurrentLocates, earlier, REFUSAL_LOG_INTERVAL_MS / 1000);
    }

    bool ForwardIMToGrid(string url, GridInstantMessage im, UUID toAgentID)
    {
        if (InstantMessageServiceConnector.SendInstantMessage(url, im, m_messageKey))
        {
            // IM delivery successful, so store the Agent's location in our local cache.
            m_UserLocationMap.AddOrUpdate(toAgentID, url, 120);
            // Reached them, so drop any standing penalty rather than make them wait it out.
            m_UserLocateFailed.Remove(toAgentID);
            return true;
        }
        else
            m_UserLocationMap.Remove(toAgentID);

        return false;
    }

    private bool UndeliveredMessage(GridInstantMessage im)
    {
        if (m_OfflineIMService == null)
            return false;

        if (m_ForwardOfflineGroupMessages)
        {
            switch (im.dialog)
            {
                case (byte)InstantMessageDialog.MessageFromObject:
                case (byte)InstantMessageDialog.MessageFromAgent:
                case (byte)InstantMessageDialog.GroupNotice:
                case (byte)InstantMessageDialog.GroupInvitation:
                case (byte)InstantMessageDialog.InventoryOffered:
                    break;
                default:
                    return false;
            }
        }
        else
        {
            switch (im.dialog)
            {
                case (byte)InstantMessageDialog.MessageFromObject:
                case (byte)InstantMessageDialog.MessageFromAgent:
                case (byte)InstantMessageDialog.InventoryOffered:
                    break;
                default:
                    return false;
            }
        }

        //m_log.LogDebug("[HG IM SERVICE]: Message saved");
        return m_OfflineIMService.StoreMessage(im, out string reason);
    }
}
