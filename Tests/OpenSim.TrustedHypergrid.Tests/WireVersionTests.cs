/*
 * Copyright (c) 2026 Legion Builds
 *
 * This Source Code Form is subject to the terms of the Mozilla Public
 * License, v. 2.0. If a copy of the MPL was not distributed with this
 * file, You can obtain one at https://mozilla.org/MPL/2.0/.
 */

using System;
using System.Collections;
using System.Collections.Specialized;
using System.Security.Cryptography;
using OpenMetaverse;
using OpenSim.Framework.ServiceAuth;
using OpenSim.Framework.TrustedHypergrid;
using Org.BouncyCastle.Crypto.Parameters;
using Org.BouncyCastle.Crypto.Signers;
using Xunit;

namespace OpenSim.TrustedHypergrid.Tests;

/// <summary>Which signature format a call carries, and what the verifier does with each (never a refusal because of the format).</summary>
public class WireVersionTests
{
    private const string Method = "link_region";
    private const string GridUri = "https://gatekeeper.example.org:8002/";

    private sealed class FakeLookup(string fingerprint, UUID gridId, int tier) : IGridTrustLookup
    {
        public bool TryResolveByFingerprint(string keyFingerprint, out UUID id, out int t)
        {
            bool hit = keyFingerprint == fingerprint;
            id = hit ? gridId : UUID.Zero;
            t = hit ? tier : GridTrustContext.TierOpen;
            return hit;
        }
    }

    private static byte[] Sign(GridKeypair kp, byte[] payload)
    {
        var s = new Ed25519Signer();
        s.Init(true, new Ed25519PrivateKeyParameters(kp.PrivateKey, 0));
        s.BlockUpdate(payload, 0, payload.Length);
        return s.GenerateSignature();
    }

    private static (string ts, string nonce) Fresh(DateTime now)
        => (HGSignatureEnvelope.FormatTimestamp(now), Convert.ToBase64String(RandomNumberGenerator.GetBytes(16)));

    /// <summary>What a signer from before this change sent: the v1 digest, no tg_ver.</summary>
    private static SignatureMaterial SignAsV1(GridKeypair kp, string method, IDictionary p, DateTime now, string uri = null)
    {
        (string ts, string nonce) = Fresh(now);
        byte[] payload = HGSignatureEnvelope.BuildCanonicalPayload(
            method, kp.Fingerprint, ts, nonce, HGSignatureEnvelope.ParametersDigest(p, uri));
        return new SignatureMaterial
        {
            Key = Convert.ToBase64String(kp.PublicKey), Timestamp = ts, Nonce = nonce,
            Signature = Convert.ToBase64String(Sign(kp, payload)), Uri = uri,
        };
    }

    private static SignatureMaterial SignAsV2(GridKeypair kp, string method, IDictionary p, DateTime now, string uri = null, string version = "2")
    {
        (string ts, string nonce) = Fresh(now);
        Assert.True(HGSignatureEnvelope.TryBuildCanonicalPayloadV2(method, ts, nonce, p, uri, out byte[] payload));
        return new SignatureMaterial
        {
            Key = Convert.ToBase64String(kp.PublicKey), Timestamp = ts, Nonce = nonce,
            Signature = Convert.ToBase64String(Sign(kp, payload)), Uri = uri, Version = version,
        };
    }

    private static GridTrustContext Verify(GridKeypair kp, int tier, SignatureMaterial m, string method, IDictionary p, DateTime now)
        => new GridSignatureVerifier(new FakeLookup(kp.Fingerprint, UUID.Random(), tier)).Verify(m, method, p, now);

    private static Hashtable LinkRegionParams() => new()
    {
        ["region_name"] = "Example Region", ["region_uuid"] = UUID.Random().ToString(), ["xloc"] = "256", ["yloc"] = "512",
    };

    [Fact]
    public void V2_LinkRegionParameters_Verify_AtTheRegisteredTier()
    {
        GridKeypair kp = GridKeypair.Generate();
        DateTime now = DateTime.UtcNow;
        Hashtable p = LinkRegionParams();

        GridTrustContext ctx = Verify(kp, GridTrustContext.TierTrusted, SignAsV2(kp, Method, p, now, GridUri), Method, p, now);

        Assert.Equal(VerificationOutcome.Verified, ctx.Outcome);
        Assert.Equal(GridTrustContext.TierTrusted, ctx.Tier);
    }

    [Fact]
    public void V2_GetRegionParameters_WithTypedValues_Verify()
    {
        GridKeypair kp = GridKeypair.Generate();
        DateTime now = DateTime.UtcNow;
        Hashtable p = new()
        {
            ["region_id"] = UUID.Random().ToString(), ["x"] = 256000, ["y"] = 512000L, ["flag"] = true,
            ["info"] = new Hashtable { ["k"] = "v" }, ["list"] = new ArrayList { "a", 1 },
        };

        GridTrustContext ctx = Verify(kp, GridTrustContext.TierTrusted, SignAsV2(kp, "get_region", p, now), "get_region", p, now);

        Assert.Equal(VerificationOutcome.Verified, ctx.Outcome);
        Assert.Equal(GridTrustContext.TierTrusted, ctx.Tier);
    }

    [Fact]
    public void V2_ChangedHashtableOrArrayList_IsABadSignature_Open()
    {
        GridKeypair kp = GridKeypair.Generate();
        DateTime now = DateTime.UtcNow;
        Hashtable p = new() { ["info"] = new Hashtable { ["k"] = "v" }, ["list"] = new ArrayList { "a", "b" } };
        SignatureMaterial m = SignAsV2(kp, Method, p, now);

        ((Hashtable)p["info"])["k"] = "tampered";
        GridTrustContext a = Verify(kp, GridTrustContext.TierTrusted, m, Method, p, now);
        ((Hashtable)p["info"])["k"] = "v";
        ((ArrayList)p["list"])[1] = "tampered";
        GridTrustContext b = Verify(kp, GridTrustContext.TierTrusted, m, Method, p, now);

        Assert.Equal(VerificationOutcome.Unverified, a.Outcome);
        Assert.Equal(GridTrustContext.TierOpen, a.Tier);
        Assert.Equal(VerificationOutcome.Unverified, b.Outcome);
        Assert.Equal(GridTrustContext.TierOpen, b.Tier);
    }

    [Fact]
    public void V1_FromAnOlderSigner_WithStringParameters_StillVerifies()
    {
        GridKeypair kp = GridKeypair.Generate();
        DateTime now = DateTime.UtcNow;
        Hashtable p = LinkRegionParams();

        GridTrustContext ctx = Verify(kp, GridTrustContext.TierTrusted, SignAsV1(kp, Method, p, now, GridUri), Method, p, now);

        Assert.Equal(VerificationOutcome.Verified, ctx.Outcome);
        Assert.Equal(GridTrustContext.TierTrusted, ctx.Tier);
    }

    [Fact]
    public void V1_CarryingANonStringValue_IsOpen_EvenWhenTheSignatureMatchesTheOldDigest()
    {
        GridKeypair kp = GridKeypair.Generate();
        DateTime now = DateTime.UtcNow;
        Hashtable p = new() { ["region_name"] = "Example Region", ["info"] = new Hashtable { ["k"] = "v" } };
        SignatureMaterial m = SignAsV1(kp, Method, p, now);           // v1 signs the Hashtable as its type name

        GridTrustContext ctx = Verify(kp, GridTrustContext.TierTrusted, m, Method, p, now);

        Assert.Equal(VerificationOutcome.Unverified, ctx.Outcome);
        Assert.Equal(GridTrustContext.TierOpen, ctx.Tier);
    }

    [Theory]
    [InlineData("3")]
    [InlineData("1")]
    [InlineData("")]
    [InlineData("two")]
    public void AnUnknownVersion_IsOpen_NotRefused_NoThrow(string version)
    {
        GridKeypair kp = GridKeypair.Generate();
        DateTime now = DateTime.UtcNow;
        Hashtable p = LinkRegionParams();
        SignatureMaterial m = SignAsV2(kp, Method, p, now, version: version);

        GridTrustContext ctx = null;
        Exception ex = Record.Exception(() => ctx = Verify(kp, GridTrustContext.TierBlocked, m, Method, p, now));

        Assert.Null(ex);
        Assert.Equal(VerificationOutcome.Unverified, ctx.Outcome);
        Assert.Equal(GridTrustContext.TierOpen, ctx.Tier);      // even a Blocked key is not looked up for a format it cannot read
    }

    [Fact]
    public void V2_ByABlockedKey_IsStillClassifiedBlocked_AndRefusedByEnforcement()
    {
        GridKeypair kp = GridKeypair.Generate();
        DateTime now = DateTime.UtcNow;
        Hashtable p = LinkRegionParams();

        GridTrustContext ctx = Verify(kp, GridTrustContext.TierBlocked, SignAsV2(kp, Method, p, now, GridUri), Method, p, now);

        Assert.Equal(VerificationOutcome.Verified, ctx.Outcome);
        Assert.Equal(GridTrustContext.TierBlocked, ctx.Tier);
        using (GridTrustContext.Enter(ctx))
            Assert.False(new TrustedGridAuthentication().Authenticate(new NameValueCollection(), (k, v) => { }, out _));
    }

    [Fact]
    public void TheVersionTravelsOnBothTransports()
    {
        var m = new SignatureMaterial { Key = "k", Timestamp = "t", Nonce = "n", Signature = "s", Version = "2" };

        Hashtable h = new();
        m.WriteTo(h);
        Assert.Equal("2", h["tg_ver"]);
        Assert.Equal("2", SignatureMaterial.FromHashtable(h).Version);

        NameValueCollection headers = new();
        m.WriteTo(headers);
        Assert.Equal("2", headers["X-TG-Version"]);
        Assert.Equal("2", SignatureMaterial.FromHeaders(headers).Version);

        Assert.Null(SignatureMaterial.FromHashtable(new Hashtable()).Version);      // absent = a v1 signer
        Assert.Equal("2", SignatureMaterial.FromHashtable(new Hashtable { ["tg_ver"] = 2 }).Version);
    }
}
