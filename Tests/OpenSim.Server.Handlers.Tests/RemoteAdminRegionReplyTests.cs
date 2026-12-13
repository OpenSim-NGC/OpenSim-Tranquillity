/*
 * Copyright (c) 2026 Legion Builds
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
using OpenSim.Region.Framework.Interfaces;
using OpenSim.Region.Framework.Scenes;
using OpenSim.Tests.Common;

namespace OpenSim.Server.Handlers.Tests;

/// <summary>
/// The XML-RPC writer sends only strings, ints, doubles, booleans, dates, lists and structs; any other object, a UUID
/// included, goes out as an empty value. The delete, close and modify region replies must carry region_id as the
/// UUID's string, as the create reply already does.
/// </summary>
public class RemoteAdminRegionReplyTests
{
    private static (RemoteAdminPlugin Plugin, Scene Scene) Setup()
    {
        SceneHelpers sh = new();
        Scene scene = sh.SetupScene("Alpha", UUID.Random(), 1000, 1000);
        IOpenSimBase application = StubProxy.Create<IOpenSimBase>((m, a) =>
            m.Name == "get_SceneManager" ? (true, sh.SceneManager) : (false, null));
        scene.RegionInfo.EstateSettings ??= new EstateSettings();
        scene.RegionInfo.Persistent = false; // no estate store in this test
        RemoteAdminPlugin plugin = UninitializedService.Create<RemoteAdminPlugin>(("m_application", application));
        return (plugin, scene);
    }

    private static Hashtable Call(RemoteAdminPlugin plugin, string methodName, Scene scene)
    {
        XmlRpcRequest request = new();
        request.Params.Add(new Hashtable
        {
            ["region_name"] = scene.RegionInfo.RegionName,
            ["region_id"] = scene.RegionInfo.RegionID.ToString(),
        });
        XmlRpcResponse response = new() { Value = new Hashtable() };
        MethodInfo method = typeof(RemoteAdminPlugin).GetMethod(methodName, BindingFlags.Instance | BindingFlags.NonPublic)
            ?? throw new MissingMethodException(typeof(RemoteAdminPlugin).FullName, methodName);
        method.Invoke(plugin, new object[] { request, response, new IPEndPoint(IPAddress.Loopback, 9000) });
        return response.Value as Hashtable ?? throw new InvalidOperationException("The reply was not a Hashtable.");
    }

    [Xunit.Theory]
    [Xunit.InlineData("XmlRpcDeleteRegionMethod")]
    [Xunit.InlineData("XmlRpcCloseRegionMethod")]
    [Xunit.InlineData("XmlRpcModifyRegionMethod")]
    public void RegionReply_RegionId_IsTheRegionsUuidAsAString(string methodName)
    {
        var (plugin, scene) = Setup();

        Hashtable reply = Call(plugin, methodName, scene);

        Xunit.Assert.Equal(true, reply["success"]);
        string regionId = Xunit.Assert.IsType<string>(reply["region_id"]);
        Xunit.Assert.Equal(scene.RegionInfo.RegionID.ToString(), regionId);
    }
}
