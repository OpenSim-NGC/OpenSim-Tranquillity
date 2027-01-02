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
using System.Collections.Specialized;
using System.Reflection;
using System.Text;
using System.Net;
using Nini.Config;
using OpenMetaverse;
using OpenSim.Framework;
using OpenSim.Framework.Servers;
using OpenSim.Framework.Servers.HttpServer;
using OpenSim.Region.Framework.Interfaces;
using OpenSim.Region.Framework.Scenes;

using Microsoft.Extensions.Logging;

namespace OpenSim.Region.CoreModules.Scripting.LSLHttp;

public class UrlData
{
    public UUID hostID;
    public UUID groupID;
    public UUID itemID;
    public IScriptModule engine;
    public string url;
    public UUID urlcode;
    public Dictionary<UUID, RequestData> requests;
    public bool isSsl;
    public Scene scene;
    public bool allowXss;
}

public class RequestData
{
    public UUID requestID;
    public Dictionary<string, string> headers;
    public string body;
    public int responseCode;
    public string responseBody;
    public string responseType = "text/plain";
    //public ManualResetEvent ev;
    public bool requestDone;
    public int startTime;
    public bool responseSent;
    public string uri;
    public UUID hostID;
    public Scene scene;
}

/// <summary>
/// This module provides external URLs for in-world scripts.
/// </summary>
public class UrlModule : ISharedRegionModule, IUrlModule
{
    private static readonly ILogger m_log = LoggerProvider.CreateLogger(MethodBase.GetCurrentMethod().DeclaringType);

    protected readonly Dictionary<UUID, UrlData> m_RequestMap = new();
    protected readonly Dictionary<string, UrlData> m_UrlMap = new();
    protected readonly Dictionary<UUID, int> m_countsPerSOG = new();

    protected bool m_enabled = false;
    protected string m_ErrorStr;
    protected uint m_HttpsPort = 0;
    protected uint m_HttpPort = 0;
    protected IHttpServer m_HttpServer = null;
    protected IHttpServer m_HttpsServer = null;

    private string m_lsl_shard = "OpenSim";
    private string m_lsl_user_agent = string.Empty;

    public string ExternalHostNameForLSL { get; protected set; }

    /// <summary>
    /// The default maximum number of urls
    /// </summary>
    public const int DefaultTotalUrls = 15000;

    /// <summary>
    /// Maximum number of external urls that can be set up by this module.
    /// </summary>
    public int TotalUrls { get; set; }

    public Type ReplaceableInterface
    {
        get { return typeof(IUrlModule); }
    }

    public string Name
    {
        get { return "UrlModule"; }
    }

    public void Initialise(IConfigSource config)
    {
        IConfig networkConfig = config.Configs["Network"];
        m_enabled = false;

        if (networkConfig != null)
        {
            m_lsl_shard = networkConfig.GetString("shard", m_lsl_shard);
            m_lsl_user_agent = networkConfig.GetString("user_agent", m_lsl_user_agent);

            ExternalHostNameForLSL = config.Configs["Network"].GetString("ExternalHostNameForLSL", null);

            bool ssl_enabled = config.Configs["Network"].GetBoolean("https_listener", false);

            m_HttpPort = (uint)config.Configs["Network"].GetInt("http_listener_port", 9000);

            if (ssl_enabled)
                m_HttpsPort = (uint)config.Configs["Network"].GetInt("https_port", (int)m_HttpsPort);
        }
        else
        {
            m_ErrorStr = "[Network] configuration missing, HTTP listener for LSL disabled";
            m_log.LogWarning("[URL MODULE]: " + m_ErrorStr);
            return;
        }

        if (string.IsNullOrWhiteSpace(ExternalHostNameForLSL))
        {
            m_ErrorStr = "ExternalHostNameForLSL not defined in configuration, HTTP listener for LSL disabled";
            m_log.LogWarning("[URL MODULE]: " + m_ErrorStr);
            return;
        }

        IPAddress ia = Util.GetHostFromDNS(ExternalHostNameForLSL);
        if (ia == null)
        {
            m_ErrorStr = "Could not resolve ExternalHostNameForLSL, HTTP listener for LSL disabled";
            m_log.LogWarning("[URL MODULE]: " + m_ErrorStr);
            return;
        }

        m_enabled = true;
        m_ErrorStr = String.Empty;

        IConfig llFunctionsConfig = config.Configs["LL-Functions"];

        if (llFunctionsConfig != null)
            TotalUrls = llFunctionsConfig.GetInt("max_external_urls_per_simulator", DefaultTotalUrls);
        else
            TotalUrls = DefaultTotalUrls;

        SecondLifeHttpIn = llFunctionsConfig?.GetBoolean("SecondLifeHttpIn", false) ?? false;
        GoneScriptUrlNotFound = llFunctionsConfig?.GetBoolean("GoneScriptUrlNotFound", true) ?? true;
    }

    /// <summary>
    /// [LL-Functions] SecondLifeHttpIn: when on, llGetHTTPHeader's x-query-string is the query string as it was sent, and
    /// a request the script never answers gets a 504, as in Second Life. Off, the query string is put together from the
    /// decoded values and the unanswered request gets a 500, which existing content may rely on.
    /// </summary>
    public bool SecondLifeHttpIn { get; set; }

    /// <summary>
    /// [LL-Functions] GoneScriptUrlNotFound, on by default: a URL that was released, or whose script is gone, answers 404, and
    /// a request that was waiting when it went is answered as one the script never answered. Off, both get an empty 200, as
    /// before the fix.
    /// </summary>
    public bool GoneScriptUrlNotFound
    {
        get => m_goneScriptUrlNotFound;
        set
        {
            m_goneScriptUrlNotFound = value;
            TellServers();
        }
    }
    private bool m_goneScriptUrlNotFound = true;

    /// <summary>The server answers for a URL this module no longer has, so it needs the setting too.</summary>
    private void TellServers()
    {
        if (m_HttpServer is BaseHttpServer http)
            http.GoneScriptUrlNotFound = m_goneScriptUrlNotFound;
        if (m_HttpsServer is BaseHttpServer https)
            https.GoneScriptUrlNotFound = m_goneScriptUrlNotFound;
    }

    /// <summary>How long a request to a script's URL waits for llHTTPResponse, in milliseconds.</summary>
    public int ResponseTimeoutMs { get; set; } = 25000;

    public void PostInitialise()
    {
    }

    public void AddRegion(Scene scene)
    {
        if (m_enabled && m_HttpServer == null)
        {
            // There can only be one
            m_HttpServer = MainServer.Instance.GetHttpServer(m_HttpPort);

            // We can use the https if it is enabled
            if (m_HttpsPort > 0)
            {
                m_HttpsServer = MainServer.Instance.GetHttpServer(m_HttpsPort);
            }
            TellServers();
        }

        scene.RegisterModuleInterface<IUrlModule>(this);

        scene.EventManager.OnScriptReset += OnScriptReset;
    }

    public void RegionLoaded(Scene scene)
    {
        IScriptModule[] scriptModules = scene.RequestModuleInterfaces<IScriptModule>();
        foreach (IScriptModule scriptModule in scriptModules)
        {
            scriptModule.OnScriptRemoved += ScriptRemoved;
            scriptModule.OnObjectRemoved += ObjectRemoved;
        }
    }

    public void RemoveRegion(Scene scene)
    {
        // Drop references to that scene
        foreach (KeyValuePair<string, UrlData> kvp in m_UrlMap)
        {
            if (kvp.Value.scene == scene)
                kvp.Value.scene = null;
        }
        foreach (KeyValuePair<UUID, UrlData> kvp in m_RequestMap)
        {
            if (kvp.Value.scene == scene)
                kvp.Value.scene = null;
        }
    }

    public void Close()
    {
    }

    public UUID RequestURL(IScriptModule engine, SceneObjectPart host, UUID itemID, Hashtable options)
    {
        UUID urlcode = UUID.Random();

        if(!m_enabled)
        {
            engine.PostScriptEvent(itemID, "http_request", new Object[] { urlcode.ToString(), "URL_REQUEST_DENIED", m_ErrorStr });
            return urlcode;
        }

        PostUrlAnswer(engine, itemID, urlcode, AddUrl(engine, host, itemID, options, urlcode));
        return urlcode;
    }

    /// <summary>
    /// Tell the script whether it has its URL. Never call this with m_UrlMap held: posting an event takes the script
    /// engine's own lock, and an engine that is removing a script holds that lock while it calls ScriptRemoved here,
    /// which takes m_UrlMap. Each would then wait for the other for good.
    /// </summary>
    /// <param name="url">The URL, or null if there are too many already</param>
    private static void PostUrlAnswer(IScriptModule engine, UUID itemID, UUID urlcode, string url)
    {
        // keep ending / because legacy
        engine.PostScriptEvent(itemID, "http_request", url is null
            ? new Object[] { urlcode.ToString(), "URL_REQUEST_DENIED", "Too many URLs already open" }
            : new Object[] { urlcode.ToString(), "URL_REQUEST_GRANTED", url + "/" });
    }

    /// <summary>Set up a URL for the script. Returns null if there are too many already.</summary>
    private string AddUrl(IScriptModule engine, SceneObjectPart host, UUID itemID, Hashtable options, UUID urlcode)
    {
        lock (m_UrlMap)
        {
            if (m_UrlMap.Count >= TotalUrls)
            {
                return null;
            }
            string url = "http://" + ExternalHostNameForLSL + ":" + m_HttpServer.Port.ToString() + "/lslhttp/" + urlcode.ToString();

            UUID groupID = host.ParentGroup.UUID;
            UrlData urlData = new()
            {
                hostID = host.UUID,
                groupID = groupID,
                itemID = itemID,
                engine = engine,
                url = url,
                urlcode = urlcode,
                isSsl = false,
                requests = new Dictionary<UUID, RequestData>(),
                scene = host.ParentGroup.Scene
            };

            if (options != null && options["allowXss"] != null)
                urlData.allowXss = true;
            else
                urlData.allowXss = false;

            m_UrlMap[url] = urlData;

            if (m_countsPerSOG.TryGetValue(groupID, out int urlcount))
                m_countsPerSOG[groupID] = ++urlcount;
            else
                m_countsPerSOG[groupID] = 1;

            string uri = "/lslhttp/" + urlcode.ToString();

            PollServiceEventArgs args
                = new(HttpRequestHandler, uri, HasEvents, GetEvents, NoEvents, Drop, urlcode, ResponseTimeoutMs);

            m_HttpServer.AddPollServiceHTTPHandlerVarPath(args);
            RegisteredScriptEndpoints.Register((int)m_HttpServer.Port, false, urlcode.ToString());

            //m_log.LogDebug(
            //    "[URL MODULE]: Set up incoming request url {0} for {1} in {2} {3}",
            //     uri, itemID, host.Name, host.LocalId);

            return url;
        }
    }

    public UUID RequestSecureURL(IScriptModule engine, SceneObjectPart host, UUID itemID, Hashtable options)
    {
        UUID urlcode = UUID.Random();

        if(!m_enabled)
        {
            engine.PostScriptEvent(itemID, "http_request", new Object[] { urlcode.ToString(), "URL_REQUEST_DENIED",  m_ErrorStr });
            return urlcode;
        }

        if (m_HttpsServer == null)
        {
            engine.PostScriptEvent(itemID, "http_request", new Object[] { urlcode.ToString(), "URL_REQUEST_DENIED", "" });
            return urlcode;
        }

        PostUrlAnswer(engine, itemID, urlcode, AddSecureUrl(engine, host, itemID, options, urlcode));
        return urlcode;
    }

    /// <summary>Set up a URL for the script. Returns null if there are too many already.</summary>
    private string AddSecureUrl(IScriptModule engine, SceneObjectPart host, UUID itemID, Hashtable options, UUID urlcode)
    {
        lock (m_UrlMap)
        {
            if (m_UrlMap.Count >= TotalUrls)
            {
                return null;
            }
            string url = "https://" + ExternalHostNameForLSL + ":" + m_HttpsServer.Port.ToString() + "/lslhttps/" + urlcode.ToString();

            UUID groupID = host.ParentGroup.UUID;
            UrlData urlData = new()
            {
                hostID = host.UUID,
                groupID = groupID,
                itemID = itemID,
                engine = engine,
                url = url,
                urlcode = urlcode,
                isSsl = true,
                requests = new Dictionary<UUID, RequestData>(),
                scene = host.ParentGroup.Scene
            };

            if (options != null && options["allowXss"] != null)
                urlData.allowXss = true;
            else
                urlData.allowXss = false;

            m_UrlMap[url] = urlData;

            if (m_countsPerSOG.TryGetValue(groupID, out int urlcount))
                m_countsPerSOG[groupID] = ++urlcount;
            else
                m_countsPerSOG[groupID] = 1;

            string uri = "/lslhttps/" + urlcode.ToString();

            PollServiceEventArgs args = new(HttpRequestHandler, uri, HasEvents, GetEvents, NoEvents, Drop, urlcode, ResponseTimeoutMs);
            m_HttpsServer.AddPollServiceHTTPHandlerVarPath(args);
            RegisteredScriptEndpoints.Register((int)m_HttpsServer.Port, true, urlcode.ToString());

            //m_log.LogDebug(
            //    "[URL MODULE]: Set up incoming secure request url {0} for {1} in {2} {3}",
            //     uri, itemID, host.Name, host.LocalId);
            return url;
        }
    }

    public void ReleaseURL(string url)
    {
        lock (m_UrlMap)
        {
            url = url.TrimEnd(new char[] { '/' });
            if (!m_UrlMap.TryGetValue(url, out UrlData data))
            {
                return;
            }

            lock (m_RequestMap)
            {
                ForgetUnanswered(data);
            }

//                m_log.LogDebug(
//                    "[URL MODULE]: Releasing url {0} for {1} in {2}",
//                    url, data.itemID, data.hostID);

            RemoveUrl(data);
            m_UrlMap.Remove(url);
        }
    }

    public void HttpContentType(UUID request, string type)
    {
        lock (m_UrlMap)
        {
            if (m_RequestMap.TryGetValue(request, out UrlData urlData) && urlData != null)
            {
                urlData.requests[request].responseType = type;
            }
            else
            {
                m_log.LogInformation("[HttpRequestHandler] There is no http-in request with id " + request.ToString());
            }
        }
    }

    public void HttpResponse(UUID request, int status, string body)
    {
        lock (m_RequestMap)
        {
            if (m_RequestMap.TryGetValue(request, out UrlData urlData) && urlData != null)
            {
                lock (urlData.requests)
                {
                    if (urlData.requests.TryGetValue(request, out RequestData rd) && rd != null)
                    {
                        if (!rd.responseSent)
                        {
                            string responseBody = body;

                            if (rd.responseType.Equals("text/plain"))
                            {
                                if (rd.headers.TryGetValue("user-agent", out string value))
                                {
                                    if (value != null && value.Contains("MSIE", StringComparison.InvariantCultureIgnoreCase))
                                    {
                                        // wrap the html escaped response if the target client is IE
                                        // It ignores "text/plain" if the body is html
                                        responseBody = "<html>" + System.Web.HttpUtility.HtmlEncode(body) + "</html>";
                                    }
                                }
                            }

                            rd.responseCode = status;
                            rd.responseBody = responseBody;
                            //urlData.requests[request].ev.Set();
                            rd.requestDone = true;
                            rd.responseSent = true;
                        }
                    }
                }
            }
            else
            {
                m_log.LogInformation("[HttpRequestHandler] There is no http-in request with id " + request.ToString());
            }
        }
    }

    public string GetHttpHeader(UUID requestId, string header)
    {
        lock (m_RequestMap)
        {
            if (m_RequestMap.TryGetValue(requestId, out UrlData urlData) && urlData != null)
            {
                if (urlData.requests[requestId].headers.TryGetValue(header.ToLowerInvariant(), out string value))
                    return value;
            }
            else
            {
                m_log.LogWarning("[HttpRequestHandler] There was no http-in request with id " + requestId);
            }
        }
        return string.Empty;
    }

    public int GetFreeUrls()
    {
        lock (m_UrlMap)
            return TotalUrls - m_UrlMap.Count;
    }

    public void ScriptRemoved(UUID itemID)
    {
//            m_log.LogDebug("[URL MODULE]: Removing script {0}", itemID);

        lock (m_UrlMap)
        {
            List<string> removeURLs = new();

            foreach (KeyValuePair<string, UrlData> url in m_UrlMap)
            {
                if (url.Value.itemID == itemID)
                {
                    RemoveUrl(url.Value);
                    removeURLs.Add(url.Key);
                    lock (m_RequestMap)
                    {
                        ForgetUnanswered(url.Value);
                    }
                }
            }

            foreach (string urlname in removeURLs)
                m_UrlMap.Remove(urlname);
        }
    }

    public void ObjectRemoved(UUID objectID)
    {
        lock (m_UrlMap)
        {
            List<string> removeURLs = new();

            foreach (KeyValuePair<string, UrlData> url in m_UrlMap)
            {
                if (url.Value.hostID == objectID)
                {
                    RemoveUrl(url.Value);
                    removeURLs.Add(url.Key);
                    lock (m_RequestMap)
                    {
                        ForgetUnanswered(url.Value);
                    }
                }
            }

            foreach (string urlname in removeURLs)
                m_UrlMap.Remove(urlname);
        }
    }

    /// <summary>
    /// Drop the requests of a URL that is going away, but not one the script has already answered: that answer is still
    /// to be sent, often by a script that answers and then resets or deletes its object. The caller holds m_RequestMap.
    /// </summary>
    private void ForgetUnanswered(UrlData data)
    {
        lock (data.requests)
        {
            foreach (RequestData request in data.requests.Values)
            {
                if (!request.requestDone)
                    m_RequestMap.Remove(request.requestID);
            }
        }
    }

    /// <summary>
    /// The answer to a request the script did not answer in time, and to one whose URL went away while it waited: Second
    /// Life lets that one wait as long and answers it the same (seen on a main grid region, server 2026-11-24).
    /// </summary>
    private Hashtable NotAnswered()
    {
        return new Hashtable()
        {
            ["int_response_code"] = (int)(SecondLifeHttpIn ? HttpStatusCode.GatewayTimeout : HttpStatusCode.InternalServerError),
            ["str_response_string"] = SecondLifeHttpIn ? "Timed out waiting for response from internal server." : "Script timeout",
            ["content_type"] = "text/plain",
            ["keepalive"] = false
        };
    }

    /// <summary>The answer to a request whose URL went away while it waited.</summary>
    private Hashtable UrlGone() => GoneScriptUrlNotFound ? NotAnswered() : new Hashtable();

    protected void RemoveUrl(UrlData data)
    {
        if (data.isSsl)
        {
            m_HttpsServer.RemovePollServiceHTTPHandler("", "/lslhttps/"+data.urlcode.ToString());
            RegisteredScriptEndpoints.Unregister((int)m_HttpsServer.Port, true, data.urlcode.ToString());
        }
        else
        {
            m_HttpServer.RemovePollServiceHTTPHandler("", "/lslhttp/"+data.urlcode.ToString());
            RegisteredScriptEndpoints.Unregister((int)m_HttpServer.Port, false, data.urlcode.ToString());
        }

        if(m_countsPerSOG.TryGetValue(data.groupID, out int count))
        {
            --count;
            if(count <= 0)
                m_countsPerSOG.Remove(data.groupID);
            else
                m_countsPerSOG[data.groupID] = count;
        }
    }

    /// <summary>
    /// SL: "The text past the first "?" in the url" (https://wiki.secondlife.com/wiki/LlGetHTTPHeader). Decoding it would
    /// turn an escaped & or = into one that separates values.
    /// </summary>
    private static string QueryStringAsSent(OSHttpRequest request)
    {
        string sent = request.Url.OriginalString;
        int queryStart = sent.IndexOf('?');
        return queryStart < 0 ? string.Empty : sent[(queryStart + 1)..];
    }

    private static string DecodedQueryString(OSHttpRequest request)
    {
        NameValueCollection query = request.QueryString;
        if (query.Count == 0)
            return string.Empty;

        StringBuilder sb = new();
        for (int i = 0; i < query.Count; ++i)
        {
            string key = query.GetKey(i);
            if (string.IsNullOrEmpty(key))
                sb.AppendFormat("{0}&", query[i]);
            else
                sb.AppendFormat("{0}={1}&", key, query[i]);
        }
        if (sb.Length > 1)
            sb.Remove(sb.Length - 1, 1);
        return sb.ToString();
    }

    protected Hashtable NoEvents(UUID requestID, UUID sessionID)
    {
        // The poll service calls this once, when the request's time is up, and sends what it returns. An empty table would
        // be an empty 200, which the caller cannot tell from the script's own answer.
        UrlData url;
        lock (m_RequestMap)
        {
            if (!m_RequestMap.TryGetValue(requestID, out url))
                return UrlGone();
        }

        //remove from map
        lock (url.requests)
        {
            url.requests.Remove(requestID);
        }
        lock (m_RequestMap)
        {
            m_RequestMap.Remove(requestID);
        }

        return NotAnswered();
    }

    protected bool HasEvents(UUID requestID, UUID sessionID)
    {
        UrlData url;
        lock (m_RequestMap)
        {
            if (!m_RequestMap.TryGetValue(requestID, out url))
                return false;    // the URL went away: NoEvents answers when the time is up
        }
        lock (url.requests)
        {
            if (!url.requests.TryGetValue(requestID, out RequestData rd) || rd == null)
                return false;

            if (System.Environment.TickCount - rd.startTime > ResponseTimeoutMs)
                return true;

            return rd.requestDone;
        }
    }

    protected void Drop(UUID requestID, UUID _)
    {
        UrlData url = null;
        lock (m_RequestMap)
        {
            if (m_RequestMap.TryGetValue(requestID, out url))
            {
                m_RequestMap.Remove(requestID);
                if(url != null)
                {
                    lock (url.requests)
                        url.requests.Remove(requestID);
                }
            }
        }
    }

    protected Hashtable GetEvents(UUID requestID, UUID sessionID)
    {
        UrlData url = null;

        lock (m_RequestMap)
        {
            if (!m_RequestMap.TryGetValue(requestID, out url))
                return UrlGone();
        }

        RequestData requestData = null;
        bool timeout = false;

        lock (url.requests)
        {
            if (!url.requests.TryGetValue(requestID, out requestData) || requestData == null)
                return UrlGone();

            // HasEvents said the script has answered or the time is up
            timeout = !requestData.requestDone;

            url.requests.Remove(requestID);
            lock (m_RequestMap)
            {
                m_RequestMap.Remove(requestID);
            }
        }

        if (timeout)
            return NotAnswered();

        Hashtable headers = new();
        if(url.scene is not null)
        {
            SceneObjectPart sop = url.scene.GetSceneObjectPart(url.hostID);
            if(sop != null)
            {
                RegionInfo ri = url.scene.RegionInfo;
                Vector3 position = sop.AbsolutePosition;
                Vector3 velocity = sop.Velocity;
                Quaternion rotation = sop.GetWorldRotation();

                headers["X-SecondLife-Object-Name"] = sop.Name;
                headers["X-SecondLife-Object-Key"] = sop.UUID.ToString();
                headers["X-SecondLife-Region"] = string.Format("{0} ({1}, {2})", ri.RegionName, ri.WorldLocX, ri.WorldLocY);
                headers["X-SecondLife-Local-Position"] = string.Format("({0:0.000000}, {1:0.000000}, {2:0.000000})", position.X, position.Y, position.Z);
                headers["X-SecondLife-Local-Velocity"] = string.Format("({0:0.000000}, {1:0.000000}, {2:0.000000})", velocity.X, velocity.Y, velocity.Z);
                headers["X-SecondLife-Local-Rotation"] = string.Format("({0:0.000000}, {1:0.000000}, {2:0.000000}, {3:0.000000})", rotation.X, rotation.Y, rotation.Z, rotation.W);
                //headers["X-SecondLife-Owner-Name"] = ownerName;
                headers["X-SecondLife-Owner-Key"] = sop.OwnerID.ToString();
            }
        }
        if (!string.IsNullOrWhiteSpace(m_lsl_shard))
            headers["X-SecondLife-Shard"] = m_lsl_shard;
        if (!string.IsNullOrWhiteSpace(m_lsl_user_agent))
            headers["User-Agent"] = m_lsl_user_agent;
        if (url.isSsl)
            headers.Add("Accept-CH","UA");

        Hashtable response = new()
        {
            ["int_response_code"] = requestData.responseCode,
            ["str_response_string"] = requestData.responseBody,
            ["content_type"] = requestData.responseType,
            ["headers"] = headers,
            ["keepalive"] = false
        };

        if (url.allowXss)
            response["access_control_allow_origin"] = "*";

        return response;
    }

    private OSHttpResponse errorResponse(OSHttpRequest request, int error)
    {
        OSHttpResponse resp = new(request)
        {
            StatusCode = error
        };
        return resp;
    }

    public OSHttpResponse HttpRequestHandler(UUID requestID, OSHttpRequest request)
    {
        lock (request)
        {
            string uri = request.RawUrl;
            if(uri.Length < 45)
            {
                request.InputStream.Dispose();
                return errorResponse(request, (int)HttpStatusCode.BadRequest);
            }

            try
            {
                //string uri_full = "http://" + ExternalHostNameForLSL + ":" + m_HttpServer.Port.ToString() + uri;// "/lslhttp/" + urlcode.ToString() + "/";

                string uri_tmp;
                string pathInfo;

                int pos = uri.IndexOf('/', 45); // /lslhttp/uuid/ <-
                if (pos >= 45)
                {
                    uri_tmp = uri[..pos];
                    pathInfo = uri[pos..];
                }
                else
                {
                    uri_tmp = uri;
                    pathInfo = string.Empty;
                }

                string urlkey;
                if (uri.Contains("lslhttps"))
                    urlkey = "https://" + ExternalHostNameForLSL + ":" + m_HttpsServer.Port.ToString() + uri_tmp;
                //m_UrlMap[];
                else
                    urlkey = "http://" + ExternalHostNameForLSL + ":" + m_HttpServer.Port.ToString() + uri_tmp;

                if (!m_UrlMap.TryGetValue(urlkey, out UrlData url))
                {
                        //m_log.LogWarning("[HttpRequestHandler]: http-in request failed; no such url: "+urlkey.ToString());
                        request.InputStream.Dispose();
                        return errorResponse(request, (int)HttpStatusCode.NotFound);
                }

                //for llGetHttpHeader support we need to store original URI here
                //to make x-path-info / x-query-string / x-script-url / x-remote-ip headers
                //as per http://wiki.secondlife.com/wiki/LlGetHTTPHeader
                RequestData requestData = new()
                {
                    requestID = requestID,
                    requestDone = false,
                    startTime = System.Environment.TickCount,
                    uri = uri,
                    hostID = url.hostID,
                    scene = url.scene,
                    headers = new Dictionary<string, string>()
                };

                NameValueCollection headers = request.Headers;
                if (headers.Count > 0)
                {
                    for(int i = 0; i < headers.Count; ++i)
                    {
                        string name = headers.GetKey(i);
                        if (!string.IsNullOrEmpty(name))
                            requestData.headers[name] = headers[i];
                    }
                }

                requestData.headers["x-query-string"] = SecondLifeHttpIn
                    ? QueryStringAsSent(request) : DecodedQueryString(request);

                //if this machine is behind DNAT/port forwarding, currently this is being
                //set to address of port forwarding router
                requestData.headers["x-remote-ip"] = request.RemoteIPEndPoint.Address.ToString();
                requestData.headers["x-path-info"] = pathInfo;
                requestData.headers["x-script-url"] = url.url;

                //requestData.ev = new ManualResetEvent(false);
                lock (url.requests)
                {
                    url.requests.Add(requestID, requestData);
                }
                lock (m_RequestMap)
                {
                    //add to request map
                    m_RequestMap.Add(requestID, url);
                }

                string requestBody;
                if (request.InputStream.Length > 0)
                {
                    using (StreamReader reader = new(request.InputStream, Encoding.UTF8))
                        requestBody = reader.ReadToEnd();
                }
                else
                    requestBody = string.Empty;

                request.InputStream.Dispose();

                url.engine.PostScriptEvent(url.itemID, "http_request", new Object[] { requestID.ToString(), request.HttpMethod, requestBody });

                return null;

            }
            catch (Exception we)
            {
                //Hashtable response = new Hashtable();
                m_log.LogWarning("[HttpRequestHandler]: http-in request failed");
                m_log.LogWarning(we.Message);
                m_log.LogWarning(we.StackTrace);
            }

            return errorResponse(request, (int)HttpStatusCode.BadRequest);
        }
    }

    protected void OnScriptReset(uint localID, UUID itemID)
    {
        ScriptRemoved(itemID);
    }

    public int GetUrlCount(UUID groupID)
    {
        if (!m_enabled)
            return 0;

        lock (m_UrlMap)
        { 
            m_countsPerSOG.TryGetValue(groupID, out int count);
            return count;
        }
    }
}
