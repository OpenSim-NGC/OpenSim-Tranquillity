/*
 * Copyright (c) 2026 Legion Builds
 *
 * This Source Code Form is subject to the terms of the Mozilla Public
 * License, v. 2.0. If a copy of the MPL was not distributed with this
 * file, You can obtain one at https://mozilla.org/MPL/2.0/.
 */

using System.Collections;
using Microsoft.Extensions.Logging;
using OpenMetaverse;
using OpenSim.Framework;
using OpenSim.Framework.TrustedHypergrid;
using Xunit;

namespace OpenSim.TrustedHypergrid.Tests;

/// <summary>
/// A signed call whose timestamp is outside the tolerance is classified Open. When the key belongs to a registered
/// grid the operator needs to know (a clock that drifted turns a trusted grid into an Open one), so the line is a
/// Warning with the fingerprint; for a key the registry does not know it stays Information. The logger factory and
/// the log gate clock are process-wide; this assembly runs its classes one at a time (AssemblyInfo.cs).
/// </summary>
public class ClockSkewLogTests : IDisposable
{
    private const string Method = "get_region";

    private sealed class Capture : ILoggerFactory
    {
        public readonly List<(LogLevel Level, string Text)> Lines = new();
        public ILogger CreateLogger(string category) => new L(this);
        public void AddProvider(ILoggerProvider provider) { }
        public void Dispose() { }

        private sealed class L : ILogger
        {
            private readonly Capture m_c;
            public L(Capture c) => m_c = c;
            public IDisposable BeginScope<TState>(TState state) where TState : notnull => null;
            public bool IsEnabled(LogLevel logLevel) => true;
            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception exception,
                Func<TState, Exception, string> formatter)
            { lock (m_c.Lines) m_c.Lines.Add((logLevel, formatter(state, exception))); }
        }
    }

    private sealed class FixedLookup : IGridTrustLookup
    {
        private readonly string m_fingerprint;
        public FixedLookup(string fingerprint) => m_fingerprint = fingerprint;
        public bool TryResolveByFingerprint(string keyFingerprint, out UUID gridId, out int tier)
        {
            gridId = UUID.Random();
            tier = GridTrustContext.TierTrusted;
            return keyFingerprint == m_fingerprint;
        }
    }

    private long m_ms = 9_000_000;
    private readonly Capture m_capture = new();
    private readonly ILoggerFactory m_previous;

    public ClockSkewLogTests()
    {
        m_previous = LoggerProvider.LoggerFactory;
        LoggerProvider.LoggerFactory = m_capture;
        RateLimitedLog.UseClockForTesting(() => m_ms);
    }

    public void Dispose()
    {
        RateLimitedLog.UseClockForTesting(null);
        LoggerProvider.LoggerFactory = m_previous;
    }

    private List<(LogLevel Level, string Text)> SkewLines()
    {
        lock (m_capture.Lines) return m_capture.Lines.Where(l => l.Text.Contains("timestamp skew")).ToList();
    }

    private static GridTrustContext VerifyWithSkew(GridKeypair key, IGridTrustLookup lookup)
    {
        var signer = new GridSignatureSigner(key);
        var p = new Hashtable { { "region_id", "abc" } };
        DateTime signedAt = DateTime.UtcNow.AddSeconds(-3600);
        SignatureMaterial material = signer.Sign(Method, p, signedAt);
        return new GridSignatureVerifier(lookup).Verify(material, Method, p, DateTime.UtcNow);
    }

    [Fact]
    public void SkewFromARegisteredKey_IsAWarningWithTheFingerprint_AndStillOpen()
    {
        GridKeypair key = GridKeypair.Generate();

        GridTrustContext ctx = VerifyWithSkew(key, new FixedLookup(key.Fingerprint));

        Assert.Equal(GridTrustContext.TierOpen, ctx.Tier);
        var lines = SkewLines();
        Assert.Single(lines);
        Assert.Equal(LogLevel.Warning, lines[0].Level);
        Assert.Contains(key.Fingerprint, lines[0].Text);
    }

    [Fact]
    public void SkewFromAnUnregisteredKey_StaysInformation_AndStillOpen()
    {
        GridKeypair key = GridKeypair.Generate();

        GridTrustContext ctx = VerifyWithSkew(key, new FixedLookup("not-this-key"));

        Assert.Equal(GridTrustContext.TierOpen, ctx.Tier);
        var lines = SkewLines();
        Assert.Single(lines);
        Assert.Equal(LogLevel.Information, lines[0].Level);
    }

    [Fact]
    public void SkewWithNoRegistry_StaysInformation()
    {
        VerifyWithSkew(GridKeypair.Generate(), null);

        var lines = SkewLines();
        Assert.Single(lines);
        Assert.Equal(LogLevel.Information, lines[0].Level);
    }

    [Fact]
    public void SkewFromARegisteredKey_IsStillRateLimited()
    {
        GridKeypair key = GridKeypair.Generate();
        var lookup = new FixedLookup(key.Fingerprint);

        for (int i = 0; i < 50; i++)
        {
            VerifyWithSkew(key, lookup);
            m_ms += 100;
        }

        Assert.Single(SkewLines());
    }
}
