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
using System.Collections.Concurrent;
using System.Globalization;
using System.IO.Compression;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Reflection;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Xml;
using OSHttpServer;
using tinyHTTPListener = OSHttpServer.OSHttpListener;
using Nwc.XmlRpc;
using OpenSim.Framework.Monitoring;
using OpenMetaverse.StructuredData;

using Microsoft.Extensions.Logging;
using OpenSim.Framework;

namespace OpenSim.Framework.Servers.HttpServer;

public class BaseHttpServer : IHttpServer
{
    private static readonly ILogger m_log = LoggerProvider.CreateLogger(MethodBase.GetCurrentMethod().DeclaringType);
    private readonly HttpServerLogWriter httpserverlog = new HttpServerLogWriter();
    private static readonly Encoding UTF8NoBOM = new System.Text.UTF8Encoding(false);
    public static PollServiceRequestManager m_pollServiceManager;
    private static readonly object m_generalLock = new object();
    private string HTTP404;

    /// <summary>
    /// This is a pending websocket request before it got an sucessful upgrade response.
    /// The consumer must call handler.HandshakeAndUpgrade() to signal to the handler to
    /// start the connection and optionally provide an origin authentication method.
    /// </summary>
    /// <param name="servicepath"></param>
    /// <param name="handler"></param>
    public delegate void WebSocketRequestDelegate(string servicepath, WebSocketHttpServerHandler handler);

    /// <summary>
    /// Gets or sets the debug level.
    /// </summary>
    /// <value>
    /// See MainServer.DebugLevel.
    /// </value>
    public int DebugLevel { get; set; }

    /// <summary>
    /// Request number for diagnostic purposes.
    /// </summary>
    /// <remarks>
    /// This is an internal number.  In some debug situations an external number may also be supplied in the
    /// opensim-request-id header but we are not currently logging this.
    /// </remarks>
    public int RequestNumber { get; private set; }

    /// <summary>
    /// Statistic for holding number of requests processed.
    /// </summary>
    private Stat m_requestsProcessedStat;

    public volatile bool HTTPDRunning = false;

    protected tinyHTTPListener m_httpListener;
    protected Dictionary<string, XmlRpcMethod> m_rpcHandlers        = new Dictionary<string, XmlRpcMethod>();
    protected Dictionary<string, JsonRPCMethod> jsonRpcHandlers     = new Dictionary<string, JsonRPCMethod>();
    protected Dictionary<string, bool> m_rpcHandlersKeepAlive       = new Dictionary<string, bool>();
    protected DefaultLLSDMethod m_defaultLlsdHandler = null; // <--   Moving away from the monolithic..  and going to /registered/
    protected Dictionary<string, LLSDMethod> m_llsdHandlers         = new Dictionary<string, LLSDMethod>();
    protected Dictionary<string, GenericHTTPMethod> m_HTTPHandlers  = new Dictionary<string, GenericHTTPMethod>();
    //protected Dictionary<string, IHttpAgentHandler> m_agentHandlers = new Dictionary<string, IHttpAgentHandler>();
    protected ConcurrentDictionary<string, PollServiceEventArgs> m_pollHandlers = new ConcurrentDictionary<string, PollServiceEventArgs>();
    protected ConcurrentDictionary<string, PollServiceEventArgs> m_pollHandlersVarPath = new ConcurrentDictionary<string, PollServiceEventArgs>();
    protected ConcurrentDictionary<string, WebSocketRequestDelegate> m_WebSocketHandlers = new ConcurrentDictionary<string, WebSocketRequestDelegate>();

    protected ConcurrentDictionary<string, IRequestHandler> m_streamHandlers = new ConcurrentDictionary<string, IRequestHandler>();
    protected ConcurrentDictionary<string, ISimpleStreamHandler> m_simpleStreamHandlers = new ConcurrentDictionary<string, ISimpleStreamHandler>();
    protected ConcurrentDictionary<string, ISimpleStreamHandler> m_simpleStreamVarPath = new ConcurrentDictionary<string, ISimpleStreamHandler>();
    protected ConcurrentDictionary<string, SimpleStreamMethod> m_indexPHPmethods = new ConcurrentDictionary<string, SimpleStreamMethod>();
    protected ConcurrentDictionary<string, SimpleStreamMethod> m_globalMethods = new ConcurrentDictionary<string, SimpleStreamMethod>();

    protected IRequestHandler m_RootDefaultGET = null; // default method for root path. does override rpc xml and json, and old llsd login

    protected uint m_port;
    protected bool m_ssl;
    private X509Certificate2 m_cert;
    private volatile HttpsCertificate m_certificate;
    private HttpsCertificateFiles m_certificateFiles;
    private Timer m_certificateTimer;
    private string m_certificateProblem;
    private DateTime m_expiryWarned;
    protected string m_SSLCommonName = "";
    protected RemoteCertificateValidationCallback m_certificateValidationCallback = null;

    protected IPAddress m_listenIPAddress = IPAddress.Any;

    public string Protocol
    {
        get { return m_ssl ? "https://" : "http://"; }
    }

    public uint SSLPort
    {
        get { return m_port; }
    }

    public string SSLCommonName
    {
        get { return m_SSLCommonName; }
    }

    public uint Port
    {
        get { return m_port; }
    }

    public bool UseSSL
    {
        get { return m_ssl; }
    }

    public IPAddress ListenIPAddress
    {
        get { return m_listenIPAddress; }
        set { m_listenIPAddress = value; }
    }

    public BaseHttpServer(uint port)
    {
        m_port = port;
        SetHTTP404();
    }

    public BaseHttpServer(uint port, bool ssl, string CN, string CPath, string CPass)
        : this(port, ssl, CN, new HttpsCertificateFiles(CPath, null, CPass))
    {
    }

    public BaseHttpServer(uint port, bool ssl, string CN, HttpsCertificateFiles certificate)
    {
        m_port = port;
        if (ssl)
        {
            if (string.IsNullOrEmpty(certificate.Path))
                throw new Exception("invalid main http server cert path");

            if (Uri.CheckHostName(CN) == UriHostNameType.Unknown)
                throw new Exception("invalid main http server CN (ExternalHostName)");

            m_ssl = true;
            m_certificateFiles = certificate;
            LoadCertificate();

            if (!CheckSSLCertHost(CN))
                throw new Exception($"invalid main http server CN (ExternalHostName): the certificate is for {m_certificate}, not for {CN}");

            m_SSLCommonName = CN;

            if (!m_certificate.Proves(CN))
                m_log.LogWarning("The certificate is for {0}. Clients that check names refuse it for {1}", m_certificate, CN);

            if (m_certificate.IsSelfSigned)
                m_log.LogWarning("Self signed certificate. Clients need to allow this (some viewers debug option NoVerifySSLcert must be set to true");
        }
        else
            m_ssl = false;

        SetHTTP404();
    }

    public BaseHttpServer(uint port, bool ssl, string CPath, string CPass)
        : this(port, ssl, new HttpsCertificateFiles(CPath, null, CPass))
    {
    }

    public BaseHttpServer(uint port, bool ssl, HttpsCertificateFiles certificate)
    {
        m_port = port;
        if (ssl)
        {
            m_certificateFiles = certificate;
            LoadCertificate();
            if (m_certificate.IsSelfSigned)
                m_log.LogWarning("Self signed certificate. Http clients need to allow this");
            m_ssl = true;
        }
        else
            m_ssl = false;

        SetHTTP404();
    }

    public RemoteCertificateValidationCallback CertificateValidationCallback
    {
        set { m_certificateValidationCallback = value; }
    }

    /// <summary>The certificate the server proves itself with to clients that use HTTPS, null if it takes HTTP only.</summary>
    public HttpsCertificate Certificate => m_certificate;

    /// <summary>
    /// Lets an HTTP server take HTTPS on the same port as well. Its address stays http://. To be called before
    /// <see cref="Start()"/>. A certificate that cannot be used is logged, and the server takes HTTP only.
    /// </summary>
    /// <param name="certificate">Null for none.</param>
    public void AcceptHttpsToo(HttpsCertificateFiles certificate)
    {
        if (certificate is null || m_ssl)
            return;

        try
        {
            m_certificateFiles = certificate;
            LoadCertificate();
            _ = m_certificate.Context;
        }
        catch (Exception e)
        {
            m_log.LogError("[BASE HTTP SERVER]: Port {0} takes HTTP only, the certificate at {1} cannot be used: {2}",
                m_port, certificate.Path, (e.InnerException ?? e).Message);
            m_certificateFiles = null;
            m_certificate = null;
            m_cert = null;
        }
    }

    private void LoadCertificate()
    {
        try
        {
            m_certificate = m_certificateFiles.Read();
            m_cert = m_certificate.Certificate;
            if (!m_certificate.IsSelfSigned && !m_certificate.HasIssuer)
                m_log.LogWarning("[BASE HTTP SERVER]: {0} holds the server's certificate without the one of the authority that signed it. "
                    + "Many clients refuse that: use the file with the whole chain (fullchain.pem)", m_certificateFiles.Path);
        }
        catch (Exception e)
        {
            throw new Exception("SSL cert load error", e);
        }
    }

    /// <summary>
    /// Takes the certificate from its files again, if it was renewed. Connections made from now on get the new one.
    /// Files that cannot be used, as while they are being replaced, leave the certificate as it is.
    /// </summary>
    /// <returns>Whether there was another certificate.</returns>
    public bool ReloadCertificate()
    {
        if (m_certificateFiles is null)
            return false;

        lock (m_certificateFiles)
            return TakeCertificateAgain();
    }

    private bool TakeCertificateAgain()
    {
        try
        {
            HttpsCertificate renewed = m_certificateFiles.Read();
            if (renewed.Fingerprint == m_certificate.Fingerprint)
            {
                m_certificateProblem = null;
                return false;
            }

            RefuseIfWorse(renewed);
            _ = renewed.Context;

            // Not refused: authorities get new roots, which this machine may not know yet
            if (renewed.EndsBeforeAnAuthority && !m_certificate.EndsBeforeAnAuthority)
                m_log.LogWarning("[BASE HTTP SERVER]: This machine does not know the authority of the new certificate on port {0}. "
                    + "If clients refuse it, look whether the file has the whole chain", m_port);

            // Not refused: when a host is given up, the others still need the new certificate
            string[] dropped = m_certificate.NamesMissingIn(renewed);
            if (dropped.Length > 0)
                m_log.LogWarning("[BASE HTTP SERVER]: The new certificate on port {0} is no longer for {1}", m_port, string.Join(", ", dropped));

            m_certificate = renewed;
            m_cert = renewed.Certificate;
            m_certificateProblem = null;
            m_expiryWarned = default;
            m_log.LogInformation("[BASE HTTP SERVER]: New certificate on port {0}: {1}", m_port, renewed);
            return true;
        }
        catch (Exception e)
        {
            // Once, not at every look at the files
            if (m_certificateProblem != e.Message)
                m_log.LogError("[BASE HTTP SERVER]: Cannot use the certificate now at {0} for port {1}, keeping the one in use ({2}): {3}",
                    m_certificateFiles.Path, m_port, m_certificate, e.Message);
            m_certificateProblem = e.Message;
            return false;
        }
    }

    /// <summary>Throws when clients that accept the certificate in use would refuse this one.</summary>
    private void RefuseIfWorse(HttpsCertificate renewed)
    {
        if (DateTime.UtcNow > renewed.ExpiresUtc)
            throw new InvalidOperationException($"it has run out: {renewed}");
        if (DateTime.UtcNow < renewed.Certificate.NotBefore.ToUniversalTime())
            throw new InvalidOperationException($"it is not valid before {renewed.Certificate.NotBefore.ToUniversalTime():u}");
        if (renewed.IsSelfSigned && !m_certificate.IsSelfSigned)
            throw new InvalidOperationException("it is self signed, and the one in use is not");
        if (m_certificate.HasIssuer && !renewed.HasIssuer && !renewed.IsSelfSigned)
            throw new InvalidOperationException("the certificate of the authority that signed it is missing");
        X509ChainStatusFlags faults = renewed.Faults & ~m_certificate.Faults;
        if (faults != X509ChainStatusFlags.NoError)
            throw new InvalidOperationException($"clients would refuse it or one on the way to the authority that signed it ({faults})");

        bool sameHost = m_SSLCommonName.Length == 0
            ? renewed.SharesNameWith(m_certificate)
            : renewed.Proves(m_SSLCommonName) || (renewed.Covers(m_SSLCommonName) && !m_certificate.Proves(m_SSLCommonName));
        if (!sameHost)
            throw new InvalidOperationException($"it is for {renewed}, not for {(m_SSLCommonName.Length == 0 ? m_certificate : m_SSLCommonName)}");
    }

    /// <summary>How often a running server looks for a renewed certificate.</summary>
    public TimeSpan CertificateInterval { get; set; } = TimeSpan.FromMinutes(1);

    private void WatchCertificate()
    {
        ReloadCertificate();
        WarnOfExpiry();
    }

    private void WarnOfExpiry()
    {
        // By now a renewal is overdue: certbot renews when a third of the time is left
        HttpsCertificate current = m_certificate;
        TimeSpan left = current.ExpiresUtc - DateTime.UtcNow;
        TimeSpan lifetime = current.ExpiresUtc - current.Certificate.NotBefore.ToUniversalTime();
        if (left < lifetime / 6 && DateTime.UtcNow - m_expiryWarned > TimeSpan.FromDays(1))
        {
            m_expiryWarned = DateTime.UtcNow;
            m_log.LogWarning("[BASE HTTP SERVER]: The certificate on port {0} {1}: {2}",
                m_port, left > TimeSpan.Zero ? "was not renewed and runs out soon" : "has run out, clients refuse it", current);
        }
    }

    public bool CheckSSLCertHost(string hostname) => m_certificate is not null && m_certificate.Covers(hostname);

    /// <summary>
    /// Add a stream handler to the http server.  If the handler already exists, then nothing happens.
    /// </summary>
    /// <param name="handler"></param>
    public void AddStreamHandler(IRequestHandler handler)
    {
        if(handler.Path.Equals("/"))
        {
            if(handler.HttpMethod.Equals("GET"))
                m_RootDefaultGET = handler;

            return;
        }

        string handlerKey = GetHandlerKey(handler.HttpMethod, handler.Path);
        // m_log.LogDebug("[BASE HTTP SERVER]: Adding handler key {0}", handlerKey);
        m_streamHandlers.TryAdd(handlerKey, handler);
    }

    public void AddGenericStreamHandler(IRequestHandler handler)
    {
        if(string.IsNullOrWhiteSpace(handler.Path))
            return;

        // m_log.LogDebug("[BASE HTTP SERVER]: Adding handler key {0}", handlerKey);
        m_streamHandlers.TryAdd(handler.Path, handler);
    }

    public void AddSimpleStreamHandler(ISimpleStreamHandler handler, bool varPath = false)
    {
        if (varPath)
            m_simpleStreamVarPath.TryAdd(handler.Path, handler);
        else
            m_simpleStreamHandlers.TryAdd(handler.Path, handler);
    }

    public void AddWebSocketHandler(string servicepath, WebSocketRequestDelegate handler)
    {
        m_WebSocketHandlers.TryAdd(servicepath, handler);
    }

    public void RemoveWebSocketHandler(string servicepath)
    {
        m_WebSocketHandlers.TryRemove(servicepath, out _);
    }

    public List<string> GetStreamHandlerKeys()
    {
        return new List<string>(m_streamHandlers.Keys);
    }

    public List<string> GetSimpleStreamHandlerKeys()
    {
        List<string> ssh = new List<string>(m_simpleStreamHandlers.Keys);
        ssh.AddRange(new List<string>(m_simpleStreamVarPath.Keys));
        return ssh;
    }

    public List<string> GetIndexPHPHandlerKeys()
    {
        return new List<string>(m_indexPHPmethods.Keys);
    }

    public List<string> GetGLobalMethodsKeys()
    {
        return new List<string>(m_globalMethods.Keys);
    }

    private static string GetHandlerKey(string httpMethod, string path)
    {
        return httpMethod + ":" + path;
    }

    public bool AddXmlRPCHandler(string method, XmlRpcMethod handler)
    {
        return AddXmlRPCHandler(method, handler, true);
    }

    public bool AddXmlRPCHandler(string method, XmlRpcMethod handler, bool keepAlive)
    {
        lock (m_rpcHandlers)
        {
            m_rpcHandlers[method] = handler;
            m_rpcHandlersKeepAlive[method] = keepAlive; // default
        }
        return true;
    }

    public XmlRpcMethod GetXmlRPCHandler(string method)
    {
        lock (m_rpcHandlers)
        {
            return m_rpcHandlers.TryGetValue(method, out XmlRpcMethod xm) ? xm : null;
        }
    }

    public bool TryGetXmlRPCHandler(string method, out XmlRpcMethod handler)
    {
        lock (m_rpcHandlers)
        {
            return m_rpcHandlers.TryGetValue(method, out handler);
        }
    }

    public List<string> GetXmlRpcHandlerKeys()
    {
        lock (m_rpcHandlers)
            return new List<string>(m_rpcHandlers.Keys);
    }

    // JsonRPC
    public bool AddJsonRPCHandler(string method, JsonRPCMethod handler)
    {
        lock(jsonRpcHandlers)
        {
            return jsonRpcHandlers.TryAdd(method, handler);
        }
    }

    public JsonRPCMethod GetJsonRPCHandler(string method)
    {
        lock (jsonRpcHandlers)
        {
            return jsonRpcHandlers.TryGetValue(method, out JsonRPCMethod jm) ? jm : null;
        }
    }

    public List<string> GetJsonRpcHandlerKeys()
    {
        lock (jsonRpcHandlers)
            return new List<string>(jsonRpcHandlers.Keys);
    }

    public bool AddHTTPHandler(string methodName, GenericHTTPMethod handler)
    {
        //m_log.LogDebug("[BASE HTTP SERVER]: Registering {0}", methodName);
        lock (m_HTTPHandlers)
        {
            return m_HTTPHandlers.TryAdd(methodName, handler);
        }
    }

    public List<string> GetHTTPHandlerKeys()
    {
        lock (m_HTTPHandlers)
            return new List<string>(m_HTTPHandlers.Keys);
    }

    public bool AddPollServiceHTTPHandler(string url, PollServiceEventArgs args)
    {
        return m_pollHandlers.TryAdd(url, args);
    }

    public bool AddPollServiceHTTPHandler(PollServiceEventArgs args)
    {
        return m_pollHandlers.TryAdd(args.Url, args);
    }

    public bool AddPollServiceHTTPHandlerVarPath(PollServiceEventArgs args)
    {
        return m_pollHandlersVarPath.TryAdd(args.Url, args);
    }

    public List<string> GetPollServiceHandlerKeys()
    {
        List<string> s = new List<string>(m_pollHandlers.Keys);
        s.AddRange(m_pollHandlersVarPath.Keys);
        return s;
    }

    public bool AddLLSDHandler(string path, LLSDMethod handler)
    {
        lock (m_llsdHandlers)
        {
            return m_llsdHandlers.TryAdd(path, handler);
        }
    }

    public List<string> GetLLSDHandlerKeys()
    {
        lock (m_llsdHandlers)
            return new List<string>(m_llsdHandlers.Keys);
    }

    public bool SetDefaultLLSDHandler(DefaultLLSDMethod handler)
    {
        m_defaultLlsdHandler = handler;
        return true;
    }

    public void AddIndexPHPMethodHandler(string key, SimpleStreamMethod sh)
    {
        m_indexPHPmethods.TryAdd(key, sh);
    }

    public void RemoveIndexPHPMethodHandler(string key)
    {
        m_indexPHPmethods.TryRemove(key, out _);
    }

    public SimpleStreamMethod TryGetIndexPHPMethodHandler(string key)
    {
        if (!string.IsNullOrWhiteSpace(key) && m_indexPHPmethods.TryGetValue(key, out SimpleStreamMethod sh))
            return sh;
        return null;
    }

    public void AddGlobalMethodHandler(string key, SimpleStreamMethod sh)
    {
        m_globalMethods.TryAdd(key, sh);
    }

    public void RemoveGlobalPMethodHandler(string key)
    {
        m_globalMethods.TryRemove(key, out _);
    }

    public bool TryGetGlobalMethodHandler(string key, out SimpleStreamMethod sh)
    {
        if(string.IsNullOrWhiteSpace(key))
        {
            sh = null;
            return false;
        }
        return m_globalMethods.TryGetValue(key, out sh);
    }

    public void OnRequest(object source, RequestEventArgs args)
    {
        RequestNumber++;
        try
        {
            IHttpRequest request = args.Request;
            OSHttpRequest osRequest = new OSHttpRequest(request);

            if(m_WebSocketHandlers.TryGetValue(osRequest.RawUrl, out WebSocketRequestDelegate dWebSocketRequestDelegate))
            {
                dWebSocketRequestDelegate?.Invoke(osRequest.Url.AbsolutePath, new WebSocketHttpServerHandler(osRequest, 8192));
                return;
            }

            if (TryGetPollServiceHTTPHandler(Util.TrimEndSlash(request.UriPath), out PollServiceEventArgs psEvArgs))
            {
                psEvArgs.RequestsReceived++;
                PollServiceHttpRequest psreq = new PollServiceHttpRequest(psEvArgs, request);
                if(psEvArgs.Request is null)
                    m_pollServiceManager.Enqueue(psreq);
                else
                {
                    OSHttpResponse resp = psEvArgs.Request.Invoke(psreq.RequestID, osRequest);
                    if(resp is null)
                        m_pollServiceManager.Enqueue(psreq);
                    else
                        resp.Send();
                }
                psreq = null;
            }
            else
            {
                HandleRequest(osRequest, new OSHttpResponse(osRequest));
            }
        }
        catch (Exception e)
        {
            m_log.LogError($"[BASE HTTP SERVER]: OnRequest() failed: {e.Message}");
        }
    }

    /// <summary>
    /// This methods is the start of incoming HTTP request handling.
    /// </summary>
    /// <param name="request"></param>
    /// <param name="response"></param>
    public virtual void HandleRequest(OSHttpRequest request, OSHttpResponse response)
    {
        int requestStartTick = Environment.TickCount;
        int requestEndTick = requestStartTick;

        IRequestHandler requestHandler = null;
        byte[] responseData = null;

        try
        {
            // OpenSim.Framework.WebUtil.OSHeaderRequestID
            // if (request.Headers["opensim-request-id"] != null)
            //  reqnum = String.Format("{0}:{1}",request.RemoteIPEndPoint,request.Headers["opensim-request-id"]);
            // m_log.LogDebug("[BASE HTTP SERVER]: <{0}> handle request for {1}",reqnum,request.RawUrl);

            Culture.SetCurrentCulture();

            if (request.HttpMethod.Equals("OPTIONS"))
            {
                //need to check this
                response.AddHeader("Access-Control-Allow-Origin", "*");
                response.AddHeader("Access-Control-Allow-Methods", "GET, POST, DELETE, PUT, OPTIONS");
                response.AddHeader("Access-Control-Allow-Headers", "Content-Type");
                response.StatusCode = (int)HttpStatusCode.OK;

                if (request.InputStream is not null && request.InputStream.CanRead)
                    request.InputStream.Dispose();

                requestEndTick = Environment.TickCount;
                responseData = response.RawBuffer;
                response.Send();
                return;
            }

            if (request.UriPath.Equals("/"))
            {
                response.StatusCode = (int)HttpStatusCode.NotFound; // default

                if (m_RootDefaultGET is not null && request.HttpMethod.Equals("GET"))
                {
                    if(m_RootDefaultGET is IStreamedRequestHandler isrh)
                    {
                        response.RawBuffer = isrh.Handle(request.UriPath, request.InputStream, request, response);
                        response.StatusCode = (int)HttpStatusCode.OK;
                    }
                    if (request.InputStream is not null && request.InputStream.CanRead)
                        request.InputStream.Dispose();

                    requestEndTick = Environment.TickCount;
                    responseData = response.RawBuffer;
                    response.Send();
                    return;
                }

                switch (request.ContentType)
                {
                    case "application/json-rpc":
                    {
                        if (DebugLevel >= 3)
                            LogIncomingToContentTypeHandler(request);

                        HandleJsonRpcRequests(request, response);
                        break;
                    }

                    case "application/llsd+xml":
                    {
                        HandleLLSDLogin(request, response);
                        break;
                    }
                    default: // not sure about xmlrpc content type coerence at this point
                    { 
                        // let legacy datasnapshot work
                        if(request.QueryString.Count > 0 && request.QueryAsDictionary.TryGetValue("method", out string method))
                        {
                            if(TryGetGlobalMethodHandler(method, out SimpleStreamMethod sm))
                            {
                                sm?.Invoke(request, response);
                                break;
                            }
                        }

                        if (DebugLevel >= 3)
                            LogIncomingToXmlRpcHandler(request);

                        HandleXmlRpcRequests(request, response);
                        break;
                    }
                }

                if (request.InputStream is not null && request.InputStream.CanRead)
                    request.InputStream.Dispose();

                requestEndTick = Environment.TickCount;
                responseData = response.RawBuffer;
                response.Send();
                return;
            }

            string path = Util.TrimEndSlash(request.UriPath);

            if (TryGetSimpleStreamHandler(path, out ISimpleStreamHandler hdr))
            {
                if (DebugLevel >= 3)
                    LogIncomingToStreamHandler(request, hdr);

                hdr.Handle(request, response);
                if (request.InputStream is not null && request.InputStream.CanRead)
                    request.InputStream.Dispose();

                requestEndTick = Environment.TickCount;
                responseData = response.RawBuffer;
                response.Send();
                return;
            }

            string handlerKey = GetHandlerKey(request.HttpMethod, path);
            byte[] buffer = null;

            if (TryGetStreamHandler(handlerKey, out requestHandler))
            {
                if (DebugLevel >= 3)
                    LogIncomingToStreamHandler(request, requestHandler);

                response.ContentType = requestHandler.ContentType; // Lets do this defaulting before in case handler has varying content type.

                if (requestHandler is IStreamedRequestHandler streamedRequestHandler)
                {
                    buffer = streamedRequestHandler.Handle(path, request.InputStream, request, response);
                }
                else if (requestHandler is IGenericHTTPHandler HTTPRequestHandler)
                {
                    //m_log.LogDebug("[BASE HTTP SERVER]: Found Caps based HTTP Handler");

                    string requestBody;
                    Encoding encoding = Encoding.UTF8;
                    using(StreamReader reader = new StreamReader(request.InputStream, encoding))
                        requestBody = reader.ReadToEnd();

                    Hashtable keysvals = new Hashtable();
                    Hashtable headervals = new Hashtable();
                    //string host = String.Empty;

                    string[] querystringkeys = request.QueryString.AllKeys;
                    string[] rHeaders = request.Headers.AllKeys;

                    foreach (string queryname in querystringkeys)
                    {
                        keysvals.Add(queryname, request.QueryString[queryname]);
                    }

                    foreach (string headername in rHeaders)
                    {
                        //m_log.LogWarning("[HEADER]: " + headername + "=" + request.Headers[headername]);
                        headervals[headername] = request.Headers[headername];
                    }

                    keysvals.Add("requestbody", requestBody);
                    keysvals.Add("headers",headervals);
                    //if (keysvals.Contains("method"))
                    //{
                        //m_log.LogWarning("[HTTP]: Contains Method");
                        //string method = (string)keysvals["method"];
                        //m_log.LogWarning("[HTTP]: " + requestBody);
                    //}

                    buffer = DoHTTPGruntWork(HTTPRequestHandler.Handle(path, keysvals), response);
                }
                else
                {
                    IStreamHandler streamHandler = (IStreamHandler)requestHandler;
                    using (MemoryStream memoryStream = new MemoryStream())
                    {
                        streamHandler.Handle(path, request.InputStream, memoryStream, request, response);
                        buffer = memoryStream.ToArray();
                    }
                }
            }
            else
            {
                switch (request.ContentType)
                {
                    case null:
                    case "text/html":
                        if (DebugLevel >= 3)
                            LogIncomingToContentTypeHandler(request);

                        buffer = HandleHTTPRequest(request, response);
                        break;

                    case "application/llsd+xml":
                    case "application/xml+llsd":
                    case "application/llsd+json":
                        if (DebugLevel >= 3)
                            LogIncomingToContentTypeHandler(request);

                        buffer = HandleLLSDRequests(request, response);
                        break;

                    case "text/xml":
                    case "application/xml":
                    case "application/json":
                    default:
                        if (DoWeHaveALLSDHandler(request.RawUrl))
                        {
                            if (DebugLevel >= 3)
                                LogIncomingToContentTypeHandler(request);

                            buffer = HandleLLSDRequests(request, response);
                        }
                        else if (DoWeHaveAHTTPHandler(request.RawUrl))
                        {
                            if (DebugLevel >= 3)
                                LogIncomingToContentTypeHandler(request);

                            buffer = HandleHTTPRequest(request, response);
                        }
                        break;
                }
            }

            if(request.InputStream is not null && request.InputStream.CanRead)
                request.InputStream.Dispose();

            if (buffer is not null)
            {
                if (WebUtil.DebugLevel >= 5)
                {
                    string output = System.Text.Encoding.UTF8.GetString(buffer);
                    WebUtil.LogResponseDetail(RequestNumber, output);
                }

                if (!response.SendChunked && response.ContentLength64 <= 0)
                    response.ContentLength64 = buffer.LongLength;

                //response.OutputStream.Write(buffer, 0, buffer.Length);
                response.RawBufferStart = 0;
                response.RawBufferLen = buffer.Length;
                response.RawBuffer = buffer;
            }

            // Do not include the time taken to actually send the response to the caller in the measurement
            // time.  This is to avoid logging when it's the client that is slow to process rather than the
            // server
            requestEndTick = Environment.TickCount;

            buffer = null;
            responseData = response.RawBuffer;
            response.Send();
        }
        catch (SocketException e)
        {
            // At least on linux, it appears that if the client makes a request without requiring the response,
            // an unconnected socket exception is thrown when we close the response output stream.  There's no
            // obvious way to tell if the client didn't require the response, so instead we'll catch and ignore
            // the exception instead.
            //
            // An alternative may be to turn off all response write exceptions on the HttpListener, but let's go
            // with the minimum first
            m_log.LogWarning($"[BASE HTTP SERVER]: HandleRequest threw {e.Message}.\nNOTE: this may be spurious on Linux");
        }
        catch (IOException e)
        {
            m_log.LogError(e, "[BASE HTTP SERVER]: HandleRequest() threw exception ");
        }
        catch (Exception e)
        {
            m_log.LogError(e, "[BASE HTTP SERVER]: HandleRequest() threw exception ");
            try
            {
                response.StatusCode =(int)HttpStatusCode.InternalServerError;
                responseData = response.RawBuffer;
                response.Send();
            }
            catch {}
        }
        finally
        {
            if(request.InputStream is not null && request.InputStream.CanRead)
                request.InputStream.Close();

            int tickdiff = requestEndTick - requestStartTick;
            if (tickdiff > 3000)
            {
                m_log.LogInformation(
                    "[LOGHTTP] Slow handling of {0} {1} {2} {3} {4} from {5} took {6}ms",
                    RequestNumber,
                    request.HttpMethod,
                    request.RawUrl,
                    requestHandler is null ? "" : requestHandler.Name,
                    requestHandler is null ? "" : requestHandler.Description,
                    request.RemoteIPEndPoint,
                    tickdiff);
            }
            else if (DebugLevel >= 4)
            {
                m_log.LogDebug(
                    "[LOGHTTP] HTTP IN {0} :{1} took {2}ms",
                    RequestNumber,
                    Port,
                    tickdiff);
            }

            if ((DebugLevel >= 5) && (responseData != null))
            {
                string output = Encoding.UTF8.GetString(responseData);
                if (DebugLevel == 5)
                {
                    if (output.Length > WebUtil.MaxRequestDiagLength)
                        output = string.Concat(output.AsSpan(0, WebUtil.MaxRequestDiagLength), "...");
                }
                m_log.LogDebug("[LOGHTTP] RESPONSE {0}: {1}", RequestNumber, output);
            }
        }
    }

    private void LogIncomingToStreamHandler(OSHttpRequest request, IRequestHandler requestHandler)
    {
        m_log.LogDebug(
            "[LOGHTTP] HTTP IN {0} :{1} stream handler {2} {3} {4} {5} from {6}",
            RequestNumber,
            Port,
            request.HttpMethod,
            request.Url.PathAndQuery,
            requestHandler.Name,
            requestHandler.Description,
            request.RemoteIPEndPoint);

        if (DebugLevel >= 5)
            LogIncomingInDetail(request);
    }

    private void LogIncomingToStreamHandler(OSHttpRequest request, ISimpleStreamHandler requestHandler)
    {
        m_log.LogDebug(
            "[LOGHTTP] HTTP IN {0} :{1} stream handler {2} {3} {4} from {5}",
            RequestNumber,
            Port,
            request.HttpMethod,
            request.Url.PathAndQuery,
            requestHandler.Name,
            request.RemoteIPEndPoint);

        if (DebugLevel >= 5)
            LogIncomingInDetail(request);
    }

    private void LogIncomingToContentTypeHandler(OSHttpRequest request)
    {
        m_log.LogDebug(
            "[LOGHTTP] HTTP IN {0} :{1} {2} content type handler {3} {4} from {5}",
            RequestNumber,
            Port,
            string.IsNullOrEmpty(request.ContentType) ? "not set" : request.ContentType,
            request.HttpMethod,
            request.Url.PathAndQuery,
            request.RemoteIPEndPoint);

        if (DebugLevel >= 5)
            LogIncomingInDetail(request);
    }

    private void LogIncomingToXmlRpcHandler(OSHttpRequest request)
    {
        m_log.LogDebug(
            "[LOGHTTP] HTTP IN {0} :{1} assumed generic XMLRPC request {2} {3} from {4}",
            RequestNumber,
            Port,
            request.HttpMethod,
            request.Url.PathAndQuery,
            request.RemoteIPEndPoint);

        if (DebugLevel >= 5)
            LogIncomingInDetail(request);
    }

    private void LogIncomingInDetail(OSHttpRequest request)
    {
        if (request.ContentType == "application/octet-stream")
            return; // never log these; they're just binary data

        Stream inputStream = Util.Copy(request.InputStream);
        Stream innerStream = null;
        try
        {
            if ((request.Headers["Content-Encoding"] == "gzip") || (request.Headers["X-Content-Encoding"] == "gzip"))
            {
                innerStream = inputStream;
                inputStream = new GZipStream(innerStream, System.IO.Compression.CompressionMode.Decompress);
            }

            using (StreamReader reader = new StreamReader(inputStream, Encoding.UTF8))
            {
                string output;

                if (DebugLevel == 5)
                {
                    char[] chars = new char[WebUtil.MaxRequestDiagLength + 1];  // +1 so we know to add "..." only if needed
                    int len = reader.Read(chars, 0, WebUtil.MaxRequestDiagLength + 1);
                    output = new string(chars, 0, Math.Min(len, WebUtil.MaxRequestDiagLength));
                    if (len > WebUtil.MaxRequestDiagLength)
                        output += "...";
                }
                else
                {
                    output = reader.ReadToEnd();
                }

                m_log.LogDebug("[LOGHTTP] {0}", Util.BinaryToASCII(output));
            }
        }
        finally
        {
            if (innerStream != null)
                innerStream.Dispose();
            inputStream.Dispose();
        }
    }

    private bool TryGetStreamHandler(string handlerKey, out IRequestHandler streamHandler)
    {
        if(m_streamHandlers.TryGetValue(handlerKey, out streamHandler))
            return true;

        string bestMatch = null;
        bool hasbest=false;

        lock (m_streamHandlers)
        {
            foreach (string pattern in m_streamHandlers.Keys)
            {
                if (handlerKey.StartsWith(pattern))
                {
                    if (!hasbest || pattern.Length > bestMatch.Length)
                    {
                        bestMatch = pattern;
                        hasbest = true;
                    }
                }
            }
        }
        if (hasbest)
        {
            streamHandler = m_streamHandlers[bestMatch];
            return true;
        }
        streamHandler = null;
        return false;
    }

    private bool TryGetPollServiceHTTPHandler(string handlerKey, out PollServiceEventArgs oServiceEventArgs)
    {
        if(m_pollHandlers.TryGetValue(handlerKey, out oServiceEventArgs))
            return true;

        if(!m_pollHandlersVarPath.IsEmpty && handlerKey.Length >= 45)
        {
            // tuned for lsl requests, the only ones that should reach this, so be strict (/lslhttp/uuid.ToString())
            int indx = handlerKey.IndexOf('/', 44);
            if (indx < 44) //lsl requests
            {
                if(m_pollHandlersVarPath.TryGetValue(handlerKey, out oServiceEventArgs))
                    return true;
            }
            else if(m_pollHandlersVarPath.TryGetValue(handlerKey[..indx], out oServiceEventArgs))
                return true;
        }

        oServiceEventArgs = null;
        return false;
    }

    private bool TryGetHTTPHandler(string handlerKey, out GenericHTTPMethod HTTPHandler)
    {
//            m_log.LogDebug("[BASE HTTP HANDLER]: Looking for HTTP handler for {0}", handlerKey);

        if(m_HTTPHandlers.TryGetValue(handlerKey, out HTTPHandler))
            return true;

        string bestMatch = null;
        bool hasmatch = false;

        lock (m_HTTPHandlers)
        {
            foreach (string pattern in m_HTTPHandlers.Keys)
            {
                if (handlerKey.StartsWith(pattern))
                {
                    if (!hasmatch || pattern.Length > bestMatch.Length)
                    {
                        bestMatch = pattern;
                        hasmatch = true;
                    }
                }
            }
        }
        if (hasmatch)
        {
            HTTPHandler = m_HTTPHandlers[bestMatch];
            return true;
        }

        HTTPHandler = null;
        return false;
    }

    private bool TryGetSimpleStreamHandler(string uripath, out ISimpleStreamHandler handler)
    {
        if(m_simpleStreamHandlers.TryGetValue(uripath, out handler))
            return true;

        // look only for keyword before second slash ( /keyword/someparameter/... )
        handler = null;
        if(uripath.Length < 3)
            return false;
        int indx = uripath.IndexOf('/', 2);
        // A var-path handler also answers its own path, with or without a trailing slash (/keyword, /keyword/):
        // a capability URL is posted to as it was given, and the more path follows only later.
        if(indx < 0)
            return m_simpleStreamVarPath.TryGetValue(uripath, out handler);

        return m_simpleStreamVarPath.TryGetValue(uripath[..indx], out handler);
    }

    /// <summary>
    /// Try all the registered xmlrpc handlers when an xmlrpc request is received.
    /// Sends back an XMLRPC unknown request response if no handler is registered for the requested method.
    /// </summary>
    /// <param name="request"></param>
    /// <param name="response"></param>
    public void HandleXmlRpcRequests(OSHttpRequest request, OSHttpResponse response)
    {
        Stream requestStream = request.InputStream;

        response.StatusCode = (int)HttpStatusCode.NotFound;
        response.KeepAlive = false;

        try
        {
            if (!requestStream.CanRead)
                return;
            if (requestStream.Length == 0)
            {
                requestStream.Dispose();
                return;
            }
        }
        catch
        {
            return;
        }

        Stream innerStream = null;
        try
        {
            if ((request.Headers["Content-Encoding"] == "gzip") || (request.Headers["X-Content-Encoding"] == "gzip"))
            {
                innerStream = requestStream;
                requestStream = new GZipStream(innerStream, CompressionMode.Decompress);
            }
        }
        catch
        {
            if (requestStream.CanRead)
                requestStream.Dispose();
            if (innerStream is not null && innerStream.CanRead)
                innerStream.Dispose();

            response.StatusCode = (int)HttpStatusCode.BadRequest;
            return;
        }

        XmlRpcRequest xmlRprcRequest = null;
        try
        {
            using (StreamReader reader = new StreamReader(requestStream, Encoding.UTF8))
            {
                var xmlDes = new XmlRpcRequestDeserializer();
                xmlRprcRequest = (XmlRpcRequest)xmlDes.Deserialize(reader);
            }
        }
        catch (Exception e)
        {
            m_log.LogWarning(
                "[BASE HTTP SERVER]: Fail to decode XMLRPC request {0}: {1}",
                    request.RemoteIPEndPoint, e.Message);
        }
        finally
        {
            if (requestStream.CanRead)
                requestStream.Dispose();
            if (innerStream is not null && innerStream.CanRead)
                innerStream.Dispose();
        }

        if (xmlRprcRequest is null)
            return;

        string methodName = xmlRprcRequest.MethodName;
        if (string.IsNullOrWhiteSpace(methodName))
            return;

        XmlRpcMethod method;
        bool methodWasFound;
        bool keepAlive = false;

        lock (m_rpcHandlers)
        {
            methodWasFound = m_rpcHandlers.TryGetValue(methodName, out method);
            if (methodWasFound)
                keepAlive = m_rpcHandlersKeepAlive[methodName];
        }

        XmlRpcResponse xmlRpcResponse;
        if (methodWasFound)
        {
            IPEndPoint caller = ScriptRequestEndPoint.Of(request);
            xmlRprcRequest.Params.Add(caller); // Param[1]
            xmlRprcRequest.Params.Add(request.Url); // Param[2]

            string xff = "X-Forwarded-For";
            string xfflower = xff.ToLower();
            foreach (string s in request.Headers.AllKeys)
            {
                if (s is not null && s.Equals(xfflower))
                {
                    xff = xfflower;
                    break;
                }
            }
            xmlRprcRequest.Params.Add(request.Headers.Get(xff)); // Param[3]

            // reserve this for
            // ... by Fumi.Iseki for DTLNSLMoneyServer
            // BUT make its presence possible to detect/parse
            string rcn = request.IHttpClientContext.SSLCommonName;
            if(!string.IsNullOrWhiteSpace(rcn))
            {
                rcn = "SSLCN:" + rcn;
                xmlRprcRequest.Params.Add(rcn); // Param[4] or Param[5]
            }

            try
            {
                xmlRpcResponse = method(xmlRprcRequest, caller);
            }
            catch(Exception e)
            {
                string errorMessage = $"Requested method [{methodName}] from {request.RemoteIPEndPoint.Address} threw exception: {e.Message}";
                m_log.LogError($"[BASE HTTP SERVER]: {errorMessage}");

                // if the registered XmlRpc method threw an exception, we pass a fault-code along
                xmlRpcResponse = new XmlRpcResponse();

                // Code probably set in accordance with http://xmlrpc-epi.sourceforge.net/specs/rfc.fault_codes.php
                xmlRpcResponse.SetFault(-32603, errorMessage);
            }
            response.AddHeader("Access-Control-Allow-Origin", "*");
        }
        else
        {
            xmlRpcResponse = new XmlRpcResponse();
            // Code set in accordance with http://xmlrpc-epi.sourceforge.net/specs/rfc.fault_codes.php
            xmlRpcResponse.SetFault(
                XmlRpcErrorCodes.SERVER_ERROR_METHOD,
                String.Format("Requested method [{0}] not found", methodName));
        }

        using (MemoryStream outs = new MemoryStream(64 * 1024))
        {
            using (XmlTextWriter writer = new XmlTextWriter(outs, UTF8NoBOM))
            {
                writer.Formatting = Formatting.None;
                var xmlrpcSer = new XmlRpcResponseSerializer();
                xmlrpcSer.Serialize(writer, xmlRpcResponse);
                writer.Flush();
                response.RawBuffer = outs.GetBuffer();
                response.RawBufferLen = (int)outs.Length;
            }
        }

        response.StatusCode = (int)HttpStatusCode.OK;
        response.KeepAlive = keepAlive;
        response.ContentType = "text/xml";
    }

    public void HandleXmlRpcRequests(OSHttpRequest request, OSHttpResponse response, Dictionary<string, XmlRpcMethod> rpcHandlers)
    {
        Stream requestStream = request.InputStream;
        Stream innerStream = null;
        try
        {
            if ((request.Headers["Content-Encoding"] == "gzip") || (request.Headers["X-Content-Encoding"] == "gzip"))
            {
                innerStream = requestStream;
                requestStream = new GZipStream(innerStream, CompressionMode.Decompress);
            }
        }
        catch
        {
            if (requestStream.CanRead)
                requestStream.Dispose();
            if (innerStream is not null && innerStream.CanRead)
                innerStream.Dispose();

            response.StatusCode = (int)HttpStatusCode.BadRequest;
            response.KeepAlive = false;
            return;
        }

        XmlRpcRequest xmlRprcRequest = null;
        try
        {
            using (StreamReader reader = new StreamReader(requestStream, Encoding.UTF8))
            {
                var xmlDes = new XmlRpcRequestDeserializer();
                xmlRprcRequest = (XmlRpcRequest)xmlDes.Deserialize(reader);
            }
        }
        catch (Exception e)
        {
            m_log.LogWarning(
                "[BASE HTTP SERVER]: Fail to decode XMLRPC request {0}: {1}",
                    request.RemoteIPEndPoint, e.Message);
        }
        finally
        {
            if (requestStream.CanRead)
                requestStream.Dispose();
            if (innerStream is not null && innerStream.CanRead)
                innerStream.Dispose();
        }

        if (xmlRprcRequest is null)
        {
            response.StatusCode = (int)HttpStatusCode.NotFound;
            response.KeepAlive = false;
            return;
        }

        string methodName = xmlRprcRequest.MethodName;
        if (string.IsNullOrWhiteSpace(methodName))
        {
            response.StatusCode = (int)HttpStatusCode.NotFound;
            response.KeepAlive = false;
            return;
        }

        bool methodWasFound;

        methodWasFound = rpcHandlers.TryGetValue(methodName, out XmlRpcMethod method);

        XmlRpcResponse xmlRpcResponse;
        if (methodWasFound)
        {
            IPEndPoint caller = ScriptRequestEndPoint.Of(request);
            xmlRprcRequest.Params.Add(caller); // Param[1]
            xmlRprcRequest.Params.Add(request.Url); // Param[2]

            foreach (string s in request.Headers.AllKeys)
            {
                if (s is not null && s.Equals("x-forwarded-for", StringComparison.OrdinalIgnoreCase))
                {
                    xmlRprcRequest.Params.Add(request.Headers.Get(s)); // Param[3]
                    break;
                }
            }

            // reserve this for
            // ... by Fumi.Iseki for DTLNSLMoneyServer
            // BUT make its presence possible to detect/parse
            if (!string.IsNullOrWhiteSpace(request.IHttpClientContext.SSLCommonName))
                xmlRprcRequest.Params.Add("SSLCN:" + request.IHttpClientContext.SSLCommonName); // Param[4] or Param[5]

            try
            {
                xmlRpcResponse = method(xmlRprcRequest, caller);
            }
            catch (Exception e)
            {
                string errorMessage = string.Format(
                        "Requested method [{0}] from {1} threw exception: {2}",
                        methodName, request.RemoteIPEndPoint.Address, e.Message);

                m_log.LogError("[BASE HTTP SERVER]: {0}", errorMessage);

                // if the registered XmlRpc method threw an exception, we pass a fault-code along
                xmlRpcResponse = new XmlRpcResponse();

                // Code probably set in accordance with http://xmlrpc-epi.sourceforge.net/specs/rfc.fault_codes.php
                xmlRpcResponse.SetFault(-32603, errorMessage);
            }
            response.AddHeader("Access-Control-Allow-Origin", "*");
        }
        else
        {
            xmlRpcResponse = new XmlRpcResponse();
            // Code set in accordance with http://xmlrpc-epi.sourceforge.net/specs/rfc.fault_codes.php
            xmlRpcResponse.SetFault(
                XmlRpcErrorCodes.SERVER_ERROR_METHOD,
                String.Format("Requested method [{0}] not found", methodName));
        }

        using (MemoryStream outs = new MemoryStream(64 * 1024))
        {
            using (XmlTextWriter writer = new XmlTextWriter(outs, UTF8NoBOM))
            {
                writer.Formatting = Formatting.None;
                var xmlrpcSer = new XmlRpcResponseSerializer();
                xmlrpcSer.Serialize(writer, xmlRpcResponse);
                writer.Flush();
                response.RawBuffer = outs.GetBuffer();
                response.RawBufferLen = (int)outs.Length;
            }
        }

        response.StatusCode = (int)HttpStatusCode.OK;
        response.KeepAlive = false;
        response.ContentType = "text/xml";
    }

    // JsonRpc (v2.0 only)
    // Batch requests not yet supported
    private void HandleJsonRpcRequests(OSHttpRequest request, OSHttpResponse response)
    {
        JsonRpcResponse jsonRpcResponse = new JsonRpcResponse();
        OSDMap jsonRpcRequest = null;

        try
        {
            jsonRpcRequest = (OSDMap)OSDParser.DeserializeJson(request.InputStream);
        }
        catch (LitJson.JsonException e)
        {
            jsonRpcResponse.Error.Code = ErrorCode.InternalError;
            jsonRpcResponse.Error.Message = e.Message;
        }

        if (request.InputStream is not null && request.InputStream.CanRead)
            request.InputStream.Dispose();

        if (jsonRpcRequest is not null)
        {
            // If we have no id, then it's a "notification"
            if (jsonRpcRequest.TryGetValue("id", out OSD val))
                jsonRpcResponse.Id = val.AsString();

            if (jsonRpcRequest.TryGetValue("jsonrpc", out OSD ver) && ver.AsString() == "2.0")
            {
                jsonRpcResponse.JsonRpc = "2.0";

                string methodname = jsonRpcRequest["method"];
                if (!string.IsNullOrWhiteSpace(methodname) && jsonRpcHandlers.TryGetValue(methodname, out JsonRPCMethod method))
                {
                    try
                    {
                        jsonRpcRequest["__opensim_remote_address"] = OSD.FromString(request.RemoteIPEndPoint.Address.ToString());
                        jsonRpcRequest["__opensim_llhttprequest"] = OSD.FromBoolean(request.Headers["X-SecondLife-Shard"] != null);

                        if(!method(jsonRpcRequest, ref jsonRpcResponse))
                        {
                            // The handler sent back an unspecified error
                            if(jsonRpcResponse.Error.Code == 0)
                            {
                                jsonRpcResponse.Error.Code = ErrorCode.InternalError;
                            }
                        }
                    }
                    catch (Exception e)
                    {
                        string ErrorMessage = string.Format("[BASE HTTP SERVER]: Json-Rpc Handler Error method {0} - {1}", methodname, e.Message);
                        m_log.LogError(ErrorMessage);
                        jsonRpcResponse.Error.Code = ErrorCode.InternalError;
                        jsonRpcResponse.Error.Message = ErrorMessage;
                    }
                }
                else // Error no handler defined for requested method
                {
                    jsonRpcResponse.Error.Code = ErrorCode.InvalidRequest;
                    jsonRpcResponse.Error.Message = string.Format ("No handler defined for {0}", methodname);
                }
            }
            else // not json-rpc 2.0
            {
                jsonRpcResponse.Error.Code = ErrorCode.InvalidRequest;
                jsonRpcResponse.Error.Message = "Must be valid json-rpc 2.0 see: http://www.jsonrpc.org/specification";
            }
        }

        string responseData = jsonRpcResponse.Serialize();
        response.RawBuffer = Util.UTF8NBGetbytes(responseData);
        response.StatusCode = (int)HttpStatusCode.OK;
    }

    private void HandleLLSDLogin(OSHttpRequest request, OSHttpResponse response)
    {
        if (m_defaultLlsdHandler is null)
            return;

        response.StatusCode = (int)HttpStatusCode.BadRequest;

        try
        {
            OSD llsdRequest = OSDParser.DeserializeLLSDXml(request.InputStream);
            if (llsdRequest is not OSDMap)
                return;

            OSD llsdResponse = m_defaultLlsdHandler(llsdRequest, request.RemoteIPEndPoint);
            if (llsdResponse is not null)
            {
                response.ContentType = "application/llsd+xml";
                response.RawBuffer = OSDParser.SerializeLLSDXmlBytes(llsdResponse);
                response.StatusCode = (int)HttpStatusCode.OK;
                return;
            }
        }
        catch {}
        response.StatusCode = (int)HttpStatusCode.BadRequest;
    }

    private byte[] HandleLLSDRequests(OSHttpRequest request, OSHttpResponse response)
    {
        //m_log.LogWarning("[BASE HTTP SERVER]: We've figured out it's a LLSD Request");
        if (!TryGetLLSDHandler(request.RawUrl, out LLSDMethod llsdhandler))
        {
            response.StatusCode = (int)HttpStatusCode.NotFound;
            response.KeepAlive = false;
            return null;
        }

        //m_log.LogDebug("[OGP]: {0}:{1}", request.RawUrl, requestBody);

        OSD llsdRequest = null;
        try
        {
            llsdRequest = OSDParser.Deserialize(request.InputStream);
        }
        catch (Exception ex)
        {
            m_log.LogWarning("[BASE HTTP SERVER]: Error - " + ex.Message);
        }

        if (llsdRequest is null)
        {
            response.StatusCode = (int)HttpStatusCode.BadRequest;
            return null;
        }

        OSD llsdResponse = null;
        try
        {
            llsdResponse = llsdhandler(request.RawUrl, llsdRequest, request.RemoteIPEndPoint.ToString());
        }
        catch
        {
            llsdResponse = null;
        }

        if (llsdResponse is null)
        {
            response.StatusCode = (int)HttpStatusCode.BadRequest;
            return null;
        }

        byte[] buffer = Array.Empty<byte>();
        if (llsdResponse.ToString().Equals("shutdown404!"))
        {
            response.ContentType = "text/plain";
            response.StatusCode = (int)HttpStatusCode.NotFound;
        }
        else
        {
            // Select an appropriate response format
            buffer = BuildLLSDResponse(request, response, llsdResponse);
        }

        response.StatusCode = (int)HttpStatusCode.OK;
        response.ContentLength64 = buffer.Length;
        response.ContentEncoding = Encoding.UTF8;

        return buffer;
    }

    private static byte[] BuildLLSDResponse(OSHttpRequest request, OSHttpResponse response, OSD llsdResponse)
    {
        if (request.AcceptTypes is not null && request.AcceptTypes.Length > 0)
        {
            foreach (string strAccept in request.AcceptTypes)
            {
                switch (strAccept)
                {
                    case "application/llsd+xml":
                    case "application/xml":
                    case "text/xml":
                        response.ContentType = strAccept;
                        return OSDParser.SerializeLLSDXmlBytes(llsdResponse);
                    case "application/llsd+json":
                    case "application/json":
                        response.ContentType = strAccept;
                        return Encoding.UTF8.GetBytes(OSDParser.SerializeJsonString(llsdResponse));
                }
            }
        }

        if (!string.IsNullOrEmpty(request.ContentType))
        {
            switch (request.ContentType)
            {
                case "application/llsd+xml":
                case "application/xml":
                case "text/xml":
                    response.ContentType = request.ContentType;
                    return OSDParser.SerializeLLSDXmlBytes(llsdResponse);
                case "application/llsd+json":
                case "application/json":
                    response.ContentType = request.ContentType;
                    return Encoding.UTF8.GetBytes(OSDParser.SerializeJsonString(llsdResponse));
            }
        }

        // response.ContentType = "application/llsd+json";
        // return Util.UTF8.GetBytes(OSDParser.SerializeJsonString(llsdResponse));
        response.ContentType = "application/llsd+xml";
        return OSDParser.SerializeLLSDXmlBytes(llsdResponse);
    }

    private ReadOnlySpan<char> CleanSearchPath(ReadOnlySpan<char> path)
    {
        path = path.Trim().TrimEnd('/');
        if (path[0] == '/')
            return path;
        return ("/" + path.ToString()).AsSpan();
    }

    /// <summary>
    /// Checks if we have an Exact path in the LLSD handlers for the path provided
    /// </summary>
    /// <param name="path">URI of the request</param>
    /// <returns>true if we have one, false if not</returns>
    private bool DoWeHaveALLSDHandler(string path)
    {
        if(m_llsdHandlers.Count == 0)
        {
            return false;
        }

        var searchquery = CleanSearchPath(path.AsSpan());

        lock (m_llsdHandlers)
        {
            foreach (string pattern in m_llsdHandlers.Keys)
            {
                if (searchquery.Length >= pattern.Length && searchquery.StartsWith(pattern))
                    return true;
            }
        }
        return false;
    }

    /// <summary>
    /// Checks if we have an Exact path in the HTTP handlers for the path provided
    /// </summary>
    /// <param name="path">URI of the request</param>
    /// <returns>true if we have one, false if not</returns>
    private bool DoWeHaveAHTTPHandler(string path)
    {
        var searchquery = CleanSearchPath(path.AsSpan());

        //m_log.LogDebug("[BASE HTTP HANDLER]: Checking if we have an HTTP handler for {0}", searchquery);
        lock (m_HTTPHandlers)
        {
            foreach (string pattern in m_HTTPHandlers.Keys)
            {
                if (searchquery.Length >= pattern.Length && searchquery.StartsWith(pattern))
                    return true;
            }
        }
        return false;
    }

    private bool TryGetLLSDHandler(string path, out LLSDMethod llsdHandler)
    {
        if(m_llsdHandlers.Count == 0)
        {
            llsdHandler = null;
            return false;
        }

        // Pull out the first part of the path
        // splitting the path by '/' means we'll get the following return..
        // {0}/{1}/{2}
        // where {0} isn't something we really control 100%

        var searchquery = CleanSearchPath(path.AsSpan());

        // while the matching algorithm below doesn't require it, we're expecting a query in the form
        //
        //   [] = optional
        //   /resource/UUID/action[/action]
        //
        // now try to get the closest match to the reigstered path
        // at least for OGP, registered path would probably only consist of the /resource/

        string bestMatch = null;
        bool nomatch = true;
        lock (m_llsdHandlers)
        {
            foreach (string pattern in m_llsdHandlers.Keys)
            {
                if (searchquery.StartsWith(pattern, StringComparison.InvariantCultureIgnoreCase))
                {
                    if (nomatch || searchquery.Length > bestMatch.Length)
                    {
                        bestMatch = pattern;
                        nomatch = false;
                    }
                }
            }

            if (nomatch)
            {
                llsdHandler = null;
                return false;
            }
            if (bestMatch == "/" && searchquery != "/")
            {
                llsdHandler = null;
                return false;
            }

            llsdHandler = m_llsdHandlers[bestMatch];
            return true;
        }
    }

    // legacy should go
    public byte[] HandleHTTPRequest(OSHttpRequest request, OSHttpResponse response)
    {
        //            m_log.LogDebug(
        //                "[BASE HTTP SERVER]: HandleHTTPRequest for request to {0}, method {1}",
        //                request.RawUrl, request.HttpMethod);
        if (!TryGetHTTPHandlerPathBased(request.RawUrl, out GenericHTTPMethod requestprocessor))
        {
            return SendHTML404(response);
        }

        //  m_log.LogDebug("[BASE HTTP SERVER]: HandleContentVerbs for request to {0}", request.RawUrl);

        // This is a test.  There's a workable alternative..  as this way sucks.
        // We'd like to put this into a text file parhaps that's easily editable.
        //
        // For this test to work, I used the following secondlife.exe parameters
        // "C:\Program Files\SecondLifeWindLight\SecondLifeWindLight.exe" -settings settings_windlight.xml -channel "Second Life WindLight"  -set SystemLanguage en-us -loginpage http://10.1.1.2:8002/?show_login_form=TRUE -loginuri http://10.1.1.2:8002 -user 10.1.1.2
        //
        // Even after all that, there's still an error, but it's a start.
        //
        // I depend on show_login_form being in the secondlife.exe parameters to figure out
        // to display the form, or process it.
        // a better way would be nifty.

        string requestBody;
        using(StreamReader reader = new StreamReader(request.InputStream, Encoding.UTF8))
            requestBody = reader.ReadToEnd();

        Hashtable keysvals = new Hashtable();
        Hashtable headervals = new Hashtable();

        Hashtable requestVars = new Hashtable();

        string host = string.Empty;

        string[] querystringkeys = request.QueryString.AllKeys;
        string[] rHeaders = request.Headers.AllKeys;

        keysvals.Add("body", requestBody);
        keysvals.Add("uri", request.RawUrl);
        keysvals.Add("content-type", request.ContentType);
        keysvals.Add("http-method", request.HttpMethod);

        foreach (string queryname in querystringkeys)
        {
            //m_log.LogDebug(
            //    "[BASE HTTP SERVER]: Got query paremeter {0}={1}", queryname, request.QueryString[queryname]);
            if(!string.IsNullOrEmpty(queryname))
            {
                keysvals.Add(queryname, request.QueryString[queryname]);
                requestVars.Add(queryname, keysvals[queryname]);
            }
        }

        foreach (string headername in rHeaders)
        {
            //m_log.LogDebug("[BASE HTTP SERVER]: " + headername + "=" + request.Headers[headername]);
            headervals[headername] = request.Headers[headername];
        }

        keysvals.Add("headers", headervals);
        keysvals.Add("querystringkeys", querystringkeys);
        keysvals.Add("requestvars", requestVars);
        //keysvals.Add("form", request.Form);

        Hashtable responsedata2 = requestprocessor(keysvals);
        return DoHTTPGruntWork(responsedata2, response);
    }

    private bool TryGetHTTPHandlerPathBased(string path, out GenericHTTPMethod httpHandler)
    {
        if(m_HTTPHandlers.Count == 0)
        {
            httpHandler = null;
            return false;
        }

        var searchquery = CleanSearchPath(path);
        string bestMatch = null;
        bool nomatch = true;

        //m_log.LogDebug(
        //    "[BASE HTTP HANDLER]: TryGetHTTPHandlerPathBased() looking for HTTP handler to match {0}", searchquery);

        lock (m_HTTPHandlers)
        {
            foreach (string pattern in m_HTTPHandlers.Keys)
            {
                if (searchquery.StartsWith(pattern, StringComparison.InvariantCultureIgnoreCase))
                {
                    if (nomatch || searchquery.Length > bestMatch.Length)
                    {
                        bestMatch = pattern;
                        nomatch = false;
                    }
                }
            }

            if (nomatch)
            {
                httpHandler = null;
                return false;
            }

            if (bestMatch == "/" && searchquery != "/")
            {
                httpHandler = null;
                return false;
            }

            httpHandler =  m_HTTPHandlers[bestMatch];
            return true;
        }
    }

    internal static byte[] DoHTTPGruntWork(Hashtable responsedata, OSHttpResponse response)
    {
        int responsecode;
        string responseString = string.Empty;
        byte[] responseData = null;
        string contentType;

        if (responsedata is null)
        {
            responsecode = 500;
            responseString = "No response could be obtained";
            contentType = "text/plain";
            responsedata = new Hashtable();
        }
        else
        {
            try
            {
                //m_log.LogInformation("[BASE HTTP SERVER]: Doing HTTP Grunt work with response");
                responsecode = (int)responsedata["int_response_code"];
                contentType = (string)responsedata["content_type"];
                if (responsedata["bin_response_data"] is byte[] b)
                    responseData = b;
                else
                    responseString = (string)responsedata["str_response_string"];
            }
            catch
            {
                responsecode = 500;
                responseString = "No response could be obtained";
                contentType = "text/plain";
                responsedata = new Hashtable();
            }
        }

        if (responsedata.ContainsKey("error_status_text"))
            response.StatusDescription = (string)responsedata["error_status_text"];

        if (responsedata.ContainsKey("http_protocol_version"))
            response.ProtocolVersion = (string)responsedata["http_protocol_version"];

        if (responsedata.ContainsKey("keepalive"))
        {
            bool keepalive = (bool)responsedata["keepalive"];
            response.KeepAlive = keepalive;
        }

        // Cross-Origin Resource Sharing with simple requests
        if (responsedata.ContainsKey("access_control_allow_origin"))
            response.AddHeader("Access-Control-Allow-Origin", (string)responsedata["access_control_allow_origin"]);

        //Even though only one other part of the entire code uses HTTPHandlers, we shouldn't expect this
        //and should check for NullReferenceExceptions

        if (string.IsNullOrEmpty(contentType))
        {
            contentType = "text/html";
        }

        // The client ignores anything but 200 here for web login, so ensure that this is 200 for that

        response.StatusCode = responsecode;

        if (responsecode == (int)HttpStatusCode.Moved)
        {
            response.Redirect((string)responsedata["str_redirect_location"], HttpStatusCode.Moved);
        }

        response.AddHeader("Content-Type", contentType);
        if (responsedata.ContainsKey("headers"))
        {
            Hashtable headerdata = (Hashtable)responsedata["headers"];

            foreach (string header in headerdata.Keys)
                response.AddHeader(header, headerdata[header].ToString());
        }

        byte[] buffer;

        if (responseData is not null)
        {
            buffer = responseData;
        }
        else
        {
            if(string.IsNullOrEmpty(responseString))
                return null;

            if (!(contentType.Contains("image")
                || contentType.Contains("x-shockwave-flash")
                || contentType.Contains("application/x-oar")
                || contentType.Contains("application/vnd.ll.mesh")))
            {
                // Text
                buffer = Encoding.UTF8.GetBytes(responseString);
            }
            else
            {
                // Binary!
                buffer = Convert.FromBase64String(responseString);
            }
            response.ContentLength64 = buffer.Length;
            response.ContentEncoding = Encoding.UTF8;
        }
        return buffer;
    }

    public byte[] SendHTML404(OSHttpResponse response)
    {
        response.StatusCode = 404;
        response.ContentType = "text/html";

        string responseString = GetHTTP404();
        byte[] buffer = Encoding.UTF8.GetBytes(responseString);

        response.ContentLength64 = buffer.Length;
        response.ContentEncoding = Encoding.UTF8;

        return buffer;
    }

    public void Start()
    {
        Start(true, true);
    }

    /// <summary>
    /// Start the http server
    /// </summary>
    /// <param name='processPollRequestsAsync'>
    /// If true then poll responses are performed asynchronsly.
    /// Option exists to allow regression tests to perform processing synchronously.
    /// </param>
    public void Start(bool performPollResponsesAsync, bool runPool)
    {
        m_log.LogInformation($"[BASE HTTP SERVER]: Starting HTTP{(UseSSL ? "S" : "")} server on port {Port}");

        try
        {
            //m_httpListener = new HttpListener();
            if (!m_ssl)
            {
                m_httpListener = m_certificate is null
                    ? tinyHTTPListener.Create(m_listenIPAddress, (int)m_port)
                    : tinyHTTPListener.CreateForBoth(m_listenIPAddress, (int)m_port, () => m_certificate.Context);
                m_httpListener.ExceptionThrown += httpServerException;
                if (DebugLevel > 0)
                {
                    m_httpListener.LogWriter = httpserverlog;
                    httpserverlog.DebugLevel = 1;
                }
                // Uncomment this line in addition to those in HttpServerLogWriter
                // if you want more detailed trace information from the HttpServer
                //m_httpListener2.DisconnectHandler = httpServerDisconnectMonitor;
            }
            else
            {
                _ = m_certificate.Context;   // one that cannot be served stops the start, not every connection
                m_httpListener = tinyHTTPListener.Create(m_listenIPAddress, (int)m_port, () => m_certificate.Context);
                if(m_certificateValidationCallback is not null)
                    m_httpListener.CertificateValidationCallback = m_certificateValidationCallback;
                m_httpListener.ExceptionThrown += httpServerException;
                if (DebugLevel > 0)
                {
                    m_httpListener.LogWriter = httpserverlog;
                    httpserverlog.DebugLevel = 1;
                }
            }

            m_httpListener.RequestReceived += OnRequest;
            m_httpListener.Start(64);

            if (m_certificate is not null)
            {
                m_log.LogInformation("[BASE HTTP SERVER]: Certificate on port {0}: {1}", m_port, m_certificate);
                WarnOfExpiry();
                m_certificateTimer = new Timer(_ => WatchCertificate(), null, CertificateInterval, CertificateInterval);
            }

            lock(m_generalLock)
            {
                if (runPool)
                {
                    m_pollServiceManager ??= new PollServiceRequestManager(performPollResponsesAsync, 2, 25000);
                    m_pollServiceManager.Start();
                }
            }

            HTTPDRunning = true;
        }
        catch (Exception e)
        {
            m_log.LogError("[BASE HTTP SERVER]: Error - " + e.Message);
            m_log.LogError("[BASE HTTP SERVER]: Tip: Do you have permission to listen on port " + m_port + "?");

            // We want this exception to halt the entire server since in current configurations we aren't too
            // useful without inbound HTTP.
            throw;
        }

        m_requestsProcessedStat = new Stat(
                "HTTPRequestsServed",
                "Number of inbound HTTP requests processed",
                "",
                "requests",
                "httpserver",
                Port.ToString(),
                StatType.Pull,
                MeasuresOfInterest.AverageChangeOverTime,
                stat => stat.Value = RequestNumber,
                StatVerbosity.Debug);

        StatsManager.RegisterStat(m_requestsProcessedStat);
    }

    public static void httpServerException(object source, Exception exception)
    {
        if (source.ToString().Equals("HttpServer.HttpListener") && exception.ToString().StartsWith("Mono.Security.Protocol.Tls.TlsException"))
            return;
        m_log.LogError("[BASE HTTP SERVER]: {0} had an exception {1}", source.ToString(), exception.ToString());
    }

    public void Stop()
    {
        Stop(false);
    }

    public void Stop(bool stopPool = false)
    {
        HTTPDRunning = false;
        m_certificateTimer?.Dispose();
        m_certificateTimer = null;

        StatsManager.DeregisterStat(m_requestsProcessedStat);

        try
        {
            lock(m_generalLock)
            {
                if (stopPool && m_pollServiceManager != null)
                    m_pollServiceManager.Stop();
            }

            m_httpListener.ExceptionThrown -= httpServerException;
            //m_httpListener2.DisconnectHandler = null;

            m_httpListener.LogWriter = null;
            m_httpListener.RequestReceived -= OnRequest;
            m_httpListener.Stop();
        }
        catch (NullReferenceException)
        {
            m_log.LogWarning("[BASE HTTP SERVER]: Null Reference when stopping HttpServer.");
        }
    }

    public void RemoveStreamHandler(string httpMethod, string path)
    {
        if (m_streamHandlers.TryRemove(path, out _))
            return;

        string handlerKey = GetHandlerKey(httpMethod, path);

        //m_log.LogDebug("[BASE HTTP SERVER]: Removing handler key {0}", handlerKey);

        m_streamHandlers.TryRemove(handlerKey, out _);
    }

    public void RemoveStreamHandler(string path)
    {
        m_streamHandlers.TryRemove(path, out IRequestHandler _);
    }

    public void RemoveSimpleStreamHandler(string path)
    {
        if(m_simpleStreamHandlers.TryRemove(path, out _))
            return;
        m_simpleStreamVarPath.TryRemove(path, out _);
    }

    public void RemoveHTTPHandler(string httpMethod, string path)
    {
        if (string.IsNullOrEmpty(path))
            return; // Caps module isn't loaded, tries to remove handler where path = null
        lock (m_HTTPHandlers)
        {
            if (httpMethod is not null && httpMethod.Length == 0)
            {
                m_HTTPHandlers.Remove(path);
                return;
            }

            m_HTTPHandlers.Remove(GetHandlerKey(httpMethod, path));
        }
    }

    public void RemovePollServiceHTTPHandler(string httpMethod, string path)
    {
        if(!m_pollHandlers.TryRemove(path, out _))
            m_pollHandlersVarPath.TryRemove(path, out _);
    }

    public void RemovePollServiceHTTPHandler(string path)
    {
        if(!m_pollHandlers.TryRemove(path, out _))
            m_pollHandlersVarPath.TryRemove(path, out _);
    }

    //public bool RemoveAgentHandler(string agent, IHttpAgentHandler handler)
    //{
    //    lock (m_agentHandlers)
    //    {
    //      IHttpAgentHandler foundHandler;
    //      if (m_agentHandlers.TryGetValue(agent, out foundHandler) && foundHandler == handler)
    //      {
    //         m_agentHandlers.Remove(agent);
    //         return true;
    //      }
    //    }
    //
    //    return false;
    //}

    public void RemoveXmlRPCHandler(string method)
    {
        lock (m_rpcHandlers)
            m_rpcHandlers.Remove(method);
    }

    public void RemoveJsonRPCHandler(string method)
    {
        lock(jsonRpcHandlers)
            jsonRpcHandlers.Remove(method);
    }

    public bool RemoveLLSDHandler(string path, LLSDMethod handler)
    {
        lock (m_llsdHandlers)
        {
            if (m_llsdHandlers.TryGetValue(path, out LLSDMethod foundHandler) && foundHandler == handler)
            {
                m_llsdHandlers.Remove(path);
                return true;
            }
        }

        return false;
    }

    // Fallback HTTP responses in case the HTTP error response files don't exist
    private static string getDefaultHTTP404()
    {
        return "<HTML><HEAD><TITLE>404 Page not found</TITLE><BODY><BR /><H1>Ooops!</H1><P>The page you requested has been obsconded with by knomes. Find hippos quick!</P></BODY></HTML>";
    }

    public void SetHTTP404()
    {
        string file = Path.Combine(".", "http_404.html");
        try
        {
            if (File.Exists(file))
            {
                using (StreamReader sr = File.OpenText(file))
                    HTTP404 = sr.ReadToEnd();
                if(string.IsNullOrWhiteSpace(HTTP404))
                    HTTP404 = getDefaultHTTP404();
                return;
            }
        }
        catch { }
        HTTP404 = getDefaultHTTP404();
        }

    public string GetHTTP404()
    {
        return HTTP404;
    }
}

public class HttpServerContextObj
{
    public IHttpClientContext context = null;
    public IHttpRequest req = null;
    public OSHttpRequest oreq = null;
    public OSHttpResponse oresp = null;

    public HttpServerContextObj(IHttpClientContext contxt, IHttpRequest reqs)
    {
        context = contxt;
        req = reqs;
    }

    public HttpServerContextObj(OSHttpRequest osreq, OSHttpResponse osresp)
    {
        oreq = osreq;
        oresp = osresp;
    }
}

/// <summary>
/// Relays HttpServer log messages to our own logging mechanism.
/// </summary>
/// To use this you must uncomment the switch section
///
/// You may also be able to get additional trace information from HttpServer if you uncomment the UseTraceLogs
/// property in StartHttp() for the HttpListener
/// 
public class HttpServerLogWriter : ILogWriter
{
    private static readonly ILogger m_log = LoggerProvider.CreateLogger(MethodBase.GetCurrentMethod().DeclaringType);
    public int DebugLevel {get; set;} = (int)LogPrio.Error;

    public void Write(object source, LogPrio priority, string message)
    {
        if((int)priority < DebugLevel)
            return;

        switch (priority)
        {
            case LogPrio.Trace:
                m_log.LogDebug("[{0}]: {1}", source, message);
                break;
            case LogPrio.Debug:
                m_log.LogDebug("[{0}]: {1}", source, message);
                break;
            case LogPrio.Error:
                m_log.LogError("[{0}]: {1}", source, message);
                break;
            case LogPrio.Info:
                m_log.LogInformation("[{0}]: {1}", source, message);
                break;
            case LogPrio.Warning:
                m_log.LogWarning("[{0}]: {1}", source, message);
                break;
            case LogPrio.Fatal:
                m_log.LogError("[{0}]: FATAL! - {1}", source, message);
                break;
            default:
                break;
        }
        return;
    }
}

public class IndexPHPHandler : SimpleStreamHandler
{
    readonly IHttpServer m_server;

    public IndexPHPHandler(IHttpServer server)
        : base("/index.php")
    {
        m_server = server;
    }

    protected override void ProcessRequest(IOSHttpRequest httpRequest, IOSHttpResponse httpResponse)
    {
        httpResponse.KeepAlive = false;
        if (m_server is null)
        {
            httpResponse.StatusCode = (int)HttpStatusCode.NotFound;
            return;
        }

        if (httpRequest.QueryString.Count == 0)
        {
            httpResponse.Redirect("http://opensimulator.org");
            return;
        }
        if (httpRequest.QueryFlags.Contains("about"))
        {
            httpResponse.Redirect("https://github.com/OpenSim-NGC/OpenSim-Tranquillity/wiki");
            return;
        }
        if (!httpRequest.QueryAsDictionary.TryGetValue("method", out string method) || string.IsNullOrWhiteSpace(method))
        {
            httpResponse.StatusCode = (int)HttpStatusCode.NotFound;
            return;
        }

        int indx = method.IndexOf(',');
        if(indx > 0)
            method = method[..indx];

        if (string.IsNullOrWhiteSpace(method))
        {
            httpResponse.StatusCode = (int)HttpStatusCode.NotFound;
            return;
        }

        SimpleStreamMethod sh = m_server.TryGetIndexPHPMethodHandler(method);
        if (sh is null)
        {
            httpResponse.StatusCode = (int)HttpStatusCode.NotFound;
            return;
        }
        try
        {
            sh?.Invoke(httpRequest, httpResponse);
        }
        catch
        {
            httpResponse.StatusCode = (int)HttpStatusCode.InternalServerError;
        }
    }
}
