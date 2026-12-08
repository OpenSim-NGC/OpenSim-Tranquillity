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
using GridRegion = OpenSim.Services.Interfaces.GridRegion;

using OpenMetaverse;
using OpenMetaverse.StructuredData;
using Nini.Config;

using Microsoft.Extensions.Logging;

namespace OpenSim.Services.Connectors.Simulation;

public class SimulationServiceConnector : ISimulationService
{
    private static readonly ILogger m_log = LoggerProvider.CreateLogger(MethodBase.GetCurrentMethod().DeclaringType);

    // we use this dictionary to track the pending updateagent requests, maps URI --> position update
    private Dictionary<string,AgentPosition> m_updateAgentQueue = new Dictionary<string,AgentPosition>();

    //private GridRegion m_Region;

    public SimulationServiceConnector()
    {
    }

    public SimulationServiceConnector(IConfigSource config)
    {
        //m_Region = region;
    }

    public IScene GetScene(UUID regionId)
    {
        return null;
    }

    public ISimulationService GetInnerService()
    {
        return null;
    }

    #region Agents

    protected virtual string AgentPath()
    {
        return "agent/";
    }

    protected virtual void PackData(OSDMap args, GridRegion source, AgentCircuitData aCircuit, GridRegion destination, uint flags)
    {
        if (source != null)
        {
            args["source_x"] = OSD.FromString(source.RegionLocX.ToString());
            args["source_y"] = OSD.FromString(source.RegionLocY.ToString());
            args["source_name"] = OSD.FromString(source.RegionName);
            args["source_uuid"] = OSD.FromString(source.RegionID.ToString());
            if (!String.IsNullOrEmpty(source.RawServerURI))
                args["source_server_uri"] = OSD.FromString(source.RawServerURI);
        }

        args["destination_x"] = OSD.FromString(destination.RegionLocX.ToString());
        args["destination_y"] = OSD.FromString(destination.RegionLocY.ToString());
        args["destination_name"] = OSD.FromString(destination.RegionName);
        args["destination_uuid"] = OSD.FromString(destination.RegionID.ToString());
        args["teleport_flags"] = OSD.FromString(flags.ToString());
    }

    protected static void ApplyCreateAgentResponse(OSDMap data, AgentCircuitData aCircuit, bool success)
    {
        if (!success || data is null || aCircuit is null)
            return;

        if (data.TryGetValue("service_session_id", out OSD rotated))
        {
            string token = rotated.AsString();
            if (!string.IsNullOrEmpty(token))
                aCircuit.ServiceSessionID = token;
        }
    }

    public bool CreateAgent(GridRegion source, GridRegion destination, AgentCircuitData aCircuit, uint flags, EntityTransferContext ctx, out string reason)
    {
        reason = String.Empty;

        if (destination == null)
        {
            reason = "Destination not found";
            m_log.LogDebug("[REMOTE SIMULATION CONNECTOR]: Create agent destination is null");
            return false;
        }

        m_log.LogDebug("[REMOTE SIMULATION CONNECTOR]: Creating agent at {0}", destination.ServerURI);

        string uri = destination.ServerURI + AgentPath() + aCircuit.AgentID + "/";
        OSD tmpOSD;
        try
        {
            OSDMap args = aCircuit.PackAgentCircuitData(ctx);
            if(ctx == null)
                ctx = new EntityTransferContext();
            args["context"] = ctx.Pack();
            PackData(args, source, aCircuit, destination, flags);

            OSDMap result = WebUtil.PostToServiceCompressed(uri, args, 30000);
            bool success = result["success"].AsBoolean();
            if (success && result.TryGetValue("_Result", out tmpOSD) && tmpOSD is OSDMap)
            {
                OSDMap data = (OSDMap)tmpOSD;
                reason = data["reason"].AsString();
                success = data["success"].AsBoolean();
                ApplyCreateAgentResponse(data, aCircuit, success);
                return success;
            }

            // Try the old version, uncompressed
            result = WebUtil.PostToService(uri, args, 30000, false);

            success = result["success"].AsBoolean();
            if (success)
            {
                if (result.TryGetValue("_Result", out tmpOSD) && tmpOSD is OSDMap)
                {
                    OSDMap data = (OSDMap)tmpOSD;
                    reason = data["reason"].AsString();
                    success = data["success"].AsBoolean();
                    ApplyCreateAgentResponse(data, aCircuit, success);

                    m_log.LogWarning(
                        "[REMOTE SIMULATION CONNECTOR]: Remote simulator {0} did not accept compressed transfer, suggest updating that simulator.", destination.RegionName);
                    return success;
                }
            }

            m_log.LogWarning(
                "[REMOTE SIMULATION CONNECTOR]: Failed to create agent {0} {1} at remote simulator {2}",
                aCircuit.firstname, aCircuit.lastname, destination.RegionName);
            reason = result["Message"] != null ? result["Message"].AsString() : "error";
            return false;
        }
        catch (Exception e)
        {
            m_log.LogWarning("[REMOTE SIMULATION CONNECTOR]: CreateAgent failed with exception: " + e.ToString());
            reason = e.Message;
        }

        return false;
    }

    /// <summary>
    /// Send complete data about an agent in this region to a neighbor
    /// </summary>
    public bool UpdateAgent(GridRegion destination, AgentData data, EntityTransferContext ctx)
    {
        return UpdateAgent(destination, (IAgentData)data, ctx, 200000); // yes, 200 seconds
    }

    private ExpiringCache<string, bool> _failedSims = new ExpiringCache<string, bool>();
    /// <summary>
    /// Send updated position information about an agent in this region to a neighbor
    /// This operation may be called very frequently if an avatar is moving about in
    /// the region.
    /// </summary>
    public bool UpdateAgent(GridRegion destination, AgentPosition data)
    {
        bool v = true;
        if (_failedSims.TryGetValue(destination.ServerURI, out v))
            return false;

        // The basic idea of this code is that the first thread that needs to
        // send an update for a specific avatar becomes the worker for any subsequent
        // requests until there are no more outstanding requests. Further, only send the most
        // recent update; this *should* never be needed but some requests get
        // slowed down and once that happens the problem with service end point
        // limits kicks in and nothing proceeds
        string uri = destination.ServerURI + AgentPath() + data.AgentID + "/";
        lock (m_updateAgentQueue)
        {
            if (m_updateAgentQueue.ContainsKey(uri))
            {
                // Another thread is already handling
                // updates for this simulator, just update
                // the position and return, overwrites are
                // not a problem since we only care about the
                // last update anyway
                m_updateAgentQueue[uri] = data;
                return true;
            }

            // Otherwise update the reference and start processing
            m_updateAgentQueue[uri] = data;
        }

        AgentPosition pos = null;
        bool success = true;
        while (success)
        {
            lock (m_updateAgentQueue)
            {
                // save the position
                AgentPosition lastpos = pos;

                pos = m_updateAgentQueue[uri];

                // this is true if no one put a new
                // update in the map since the last
                // one we processed, if thats the
                // case then we are done
                if (pos == lastpos)
                {
                    m_updateAgentQueue.Remove(uri);
                    return true;
                }
            }

            EntityTransferContext ctx = new EntityTransferContext(); // Dummy, not needed for position
            success = UpdateAgent(destination, (IAgentData)pos, ctx, 10000);
        }
        // we get here if success == false
        // blacklist sim for 2 minutes
        lock (m_updateAgentQueue)
        {
            _failedSims.AddOrUpdate(destination.ServerURI, true, 120);
            m_updateAgentQueue.Remove(uri);
        }
        return false;
    }

    /// <summary>
    /// This is the worker function to send AgentData to a neighbor region
    /// </summary>
    private bool UpdateAgent(GridRegion destination, IAgentData cAgentData, EntityTransferContext ctx, int timeout)
    {
        // m_log.LogDebug("[REMOTE SIMULATION CONNECTOR]: UpdateAgent in {0}", destination.ServerURI);

        // Eventually, we want to use a caps url instead of the agentID
        string uri = destination.ServerURI + AgentPath() + cAgentData.AgentID + "/";

        try
        {
            OSDMap args = cAgentData.Pack(ctx);

            args["destination_x"] = OSD.FromString(destination.RegionLocX.ToString());
            args["destination_y"] = OSD.FromString(destination.RegionLocY.ToString());
            args["destination_name"] = OSD.FromString(destination.RegionName);
            args["destination_uuid"] = OSD.FromString(destination.RegionID.ToString());
            args["context"] = ctx.Pack();

            OSDMap result;
            if (ctx.OutboundVersion >= 0.3)
            {
                result = WebUtil.PutToServiceCompressed(uri, args, timeout);
                return result["Success"].AsBoolean();
            }

            result = WebUtil.PutToServiceCompressed(uri, args, timeout);
            if (result["Success"].AsBoolean())
                return true;
            if(ctx.OutboundVersion < 0.2)
                result = WebUtil.PutToService(uri, args, timeout);

            return result["Success"].AsBoolean();
        }
        catch (Exception e)
        {
            m_log.LogWarning("[REMOTE SIMULATION CONNECTOR]: UpdateAgent failed with exception: " + e.ToString());
        }

        return false;
    }


    public bool QueryAccess(GridRegion destination, UUID agentID, string agentHomeURI, bool viaTeleport, Vector3 position, List<UUID> featuresAvailable, EntityTransferContext ctx, out string reason)
    {
        Culture.SetCurrentCulture();

        reason = "Failed to contact destination";

        // a destination has to say it can take carried riders; no answer is no
        ctx.CarriedRiders = false;

        // m_log.LogDebug("[REMOTE SIMULATION CONNECTOR]: QueryAccess start, position={0}", position);

        // Eventually, we want to use a caps url instead of the agentID
        string uri = destination.ServerURI + AgentPath() + agentID + "/" + destination.RegionID.ToString() + "/";

        OSDMap request = new OSDMap();
        // The JSON writer leaves out a false boolean, and a destination reads a missing viaTeleport as true, so
        // a border cross would be checked as a teleport. A string survives the writer, and AsBoolean reads
        // "false" as false on every receiver, older ones included.
        request.Add("viaTeleport", viaTeleport ? OSD.FromBoolean(true) : OSD.FromString("false"));
        request.Add("position", OSD.FromString(position.ToString()));
        // To those who still understad this field, we're telling them
        // the lowest version just to be safe
        request.Add("my_version", OSD.FromString(String.Format("SIMULATION/{0}", VersionInfo.SimulationServiceVersionSupportedMin)));
        // New simulation service negotiation
        request.Add("simulation_service_supported_min", OSD.FromReal(VersionInfo.SimulationServiceVersionSupportedMin));
        request.Add("simulation_service_supported_max", OSD.FromReal(VersionInfo.SimulationServiceVersionSupportedMax));
        request.Add("simulation_service_accepted_min", OSD.FromReal(VersionInfo.SimulationServiceVersionAcceptedMin));
        request.Add("simulation_service_accepted_max", OSD.FromReal(VersionInfo.SimulationServiceVersionAcceptedMax));

        request.Add("context", ctx.Pack());

        OSDArray features = new OSDArray();
        foreach (UUID feature in featuresAvailable)
            features.Add(OSD.FromString(feature.ToString()));

        request.Add("features", features);

        if (agentHomeURI != null)
            request.Add("agent_home_uri", OSD.FromString(agentHomeURI));

        OSD tmpOSD;
        try
        {
            OSDMap result = WebUtil.ServiceOSDRequest(uri, request, "QUERYACCESS", 30000, false, false, true);

            bool success = result["success"].AsBoolean();

            // The destination's answer: the parsed JSON body when there is one, otherwise the result map itself
            OSDMap answer = result;

            bool has_Result = false;
            if (!result.ContainsKey("_Result"))
                ctx.ReadAnswer(result);
            if (result.TryGetValue("_Result", out tmpOSD))
            {
                has_Result = true;
                OSDMap data = (OSDMap)tmpOSD;
                answer = data;
                ctx.ReadAnswer(data);

                // FIXME: If there is a _Result map then it's the success key here that indicates the true success
                // or failure, not the sibling result node.
                //nte4.8 crap
                success = data["success"].AsBoolean();
                reason = data["reason"].AsString();
                // We will need to plumb this and start sing the outbound version as well
                // TODO: lay the pipe for version plumbing
                if (data.TryGetValue("negotiated_inbound_version", out tmpOSD) && tmpOSD != null)
                {
                    ctx.InboundVersion = (float)tmpOSD.AsReal();
                    ctx.OutboundVersion = (float)data["negotiated_outbound_version"].AsReal();
                }
                else if (data.TryGetValue("version", out tmpOSD) && tmpOSD != null)
                {
                    string versionString = tmpOSD.AsString();
                    if(versionString != string.Empty)
                    {
                        String[] parts = versionString.Split(new char[] {'/'});
                        if (parts.Length > 1)
                        {
                            ctx.InboundVersion = float.Parse(parts[1], Culture.FormatProvider);
                            ctx.OutboundVersion = float.Parse(parts[1], Culture.FormatProvider);
                        }
                    }
                }

                m_log.LogDebug(
                    "[REMOTE SIMULATION CONNECTOR]: QueryAccess to {0} returned {1}, reason {2}, version {3}/{4}",
                    uri, success, reason, ctx.InboundVersion, ctx.OutboundVersion);
            }

            if (!success || ctx.InboundVersion == 0f || ctx.OutboundVersion == 0f)
            {
                // If we don't check this then OpenSimulator 0.7.3.1 and some period before will never see the
                // actual failure message
                if (!has_Result)
                {
                    if (result.TryGetValue("Message", out tmpOSD))
                    {
                        string message = tmpOSD.AsString();
                        if (message == "Service request failed: [MethodNotAllowed] MethodNotAllowed") // Old style region
                        {
                            m_log.LogInformation("[REMOTE SIMULATION CONNECTOR]: The above web util error was caused by a TP to a sim that doesn't support QUERYACCESS and can be ignored");
                            return true;
                        }

                        reason = result["Message"];
                    }
                    else
                    {
                        reason = "Communications failure";
                    }
                }

                return false;
            }

            featuresAvailable.Clear();

            if (answer.TryGetValue("features", out tmpOSD) && tmpOSD is OSDArray)
            {
                OSDArray array = (OSDArray)tmpOSD;

                foreach (OSD o in array)
                {
                    if (UUID.TryParse(o.AsString(), out UUID feature))
                        featuresAvailable.Add(feature);
                }
            }

            // Version stuff
            if (ctx.OutboundVersion < 0.5)
                ctx.WearablesCount = AvatarWearable.LEGACY_VERSION_MAX_WEARABLES;
            else if (ctx.OutboundVersion < 0.6)
                ctx.WearablesCount = AvatarWearable.LEGACY_VERSION_MAX_WEARABLES + 1;
            else
                ctx.WearablesCount = -1; // send all (just in case..)

            return success;
        }
        catch (Exception e)
        {
            m_log.LogWarning("[REMOTE SIMULATION CONNECTOR] QueryAcesss failed with exception; {0}",e.ToString());
        }

        return false;
    }

    /// <summary>
    /// </summary>
    public bool ReleaseAgent(UUID origin, UUID id, string uri)
    {
        // m_log.LogDebug("[REMOTE SIMULATION CONNECTOR]: ReleaseAgent start");

        try
        {
            WebUtil.ServiceOSDRequest(uri, null, "DELETE", 10000, false, false);
        }
        catch (Exception e)
        {
            m_log.LogWarning("[REMOTE SIMULATION CONNECTOR] ReleaseAgent failed with exception; {0}",e.ToString());
        }

        return true;
    }

    /// <summary>
    /// </summary>
    public bool CloseAgent(GridRegion destination, UUID id, string auth_code)
    {
        string uri = destination.ServerURI + AgentPath() + id + "/" + destination.RegionID.ToString() + "/?auth=" + auth_code;
        m_log.LogDebug("[REMOTE SIMULATION CONNECTOR]: CloseAgent {0}", uri);

        try
        {
            OSDMap result = WebUtil.ServiceOSDRequest(uri, null, "DELETE", 10000, false, false);
            if (result["Success"].AsBoolean())
                return true;

            m_log.LogWarning("[REMOTE SIMULATION CONNECTOR] CloseAgent of {0} in region {1} at {2} failed: {3}",
                id, destination.RegionID, destination.ServerURI, result["Message"].AsString());
        }
        catch (Exception e)
        {
            m_log.LogWarning("[REMOTE SIMULATION CONNECTOR] CloseAgent failed with exception; {0}",e.ToString());
        }

        return false;
    }

    #endregion Agents

    #region Objects

    protected virtual string ObjectPath()
    {
        return "object/";
    }

    /// <summary>
    ///
    /// </summary>
    public bool CreateObject(GridRegion destination, Vector3 newPosition, ISceneObject sog, bool isLocalCall)
    {
        // m_log.LogDebug("[REMOTE SIMULATION CONNECTOR]: CreateObject start");

        string uri = destination.ServerURI + ObjectPath() + sog.UUID + "/";

        try
        {
            OSDMap args = new OSDMap(16);

            args["sog"] = OSD.FromString(sog.ToXml2());
            args["extra"] = OSD.FromString(sog.ExtraToXmlString());
            args["modified"] = OSD.FromBoolean(sog.HasGroupChanged);
            args["new_position"] = newPosition.ToString();

            string state = sog.GetStateSnapshot();
            if (state.Length > 0)
                args["state"] = OSD.FromString(state);

            // Add the input general arguments
            args["destination_x"] = OSD.FromString(destination.RegionLocX.ToString());
            args["destination_y"] = OSD.FromString(destination.RegionLocY.ToString());
            args["destination_name"] = OSD.FromString(destination.RegionName);
            args["destination_uuid"] = OSD.FromString(destination.RegionID.ToString());

            AddSampleAge(args, sog);
            OSDMap result = PostObjectMessage(uri, args, 40000);

            if (result == null)
                return false;
            bool success = result["success"].AsBoolean();
            if (!success)
                return false;
        }
        catch (Exception e)
        {
            m_log.LogWarning("[REMOTE SIMULATION CONNECTOR] CreateObject failed with exception; {0}",e.ToString());
            return false;
        }

        return true;
    }

    /// <summary>
    /// Adds how old the position and velocity the object is sent with are, as a duration (ms) measured by this region:
    /// the receiving region adds its own handling time and never compares this region's clock with its own. Left out when
    /// it is not known, so the message is then the one an older region sends. With it goes how far the position was cut
    /// back by the engine, when it was, and then whether avatars are aboard; "new_position" itself stays the cut-back one.
    /// </summary>
    private static void AddSampleAge(OSDMap args, ISceneObject sog)
    {
        double sampleAgeMs = sog.CrossingSampleAgeMs;
        if (!double.IsFinite(sampleAgeMs))
            return;
        args["sample_age_ms"] = OSD.FromReal(sampleAgeMs);
        Vector3 cut = sog.CrossingCutOffset;
        if (cut != Vector3.Zero)
        {
            args["sample_cut_offset"] = OSD.FromVector3(cut);
            if (sog.CrossingCarriesAvatars)
                args["sample_avatars_aboard"] = OSD.FromBoolean(true);
        }
    }

    /// <summary>Sends one object message to a region's object handler. A test replaces it to take the place of the network.</summary>
    protected virtual OSDMap PostObjectMessage(string uri, OSDMap args, int timeout)
    {
        return WebUtil.PostToService(uri, args, timeout, false);
    }

    /// <summary>The clock (ms) the memory of a region's answer to <see cref="SupportsHeldCrossing"/> is measured on.</summary>
    protected virtual double NowMs()
    {
        return Util.GetTimeStampMS();
    }

    // The held crossing's messages go to the same object path as CreateObject. Each is one POST whose "action" says
    // which: none (or "create") is the object itself, "supports_held" asks whether the region knows the other messages,
    // "recall" and "complete" are the messages of that name. The region the message is for is named in the
    // destination_* fields, as in CreateObject. A handler that does not know these actions answers every one of them
    // with an error, which is what "no" means for supports_held.
    private const string ActionSupportsHeld = "supports_held";
    private const string ActionRecall = "recall";
    private const string ActionComplete = "complete";

    /// <summary>How long a region's answer to "can you hold a crossing object" is remembered (ms).</summary>
    private const double SupportYesMemoryMs = 10 * 60 * 1000;
    private const double SupportNoMemoryMs = 5 * 60 * 1000;

    private readonly Dictionary<string, (bool Supported, double AskedAtMs)> m_heldSupport = new();

    /// <summary>
    /// Asks the region at <paramref name="destination"/> whether it can take a crossing object held until its riders
    /// arrive. A region that answers with an error (an older one) is sent the object the ordinary way; the answer is
    /// remembered for a few minutes, so that an upgraded region is found again.
    /// </summary>
    public bool SupportsHeldCrossing(GridRegion destination)
    {
        if (destination is null)
            return false;

        string key = destination.ServerURI + destination.RegionID;
        double now = NowMs();
        lock (m_heldSupport)
        {
            if (m_heldSupport.TryGetValue(key, out var known)
                && now - known.AskedAtMs < (known.Supported ? SupportYesMemoryMs : SupportNoMemoryMs))
                return known.Supported;
        }

        bool supported = PostHeldMessage(destination, destination.RegionID, ActionSupportsHeld, null, 10000);

        lock (m_heldSupport)
            m_heldSupport[key] = (supported, now);
        return supported;
    }

    public bool CreateObject(GridRegion destination, Vector3 newPosition, ISceneObject sog, bool isLocalCall, CrossingHoldRequest hold)
    {
        if (hold is null)
            return CreateObject(destination, newPosition, sog, isLocalCall);

        if (hold.Source is null)
            return false;

        string uri = destination.ServerURI + ObjectPath() + sog.UUID + "/";

        try
        {
            OSDMap args = new OSDMap(24);

            args["sog"] = OSD.FromString(sog.ToXml2());
            args["extra"] = OSD.FromString(sog.ExtraToXmlString());
            args["modified"] = OSD.FromBoolean(sog.HasGroupChanged);
            args["new_position"] = newPosition.ToString();

            string state = sog.GetStateSnapshot();
            if (state.Length > 0)
                args["state"] = OSD.FromString(state);

            AddDestination(args, destination);

            args["hold_source_uuid"] = OSD.FromUUID(hold.Source.RegionID);
            args["hold_source_x"] = OSD.FromInteger(hold.Source.RegionLocX);
            args["hold_source_y"] = OSD.FromInteger(hold.Source.RegionLocY);
            args["hold_source_name"] = OSD.FromString(hold.Source.RegionName);
            args["hold_source_uri"] = OSD.FromString(hold.Source.ServerURI);

            OSDArray riders = new OSDArray(hold.ExpectedRiders.Count);
            foreach (UUID rider in hold.ExpectedRiders)
                riders.Add(OSD.FromUUID(rider));
            args["hold_riders"] = riders;

            AddSampleAge(args, sog);
            OSDMap result = PostObjectMessage(uri, args, 40000);
            return result is not null && result["success"].AsBoolean();
        }
        catch (Exception e)
        {
            m_log.LogWarning("[REMOTE SIMULATION CONNECTOR] CreateObject (held) failed with exception; {0}", e.ToString());
            return false;
        }
    }

    public bool RecallObject(GridRegion destination, UUID objectID)
    {
        return PostHeldMessage(destination, objectID, ActionRecall, null, 20000);
    }

    public bool CrossingCompleted(GridRegion source, UUID objectID, IList<UUID> missingRiders)
    {
        return PostHeldMessage(source, objectID, ActionComplete, args =>
        {
            OSDArray missing = new OSDArray(missingRiders?.Count ?? 0);
            if (missingRiders is not null)
            {
                foreach (UUID rider in missingRiders)
                    missing.Add(OSD.FromUUID(rider));
            }
            args["missing"] = missing;
        }, 20000);
    }

    private static void AddDestination(OSDMap args, GridRegion destination)
    {
        args["destination_x"] = OSD.FromString(destination.RegionLocX.ToString());
        args["destination_y"] = OSD.FromString(destination.RegionLocY.ToString());
        args["destination_name"] = OSD.FromString(destination.RegionName);
        args["destination_uuid"] = OSD.FromString(destination.RegionID.ToString());
    }

    private bool PostHeldMessage(GridRegion region, UUID objectID, string action, Action<OSDMap> addArguments, int timeout)
    {
        if (region is null)
            return false;

        string uri = region.ServerURI + ObjectPath() + objectID + "/";

        try
        {
            OSDMap args = new OSDMap(8);
            args["action"] = OSD.FromString(action);
            args["object_id"] = OSD.FromUUID(objectID);
            AddDestination(args, region);
            addArguments?.Invoke(args);

            OSDMap result = PostObjectMessage(uri, args, timeout);
            return result is not null && result["success"].AsBoolean();
        }
        catch (Exception e)
        {
            m_log.LogWarning("[REMOTE SIMULATION CONNECTOR] {0} failed with exception; {1}", action, e.ToString());
            return false;
        }
    }

    /// <summary>
    ///
    /// </summary>
    public bool CreateObject(GridRegion destination, UUID userID, UUID itemID)
    {
        // TODO, not that urgent
        return false;
    }

    #endregion Objects
}
