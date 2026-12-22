/* Copyright (c) 2026 Utopia Skye, LLC
 *
 * This Source Code Form is subject to the terms of the Mozilla Public
 * License, v. 2.0. If a copy of the MPL was not distributed with this
 * file, You can obtain one at https://mozilla.org/MPL/2.0/.
 */

using Nini.Config;
using OpenMetaverse;
using OpenSim.Framework;
using OpenSim.Framework.Console;
using OpenSim.Server.Handlers.BakedTextures;
using Xunit;

namespace OpenSim.Server.Handlers.Tests;

[Collection(MainConsoleCollection.Name)]
public class BakedTextureSecurityTests
{
    [Fact]
    public void Store_WithInvalidIdentifier_DoesNotWriteOutsideBakeRoot()
    {
        string root = Path.Combine(Path.GetTempPath(), "opensim-bakes-" + Guid.NewGuid());
        ICommandConsole savedConsole = MainConsole.Instance;
        Directory.CreateDirectory(root);
        MainConsole.Instance = new MockConsole();
        try
        {
            IniConfigSource config = new();
            config.AddConfig("BakedTextureService").Set("BaseDirectory", root);
            XBakes service = new(config);
            byte[] data = [1, 2, 3];

            service.Store("../outside", data, data.Length);

            Assert.Empty(Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories));
            Assert.False(File.Exists(Path.Combine(Path.GetDirectoryName(root)!, "outside")));
        }
        finally
        {
            MainConsole.Instance = savedConsole;
            Directory.Delete(root, true);
        }
    }

    [Fact]
    public void Store_WithUuid_ReadsBackOnlyThatBake()
    {
        string root = Path.Combine(Path.GetTempPath(), "opensim-bakes-" + Guid.NewGuid());
        ICommandConsole savedConsole = MainConsole.Instance;
        Directory.CreateDirectory(root);
        MainConsole.Instance = new MockConsole();
        try
        {
            IniConfigSource config = new();
            config.AddConfig("BakedTextureService").Set("BaseDirectory", root);
            XBakes service = new(config);
            byte[] data = [1, 2, 3];
            UUID id = UUID.Random();

            service.Store(id.ToString(), data, data.Length);

            Assert.Equal(data, service.Get(id.ToString()));
            Assert.Empty(service.Get(UUID.Random().ToString()));
        }
        finally
        {
            MainConsole.Instance = savedConsole;
            Directory.Delete(root, true);
        }
    }
}
