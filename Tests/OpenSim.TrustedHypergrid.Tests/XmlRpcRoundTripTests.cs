/*
 * Copyright (c) 2026 Legion Builds
 *
 * This Source Code Form is subject to the terms of the Mozilla Public
 * License, v. 2.0. If a copy of the MPL was not distributed with this
 * file, You can obtain one at https://mozilla.org/MPL/2.0/.
 */

using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Nwc.XmlRpc;
using OpenMetaverse;
using OpenSim.Framework.TrustedHypergrid;
using Xunit;

namespace OpenSim.TrustedHypergrid.Tests;

/// <summary>
/// A call is signed on the sending side, written by the XML-RPC writer the Hypergrid connectors send with, read back by the
/// parser the gatekeeper handler receives with, and verified. The signer and the verifier must see the same values on both
/// sides of the wire, whatever the writer does to a number, a list or a piece of text.
/// </summary>
public class XmlRpcRoundTripTests
{
    private const string GridUri = "https://gatekeeper.example.org:8002/";
    private const string Method = "link_region";

    private sealed class FakeLookup(string fingerprint) : IGridTrustLookup
    {
        public bool TryResolveByFingerprint(string keyFingerprint, out UUID id, out int t)
        {
            bool hit = keyFingerprint == fingerprint;
            id = hit ? UUID.Random() : UUID.Zero;
            t = hit ? GridTrustContext.TierTrusted : GridTrustContext.TierOpen;
            return hit;
        }
    }

    public static IEnumerable<object[]> SignedCases() => new[]
    {
        "string", "empty-string", "padded-string", "multiline-string", "xml-special-string", "int", "negative-int", "double", "double-whole",
        "double-small", "double-nan", "double-infinity", "double-negative-zero", "double-max", "bool-true", "bool-false", "arraylist",
        "arraylist-mixed", "empty-string-in-list", "nested-hashtable", "null-value", "empty-arraylist", "non-ascii", "non-bmp", "everything",
    }.Select(n => new object[] { n });

    /// <summary>Values the writer cannot carry, or carries so the reader gives back something else: the call must go out unsigned.</summary>
    public static IEnumerable<object[]> UnsignedCases() => new[]
    {
        "long", "long-beyond-int", "float", "short", "empty-hashtable", "datetime", "bytes",
    }.Select(n => new object[] { n });

    private static Hashtable Build(string name)
    {
        switch (name)
        {
            case "string": return new() { ["region_name"] = "Example Region" };
            case "empty-string": return new() { ["region_name"] = "" };
            case "padded-string": return new() { ["region_name"] = "  padded  " };
            case "multiline-string": return new() { ["region_name"] = "line one\nline two\r\nline three" };
            case "xml-special-string": return new() { ["region_name"] = "a < b & c > \"d\" 'e'" };
            case "int": return new() { ["x"] = 256000 };
            case "negative-int": return new() { ["x"] = -7 };
            case "long": return new() { ["handle"] = 1099511627776L };
            case "short": return new() { ["v"] = (short)5 };
            case "datetime": return new() { ["v"] = new DateTime(2026, 1, 2, 3, 4, 5, DateTimeKind.Utc) };
            case "bytes": return new() { ["v"] = new byte[] { 1, 2 } };
            case "double-nan": return new() { ["v"] = double.NaN };
            case "double-infinity": return new() { ["v"] = double.PositiveInfinity };
            case "double-negative-zero": return new() { ["v"] = -0.0d };
            case "double-max": return new() { ["v"] = double.MaxValue };
            case "null-value": return new() { ["v"] = null, ["w"] = "x" };
            case "empty-string-in-list": return new() { ["list"] = new ArrayList { "a", "", "b" } };
            case "long-beyond-int": return new() { ["handle"] = long.MaxValue };
            case "float": return new() { ["scale"] = 0.1f };
            case "double": return new() { ["scale"] = 0.1d };
            case "double-whole": return new() { ["scale"] = 3.0d };
            case "double-small": return new() { ["scale"] = 1e-7d };
            case "bool-true": return new() { ["flag"] = true };
            case "bool-false": return new() { ["flag"] = false };
            case "arraylist": return new() { ["names"] = new ArrayList { "a", "b", "c" } };
            case "arraylist-mixed": return new() { ["list"] = new ArrayList { "a", 2, true, 1.5d, new Hashtable { ["k"] = "v" } } };
            case "nested-hashtable": return new() { ["info"] = new Hashtable { ["k"] = "v", ["inner"] = new Hashtable { ["n"] = 5 } } };
            case "empty-hashtable": return new() { ["info"] = new Hashtable() };
            case "empty-arraylist": return new() { ["list"] = new ArrayList() };
            case "non-ascii": return new() { ["region_name"] = "Zürich Ünïcode 日本語 Ελληνικά" };
            case "non-bmp": return new() { ["region_name"] = "emoji \U0001F600 region" };
            case "everything":
                return new()
                {
                    ["region_name"] = "Zürich 日本",
                    ["i"] = 12,
                    ["d"] = 2.5d,
                    ["b"] = true,
                    ["nothing"] = null,
                    ["list"] = new ArrayList { "x", 1, new ArrayList() },
                    ["table"] = new Hashtable { ["k"] = new Hashtable { ["n"] = "v" } },
                };
            default: throw new ArgumentException(name);
        }
    }

    /// <summary>Sign, write with the connectors' writer, read with the handler's parser; returns the call as the far side sees it.</summary>
    private static Hashtable SendAndReceive(Hashtable p, GridKeypair kp, DateTime now)
    {
        new GridSignatureSigner(kp, GridUri).SignInto(p, Method, now);
        string wire = new XmlRpcRequest(Method, new ArrayList { p }).ToString();
        using var reader = new StringReader(wire);
        var received = (XmlRpcRequest)new XmlRpcRequestDeserializer().Deserialize(reader);
        return (Hashtable)received.Params[0];
    }

    private static GridTrustContext Verify(GridKeypair kp, Hashtable received, DateTime now)
        => new GridSignatureVerifier(new FakeLookup(kp.Fingerprint))
            .Verify(SignatureMaterial.FromHashtable(received), Method, received, now);

    [Theory]
    [MemberData(nameof(SignedCases))]
    public void ASignedCall_AfterTheXmlRpcWire_IsStillSigned_AndVerifies(string name)
    {
        GridKeypair kp = GridKeypair.Generate();
        DateTime now = DateTime.UtcNow;

        Hashtable received = SendAndReceive(Build(name), kp, now);

        Assert.True(received.ContainsKey("tg_sig"));       // not sent unsigned: a signer that gave up would hide a mismatch
        GridTrustContext ctx = Verify(kp, received, now);
        Assert.Equal(VerificationOutcome.Verified, ctx.Outcome);
        Assert.Equal(GridTrustContext.TierTrusted, ctx.Tier);
    }

    [Theory]
    [MemberData(nameof(UnsignedCases))]
    public void ACallWithAValueTheWireCannotCarry_IsSentUnsigned_AndTheFarSideClassifiesItOpen(string name)
    {
        GridKeypair kp = GridKeypair.Generate();

        Hashtable received = SendAndReceive(Build(name), kp, DateTime.UtcNow);

        Assert.False(received.ContainsKey("tg_sig"));
        Assert.False(received.ContainsKey("tg_key"));
        Assert.Equal(GridTrustContext.TierOpen, Verify(kp, received, DateTime.UtcNow).Tier);
    }

    [Fact]
    public void ASignedCall_AfterTheXmlRpcWire_StillDetectsATamperedValue()
    {
        GridKeypair kp = GridKeypair.Generate();
        DateTime now = DateTime.UtcNow;
        Hashtable received = SendAndReceive(Build("everything"), kp, now);
        ((Hashtable)received["table"])["added"] = "x";

        Assert.Equal(VerificationOutcome.Unverified, Verify(kp, received, now).Outcome);
    }

    [Fact]
    public void ASignedCall_AfterTheXmlRpcWire_StillDetectsANullTurnedIntoAValue()
    {
        GridKeypair kp = GridKeypair.Generate();
        DateTime now = DateTime.UtcNow;
        Hashtable received = SendAndReceive(Build("null-value"), kp, now);
        received["v"] = "injected";

        Assert.Equal(VerificationOutcome.Unverified, Verify(kp, received, now).Outcome);
    }
}
