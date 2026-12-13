/* Copyright (c) 2026 OpenSim contributors
 *
 * This Source Code Form is subject to the terms of the Mozilla Public
 * License, v. 2.0. If a copy of the MPL was not distributed with this
 * file, You can obtain one at https://mozilla.org/MPL/2.0/.
 */

using Xunit;

namespace OpenSim.Framework.Serialization.Tests;

public class ArchiveConstantsTests
{
    [Theory]
    [InlineData("Objects__6b1f1a51-3c46-4b6e-9a27-0f3b1c2d4e5f/", "Objects")]
    [InlineData("a__6b1f1a51-3c46-4b6e-9a27-0f3b1c2d4e5f/b__0d1e2f3a-4b5c-4d6e-8f70-81a2b3c4d5e6/", "a/b")]
    [InlineData("Name__with__underscores__6b1f1a51-3c46-4b6e-9a27-0f3b1c2d4e5f/", "Name__with__underscores")]
    public void ExtractPlainPathFromIarPath_EveryFolderHasAnId_DropsTheIds(string iarPath, string expected)
    {
        Assert.Equal(expected, ArchiveConstants.ExtractPlainPathFromIarPath(iarPath));
    }

    /// <summary>
    /// IARs written by other tools can have folder names with no __&lt;id&gt; suffix. Such a name was added to the
    /// plain path and then cut at an index of -1, so "load iar -m" stopped with "StartIndex cannot be less than zero".
    /// </summary>
    [Theory]
    [InlineData("Plain/", "Plain")]
    [InlineData("a__6b1f1a51-3c46-4b6e-9a27-0f3b1c2d4e5f/Plain/b__0d1e2f3a-4b5c-4d6e-8f70-81a2b3c4d5e6/", "a/Plain/b")]
    [InlineData("RF Root/Level One/", "RF Root/Level One")]
    public void ExtractPlainPathFromIarPath_FolderWithoutId_KeepsItsNameOnce(string iarPath, string expected)
    {
        Assert.Equal(expected, ArchiveConstants.ExtractPlainPathFromIarPath(iarPath));
    }
}
