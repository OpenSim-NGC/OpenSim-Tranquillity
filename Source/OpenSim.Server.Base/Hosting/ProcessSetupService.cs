/*
 * Copyright (c) 2025, Tranquillity - OpenSimulator NGC
 * Utopia Skye LLC
 *
 * This Source Code Form is subject to the terms of the
 * Mozilla Public License, v. 2.0. If a copy of the MPL was not distributed
 * with this file, You can obtain one at http://mozilla.org/MPL/2.0/.
 */

using Microsoft.Extensions.Logging;
using OpenSim.Framework;

namespace OpenSim.Server.Base.Hosting;

public sealed class ProcessSetupService : IProcessSetupService
{
    private readonly ILogger<ProcessSetupService> _logger;

    public ProcessSetupService(ILogger<ProcessSetupService> logger)
    {
        _logger = logger;
    }

    public void ApplyDefaults()
    {
        Apply(new ProcessSetupOptions());
    }

    public void Apply(ProcessSetupOptions options)
    {
        if (options.SetCurrentCulture)
            Culture.SetCurrentCulture();

        if (options.SetDefaultCurrentCulture)
            Culture.SetDefaultCurrentCulture();

        WebUtil.ConfigureHTTPDefaults(options.DefaultConnectionLimit, options.MaxServicePointIdleTime,
            options.DnsRefreshTimeout, options.Expect100Continue);

        if (options.UseNagleAlgorithm == true)
            _logger.LogWarning("UseNagleAlgorithm=true is not supported by the shared HTTP transport; TCP_NODELAY remains enabled.");

        if (options.ConfigureThreadPoolMaxThreads)
        {
            ThreadPool.GetMaxThreads(out int workerThreads, out int iocpThreads);

            int boundedWorkerThreads = Math.Max(options.MinWorkerThreads, Math.Min(workerThreads, options.MaxWorkerThreads));
            int boundedIocpThreads = Math.Max(options.MinIocpThreads, Math.Min(iocpThreads, options.MaxIocpThreads));

            if (!ThreadPool.SetMaxThreads(boundedWorkerThreads, boundedIocpThreads))
                _logger.LogWarning("Unable to set thread pool max threads to worker={WorkerThreads}, iocp={IocpThreads}", boundedWorkerThreads, boundedIocpThreads);
        }
    }

    /// <summary>
    /// Raises the .NET thread pool's minimum of worker threads to <paramref name="wanted"/>, never lowers it.
    /// </summary>
    /// <remarks>
    /// Below its minimum the pool gives queued work a new thread at once; above it the runtime adds threads slowly,
    /// a few a second. A region server blocks pool threads for seconds at a time (a teleport waits on the
    /// destination, each client's packet queue is worked on the pool), so with a few dozen avatars the default
    /// minimum (the number of cores) is reached and every queued job, timer and packet then waits seconds for a
    /// thread. Returns the minimum now in force; 0 or less leaves it as it is.
    /// </remarks>
    public static int RaiseMinWorkerThreads(int wanted, ILogger logger = null)
    {
        ThreadPool.GetMinThreads(out int workerMin, out int iocpMin);
        if (wanted <= workerMin)
            return workerMin;

        ThreadPool.GetMaxThreads(out int workerMax, out _);
        int target = Math.Min(wanted, workerMax);
        if (target <= workerMin)
            return workerMin;

        if (!ThreadPool.SetMinThreads(target, iocpMin))
        {
            logger?.LogWarning("Unable to raise the thread pool's minimum of worker threads from {Current} to {Wanted}", workerMin, target);
            return workerMin;
        }

        logger?.LogInformation("Thread pool minimum of worker threads raised from {Previous} to {Now}", workerMin, target);
        return target;
    }
}
