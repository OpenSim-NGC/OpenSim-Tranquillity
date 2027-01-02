/* Copyright (c) 2026 Legion Builds
 *
 * This Source Code Form is subject to the terms of the Mozilla Public
 * License, v. 2.0. If a copy of the MPL was not distributed with this
 * file, You can obtain one at https://mozilla.org/MPL/2.0/.
 */

using OpenSim.Region.Framework.Interfaces;
using OpenSim.Tests.Common;

namespace OpenSim.Region.Framework.Scenes.Tests;

/// <summary>The reading of a script's first line, "//engine:language" (<see cref="ScriptEngineHeader"/>).</summary>
public class ScriptEngineHeaderTests : OpenSimTestCase
{
    [Theory]
    [InlineData("\uFEFF//Phlox:\ndefault {}", "Phlox")]
    [InlineData("  //Phlox:\ndefault {}", "Phlox")]
    [InlineData("\t//Phlox:\ndefault {}", "Phlox")]
    [InlineData("\uFEFF \t//YEngine:\r\ndefault {}", "YEngine")]
    public void A_byte_order_mark_and_leading_blanks_and_tabs_are_skipped(string source, string name)
    {
        Assert.Equal(name, ScriptEngineHeader.NamedEngine(source));
        Assert.Null(ScriptEngineHeader.NamedEngine(source, false));   // read only as written, the "//" comes first
    }

    [Theory]
    [InlineData("//phlox:\ndefault {}", "phlox")]
    [InlineData("//PHLOX:\ndefault {}", "PHLOX")]
    [InlineData("//yEngine:lsl\ndefault {}", "yEngine")]
    public void The_name_comes_back_as_written_and_is_compared_without_regard_to_case(string source, string name)
    {
        Assert.Equal(name, ScriptEngineHeader.NamedEngine(source));
        Assert.True(ScriptEngineHeader.SameName(name, name.ToUpperInvariant()));
        Assert.True(ScriptEngineHeader.IsKnownEngineName(name));
    }

    [Theory]
    [InlineData("//Phlox\ndefault {}")]
    [InlineData("// an ordinary comment\ndefault {}")]
    public void A_first_line_with_no_colon_names_no_engine(string source)
    {
        Assert.Null(ScriptEngineHeader.NamedEngine(source));
    }

    [Fact]
    public void A_name_needs_three_characters_so_the_short_name_Phlox_is_read_and_a_two_letter_one_is_not()
    {
        Assert.Equal("Phlox", ScriptEngineHeader.NamedEngine("//Phlox:\ndefault {}"));
        Assert.Null(ScriptEngineHeader.NamedEngine("//YE:ngine\ndefault {}"));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public void No_text_names_no_engine_and_no_language(string source)
    {
        Assert.Null(ScriptEngineHeader.NamedEngine(source));
        Assert.Equal("", ScriptEngineHeader.Language(source));
        Assert.True(ScriptEngineHeader.FromHeaderStart(source).IsEmpty);
    }

    [Fact]
    public void The_language_is_read_after_a_byte_order_mark_too()
    {
        Assert.Equal("slua", ScriptEngineHeader.Language("\uFEFF//Phlox:SLua\nprint(1)"));
    }
}
