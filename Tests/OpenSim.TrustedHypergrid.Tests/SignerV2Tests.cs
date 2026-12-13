/*
 * Copyright (c) 2026 Legion Builds
 *
 * This Source Code Form is subject to the terms of the Mozilla Public
 * License, v. 2.0. If a copy of the MPL was not distributed with this
 * file, You can obtain one at https://mozilla.org/MPL/2.0/.
 */

using System;
using System.Collections;
using OpenMetaverse;
using OpenSim.Framework.TrustedHypergrid;
using Xunit;

namespace OpenSim.TrustedHypergrid.Tests;

/// <summary>The signer always sends the v2 format, and does not sign what v2 cannot encode.</summary>
public class SignerV2Tests
{
    private const string GridUri = "https://gatekeeper.example.org:8002/";

    private sealed class FakeLookup(string fingerprint, int tier) : IGridTrustLookup
    {
        public bool TryResolveByFingerprint(string keyFingerprint, out UUID id, out int t)
        {
            bool hit = keyFingerprint == fingerprint;
            id = hit ? UUID.Random() : UUID.Zero;
            t = hit ? tier : GridTrustContext.TierOpen;
            return hit;
        }
    }

    [Theory]
    [InlineData("link_region")]
    [InlineData("get_region")]
    public void SignedCall_CarriesVersion2_AndVerifiesOnTheFarSide(string method)
    {
        GridKeypair kp = GridKeypair.Generate();
        Hashtable p = method == "link_region"
            ? new() { ["region_name"] = "Example Region", ["xloc"] = "256" }
            : new() { ["region_id"] = UUID.Random().ToString(), ["x"] = 256000, ["y"] = 512000 };
        DateTime now = DateTime.UtcNow;

        new GridSignatureSigner(kp, GridUri).SignInto(p, method, now);

        Assert.Equal("2", p["tg_ver"]);
        GridTrustContext ctx = new GridSignatureVerifier(new FakeLookup(kp.Fingerprint, GridTrustContext.TierTrusted))
            .Verify(SignatureMaterial.FromHashtable(p), method, p, now);
        Assert.Equal(VerificationOutcome.Verified, ctx.Outcome);
        Assert.Equal(GridTrustContext.TierTrusted, ctx.Tier);
    }

    [Fact]
    public void SignedCall_WithNestedValues_VerifiesAndDetectsChange()
    {
        GridKeypair kp = GridKeypair.Generate();
        Hashtable p = new() { ["info"] = new Hashtable { ["k"] = "v" }, ["list"] = new ArrayList { "a", 2, true } };
        DateTime now = DateTime.UtcNow;
        new GridSignatureSigner(kp).SignInto(p, "link_region", now);
        var verifier = new GridSignatureVerifier(new FakeLookup(kp.Fingerprint, GridTrustContext.TierTrusted));

        Assert.Equal(VerificationOutcome.Verified, verifier.Verify(SignatureMaterial.FromHashtable(p), "link_region", p, now).Outcome);

        ((Hashtable)p["info"])["k"] = "changed";
        Assert.Equal(VerificationOutcome.Unverified, verifier.Verify(SignatureMaterial.FromHashtable(p), "link_region", p, now).Outcome);
    }

    [Fact]
    public void ACallWithATypeV2CannotEncode_IsSentUnsigned_AndTheFarSideClassifiesItOpen()
    {
        GridKeypair kp = GridKeypair.Generate();
        Hashtable p = new() { ["region_name"] = "x", ["when"] = DateTime.UtcNow };
        var signer = new GridSignatureSigner(kp, GridUri);

        Assert.Null(signer.Sign("link_region", p, DateTime.UtcNow));
        signer.SignInto(p, "link_region", DateTime.UtcNow);

        Assert.False(p.ContainsKey("tg_key"));
        Assert.False(p.ContainsKey("tg_sig"));
        Assert.False(p.ContainsKey("tg_ver"));
        Assert.False(p.ContainsKey("tg_uri"));      // nothing of ours is attached, so the call is what an unsigned grid sends
        GridTrustContext ctx = new GridSignatureVerifier(new FakeLookup(kp.Fingerprint, GridTrustContext.TierTrusted))
            .Verify(SignatureMaterial.FromHashtable(p), "link_region", p, DateTime.UtcNow);
        Assert.Equal(VerificationOutcome.Unverified, ctx.Outcome);
        Assert.Equal(GridTrustContext.TierOpen, ctx.Tier);
    }

    [Fact]
    public void ABlockedKeySigningV2_IsStillBlocked()
    {
        GridKeypair kp = GridKeypair.Generate();
        Hashtable p = new() { ["region_name"] = "x" };
        DateTime now = DateTime.UtcNow;
        new GridSignatureSigner(kp, GridUri).SignInto(p, "link_region", now);

        GridTrustContext ctx = new GridSignatureVerifier(new FakeLookup(kp.Fingerprint, GridTrustContext.TierBlocked))
            .Verify(SignatureMaterial.FromHashtable(p), "link_region", p, now);

        Assert.Equal(VerificationOutcome.Verified, ctx.Outcome);
        Assert.Equal(GridTrustContext.TierBlocked, ctx.Tier);
    }

    private static GridTrustContext VerifySigned(GridKeypair kp, Hashtable p, string method, DateTime now)
        => new GridSignatureVerifier(new FakeLookup(kp.Fingerprint, GridTrustContext.TierTrusted))
            .Verify(SignatureMaterial.FromHashtable(p), method, p, now);

    [Fact]
    public void V2Call_WithTgUriRewrittenAfterSigning_FailsVerification_Open()
    {
        GridKeypair kp = GridKeypair.Generate();
        Hashtable p = new() { ["region_name"] = "x" };
        DateTime now = DateTime.UtcNow;
        new GridSignatureSigner(kp, GridUri).SignInto(p, "link_region", now);
        Assert.Equal("2", p["tg_ver"]);
        Assert.Equal(VerificationOutcome.Verified, VerifySigned(kp, p, "link_region", now).Outcome);

        p["tg_uri"] = "https://other.example.org:8002/";

        GridTrustContext ctx = VerifySigned(kp, p, "link_region", now.AddSeconds(1));
        Assert.Equal(VerificationOutcome.Unverified, ctx.Outcome);
        Assert.Equal(GridTrustContext.TierOpen, ctx.Tier);
    }

    [Theory]
    [InlineData("1")]
    [InlineData("3")]
    [InlineData(null)]       // removed: the call is then read as v1
    public void V2Call_WithTgVerChangedAfterSigning_FailsVerification_Open(string changedTo)
    {
        GridKeypair kp = GridKeypair.Generate();
        Hashtable p = new() { ["region_name"] = "x" };
        DateTime now = DateTime.UtcNow;
        new GridSignatureSigner(kp, GridUri).SignInto(p, "link_region", now);
        Assert.Equal("2", p["tg_ver"]);

        if (changedTo == null)
            p.Remove("tg_ver");
        else
            p["tg_ver"] = changedTo;

        GridTrustContext ctx = VerifySigned(kp, p, "link_region", now);
        Assert.Equal(VerificationOutcome.Unverified, ctx.Outcome);
        Assert.Equal(GridTrustContext.TierOpen, ctx.Tier);
    }
}
