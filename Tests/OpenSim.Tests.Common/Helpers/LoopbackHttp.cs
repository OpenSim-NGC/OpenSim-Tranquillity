/* Copyright (c) 2026 Legion Builds
 *
 * This Source Code Form is subject to the terms of the Mozilla Public
 * License, v. 2.0. If a copy of the MPL was not distributed with this
 * file, You can obtain one at https://mozilla.org/MPL/2.0/.
 */

using System.Net;
using System.Net.Sockets;

namespace OpenSim.Tests.Common;

/// <summary>An HTTP listener on this machine only, for a test's own server.</summary>
public static class LoopbackHttp
{
    /// <summary>
    /// Starts a listener. HttpListener cannot choose a free port itself, and another process can take the one found here
    /// before it is used; then this tries another.
    /// </summary>
    /// <param name="path">What the address ends with; empty or ending in a slash.</param>
    /// <param name="port">The port to use, or 0 for any.</param>
    public static (HttpListener Listener, string Address) Start(string path = "", int port = 0)
    {
        for (int attempt = 1; ; attempt++)
        {
            string address = $"http://127.0.0.1:{(port != 0 ? port : FindPort())}/{path}";
            HttpListener listener = new();
            listener.Prefixes.Add(address);
            try
            {
                listener.Start();
                return (listener, address);
            }
            catch (HttpListenerException) when (port == 0 && attempt < 10)
            {
                listener.Close();
            }
        }
    }

    private static int FindPort()
    {
        using TcpListener probe = new(IPAddress.Loopback, 0);
        probe.Start();
        return ((IPEndPoint)probe.LocalEndpoint).Port;
    }
}
