/*
 * Copyright (c) 2026 Legion Builds
 * Copyright (c) Contributors, http://opensimulator.org/
 * See CONTRIBUTORS.TXT for a full list of copyright holders.
 *
 * Redistribution and use in source and binary forms, with or without
 * modification, are permitted provided that the following conditions are met:
 *     * Redistributions of source code must retain the above copyright
 *       notice, this list of conditions and the following disclaimer.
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

using System;
using System.Collections;
using System.Reflection;
using Microsoft.Extensions.Logging;
using Nini.Config;
using OpenMetaverse;

namespace OpenSim.Framework.TrustedHypergrid;

/// <summary>
/// Process-wide ambient entry points that HG call sites use to sign outbound requests and classify
/// inbound ones (Design Brief §5, §6). Everything here is a safe no-op until the runtime is
/// initialised and <see cref="TrustedHypergridRuntime.Enabled"/> — a call site can call these
/// unconditionally and, when the feature is off or unconfigured, nothing changes.
/// </summary>
public static class TrustedHypergridHooks
{
    private static readonly ILogger m_log = LoggerProvider.CreateLogger(MethodBase.GetCurrentMethod().DeclaringType);

    private static readonly object s_lock = new();
    private static bool s_initialized;

    /// <summary>The active runtime, or null before initialisation. Settable for tests.</summary>
    public static TrustedHypergridRuntime Runtime { get; set; }

    /// <summary>
    /// The trust registry the runtime's verifier resolves against, or null when none was supplied
    /// (verified callers then classify as Open). Also consulted for first-contact recording when it
    /// implements <see cref="IGridTrustRecorder"/>. Settable for tests.
    /// </summary>
    public static IGridTrustLookup Lookup { get; set; }

    /// <summary>
    /// Initialise the process runtime once from config. Idempotent: the first caller (the inbound
    /// gatekeeper connector, which owns the config) wins; later calls are no-ops.
    /// <paramref name="lookup"/> is the trust registry; null leaves the verifier without one,
    /// where a verified caller resolves to no grid and classifies Open.
    /// </summary>
    public static void EnsureInitialized(IConfigSource config, IGridTrustLookup lookup = null)
    {
        if (s_initialized)
            return;

        lock (s_lock)
        {
            if (s_initialized)
                return;

            try
            {
                Lookup = lookup;
                Runtime = TrustedHypergridRuntime.FromConfig(config, lookup);
            }
            catch (Exception e)
            {
                // Never let identity setup break service startup; degrade to disabled.
                m_log.LogWarning(e, "[TRUSTED HG]: failed to initialise runtime; feature disabled for this process.");
                Runtime = TrustedHypergridRuntime.Disabled();
            }

            s_initialized = true;
        }
    }

    /// <summary>
    /// Attach the four <c>tg_*</c> signature keys to an outbound XML-RPC param Hashtable. No-op when
    /// the feature is disabled/unconfigured, leaving the Hashtable byte-identical to unsigned.
    /// </summary>
    public static void SignOutbound(Hashtable parameters, string method)
    {
        if (parameters == null)
            return;

        TrustedHypergridRuntime rt = Runtime;
        if (rt != null && rt.Enabled && rt.Signer != null)
        {
            rt.Signer.SignInto(parameters, method, DateTime.UtcNow);
            return;
        }

        // A process with no grid key of its own (a region server) may ask its grid's signing service instead;
        // only get_region is ever sent there, and a failure leaves the call unsigned.
        RegionSigningClient remote = RegionSigner;
        if (remote != null && method == RegionSigningProtocol.Method)
            remote.TrySignInto(method, parameters);
    }

    /// <summary>
    /// The client for the grid's region signing service, or null (the default) when this process does not use one.
    /// Settable for tests.
    /// </summary>
    public static RegionSigningClient RegionSigner { get; set; }

    private static bool s_regionSignerInitialized;

    /// <summary>
    /// Set up <see cref="RegionSigner"/> once from <c>[TrustedHypergrid] RegionSigningServiceURI</c>. Region modules that make
    /// Hypergrid calls call this from their <c>Initialise</c>; with the setting empty (the default) nothing changes.
    /// </summary>
    public static void EnsureRegionSigner(IConfigSource config)
    {
        lock (s_lock)
        {
            if (s_regionSignerInitialized)
                return;
            RegionSigner = RegionSigningClient.FromConfig(config);
            s_regionSignerInitialized = true;
        }
    }

    /// <summary>
    /// Classify an inbound XML-RPC request from its param Hashtable and log the resulting tier at
    /// DEBUG. Returns null when the feature is disabled. NEVER rejects and NEVER throws (ADR-005):
    /// no material, malformed, unknown, expired or replayed all yield an Open context and the caller
    /// proceeds normally. Classifying records nothing in the registry; see <see cref="RecordFirstContact"/>.
    /// </summary>
    public static GridTrustContext ClassifyInbound(Hashtable parameters, string method)
    {
        TrustedHypergridRuntime rt = Runtime;
        if (rt == null || !rt.Enabled || rt.Verifier == null)
            return null;

        SignatureMaterial material = SignatureMaterial.FromHashtable(parameters);
        GridTrustContext ctx = rt.Verifier.Verify(material, method, parameters, DateTime.UtcNow);

        m_log.LogDebug("[TRUSTED HG]: inbound {0} classified tier={1} outcome={2} grid={3}",
            method, ctx.Tier, ctx.Outcome, ctx.GridId);

        return ctx;
    }

    /// <summary>
    /// Classify an inbound XML-RPC request (as <see cref="ClassifyInbound(Hashtable, string)"/>)
    /// and publish the result as <see cref="GridTrustContext.Current"/> for the duration of the
    /// returned scope. Wrap the whole request body in a <c>using</c> so the context is
    /// cleared on every exit path and can never leak into the next request. When the feature is
    /// disabled the classification is null and the scope publishes "no context" (Open), so a
    /// disabled grid behaves exactly as one without this code.
    /// <para>The caller records first contact only once its own work has succeeded, by calling
    /// <see cref="InboundScope.RecordContact"/>; a request that fails records nothing.</para>
    /// </summary>
    public static InboundScope Classify(Hashtable parameters, string method)
    {
        GridTrustContext ctx = ClassifyInbound(parameters, method);
        return new InboundScope(parameters, ctx, GridTrustContext.Enter(ctx));
    }

    /// <summary>
    /// Record first contact (Design Brief §3) for a signature-verified caller whose home URI is
    /// known: from <paramref name="claimedHomeUri"/> if the transport supplies one, otherwise from
    /// the advisory <c>tg_uri</c> the caller sent. Recorded as Open/pending; a repeat contact
    /// refreshes last-seen; a changed key is flagged — never promoted, never refused. A caller that
    /// was not verified, or sent no URI, is not recorded. Never throws; a failure leaves the
    /// classification as it was (ADR-005).
    /// </summary>
    public static GridTrustContext RecordFirstContact(Hashtable parameters, GridTrustContext ctx, string claimedHomeUri = null)
    {
        if (ctx == null || ctx.Outcome != VerificationOutcome.Verified || !(Lookup is IGridTrustRecorder recorder))
            return ctx;

        SignatureMaterial material = SignatureMaterial.FromHashtable(parameters);
        string homeUri = !string.IsNullOrWhiteSpace(claimedHomeUri) ? claimedHomeUri : material?.Uri;
        if (material == null || string.IsNullOrWhiteSpace(homeUri))
            return ctx;

        return Record(recorder, ctx, material, homeUri, DateTime.UtcNow);
    }

    // A caller chooses how often it reaches this, so the failure line is written once a minute with a count.
    private static readonly RateLimitedLog s_recordFailedLog = new();

    /// <summary>
    /// TOFU record and re-resolve. Any failure leaves the context exactly as verified (ADR-005).
    /// </summary>
    private static GridTrustContext Record(IGridTrustRecorder recorder, GridTrustContext ctx,
        SignatureMaterial material, string claimedHomeUri, DateTime now)
    {
        try
        {
            byte[] publicKey = Convert.FromBase64String(material.Key);
            string fingerprint = HGSignatureEnvelope.Sha256Hex(publicKey);
            recorder.RecordPresentedKey(claimedHomeUri, publicKey, fingerprint, now);

            if (ctx.GridId == UUID.Zero && Lookup.TryResolveByFingerprint(fingerprint, out UUID gridId, out int tier))
            {
                return new GridTrustContext
                {
                    GridId = gridId,
                    Tier = tier,
                    Outcome = ctx.Outcome,
                };
            }
        }
        catch (Exception e)
        {
            s_recordFailedLog.Log(m_log, LogLevel.Warning, e, "[TRUSTED HG]: first-contact recording failed for {0}; classification unchanged", claimedHomeUri);
        }
        return ctx;
    }
}

/// <summary>
/// The scope <see cref="TrustedHypergridHooks.Classify"/> returns: it holds the classification of one inbound
/// request, publishes it as <see cref="GridTrustContext.Current"/> until disposed, and records first contact when
/// the handler asks.
/// </summary>
public sealed class InboundScope : IDisposable
{
    private readonly Hashtable m_parameters;
    private readonly IDisposable m_scope;

    internal InboundScope(Hashtable parameters, GridTrustContext context, IDisposable scope)
    {
        m_parameters = parameters;
        Context = context;
        m_scope = scope;
    }

    /// <summary>The classification, or null when the feature is disabled.</summary>
    public GridTrustContext Context { get; }

    /// <summary>
    /// Record this caller in the registry (first contact, last-seen or a key change). Call it when the request has
    /// succeeded; a request that failed is not recorded. Does nothing for an unverified caller.
    /// </summary>
    public void RecordContact() => TrustedHypergridHooks.RecordFirstContact(m_parameters, Context);

    public void Dispose() => m_scope.Dispose();
}
