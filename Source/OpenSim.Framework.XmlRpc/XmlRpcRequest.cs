/* Copyright (c) 2026 Legion Builds
 *
 * This Source Code Form is subject to the terms of the Mozilla Public
 * License, v. 2.0. If a copy of the MPL was not distributed with this
 * file, You can obtain one at https://mozilla.org/MPL/2.0/.
 *
 * The API surface follows XmlRpcCS (Nicholas Christopher), as the solution
 * used it. XML is read and written with XmlRpcCore, used under BSD-3-Clause
 * (ThirdPartyLicenses/XmlRpcCore.txt).
 */

using System.Collections;
using System.Net.Http.Headers;
using System.Net.Security;
using System.Text;

namespace Nwc.XmlRpc;

/// <summary>The request side of an XML-RPC call.</summary>
public class XmlRpcRequest
{
    protected IList _params;
    private string _methodName = string.Empty;

    public XmlRpcRequest()
    {
        _params = new ArrayList();
    }

    public XmlRpcRequest(string methodName, IList parameters)
    {
        _methodName = methodName;
        _params = parameters;
    }

    public virtual IList Params => _params;

    public virtual string MethodName
    {
        get => _methodName;
        set => _methodName = value;
    }

    /// <summary>Posts the call through the caller's client and blocks until the reply is read.</summary>
    public XmlRpcResponse Send(string url, HttpClient client)
    {
        using HttpRequestMessage request = BuildMessage(url);
        using HttpResponseMessage response = client.Send(request);
        response.EnsureSuccessStatusCode();
        using StreamReader reader = new(response.Content.ReadAsStream());
        return Parse(reader.ReadToEnd());
    }

    /// <summary>Posts the call through the caller's client.</summary>
    public async Task<XmlRpcResponse> SendAsync(string url, HttpClient client, CancellationToken cancellationToken = default)
    {
        using HttpRequestMessage request = BuildMessage(url);
        using HttpResponseMessage response = await client.SendAsync(request, cancellationToken).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        using StreamReader reader = new(await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false));
        return Parse(await reader.ReadToEndAsync(cancellationToken).ConfigureAwait(false));
    }

    /// <summary>Posts the call through a client made for this one request.</summary>
    public XmlRpcResponse Send(string url, int timeout = 100000, RemoteCertificateValidationCallback certCallBack = null)
    {
        using HttpClient client = CreateClient(timeout, certCallBack);
        return Send(url, client);
    }

    public override string ToString()
    {
        return new XmlRpcRequestSerializer().Serialize(this);
    }

    // The only place this library makes its own client; an IHttpClientFactory would be plugged in here.
    private static HttpClient CreateClient(int timeout, RemoteCertificateValidationCallback certCallBack)
    {
        SocketsHttpHandler handler = new();
        if (certCallBack != null)
            handler.SslOptions.RemoteCertificateValidationCallback = certCallBack;

        HttpClient client = new(handler);
        client.Timeout = timeout > 0 ? TimeSpan.FromMilliseconds(timeout) : Timeout.InfiniteTimeSpan;
        return client;
    }

    private HttpRequestMessage BuildMessage(string url)
    {
        ByteArrayContent content = new(new XmlRpcRequestSerializer().ToBytes(this));
        content.Headers.ContentType = new MediaTypeHeaderValue("text/xml");

        HttpRequestMessage request = new(HttpMethod.Post, url) { Content = content };
        request.Headers.TryAddWithoutValidation("Keep-Alive", "timeout=30, max=10");
        request.Headers.TryAddWithoutValidation("Connection", "Keep-Alive");
        return request;
    }

    private static XmlRpcResponse Parse(string xml)
    {
        return (XmlRpcResponse)new XmlRpcResponseDeserializer().Deserialize(xml);
    }
}
