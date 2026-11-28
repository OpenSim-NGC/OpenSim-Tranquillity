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
using OpenMetaverse;

namespace OpenSim.Framework.Servers.HttpServer;

public delegate OSHttpResponse RequestMethod(UUID ID, OSHttpRequest request);
public delegate bool HasEventsMethod(UUID requestID, UUID pId);
public delegate Hashtable GetEventsMethod(UUID requestID, UUID pId);

public delegate Hashtable NoEventsMethod(UUID requestID, UUID pId);
public delegate void DropMethod(UUID requestID, UUID pId);

/// <summary>
/// Lets an event source have its waiting requests checked as soon as it has something to send, instead of at the
/// request manager's next periodic recheck. Poll handlers for the same event source can share one instance.
/// </summary>
public sealed class PollServiceSignal
{
    private int m_count;

    // Set by the request manager when it takes a request that uses this signal.
    internal volatile PollServiceRequestManager Manager;

    // This signal's requests that have nothing to send yet. The list is kept and reused, so that putting a request
    // back to wait allocates nothing. Only the request manager uses it, under its own lock.
    internal readonly List<PollServiceHttpRequest> Waiting = new(1);

    internal int Count => Volatile.Read(ref m_count);

    /// <summary>
    /// Called by the event source after it has added an event.
    /// </summary>
    public void Set()
    {
        Interlocked.Increment(ref m_count);
        Manager?.Wake(this);
    }
}

public class PollServiceEventArgs : EventArgs
{
    public HasEventsMethod HasEvents;
    public GetEventsMethod GetEvents;
    public NoEventsMethod NoEvents;
    public RequestMethod Request;
    public DropMethod Drop;
    public UUID Id;
    public int TimeOutms;

    public string Url { get; set; }

    /// <summary>
    /// Number of requests received for this poll service.
    /// </summary>
    public int RequestsReceived { get; set; }

    /// <summary>
    /// Number of requests handled by this poll service.
    /// </summary>
    public int RequestsHandled { get; set; }

    public PollServiceSignal EventSignal { get; init; } = new();

    /// <summary>
    /// Called by the event source after it has added an event.
    /// </summary>
    public void Signal() => EventSignal.Set();

    public PollServiceEventArgs(
        RequestMethod pRequest,
        string pUrl,
        HasEventsMethod pHasEvents, GetEventsMethod pGetEvents, NoEventsMethod pNoEvents,
        DropMethod pDrop, UUID pId, int pTimeOutms)
    {
        Request = pRequest;
        Url = pUrl;
        HasEvents = pHasEvents;
        GetEvents = pGetEvents;
        NoEvents = pNoEvents;
        Drop = pDrop;
        Id = pId;
        TimeOutms = pTimeOutms;
    }
}
