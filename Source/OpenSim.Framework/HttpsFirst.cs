/*
 * Copyright (c) 2025, Tranquillity - OpenSimulator NGC
 * Utopia Skye LLC
 *
 * This Source Code Form is subject to the terms of the
 * Mozilla Public License, v. 2.0. If a copy of the MPL was not distributed
 * with this file, You can obtain one at http://mozilla.org/MPL/2.0/.
 */

using System.Collections.Concurrent;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography.X509Certificates;
using Microsoft.Extensions.Logging;

namespace OpenSim.Framework;

/// <summary>
/// Requests to an http:// address go over HTTPS when the server at that address and port speaks it, and over HTTP when
/// it does not. Addresses stay as they are: they are part of the names of visitors, creators and home grids, and other
/// grids compare them as text.
/// </summary>
/// <remarks>
/// The request is sent only when it is known which of the two it is, so it is never sent twice. Any certificate will do,
/// as the other choice is no encryption at all. That keeps out who listens on the way, not who can change the traffic:
/// where that matters, the address has to be https://, which is never sent over HTTP.
/// </remarks>
public static class HttpsFirst
{
    private static readonly ILogger m_log = LoggerProvider.CreateLogger(typeof(HttpsFirst));

    /// <summary>For a server that says nothing to a TLS greeting. Others refuse it at once.</summary>
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(3);

    /// <summary>How long a server without HTTPS is not asked for it again.</summary>
    private static readonly TimeSpan Remembered = TimeSpan.FromHours(1);

    /// <summary>What the last handshake with a server showed, and when that was, in milliseconds.</summary>
    private readonly record struct Answer(bool Https, long At);

    private static readonly ConcurrentDictionary<string, Answer> s_answers = new(StringComparer.OrdinalIgnoreCase);
    private static long s_cleaned;

    /// <summary>[Startup] HttpsFirst. Off until a server turns it on.</summary>
    public static bool Enabled { get; set; }

    /// <summary>Forgets which servers have HTTPS and which do not.</summary>
    public static void Forget() => s_answers.Clear();

    /// <summary>A client as <c>new HttpClient()</c> gives it, that tries HTTPS at http:// addresses.</summary>
    /// <param name="patience">For a caller in a hurry: the longest wait for a server that says nothing to a TLS greeting.</param>
    public static HttpClient NewClient(TimeSpan? patience = null)
        => new(new SocketsHttpHandler { ConnectCallback = (context, stop) => Connect(context, patience ?? Patience, stop) });

    /// <summary>A <see cref="SocketsHttpHandler.ConnectCallback"/>.</summary>
    internal static ValueTask<Stream> Connect(SocketsHttpConnectionContext context, CancellationToken cancellationToken)
        => Connect(context, Patience, cancellationToken);

    private static async ValueTask<Stream> Connect(SocketsHttpConnectionContext context, TimeSpan longest, CancellationToken cancellationToken)
    {
        DnsEndPoint server = context.DnsEndPoint;
        Stream plain = await Open(server, cancellationToken).ConfigureAwait(false);
        // With https:// the handler does the handshake itself, and checks the certificate, which it would not do for a
        // stream that is secure already. A proxy gets what it always got; a tunnel through one (CONNECT) looks like a
        // request to the proxy itself
        HttpRequestMessage request = context.InitialRequestMessage;
        if (!Enabled || request?.RequestUri?.Scheme != Uri.UriSchemeHttp || request.Method == HttpMethod.Connect || !OutboundUrlFilter.GoesToTarget(context))
            return plain;

        string name = server.Host + ":" + server.Port;
        long started = Environment.TickCount64;
        if (s_answers.TryGetValue(name, out Answer last) && !last.Https && started - last.At < Remembered.TotalMilliseconds)
            return plain;

        SslStream secure = new(plain, false);
        using CancellationTokenSource patience = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        patience.CancelAfter(longest);
        try
        {
            await secure.AuthenticateAsClientAsync(new SslClientAuthenticationOptions
            {
                TargetHost = server.Host,
                CertificateRevocationCheckMode = X509RevocationMode.NoCheck,
                RemoteCertificateValidationCallback = (_, _, _, _) => true
            }, patience.Token).ConfigureAwait(false);
        }
        catch (Exception e)
        {
            await secure.DisposeAsync().ConfigureAwait(false);
            // Given up from outside: that says nothing about the server
            cancellationToken.ThrowIfCancellationRequested();
            HasNoHttps(name, started, e.Message);
            return await Open(server, cancellationToken).ConfigureAwait(false);
        }

        if (!last.Https)
            m_log.LogInformation("[HTTPS FIRST]: {0} has HTTPS, using it", name);
        s_answers[name] = new Answer(true, Environment.TickCount64);
        Clean();
        return secure;
    }

    private static void HasNoHttps(string name, long started, string reason)
    {
        Answer none = new(false, Environment.TickCount64);
        bool had = false;
        Answer now = s_answers.AddOrUpdate(name, none, (_, last) =>
        {
            had = last.Https;
            // Another connection, begun at the same time or later, may have found HTTPS while this one waited
            return last.Https && last.At >= started ? last : none;
        });
        if (had && !now.Https)
            m_log.LogWarning("[HTTPS FIRST]: {0} had HTTPS and now has not, using HTTP: {1}", name, reason);
        else
            m_log.LogDebug("[HTTPS FIRST]: No HTTPS at {0}, using HTTP: {1}", name, reason);
        Clean();
    }

    /// <summary>Now and then, forgets servers that were not called for a day.</summary>
    private static void Clean()
    {
        long now = Environment.TickCount64, cleaned = Interlocked.Read(ref s_cleaned);
        if (now - cleaned < Remembered.TotalMilliseconds || Interlocked.CompareExchange(ref s_cleaned, now, cleaned) != cleaned)
            return;
        foreach (KeyValuePair<string, Answer> server in s_answers)
        {
            if (now - server.Value.At > TimeSpan.FromDays(1).TotalMilliseconds)
                s_answers.TryRemove(server);
        }
    }

    /// <summary>Connects as <see cref="SocketsHttpHandler"/> does without a callback.</summary>
    private static async ValueTask<Stream> Open(DnsEndPoint server, CancellationToken cancellationToken)
    {
        Socket socket = new(SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
        try
        {
            await socket.ConnectAsync(server, cancellationToken).ConfigureAwait(false);
            return new NetworkStream(socket, ownsSocket: true);
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }
}
