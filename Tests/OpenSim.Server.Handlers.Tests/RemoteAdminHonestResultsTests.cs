/*
 * Copyright (c) 2026 OpenSim contributors
 *
 * This Source Code Form is subject to the terms of the
 * Mozilla Public License, v. 2.0. If a copy of the MPL was not distributed
 * with this file, You can obtain one at http://mozilla.org/MPL/2.0/.
 */

using System.Collections;
using System.Diagnostics;
using System.Net;
using System.Reflection;
using Nwc.XmlRpc;
using OpenMetaverse;
using OpenSim.ApplicationPlugins.RemoteController;
using OpenSim.Framework;
using OpenSim.Region.CoreModules.World.Archiver;
using OpenSim.Region.CoreModules.World.Serialiser;
using OpenSim.Region.CoreModules.World.Terrain;
using OpenSim.Region.Framework.Interfaces;
using OpenSim.Region.Framework.Scenes;
using OpenSim.Tests.Common;

namespace OpenSim.Server.Handlers.Tests;

/// <summary>
/// RemoteAdmin methods that answered success (or nothing useful) when they had failed, so a script driving a grid
/// could not tell. Each call goes through the same wrapper as a call from the network.
/// </summary>
[Xunit.Collection("FireAndForgetMethod")]
public sealed class RemoteAdminHonestResultsTests : IDisposable
{
    private readonly string m_dir = Path.Combine(Path.GetTempPath(), "radmin-results-" + Guid.NewGuid().ToString("N"));
    private readonly FireAndForgetMethod m_fireAndForget = Util.FireAndForgetMethod;

    public RemoteAdminHonestResultsTests()
    {
        Directory.CreateDirectory(m_dir);
        Util.FireAndForgetMethod = FireAndForgetMethod.RegressionTest;
    }

    public void Dispose()
    {
        Util.FireAndForgetMethod = m_fireAndForget;
        Directory.Delete(m_dir, true);
    }

    private static (RemoteAdminPlugin Plugin, Scene Scene) Setup(params object[] modules)
    {
        SceneHelpers sh = new();
        Scene scene = sh.SetupScene("Alpha", UUID.Random(), 1000, 1000);
        if (modules.Length > 0)
            SceneHelpers.SetupSceneModules(scene, modules);
        IOpenSimBase application = StubProxy.Create<IOpenSimBase>((m, a) =>
            m.Name == "get_SceneManager" ? (true, sh.SceneManager) : (false, null));
        scene.RegionInfo.EstateSettings ??= new EstateSettings();
        scene.RegionInfo.Persistent = false; // no estate store in these tests
        RemoteAdminPlugin plugin = UninitializedService.Create<RemoteAdminPlugin>(
            ("m_application", application), ("m_accessIP", new HashSet<string>()), ("m_requiredPassword", string.Empty));
        return (plugin, scene);
    }

    private static Hashtable Call(RemoteAdminPlugin plugin, string methodName, Hashtable parameters)
    {
        parameters["password"] = "unused";
        XmlRpcRequest request = new();
        request.Params.Add(parameters);
        MethodInfo method = typeof(RemoteAdminPlugin).GetMethod(methodName, BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public)
            ?? throw new MissingMethodException(typeof(RemoteAdminPlugin).FullName, methodName);
        var action = (Action<XmlRpcRequest, XmlRpcResponse, IPEndPoint>)Delegate.CreateDelegate(
            typeof(Action<XmlRpcRequest, XmlRpcResponse, IPEndPoint>), plugin, method);
        MethodInfo invoke = typeof(RemoteAdminPlugin).GetMethod("InvokeXmlRpcMethod", BindingFlags.Instance | BindingFlags.NonPublic)!;
        XmlRpcResponse response = (XmlRpcResponse)invoke.Invoke(plugin, new object[] { request, new IPEndPoint(IPAddress.Loopback, 9000), action })!;
        return (Hashtable)response.Value;
    }

    private static void AssertFailed(Hashtable reply, string errorPart)
    {
        Xunit.Assert.Equal(false, reply["success"]);
        string error = Xunit.Assert.IsType<string>(reply["error"]);
        Xunit.Assert.Contains(errorPart, error);
    }

    [Xunit.Fact]
    public void RegionQuery_UnknownRegion_IsAFailureNamingTheRegion()
    {
        var (plugin, _) = Setup();

        AssertFailed(Call(plugin, "XmlRpcRegionQueryMethod", new Hashtable { ["region_name"] = "No Such Region" }), "No Such Region");
    }

    [Xunit.Fact]
    public void RegionQuery_KnownRegion_IsASuccess()
    {
        var (plugin, scene) = Setup();

        Hashtable reply = Call(plugin, "XmlRpcRegionQueryMethod", new Hashtable { ["region_name"] = scene.RegionInfo.RegionName });

        Xunit.Assert.Equal(true, reply["success"]);
    }

    [Xunit.Fact]
    public void Broadcast_NoMessage_IsAFailure()
    {
        var (plugin, _) = Setup();

        AssertFailed(Call(plugin, "XmlRpcAlertMethod", new Hashtable()), "message");
    }

    [Xunit.Fact]
    public void SaveHeightmap_DirectoryDoesNotExist_IsAFailure()
    {
        var (plugin, scene) = Setup(new TerrainModule());
        string file = Path.Combine(m_dir, "no-such-dir", "terrain.r32");

        AssertFailed(Call(plugin, "XmlRpcSaveHeightmapMethod",
            new Hashtable { ["region_name"] = scene.RegionInfo.RegionName, ["filename"] = file }), "does not exist");
    }

    [Xunit.Fact]
    public void SaveHeightmap_ExtensionNoLoaderKnows_IsAFailure()
    {
        var (plugin, scene) = Setup(new TerrainModule());
        string file = Path.Combine(m_dir, "terrain.nosuchtype");

        AssertFailed(Call(plugin, "XmlRpcSaveHeightmapMethod",
            new Hashtable { ["region_name"] = scene.RegionInfo.RegionName, ["filename"] = file }), "not saved");
        Xunit.Assert.False(File.Exists(file));
    }

    [Xunit.Fact]
    public void SaveHeightmap_GoodFile_IsASuccessAndWritesIt()
    {
        var (plugin, scene) = Setup(new TerrainModule());
        string file = Path.Combine(m_dir, "terrain.r32");

        Hashtable reply = Call(plugin, "XmlRpcSaveHeightmapMethod",
            new Hashtable { ["region_name"] = scene.RegionInfo.RegionName, ["filename"] = file });

        Xunit.Assert.Equal(true, reply["success"]);
        Xunit.Assert.True(new FileInfo(file).Length > 0);
    }

    [Xunit.Fact]
    public void LoadOar_FileIsNotAnOar_IsAFailure()
    {
        var (plugin, scene) = Setup(new ArchiverModule(), new SerialiserModule(), new TerrainModule());
        string file = Path.Combine(m_dir, "not-an-oar.oar");
        File.WriteAllText(file, "this is not a gzipped tar archive");

        Hashtable reply = Call(plugin, "XmlRpcLoadOARMethod",
            new Hashtable { ["region_name"] = scene.RegionInfo.RegionName, ["filename"] = file });

        Xunit.Assert.Equal(false, reply["success"]);
        Xunit.Assert.Equal(false, reply["loaded"]);
    }

    [Xunit.Fact]
    public void SaveOar_GoodFile_IsASuccessWithoutWaitingFiveSeconds()
    {
        var (plugin, scene) = Setup(new ArchiverModule(), new SerialiserModule(), new TerrainModule());
        string file = Path.Combine(m_dir, "alpha.oar");

        Stopwatch watch = Stopwatch.StartNew();
        Hashtable reply = Call(plugin, "XmlRpcSaveOARMethod",
            new Hashtable { ["region_name"] = scene.RegionInfo.RegionName, ["filename"] = file });
        watch.Stop();

        Xunit.Assert.Equal(true, reply["saved"]);
        Xunit.Assert.True(File.Exists(file));
        Xunit.Assert.True(watch.Elapsed < TimeSpan.FromSeconds(4), $"the reply took {watch.Elapsed}");
    }

    [Xunit.Fact]
    public void ModifyRegion_ValueThatIsNotABoolean_IsAFailureAndChangesNothing()
    {
        var (plugin, scene) = Setup();
        scene.RegionInfo.EstateSettings.PublicAccess = true;

        AssertFailed(Call(plugin, "XmlRpcModifyRegionMethod", new Hashtable
        {
            ["region_name"] = scene.RegionInfo.RegionName,
            ["public"] = "false",
            ["enable_voice"] = "maybe",
        }), "enable_voice");
        Xunit.Assert.True(scene.RegionInfo.EstateSettings.PublicAccess);
    }

    [Xunit.Fact]
    public void AclAdd_NameThatIsOneWord_SaysTheFormItNeeds()
    {
        var (plugin, scene) = Setup();

        AssertFailed(Call(plugin, "XmlRpcAccessListAdd", new Hashtable
        {
            ["region_name"] = scene.RegionInfo.RegionName,
            ["users"] = new Hashtable { ["0"] = "Mononym" },
        }), "First Last");
    }

    [Xunit.Fact]
    public void AclAdd_UnknownUser_IsASuccessThatAddedNobody()
    {
        var (plugin, scene) = Setup();

        Hashtable reply = Call(plugin, "XmlRpcAccessListAdd", new Hashtable
        {
            ["region_name"] = scene.RegionInfo.RegionName,
            ["users"] = new Hashtable { ["0"] = "Nobody Here" },
        });

        Xunit.Assert.Equal(true, reply["success"]);
        Xunit.Assert.Equal(0, reply["added"]);
    }
}
