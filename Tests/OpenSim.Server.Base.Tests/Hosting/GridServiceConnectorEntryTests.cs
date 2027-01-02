/*
 * Copyright (c) 2026 Legion Builds
 *
 * This Source Code Form is subject to the terms of the
 * Mozilla Public License, v. 2.0. If a copy of the MPL was not distributed
 * with this file, You can obtain one at http://mozilla.org/MPL/2.0/.
 */

using OpenSim.Server.GridServer;
using Xunit;

namespace OpenSim.Server.Base.Tests.Hosting;

public class GridServiceConnectorEntryTests
{
    [Theory]
    [InlineData("Example.dll:ExampleConnector", "", 0u, "Example.dll:ExampleConnector")]
    [InlineData("8003/Example.dll:ExampleConnector", "", 8003u, "Example.dll:ExampleConnector")]
    [InlineData("ExampleService@8002/Example.dll:ExampleConnector", "ExampleService", 8002u, "Example.dll:ExampleConnector")]
    [InlineData("/opt/example/bin/Example.dll:ExampleConnector", "", 0u, "/opt/example/bin/Example.dll:ExampleConnector")]
    [InlineData("8003//opt/example/bin/Example.dll:ExampleConnector", "", 8003u, "/opt/example/bin/Example.dll:ExampleConnector")]
    public void ParseEntry_SplitsOffAPortOnlyWhenANumberPrecedesTheFirstSlash(
        string entry, string configName, uint port, string connector)
    {
        Assert.Equal((configName, port, connector), GridServiceConnectorLoader.ParseEntry(entry));
    }
}
