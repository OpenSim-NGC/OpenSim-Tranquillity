/*
 * Copyright (c) 2026 Legion Builds
 *
 * This Source Code Form is subject to the terms of the Mozilla Public
 * License, v. 2.0. If a copy of the MPL was not distributed with this
 * file, You can obtain one at https://mozilla.org/MPL/2.0/.
 */

using System;
using System.Collections;
using System.Linq;
using OpenSim.Framework.TrustedHypergrid;
using Org.BouncyCastle.Crypto.Parameters;
using Org.BouncyCastle.Crypto.Signers;
using Xunit;

namespace OpenSim.TrustedHypergrid.Tests;

/// <summary>The v2 signed-bytes encoding: unambiguous, typed, and refusing types it cannot encode.</summary>
public class EnvelopeV2EncodingTests
{
    private const string Method = "link_region";
    private const string Timestamp = "2026-01-02T03:04:05Z";
    private const string Nonce = "oKGio6SlpqeoqaqrrK2urw==";

    private static byte[] Build(IDictionary p, string senderUri = null)
    {
        Assert.True(HGSignatureEnvelope.TryBuildCanonicalPayloadV2(Method, Timestamp, Nonce, p, senderUri, out byte[] payload));
        return payload;
    }

    [Fact]
    public void ValueWithNewlineAndEquals_CannotCollideWithTwoParameters()
    {
        // v1 wrote key=value lines, so one parameter whose value contained "\nb=2" read the same as two parameters.
        Hashtable one = new() { ["a"] = "1\nb=2" };
        Hashtable two = new() { ["a"] = "1", ["b"] = "2" };

        Assert.NotEqual(Build(one), Build(two));
        Assert.NotEqual(Build(new Hashtable { ["a=1"] = "2" }), Build(new Hashtable { ["a"] = "1=2" }));
    }

    [Fact]
    public void SameParameters_AnyInsertionOrder_SameBytes()
    {
        Hashtable a = new() { ["z"] = "26", ["a"] = "1", ["m"] = "13" };
        Hashtable b = new() { ["m"] = "13", ["a"] = "1", ["z"] = "26" };

        Assert.Equal(Build(a), Build(b));
    }

    [Fact]
    public void HashtableValueChange_ChangesTheBytes()
    {
        Hashtable x = new() { ["info"] = new Hashtable { ["k"] = "v" } };
        Hashtable y = new() { ["info"] = new Hashtable { ["k"] = "w" } };
        Hashtable z = new() { ["info"] = new Hashtable { ["k"] = "v", ["k2"] = "v" } };

        Assert.NotEqual(Build(x), Build(y));
        Assert.NotEqual(Build(x), Build(z));
    }

    [Fact]
    public void ArrayListChange_ChangesTheBytes_AndOrderMatters()
    {
        Hashtable x = new() { ["l"] = new ArrayList { "a", "b" } };
        Hashtable reordered = new() { ["l"] = new ArrayList { "b", "a" } };
        Hashtable longer = new() { ["l"] = new ArrayList { "a", "b", "c" } };
        Hashtable array = new() { ["l"] = new object[] { "a", "b" } };

        Assert.NotEqual(Build(x), Build(reordered));
        Assert.NotEqual(Build(x), Build(longer));
        Assert.Equal(Build(x), Build(array));      // an array and an ArrayList of the same items are the same list
    }

    [Fact]
    public void TypeMarker_SeparatesAStringFromANumberFromABool()
    {
        Assert.NotEqual(Build(new Hashtable { ["v"] = "1" }), Build(new Hashtable { ["v"] = 1 }));
        Assert.NotEqual(Build(new Hashtable { ["v"] = "True" }), Build(new Hashtable { ["v"] = true }));
        Assert.NotEqual(Build(new Hashtable { ["v"] = "x" }), Build(new Hashtable { ["v"] = new ArrayList { "x" } }));
        Assert.Equal(Build(new Hashtable { ["v"] = 7 }), Build(new Hashtable { ["v"] = 7.0d }));   // numbers are their invariant string
    }

    [Fact]
    public void SignatureFields_AreLeftOut_ExceptTheSenderUri_WhichIsSignedOnce()
    {
        Hashtable plain = new() { ["a"] = "1" };
        Hashtable carried = new() { ["a"] = "1", ["tg_sig"] = "x", ["tg_key"] = "y", ["tg_ver"] = "2", ["X-TG-Nonce"] = "n" };

        Assert.Equal(Build(plain), Build(carried));
        Assert.NotEqual(Build(plain), Build(plain, "https://gatekeeper.example.org:8002/"));

        // tg_uri travels as a parameter on XML-RPC; it is signed once, from the sender URI, not from the table.
        Hashtable withUri = new() { ["a"] = "1", ["tg_uri"] = "https://gatekeeper.example.org:8002/" };
        Assert.Equal(Build(plain, "https://gatekeeper.example.org:8002/"), Build(withUri, "https://gatekeeper.example.org:8002/"));
    }

    [Theory]
    [InlineData("method")]
    [InlineData("timestamp")]
    [InlineData("nonce")]
    public void EveryHeaderField_IsInTheBytes(string field)
    {
        Hashtable p = new() { ["a"] = "1" };
        Assert.True(HGSignatureEnvelope.TryBuildCanonicalPayloadV2(Method, Timestamp, Nonce, p, null, out byte[] baseline));
        Assert.True(HGSignatureEnvelope.TryBuildCanonicalPayloadV2(
            field == "method" ? "get_region" : Method,
            field == "timestamp" ? "2026-01-02T03:04:06Z" : Timestamp,
            field == "nonce" ? "AAAAAAAAAAAAAAAAAAAAAA==" : Nonce,
            p, null, out byte[] changed));

        Assert.NotEqual(baseline, changed);
    }

    [Fact]
    public void AnUnsupportedType_IsRefused_NeverSignedByItsTypeName()
    {
        object[] unsupported = { new object(), DateTime.UtcNow, new byte[] { 1, 2 }, Guid.NewGuid(), 1L, 1.5f, (short)1, 1.5m, new Hashtable(), new Uri("http://example.org/") };
        foreach (object value in unsupported)
        {
            Assert.False(HGSignatureEnvelope.TryBuildCanonicalPayloadV2(Method, Timestamp, Nonce, new Hashtable { ["v"] = value }, null, out byte[] p1));
            Assert.Null(p1);
            // nested too
            Assert.False(HGSignatureEnvelope.TryBuildCanonicalPayloadV2(Method, Timestamp, Nonce,
                new Hashtable { ["v"] = new ArrayList { new Hashtable { ["k"] = value } } }, null, out _));
        }

        // a key that is not a string cannot be sorted or encoded unambiguously
        Assert.False(HGSignatureEnvelope.TryBuildCanonicalPayloadV2(Method, Timestamp, Nonce, new Hashtable { [1] = "x" }, null, out _));
    }

    [Fact]
    public void NullAndEmptyString_AreOneThing_AndDifferFromAnyValue()
    {
        byte[] none = Build(new Hashtable { ["v"] = null });

        Assert.Equal(none, Build(new Hashtable { ["v"] = "" }));
        Assert.NotEqual(none, Build(new Hashtable { ["v"] = "0" }));
        Assert.NotEqual(none, Build(new Hashtable { ["v"] = new ArrayList() }));
        Assert.NotEqual(none, Build(new Hashtable()));      // a present key with no value is not an absent key
    }

    [Fact]
    public void NestingBeyondTheDepthLimit_IsRefused()
    {
        object v = "leaf";
        for (int i = 0; i < 100; i++)
            v = new ArrayList { v };
        Assert.False(HGSignatureEnvelope.TryBuildCanonicalPayloadV2(Method, Timestamp, Nonce, new Hashtable { ["v"] = v }, null, out _));

        Hashtable cyclic = new();
        cyclic["self"] = cyclic;
        Assert.False(HGSignatureEnvelope.TryBuildCanonicalPayloadV2(Method, Timestamp, Nonce, cyclic, null, out _));
    }

    [Fact]
    public void NullOrEmptyParameters_AreAnEmptySet()
    {
        Assert.Equal(Build(null), Build(new Hashtable()));
    }

    // The same fixed inputs are written out in DESIGN §5 and were computed once by an independent script, not by this code.
    public static readonly byte[] VectorSeed = Enumerable.Range(0, 32).Select(i => (byte)i).ToArray();

    public const string VectorPublicKeyHex = "03a107bff3ce10be1d70dd18e74bc09967e4d6309ba50d5f1ddc8664125531b8";

    public const string VectorPayloadHex =
        "0000001a4f70656e53696d2d5472757374656448472d456e76656c6f706500000001320000000b6c696e6b5f726567696f6e"
        + "00000014323032362d30312d30325430333a30343a30355a000000186f4b47696f36536c7071656f71617172724b327572773d3d"
        + "48000000050000000565787472614800000001000000016b53000000017600000005666c6167734c0000000253000000016142"
        + "00000004547275650000000b726567696f6e5f6e616d65530000000b5465737420526567696f6e0000000674675f757269"
        + "530000002468747470733a2f2f676174656b65657065722e6578616d706c652e6f72673a383030322f00000004786c6f634e00000003323536";

    public const string VectorSignatureHex =
        "079ab25caa3707af8a77ce9d55fd6feae6f946f55892b3c8cd2838300e1743b29e563d96563c025f620eb7b703eba2c9b6a7a456686066e5534fa8e5c0c8bb02";

    public static Hashtable VectorParameters() => new()
    {
        ["region_name"] = "Test Region",
        ["xloc"] = 256,
        ["flags"] = new ArrayList { "a", true },
        ["extra"] = new Hashtable { ["k"] = "v" },
        ["tg_sig"] = "left out",
    };

    public const string VectorSenderUri = "https://gatekeeper.example.org:8002/";

    [Fact]
    public void FixedVector_PayloadBytesAndSignature_AreExact()
    {
        Assert.True(HGSignatureEnvelope.TryBuildCanonicalPayloadV2(
            Method, Timestamp, Nonce, VectorParameters(), VectorSenderUri, out byte[] payload));
        Assert.Equal(VectorPayloadHex, Convert.ToHexString(payload).ToLowerInvariant());

        GridKeypair kp = GridKeypair.FromPrivateKey(VectorSeed);
        Assert.Equal(VectorPublicKeyHex, Convert.ToHexString(kp.PublicKey).ToLowerInvariant());

        var s = new Ed25519Signer();
        s.Init(true, new Ed25519PrivateKeyParameters(kp.PrivateKey, 0));
        s.BlockUpdate(payload, 0, payload.Length);
        Assert.Equal(VectorSignatureHex, Convert.ToHexString(s.GenerateSignature()).ToLowerInvariant());
    }
}
