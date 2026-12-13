/* Copyright (c) 2026 Legion Builds
 *
 * This Source Code Form is subject to the terms of the Mozilla Public
 * License, v. 2.0. If a copy of the MPL was not distributed with this
 * file, You can obtain one at https://mozilla.org/MPL/2.0/.
 */

using System;
using System.Collections;
using System.Collections.Generic;
using System.Text.Json;

namespace OpenSim.Framework.TrustedHypergrid;

/// <summary>
/// The request a region sends to its grid's signing service so the grid key signs an outbound Hypergrid call, and
/// the one thing the service accepts. The request is a JSON object <c>{"method": "get_region", "params": {...}}</c>
/// whose parameters are exactly those <c>get_region</c> carries from a region, all strings. The reply is a JSON object
/// of the <c>tg_*</c> fields of a format 2 signature, or <c>{"error": "..."}</c> with a non-200 status.
/// </summary>
public static class RegionSigningProtocol
{
    /// <summary>URL path of the signing handler on the grid's private port.</summary>
    public const string Path = "/hgregionsign";

    /// <summary>The only outbound method the service signs.</summary>
    public const string Method = "get_region";

    /// <summary>A request larger than this is refused unread: the largest valid request is a few hundred bytes.</summary>
    public const int MaxBodyBytes = 4096;

    /// <summary>The parameter names of get_region (region_uuid always; agent_id and agent_home_uri as the connector adds them).</summary>
    public const string RegionUuid = "region_uuid";
    public const string AgentId = "agent_id";
    public const string AgentHomeUri = "agent_home_uri";

    /// <summary>The fields of a reply, in the names the XML-RPC call carries them under.</summary>
    public static readonly string[] ResponseFields =
    {
        SignatureMaterial.XmlRpcKey, SignatureMaterial.XmlRpcTimestamp, SignatureMaterial.XmlRpcNonce,
        SignatureMaterial.XmlRpcSignature, SignatureMaterial.XmlRpcUri, SignatureMaterial.XmlRpcVersion,
    };

    /// <summary>
    /// True when <paramref name="method"/> and <paramref name="parameters"/> are a call the service signs: method
    /// get_region; region_uuid present; agent_id optional; agent_home_uri only together with agent_id; nothing else.
    /// </summary>
    public static bool TryValidate(string method, IDictionary<string, string> parameters, out string error)
    {
        if (method != Method)
        {
            error = "only the method " + Method + " is signed";
            return false;
        }
        if (parameters == null || !parameters.TryGetValue(RegionUuid, out string region) || string.IsNullOrEmpty(region))
        {
            error = "parameter " + RegionUuid + " is required";
            return false;
        }
        foreach (string name in parameters.Keys)
        {
            if (name != RegionUuid && name != AgentId && name != AgentHomeUri)
            {
                error = "parameter " + name + " is not a " + Method + " parameter";
                return false;
            }
        }
        if (parameters.ContainsKey(AgentHomeUri) && !parameters.ContainsKey(AgentId))
        {
            error = "parameter " + AgentHomeUri + " is only sent with " + AgentId;
            return false;
        }
        error = null;
        return true;
    }

    /// <summary>Parse and validate a request body. Anything that is not exactly the shape above is refused with a reason.</summary>
    public static bool TryParseRequest(string json, out string method, out Dictionary<string, string> parameters, out string error)
    {
        method = null;
        parameters = null;
        try
        {
            using JsonDocument doc = JsonDocument.Parse(json ?? string.Empty);
            JsonElement root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                error = "the request must be a JSON object";
                return false;
            }

            JsonElement methodElement = default, paramsElement = default;
            bool haveMethod = false, haveParams = false;
            foreach (JsonProperty p in root.EnumerateObject())
            {
                if (p.Name == "method") { methodElement = p.Value; haveMethod = true; }
                else if (p.Name == "params") { paramsElement = p.Value; haveParams = true; }
                else
                {
                    error = "unexpected field " + p.Name;
                    return false;
                }
            }
            if (!haveMethod || methodElement.ValueKind != JsonValueKind.String)
            {
                error = "method must be a string";
                return false;
            }
            if (!haveParams || paramsElement.ValueKind != JsonValueKind.Object)
            {
                error = "params must be an object";
                return false;
            }

            var found = new Dictionary<string, string>();
            foreach (JsonProperty p in paramsElement.EnumerateObject())
            {
                if (p.Value.ValueKind != JsonValueKind.String)
                {
                    error = "parameter " + p.Name + " must be a string";
                    return false;
                }
                if (!found.TryAdd(p.Name, p.Value.GetString()))
                {
                    error = "parameter " + p.Name + " is given twice";
                    return false;
                }
            }

            method = methodElement.GetString();
            parameters = found;
            return TryValidate(method, parameters, out error);
        }
        catch (JsonException)
        {
            error = "the request is not valid JSON";
            return false;
        }
    }

    /// <summary>The request body for a get_region parameter table; null when a value is not a string (the call is not signable here).</summary>
    public static string BuildRequest(string method, Hashtable parameters)
    {
        var p = new Dictionary<string, string>();
        foreach (DictionaryEntry e in parameters)
        {
            if (e.Key is not string key || e.Value is not string value)
                return null;
            p[key] = value;
        }
        return JsonSerializer.Serialize(new Dictionary<string, object> { ["method"] = method, ["params"] = p });
    }

    /// <summary>The reply body for a signature, as the tg_* fields.</summary>
    public static string BuildResponse(SignatureMaterial material)
    {
        var table = new Hashtable();
        material.WriteTo(table);
        var fields = new Dictionary<string, string>();
        foreach (DictionaryEntry e in table)
            fields[(string)e.Key] = (string)e.Value;
        return JsonSerializer.Serialize(fields);
    }

    public static string BuildError(string message) => JsonSerializer.Serialize(new Dictionary<string, string> { ["error"] = message });

    /// <summary>
    /// Parse a reply: exactly the six tg_* fields, each a non-empty string. Anything else (an error object, a missing or extra
    /// field, a non-string value) is refused so a caller never attaches half a signature.
    /// </summary>
    public static bool TryParseResponse(string json, out Dictionary<string, string> fields)
    {
        fields = null;
        try
        {
            using JsonDocument doc = JsonDocument.Parse(json ?? string.Empty);
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
                return false;
            var found = new Dictionary<string, string>();
            foreach (JsonProperty p in doc.RootElement.EnumerateObject())
            {
                if (p.Value.ValueKind != JsonValueKind.String || string.IsNullOrEmpty(p.Value.GetString()) || Array.IndexOf(ResponseFields, p.Name) < 0)
                    return false;
                found[p.Name] = p.Value.GetString();
            }
            if (found.Count != ResponseFields.Length)
                return false;
            fields = found;
            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }
}
