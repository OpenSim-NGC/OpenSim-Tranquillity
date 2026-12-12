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
using Nwc.XmlRpc;
using OpenMetaverse;
using OpenSim.ApplicationPlugins.RemoteController;
using OpenSim.Framework;
using OpenSim.Region.CoreModules.World.Serialiser;
using OpenSim.Region.Framework.Interfaces;
using OpenSim.Region.Framework.Scenes;
using OpenSim.Tests.Common;

namespace OpenSim.Server.Handlers.Tests;

/// <summary>
/// admin_save_xml and admin_load_xml looked up the region named in the request, then saved or loaded the console's
/// current region (the first region when the console is at the root). Asked to save Gamma, it saved Alpha's objects
/// and answered saved: true.
/// </summary>
public sealed class RemoteAdminXmlRegionTests : IDisposable
{
    private readonly string m_dir = Path.Combine(Path.GetTempPath(), "radmin-xml-" + Guid.NewGuid().ToString("N"));

    public RemoteAdminXmlRegionTests() => Directory.CreateDirectory(m_dir);

    public void Dispose() => Directory.Delete(m_dir, true);

    private static (RemoteAdminPlugin Plugin, Scene Alpha, Scene Gamma) Setup()
    {
        SceneHelpers sh = new();
        Scene alpha = sh.SetupScene("Alpha", UUID.Random(), 1000, 1000);
        Scene gamma = sh.SetupScene("Gamma", UUID.Random(), 1010, 1010);
        SceneHelpers.SetupSceneModules(alpha, new SerialiserModule());
        SceneHelpers.SetupSceneModules(gamma, new SerialiserModule());
        SceneHelpers.AddSceneObject(alpha, "alpha object", UUID.Random());
        SceneHelpers.AddSceneObject(gamma, "gamma object", UUID.Random());
        IOpenSimBase application = StubProxy.Create<IOpenSimBase>((m, a) =>
            m.Name == "get_SceneManager" ? (true, sh.SceneManager) : (false, null));
        RemoteAdminPlugin plugin = UninitializedService.Create<RemoteAdminPlugin>(("m_application", application));
        return (plugin, alpha, gamma);
    }

    private static Hashtable Call(RemoteAdminPlugin plugin, string methodName, Hashtable parameters)
    {
        XmlRpcRequest request = new();
        request.Params.Add(parameters);
        XmlRpcResponse response = new() { Value = new Hashtable() };
        MethodInfo method = typeof(RemoteAdminPlugin).GetMethod(methodName, BindingFlags.Instance | BindingFlags.NonPublic)!;
        method.Invoke(plugin, new object[] { request, response, new IPEndPoint(IPAddress.Loopback, 9000) });
        return (Hashtable)response.Value;
    }

    [Xunit.Theory]
    [Xunit.InlineData("1")]
    [Xunit.InlineData("2")]
    public void SaveXml_RegionName_SavesThatRegion(string xmlVersion)
    {
        var (plugin, _, gamma) = Setup();
        string file = Path.Combine(m_dir, "gamma.xml");

        Hashtable reply = Call(plugin, "XmlRpcSaveXMLMethod", new Hashtable
        {
            ["region_name"] = gamma.RegionInfo.RegionName,
            ["filename"] = file,
            ["xml_version"] = xmlVersion,
        });

        Xunit.Assert.Equal(true, reply["saved"]);
        string xml = File.ReadAllText(file);
        Xunit.Assert.Contains("gamma object", xml);
        Xunit.Assert.DoesNotContain("alpha object", xml);
    }

    [Xunit.Fact]
    public void LoadXml2_RegionName_LoadsIntoThatRegion()
    {
        var (plugin, alpha, gamma) = Setup();
        string file = Path.Combine(m_dir, "objects.xml");
        alpha.RequestModuleInterface<IRegionSerialiserModule>().SavePrimsToXml2(alpha, file);
        int alphaBefore = alpha.GetSceneObjectGroups().Count;

        Hashtable reply = Call(plugin, "XmlRpcLoadXMLMethod", new Hashtable
        {
            ["region_name"] = gamma.RegionInfo.RegionName,
            ["filename"] = file,
            ["xml_version"] = "2",
        });

        Xunit.Assert.Equal(true, reply["loaded"]);
        Xunit.Assert.Contains(gamma.GetSceneObjectGroups(), g => g.Name == "alpha object");
        Xunit.Assert.Equal(alphaBefore, alpha.GetSceneObjectGroups().Count);
    }
}
