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
using System.Collections.Generic;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace OpenSim.Framework.TrustedHypergrid;

/// <summary>
/// The single, shared signature-envelope canonicaliser (Design Brief §5). BOTH the signer and
/// the verifier build the signed bytes through <see cref="BuildCanonicalPayload"/> and derive the
/// parameter digest through <see cref="ParametersDigest"/>. Nothing else may format the payload;
/// a second copy of this logic is exactly the drift the byte-identical done-when test guards against.
///
/// Signed payload = LF-joined canonical concatenation of:
///   method name, sender key fingerprint (SHA-256 hex of the public key), UTC timestamp
///   (ISO-8601, seconds), nonce (base64 of 16 random bytes), SHA-256 hex digest of the method's
///   own parameters in canonical form.
///
/// Any URI that appears as a parameter must be normalised by the caller through
/// <see cref="HGUriNormalizer"/> before signing, so signer and verifier agree byte-for-byte.
/// </summary>
public static class HGSignatureEnvelope
{
    /// <summary>Number of random bytes in a nonce (Design Brief §5).</summary>
    public const int NonceByteLength = 16;

    /// <summary>ISO-8601, seconds precision, UTC. e.g. 2026-08-20T13:30:00Z.</summary>
    public const string TimestampFormat = "yyyy-MM-ddTHH:mm:ssZ";

    /// <summary>Replay window for the timestamp: ±300 seconds (Design Brief §5).</summary>
    public static readonly TimeSpan TimestampTolerance = TimeSpan.FromSeconds(300);

    /// <summary>Nonce-cache retention window: 600 seconds (Design Brief §5).</summary>
    public static readonly TimeSpan NonceWindow = TimeSpan.FromSeconds(600);

    private const char FieldSeparator = '\n';

    /// <summary>
    /// Build the exact bytes that are Ed25519-signed. Identical inputs yield identical bytes
    /// on both the signer and the verifier side.
    /// </summary>
    public static byte[] BuildCanonicalPayload(
        string method, string keyFingerprint, string isoTimestamp, string nonceBase64, string parametersDigest)
    {
        var sb = new StringBuilder(256);
        sb.Append(method ?? string.Empty).Append(FieldSeparator);
        sb.Append(keyFingerprint ?? string.Empty).Append(FieldSeparator);
        sb.Append(isoTimestamp ?? string.Empty).Append(FieldSeparator);
        sb.Append(nonceBase64 ?? string.Empty).Append(FieldSeparator);
        sb.Append(parametersDigest ?? string.Empty);
        return Encoding.UTF8.GetBytes(sb.ToString());
    }

    /// <summary>
    /// SHA-256 hex digest (lowercase) of the method's parameters in canonical form: entries sorted
    /// by ordinal key, each rendered as <c>key=value</c>, LF-joined. The transport signature keys
    /// (<c>tg_*</c> / <c>X-TG-*</c>) are excluded so the digest is stable whether computed before
    /// signing or after the material has been attached. A null/empty parameter set digests the
    /// empty string.
    /// </summary>
    public static string ParametersDigest(IDictionary parameters) => ParametersDigest(parameters, null);

    /// <summary>
    /// As <see cref="ParametersDigest(IDictionary)"/>, additionally folding the sender's advisory
    /// URI (<c>tg_uri</c> / <c>X-TG-Uri</c>) into the digest as the entry
    /// <c>tg_uri=&lt;uri&gt;</c>. The URI is taken from <paramref name="senderUri"/> — the signer's
    /// own <c>HomeUri</c>, or the value the verifier extracted from the transport — never from the
    /// raw parameter set, so it is digested exactly once whichever transport carried it. A
    /// rewritten <c>tg_uri</c> therefore fails verification (R-2). When
    /// <paramref name="senderUri"/> is null/empty nothing is added and the digest is
    /// byte-identical to the form without a URI, so unsigned, stock and older signing callers are unaffected.
    /// </summary>
    public static string ParametersDigest(IDictionary parameters, string senderUri)
    {
        var pairs = new List<string>();
        if (parameters != null)
        {
            foreach (DictionaryEntry e in parameters)
            {
                string key = e.Key?.ToString() ?? string.Empty;
                if (IsSignatureField(key))
                    continue;
                string value = e.Value?.ToString() ?? string.Empty;
                pairs.Add(key + "=" + value);
            }
        }

        if (!string.IsNullOrEmpty(senderUri))
            pairs.Add(SignatureMaterial.XmlRpcUri + "=" + senderUri);

        pairs.Sort(StringComparer.Ordinal);
        string canonical = string.Join(FieldSeparator.ToString(), pairs);
        return Sha256Hex(Encoding.UTF8.GetBytes(canonical));
    }

    /// <summary>Wire version carried in <c>tg_ver</c> by a signer that uses the v2 encoding.</summary>
    public const string VersionV2 = "2";

    /// <summary>Fixed first field of every v2 signed payload.</summary>
    public const string DomainTagV2 = "OpenSim-TrustedHG-Envelope";

    /// <summary>Deepest nesting of Hashtable / list values the v2 encoding accepts (also stops a self-referencing table).</summary>
    public const int MaxDepthV2 = 16;

    private const byte MarkerString = (byte)'S';
    private const byte MarkerNumber = (byte)'N';
    private const byte MarkerBool = (byte)'B';
    private const byte MarkerMap = (byte)'H';
    private const byte MarkerList = (byte)'L';
    private const byte MarkerEmpty = (byte)'Z';

    /// <summary>
    /// Build the bytes a v2 signature covers. Every field is length-prefixed, so no value can run into the next one:
    /// <list type="number">
    /// <item>a string is its UTF-8 byte length (4 bytes, big-endian) then those bytes;</item>
    /// <item>the payload is the strings <see cref="DomainTagV2"/>, <see cref="VersionV2"/>, the method, the timestamp and the nonce,
    /// then the parameters as one map;</item>
    /// <item>a map is <c>'H'</c>, the entry count (4 bytes, big-endian), then each entry as its key (a string) and its value, entries
    /// sorted by key in ordinal order of the UTF-16 code units (<see cref="StringComparer.Ordinal"/>);</item>
    /// <item>a value is <c>'S'</c> + string, <c>'N'</c> + the invariant-culture text of an <c>int</c> or a <c>double</c> as a string, <c>'Z'</c> for a null or an empty
    /// string (the XML-RPC reader gives both back as null), <c>'B'</c> + <c>True</c> or
    /// <c>False</c> as a string, a map, or <c>'L'</c> + the item count (4 bytes, big-endian) + the items in order (an ArrayList or an array).</item>
    /// </list>
    /// The transport signature fields (<c>tg_*</c>, <c>X-TG-*</c>) are left out. The sender's URI, when given, is added to the map as the
    /// string entry <c>tg_uri</c>, so it is signed once however it travelled. Returns false, with <paramref name="payload"/> null, when a
    /// value is of a type the encoding does not define (including an empty Hashtable and any number but int and double), a key is not a string, or nesting is deeper than
    /// <see cref="MaxDepthV2"/>: such a call is not signed.
    /// </summary>
    public static bool TryBuildCanonicalPayloadV2(
        string method, string isoTimestamp, string nonceBase64, IDictionary parameters, string senderUri, out byte[] payload)
    {
        payload = null;
        try
        {
            var entries = new SortedDictionary<string, object>(StringComparer.Ordinal);
            if (parameters != null)
            {
                foreach (DictionaryEntry e in parameters)
                {
                    if (e.Key is not string key)
                        return false;
                    if (IsSignatureField(key))
                        continue;
                    entries[key] = e.Value;
                }
            }
            if (!string.IsNullOrEmpty(senderUri))
                entries[SignatureMaterial.XmlRpcUri] = senderUri;

            using var ms = new System.IO.MemoryStream(256);
            WriteString(ms, DomainTagV2);
            WriteString(ms, VersionV2);
            WriteString(ms, method ?? string.Empty);
            WriteString(ms, isoTimestamp ?? string.Empty);
            WriteString(ms, nonceBase64 ?? string.Empty);
            if (!WriteMapEntries(ms, entries, 1))
                return false;

            payload = ms.ToArray();
            return true;
        }
        catch (Exception)
        {
            payload = null;
            return false;
        }
    }

    /// <summary>True when every parameter value (signature fields aside) is a plain string, the only shape the v1 format can sign.</summary>
    public static bool AllValuesAreStrings(IDictionary parameters)
    {
        if (parameters == null)
            return true;
        foreach (DictionaryEntry e in parameters)
        {
            if (IsSignatureField(e.Key?.ToString()))
                continue;
            if (e.Key is not string || e.Value is not string)
                return false;
        }
        return true;
    }

    private static void WriteUInt32(System.IO.Stream s, int value)
    {
        s.WriteByte((byte)(value >> 24));
        s.WriteByte((byte)(value >> 16));
        s.WriteByte((byte)(value >> 8));
        s.WriteByte((byte)value);
    }

    private static void WriteString(System.IO.Stream s, string value)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(value);
        WriteUInt32(s, bytes.Length);
        s.Write(bytes, 0, bytes.Length);
    }

    private static bool WriteMapEntries(System.IO.Stream s, SortedDictionary<string, object> entries, int depth)
    {
        s.WriteByte(MarkerMap);
        WriteUInt32(s, entries.Count);
        foreach (KeyValuePair<string, object> kv in entries)
        {
            WriteString(s, kv.Key);
            if (!WriteValue(s, kv.Value, depth))
                return false;
        }
        return true;
    }

    private static bool WriteValue(System.IO.Stream s, object value, int depth)
    {
        if (depth > MaxDepthV2)
            return false;

        switch (value)
        {
            case null:
            case string { Length: 0 }:
                // The XML-RPC writer sends neither of these with a value (null is an empty value element, "" an empty string element)
                // and the parser reads both back as null, so both are one thing to the signer and the verifier. An empty table is
                // not accepted below: the parser loses the other members of a struct that holds an empty struct element.
                s.WriteByte(MarkerEmpty);
                return true;
            case string str:
                s.WriteByte(MarkerString);
                WriteString(s, str);
                return true;
            case bool b:
                s.WriteByte(MarkerBool);
                WriteString(s, b ? "True" : "False");
                return true;
            case int or double:
                // Only the two number types the XML-RPC writer carries (i4 and double). It writes any other number as an empty
                // value, so a call holding one cannot be verified after the wire and is not signed.
                s.WriteByte(MarkerNumber);
                WriteString(s, Convert.ToString(value, CultureInfo.InvariantCulture));
                return true;
            case Hashtable { Count: 0 }:
                return false;
            case Hashtable table:
                {
                    var entries = new SortedDictionary<string, object>(StringComparer.Ordinal);
                    foreach (DictionaryEntry e in table)
                    {
                        if (e.Key is not string key)
                            return false;
                        entries[key] = e.Value;
                    }
                    return WriteMapEntries(s, entries, depth + 1);
                }
            case byte[]:
                return false;
            case ArrayList or Array:
                {
                    var items = (ICollection)value;
                    s.WriteByte(MarkerList);
                    WriteUInt32(s, items.Count);
                    foreach (object item in items)
                    {
                        if (!WriteValue(s, item, depth + 1))
                            return false;
                    }
                    return true;
                }
            default:
                return false;
        }
    }

    /// <summary>Lowercase SHA-256 hex of raw bytes (used for the public-key fingerprint too).</summary>
    public static string Sha256Hex(byte[] data)
    {
        return Convert.ToHexString(SHA256.HashData(data)).ToLowerInvariant();
    }

    public static string FormatTimestamp(DateTime utc)
    {
        return utc.ToUniversalTime().ToString(TimestampFormat, CultureInfo.InvariantCulture);
    }

    public static bool TryParseTimestamp(string s, out DateTime utc)
    {
        return DateTime.TryParseExact(
            s, TimestampFormat, CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out utc);
    }

    /// <summary>True for a transport signature field name (<c>tg_*</c> or <c>x-tg-*</c>).</summary>
    public static bool IsSignatureField(string key)
    {
        if (string.IsNullOrEmpty(key))
            return false;
        return key.StartsWith("tg_", StringComparison.OrdinalIgnoreCase)
            || key.StartsWith("x-tg-", StringComparison.OrdinalIgnoreCase);
    }
}
