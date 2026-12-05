/* Copyright (c) 2026 PlaySim contributors
 *
 * This Source Code Form is subject to the terms of the Mozilla Public
 * License, v. 2.0. If a copy of the MPL was not distributed with this
 * file, You can obtain one at https://mozilla.org/MPL/2.0/.
 */

using Microsoft.Extensions.Logging.Abstractions;
using OpenSim.Framework;
using OpenSim.Region.CoreModules.Scripting.HttpRequest;
using OpenSim.Region.Framework.Interfaces;
using Xunit;

namespace OpenSim.Region.CoreModules.Tests.Framework;

public class PluginContractIdentityTests
{
    [Fact]
    public void ScriptHttpRequestsUseTheSameTypesInTheHostAndDiscoveredModule()
    {
        var hostModule = typeof(HttpRequestModule);
        using var discovery = new DotNetCorePluginsDiscovery(NullLogger.Instance);
        discovery.Initialize(Path.GetDirectoryName(hostModule.Assembly.Location));
        var modules = discovery.GetExtensionNodes("/OpenSim/RegionModules", typeof(IRegionModuleBase));
        Assert.Same(hostModule, Assert.Single(modules, n => n.Type.FullName == hostModule.FullName).Type);
    }
}
