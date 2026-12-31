/* Copyright (c) 2026 PlaySim contributors
 * SPDX-License-Identifier: MPL-2.0
 */

using Xunit;

namespace OpenSim.Framework.Tests;

public class ThreadPoolFloorTests
{
    [Fact]
    public void AnUnsetFloorPreservesTheRuntimeMinimum()
    {
        ThreadPool.GetMinThreads(out int workers, out int io);
        Util.SetThreadPoolFloor(0, 0);
        ThreadPool.GetMinThreads(out int actualWorkers, out int actualIO);
        Assert.Equal(workers, actualWorkers);
        Assert.Equal(io, actualIO);
    }
}
