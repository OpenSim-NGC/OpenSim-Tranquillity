/*
 * Copyright (c) 2026 Utopia Skye, LLC
 *
 * This Source Code Form is subject to the terms of the Mozilla Public
 * License, v. 2.0. If a copy of the MPL was not distributed with this
 * file, You can obtain one at https://mozilla.org/MPL/2.0/.
 */

using System.Collections;
using System.Collections.Concurrent;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using OpenMetaverse;

namespace OpenSim.Framework;

public static class MoneyRequestAuth
{
    private const long MaximumAgeSeconds = 60;
    private static readonly ConcurrentDictionary<string, long> s_usedNonces = new();

    public static bool Sign(Hashtable request, string method, string secret)
    {
        if (request is null || string.IsNullOrWhiteSpace(method) || secret?.Length < 32)
            return false;

        string timestamp = DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture);
        string nonce = UUID.Random().ToString();
        request["requestTimestamp"] = timestamp;
        request["requestNonce"] = nonce;
        request["requestSignature"] = ComputeSignature(request, method, secret);
        return true;
    }

    public static bool Validate(Hashtable request, string method, string secret)
    {
        if (request is null || string.IsNullOrWhiteSpace(method) || secret?.Length < 32
            || !long.TryParse(request["requestTimestamp"]?.ToString(), NumberStyles.None,
                CultureInfo.InvariantCulture, out long timestamp)
            || Math.Abs(DateTimeOffset.UtcNow.ToUnixTimeSeconds() - timestamp) > MaximumAgeSeconds
            || request["requestNonce"] is not string nonce
            || string.IsNullOrWhiteSpace(nonce)
            || request["requestSignature"] is not string suppliedSignature)
            return false;

        byte[] expected = Convert.FromHexString(ComputeSignature(request, method, secret));
        if (!TryFromHexString(suppliedSignature, out byte[] supplied)
            || supplied.Length != expected.Length)
            return false;

        if (!CryptographicOperations.FixedTimeEquals(expected, supplied))
            return false;

        PruneNonces();
        return s_usedNonces.TryAdd(nonce, timestamp);
    }

    private static string ComputeSignature(Hashtable request, string method, string secret)
    {
        List<string> values = [];
        foreach (string key in request.Keys.Cast<string>()
            .Where(key => key != "requestSignature")
            .OrderBy(key => key, StringComparer.Ordinal))
        {
            object value = request[key];
            string text = Convert.ToString(value, CultureInfo.InvariantCulture) ?? string.Empty;
            values.Add($"{key.Length}:{key}{text.Length}:{text}");
        }

        string payload = $"{method.Length}:{method}{string.Concat(values)}";
        byte[] signature = HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), Encoding.UTF8.GetBytes(payload));
        return Convert.ToHexString(signature).ToLowerInvariant();
    }

    private static bool TryFromHexString(string value, out byte[] bytes)
    {
        try
        {
            bytes = Convert.FromHexString(value);
            return true;
        }
        catch (FormatException)
        {
            bytes = [];
            return false;
        }
    }

    private static void PruneNonces()
    {
        long oldest = DateTimeOffset.UtcNow.ToUnixTimeSeconds() - MaximumAgeSeconds - 1;
        foreach (KeyValuePair<string, long> nonce in s_usedNonces)
        {
            if (nonce.Value < oldest)
                s_usedNonces.TryRemove(nonce.Key, out _);
        }
    }
}
