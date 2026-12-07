/*
 * Copyright (c) 2026, Tranquillity - OpenSimulator NGC
 * Utopia Skye LLC
 *
 * This Source Code Form is subject to the terms of the
 * Mozilla Public License, v. 2.0. If a copy of the MPL was not distributed
 * with this file, You can obtain one at http://mozilla.org/MPL/2.0/.
 */

using Nini.Config;
using OpenMetaverse;
using OpenSim.Framework;
using OpenSim.Framework.Console;
using OpenSim.Server.Handlers.BakedTextures;
using Xunit;
using Assert = Xunit.Assert;

namespace OpenSim.Server.Handlers.Tests;

/// <summary>
/// XBakes: a bake id names a file in the cache only when it is a UUID.
/// </summary>
public class XBakesIdTests : IDisposable
{
    private readonly string m_cache = Path.Combine(Path.GetTempPath(), "xbakes-id-" + Guid.NewGuid().ToString("N"));

    public XBakesIdTests() => Directory.CreateDirectory(m_cache);

    public void Dispose() => Directory.Delete(m_cache, true);

    private XBakes Service()
    {
        MainConsole.Instance ??= new MockConsole();
        IniConfigSource config = new();
        config.AddConfig("BakedTextureService").Set("BaseDirectory", m_cache);
        return new XBakes(config);
    }

    private string[] CacheFiles() => Directory.GetFiles(m_cache, "*", SearchOption.AllDirectories);

    [Theory]
    [InlineData("not-a-uuid-at-all")]
    [InlineData("0123456789abcdef")]
    public void Store_IdThatIsNotAUuid_WritesNothing(string id)
    {
        XBakes service = Service();

        service.Store(id, [1, 2, 3], 3);

        Assert.Empty(CacheFiles());
    }

    [Fact]
    public void Get_IdThatIsNotAUuid_ReadsNothing()
    {
        XBakes service = Service();
        const string id = "not-a-uuid-at-all";
        string file = Path.Combine(m_cache, service.HashToFile(id));
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllBytes(file, [9, 9, 9]);

        byte[] content = service.Get(id);

        Assert.Empty(content);
    }

    [Fact]
    public void StoreThenGet_UuidId_RoundTripsInsideCache()
    {
        XBakes service = Service();
        string id = UUID.Random().ToString();

        service.Store(id, [1, 2, 3, 4], 3);
        byte[] content = service.Get(id);

        Assert.Equal([1, 2, 3], content);
        Assert.Equal(Path.Combine(m_cache, service.HashToFile(id)), Assert.Single(CacheFiles()));
    }
}
