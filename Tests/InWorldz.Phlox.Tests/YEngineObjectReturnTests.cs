/* Copyright (c) 2026 PlaySim Grid
 *
 * This Source Code Form is subject to the terms of the Mozilla Public
 * License, v. 2.0. If a copy of the MPL was not distributed with this
 * file, You can obtain one at https://mozilla.org/MPL/2.0/.
 */

using OpenMetaverse;
using OpenSim.Region.CoreModules.Framework.InventoryAccess;
using OpenSim.Region.Framework.Scenes;
using OpenSim.Tests.Common;
using Xunit;

namespace InWorldz.Phlox.Tests;

[Collection("phlox-yengine")]
public class YEngineObjectReturnTests
{
    [Fact]
    public void BothEngines_ShareOneRegionReturnAllowance()
    {
        using var rig = new DataserverToPrimTests.Rig(cfg =>
            cfg.AddConfig("Modules").Set("InventoryAccessModule", "BasicInventoryAccessModule"), withYEngine: true);
        var h = rig.H;
        SceneHelpers.SetupSceneModules(h.Scene, h.Config, new BasicInventoryAccessModule());
        typeof(OpenSim.Framework.RegionInfo).GetField("m_objectCapacity",
            System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance).SetValue(h.Scene.RegionInfo, 1);
        UUID owner = h.Prim.OwnerID;
        UUID resident = UUID.Random();
        UserAccountHelpers.CreateUserWithInventory(h.Scene, "Return", "Resident", resident, "pw");
        var client = (TestClient)(h.Scene.GetScenePresence(owner) ?? SceneHelpers.AddScenePresence(h.Scene, owner)).ControllingClient;
        h.Scene.LandChannel = new StripLand(h.Scene, (256, owner));

        void Run(bool yEngine, string name, int expected)
        {
            var box = SceneHelpers.AddSceneObject(h.Scene, name, resident);
            string source = $$"""
                default {
                    state_entry() { llRequestPermissions(llGetOwner(), PERMISSION_RETURN_OBJECTS); }
                    run_time_permissions(integer p) { llSay(0, "{{name}}=" + (string)llReturnObjectsByID(["{{box.UUID}}"])); }
                }
                """;
            int previous = client.ScriptQuestions.Count;
            UUID item = yEngine ? SchedulerHarnessYEngine.Rez(h, h.Prim, source) : h.RezScript(source);
            Assert.True(rig.PumpUntil(() => client.ScriptQuestions.Count > previous));
            client.FireScriptAnswer(h.Prim.UUID, item, 0x10000);
            Assert.True(rig.PumpUntil(() => rig.Count($"{name}={expected}") == 1), string.Join(" | ", h.Said));
            if (expected < 0)
                Assert.NotNull(h.Scene.GetSceneObjectGroup(box.UUID));
        }

        Run(true, "first", 1);
        Run(false, "second", -5);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AnAnswerAfterAResetIsIgnored(bool byItself)
    {
        using var rig = new DataserverToPrimTests.Rig(withYEngine: true);
        var h = rig.H;
        var client = (TestClient)SceneHelpers.AddScenePresence(h.Scene, UUID.Random()).ControllingClient;
        UUID item = SchedulerHarnessYEngine.Rez(h, h.Prim, $$"""
            default {
                state_entry() { llSay(0, "entry"); }
                touch_start(integer n) { if (n) llResetScript(); llRequestPermissions("{{client.AgentId}}", PERMISSION_DEBIT); llSay(0, "asked"); }
                run_time_permissions(integer p) { llSay(0, "perms=" + (string)p); }
            }
            """);
        Assert.True(rig.PumpUntil(() => rig.Count("entry") == 1), string.Join(" | ", h.Said));
        var instance = h.YEngine;
        void Touch(int n) => instance.PostScriptEvent(item, new OpenSim.Region.ScriptEngine.Shared.EventParams("touch_start",
            new object[] { new OpenSim.Region.ScriptEngine.Shared.LSL_Types.LSLInteger(n) }, Array.Empty<OpenSim.Region.ScriptEngine.Shared.DetectParams>()));
        void Ask(int times)
        {
            Touch(0);
            Assert.True(rig.PumpUntil(() => client.ScriptQuestions.Count == times), string.Join(" | ", h.Said));
        }
        Ask(1);
        if (byItself) Touch(1);
        else instance.ResetScript(item);
        Assert.True(rig.PumpUntil(() => rig.Count("entry") == 2), string.Join(" | ", h.Said));

        client.FireScriptAnswer(h.Prim.UUID, item, 2);
        Assert.Equal(0, h.Prim.Inventory.GetInventoryItem(item).PermsMask);

        Ask(2);
        client.FireScriptAnswer(h.Prim.UUID, item, 2);
        Assert.True(rig.PumpUntil(() => rig.Count("perms=2") == 1), string.Join(" | ", h.Said));
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(false, false)]
    public void ScriptedReturn_HonorsGrantAndParcelBoundary(bool byId, bool grant)
    {
        using var rig = new DataserverToPrimTests.Rig(cfg =>
            cfg.AddConfig("Modules").Set("InventoryAccessModule", "BasicInventoryAccessModule"), withYEngine: true);
        var h = rig.H;
        SceneHelpers.SetupSceneModules(h.Scene, h.Config, new BasicInventoryAccessModule());
        UUID owner = h.Prim.OwnerID;
        UUID resident = UUID.Random();
        UserAccountHelpers.CreateUserWithInventory(h.Scene, "Parcel", "Owner", owner, "pw");
        UserAccountHelpers.CreateUserWithInventory(h.Scene, "Object", "Owner", resident, "pw");
        var client = (TestClient)(h.Scene.GetScenePresence(owner) ?? SceneHelpers.AddScenePresence(h.Scene, owner)).ControllingClient;
        h.Scene.LandChannel = new StripLand(h.Scene, (128, owner), (256, UUID.Random()));
        h.Prim.ParentGroup.UpdateGroupPosition(new Vector3(20, 20, 25));

        SceneObjectGroup Box(string name, float x)
        {
            var box = SceneHelpers.AddSceneObject(h.Scene, name, resident);
            box.UpdateGroupPosition(new Vector3(x, 20, 25));
            return box;
        }
        var selected = Box("selected box", 32);
        var neighbor = Box("neighbor's box", 160);
        string call = byId
            ? $"llReturnObjectsByID([\"{selected.UUID}\", \"{neighbor.UUID}\", \"{selected.UUID}\"])"
            : $"llReturnObjectsByOwner(\"{resident}\", OBJECT_RETURN_PARCEL)";
        string itemSource = $$"""
            default {
                state_entry() { llRequestPermissions(llGetOwner(), PERMISSION_RETURN_OBJECTS); }
                run_time_permissions(integer p) { llSay(0, "returned=" + (string){{call}}); }
            }
            """;
        UUID item = SchedulerHarnessYEngine.Rez(h, h.Prim, itemSource);
        Assert.True(rig.PumpUntil(() => client.ScriptQuestions.Count > 0), "The viewer received no permission request");
        client.FireScriptAnswer(h.Prim.UUID, item, grant ? 0x10000 : 0);
        string expected = grant ? "returned=1" : "returned=-4";
        Assert.True(rig.PumpUntil(() => rig.Count(expected) == 1), string.Join(" | ", h.Said));

        var folder = h.Scene.InventoryService.GetFolderForType(resident, FolderType.LostAndFound);
        string[] Returned() => h.Scene.InventoryService.GetFolderItems(resident, folder.ID).Select(i => i.Name).ToArray();
        if (grant)
        {
            Assert.True(rig.PumpUntil(() => Returned().Contains(selected.Name) && h.Scene.GetSceneObjectGroup(selected.UUID) == null));
            Assert.Single(Returned(), name => name == selected.Name);
        }
        else
        {
            Assert.NotNull(h.Scene.GetSceneObjectGroup(selected.UUID));
            Assert.DoesNotContain(selected.Name, Returned());
        }
        Assert.NotNull(h.Scene.GetSceneObjectGroup(neighbor.UUID));
        Assert.DoesNotContain(neighbor.Name, Returned());
    }
}
