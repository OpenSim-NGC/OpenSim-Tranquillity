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
using System.Net;
using System.Reflection;
using System.Text;
using Microsoft.Extensions.Logging;
using OpenSim.Framework;
using OpenSim.Framework.Servers.HttpServer;
using OpenSim.Framework.ServiceAuth;
using OpenSim.Framework.TrustedHypergrid;

namespace OpenSim.Server.Handlers.Hypergrid;

/// <summary>
/// A fixed-window request counter per caller. Memory is bounded: callers whose window has ended are dropped when the table
/// grows, and a table that is still full of live callers refuses new ones rather than growing.
/// </summary>
public sealed class RegionSigningRateLimiter
{
    private const int PruneAbove = 64;
    private const int MaxTrackedCallers = 4096;

    private readonly int m_max;
    private readonly long m_windowMs;
    private readonly Func<long> m_clockMs;
    private readonly object m_lock = new();
    private readonly Dictionary<string, (long Start, int Count)> m_callers = new();

    public RegionSigningRateLimiter(int max, long windowMs, Func<long> clockMs)
    {
        m_max = max;
        m_windowMs = windowMs;
        m_clockMs = clockMs;
    }

    public int TrackedCallers
    {
        get { lock (m_lock) return m_callers.Count; }
    }

    /// <summary>True when <paramref name="caller"/> may make another request in its current window.</summary>
    public bool TryAcquire(string caller)
    {
        long now = m_clockMs();
        lock (m_lock)
        {
            if (m_callers.Count > PruneAbove)
            {
                var ended = new List<string>();
                foreach (var kv in m_callers)
                    if (now - kv.Value.Start >= m_windowMs)
                        ended.Add(kv.Key);
                foreach (string k in ended)
                    m_callers.Remove(k);
            }

            if (!m_callers.TryGetValue(caller, out var entry) || now - entry.Start >= m_windowMs)
            {
                if (!m_callers.ContainsKey(caller) && m_callers.Count >= MaxTrackedCallers)
                    return false;
                m_callers[caller] = (now, 1);
                return true;
            }

            if (entry.Count >= m_max)
                return false;
            m_callers[caller] = (entry.Start, entry.Count + 1);
            return true;
        }
    }
}

/// <summary>
/// Signs a region's outbound <c>get_region</c> with the grid key (see <see cref="RegionSigningProtocol"/>). The key never leaves
/// this process; the region gets only the <c>tg_*</c> fields. The signature's <c>tg_uri</c> is the grid's own gatekeeper URI as the
/// signer holds it, never a value from the request.
/// </summary>
public sealed class RegionSigningHandler : BaseStreamHandler
{
    private static readonly ILogger m_log = LoggerProvider.CreateLogger(MethodBase.GetCurrentMethod().DeclaringType);
    private static readonly RateLimitedLog s_limitedLog = new();

    /// <summary>Requests one caller may make per window. Fixed: a region makes one get_region per teleport.</summary>
    public const int MaxRequestsPerWindow = 120;
    public const int WindowSeconds = 60;

    private readonly Func<GridSignatureSigner> m_signer;
    private readonly RegionSigningRateLimiter m_limiter;

    public RegionSigningHandler(IServiceAuth auth, Func<GridSignatureSigner> signer, Func<long> clockMs = null)
        : base("POST", RegionSigningProtocol.Path, auth)
    {
        m_signer = signer ?? throw new ArgumentNullException(nameof(signer));
        m_limiter = new RegionSigningRateLimiter(MaxRequestsPerWindow, WindowSeconds * 1000L,
            clockMs ?? (() => Environment.TickCount64));
    }

    protected override byte[] ProcessRequest(string path, Stream request, IOSHttpRequest httpRequest, IOSHttpResponse httpResponse)
    {
        string caller = httpRequest.RemoteIPEndPoint?.Address.ToString() ?? "unknown";
        httpResponse.ContentType = "application/json";

        if (!m_limiter.TryAcquire(caller))
        {
            s_limitedLog.Log(m_log, LogLevel.Warning,
                "[TRUSTED HG]: region signing rate limit exceeded for {0} ({1} per {2} s); requests are refused until the window ends",
                caller, MaxRequestsPerWindow, WindowSeconds);
            return Reply(httpResponse, (int)(HttpStatusCode)429, RegionSigningProtocol.BuildError("rate limit exceeded"));
        }

        if (!TryReadBody(request, out string body))
            return Reply(httpResponse, (int)HttpStatusCode.BadRequest, RegionSigningProtocol.BuildError("the request is too large"));

        if (!RegionSigningProtocol.TryParseRequest(body, out string method, out Dictionary<string, string> parameters, out string error))
            return Reply(httpResponse, (int)HttpStatusCode.BadRequest, RegionSigningProtocol.BuildError(error));

        GridSignatureSigner signer = m_signer();
        if (signer == null)
            return Reply(httpResponse, (int)HttpStatusCode.ServiceUnavailable, RegionSigningProtocol.BuildError("this grid is not signing (is [TrustedHypergrid] Enabled?)"));

        var table = new Hashtable();
        foreach (var kv in parameters)
            table[kv.Key] = kv.Value;

        SignatureMaterial material = signer.Sign(method, table, DateTime.UtcNow);
        if (material == null)
            return Reply(httpResponse, (int)HttpStatusCode.InternalServerError, RegionSigningProtocol.BuildError("the call could not be signed"));

        m_log.LogDebug("[TRUSTED HG]: signed {0} for region caller {1}", method, caller);
        return Reply(httpResponse, (int)HttpStatusCode.OK, RegionSigningProtocol.BuildResponse(material));
    }

    private static bool TryReadBody(Stream request, out string body)
    {
        var buffer = new byte[RegionSigningProtocol.MaxBodyBytes + 1];
        int total = 0, read;
        while (total < buffer.Length && (read = request.Read(buffer, total, buffer.Length - total)) > 0)
            total += read;
        body = total > RegionSigningProtocol.MaxBodyBytes ? null : Encoding.UTF8.GetString(buffer, 0, total);
        return body != null;
    }

    private static byte[] Reply(IOSHttpResponse response, int status, string json)
    {
        response.StatusCode = status;
        return Encoding.UTF8.GetBytes(json);
    }
}
