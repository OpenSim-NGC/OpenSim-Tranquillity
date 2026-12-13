/*
 * Copyright (c) 2026 Legion Builds
 *
 * This Source Code Form is subject to the terms of the
 * Mozilla Public License, v. 2.0. If a copy of the MPL was not distributed
 * with this file, You can obtain one at http://mozilla.org/MPL/2.0/.
 */

using System.Net;
using System.Text;
using OpenSim.Framework.Servers.HttpServer;

namespace OpenSim.Server.Base;

/// <summary>
/// Tracks whether every configured service connector of a server has loaded.
/// The server's HTTP listener starts before its connectors are loaded, so a
/// request to any connector path can succeed before the services behind the
/// server can take logins or region registrations. This type answers the
/// question "is startup finished" separately from those paths.
/// </summary>
/// <remarks>
/// The server is ready only when the expected set has been declared, every
/// expected connector has loaded, and none has failed. A connector that fails
/// to load keeps the server not-ready for the life of the process.
/// </remarks>
public class ServiceReadiness
{
    private readonly object m_lock = new();
    private readonly HashSet<string> m_expected = new();
    private readonly HashSet<string> m_loaded = new();
    private readonly HashSet<string> m_failed = new();
    private readonly Action<string> m_readyLog;
    private bool m_expectedDeclared;
    private bool m_readyLogged;

    /// <param name="readyLog">Called once, with the ready message, when the server becomes ready.</param>
    public ServiceReadiness(Action<string> readyLog = null)
    {
        m_readyLog = readyLog;
    }

    /// <summary>
    /// Declares the connectors the server is configured to load. Until this is
    /// called the server is never ready. An empty set is ready at once.
    /// </summary>
    public void Expect(IEnumerable<string> names)
    {
        string message = null;
        lock (m_lock)
        {
            foreach (string name in names)
                m_expected.Add(name);
            m_expectedDeclared = true;
            message = TryBecomeReady();
        }
        Announce(message);
    }

    public void MarkLoaded(string name)
    {
        string message;
        lock (m_lock)
        {
            m_loaded.Add(name);
            message = TryBecomeReady();
        }
        Announce(message);
    }

    public void MarkFailed(string name)
    {
        lock (m_lock)
        {
            m_failed.Add(name);
        }
    }

    public bool IsReady
    {
        get
        {
            lock (m_lock)
                return Evaluate();
        }
    }

    /// <summary>The number of connectors loaded and the number expected, for the not-ready answer.</summary>
    public (int Loaded, int Expected, int Failed) Progress
    {
        get
        {
            lock (m_lock)
                return (m_loaded.Count, m_expected.Count, m_failed.Count);
        }
    }

    private bool Evaluate()
    {
        return m_expectedDeclared
            && m_failed.Count == 0
            && m_expected.IsSubsetOf(m_loaded);
    }

    private string TryBecomeReady()
    {
        if (m_readyLogged || !Evaluate())
            return null;
        m_readyLogged = true;
        return $"All {m_expected.Count} configured service connectors loaded; ready for logins and region registrations";
    }

    private void Announce(string message)
    {
        if (message != null)
            m_readyLog?.Invoke(message);
    }

    /// <summary>
    /// Answers 200 "ready" once startup has finished, 503 "not ready" before
    /// that and for ever after a connector failed to load.
    /// </summary>
    public void HandleRequest(IOSHttpRequest request, IOSHttpResponse response)
    {
        bool ready = IsReady;
        response.StatusCode = (int)(ready ? HttpStatusCode.OK : HttpStatusCode.ServiceUnavailable);
        response.ContentType = "text/plain";
        response.RawBuffer = Encoding.UTF8.GetBytes(ready ? "ready" : "not ready");
    }

    /// <summary>Registers the status path on a server.</summary>
    public void Register(IHttpServer server, string path = "/ready")
    {
        server.AddSimpleStreamHandler(new SimpleStreamHandler(path, HandleRequest));
    }
}
