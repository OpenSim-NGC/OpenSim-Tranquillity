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
using Xunit;

using OpenSim.Framework;
using OpenSim.Region.CoreModules.Scripting.ScriptModuleComms;
using OpenSim.Region.CoreModules.Avatar.Dialog;
using OpenSim.Region.CoreModules.World.Land;
using OpenSim.Region.Framework.Scenes;
using OpenSim.Region.Framework.Scenes.Serialization;
using OpenSim.Region.OptionalModules;
using OpenSim.Region.OptionalModules.Scripting.JsonStore;
using OpenSim.Tests.Common;
using PermissionMask = OpenSim.Framework.PermissionMask;

namespace OpenSim.Region.CoreModules.Scripting.JsonStore.Tests;

/// <summary>
/// JsonRezAtRoot of an item of several objects asks for the permission to rez where each of them will be, and a no-copy
/// item that is not rezzed stays in the rezzer.
/// </summary>
public class JsonStoreRezPermissionTests : OpenSimTestCase
{
    private static readonly UUID s_owner = TestHelpers.ParseTail(0x1);

    public JsonStoreRezPermissionTests()
    {
        // JsonRezAtRoot finishes on the work pool; run that inline. The assembly runs one test at a time.
        Util.FireAndForgetMethod = FireAndForgetMethod.RegressionTest;
    }

    public override void Dispose()
    {
        Util.FireAndForgetMethod = Util.DefaultFireAndForgetMethod;
        base.Dispose();
    }

    private static (Scene, SceneObjectGroup, Func<float, Exception>) Build(AssetBase asset)
    {
        IConfigSource config = new IniConfigSource();
        config.AddConfig("JsonStore").Set("Enabled", "true");
        JsonStoreScriptModule module = new();
        Scene scene = new SceneHelpers().SetupScene();
        SceneHelpers.SetupSceneModules(scene, config, new MockScriptEngine(), new ScriptModuleCommsModule(), new JsonStoreModule(), module);
        scene.Permissions.OnBypassPermissions += () => false;
        scene.Permissions.OnRezObject += (_, _, pos) => pos.X < 130;

        SceneObjectGroup rezzer = SceneHelpers.AddSceneObject(scene, 1, s_owner, "rezzer-", 0x100);
        UUID script = TaskInventoryHelpers.AddScript(scene.AssetService, rezzer.RootPart).ItemID;
        scene.AssetService.Store(asset);
        rezzer.RootPart.Inventory.AddInventoryItem(new TaskInventoryItem
        {
            Name = "item", AssetID = asset.FullID, ItemID = UUID.Random(), OwnerID = s_owner,
            Type = (int)AssetType.Object, InvType = (int)InventoryType.Object,
            CurrentPermissions = (uint)(PermissionMask.All & ~PermissionMask.Copy)
        }, true);

        // A refusal is an exception, which reaches the test because the work pool runs inline
        return (scene, rezzer, x => Record.Exception(() =>
            module.JsonRezAtRoot(rezzer.UUID, script, "item", new Vector3(x, 128, 21), Vector3.Zero, Quaternion.Identity, "{}")));
    }

    [Theory, InlineData(120, 2), InlineData(128, 0)]
    public void EveryObjectNeedsThePermissionWhereItWillBe(float x, int expected)
    {
        TestHelpers.InMethod();

        // The second object is 4 m east of the first
        SceneObjectGroup one = SceneHelpers.CreateSceneObject(1, s_owner, "one", 0x600), two = SceneHelpers.CreateSceneObject(1, s_owner, "two", 0x650);
        one.AbsolutePosition = new Vector3(50, 50, 30);
        two.AbsolutePosition = new Vector3(54, 50, 30);
        (Scene scene, SceneObjectGroup rezzer, Func<float, Exception> rez) = Build(AssetHelpers.CreateAsset(UUID.Random(), new CoalescedSceneObjects(s_owner, one, two)));

        Exception refusal = rez(x);
        Assert.True(expected == 0 == refusal is not null, refusal?.ToString());

        Assert.Equal(expected, scene.GetSceneObjectGroups().Count(g => g.RezzerID == rezzer.RootPart.UUID));
        Assert.Equal(expected == 0, rezzer.RootPart.Inventory.GetInventoryItem("item") is not null);
    }

    [Theory, InlineData(false), InlineData(true)]
    public void AnItemThatCannotBeRead_StaysInTheRezzer(bool withAnObject)
    {
        TestHelpers.InMethod();
        // The object has no position in the item
        string inside = withAnObject ? SceneObjectSerializer.ToOriginalXmlFormat(SceneHelpers.CreateSceneObject(1, s_owner, "one", 0x600)) : "";
        (Scene scene, SceneObjectGroup rezzer, Func<float, Exception> rez) = Build(AssetHelpers.CreateAsset(UUID.Random(), AssetType.Object,
            Utils.StringToBytes("<CoalescedObject x=\"0\" y=\"0\" z=\"0\">" + inside + "</CoalescedObject>"), s_owner));

        Assert.NotNull(rez(120));
        Assert.Null(scene.RezObject(rezzer.RootPart, rezzer.RootPart.Inventory.GetInventoryItem("item"), new Vector3(120, 128, 21),
            Quaternion.Identity, Vector3.Zero, 0, true));
        Assert.NotNull(rezzer.RootPart.Inventory.GetInventoryItem("item"));
    }

    // A linkset rezzed at the border can have its root outside, where the permissions decide
    [Fact]
    public void ThePrimLimits_HaveNothingToCountOutsideTheRegion()
    {
        TestHelpers.InMethod();
        IConfigSource config = new IniConfigSource();
        config.AddConfig("Permissions").Set("permissionmodules", "PrimLimitsModule");
        LandManagementModule land = new();
        Scene scene = new SceneHelpers().SetupScene();
        SceneHelpers.SetupSceneModules(scene, config, land, new DialogModule(), new PrimLimitsModule(), new PrimCountModule());
        land.EventManagerOnNoLandDataFromStorage();

        Assert.True(scene.Permissions.CanRezObject(1, s_owner, new Vector3(128, 128, 20)));
        Assert.False(scene.Permissions.CanRezObject(1000000, s_owner, new Vector3(128, 128, 20)));
        Assert.True(scene.Permissions.CanRezObject(1, s_owner, new Vector3(-5, 128, 20)));
    }
}
