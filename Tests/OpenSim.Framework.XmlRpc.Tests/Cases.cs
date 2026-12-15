/* Copyright (c) 2026 Legion Builds
 *
 * This Source Code Form is subject to the terms of the Mozilla Public
 * License, v. 2.0. If a copy of the MPL was not distributed with this
 * file, You can obtain one at https://mozilla.org/MPL/2.0/.
 */

using System.Collections;
using System.Globalization;

namespace OpenSim.Framework.XmlRpc.Tests;

/// <summary>The payloads whose wire form was recorded from the library this one replaces (Golden.cs).</summary>
internal static class Cases
{
    private const string Id = "11111111-2222-3333-4444-555555555555";

    private static Hashtable H(params object[] pairs)
    {
        Hashtable table = new();
        for (int i = 0; i < pairs.Length; i += 2)
            table[pairs[i]] = pairs[i + 1];
        return table;
    }

    private static ArrayList A(params object[] items) => new(items);

    public static (string Method, Hashtable Parameter) Request(string name)
    {
        switch (name)
        {
            case "login": return ("login_to_simulator", H("first", "Test", "last", "User", "passwd", "$1$0123456789abcdef",
                "start", "last", "channel", "Example Viewer", "version", "7.1.0", "mac", "aa", "id0", "bb", "agree_to_tos", true,
                "read_critical", true, "viewer_digest", "", "options", A("inventory-root", "buddy-list")));
            case "link_region": return ("link_region", H("region_name", "Test Region"));
            case "get_region": return ("get_region", H("region_uuid", Id, "agent_id", Id, "agent_home_uri", "http://example.org:8002/"));
            case "verify_agent": return ("verify_agent", H("sessionID", Id, "token", "http://example.org:8002/;abc"));
            case "agent_is_coming_home": return ("agent_is_coming_home", H("sessionID", Id, "externalName", "http://example.org:8002/"));
            case "grid_instant_message": return ("grid_instant_message", H("from_agent_id", Id, "to_agent_id", Id,
                "timestamp", "1760000000", "from_agent_name", "Test User", "message", "  padded  ", "dialog", "AA==",
                "from_group", "FALSE", "position_x", "128", "binary_bucket", ""));
            case "money": return ("getCurrencyQuote", H("agentId", Id, "secureSessionId", Id, "currencyBuy", 100, "language", "en"));
            default: throw new ArgumentException(name);
        }
    }

    public static object Response(string name) => name switch
    {
        "login" => H("login", "true", "first_name", "Test", "last_name", "User", "agent_id", Id, "session_id", Id,
            "circuit_code", 123456, "seconds_since_epoch", 1760000000, "sim_port", 9000, "sim_ip", "192.0.2.1", "http_port", 9000,
            "region_x", 256000, "region_y", 256000, "region_size_x", 256, "region_size_y", 256, "max-agent-groups", 42,
            "login-flags", A(H("daylight_savings", "N", "stipend_since_login", "N", "gendered", "Y", "ever_logged_in", "Y")),
            "global-textures", A(H("sun_texture_id", Id, "cloud_texture_id", Id, "moon_texture_id", Id)),
            "ui-config", A(H("allow_first_life", "Y")), "event_categories", A(), "event_notifications", A(),
            "classified_categories", A(H("category_id", 1, "category_name", "Shopping")),
            "inventory-skeleton", A(H("name", "My Inventory", "parent_id", Id, "version", 1, "type_default", 8, "folder_id", Id)),
            "inventory-root", A(H("folder_id", Id)), "buddy-list", A(H("buddy_rights_has", 1, "buddy_rights_given", 1, "buddy_id", Id)),
            "initial-outfit", A(H("folder_name", "Nightclub Female", "gender", "female")), "gestures", A(H("item_id", Id, "asset_id", Id)),
            "message", "Welcome <b>& 'friends' \u00e9\r\nsecond line", "look_at", "[r0,r1,r0]",
            "home", "{'region_handle':[r256000,r256000]}", "seed_capability", "http://example.org:9000/CAPS/x0000/"),
        "login_failure" => H("reason", "key", "message", "Could not authenticate", "login", "false"),
        "link_region" => H("result", "True", "uuid", Id, "handle", "1099511628032000", "size_x", "256", "region_image", "",
            "external_name", "Test Region"),
        "get_region" => H("result", "true", "uuid", Id, "x", "256000", "y", "256000", "region_name", "Test Region",
            "hostname", "example.org", "http_port", "9000", "server_uri", "http://example.org:9000/", "message", ""),
        "verify_agent" => H("result", "True"),
        "agent_is_coming_home" => H("result", "True"),
        "grid_instant_message" => H("success", "TRUE"),
        "money" => H("success", true, "currency", H("estimatedCost", 0, "currencyBuy", 100), "confirm", "asdf"),
        // The three cases of values the writer has always sent empty.
        "radmin_uuid" => H("success", true, "region_id", Guid.Parse(Id, CultureInfo.InvariantCulture)),
        "search_empty_text" => H("success", true, "data", A(H("name", "", "desc", "", "dwell", "0")), "errorMessage", ""),
        "script_reply_empty" => H("Channel", Id, "StringValue", "", "IntValue", 0),
        "types" => H("int", -5, "bool", false, "double", 1.5, "date", new DateTime(2026, 1, 2, 3, 4, 5),
            "bytes", new byte[] { 1, 2, 3 }, "emptybytes", Array.Empty<byte>(), "long", 5000000000L, "float", 1.5f, "uint", 7u,
            "null", null, "emptystr", "", "space", "   ", "emptyarr", A()),
        // An empty struct between other members, which the replaced library could not read back.
        "empty_struct" => H("before", "B", "x", new Hashtable(), "rows", A("one", new Hashtable(), "two"), "after", "A"),
        _ => throw new ArgumentException(name)
    };

    public static readonly string[] Requests =
        ["login", "link_region", "get_region", "verify_agent", "agent_is_coming_home", "grid_instant_message", "money"];

    public static readonly string[] Responses =
        ["login", "login_failure", "link_region", "get_region", "verify_agent", "agent_is_coming_home", "grid_instant_message",
         "money", "radmin_uuid", "search_empty_text", "script_reply_empty", "types", "empty_struct", "fault"];

    /// <summary>Type and value of everything in a parsed payload, with struct members sorted.</summary>
    public static string Describe(object value) => value switch
    {
        null => "null",
        string text => "\"" + text.Replace("\r", "\\r").Replace("\n", "\\n") + "\"",
        byte[] bytes => "bytes" + Convert.ToBase64String(bytes),
        Hashtable table => "{" + string.Join(",", table.Keys.Cast<string>().OrderBy(k => k, StringComparer.Ordinal)
            .Select(k => k + "=" + Describe(table[k]))) + "}",
        ArrayList list => "[" + string.Join(",", list.Cast<object>().Select(Describe)) + "]",
        _ => value.GetType().Name + " " + Convert.ToString(value, CultureInfo.InvariantCulture)
    };
}
