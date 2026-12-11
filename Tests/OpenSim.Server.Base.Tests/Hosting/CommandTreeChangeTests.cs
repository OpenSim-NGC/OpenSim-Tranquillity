/*
 * Copyright (c) 2026 OpenSim contributors
 *
 * This Source Code Form is subject to the terms of the
 * Mozilla Public License, v. 2.0. If a copy of the MPL was not distributed
 * with this file, You can obtain one at http://mozilla.org/MPL/2.0/.
 */

using OpenSim.Framework.Console;
using Xunit;

namespace OpenSim.Server.Base.Tests.Hosting;

/// <summary>
/// A region that restarts registers its console commands again, from its own thread. "region restart abort" and
/// "region set ..." typed while a region restarted failed with "Collection was modified; enumeration operation may
/// not execute", because the console walked the same command lists and tree that were being changed.
/// </summary>
public sealed class CommandTreeChangeTests
{
    /// <summary>The handler of a per-region command registers that command again for another region, as a
    /// region does when it comes back from a restart.</summary>
    [Fact]
    public void Resolve_HandlerRegistersTheSameCommandAgain_RunsAndDoesNotThrow()
    {
        Commands commands = new();
        int ran = 0;
        void Handler(string module, string[] args)
        {
            ran++;
            commands.AddCommand("Regions", false, "region set", "region set", "test", (m, a) => ran++);
        }
        commands.AddCommand("Regions", false, "region set", "region set", "test", Handler);

        string[] resolved = commands.Resolve(["region", "set", "max-agent-limit", "60"]);

        Assert.Equal(["region", "set", "max-agent-limit", "60"], resolved);
        Assert.Equal(1, ran);
        commands.Resolve(["region", "set"]);
        Assert.Equal(3, ran);
    }

    [Fact]
    public void Resolve_WhileAnotherThreadAddsCommands_DoesNotThrow()
    {
        Commands commands = new();
        commands.AddCommand("Regions", false, "region show", "region show", "test", (m, a) => { });
        using CancellationTokenSource stop = new(TimeSpan.FromSeconds(2));
        Task adder = Task.Run(() =>
        {
            for (int i = 0; !stop.IsCancellationRequested; i++)
            {
                commands.AddCommand("Regions", false, $"region c{i}", "region c", "test", (m, a) => { });
                commands.AddCommand("Other", false, $"top{i} x", "top x", "test", (m, a) => { });
            }
        });

        Exception? error = null;
        while (!stop.IsCancellationRequested && error == null)
        {
            error = Record.Exception(() =>
            {
                commands.Resolve(["region", "show"]);
                commands.FindNextOption(["region", "sh"], false);
                commands.HasCommand("region show");
            });
        }
        adder.Wait();

        Assert.Null(error);
    }
}
