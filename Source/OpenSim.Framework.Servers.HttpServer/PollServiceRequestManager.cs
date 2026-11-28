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
using System.Reflection;
using OpenSim.Framework.Monitoring;

using Microsoft.Extensions.Logging;
using OpenSim.Framework;

namespace OpenSim.Framework.Servers.HttpServer;

public class PollServiceRequestManager
{
    private static readonly ILogger m_log = LoggerProvider.CreateLogger(MethodBase.GetCurrentMethod().DeclaringType);

    // The signals that have requests with nothing to send yet; each signal holds its own. They are checked again
    // at the next periodic recheck, or at once when their source signals. Held by signal so that a signal costs
    // the same however many other requests are waiting.
    private readonly HashSet<PollServiceSignal> m_parked = new();
    private readonly object m_parkedLock = new();
    private readonly int m_WorkerThreadCount = 0;
    private ObjectJobEngine m_workerPool;
    private Thread m_retrysThread;

    private volatile bool m_running = false;

    public PollServiceRequestManager(bool performResponsesAsync, uint pWorkerThreadCount, int pTimeout)
    {
        m_WorkerThreadCount = (int)pWorkerThreadCount;
    }

    public void Start()
    {
        if(m_running)
            return;

        m_running = true;
        m_workerPool = new ObjectJobEngine(PoolWorkerJob, "PollServiceWorker", 4000, m_WorkerThreadCount);

        m_retrysThread = WorkManager.StartThread(
            CheckRetries,
            string.Format("PollServiceWatcherThread"),
            ThreadPriority.Normal,
            true,
            true,
            null,
            1000 * 60 * 10);
    }

    private void ReQueueEvent(PollServiceHttpRequest req)
    {
        lock (m_parkedLock)
        {
            if (m_running)
                Park(req);
        }
    }

    // The caller holds m_parkedLock.
    private void Park(PollServiceHttpRequest req)
    {
        PollServiceSignal signal = req.PollServiceArgs.EventSignal;
        signal.Waiting.Add(req);
        m_parked.Add(signal);
    }

    // The caller holds m_parkedLock, and removes the signal from m_parked.
    private void CheckWaiting(PollServiceSignal signal)
    {
        foreach (PollServiceHttpRequest req in signal.Waiting)
            m_workerPool.Enqueue(req);
        signal.Waiting.Clear();
    }

    // As ReQueueEvent, for a request that was found to have no events. A signal that arrived after
    // signalsBeforeCheck was read found nothing parked to wake, so the request is checked again now.
    private void ParkUnlessSignalled(PollServiceHttpRequest req, int signalsBeforeCheck)
    {
        lock (m_parkedLock)
        {
            if (!m_running)
                return;

            if (req.PollServiceArgs.EventSignal.Count == signalsBeforeCheck)
                Park(req);
            else
                m_workerPool.Enqueue(req);
        }
    }

    internal void Wake(PollServiceSignal signal)
    {
        lock (m_parkedLock)
        {
            if (m_running && m_parked.Remove(signal))
                CheckWaiting(signal);
        }
    }

    public void Enqueue(PollServiceHttpRequest req)
    {
        if(m_running)
        {
            req.PollServiceArgs.EventSignal.Manager = this;
            m_workerPool.Enqueue(req);
        }
    }

    private void CheckRetries()
    {
        while (m_running)
        {
            Thread.Sleep(100);
            Watchdog.UpdateThread();
            RecheckParked();
        }
    }

    private void RecheckParked()
    {
        lock (m_parkedLock)
        {
            if (!m_running)
                return;

            foreach (PollServiceSignal signal in m_parked)
                CheckWaiting(signal);
            m_parked.Clear();
        }
    }

    public void Stop()
    {
        if(!m_running)
            return;

        m_running = false;

        Thread.Sleep(100); // let the world move

        try
        {
            PollServiceHttpRequest[] parked;
            lock (m_parkedLock)
            {
                parked = m_parked.SelectMany(signal => signal.Waiting).ToArray();
                foreach (PollServiceSignal signal in m_parked)
                    signal.Waiting.Clear();
                m_parked.Clear();
            }
            foreach (PollServiceHttpRequest req in parked)
                req.DoHTTPstop();
        }
        catch
        {
        }

        int count = 10;
        while(-- count > 0 && m_workerPool.Count > 0)
            Thread.Sleep(100);

        m_workerPool.Dispose();
        m_workerPool = null;
    }

    // work threads

    private void PoolWorkerJob(object o)
    {
        if (o is not PollServiceHttpRequest req)
            return;
        try
        {
            if (!req.Request.Context.CanSend())
            {
                req.PollServiceArgs.Drop?.Invoke(req.RequestID, req.PollServiceArgs.Id);
                return;
            }

            if(!m_running)
            {
                req.DoHTTPstop();
                return;
            }

            if (req.Request.Context.IsSending())
            {
                ReQueueEvent(req);
                return;
            }

            // Read before the check, so a signal that arrives during it is not missed.
            int signals = req.PollServiceArgs.EventSignal.Count;

            if (req.PollServiceArgs.HasEvents(req.RequestID, req.PollServiceArgs.Id))
            {
                try
                {
                    Hashtable responsedata = req.PollServiceArgs.GetEvents(req.RequestID, req.PollServiceArgs.Id);
                    req.DoHTTPGruntWork(responsedata);
                }
                catch { }
            }
            else
            {
                if ((Environment.TickCount - req.RequestTime) > req.PollServiceArgs.TimeOutms)
                {
                    try
                    {
                        req.DoHTTPGruntWork(req.PollServiceArgs.NoEvents(req.RequestID, req.PollServiceArgs.Id));
                    }
                    catch { }
                }
                else
                {
                    ParkUnlessSignalled(req, signals);
                }
            }
        }
        catch (Exception e)
        {
            m_log.LogError($"Exception in poll service thread: {e}");
        }
    }
}
