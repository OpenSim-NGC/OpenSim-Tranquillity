/* Copyright (c) 2026 Legion Builds
 *
 * This Source Code Form is subject to the terms of the Mozilla Public
 * License, v. 2.0. If a copy of the MPL was not distributed with this
 * file, You can obtain one at https://mozilla.org/MPL/2.0/.
 */

using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Reflection;
using System.Text;
using System.Threading;
using Microsoft.Extensions.Logging;
using Nini.Config;
using OpenSim.Framework.ServiceAuth;

namespace OpenSim.Framework.TrustedHypergrid;

/// <summary>
/// Region side of region signing: asks the grid's signing service (see <see cref="RegionSigningProtocol"/>) for the
/// <c>tg_*</c> fields of an outbound <c>get_region</c> and attaches them. A region holds no grid key. Every failure
/// (unreachable, timeout, 401, refusal, an unusable reply) leaves the call exactly as it was, so it goes out unsigned
/// as it does without this feature; a teleport waits at most <see cref="DefaultTimeoutMs"/> for it and never fails
/// because of it.
/// </summary>
public sealed class RegionSigningClient
{
    private static readonly ILogger m_log = LoggerProvider.CreateLogger(MethodBase.GetCurrentMethod().DeclaringType);
    private static readonly RateLimitedLog s_failureLog = new();
    private static readonly HttpClient s_http = NewClient();

    private static HttpClient NewClient()
    {
        // Half of the time a call has, so that enough is left to ask a service without HTTPS over HTTP
        HttpClient client = HttpsFirst.NewClient(TimeSpan.FromMilliseconds(DefaultTimeoutMs / 2));
        client.Timeout = Timeout.InfiniteTimeSpan;
        return client;
    }

    /// <summary>The longest a call waits for the service.</summary>
    public const int DefaultTimeoutMs = 2000;

    public const string ServiceUriSetting = "RegionSigningServiceURI";

    private readonly Uri m_endpoint;
    private readonly Action<HttpRequestHeaders> m_addAuthorization;
    private readonly int m_timeoutMs;

    public RegionSigningClient(string serviceUri, Action<HttpRequestHeaders> addAuthorization, int timeoutMs = DefaultTimeoutMs)
    {
        if (!Uri.TryCreate(serviceUri, UriKind.Absolute, out Uri baseUri) || (baseUri.Scheme != Uri.UriSchemeHttp && baseUri.Scheme != Uri.UriSchemeHttps))
            throw new ArgumentException("not an absolute http or https URI: " + serviceUri, nameof(serviceUri));
        m_endpoint = new Uri(baseUri.GetLeftPart(UriPartial.Authority) + RegionSigningProtocol.Path);
        m_addAuthorization = addAuthorization;
        m_timeoutMs = timeoutMs;
    }

    /// <summary>
    /// The client for this process's config: null (off) when <c>[TrustedHypergrid] RegionSigningServiceURI</c> is empty or
    /// not an http(s) URI (the latter with a warning). Credentials are the usual <c>HttpAuthUsername</c> and
    /// <c>HttpAuthPassword</c>, read from <c>[TrustedHypergrid]</c> or <c>[Network]</c>.
    /// </summary>
    public static RegionSigningClient FromConfig(IConfigSource config)
    {
        string uri = config?.Configs[TrustedHypergridRuntime.ConfigSection]?.GetString(ServiceUriSetting, string.Empty)?.Trim();
        if (string.IsNullOrEmpty(uri))
            return null;

        try
        {
            var auth = new BasicHttpAuthentication(config, TrustedHypergridRuntime.ConfigSection);
            var client = new RegionSigningClient(uri, auth.AddAuthorization);
            m_log.LogInformation("[TRUSTED HG]: region signing through {0}", client.m_endpoint);
            return client;
        }
        catch (ArgumentException)
        {
            m_log.LogWarning("[TRUSTED HG]: [{0}] {1} = \"{2}\" is not an http or https URI; outbound calls from this region stay unsigned",
                TrustedHypergridRuntime.ConfigSection, ServiceUriSetting, uri);
            return null;
        }
    }

    /// <summary>
    /// Ask for the signature of <paramref name="method"/> with <paramref name="parameters"/> and write the <c>tg_*</c> fields
    /// into the table. True when the call is now signed; false, with the table untouched, in every other case. Never throws.
    /// </summary>
    public bool TrySignInto(string method, Hashtable parameters)
    {
        string reason = null;
        try
        {
            string body = RegionSigningProtocol.BuildRequest(method, parameters);
            if (body == null)
            {
                reason = "a parameter is not a string";
            }
            else
            {
                using var cts = new CancellationTokenSource(m_timeoutMs);
                using var request = new HttpRequestMessage(HttpMethod.Post, m_endpoint)
                {
                    Content = new StringContent(body, Encoding.UTF8, "text/plain"),
                };
                m_addAuthorization?.Invoke(request.Headers);

                using HttpResponseMessage response = s_http.Send(request, HttpCompletionOption.ResponseContentRead, cts.Token);
                if (!response.IsSuccessStatusCode)
                {
                    reason = "the service answered " + (int)response.StatusCode;
                }
                else
                {
                    string text = ReadBounded(response, cts.Token);
                    if (text == null || !RegionSigningProtocol.TryParseResponse(text, out Dictionary<string, string> fields)
                        || fields[SignatureMaterial.XmlRpcVersion] != HGSignatureEnvelope.VersionV2)
                    {
                        reason = "the service sent a reply that is not a format 2 signature";
                    }
                    else
                    {
                        foreach (var kv in fields)
                            parameters[kv.Key] = kv.Value;
                        return true;
                    }
                }
            }
        }
        catch (OperationCanceledException)
        {
            reason = "no answer within " + m_timeoutMs + " ms";
        }
        catch (Exception e)
        {
            reason = e.GetBaseException().Message;
        }

        s_failureLog.Log(m_log, LogLevel.Information, "[TRUSTED HG]: region signing did not sign {0} ({1}); sending it unsigned", method, reason);
        return false;
    }

    private static string ReadBounded(HttpResponseMessage response, CancellationToken ct)
    {
        using Stream s = response.Content.ReadAsStream(ct);
        var buffer = new byte[RegionSigningProtocol.MaxBodyBytes + 1];
        int total = 0, read;
        while (total < buffer.Length && (read = s.Read(buffer, total, buffer.Length - total)) > 0)
            total += read;
        return total > RegionSigningProtocol.MaxBodyBytes ? null : Encoding.UTF8.GetString(buffer, 0, total);
    }
}
