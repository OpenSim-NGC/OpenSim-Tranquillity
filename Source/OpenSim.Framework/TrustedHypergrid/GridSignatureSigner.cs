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
using System.Security.Cryptography;
using Org.BouncyCastle.Crypto.Parameters;
using Org.BouncyCastle.Crypto.Signers;

namespace OpenSim.Framework.TrustedHypergrid;

/// <summary>
/// Produces the outbound signature material (Design Brief §5) for a call, using the local grid's
/// Ed25519 keypair. Uses <see cref="HGSignatureEnvelope"/> for canonicalisation — the same path
/// the verifier uses — so the two never drift.
/// </summary>
public sealed class GridSignatureSigner
{
    private static readonly ILogger m_log = LoggerProvider.CreateLogger(MethodBase.GetCurrentMethod().DeclaringType);
    private static readonly RateLimitedLog s_unsignedLog = new();

    private readonly GridKeypair m_keypair;

    /// <summary>
    /// This grid's own gatekeeper URI, sent as the advisory <c>tg_uri</c> so the far side can
    /// record first contact against a URI (§3). Null when unknown; then no
    /// <c>tg_uri</c> is written and the request is byte-identical to a request signed without it.
    /// </summary>
    public string HomeUri { get; }

    public GridSignatureSigner(GridKeypair keypair) : this(keypair, null)
    {
    }

    public GridSignatureSigner(GridKeypair keypair, string homeUri)
    {
        m_keypair = keypair ?? throw new ArgumentNullException(nameof(keypair));
        HomeUri = string.IsNullOrWhiteSpace(homeUri) ? null : HGUriNormalizer.Normalize(homeUri);
    }

    /// <summary>
    /// Sign a call and return the transport material. <paramref name="parameters"/> are the
    /// method's own parameters (the XML-RPC param Hashtable, or null for a params-less HTTP call);
    /// the transport signature fields, if already present, are left out of the signed bytes. Always signs in the v2
    /// format and says so (<c>tg_ver</c>). Returns null, signing nothing, when a parameter is of a type the v2 encoding
    /// does not define: the call then goes out unsigned, which the far side classifies Open.
    /// </summary>
    public SignatureMaterial Sign(string method, IDictionary parameters, DateTime nowUtc)
    {
        string timestamp = HGSignatureEnvelope.FormatTimestamp(nowUtc);
        string nonce = Convert.ToBase64String(RandomNumberGenerator.GetBytes(HGSignatureEnvelope.NonceByteLength));
        // HomeUri (tg_uri) is signed with the parameters so it cannot be rewritten on the wire (R-2);
        // null adds nothing.
        if (!HGSignatureEnvelope.TryBuildCanonicalPayloadV2(method, timestamp, nonce, parameters, HomeUri, out byte[] payload))
        {
            s_unsignedLog.Log(m_log, LogLevel.Information,
                "[TRUSTED HG]: {0} carries a parameter type the signature format cannot encode; sending it unsigned.", method);
            return null;
        }

        var signer = new Ed25519Signer();
        signer.Init(true, new Ed25519PrivateKeyParameters(m_keypair.PrivateKey, 0));
        signer.BlockUpdate(payload, 0, payload.Length);
        byte[] signature = signer.GenerateSignature();

        return new SignatureMaterial
        {
            Key = Convert.ToBase64String(m_keypair.PublicKey),
            Timestamp = timestamp,
            Nonce = nonce,
            Signature = Convert.ToBase64String(signature),
            Uri = HomeUri,
            Version = HGSignatureEnvelope.VersionV2,
        };
    }

    /// <summary>
    /// Sign and attach the <c>tg_*</c> keys to an XML-RPC param Hashtable in place (the four
    /// signature keys, plus <c>tg_uri</c> when <see cref="HomeUri"/> is known).
    /// </summary>
    public void SignInto(Hashtable parameters, string method, DateTime nowUtc)
    {
        Sign(method, parameters, nowUtc)?.WriteTo(parameters);
    }
}
