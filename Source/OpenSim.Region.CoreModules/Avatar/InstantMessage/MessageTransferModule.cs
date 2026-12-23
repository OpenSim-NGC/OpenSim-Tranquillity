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
using System.Collections;
using System.Net;
using System.Reflection;
using Nini.Config;
using Nwc.XmlRpc;
using OpenMetaverse;
using OpenSim.Framework;
using OpenSim.Framework.Servers;
using OpenSim.Server.Handlers.Base;
using OpenSim.Region.Framework.Interfaces;
using OpenSim.Region.Framework.Scenes;
using GridRegion = OpenSim.Services.Interfaces.GridRegion;
using PresenceInfo = OpenSim.Services.Interfaces.PresenceInfo;
using OpenSim.Services.Interfaces;

using Microsoft.Extensions.Logging;

namespace OpenSim.Region.CoreModules.Avatar.InstantMessage;

public class MessageTransferModule : ISharedRegionModule, IMessageTransferModule
{
    private static readonly ILogger m_log = LoggerProvider.CreateLogger(MethodBase.GetCurrentMethod().DeclaringType);

    private bool m_Enabled = false;
    protected string m_MessageKey = string.Empty;
    protected List<Scene> m_Scenes = new List<Scene>();
    protected Dictionary<UUID, UUID> m_UserRegionMap = new();
    private ControlPlaneAccess m_ControlPlaneAccess;

    public event UndeliveredMessage OnUndeliveredMessage;

    /// <summary>
    /// How many messages to other regions may be inside the send path at once. A message holds one slot for the
    /// whole path: the presence and grid lookups, the wait for the far region's answer, and a retry through a fresh
    /// lookup. The number matches the default limit of open connections to one server. A message that has no slot
    /// yet waits without holding a thread and without its timeout running.
    /// </summary>
    protected virtual int MaxSendsInFlight => 32;
    private SemaphoreSlim m_sendSlots;
    private readonly object m_sendSlotsLock = new();

    private SemaphoreSlim SendSlots
    {
        get
        {
            lock (m_sendSlotsLock)
                return m_sendSlots ??= new SemaphoreSlim(MaxSendsInFlight, MaxSendsInFlight);
        }
    }

    // For each agent with a message on its way to another region: the end of the newest one. The next message to
    // that agent starts when it completes. The entry goes when the newest message is done.
    private readonly Dictionary<UUID, Task> m_lastSendTo = new();

    /// <summary>
    /// How many agents have a message to another region that is being sent or waiting to be sent.
    /// </summary>
    protected int AgentsWithSendsPending
    {
        get
        {
            lock (m_lastSendTo)
                return m_lastSendTo.Count;
        }
    }

    private IPresenceService m_PresenceService;
    protected virtual IPresenceService PresenceService
    {
        get
        {
            m_PresenceService ??= m_Scenes[0].RequestModuleInterface<IPresenceService>();
            return m_PresenceService;
        }
    }

    public virtual void Initialise(IConfigSource config)
    {
        m_ControlPlaneAccess = new ControlPlaneAccess(config);

        IConfig cnf = config.Configs["Messaging"];
        if (cnf != null)
        {
            if (cnf.GetString("MessageTransferModule", "MessageTransferModule") != "MessageTransferModule")
            {
                return;
            }

            m_MessageKey = cnf.GetString("MessageKey", string.Empty);
        }
        m_log.LogDebug("[MESSAGE TRANSFER]: Module enabled");
        m_Enabled = true;
    }

    public virtual void AddRegion(Scene scene)
    {
        if (!m_Enabled)
            return;

        lock (m_Scenes)
        {
            m_log.LogDebug("[MESSAGE TRANSFER]: Message transfer module active");
            scene.RegisterModuleInterface<IMessageTransferModule>(this);
            m_Scenes.Add(scene);
        }
    }

    public virtual void PostInitialise()
    {
        if (!m_Enabled)
            return;

        MainServer.Instance.DefaultServer.AddXmlRPCHandler("grid_instant_message", processXMLRPCGridInstantMessage);
    }

    public virtual void RegionLoaded(Scene scene)
    {
    }

    public virtual void RemoveRegion(Scene scene)
    {
        if (!m_Enabled)
            return;

        lock (m_Scenes)
        {
            m_Scenes.Remove(scene);
        }
    }

    public virtual void Close()
    {
    }

    public virtual string Name
    {
        get { return "MessageTransferModule"; }
    }

    public virtual Type ReplaceableInterface
    {
        get { return null; }
    }

    public virtual void SendInstantMessage(GridInstantMessage im, MessageResultNotification result, bool ToRootOnly = false)
    {
        UUID toAgentID = new UUID(im.toAgentID);
        if (toAgentID.IsZero())
            return;

        // The recipient has muted (blocked) the sender: drop the message, store no offline copy, tell no one.
        if (InstantMessageMuteCheck.IsMutedByRecipient(m_Scenes, im))
        {
            result(true);
            return;
        }

        IClientAPI childClient = null;
        bool rootLeaving = false;
        // Try root avatar first
        foreach (Scene scene in m_Scenes)
        {
            //m_log.LogDebug(
            //    "[HG INSTANT MESSAGE]: Looking for root agent {0} in {1}",
            //     toAgentID.ToString(), scene.RegionInfo.RegionName);
            ScenePresence sp = scene.GetScenePresence(toAgentID);
            if (sp != null && !sp.IsDeleted)
            {
                // the client checked is the one used: a close on another thread clears sp.ControllingClient
                if (!CanReceiveMessages(sp, out IClientAPI client))
                    rootLeaving |= !sp.IsChildAgent;
                else if (sp.IsChildAgent)
                    childClient = client;
                else
                {
                    // m_log.LogDebug("[HG INSTANT MESSAGE]: Delivering IM to root agent {0} {1}", sp.Name, toAgentID);
                    client.SendInstantMessage(im);
                    result(true);
                    return;
                }
            }
        }
        // A viewer that is logging out takes its child agents with it: don't hand the message to one of them.
        if (!ToRootOnly && childClient != null && !rootLeaving)
        {
            // m_log.LogDebug("[HG INSTANT MESSAGE]: Delivering IM to child agent {0} {1}", sp.Name, toAgentID);
            childClient.SendInstantMessage(im);
            result(true);
            return;
        }
        //m_log.LogDebug("[INSTANT MESSAGE]: Delivering IM to {0} via XMLRPC", im.toAgentID);

        SendGridInstantMessageViaXMLRPC(im, result);
    }

    /// <summary>
    /// Whether a message handed to this presence's client can still reach the viewer.
    /// </summary>
    /// <remarks>
    /// A presence stays in the scene for a second or more after its client starts to close: the viewer asked to
    /// log out, or its connection timed out. A message handed to that client is lost, and, counted as delivered, is
    /// never stored offline. Such a presence is treated as not here, so the message goes on to the grid lookup and,
    /// failing that, to the undelivered (offline) path.
    /// </remarks>
    internal static bool CanReceiveMessages(ScenePresence sp)
    {
        return CanReceiveMessages(sp, out _);
    }

    /// <summary>
    /// As <see cref="CanReceiveMessages(ScenePresence)"/>, and gives the client that was checked. Send to that client,
    /// not to sp.ControllingClient read again: a close on another thread clears it.
    /// </summary>
    internal static bool CanReceiveMessages(ScenePresence sp, out IClientAPI client)
    {
        client = null;
        if (sp is null || sp.IsDeleted)
            return false;
        IClientAPI c = sp.ControllingClient;
        if (c is null || !c.IsActive || c.IsLoggingOut)
            return false;
        client = c;
        return true;
    }

    public virtual void HandleUndeliverableMessage(GridInstantMessage im, MessageResultNotification result)
    {
        UndeliveredMessage handlerUndeliveredMessage = OnUndeliveredMessage;

        // If this event has handlers, then an IM from an agent will be
        // considered delivered. This will suppress the error message.
        //
        if (handlerUndeliveredMessage != null)
        {
            handlerUndeliveredMessage(im);
            if (im.dialog == (byte)InstantMessageDialog.MessageFromAgent)
                result(true);
            else
                result(false);
            return;
        }

        //m_log.LogDebug("[INSTANT MESSAGE]: Undeliverable");
        result(false);
    }

    /// <summary>
    /// Process a XMLRPC Grid Instant Message
    /// </summary>
    /// <param name="request">XMLRPC parameters
    /// </param>
    /// <returns>Nothing much</returns>
    protected virtual XmlRpcResponse processXMLRPCGridInstantMessage(XmlRpcRequest request, IPEndPoint remoteClient)
    {
        bool successful = false;

        // TODO: For now, as IMs seem to be a bit unreliable on OSGrid, catch all exception that
        // happen here and aren't caught and log them.
        try
        {
            // various rational defaults
            UUID fromAgentID = UUID.Zero;
            UUID toAgentID = UUID.Zero;
            UUID imSessionID = UUID.Zero;
            uint timestamp = 0;
            string fromAgentName = "";
            string message = "";
            byte dialog = (byte)0;
            bool fromGroup = false;
            byte offline = (byte)0;
            uint ParentEstateID=0;
            Vector3 Position = Vector3.Zero;
            UUID RegionID = UUID.Zero ;
            byte[] binaryBucket = Array.Empty<byte>();

            float pos_x = 0;
            float pos_y = 0;
            float pos_z = 0;
            //m_log.LogInformation("Processing IM");

            Hashtable requestData = (Hashtable)request.Params[0];
            // Check if it's got all the data
            if (requestData.ContainsKey("from_agent_id")
                    && requestData.ContainsKey("to_agent_id") && requestData.ContainsKey("im_session_id")
                    && requestData.ContainsKey("timestamp") && requestData.ContainsKey("from_agent_name")
                    && requestData.ContainsKey("message") && requestData.ContainsKey("dialog")
                    && requestData.ContainsKey("from_group")
                    && requestData.ContainsKey("offline") && requestData.ContainsKey("parent_estate_id")
                    && requestData.ContainsKey("position_x") && requestData.ContainsKey("position_y")
                    && requestData.ContainsKey("position_z") && requestData.ContainsKey("region_id")
                    && requestData.ContainsKey("binary_bucket"))
            {
                if (m_MessageKey != String.Empty)
                {
                    XmlRpcResponse error_resp = new XmlRpcResponse();
                    Hashtable error_respdata = new Hashtable();
                    error_respdata["success"] = "FALSE";
                    error_resp.Value = error_respdata;

                    if (!requestData.Contains("message_key"))
                        return error_resp;
                    if (m_MessageKey != (string)requestData["message_key"])
                        return error_resp;
                }

                // Do the easy way of validating the UUIDs
                UUID.TryParse((string)requestData["from_agent_id"], out fromAgentID);
                UUID.TryParse((string)requestData["to_agent_id"], out toAgentID);
                UUID.TryParse((string)requestData["im_session_id"], out imSessionID);
                UUID.TryParse((string)requestData["region_id"], out RegionID);

                try
                {
                    timestamp = (uint)Convert.ToInt32((string)requestData["timestamp"]);
                }
                catch (ArgumentException)
                {
                }
                catch (FormatException)
                {
                }
                catch (OverflowException)
                {
                }

                fromAgentName = (string)requestData["from_agent_name"];
                message = (string)requestData["message"];
                if (message == null)
                    message = string.Empty;

                // Bytes don't transfer well over XMLRPC, so, we Base64 Encode them.
                string requestData1 = (string)requestData["dialog"];
                if (string.IsNullOrEmpty(requestData1))
                {
                    dialog = 0;
                }
                else
                {
                    byte[] dialogdata = Convert.FromBase64String(requestData1);
                    dialog = dialogdata[0];
                }

                if (!m_ControlPlaneAccess.AuthorizePrivilegedInstantMessage(dialog, remoteClient))
                    return FailureResponse();

                if ((string)requestData["from_group"] == "TRUE")
                    fromGroup = true;

                string requestData2 = (string)requestData["offline"];
                if (String.IsNullOrEmpty(requestData2))
                {
                    offline = 0;
                }
                else
                {
                    byte[] offlinedata = Convert.FromBase64String(requestData2);
                    offline = offlinedata[0];
                }

                try
                {
                    ParentEstateID = (uint)Convert.ToInt32((string)requestData["parent_estate_id"]);
                }
                catch (ArgumentException)
                {
                }
                catch (FormatException)
                {
                }
                catch (OverflowException)
                {
                }

                try
                {
                    pos_x = (uint)Convert.ToInt32((string)requestData["position_x"]);
                }
                catch (ArgumentException)
                {
                }
                catch (FormatException)
                {
                }
                catch (OverflowException)
                {
                }
                try
                {
                    pos_y = (uint)Convert.ToInt32((string)requestData["position_y"]);
                }
                catch (ArgumentException)
                {
                }
                catch (FormatException)
                {
                }
                catch (OverflowException)
                {
                }
                try
                {
                    pos_z = (uint)Convert.ToInt32((string)requestData["position_z"]);
                }
                catch (ArgumentException)
                {
                }
                catch (FormatException)
                {
                }
                catch (OverflowException)
                {
                }

                Position = new Vector3(pos_x, pos_y, pos_z);

                string requestData3 = (string)requestData["binary_bucket"];
                if (string.IsNullOrEmpty(requestData3))
                {
                    binaryBucket = Array.Empty<byte>();
                }
                else
                {
                    binaryBucket = Convert.FromBase64String(requestData3);
                }

                // Create a New GridInstantMessageObject the the data
                GridInstantMessage gim = new GridInstantMessage();
                gim.fromAgentID = fromAgentID.Guid;
                gim.fromAgentName = fromAgentName;
                gim.fromGroup = fromGroup;
                gim.imSessionID = imSessionID.Guid;
                gim.RegionID = RegionID.Guid;
                gim.timestamp = timestamp;
                gim.toAgentID = toAgentID.Guid;
                gim.message = message;
                gim.dialog = dialog;
                gim.offline = offline;
                gim.ParentEstateID = ParentEstateID;
                gim.Position = Position;
                gim.binaryBucket = binaryBucket;

                // Trigger the Instant message in the scene.
                foreach (Scene scene in m_Scenes)
                {
                    ScenePresence sp = scene.GetScenePresence(toAgentID);
                    if (sp != null && !sp.IsChildAgent && CanReceiveMessages(sp))
                    {
                        scene.EventManager.TriggerIncomingInstantMessage(gim);
                        successful = true;
                    }
                }
                if (!successful)
                {
                    // If the message can't be delivered to an agent, it
                    // is likely to be a group IM. On a group IM, the
                    // imSessionID = toAgentID = group id. Raise the
                    // unhandled IM event to give the groups module
                    // a chance to pick it up. We raise that in a random
                    // scene, since the groups module is shared.
                    //
                    m_Scenes[0].EventManager.TriggerUnhandledInstantMessage(gim);
                }
            }
        }
        catch (Exception e)
        {
            m_log.LogError(e, "[INSTANT MESSAGE]: Caught unexpected exception:");
            successful = false;
        }

        //Send response back to region calling if it was successful
        // calling region uses this to know when to look up a user's location again.
        return InstantMessageResponse(successful);
    }

    private static XmlRpcResponse FailureResponse()
    {
        return InstantMessageResponse(false);
    }

    private static XmlRpcResponse InstantMessageResponse(bool successful)
    {
        XmlRpcResponse resp = new XmlRpcResponse();
        Hashtable respdata = new Hashtable();
        respdata["success"] = successful ? "TRUE" : "FALSE";
        resp.Value = respdata;
        return resp;
    }

    private void SendGridInstantMessageViaXMLRPC(GridInstantMessage im, MessageResultNotification result)
    {
        UUID toAgentID = new UUID(im.toAgentID);
        TaskCompletionSource done = new(TaskCreationOptions.RunContinuationsAsynchronously);
        Task previous;
        lock (m_lastSendTo)
        {
            previous = m_lastSendTo.GetValueOrDefault(toAgentID, Task.CompletedTask);
            m_lastSendTo[toAgentID] = done.Task;
        }
        _ = SendInTurnAsync(previous, done, toAgentID, im, result);
    }

    /// <summary>
    /// Sends a message once the earlier one to the same agent is done, so that two messages to one agent cannot
    /// overtake each other. Messages to different agents do not wait for each other. The result callback is called
    /// once, also when the send throws, and <paramref name="done"/> is completed however the send ends.
    /// </summary>
    private async Task SendInTurnAsync(Task previous, TaskCompletionSource done, UUID toAgentID,
        GridInstantMessage im, MessageResultNotification result)
    {
        bool answered = false;
        void Answer(bool success)
        {
            if (answered)
                return;
            answered = true;
            result(success);
        }

        try
        {
            // never faults: it is only ever completed, below
            await previous.ConfigureAwait(false);
            try
            {
                await SendInSlotAsync(im, Answer).ConfigureAwait(false);
            }
            catch (Exception e)
            {
                m_log.LogError("[SendGridInstantMessageViaXMLRPC]: exception " + e.Message);
                Answer(false);
            }
        }
        catch (Exception e)
        {
            m_log.LogError("[SendGridInstantMessageViaXMLRPC]: exception in the result callback " + e.Message);
        }
        finally
        {
            lock (m_lastSendTo)
            {
                if (m_lastSendTo.TryGetValue(toAgentID, out Task newest) && newest == done.Task)
                    m_lastSendTo.Remove(toAgentID);
            }
            done.SetResult();
        }
    }

    /// <summary>
    /// Takes a slot, runs the whole send in it and gives the slot back. The presence and grid lookups at the start
    /// can wait on another service, so the send runs on the thread pool, not on the caller's thread. Waiting for a
    /// slot holds no thread.
    /// </summary>
    private async Task SendInSlotAsync(GridInstantMessage im, MessageResultNotification result)
    {
        await SendSlots.WaitAsync().ConfigureAwait(false);
        try
        {
            await Task.Run(() => SendGridInstantMessageViaXMLRPCAsync(im, result, new HashSet<UUID>())).ConfigureAwait(false);
        }
        finally
        {
            SendSlots.Release();
        }
    }

    /// <summary>
    /// Internal SendGridInstantMessage over XMLRPC method.
    /// </summary>

    /// <param name="triedRegions">
    /// The regions this message has been sent to. Pass an empty set the first time. The method calls itself after a
    /// failed send, and ends as undeliverable when the lookup gives a region that is already in the set.
    /// </param>
    private async Task SendGridInstantMessageViaXMLRPCAsync(GridInstantMessage im, MessageResultNotification result, HashSet<UUID> triedRegions)
    {
        UUID toAgentID = new UUID(im.toAgentID);
        PresenceInfo upd = null;

        lock (m_UserRegionMap)
        {
            if (m_UserRegionMap.TryGetValue(toAgentID, out UUID cachedRegion) && !triedRegions.Contains(cachedRegion))
                upd = new PresenceInfo { RegionID = cachedRegion };
        }

        // Are we needing to look-up an agent?
        if (upd == null)
        {
            // Non-cached user agent lookup.
            PresenceInfo[] presences;
            try
            {
                presences = PresenceService.GetAgents(new string[] { toAgentID.ToString() });
            }
            catch (Exception e)
            {
                m_log.LogWarning("[GRID INSTANT MESSAGE]: Presence lookup for {0} failed: {1}", toAgentID, e.Message);
                HandleUndeliverableMessage(im, result);
                return;
            }
            if (presences != null && presences.Length > 0)
            {
                foreach (PresenceInfo p in presences)
                {
                    if (!p.RegionID.IsZero())
                    {
                        upd = p;
                        break;
                    }
                }
            }

            if (upd == null || triedRegions.Contains(upd.RegionID))
            {
                // m_log.LogError("[GRID INSTANT MESSAGE]: Unable to deliver an instant message");
                HandleUndeliverableMessage(im, result);
                return;
            }
        }

        triedRegions.Add(upd.RegionID);

        GridRegion reginfo;
        try
        {
            reginfo = FindRegion(upd.RegionID);
        }
        catch (Exception e)
        {
            m_log.LogWarning("[GRID INSTANT MESSAGE]: Lookup of region {0} failed: {1}", upd.RegionID, e.Message);
            HandleUndeliverableMessage(im, result);
            return;
        }
        if (reginfo == null)
        {
            m_log.LogWarning("[GRID INSTANT MESSAGE]: Unable to find region {0}", upd.RegionID);
            ForgetRegion(toAgentID, upd.RegionID);
            HandleUndeliverableMessage(im, result);
            return;
        }

        Hashtable msgdata = ConvertGridInstantMessageToXMLRPC(im);
        // Not actually used anymore, left in for compatibility
        // Remove at next interface change
        //
        msgdata["region_handle"] = 0;
        bool imresult = await doIMSendingAsync(reginfo, msgdata).ConfigureAwait(false);
        if (imresult)
        {
            // IM delivery successful, so store the Agent's location in our local cache.
            lock (m_UserRegionMap)
                m_UserRegionMap[toAgentID] = upd.RegionID;
            result(true);
        }
        else
        {
            // try again, but lookup user this time.
            ForgetRegion(toAgentID, upd.RegionID);
            await SendGridInstantMessageViaXMLRPCAsync(im, result, triedRegions).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Drops the cached region of an agent, unless another message has since cached a different one.
    /// </summary>
    private void ForgetRegion(UUID agentID, UUID regionID)
    {
        lock (m_UserRegionMap)
        {
            if (m_UserRegionMap.TryGetValue(agentID, out UUID cachedRegion) && cachedRegion == regionID)
                m_UserRegionMap.Remove(agentID);
        }
    }

    /// <summary>
    /// Looks up the region a message is to be sent to.
    /// </summary>
    protected virtual GridRegion FindRegion(UUID regionID) => m_Scenes[0].GridService.GetRegionByUUID(UUID.Zero, regionID);

    /// <summary>
    /// How long a message to another region may take to be answered before it counts as not delivered.
    /// </summary>
    protected virtual int SendTimeoutMilliseconds => 10000;

    /// <summary>
    /// This actually does the XMLRPC Request
    /// </summary>
    /// <param name="reginfo">RegionInfo we pull the data out of to send the request to</param>
    /// <param name="xmlrpcdata">The Instant Message data Hashtable</param>
    /// <returns>Bool if the message was successfully delivered at the other side.</returns>
    protected virtual async Task<bool> doIMSendingAsync(GridRegion reginfo, Hashtable xmlrpcdata)
    {
        ArrayList SendParams = new ArrayList();
        SendParams.Add(xmlrpcdata);
        XmlRpcRequest GridReq = new XmlRpcRequest("grid_instant_message", SendParams);
        HttpClient hclient = null;
        try
        {
            hclient = WebUtil.GetNewGlobalHttpClient(SendTimeoutMilliseconds);
            XmlRpcResponse GridResp = await GridReq.SendAsync(reginfo.ServerURI, hclient).ConfigureAwait(false);
            Hashtable responseData = (Hashtable)GridResp.Value;
            if (responseData.ContainsKey("success"))
            {
                if ((string)responseData["success"] == "TRUE")
                {
                    return true;
                }
                else
                {
                    return false;
                }
            }
            else
            {
                return false;
            }
        }
        catch (Exception e)
        {
            m_log.LogError("[GRID INSTANT MESSAGE]: Error sending message to {0} : {1}",  reginfo.ServerURI.ToString(), e.Message);
        }
        finally
        {
            hclient?.Dispose();
        }

        return false;
    }

    /// <summary>
    /// Get ulong region handle for region by it's Region UUID.
    /// We use region handles over grid comms because there's all sorts of free and cool caching.
    /// </summary>
    /// <param name="regionID">UUID of region to get the region handle for</param>
    /// <returns></returns>
//        private virtual ulong getLocalRegionHandleFromUUID(UUID regionID)
//        {
//            ulong returnhandle = 0;
//
//            lock (m_Scenes)
//            {
//                foreach (Scene sn in m_Scenes)
//                {
//                    if (sn.RegionInfo.RegionID == regionID)
//                    {
//                        returnhandle = sn.RegionInfo.RegionHandle;
//                        break;
//                    }
//                }
//            }
//            return returnhandle;
//        }

    /// <summary>
    /// Takes a GridInstantMessage and converts it into a Hashtable for XMLRPC
    /// </summary>
    /// <param name="msg">The GridInstantMessage object</param>
    /// <returns>Hashtable containing the XMLRPC request</returns>
    protected virtual Hashtable ConvertGridInstantMessageToXMLRPC(GridInstantMessage msg)
    {
        Hashtable gim = new Hashtable();
        gim["from_agent_id"] = msg.fromAgentID.ToString();
        // Kept for compatibility
        gim["from_agent_session"] = UUID.Zero.ToString();
        gim["to_agent_id"] = msg.toAgentID.ToString();
        gim["im_session_id"] = msg.imSessionID.ToString();
        gim["timestamp"] = msg.timestamp.ToString();
        gim["from_agent_name"] = msg.fromAgentName;
        gim["message"] = msg.message;
        byte[] dialogdata = new byte[1];dialogdata[0] = msg.dialog;
        gim["dialog"] = Convert.ToBase64String(dialogdata,Base64FormattingOptions.None);

        if (msg.fromGroup)
            gim["from_group"] = "TRUE";
        else
            gim["from_group"] = "FALSE";
        byte[] offlinedata = new byte[1]; offlinedata[0] = msg.offline;
        gim["offline"] = Convert.ToBase64String(offlinedata, Base64FormattingOptions.None);
        gim["parent_estate_id"] = msg.ParentEstateID.ToString();
        gim["position_x"] = msg.Position.X.ToString();
        gim["position_y"] = msg.Position.Y.ToString();
        gim["position_z"] = msg.Position.Z.ToString();
        gim["region_id"] = new UUID(msg.RegionID).ToString();
        gim["binary_bucket"] = Convert.ToBase64String(msg.binaryBucket,Base64FormattingOptions.None);
        if (m_MessageKey != String.Empty)
            gim["message_key"] = m_MessageKey;
        return gim;
    }
}
