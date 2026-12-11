/*
 * Copyright (c) 2026 OpenSim contributors
 *
 * This Source Code Form is subject to the terms of the
 * Mozilla Public License, v. 2.0. If a copy of the MPL was not distributed
 * with this file, You can obtain one at http://mozilla.org/MPL/2.0/.
 */

using Microsoft.Extensions.Logging;
using OpenSim.Framework;
using OpenSim.Framework.Console;
using Xunit;

namespace OpenSim.Server.Base.Tests.Hosting;

/// <summary>
/// A console command that threw on a missing or bad argument ("set water height", "config save /no-such-dir/x.ini",
/// "edit scale ... x y z" and many more) went out of the console's prompt and was logged as "ERROR Unhandled error
/// during console prompt" with a full stack trace. It is now one WARN line naming the command and the error.
/// </summary>
[Collection("MainConsole")]
public sealed class ConsoleCommandErrorTests : IDisposable
{
    private readonly TextReader m_in = System.Console.In;
    private readonly TextWriter m_out = System.Console.Out;
    private readonly ILoggerFactory m_loggerFactory = LoggerProvider.LoggerFactory;
    private readonly CapturingProvider m_logs = new();

    public ConsoleCommandErrorTests()
    {
        System.Console.SetOut(new StringWriter());
        LoggerProvider.LoggerFactory = LoggerFactory.Create(b => b.AddProvider(m_logs).SetMinimumLevel(LogLevel.Trace));
    }

    public void Dispose()
    {
        System.Console.SetIn(m_in);
        System.Console.SetOut(m_out);
        LoggerProvider.LoggerFactory = m_loggerFactory;
    }

    private static string Type(CommandConsole console, string line)
    {
        System.Console.SetIn(new StringReader(line + "\n"));
        return console.ReadLine("Test# ", true, true);
    }

    [Fact]
    public void ReadLine_CommandThatThrows_IsOneWarningAndTheConsoleGoesOn()
    {
        CommandConsole console = new("Test");
        console.Commands.AddCommand("Estates", false, "set water height", "set water height <height>", "test",
            (module, args) => _ = float.Parse(args[3]));

        string result = Type(console, "set water height");

        Assert.Equal(string.Empty, result);
        (LogLevel level, string message, Exception? error) = Assert.Single(m_logs.Entries, e => e.Level >= LogLevel.Warning);
        Assert.Equal(LogLevel.Warning, level);
        Assert.Contains("set water height", message);
        Assert.Contains("Index was outside the bounds of the array", message);
        Assert.Null(error);
        Assert.Contains(m_logs.Entries, e => e.Level == LogLevel.Debug && e.Error is IndexOutOfRangeException);
    }

    [Fact]
    public void ReadLine_CommandThatWorks_RunsIt()
    {
        CommandConsole console = new("Test");
        int ran = 0;
        console.Commands.AddCommand("Estates", false, "set water height", "set water height <height>", "test",
            (module, args) => ran++);

        Assert.Equal(string.Empty, Type(console, "set water height 20"));
        Assert.Equal(1, ran);
        Assert.DoesNotContain(m_logs.Entries, e => e.Level >= LogLevel.Warning);
    }

    [Fact]
    public void ReadLine_LineThatIsNotACommand_IsReturned()
    {
        CommandConsole console = new("Test");

        Assert.Equal("no such command", Type(console, "no such command"));
    }

    private sealed class CapturingProvider : ILoggerProvider
    {
        public List<(LogLevel Level, string Message, Exception? Error)> Entries { get; } = new();

        public ILogger CreateLogger(string categoryName) => new Logger(this);

        public void Dispose()
        {
        }

        private sealed class Logger(CapturingProvider owner) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

            public bool IsEnabled(LogLevel logLevel) => true;

            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
                Func<TState, Exception?, string> formatter)
            {
                lock (owner.Entries)
                    owner.Entries.Add((logLevel, formatter(state, exception), exception));
            }
        }
    }
}
