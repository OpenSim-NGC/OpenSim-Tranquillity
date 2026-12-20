/*
 * Copyright (c) 2026 Utopia Skye, LLC
 *
 * This Source Code Form is subject to the terms of the Mozilla Public
 * License, v. 2.0. If a copy of the MPL was not distributed with this
 * file, You can obtain one at https://mozilla.org/MPL/2.0/.
 */

using System.Collections.Concurrent;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using OpenMetaverse;
using OpenMetaverse.StructuredData;

namespace osWebRtcVoice;

internal static class VoiceRequestAuth
{
    private const long MaximumAgeSeconds = 60;
    private static readonly ConcurrentDictionary<string, long> s_usedNonces = new();

    public static bool Sign(OSDMap parameters, string method, string secret)
    {
        if (parameters is null || string.IsNullOrWhiteSpace(method) || secret?.Length < 32)
            return false;

        string timestamp = DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture);
        string nonce = UUID.Random().ToString();
        parameters["authTimestamp"] = timestamp;
        parameters["authNonce"] = nonce;
        parameters["authSignature"] = ComputeSignature(parameters, method, timestamp, nonce, secret);
        return true;
    }

    public static bool Validate(OSDMap parameters, string method, string secret)
    {
        if (parameters is null || secret?.Length < 32
            || !parameters.TryGetString("authTimestamp", out string timestamp)
            || !long.TryParse(timestamp, NumberStyles.None, CultureInfo.InvariantCulture, out long issued)
            || Math.Abs(DateTimeOffset.UtcNow.ToUnixTimeSeconds() - issued) > MaximumAgeSeconds
            || !parameters.TryGetString("authNonce", out string nonce)
            || string.IsNullOrWhiteSpace(nonce)
            || !parameters.TryGetString("authSignature", out string suppliedText))
            return false;

        byte[] expected;
        byte[] supplied;
        try
        {
            expected = Convert.FromHexString(
                ComputeSignature(parameters, method, timestamp, nonce, secret));
            supplied = Convert.FromHexString(suppliedText);
        }
        catch (FormatException)
        {
            return false;
        }

        if (!CryptographicOperations.FixedTimeEquals(expected, supplied))
            return false;

        long oldest = DateTimeOffset.UtcNow.ToUnixTimeSeconds() - MaximumAgeSeconds - 1;
        foreach (KeyValuePair<string, long> oldNonce in s_usedNonces)
        {
            if (oldNonce.Value < oldest)
                s_usedNonces.TryRemove(oldNonce.Key, out _);
        }

        return s_usedNonces.TryAdd(nonce, issued);
    }

    private static string ComputeSignature(
        OSDMap parameters, string method, string timestamp, string nonce, string secret)
    {
        string userId = parameters.ContainsKey("userID") ? parameters["userID"].AsString() : string.Empty;
        string sceneId = parameters.ContainsKey("scene") ? parameters["scene"].AsString() : string.Empty;
        string request = parameters.ContainsKey("request")
            ? OSDParser.SerializeJsonString(parameters["request"])
            : string.Empty;
        string payload = $"{method}\n{timestamp}\n{nonce}\n{userId}\n{sceneId}\n{request}";
        return Convert.ToHexString(
            HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), Encoding.UTF8.GetBytes(payload)))
            .ToLowerInvariant();
    }
}
