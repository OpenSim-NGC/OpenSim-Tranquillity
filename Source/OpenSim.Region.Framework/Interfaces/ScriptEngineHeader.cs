/* Copyright (c) 2026 Legion Builds
 *
 * This Source Code Form is subject to the terms of the Mozilla Public
 * License, v. 2.0. If a copy of the MPL was not distributed with this
 * file, You can obtain one at https://mozilla.org/MPL/2.0/.
 */

using System;

namespace OpenSim.Region.Framework.Interfaces;

/// <summary>
/// Reads the first line of a script ("//&lt;engine&gt;:&lt;language&gt;") as YEngine reads it (XMREngine.OnRezScript): "//" at the start,
/// a first line ending at a '\n' past index 5, trimmed; the first ':' at index 3 or more; the name before it with trailing blanks
/// trimmed. Beyond YEngine's rule, a UTF-8 byte order mark and spaces or tabs in front of the "//" are skipped, because an editor or an
/// upload can put them there and the script was written with the header on its first line. The name is returned as written; an engine
/// that reads its own name without regard to case does so with <see cref="SameName"/>.
/// </summary>
public static class ScriptEngineHeader
{
    private const char ByteOrderMark = '\uFEFF';

    /// <summary>Script engine names this server knows, whether or not this build includes the engine. A first line that names one of them, when the region has not loaded it, is worth telling the script's owner about; any other name is taken for a comment.</summary>
    private static readonly string[] KnownNames = { "YEngine", "XEngine", "InWorldz.Phlox", "Phlox", "SLua" };

    /// <summary>The script's text from its "//": a leading byte order mark and spaces or tabs skipped. Empty when the text does not begin with "//".</summary>
    public static ReadOnlySpan<char> FromHeaderStart(string script, bool tolerant = true)
    {
        if (script is null)
            return default;
        ReadOnlySpan<char> text = script.AsSpan();
        int i = 0;
        while (tolerant && i < text.Length && (text[i] == ByteOrderMark || text[i] == ' ' || text[i] == '\t'))
            i++;
        text = text[i..];
        return text.StartsWith("//") ? text : default;
    }

    /// <summary>The text of the first line after its "//", trimmed; null when there is no header line.</summary>
    private static string FirstLine(string script, bool tolerant)
    {
        ReadOnlySpan<char> text = FromHeaderStart(script, tolerant);
        if (text.IsEmpty)
            return null;
        int lineEnd = text.IndexOf('\n');
        if (lineEnd <= 5)
            return null;
        return text[2..lineEnd].ToString().Trim();
    }

    /// <summary>
    /// The engine the first line names, as written, or null. With <paramref name="tolerant"/> false the "//" must be the very first
    /// text, as YEngine requires: an engine that reads headers only that way (YEngine) is still named by that rule.
    /// </summary>
    public static string NamedEngine(string script, bool tolerant = true)
    {
        string firstline = FirstLine(script, tolerant);
        if (firstline is null)
            return null;
        int colon = firstline.IndexOf(':');
        if (colon < 3)
            return null;
        string name = firstline[..colon].TrimEnd();
        return string.IsNullOrEmpty(name) ? null : name;
    }

    /// <summary>The language part of the first line, lowercased, or "" for none: the text after the first ':' when at least two characters follow it.</summary>
    public static string Language(string script)
    {
        string firstline = FirstLine(script, true);
        if (firstline is null)
            return "";
        int colon = firstline.IndexOf(':');
        if (colon > 0 && colon < firstline.Length - 2)
            return firstline[(colon + 1)..].Trim().ToLowerInvariant();
        return "";
    }

    /// <summary>Do two engine names read the same, without regard to case?</summary>
    public static bool SameName(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    /// <summary>Is the name one of the script engines this server knows (without regard to case)?</summary>
    public static bool IsKnownEngineName(string name)
    {
        foreach (string known in KnownNames)
        {
            if (SameName(known, name))
                return true;
        }
        return false;
    }
}
