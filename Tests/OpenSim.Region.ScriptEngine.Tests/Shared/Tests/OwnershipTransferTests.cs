/* Copyright (c) 2026 PlaySim Grid
 *
 * This Source Code Form is subject to the terms of the Mozilla Public
 * License, v. 2.0. If a copy of the MPL was not distributed with this
 * file, You can obtain one at https://mozilla.org/MPL/2.0/.
 */

using System.Reflection;
using Nini.Config;
using OpenMetaverse;
using OpenSim.Framework;
using OpenSim.Region.CoreModules.Framework.InventoryAccess;
using OpenSim.Region.Framework.Scenes;
using OpenSim.Region.ScriptEngine.Shared.Api;
using OpenSim.Region.ScriptEngine.Shared.ScriptBase;
using OpenSim.Services.Interfaces;
using OpenSim.Tests.Common;
using Xunit;

namespace OpenSim.Region.ScriptEngine.Shared.Tests;

public class OwnershipTransferTests
{
    public class RefusingStore : DispatchProxy
    {
        public object Backend = null!;
        public string Method = "";
        public object Failure = null!;
        public int Refusals;

        protected override object? Invoke(MethodInfo? method, object?[]? args)
        {
            if (method!.Name != Method) return method.Invoke(Backend, args);
            Refusals++;
            return Failure;
        }

        public static RefusingStore Install<T>(Scene scene, T backend, string field, string method, object failure) where T : class
        {
            T service = Create<T, RefusingStore>();
            var proxy = (RefusingStore)(object)service;
            proxy.Backend = backend;
            proxy.Method = method;
            proxy.Failure = failure;
            typeof(Scene).GetField(field, BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(scene, service);
            return proxy;
        }
    }

    [Theory]
    [InlineData(0, true, 0, "")]
    [InlineData(2, true, 0, "")]
    [InlineData(4, true, 0, "")]
    [InlineData(2, false, -6, "")]
    [InlineData(6, true, -1, "")]
    [InlineData(2, true, -6, "item")]
    [InlineData(2, true, -6, "asset")]
    public void Transfer_UpdatesOnlyTheExpectedOwnerAndInventory(int flags, bool hasInventory, int expected, string refuse)
    {
        var scene = new SceneHelpers().SetupScene();
        var config = new IniConfigSource();
        config.AddConfig("XEngine").Set("Enabled", true);
        config.AddConfig("Modules").Set("InventoryAccessModule", "BasicInventoryAccessModule");
        SceneHelpers.SetupSceneModules(scene, config, new BasicInventoryAccessModule());
        UUID owner = UUID.Random(), recipient = UUID.Random();
        if (hasInventory)
            UserAccountHelpers.CreateUserWithInventory(scene, "Transfer", "Recipient", recipient, "pw");
        SceneHelpers.AddScenePresence(scene, recipient);
        var group = SceneHelpers.AddSceneObject(scene, "parcel box", owner);
        var engine = new MockScriptEngine();
        engine.Initialise(config);
        engine.AddRegion(scene);
        var api = new LSL_Api();
        api.Initialize(engine, group.RootPart, new TaskInventoryItem());
        var script = new ScriptBaseClass();
        script.ApiTypeLSL(api);

        RefusingStore? store = refuse switch
        {
            "item" => RefusingStore.Install(scene, scene.InventoryService, "m_InventoryService", nameof(IInventoryService.AddItem), false),
            "asset" => RefusingStore.Install(scene, scene.AssetService, "m_AssetService", nameof(IAssetService.Store), UUID.ZeroString),
            _ => null
        };
        var result = script.llTransferOwnership(recipient.ToString(), flags, new LSL_Types.list());
        Assert.Equal(expected, result.value);
        if (store != null) Assert.True(store.Refusals > 0);
        Assert.Equal(expected == 0 && flags == 2, scene.GetSceneObjectGroup(group.UUID) == null);
        Assert.Equal(expected == 0 && flags == 0 ? recipient : owner, group.OwnerID);
        if (hasInventory)
        {
            var folder = scene.InventoryService.GetFolderForType(recipient, FolderType.Object);
            var items = scene.InventoryService.GetFolderItems(recipient, folder.ID);
            if (expected == 0 && flags != 0)
            {
                var item = Assert.Single(items, item => item.Name == group.Name);
                Assert.Equal(recipient, item.Owner);
                Assert.NotNull(scene.AssetService.Get(item.AssetID.ToString()));
            }
            else
                Assert.DoesNotContain(items, item => item.Name == group.Name);
        }
    }
}
