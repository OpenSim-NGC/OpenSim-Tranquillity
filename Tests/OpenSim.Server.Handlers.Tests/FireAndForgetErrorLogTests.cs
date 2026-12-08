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

using OpenSim.Framework;
using OpenSim.Tests.Common;
using Xunit;

namespace OpenSim.Server.Handlers.Tests;

/// <summary>
/// A queued call (Util.FireAndForget) that throws is logged with its exception, so the log shows where it failed.
/// Under load the region logged "Util STP threadfunc N terminated with error Value cannot be null." and nothing more:
/// no stack, no name of the call.
/// </summary>
[Collection("LogCapture")]
public class FireAndForgetErrorLogTests
{
    [Fact]
    public void AQueuedCallThatThrowsIsLoggedWithItsNameAndStack()
    {
        FireAndForgetMethod before = Util.FireAndForgetMethod;
        using var log = new LogCapture();
        try
        {
            // None runs the call at once, through the same wrapper as the pool
            Util.FireAndForgetMethod = FireAndForgetMethod.None;
            Util.FireAndForget(_ => ThrowsNull(), null, "close-race-test");
        }
        finally
        {
            Util.FireAndForgetMethod = before;
        }

        string line = Assert.Single(log.Messages, m => m.Contains("terminated with error"));
        Assert.Contains("close-race-test", line);
        ArgumentNullException e = Assert.IsType<ArgumentNullException>(Assert.Single(log.Exceptions));
        Assert.Contains(nameof(ThrowsNull), e.StackTrace);
    }

    private static void ThrowsNull() => ArgumentNullException.ThrowIfNull((object)null, "value");
}
