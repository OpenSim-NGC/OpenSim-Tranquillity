using System.Reflection;
using System.Xml;
using Nini.Config;
using OpenSim.Framework;
using OpenSim.Services.Interfaces;
using OpenSim.Server.Base;
using OpenMetaverse;

using Microsoft.Extensions.Logging;

namespace OpenSim.Services.Connectors;

public class ExperienceServicesConnector : BaseServiceConnector, IExperienceService
{
    private static readonly ILogger m_log = LoggerProvider.CreateLogger(MethodBase.GetCurrentMethod().DeclaringType);

    private string m_ServerURI = String.Empty;

    public ExperienceServicesConnector()
    {
    }

    public ExperienceServicesConnector(string serverURI)
    {
        m_ServerURI = serverURI.TrimEnd('/') + "/experience";
    }

    public ExperienceServicesConnector(IConfigSource source)
    {
        Initialise(source);
    }

    public virtual void Initialise(IConfigSource source)
    {
        IConfig gridConfig = source.Configs["ExperienceService"];
        if (gridConfig == null)
        {
            m_log.LogError("[EXPERIENCE CONNECTOR]: ExperienceService missing from configuration");
            throw new Exception("Experience connector init error");
        }

        string serviceURI = gridConfig.GetString("ExperienceServerURI",
                String.Empty);

        if (serviceURI == String.Empty)
        {
            m_log.LogError("[EXPERIENCE CONNECTOR]: No Server URI named in section GridUserService");
            throw new Exception("Experience connector init error");
        }
        m_ServerURI = serviceURI + "/experience";
        base.Initialise(source, "ExperienceService");
    }

    #region IExperienceService
    
    public Dictionary<UUID, bool> FetchExperiencePermissions(UUID agent_id)
    {
        //m_log.LogInformation("[ExperienceServiceConnector]: FetchExperiencePermissions for {0}", agent_id);

        Dictionary<string, object> sendData = new Dictionary<string, object>();
        sendData["METHOD"] = "getpermissions";
        sendData["agent_id"] = agent_id.ToString();

        string request_str = ServerUtils.BuildQueryString(sendData);

        Dictionary<UUID, bool> experiences = new Dictionary<UUID, bool>();

        string reply = SynchronousRestFormsRequester.MakeRequest("POST", m_ServerURI, request_str, m_Auth);
        if (string.IsNullOrEmpty(reply))
            throw new InvalidOperationException("The experience service did not answer");

        // An avatar without permissions gets an answer without any field, so anything else must not look like one
        XmlDocument doc = new XmlDocument();
        doc.LoadXml(reply);
        if (doc.DocumentElement.Name != "ServerResponse" || doc.DocumentElement["result"] != null)
            throw new InvalidOperationException("The experience service could not read the permissions");

        Dictionary<string, object> replyData = ServerUtils.ParseXmlResponse(reply);

        int iter = 0;
        while(true)
        {
            string key = string.Format("uuid_{0}", iter);
            string perm = string.Format("perm_{0}", iter);

            if (replyData.ContainsKey(key) && replyData.ContainsKey(perm))
            {
                UUID experience_id;
                if (UUID.TryParse(replyData[key].ToString(), out experience_id))
                {
                    bool allow = bool.Parse(replyData[perm].ToString());

                    experiences.Add(experience_id, allow);

                    //m_log.LogInformation("[EXPERIENCE SERVICE CONNECTOR]: {0} = {1}", experience_id, allow);
                }
            }
            else break;

            iter++;
        }

        if (replyData.Count != 2 * experiences.Count)
            throw new InvalidOperationException("The experience service sent an incomplete list of permissions");

        return experiences;
    }

    public bool UpdateExperiencePermissions(UUID agent_id, UUID experience, ExperiencePermission perm)
    {
        Dictionary<string, object> sendData = new Dictionary<string, object>();
        sendData["METHOD"] = "updatepermission";
        sendData["agent_id"] = agent_id.ToString();
        sendData["experience"] = experience.ToString();
        sendData["permission"] = perm == ExperiencePermission.None ? "forget" : perm == ExperiencePermission.Allowed ? "allow" : "block";

        string request_str = ServerUtils.BuildQueryString(sendData);

        return doSimplePost(request_str, "updatepermission");
    }

    public ExperienceInfo[] GetExperienceInfos(UUID[] experiences)
    {
        Dictionary<string, object> sendData = new Dictionary<string, object>();
        sendData["METHOD"] = "getexperienceinfos";
        int i = 0;
        foreach(UUID id in experiences)
        {
            sendData[string.Format("id_{0}", i)] = id.ToString();
            i++;
        }

        string request_str = ServerUtils.BuildQueryString(sendData);

        List<ExperienceInfo> infos = new List<ExperienceInfo>();

        string reply = SynchronousRestFormsRequester.MakeRequest("POST", m_ServerURI, request_str, m_Auth);

        //m_log.LogInformation("[EXPERIENCE SERVICE CONNECTOR]: Reply: {0}", reply);

        if (reply != string.Empty)
        {
            Dictionary<string, object> replyData = ServerUtils.ParseXmlResponse(reply);

            Dictionary<string, object>.ValueCollection experienceList = replyData.Values;

            foreach (object ex in experienceList)
            {
                if (ex is Dictionary<string, object>)
                {
                    Dictionary<string, object> experience = (Dictionary<string, object>)ex;
                    infos.Add(new ExperienceInfo(experience));
                }
            }
        }

        return infos.ToArray();
    }

    #endregion IExperienceService

    private bool doSimplePost(string reqString, string meth)
    {
        try
        {
            string reply = SynchronousRestFormsRequester.MakeRequest("POST", m_ServerURI, reqString, m_Auth);
            if (reply != string.Empty)
            {
                Dictionary<string, object> replyData = ServerUtils.ParseXmlResponse(reply);

                if (replyData.ContainsKey("result"))
                {
                    if (replyData["result"].ToString().ToLower() == "success")
                        return true;
                    else
                        return false;
                }
                else
                    m_log.LogDebug("[EXPERIENCE CONNECTOR]: {0} reply data does not contain result field", meth);
            }
            else
                m_log.LogDebug("[EXPERIENCE CONNECTOR]: {0} received empty reply", meth);
        }
        catch (Exception e)
        {
            m_log.LogDebug("[EXPERIENCE CONNECTOR]: Exception when contacting server at {0}: {1}", m_ServerURI, e.Message);
        }

        return false;
    }

    public UUID[] GetAgentExperiences(UUID agent_id)
    {
        Dictionary<string, object> sendData = new Dictionary<string, object>();
        sendData["METHOD"] = "getagentexperiences";
        sendData["AGENT"] = agent_id.ToString();

        string request_str = ServerUtils.BuildQueryString(sendData);

        List<ExperienceInfo> infos = new List<ExperienceInfo>();

        string reply = SynchronousRestFormsRequester.MakeRequest("POST", m_ServerURI, request_str, m_Auth);

        //m_log.LogInformation("[EXPERIENCE SERVICE CONNECTOR]: Reply: {0}", reply);

        if (reply != string.Empty)
        {
            Dictionary<string, object> replyData = ServerUtils.ParseXmlResponse(reply);
            if(replyData != null)
            {
                Dictionary<string, object>.ValueCollection experienceList = replyData.Values;

                return experienceList.Select(x => UUID.Parse(x.ToString())).ToArray();
            }
        }

        return new UUID[0];
    }

    public ExperienceInfo UpdateExperienceInfo(ExperienceInfo info)
    {
        // let's just pray they never add a parameter named "method"
        Dictionary<string, object> sendData = info.ToDictionary();
        sendData["METHOD"] = "updateexperienceinfo";

        string request_str = ServerUtils.BuildQueryString(sendData);

        string reply = SynchronousRestFormsRequester.MakeRequest("POST", m_ServerURI, request_str, m_Auth);

        //m_log.LogInformation("[EXPERIENCE SERVICE CONNECTOR]: UpdateExperienceInfo Reply: {0}", reply);

        if (reply != string.Empty)
        {
            Dictionary<string, object> replyData = ServerUtils.ParseXmlResponse(reply);

            ExperienceInfo responseInfo = new ExperienceInfo(replyData);
            return responseInfo;
        }

        return null;
    }

    public ExperienceInfo[] FindExperiencesByName(string search)
    {
        Dictionary<string, object> sendData = new Dictionary<string, object>();
        sendData["METHOD"] = "findexperiences";
        sendData["SEARCH"] = search;

        string request_str = ServerUtils.BuildQueryString(sendData);

        List<ExperienceInfo> infos = new List<ExperienceInfo>();

        string reply = SynchronousRestFormsRequester.MakeRequest("POST", m_ServerURI, request_str, m_Auth);
        if (reply != string.Empty)
        {
            Dictionary<string, object> replyData = ServerUtils.ParseXmlResponse(reply);

            Dictionary<string, object>.ValueCollection experienceList = replyData.Values;

            foreach (object ex in experienceList)
            {
                if (ex is Dictionary<string, object>)
                {
                    Dictionary<string, object> experience = (Dictionary<string, object>)ex;
                    infos.Add(new ExperienceInfo(experience));
                }
            }
        }

        return infos.ToArray();
    }

    public UUID[] GetGroupExperiences(UUID group_id)
    {
        Dictionary<string, object> sendData = new Dictionary<string, object>();
        sendData["METHOD"] = "getgroupexperiences";
        sendData["GROUP"] = group_id.ToString();

        string request_str = ServerUtils.BuildQueryString(sendData);

        List<ExperienceInfo> infos = new List<ExperienceInfo>();

        string reply = SynchronousRestFormsRequester.MakeRequest("POST", m_ServerURI, request_str, m_Auth);
        if (reply != string.Empty)
        {
            Dictionary<string, object> replyData = ServerUtils.ParseXmlResponse(reply);
            if (replyData != null)
            {
                Dictionary<string, object>.ValueCollection experienceList = replyData.Values;

                return experienceList.Select(x => UUID.Parse(x.ToString())).ToArray();
            }
        }

        return new UUID[0];
    }

    public UUID[] GetExperiencesForGroups(UUID[] groups)
    {
        Dictionary<string, object> sendData = new Dictionary<string, object>();
        sendData["METHOD"] = "getexperiencesforgroups";

        int i = 0;
        foreach(var id in groups)
        {
            sendData["id_" + i] = id.ToString();
            i++;
        }

        string request_str = ServerUtils.BuildQueryString(sendData);

        string reply = SynchronousRestFormsRequester.MakeRequest("POST", m_ServerURI, request_str, m_Auth);
        if (reply != string.Empty)
        {
            Dictionary<string, object> replyData = ServerUtils.ParseXmlResponse(reply);
            if (replyData != null)
            {
                Dictionary<string, object>.ValueCollection experienceList = replyData.Values;

                return experienceList.Select(x => UUID.Parse(x.ToString())).ToArray();
            }
        }

        return new UUID[0];
    }

    private static bool TryGetResult(Dictionary<string, object> data, out object result)
    {
        foreach (var pair in data)
        {
            if (string.Equals(pair.Key, "result", StringComparison.OrdinalIgnoreCase))
            {
                result = pair.Value;
                return true;
            }
        }

        result = null;
        return false;
    }

    private Dictionary<string, object> RequestKvs(string request)
    {
        string reply;
        try
        {
            reply = SynchronousRestFormsRequester.MakeRequest("POST", m_ServerURI, request, m_Auth);
        }
        catch (Exception ex)
        {
            throw new InvalidOperationException("Experience service request failed", ex);
        }

        if (string.IsNullOrEmpty(reply))
            throw new InvalidOperationException("Experience service returned an empty response");

        try
        {
            using (var reader = XmlReader.Create(new StringReader(reply), new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Prohibit,
                ConformanceLevel = ConformanceLevel.Document,
                MaxCharactersInDocument = 50_000_000,
                CloseInput = true
            }))
            {
                reader.MoveToContent();
                if (reader.NodeType != XmlNodeType.Element || reader.Name != "ServerResponse")
                    throw new InvalidOperationException("Experience service returned an invalid response");
                while (reader.Read()) { }
            }

            // Parse locally with whitespace preserved: the shared parser's IgnoreWhitespace
            // turns a stored whitespace-only value into an empty string.
            Dictionary<string, object> data = ParseKvsXml(reply);
            if (TryGetResult(data, out object result) &&
                string.Equals(result.ToString(), "Failure", StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Experience service returned failure");
            return data;
        }
        catch (Exception ex) when (ex is not InvalidOperationException)
        {
            throw new InvalidOperationException("Experience service returned an invalid response", ex);
        }
    }

    public string GetKeyValue(UUID experience, string key)
    {
        Dictionary<string, object> sendData = new Dictionary<string, object>();
        sendData["METHOD"] = "accesskvdatabase";
        sendData["ACTION"] = "GET";
        sendData["EXPERIENCE"] = experience.ToString();
        sendData["KEY"] = key;

        string request_str = ServerUtils.BuildQueryString(sendData);

        Dictionary<string, object> replyData = RequestKvs(request_str);
        if (!TryGetResult(replyData, out object result))
            throw new InvalidOperationException("Experience service returned no KVS result");

        string status = result.ToString();
        if (status == "missing")
            return null;
        if (status == "success" && replyData.TryGetValue("value", out object value))
            return value.ToString();

        throw new InvalidOperationException("Experience service returned an invalid KVS read response");
    }

    public string CreateKeyValue(UUID experience, string key, string value)
    {
        Dictionary<string, object> sendData = new Dictionary<string, object>();
        sendData["METHOD"] = "accesskvdatabase";
        sendData["ACTION"] = "CREATE";
        sendData["EXPERIENCE"] = experience.ToString();
        sendData["KEY"] = key;
        sendData["VALUE"] = value;

        string request_str = ServerUtils.BuildQueryString(sendData);

        Dictionary<string, object> replyData = RequestKvs(request_str);
        if (TryGetResult(replyData, out object result))
            return result.ToString();

        throw new InvalidOperationException("Experience service returned no KVS result");
    }

    public string UpdateKeyValue(UUID experience, string key, string val, bool check, string original)
    {
        Dictionary<string, object> sendData = new Dictionary<string, object>();
        sendData["METHOD"] = "accesskvdatabase";
        sendData["ACTION"] = "UPDATE";
        sendData["EXPERIENCE"] = experience.ToString();
        sendData["KEY"] = key;
        sendData["VALUE"] = val;
        sendData["CHECK"] = check ? "TRUE" : "FALSE";
        sendData["ORIGINAL"] = check ? original : string.Empty;

        string request_str = ServerUtils.BuildQueryString(sendData);

        Dictionary<string, object> replyData = RequestKvs(request_str);
        if (TryGetResult(replyData, out object result))
            return result.ToString();

        throw new InvalidOperationException("Experience service returned no KVS result");
    }

    public string DeleteKey(UUID experience, string key)
    {
        Dictionary<string, object> sendData = new Dictionary<string, object>();
        sendData["METHOD"] = "accesskvdatabase";
        sendData["ACTION"] = "DELETE";
        sendData["EXPERIENCE"] = experience.ToString();
        sendData["KEY"] = key;

        string request_str = ServerUtils.BuildQueryString(sendData);

        Dictionary<string, object> replyData = RequestKvs(request_str);
        if (TryGetResult(replyData, out object result))
            return result.ToString();

        throw new InvalidOperationException("Experience service returned no KVS result");
    }

    public int GetKeyCount(UUID experience)
    {
        Dictionary<string, object> sendData = new Dictionary<string, object>();
        sendData["METHOD"] = "accesskvdatabase";
        sendData["ACTION"] = "COUNT";
        sendData["EXPERIENCE"] = experience.ToString();

        string request_str = ServerUtils.BuildQueryString(sendData);

        Dictionary<string, object> replyData = RequestKvs(request_str);
        if (TryGetResult(replyData, out object result) && result.ToString() == "success" &&
            replyData.TryGetValue("count", out object count))
            return ParseNonNegativeCount(count);

        throw new InvalidOperationException("Experience service returned an invalid KVS numeric response");
    }

    public string[] GetKeys(UUID experience, int start, int count)
    {
        Dictionary<string, object> sendData = new Dictionary<string, object>();
        sendData["METHOD"] = "accesskvdatabase";
        sendData["ACTION"] = "GETKEYS";
        sendData["EXPERIENCE"] = experience.ToString();
        sendData["START"] = start.ToString();
        sendData["COUNT"] = count.ToString();

        string request_str = ServerUtils.BuildQueryString(sendData);

        Dictionary<string, object> replyData = RequestKvs(request_str);
        if (TryGetResult(replyData, out object result) &&
            !string.Equals(result.ToString(), "success", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Experience service returned an invalid KVS keys response");

        // The only legitimate fields are `result` and `key_*`. The production server emits
        // just key_N fields (no result), so a result-less envelope is valid only when every
        // field is a key; an envelope carrying anything else (e.g. an <error> element) is
        // not an empty key list, and filtering it down to zero keys would make a clear
        // report success without deleting anything.
        if (replyData.Keys.Any(k => !k.StartsWith("key_", StringComparison.OrdinalIgnoreCase)
                                    && !k.Equals("result", StringComparison.OrdinalIgnoreCase)))
            throw new InvalidOperationException("Experience service returned an invalid KVS keys response");

        return replyData.Where(pair => pair.Key.StartsWith("key_", StringComparison.OrdinalIgnoreCase))
                        .Select(pair => pair.Value.ToString()).ToArray();
    }

    public int GetSize(UUID experience)
    {
        Dictionary<string, object> sendData = new Dictionary<string, object>();
        sendData["METHOD"] = "accesskvdatabase";
        sendData["ACTION"] = "SIZE";
        sendData["EXPERIENCE"] = experience.ToString();

        string request_str = ServerUtils.BuildQueryString(sendData);

        Dictionary<string, object> replyData = RequestKvs(request_str);
        if (TryGetResult(replyData, out object result) && result.ToString() == "success" &&
            replyData.TryGetValue("count", out object count))
            return ParseNonNegativeCount(count);

        throw new InvalidOperationException("Experience service returned an invalid KVS numeric response");
    }

    private static int ParseNonNegativeCount(object count)
    {
        if (!int.TryParse(count?.ToString(), out int value) || value < 0)
            throw new InvalidOperationException("Experience service returned an invalid KVS numeric response");
        return value;
    }

    // ServerResponse child elements -> flat name/value map, whitespace preserved.
    private static Dictionary<string, object> ParseKvsXml(string reply)
    {
        Dictionary<string, object> data = new(StringComparer.OrdinalIgnoreCase);
        using XmlReader xr = XmlReader.Create(new StringReader(reply), new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit,
            ConformanceLevel = ConformanceLevel.Document,
            MaxCharactersInDocument = 50_000_000,
            CloseInput = true
        });
        if (!xr.ReadToFollowing("ServerResponse"))
            throw new InvalidOperationException("Experience service returned an invalid response");
        xr.Read();
        while (!xr.EOF && xr.NodeType != XmlNodeType.EndElement)
        {
            if (xr.IsStartElement())
            {
                string name = XmlConvert.DecodeName(xr.Name);
                string value = string.Empty;
                if (xr.IsEmptyElement)
                    xr.Read();
                else
                    value = xr.ReadElementContentAsString();

                // Each field is sent once: a second result must not hide a failure
                if (!data.TryAdd(name, value))
                    throw new InvalidOperationException("Experience service returned an invalid response");
            }
            else if (xr.NodeType is XmlNodeType.Text or XmlNodeType.CDATA
                     && !string.IsNullOrWhiteSpace(xr.Value))
            {
                // Bare text in the envelope is not a KVS field; do not let it
                // masquerade as an empty response.
                throw new InvalidOperationException("Experience service returned an invalid response");
            }
            else
                xr.Read();
        }
        return data;
    }
}
