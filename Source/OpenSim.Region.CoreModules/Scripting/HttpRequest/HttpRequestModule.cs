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
using System.Net;
using System.Net.Security;
using System.Security.Cryptography.X509Certificates;
using Nini.Config;
using OpenMetaverse;
using OpenSim.Framework;
using OpenSim.Framework.Monitoring;
using OpenSim.Region.Framework.Interfaces;
using OpenSim.Region.Framework.Scenes;
using System.Security.Authentication;

using Microsoft.Extensions.Logging;
/*****************************************************
 *
 * ScriptsHttpRequests
 *
 * Implements the llHttpRequest and http_response
 * callback.
 *
 * This is a non shared module with shared static parts
 * **************************************************/

namespace OpenSim.Region.CoreModules.Scripting.HttpRequest;

public class HttpRequestModule : INonSharedRegionModule, IHttpRequestModule
{
    private struct ThrottleData
    {
        public double lastTime;
        public float control;
    }

    private static readonly ILogger m_log = LoggerProvider.CreateLogger(typeof(HttpRequestModule));

    private static HttpClient VeriFyCertClient = null;
    private static HttpClient VeriFyNoCertClient = null;

    private static readonly object m_mainLock = new();
    private static int m_numberScenes;

    private static readonly string m_name = "HttpScriptRequests";

    private static OutboundUrlFilter m_outboundUrlFilter;
    private static int m_HttpBodyMaxLenMAX = 16384;

    private static float m_primPerSec = 1.0f;
    private static float m_primBurst = 3.0f;
    private static float m_primOwnerPerSec = 25.0f;
    private static float m_primOwnerBurst = 5.0f;

    public static JobEngine m_jobEngine = null;
    private static Dictionary<UUID, HttpRequestClass> m_pendingRequests;

    //this are per region/module
    private readonly ConcurrentQueue<HttpRequestClass> m_CompletedRequests = new();
    private readonly ConcurrentDictionary<uint, ThrottleData> m_RequestsThrottle = new();
    private readonly ConcurrentDictionary<UUID, ThrottleData> m_OwnerRequestsThrottle = new();

    public HttpRequestModule()
    {
    }

    #region INonSharedRegionModule Members

    /// <summary>
    /// [LL-Functions] HttpAcceptAndUserAgent, on by default: HTTP_ACCEPT and HTTP_USER_AGENT work. Off, they are ignored, for
    /// content written while they did nothing: a response HTTP_ACCEPT does not name is then no longer refused with 415.
    /// </summary>
    public bool AcceptAndUserAgent { get; set; } = true;

    /// <summary>
    /// [LL-Functions] HttpFailedBodyIsError, on by default: a response whose body fails, or is not all here when the time is
    /// up, is a failed request, status 499. Off, only the headers have a time limit, and a body that fails is delivered with
    /// the status its headers gave.
    /// </summary>
    public bool FailedBodyIsError { get; set; } = true;

    public void Initialise(IConfigSource config)
    {
        IConfig llFunctions = config.Configs["LL-Functions"];
        AcceptAndUserAgent = llFunctions?.GetBoolean("HttpAcceptAndUserAgent", true) ?? true;
        FailedBodyIsError = llFunctions?.GetBoolean("HttpFailedBodyIsError", true) ?? true;

        lock (m_mainLock)
        {
            // shared items
            if (m_jobEngine is null)
            {
                WebProxy proxy = null;
                string proxyurl = config.Configs["Startup"].GetString("HttpProxy");
                if (!string.IsNullOrEmpty(proxyurl))
                {
                    string[] proxyexceptsArray = null;
                    string proxyexcepts = config.Configs["Startup"].GetString("HttpProxyExceptions");
                    if (!string.IsNullOrEmpty(proxyexcepts))
                    {
                        proxyexceptsArray = proxyexcepts.Split(';');
                        if(proxyexceptsArray.Length == 0)
                            proxyexceptsArray = null;
                    }
                    proxy = proxyexceptsArray is null ?
                            new WebProxy(proxyurl, true) :
                            new WebProxy(proxyurl, true, proxyexceptsArray);
                }

                m_HttpBodyMaxLenMAX = config.Configs["Network"].GetInt("HttpBodyMaxLenMAX", m_HttpBodyMaxLenMAX);

                m_outboundUrlFilter = new OutboundUrlFilter("Script HTTP request module", config);

                int maxThreads = 8;
                IConfig httpConfig = config.Configs["ScriptsHttpRequestModule"];
                int httpTimeout = 30000;
                if (httpConfig is not null)
                {
                    maxThreads = httpConfig.GetInt("MaxPoolThreads", maxThreads);
                    m_primBurst = httpConfig.GetFloat("PrimRequestsBurst", m_primBurst);
                    m_primPerSec = httpConfig.GetFloat("PrimRequestsPerSec", m_primPerSec);
                    m_primOwnerBurst = httpConfig.GetFloat("PrimOwnerRequestsBurst", m_primOwnerBurst);
                    m_primOwnerPerSec = httpConfig.GetFloat("PrimOwnerRequestsPerSec", m_primOwnerPerSec);
                    httpTimeout = httpConfig.GetInt("RequestsTimeOut", httpTimeout);
                    if (httpTimeout > 60000)
                        httpTimeout = 60000;
                    else if (httpTimeout < 200)
                        httpTimeout = 200;
                }

                if (VeriFyNoCertClient is null)
                {
                    SocketsHttpHandler shhnc = new()
                    {
                        AllowAutoRedirect = false,
                        AutomaticDecompression = DecompressionMethods.None,
                        ConnectTimeout = TimeSpan.FromMilliseconds(httpTimeout),
                        PreAuthenticate = false,
                        UseCookies = false,
                        MaxConnectionsPerServer = maxThreads,
                        PooledConnectionLifetime = TimeSpan.FromMinutes(3)
                    };
                    //shhnc.SslOptions.ClientCertificates = null,
                    shhnc.SslOptions.EnabledSslProtocols = SslProtocols.None;
                    shhnc.SslOptions.CertificateRevocationCheckMode = X509RevocationMode.NoCheck;
                    shhnc.SslOptions.RemoteCertificateValidationCallback = (message, cert, chain, errors) =>
                    {
                        errors &= ~(SslPolicyErrors.RemoteCertificateChainErrors | SslPolicyErrors.RemoteCertificateNameMismatch);
                        return errors == SslPolicyErrors.None;
                    };
                    if (proxy is null)
                        shhnc.UseProxy = false;
                    else
                    {
                        shhnc.Proxy = proxy;
                        shhnc.UseProxy = true;
                    }
                    // Connect only to addresses the filter allows, on every request and redirect; a connection to the
                    // proxy is left alone.
                    shhnc.ConnectCallback = ConnectToAllowedAddress;

                    VeriFyNoCertClient = new HttpClient(shhnc)
                    {
                        Timeout = TimeSpan.FromMilliseconds(httpTimeout),
                        MaxResponseContentBufferSize = 2 * m_HttpBodyMaxLenMAX,
                    };
                    VeriFyNoCertClient.DefaultRequestHeaders.ExpectContinue = false;
                    VeriFyNoCertClient.DefaultRequestHeaders.ConnectionClose = true;
                }

                if (VeriFyCertClient is null)
                {
                    SocketsHttpHandler shh = new()
                    {
                        AllowAutoRedirect = false,
                        AutomaticDecompression = DecompressionMethods.None,
                        ConnectTimeout = TimeSpan.FromMilliseconds((double)httpTimeout),
                        PreAuthenticate = false,
                        UseCookies = false,
                        MaxConnectionsPerServer = maxThreads,
                        PooledConnectionLifetime = TimeSpan.FromMinutes(3)
                    };

                    //shhnc.SslOptions.ClientCertificates = null,
                    shh.SslOptions.EnabledSslProtocols = SslProtocols.None;
                    shh.SslOptions.CertificateRevocationCheckMode = X509RevocationMode.NoCheck;
                    shh.SslOptions.RemoteCertificateValidationCallback = (message, cert, chain, errors) =>
                    {
                        errors &= ~SslPolicyErrors.RemoteCertificateChainErrors;
                        return errors == SslPolicyErrors.None;
                    };
                    if (proxy is null)
                        shh.UseProxy = false;
                    else
                    {
                        shh.Proxy = proxy;
                        shh.UseProxy = true;
                    }
                    shh.ConnectCallback = ConnectToAllowedAddress;
                    VeriFyCertClient = new HttpClient(shh)
                    {
                        Timeout = TimeSpan.FromMilliseconds(httpTimeout),
                        MaxResponseContentBufferSize = 2 * m_HttpBodyMaxLenMAX
                    };
                    VeriFyCertClient.DefaultRequestHeaders.ExpectContinue = false;
                    VeriFyCertClient.DefaultRequestHeaders.ConnectionClose = true;
                }

                m_pendingRequests = new Dictionary<UUID, HttpRequestClass>();

                m_jobEngine = new JobEngine("ScriptsHttpReq", "ScriptsHttpReq", 2000, maxThreads);
                m_jobEngine.Start();
            }
        }
    }

    public void AddRegion(Scene scene)
    {
        scene.RegisterModuleInterface<IHttpRequestModule>(this);
        Interlocked.Increment(ref m_numberScenes);
    }

    public void RemoveRegion(Scene scene)
    {
        scene.UnregisterModuleInterface<IHttpRequestModule>(this);
    }

    public void PostInitialise()
    {
    }

    public void RegionLoaded(Scene scene)
    {
    }

    public void Close()
    {
        int n = Interlocked.Decrement(ref m_numberScenes);
        if (n == 0)
        {
            lock(m_mainLock)
            {
                if (m_jobEngine is not null)
                {
                    m_jobEngine.Stop();
                    m_jobEngine = null;
                }
                VeriFyCertClient?.Dispose();
                VeriFyCertClient = null;
                VeriFyNoCertClient?.Dispose();
                VeriFyNoCertClient = null;
            }
        }
    }

    public string Name
    {
        get { return m_name; }
    }

    public Type ReplaceableInterface
    {
        get { return null; }
    }

    #endregion

    #region IHttpRequestModule Members

    public UUID MakeHttpRequest(string url, string parameters, string body)
    {
        return UUID.Zero;
    }

    public HttpClient GetHttpClient(bool verify)
    {
        return verify ? VeriFyCertClient : VeriFyNoCertClient;
    }

    public bool CheckThrottle(uint localID, UUID ownerID)
    {
        double now = Util.GetTimeStamp();
        bool ret;

        if (m_RequestsThrottle.TryGetValue(localID, out ThrottleData th))
        {
            double delta = now - th.lastTime;
            th.lastTime = now;

            float add = (float)(m_primPerSec * delta);
            th.control += add;
            if (th.control > m_primBurst)
            {
                th.control = m_primBurst - 1;
                ret = true;
            }
            else
            {
                ret = th.control > 0;
                if (ret)
                    th.control--;
            }
        }
        else
        {
            th = new ThrottleData()
            {
                lastTime = now,
                control = m_primBurst - 1,
            };
            ret = true;
        }
        m_RequestsThrottle[localID] = th;

        if(!ret)
            return false;

        if (m_OwnerRequestsThrottle.TryGetValue(ownerID, out th))
        {
            double delta = now - th.lastTime;
            th.lastTime = now;

            float add = (float)(m_primOwnerPerSec * delta);
            th.control += add;
            if (th.control > m_primOwnerBurst)
                th.control = m_primOwnerBurst - 1;
            else
            {
                ret = th.control > 0;
                if (ret)
                    th.control--;
            }
        }
        else
        {
            th = new ThrottleData()
            {
                lastTime = now,
                control = m_primBurst - 1
            };
        }
        m_OwnerRequestsThrottle[ownerID] = th;

        return ret;
    }

    public UUID StartHttpRequest(uint localID, UUID itemID, string url,
            List<string> parameters, Dictionary<string, string> headers, string body)
    {
        UUID reqID = UUID.Random();
        HttpRequestClass htc = new();

        // Partial implementation: support for parameter flags needed
        //   see http://wiki.secondlife.com/wiki/LlHTTPRequest
        //
        // Parameters are expected in {key, value, ... , key, value}
        if (parameters is not null)
        {
            for (int i = 0; i < parameters.Count; i += 2)
            {
                switch (Int32.Parse(parameters[i]))
                {
                    case (int)HttpRequestConstants.HTTP_METHOD:
                        htc.HttpMethod = parameters[i + 1];
                        break;

                    case (int)HttpRequestConstants.HTTP_MIMETYPE:
                        // Sent as the Content-Type line without validation (SendRequest), so a line break here
                        // would inject header lines. Refused as an initial-check failure, before anything is queued.
                        if (!HttpRequestMimeType.IsValid(parameters[i + 1]))
                        {
                            m_log.LogWarning("[{0}]: request from item {1} refused: {2}",
                                m_name, itemID, HttpRequestMimeType.InvalidMessage);
                            return UUID.Zero;
                        }
                        htc.HttpMIMEType = parameters[i + 1];
                        break;

                    case (int)HttpRequestConstants.HTTP_BODY_MAXLENGTH:
                        if(int.TryParse(parameters[i + 1], out int len))
                        {
                            if(len > m_HttpBodyMaxLenMAX)
                                len = m_HttpBodyMaxLenMAX;
                            else if(len < 64) //???
                                len = 64;
                            htc.HttpBodyMaxLen = len;
                        }
                        break;

                    case (int)HttpRequestConstants.HTTP_VERIFY_CERT:
                        htc.HttpVerifyCert = (int.Parse(parameters[i + 1]) != 0);
                        break;

                    case (int)HttpRequestConstants.HTTP_VERBOSE_THROTTLE:
                        break;

                    case (int)HttpRequestConstants.HTTP_CUSTOM_HEADER:
                        // should not happen
                        //Parameters are in pairs and custom header takes
                        //arguments in pairs so adjust for header marker.
                        ++i;

                        //Maximum of 8 headers are allowed based on the
                        //Second Life documentation for llHTTPRequest.
                        for (int count = 1; count <= 8; ++count)
                        {
                            //Not enough parameters remaining for a header?
                            if (parameters.Count - i < 2)
                               break;

                            int nexti = i + 2;
                            if (nexti >= parameters.Count || Char.IsDigit(parameters[nexti][0]))
                                break;

                            i = nexti;
                        }
                        break;

                    case (int)HttpRequestConstants.HTTP_PRAGMA_NO_CACHE:
                        htc.HttpPragmaNoCache = (int.Parse(parameters[i + 1]) != 0);
                        break;

                    case (int)HttpRequestConstants.HTTP_USER_AGENT or (int)HttpRequestConstants.HTTP_ACCEPT when !AcceptAndUserAgent:
                        break;

                    case (int)HttpRequestConstants.HTTP_USER_AGENT:
                        if (!HttpRequestUserAgent.IsValid(parameters[i + 1]))
                        {
                            m_log.LogWarning("[{0}]: request from item {1} refused: {2}",
                                m_name, itemID, HttpRequestUserAgent.InvalidMessage);
                            return UUID.Zero;
                        }
                        htc.HttpUserAgent = parameters[i + 1];
                        break;

                    case (int)HttpRequestConstants.HTTP_ACCEPT:
                        if (!HttpRequestMimeType.IsValid(parameters[i + 1]))
                        {
                            m_log.LogWarning("[{0}]: request from item {1} refused: HTTP_ACCEPT is not a valid media type",
                                m_name, itemID);
                            return UUID.Zero;
                        }
                        htc.HttpAccept.Add(parameters[i + 1]);
                        break;
                }
            }
        }

        htc.RequestModule = this;
        htc.LocalID = localID;
        htc.ItemID = itemID;
        htc.Url = url;
        htc.ReqID = reqID;
        htc.OutboundBody = body;
        htc.Headers = headers;

        lock (m_mainLock)
            m_pendingRequests.Add(reqID, htc);

        htc.Process();
        return reqID;
    }

    /// <summary>
    /// Would a caller to this module be allowed to make a request to the given URL?
    /// </summary>
    /// <returns></returns>
    public bool CheckAllowed(Uri url)
    {
        return m_outboundUrlFilter.CheckAllowed(url);
    }

    /// <summary>
    /// The connect step of the shared clients: only to an address the current filter allows.
    /// </summary>
    private static ValueTask<Stream> ConnectToAllowedAddress(SocketsHttpConnectionContext context, CancellationToken cancellationToken)
    {
        return m_outboundUrlFilter.ConnectToAllowedAddress(context, cancellationToken);
    }

    public void StopHttpRequest(uint localID, UUID m_itemID)
    {
        List<UUID> toremove = new();
        lock (m_mainLock)
        {
            foreach (HttpRequestClass tmpReq in m_pendingRequests.Values)
            {
                if(m_itemID.Equals(tmpReq.ItemID))
                {
                    tmpReq.Stop();
                    toremove.Add(tmpReq.ReqID);
                }
            }
            foreach(UUID id in toremove)
                m_pendingRequests.Remove(id);
        }
        if (m_RequestsThrottle.TryGetValue(localID, out ThrottleData th))
        {
            if (th.control + m_primOwnerPerSec * (Util.GetTimeStamp() - th.lastTime) >= m_primBurst)
                m_RequestsThrottle.TryRemove(localID, out _);
        }
    }

    /*
    * TODO
    * Not sure how important ordering is is here - the next first
    * one completed in the list is returned, based soley on its list
    * position, not the order in which the request was started or
    * finished.  I thought about setting up a queue for this, but
    * it will need some refactoring and this works 'enough' right now
    */
    public void GotCompletedRequest(HttpRequestClass req)
    {
        lock (m_mainLock)
        {
            m_pendingRequests.Remove(req.ReqID);
            if (!req.Removed)
                m_CompletedRequests.Enqueue(req);
        }
    }

    public IHttpServiceRequest GetNextCompletedRequest()
    {
        if(m_CompletedRequests.TryDequeue(out HttpRequestClass req))
            return req;

        return null;
    }

    public void RemoveCompletedRequest(UUID reqId)
    {
        lock (m_mainLock)
        {
            if (m_pendingRequests.TryGetValue(reqId, out HttpRequestClass tmpReq))
            {
                tmpReq.Stop();
                m_pendingRequests.Remove(reqId);
            }
        }
    }

    #endregion
}

public class HttpRequestClass : IHttpServiceRequest
{
    private static readonly string[] s_wellKnownContentHeaders = {
        "Content-Disposition",
        "Content-Encoding",
        "Content-Language",
        "Content-Length",
        "Content-Location",
        "Content-MD5",
        "Content-Range",
        "Content-Type",
        "Expires",
        "Last-Modified"
    };

    private bool IsWellKnownContentHeader(string header)
    {
        foreach (string contentHeaderName in s_wellKnownContentHeaders)
        {
            if (string.Equals(header, contentHeaderName, StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }
    private void AddHeader(string headerName, string value, HttpRequestMessage request)
    {
        if (IsWellKnownContentHeader(headerName))
        {
            request.Content ??= new ByteArrayContent(Array.Empty<byte>());
            request.Content.Headers.TryAddWithoutValidation(headerName, value);
        }
        else
            request.Headers.TryAddWithoutValidation(headerName, value);
    }

    /// <summary>
    /// Module that made this request.
    /// </summary>
    public HttpRequestModule RequestModule { get; set; }

    public bool HttpVerifyCert = true;
    public bool Removed;

    // Parameter members and default values
    public int HttpBodyMaxLen = 2048;
    public string HttpMethod  = "GET";
    public string HttpMIMEType = "text/plain;charset=utf-8";

    public bool HttpPragmaNoCache = false;

    /// <summary>HTTP_USER_AGENT: added to the User-Agent the simulator sends.</summary>
    public string HttpUserAgent;

    /// <summary>HTTP_ACCEPT, one entry for each time it was given. Empty: any type is taken, as without it.</summary>
    public readonly List<string> HttpAccept = new();

    // Request info
    public bool Finished { get; }
    public UUID ReqID { get; set; }
    public UUID ItemID {  get; set;}
    public uint LocalID { get; set;}

    /// <summary>
    /// Number of HTTP redirects that this request has been through.
    /// </summary>
    public int Redirects { get; private set; }

    /// <summary>
    /// Maximum number of HTTP redirects allowed for this request.
    /// </summary>
    public int MaxRedirects { get; set; } = 10;

    public string OutboundBody;
    public string ResponseBody { get; set; }
    public Dictionary<string, string> Headers;
    public int Status { get; set; }
    public int BodyTruncatedAt { get; set; } = -1;
    public string Url;

    public void Process()
    {
        JobEngine jobEngine = HttpRequestModule.m_jobEngine;
        if (jobEngine is not null && !jobEngine.QueueJob("", SendRequest))
        {
            // The queue is full. The script holds this request's key, so it is owed an http_response like any other.
            Status = 499;
            ResponseBody = "Too many requests are waiting to be sent";
            RequestModule.GotCompletedRequest(this);
        }
    }

    private bool IsRedirect =>
        Status == (int)HttpStatusCode.MovedPermanently ||
        Status == (int)HttpStatusCode.Found ||
        Status == (int)HttpStatusCode.SeeOther ||
        Status == (int)HttpStatusCode.TemporaryRedirect;

    /// <summary>
    /// Is the response's Content-Type one the script named with HTTP_ACCEPT? "type/*" names every subtype. Parameters
    /// such as the character set are not compared.
    /// </summary>
    private bool IsAcceptedType(HttpResponseMessage response)
    {
        if (HttpAccept.Count == 0)
            return true;

        string type = response.Content?.Headers.ContentType?.MediaType;
        if (type is null)
            return true;    // no Content-Type: SL treats the body as text

        foreach (string accept in HttpAccept)
        {
            string wanted = accept.Split(';')[0].Trim();
            if (wanted == "*/*" || wanted.Equals(type, StringComparison.OrdinalIgnoreCase) ||
                    (wanted.EndsWith("/*") && type.StartsWith(wanted[..^1], StringComparison.OrdinalIgnoreCase)))
                return true;
        }
        return false;
    }

    public void SendRequest()
    {
        if (Removed)
             return;

        HttpResponseMessage responseMessage = null;
        HttpRequestMessage request = null;
        try
        {
            HttpClient client = RequestModule.GetHttpClient(HttpVerifyCert);
            request = new (new HttpMethod(HttpMethod), Url);

            int datalen;
            if (!string.IsNullOrEmpty(OutboundBody))
            {
                byte[] data = Util.UTF8.GetBytes(OutboundBody);
                datalen = data.Length;
                request.Content = new ByteArrayContent(data);
            }
            else
                datalen = -1;

            foreach (KeyValuePair<string, string> entry in Headers)
                AddHeader(entry.Key, entry.Value, request);

            if (HttpUserAgent is not null)
            {
                // SL: "The user agent value is appended to the one generated by LSL itself."
                Headers.TryGetValue("User-Agent", out string own);
                request.Headers.Remove("User-Agent");
                request.Headers.TryAddWithoutValidation("User-Agent",
                    string.IsNullOrEmpty(own) ? HttpUserAgent : own + " " + HttpUserAgent);
            }

            if (HttpAccept.Count > 0)
            {
                request.Headers.Remove("Accept");
                request.Headers.TryAddWithoutValidation("Accept", string.Join(", ", HttpAccept));
            }

            if (HttpPragmaNoCache)
                request.Headers.TryAddWithoutValidation("Pragma", "no-cache");

            request.Headers.TransferEncodingChunked = false;
            request.Headers.ConnectionClose = true;

            if (datalen > 0)
            {
                request.Content.Headers.TryAddWithoutValidation("Content-Type", HttpMIMEType);
                request.Content.Headers.TryAddWithoutValidation("Content-Length", datalen.ToString());
            }

            if (Removed)
                return;

            // The client's own timeout ends with the response headers. This one covers the body too: a server that stops
            // part way through it would otherwise hold one of the few workers for as long as it liked.
            using CancellationTokenSource deadline = new(client.Timeout);
            responseMessage = client.Send(request, HttpCompletionOption.ResponseHeadersRead, deadline.Token);

            if (Removed)
                return;

            Status = (int)responseMessage.StatusCode;
            if (!IsRedirect && !IsAcceptedType(responseMessage))
            {
                Status = (int)HttpStatusCode.UnsupportedMediaType;
                ResponseBody = "Unsupported or unknown Content-Type.";
            }
            else if (responseMessage.Content is not null)
            {
                int len;
                if(responseMessage.Content.Headers is not null && responseMessage.Content.Headers.ContentLength is long l)
                    len = (int)l;
                else
                    len = -1;

                CancellationToken bodyDeadline = RequestModule.FailedBodyIsError ? deadline.Token : CancellationToken.None;
                // A synchronous read takes no token: closing the response is what ends it.
                using CancellationTokenRegistration closeAtDeadline =
                    bodyDeadline.Register(static r => ((HttpResponseMessage)r).Dispose(), responseMessage);
                Stream resStream = responseMessage.Content.ReadAsStream(bodyDeadline);
                if(resStream is not null)
                {
                    int maxBytes =  (len < 0  || len > HttpBodyMaxLen) ? HttpBodyMaxLen : len;
                    byte[] buf = new byte[maxBytes];

                    int totalBodyBytes = 0;
                    int count;
                    do
                    {
                        count = resStream.Read(buf, totalBodyBytes, maxBytes - totalBodyBytes);
                        totalBodyBytes += count;
                    } while (count > 0 && totalBodyBytes < maxBytes); // any more data to read?

                    if (totalBodyBytes == HttpBodyMaxLen && (len > HttpBodyMaxLen || (len < 0 && resStream.ReadByte() >= 0)))
                        BodyTruncatedAt = totalBodyBytes;
                    resStream.Dispose();

                    if (totalBodyBytes > 0)
                    {
                        string tempString = Util.UTF8.GetString(buf, 0, totalBodyBytes);
                        ResponseBody = tempString.Replace("\r", "");
                    }
                }
            }
        }
        catch (HttpRequestException e)
        {              
            Status = e.StatusCode is null ? 499 : (int)e.StatusCode;
            ResponseBody = OutboundUrlFilterRefusedException.Unwrap(e).Message;
        }
        //catch (Exception e)
        catch
        {
            // Don't crash on anything else. A body that failed or timed out part way is a failed request, whatever
            // status its headers gave, unless [LL-Functions] HttpFailedBodyIsError is off.
            if (!IsRedirect && (responseMessage is null || RequestModule.FailedBodyIsError))
                Status = 499;
        }
        finally
        {
            if (!Removed)
            {
                // We need to resubmit ?
                if (IsRedirect)
                {
                    if (Redirects >= MaxRedirects)
                    {
                        Status = 499;//.ClientErrorJoker;
                        ResponseBody = "Number of redirects exceeded max redirects";
                        RequestModule.GotCompletedRequest(this);
                    }
                    else if (responseMessage is not null && responseMessage.Headers is not null)
                    {
                        Uri locationUri = responseMessage.Headers.Location;
                        if (locationUri == null)
                        {
                            Status = 499;//ClientErrorJoker;
                            ResponseBody = "HTTP redirect code but no location header";
                            RequestModule.GotCompletedRequest(this);
                        }
                        else
                        {
                            bool validredir = true;
                            if(!locationUri.IsAbsoluteUri)
                            {
                                Uri reqUri = responseMessage.RequestMessage.RequestUri;
                                string newloc = reqUri.Scheme +"://" + reqUri.DnsSafeHost + ":" +
                                    reqUri.Port +"/" + locationUri.OriginalString;
                                if (!Uri.TryCreate(newloc, UriKind.RelativeOrAbsolute, out locationUri))
                                {
                                    Status = 499;//ClientErrorJoker;
                                    ResponseBody = "HTTP redirect code but invalid location header";
                                    RequestModule.GotCompletedRequest(this);
                                    validredir = false;
                                }
                            }
                            if(validredir)
                            {
                                if (!RequestModule.CheckAllowed(locationUri))
                                {
                                    Status = 499;//ClientErrorJoker;
                                    ResponseBody = "URL from HTTP redirect blocked: " + locationUri.AbsoluteUri;
                                    RequestModule.GotCompletedRequest(this);
                                }
                                else
                                {
                                    Status = 0;
                                    Url = locationUri.AbsoluteUri;
                                    Redirects++;
                                    ResponseBody = null;
                                    BodyTruncatedAt = -1;

                                    //m_log.LogDebug("Redirecting to [{0}]", Url);

                                    Process();
                                }
                            }
                            else
                            {
                                Status = 499;//ClientErrorJoker;
                                ResponseBody = "HTTP redirect code but invalid location header";
                                RequestModule.GotCompletedRequest(this);
                            }
                        }
                    }
                }
                else
                {
                    if(Status == 0)
                        Status = 499;

                    ResponseBody ??= string.Empty;
                    RequestModule.GotCompletedRequest(this);
                }
            }
            responseMessage?.Dispose();
            request?.Dispose();
        }
    }

    public void Stop()
    {
        Removed = true;
    }
}
