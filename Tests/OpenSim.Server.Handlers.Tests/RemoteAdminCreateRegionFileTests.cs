/*
 * Copyright (c) 2026 OpenSim contributors
 *
 * This Source Code Form is subject to the terms of the
 * Mozilla Public License, v. 2.0. If a copy of the MPL was not distributed
 * with this file, You can obtain one at http://mozilla.org/MPL/2.0/.
 */

using System.Collections;
using System.Net;
using System.Reflection;
using Nini.Config;
using Nwc.XmlRpc;
using OpenMetaverse;
using OpenSim.ApplicationPlugins.RemoteController;
using OpenSim.Region.Framework.Interfaces;
using OpenSim.Services.Interfaces;
using OpenSim.Tests.Common;

namespace OpenSim.Server.Handlers.Tests;

/// <summary>
/// admin_create_region with persist wrote the region file before it checked the estate owner. A request that failed
/// ("Specified user was not found") left the file behind, and the region started at the next start.
/// </summary>
public sealed class RemoteAdminCreateRegionFileTests : IDisposable
{
    private readonly string m_dir = Path.Combine(Path.GetTempPath(), "radmin-create-" + Guid.NewGuid().ToString("N"));

    public RemoteAdminCreateRegionFileTests() => Directory.CreateDirectory(m_dir);

    public void Dispose() => Directory.Delete(m_dir, true);

    [Xunit.Fact]
    public void CreateRegion_EstateOwnerNotFound_LeavesNoRegionFile()
    {
        SceneHelpers helpers = new();
        helpers.SetupScene("Alpha", UUID.Random(), 1000, 1000);
        IEstateDataService estates = StubProxy.Create<IEstateDataService>((m, a) =>
            m.Name == nameof(IEstateDataService.GetEstates) ? (true, new List<int>()) : (false, null));
        IOpenSimBase application = StubProxy.Create<IOpenSimBase>((m, a) => m.Name switch
        {
            "get_SceneManager" => (true, helpers.SceneManager),
            "get_EstateDataService" => (true, estates),
            _ => (false, null),
        });

        IniConfigSource configSource = new();
        configSource.AddConfig("Startup").Set("regionload_regionsdir", m_dir);
        IConfig remoteAdmin = configSource.AddConfig("RemoteAdmin");
        RemoteAdminPlugin plugin = UninitializedService.Create<RemoteAdminPlugin>(
            ("m_application", application), ("m_config", remoteAdmin), ("m_configSource", configSource));

        XmlRpcRequest request = new();
        request.Params.Add(new Hashtable
        {
            ["region_name"] = "RaOrphan",
            ["region_x"] = 1030,
            ["region_y"] = 1030,
            ["listen_ip"] = "127.0.0.1",
            ["listen_port"] = 9998,
            ["external_address"] = "127.0.0.1",
            ["estate_name"] = "No Such Estate",
            ["estate_owner_first"] = "Nobody",
            ["estate_owner_last"] = "Here",
            ["persist"] = "true",
        });
        XmlRpcResponse response = new() { Value = new Hashtable() };
        MethodInfo create = typeof(RemoteAdminPlugin).GetMethod("XmlRpcCreateRegionMethod", BindingFlags.Instance | BindingFlags.NonPublic)!;

        TargetInvocationException error = Xunit.Assert.Throws<TargetInvocationException>(
            () => create.Invoke(plugin, new object[] { request, response, new IPEndPoint(IPAddress.Loopback, 9000) }));

        Xunit.Assert.Contains("user was not found", error.InnerException!.Message);
        Xunit.Assert.Empty(Directory.GetFiles(m_dir));
    }
}
