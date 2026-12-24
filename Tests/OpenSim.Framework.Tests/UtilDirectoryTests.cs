/* Copyright (c) 2026 Tranquillity - OpenSimulator NGC
 *
 * This Source Code Form is subject to the terms of the Mozilla Public
 * License, v. 2.0. If a copy of the MPL was not distributed with this
 * file, You can obtain one at https://mozilla.org/MPL/2.0/.
 */

namespace OpenSim.Framework.Tests;

[CollectionDefinition("DirectoryEnvironment", DisableParallelization = true)]
public sealed class DirectoryEnvironmentCollection { }

[Collection("DirectoryEnvironment")]
public class UtilDirectoryTests
{
    [Theory]
    [InlineData("HOMEDIR", "home")]
    [InlineData("CONFIGDIR", "config")]
    [InlineData("DATADIR", "data")]
    public void DirectoryHelpers_EnvironmentOverrideAndUnset_UseExpectedPaths(string variable, string directory)
    {
        string? previous = Environment.GetEnvironmentVariable(variable);
        string path = Path.Combine(Path.GetTempPath(), directory);
        try
        {
            Environment.SetEnvironmentVariable(variable, path);
            Assert.Equal(path, GetDirectory(variable));

            if (variable == "CONFIGDIR")
            {
                Assert.Equal(Path.Combine(path, "assets"), Util.assetsDir());
                Assert.Equal(Path.Combine(path, "inventory"), Util.inventoryDir());
            }

            Environment.SetEnvironmentVariable(variable, null);
            Assert.Equal(".", GetDirectory(variable));

            Environment.SetEnvironmentVariable(variable, string.Empty);
            Assert.Equal(".", GetDirectory(variable));
        }
        finally
        {
            Environment.SetEnvironmentVariable(variable, previous);
        }
    }

    private static string GetDirectory(string variable) => variable switch
    {
        "HOMEDIR" => Util.homeDir(),
        "CONFIGDIR" => Util.configDir(),
        "DATADIR" => Util.dataDir(),
        _ => throw new ArgumentOutOfRangeException(nameof(variable))
    };
}
