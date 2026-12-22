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
using Nini.Config;
using OpenMetaverse;
using OpenSim.Framework;
using OpenSim.Framework.Servers;
using OpenSim.Region.Framework.Interfaces;
using OpenSim.Region.Framework.Scenes;
using OpenSim.Services.Interfaces;
using OpenSim.Services.Connectors.Hypergrid;
using OpenSim.Server.Handlers.Hypergrid;

using Microsoft.Extensions.Logging;

namespace OpenSim.Region.CoreModules.Avatar.InstantMessage;

public class HGMessageTransferModule : ISharedRegionModule, IMessageTransferModule, IInstantMessageSimConnector
{
    private static readonly ILogger m_log = LoggerProvider.CreateLogger(MethodBase.GetCurrentMethod().DeclaringType);

    protected bool m_Enabled = false;
    protected List<Scene> m_Scenes = [];

    protected IInstantMessage m_IMService;
    protected Dictionary<UUID, object> m_UserLocationMap = new();

    public event UndeliveredMessage OnUndeliveredMessage;

    IUserManagement m_uMan;
    IUserManagement UserManagementModule
    {
        get
        {
            m_uMan ??= m_Scenes[0].RequestModuleInterface<IUserManagement>();
            return m_uMan;
        }
    }

    public virtual void Initialise(IConfigSource config)
    {
        IConfig cnf = config.Configs["Messaging"];
        if (cnf != null && cnf.GetString("MessageTransferModule", "MessageTransferModule") != Name)
        {
            m_log.LogDebug("[HG MESSAGE TRANSFER]: Disabled by configuration");
            return;
        }

        InstantMessageServerConnector imServer = new(config, MainServer.Instance.DefaultServer, this);
        m_IMService = imServer.GetService();
        m_Enabled = true;
    }

    public virtual void AddRegion(Scene scene)
    {
        if (!m_Enabled)
            return;

        lock (m_Scenes)
        {
            m_log.LogDebug($"[HG MESSAGE TRANSFER]: Message transfer module {Name} active");
            scene.RegisterModuleInterface<IMessageTransferModule>(this);
            m_Scenes.Add(scene);
        }
    }

    public virtual void PostInitialise()
    {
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
        get { return "HGMessageTransferModule"; }
    }

    public virtual Type ReplaceableInterface
    {
        get { return null; }
    }

    public void SendInstantMessage(GridInstantMessage im, MessageResultNotification result, bool ToRootOnly = false)
    {
        UUID toAgentID = new(im.toAgentID);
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
                // a client that is closing (logout, connection timed out) would lose the message. The client checked
                // is the one used: a close on another thread clears sp.ControllingClient.
                if (!MessageTransferModule.CanReceiveMessages(sp, out IClientAPI client))
                    rootLeaving |= !sp.IsChildAgent;
                else if(sp.IsChildAgent)
                    childClient = client;
                else
                {
                    // m_log.LogDebug("[HG INSTANT MESSAGE]: Delivering IM to root agent {0} {1}", user.Name, toAgentID);
                    client.SendInstantMessage(im);
                    result(true);
                    return;
                }
            }
        }
        if (!ToRootOnly && childClient != null && !rootLeaving)
        {
            // m_log.LogDebug("[HG INSTANT MESSAGE]: Delivering IM to child agent {0} {1}", user.Name, toAgentID);
            childClient.SendInstantMessage(im);
            result(true);
            return;
        }

        // m_log.LogDebug("[HG INSTANT MESSAGE]: Delivering IM to {0} via XMLRPC", im.toAgentID);
        Util.FireAndForget(delegate
            {
                // Is the user a local user?
                string url = string.Empty;
                bool foreigner = false;
                if (UserManagementModule != null) // foreign user
                {
                    foreigner = !UserManagementModule.IsLocalGridUser(toAgentID);
                    if(foreigner)
                        url = UserManagementModule.GetUserServerURL(toAgentID, "IMServerURI");
                }
                UUID toDelAgentID = new UUID(im.toAgentID);
                bool success = false;
                if (foreigner && url.Length == 0) // we don't know about this user
                {
                    string recipientUUI = TryGetRecipientUUI(new UUID(im.fromAgentID), toDelAgentID);
                    //m_log.LogDebug("[HG MESSAGE TRANSFER]: Got UUI {0}", recipientUUI);
                    if (recipientUUI.Length > 0)
                    {
                        if (Util.ParseFullUniversalUserIdentifier(recipientUUI, out UUID id, out string tourl,
                                out string first, out string last) && !string.IsNullOrEmpty(tourl))
                        {
                            success = m_IMService.OutgoingInstantMessage(im, tourl, true);
                            if (success)
                                UserManagementModule.AddUser(toDelAgentID, first, last, tourl);
                        }
                    }                 
                }
                else
                    success = m_IMService.OutgoingInstantMessage(im, url, foreigner);

                if (!success && !foreigner)
                    HandleUndeliverableMessage(im, result);
                else
                    result(success);
            }, null, "HGMessageTransferModule.SendInstantMessage");
    }

    protected bool SendIMToScene(GridInstantMessage gim, UUID toAgentID)
    {
        Scene childScene = null;
        bool rootLeaving = false;
        foreach (Scene scene in m_Scenes)
        {
            ScenePresence sp = scene.GetScenePresence(toAgentID);
            if(sp != null && !sp.IsDeleted)
            {
                if (!MessageTransferModule.CanReceiveMessages(sp))
                    rootLeaving |= !sp.IsChildAgent;
                else if(sp.IsChildAgent)
                    childScene = scene;
                else
                {
                    scene.EventManager.TriggerIncomingInstantMessage(gim);
                    return true;
                }
            }
        }

        if(childScene != null && !rootLeaving)
        {
            childScene.EventManager.TriggerIncomingInstantMessage(gim);
            return true;
        }

        // If the message can't be delivered to an agent, it
        // is likely to be a group IM. On a group IM, the
        // imSessionID = toAgentID = group id. Raise the
        // unhandled IM event to give the groups module
        // a chance to pick it up. We raise that in a random
        // scene, since the groups module is shared.
        //
        m_Scenes[0].EventManager.TriggerUnhandledInstantMessage(gim);
        return false;
    }

    public void HandleUndeliverableMessage(GridInstantMessage im, MessageResultNotification result)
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

    private string TryGetRecipientUUI(UUID fromAgent, UUID toAgent)
    {
        // Let's call back the fromAgent's user agent service
        // Maybe that service knows about the toAgent

        AgentCircuitData circuit = m_Scenes[0].AuthenticateHandler.GetAgentCircuitData(fromAgent);
        if (circuit != null)
        {
            if (circuit.ServiceURLs.ContainsKey("HomeURI"))
            {
                string uasURL = circuit.ServiceURLs["HomeURI"].ToString();
                m_log.LogDebug("[HG MESSAGE TRANSFER]: getting UUI of user {0} from {1}", toAgent, uasURL);
                UserAgentServiceConnector uasConn = new UserAgentServiceConnector(uasURL);

                string agentUUI = string.Empty;
                try
                {
                    agentUUI = uasConn.GetUUI(fromAgent, toAgent);
                }
                catch (Exception e) {
                    m_log.LogDebug(e, "[HG MESSAGE TRANSFER]: GetUUI call failed ");
                }

                return agentUUI;
            }
        }

        return string.Empty;
    }

    /// <summary>
    /// Find the root client for a ID
    /// </summary>
    public IClientAPI LocateClientObject(UUID agentID)
    {
        lock (m_Scenes)
        {
            foreach (Scene scene in m_Scenes)
            {
                ScenePresence presence = scene.GetScenePresence(agentID);
                if (presence != null && !presence.IsChildAgent && !presence.IsDeleted)
                    return presence.ControllingClient;
            }
        }

        return null;
    }

    #region IInstantMessageSimConnector
    public bool SendInstantMessage(GridInstantMessage im)
    {
        //m_log.LogDebug("[XXX] Hook SendInstantMessage {0}", im.message);
        UUID agentID = new UUID(im.toAgentID);
        return SendIMToScene(im, agentID);
    }
    #endregion


}
