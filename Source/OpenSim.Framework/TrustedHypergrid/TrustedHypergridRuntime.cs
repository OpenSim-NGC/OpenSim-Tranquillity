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

using System.IO;
using System.Reflection;
using Microsoft.Extensions.Logging;
using Nini.Config;

namespace OpenSim.Framework.TrustedHypergrid;

/// <summary>
/// The operational holder for the local grid's Trusted Hypergrid identity (ADR-010 config surface;
/// Design Brief §8). Built once from <c>[TrustedHypergrid]</c> in <c>GridServer.HG.ini</c>.
///
/// When <see cref="Enabled"/> is false NOTHING is loaded — no key file is read or written, no
/// signer, no verifier — so behaviour is byte-identical to stock. When true, the keypair is loaded
/// from <c>PrivateKeyFile</c>, or generated and saved there on first run, and the fingerprint is
/// logged at INFO. The private key never touches the database and is never committed.
/// </summary>
public sealed class TrustedHypergridRuntime
{
    private static readonly ILogger m_log = LoggerProvider.CreateLogger(MethodBase.GetCurrentMethod().DeclaringType);

    public const string ConfigSection = "TrustedHypergrid";
    public const string DefaultKeyFile = "TrustedHypergridSecret.ini";

    public bool Enabled { get; }
    public GridKeypair Keypair { get; }
    public GridSignatureSigner Signer { get; }
    public GridSignatureVerifier Verifier { get; }

    /// <summary>True when this load generated a fresh keypair rather than loading an existing one.</summary>
    public bool KeypairWasGenerated { get; }

    public string Fingerprint => Keypair?.Fingerprint;

    /// <summary>
    /// This grid's gatekeeper URI (normalised), taken from <c>GatekeeperURI</c> in [Startup],
    /// [Hypergrid], [GatekeeperService] or [UserAgentService] — the same lookup the gatekeeper
    /// itself uses. Sent as the advisory <c>tg_uri</c> on signed calls. Null when unconfigured.
    /// </summary>
    public string HomeUri { get; }

    private TrustedHypergridRuntime()
    {
        Enabled = false;
    }

    private TrustedHypergridRuntime(GridKeypair keypair, GridSignatureVerifier verifier, bool generated, string homeUri)
    {
        Enabled = true;
        Keypair = keypair;
        HomeUri = homeUri;
        Signer = new GridSignatureSigner(keypair, homeUri);
        Verifier = verifier;
        KeypairWasGenerated = generated;
    }

    private static readonly string[] s_gatekeeperUriSections = { "Startup", "Hypergrid", "GatekeeperService", "UserAgentService" };

    /// <summary>Resolve and normalise this grid's GatekeeperURI from config; null (with a warning) if absent or malformed.</summary>
    private static string ResolveHomeUri(IConfigSource config)
    {
        string raw = Util.GetConfigVarFromSections<string>(config, "GatekeeperURI", s_gatekeeperUriSections, string.Empty);
        if (string.IsNullOrWhiteSpace(raw))
        {
            m_log.LogWarning("[TRUSTED HG]: no GatekeeperURI configured; outbound calls will carry no tg_uri and cannot be recorded by URI on the far side");
            return null;
        }
        try
        {
            return HGUriNormalizer.Normalize(raw);
        }
        catch (ArgumentException e)
        {
            m_log.LogWarning(e, "[TRUSTED HG]: GatekeeperURI {0} is not an absolute URI; outbound calls will carry no tg_uri", raw);
            return null;
        }
    }

    /// <summary>A disabled runtime: no key, no signer, no verifier.</summary>
    public static TrustedHypergridRuntime Disabled() => new();

    /// <summary>
    /// Build the runtime from config. <paramref name="lookup"/> resolves a verified fingerprint to
    /// a registry tier; null (the default) means a verified caller classifies as Open.
    /// </summary>
    public static TrustedHypergridRuntime FromConfig(IConfigSource config, IGridTrustLookup lookup = null)
    {
        IConfig c = config?.Configs[ConfigSection];
        bool enabled = c != null && c.GetBoolean("Enabled", false);
        if (!enabled)
            return Disabled();

        string file = c.GetString("PrivateKeyFile", DefaultKeyFile);
        string path = Path.GetFullPath(file);

        GridKeypair keypair;
        bool generated;
        if (File.Exists(path))
        {
            keypair = GridKeypair.Load(path);
            generated = false;
            m_log.LogInformation("[TRUSTED HG]: loaded grid identity from {0}, fingerprint {1}", path, keypair.Fingerprint);
        }
        else
        {
            keypair = GridKeypair.Generate();
            keypair.Save(path);
            generated = true;
            m_log.LogInformation("[TRUSTED HG]: generated new grid identity at {0}, fingerprint {1}", path, keypair.Fingerprint);
            if (lookup != null && lookup.HasRegisteredGrids())
                m_log.LogWarning("[TRUSTED HG]: generated a new key at {0} while the trust registry already holds grids: existing trust relationships will see a new key. If {1} was lost or moved, restore the old file before this grid signs anything.",
                    path, path);
        }

        string homeUri = ResolveHomeUri(config);
        if (homeUri != null)
            m_log.LogDebug("[TRUSTED HG]: signing outbound calls as {0}", homeUri);

        return new TrustedHypergridRuntime(keypair, new GridSignatureVerifier(lookup), generated, homeUri);
    }
}
