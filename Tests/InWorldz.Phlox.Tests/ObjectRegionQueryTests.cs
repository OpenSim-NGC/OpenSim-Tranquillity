/* Copyright (c) 2026 Legion Builds
 *
 * This Source Code Form is subject to the terms of the Mozilla Public
 * License, v. 2.0. If a copy of the MPL was not distributed with this
 * file, You can obtain one at https://mozilla.org/MPL/2.0/.
 */

using System;
using System.Linq;
using System.Reflection;
using InWorldz.Phlox.VM;
using OpenMetaverse;
using OpenSim.Framework;
using OpenSim.Region.Framework.Scenes;
using OpenSim.Region.PhysicsModules.SharedBase;
using OpenSim.Tests.Common;
using Xunit;

namespace InWorldz.Phlox.Tests;

/// <summary>
/// Object and region queries. Script memory from the VM's MemInfo (Halcyon EngineInterface.GetFreeMemory /
/// GetUsedMemory); llGetScriptState from the engine (Halcyon EngineInterface.GetScriptState). llGetObjectDetails' script
/// totals (Halcyon GetPartScriptTotal), the seven flags SL lists past OBJECT_TEMP_ON_REZ, OBJECT_UNKNOWN_DETAIL (-1) for
/// an unknown flag (SL wiki llGetObjectDetails), a seated avatar's OBJECT_ROOT and the part's costs (YEngine).
/// llRequestSimulatorData's SL values for an unknown region; llGetEnv's keys; llGetAgentList's NULL_KEY for an agent
/// in god mode (SL wiki llGetAgentList); iwGetAgentList's details and box (Halcyon :14360-14454). llDie in an
/// attachment and after llDie; rez errors; iwRezPrim; iwLinkStandTarget saving.
/// </summary>
// No test reaches a network service. No process-wide state: the class runs in parallel.
public class ObjectRegionQueryTests
{
    private const int OBJECT_RUNNING_SCRIPT_COUNT = 9, OBJECT_TOTAL_SCRIPT_COUNT = 10, OBJECT_SCRIPT_MEMORY = 11,
        OBJECT_SCRIPT_TIME = 12, OBJECT_STREAMING_COST = 15, OBJECT_PHYSICS_COST = 16, OBJECT_CHARACTER_TIME = 17,
        OBJECT_ROOT = 18, OBJECT_PATHFINDING_TYPE = 20, OBJECT_RENDER_WEIGHT = 24, OBJECT_HOVER_HEIGHT = 25,
        OBJECT_BODY_SHAPE_TYPE = 26, OBJECT_LAST_OWNER_ID = 27, OBJECT_CLICK_ACTION = 28,
        IW_OBJECT_SCRIPT_MEMORY_USED = 10001, OBJECT_NAME = 1, OBJECT_POS = 3;
    private const int AGENT_LIST_REGION = 4;

    // ---------------------------------------------------------------- memory, script state

    [Fact]
    public void MemoryComesFromTheVm()
    {
        using var r = new ApiCallRig(source: "list big; default { state_entry() { integer i; for (i = 0; i < 200; ++i) big += [\"0123456789\"]; } }");
        int used = r.State.MemInfo.MemoryUsed;
        Assert.True(used > 0);
        Assert.Equal(used, r.Api.llGetUsedMemory());
        Assert.Equal(MemoryInfo.MAX_MEMORY - used, r.Api.llGetFreeMemory());
    }

    [Fact]
    public void ScriptStateFollowsLlSetScriptState()
    {
        using var r = new ApiCallRig();
        UUID other = r.H.RezScript("default { state_entry() { } }");
        string name = r.H.Prim.Inventory.GetInventoryItem(other).Name;
        Assert.True(r.H.PumpUntil(() => r.H.RunStateOf(other) == "Waiting", TestWait.Default));
        Assert.Equal(1, r.Api.llGetScriptState(name));

        r.Api.llSetScriptState(name, 0);
        Assert.True(r.H.PumpUntil(() => !r.H.Engine.GetScriptState(other), TestWait.Default));
        Assert.Equal(0, r.Api.llGetScriptState(name));
        Assert.False(r.H.Prim.Inventory.GetInventoryItem(other).ScriptRunning);   // the Running flag is saved too
    }

    // ---------------------------------------------------------------- llGetObjectDetails

    [Fact]
    public void ScriptTotalsCountRunningScriptsAndMemory()
    {
        using var r = new ApiCallRig();
        UUID stopped = r.H.RezScript("default { state_entry() { } }");
        Assert.True(r.H.PumpUntil(() => r.H.RunStateOf(stopped) == "Waiting", TestWait.Default));
        r.Api.llSetScriptState(r.H.Prim.Inventory.GetInventoryItem(stopped).Name, 0);
        Assert.True(r.H.PumpUntil(() => !r.H.Engine.GetScriptState(stopped), TestWait.Default));

        var d = r.Api.llGetObjectDetails(r.H.Prim.UUID.ToString(), ApiCallRig.L(OBJECT_RUNNING_SCRIPT_COUNT,
            OBJECT_TOTAL_SCRIPT_COUNT, OBJECT_SCRIPT_MEMORY, IW_OBJECT_SCRIPT_MEMORY_USED, OBJECT_SCRIPT_TIME));
        Assert.Equal(1, d.Data[0]);
        Assert.Equal(2, d.Data[1]);
        Assert.Equal(2 * MemoryInfo.MAX_MEMORY, d.Data[2]);
        Assert.True((int)d.Data[3] > 0);
        Assert.IsType<float>(d.Data[4]);
    }

    [Fact]
    public void AnAvatarsScriptTotalsAreItsAttachments()
    {
        using var r = new ApiCallRig();
        ScenePresence sp = r.AddAvatar();
        SceneObjectGroup g = r.H.Prim.ParentGroup;
        g.AttachedAvatar = sp.UUID;
        g.IsAttachment = true;
        sp.AddAttachment(g);
        var d = r.Api.llGetObjectDetails(sp.UUID.ToString(), ApiCallRig.L(OBJECT_RUNNING_SCRIPT_COUNT, OBJECT_TOTAL_SCRIPT_COUNT));
        Assert.Equal(1, d.Data[0]);
        Assert.Equal(1, d.Data[1]);
    }

    [Fact]
    public void TheSevenLaterFlagsAndAnUnknownOneOnAnObject()
    {
        using var r = new ApiCallRig();
        UUID last = UUID.Random();
        r.H.Prim.ParentGroup.LastOwnerID = last;
        r.H.Prim.ClickAction = 3;
        var d = r.Api.llGetObjectDetails(r.H.Prim.UUID.ToString(), ApiCallRig.L(OBJECT_CHARACTER_TIME,
            OBJECT_PATHFINDING_TYPE, OBJECT_RENDER_WEIGHT, OBJECT_HOVER_HEIGHT, OBJECT_BODY_SHAPE_TYPE,
            OBJECT_LAST_OWNER_ID, OBJECT_CLICK_ACTION, 9999));
        Assert.Equal(new object[] { 0f, 0, 0, 0f, -1f, last.ToString(), 3, -1 }, d.Data);
    }

    [Fact]
    public void TheSevenLaterFlagsAndAnUnknownOneOnAnAvatar()
    {
        using var r = new ApiCallRig();
        ScenePresence sp = r.AddAvatar();
        var d = r.Api.llGetObjectDetails(sp.UUID.ToString(), ApiCallRig.L(OBJECT_CHARACTER_TIME,
            OBJECT_PATHFINDING_TYPE, OBJECT_RENDER_WEIGHT, OBJECT_HOVER_HEIGHT, OBJECT_LAST_OWNER_ID,
            OBJECT_CLICK_ACTION, 9999));
        Assert.Equal(new object[] { 0f, 1, -1, 0f, UUID.Zero.ToString(), 0, -1 }, d.Data);
        Assert.IsType<float>(r.Api.llGetObjectDetails(sp.UUID.ToString(), ApiCallRig.L(OBJECT_BODY_SHAPE_TYPE)).Data[0]);
    }

    private const int OBJECT_OMEGA = 29, OBJECT_PRIM_COUNT = 30, OBJECT_TOTAL_INVENTORY_COUNT = 31, OBJECT_REZZER_KEY = 32,
        OBJECT_GROUP_TAG = 33, OBJECT_TEMP_ATTACHED = 34, OBJECT_ATTACHED_SLOTS_AVAILABLE = 35, OBJECT_CREATION_TIME = 36,
        OBJECT_SELECT_COUNT = 37, OBJECT_SIT_COUNT = 38, OBJECT_ANIMATED_COUNT = 39, OBJECT_ANIMATED_SLOTS_AVAILABLE = 40,
        OBJECT_ACCOUNT_LEVEL = 41, OBJECT_MATERIAL = 42, OBJECT_MASS = 43, OBJECT_TEXT = 44, OBJECT_REZ_TIME = 45,
        OBJECT_LINK_NUMBER = 46, OBJECT_SCALE = 47, OBJECT_TEXT_COLOR = 48, OBJECT_TEXT_ALPHA = 49, OBJECT_LOCKED = 55,
        OBJECT_VOLUME_DETECT = 56;

    private static object Detail(ApiCallRig r, UUID id, int which)
        => Assert.Single(r.Api.llGetObjectDetails(id.ToString(), ApiCallRig.L(which)).Data);

    private static SceneObjectGroup Wear(ApiCallRig r, ScenePresence sp, int prims, UUID fromItem)
    {
        SceneObjectGroup worn = SceneHelpers.AddSceneObject(r.H.Scene, prims, sp.UUID, "worn", 0x50 + 8 * sp.GetAttachmentsCount());
        worn.AttachedAvatar = sp.UUID;
        worn.IsAttachment = true;
        worn.FromItemID = fromItem;
        sp.AddAttachment(worn);
        return worn;
    }

    private sealed class Weighted(float mass) : NullPhysicsActor
    {
        public override float Mass => mass;
    }

    private static void Sit(ScenePresence sp, SceneObjectPart seat)
    {
        sp.ParentPart = seat;
        sp.ParentID = seat.LocalId;
    }

    /// <summary>A child prim answers for itself where the detail is a prim's, and for its object where it is the object's.</summary>
    [Fact]
    public void TheNewerDetailsOfAChildPrim()
    {
        using var r = new ApiCallRig();
        SceneObjectGroup g = SceneHelpers.AddSceneObject(r.H.Scene, 3, UUID.Random(), "thing", 0x70);
        SceneObjectPart child = g.GetLinkNumPart(2);
        UUID rezzer = UUID.Random();
        g.RezzerID = rezzer;
        g.RootPart.CreationDate = 1_700_000_000;
        g.RootPart.Rezzed = new DateTime(2026, 12, 29, 1, 2, 3, DateTimeKind.Utc).AddTicks(1_234_560);
        child.Rezzed = DateTime.UnixEpoch;
        child.AngularVelocity = new Vector3(0f, 0f, 2f);
        child.Material = 3;
        child.Scale = new Vector3(1f, 2f, 3f);
        child.SetText("hello", new Vector3(1f, 0f, 0.2f), 0.4f);
        TaskInventoryHelpers.AddNotecard(r.H.Scene.AssetService, g.RootPart, "one", UUID.Random(), UUID.Random(), "1");
        TaskInventoryHelpers.AddNotecard(r.H.Scene.AssetService, child, "two", UUID.Random(), UUID.Random(), "2");

        var d = r.Api.llGetObjectDetails(child.UUID.ToString(), ApiCallRig.L(OBJECT_OMEGA, OBJECT_PRIM_COUNT,
            OBJECT_TOTAL_INVENTORY_COUNT, OBJECT_REZZER_KEY, OBJECT_GROUP_TAG, OBJECT_TEMP_ATTACHED,
            OBJECT_ATTACHED_SLOTS_AVAILABLE, OBJECT_CREATION_TIME, OBJECT_SELECT_COUNT, OBJECT_SIT_COUNT,
            OBJECT_ANIMATED_COUNT, OBJECT_ANIMATED_SLOTS_AVAILABLE, OBJECT_ACCOUNT_LEVEL, OBJECT_MATERIAL, OBJECT_TEXT,
            OBJECT_REZ_TIME, OBJECT_LINK_NUMBER, OBJECT_SCALE, OBJECT_LOCKED, OBJECT_VOLUME_DETECT));
        Assert.Equal(new object[] { new Vector3(0f, 0f, 2f), 3, 2, rezzer.ToString(), "", 0, 0, "2023-11-14T22:13:20Z", 0, 0,
            0, 0, -1, 3, "hello", "2026-12-29T01:02:03.123456Z", 2, new Vector3(1f, 2f, 3f), 0, 0 }, d.Data);

        var color = Assert.IsType<Vector3>(Detail(r, child.UUID, OBJECT_TEXT_COLOR));
        Assert.True(color.ApproxEquals(new Vector3(1f, 0f, 0.2f), 0.01f), color.ToString());
        Assert.Equal(0.4f, Assert.IsType<float>(Detail(r, child.UUID, OBJECT_TEXT_ALPHA)), 2);
    }

    [Fact]
    public void AnObjectsMassIsTheLinksetsInKilograms()
    {
        using var r = new ApiCallRig();
        SceneObjectGroup g = SceneHelpers.AddSceneObject(r.H.Scene, 2, UUID.Random(), "thing", 0x70);
        g.RootPart.PhysActor = new Weighted(1.25f);
        g.GetLinkNumPart(2).PhysActor = new Weighted(2.5f);
        Assert.Equal(375f, Detail(r, g.UUID, OBJECT_MASS));
        Assert.Equal(375f, Detail(r, g.GetLinkNumPart(2).UUID, OBJECT_MASS));
    }

    [Fact]
    public void ObjectStatesThatChange()
    {
        using var r = new ApiCallRig();
        SceneObjectGroup g = SceneHelpers.AddSceneObject(r.H.Scene, 2, UUID.Random(), "thing", 0x70);
        int[] flags = { OBJECT_SELECT_COUNT, OBJECT_SIT_COUNT, OBJECT_ANIMATED_COUNT, OBJECT_LOCKED, OBJECT_VOLUME_DETECT };
        Assert.All(flags, f => Assert.Equal(0, Detail(r, g.UUID, f)));

        g.IsSelected = true;
        var seatOn = typeof(SceneObjectPart).GetMethod("AddSittingAvatar", BindingFlags.NonPublic | BindingFlags.Instance)!;
        foreach (SceneObjectPart prim in g.Parts)
            Assert.True((bool)seatOn.Invoke(prim, new object[] { r.AddAvatar() })!);
        SetAnimatedMesh(g, true);
        g.RootPart.OwnerMask &= ~(uint)OpenSim.Framework.PermissionMask.Move;
        g.InvalidateEffectivePerms();
        g.RootPart.VolumeDetectActive = true;
        Assert.Equal(new object[] { 1, 2, 1, 1, 1 }, flags.Select(f => Detail(r, g.UUID, f)));

        SetAnimatedMesh(g, false);   // a mesh with "Animated Mesh" taken off again
        Assert.Equal(0, Detail(r, g.UUID, OBJECT_ANIMATED_COUNT));
    }

    private static void SetAnimatedMesh(SceneObjectGroup g, bool on)
    {
        g.RootPart.Shape.SculptType = (byte)SculptType.Mesh;
        g.RootPart.Shape.AnimeshEnabled = on;
    }

    /// <summary>SL: an attachment's mass is its avatar's, or that of what the avatar sits on.</summary>
    [Fact]
    public void TheNewerDetailsOfAnAttachment()
    {
        using var r = new ApiCallRig();
        ScenePresence sp = r.AddAvatar();
        SceneObjectGroup kept = Wear(r, sp, 1, UUID.Random()), temp = Wear(r, sp, 1, UUID.Zero);
        Assert.Equal(0, Detail(r, kept.UUID, OBJECT_TEMP_ATTACHED));
        Assert.Equal(1, Detail(r, temp.UUID, OBJECT_TEMP_ATTACHED));

        // The attachments module keeps the time of wearing it as a local time
        var worn = new DateTime(2026, 12, 29, 1, 2, 3, DateTimeKind.Utc);
        kept.RootPart.Rezzed = worn.ToLocalTime();
        Assert.Equal("2026-12-29T01:02:03.000000Z", Detail(r, kept.UUID, OBJECT_REZ_TIME));

        kept.RootPart.PhysActor = new Weighted(1f);
        ApiCallRig.SetPrivate(sp, "PhysicsActor", new Weighted(70f));
        Assert.Equal(7000f, Detail(r, kept.UUID, OBJECT_MASS));
        SceneObjectGroup seat = SceneHelpers.AddSceneObject(r.H.Scene, 2, UUID.Random(), "seat", 0x30);
        seat.RootPart.PhysActor = new Weighted(3f);
        Sit(sp, seat.GetLinkNumPart(2));
        Assert.Equal(300f, Detail(r, kept.UUID, OBJECT_MASS));
    }

    [Fact]
    public void TheNewerDetailsOfAnAvatar()
    {
        using var r = new ApiCallRig();
        ScenePresence sp = r.AddAvatar();
        sp.Grouptitle = "Officer";
        ApiCallRig.SetPrivate(sp, "PhysicsActor", new Weighted(70f));
        SceneObjectGroup worn = Wear(r, sp, 2, UUID.Random());
        SetAnimatedMesh(Wear(r, sp, 1, UUID.Random()), true);
        TaskInventoryHelpers.AddNotecard(r.H.Scene.AssetService, worn.GetLinkNumPart(2), "one", UUID.Random(), UUID.Random(), "1");

        var d = r.Api.llGetObjectDetails(sp.UUID.ToString(), ApiCallRig.L(OBJECT_OMEGA, OBJECT_PRIM_COUNT,
            OBJECT_TOTAL_INVENTORY_COUNT, OBJECT_REZZER_KEY, OBJECT_GROUP_TAG, OBJECT_TEMP_ATTACHED,
            OBJECT_ATTACHED_SLOTS_AVAILABLE, OBJECT_CREATION_TIME, OBJECT_SELECT_COUNT, OBJECT_SIT_COUNT,
            OBJECT_ANIMATED_COUNT, OBJECT_ANIMATED_SLOTS_AVAILABLE, OBJECT_ACCOUNT_LEVEL, OBJECT_MATERIAL, OBJECT_MASS,
            OBJECT_TEXT, OBJECT_REZ_TIME, OBJECT_LINK_NUMBER, OBJECT_SCALE, OBJECT_TEXT_COLOR, OBJECT_TEXT_ALPHA,
            OBJECT_LOCKED, OBJECT_VOLUME_DETECT));
        Assert.Equal(new object[] { Vector3.Zero, 3, 1, sp.UUID.ToString(), "Officer", 0, Constants.MaxAgentAttachments - 2,
            "", 0, 0, 1, 1, 1, (int)Material.Flesh, 7000f, "", "", 0, sp.Appearance.AvatarBoxSize, Vector3.Zero, 1f,
            0, 0 }, d.Data);
    }

    [Fact]
    public void AnAvatarsAnimatedAttachmentsUseTheSlots()
    {
        using var r = new ApiCallRig();
        ScenePresence sp = r.AddAvatar();
        for (int worn = 0; worn <= 3; worn++)
        {
            Assert.Equal(worn, Detail(r, sp.UUID, OBJECT_ANIMATED_COUNT));
            Assert.Equal(Math.Max(0, 2 - worn), Detail(r, sp.UUID, OBJECT_ANIMATED_SLOTS_AVAILABLE));
            SetAnimatedMesh(Wear(r, sp, 1, UUID.Random()), true);
        }
    }

    /// <summary>Another thread may delete an object while its details are read.</summary>
    [Fact]
    public void AnObjectThatIsBeingDeletedIsStillAnswered()
    {
        using var r = new ApiCallRig();
        SceneObjectGroup grp = SceneHelpers.AddSceneObject(r.H.Scene, 2, UUID.Random(), "going", 0x40);
        TaskInventoryHelpers.AddNotecard(r.H.Scene.AssetService, grp.RootPart, "one", UUID.Random(), UUID.Random(), "1");
        grp.GetLinkNumPart(2).Dispose();
        Assert.Equal(1, Detail(r, grp.UUID, OBJECT_TOTAL_INVENTORY_COUNT));
    }

    /// <summary>SL: for an agent sitting on an object, the rezzer key of the object's root prim.</summary>
    [Fact]
    public void ASeatedAvatarsRezzerIsTheSeats()
    {
        using var r = new ApiCallRig();
        ScenePresence sp = r.AddAvatar();
        SceneObjectGroup seat = SceneHelpers.AddSceneObject(r.H.Scene, 2, UUID.Random(), "seat", 0x30);
        seat.RezzerID = UUID.Random();
        Sit(sp, seat.GetLinkNumPart(2));
        Assert.Equal(seat.RezzerID.ToString(), Detail(r, sp.UUID, OBJECT_REZZER_KEY));
    }

    [Fact]
    public void ASeatedAvatarsRootIsTheSeat()
    {
        using var r = new ApiCallRig();
        ScenePresence sp = r.AddAvatar();
        SceneObjectGroup seat = SceneHelpers.AddSceneObject(r.H.Scene, 2, UUID.Random(), "seat", 0x30);
        sp.ParentPart = seat.Parts.First(p => p != seat.RootPart);
        sp.ParentID = sp.ParentPart.LocalId;
        var d = r.Api.llGetObjectDetails(sp.UUID.ToString(), ApiCallRig.L(OBJECT_ROOT));
        Assert.Equal(seat.RootPart.UUID.ToString(), d.Data[0]);
    }

    [Fact]
    public void CostsAreThePartsCosts()
    {
        using var r = new ApiCallRig();
        var d = r.Api.llGetObjectDetails(r.H.Prim.UUID.ToString(), ApiCallRig.L(OBJECT_STREAMING_COST, OBJECT_PHYSICS_COST));
        Assert.Equal(r.H.Prim.StreamingCost, d.Data[0]);
        Assert.Equal(r.H.Prim.PhysicsCost, d.Data[1]);
        Assert.NotEqual(0f, (float)d.Data[0] + (float)d.Data[1]);
    }

    // ---------------------------------------------------------------- llRequestSimulatorData, llGetEnv

    [Theory]
    [InlineData("DATA_SIM_STATUS", "unknown")]
    [InlineData("DATA_SIM_RATING", "UNKNOWN")]
    public void AnUnknownRegionAnswersSlsValues(string code, string expected)
    {
        using var h = new SchedulerHarness();
        h.RezScript("default { state_entry() { llRequestSimulatorData(\"No Such Region\", " + code + "); }"
            + " dataserver(key q, string d) { llSay(0, \"sim=\" + d); } }");
        Assert.True(h.PumpUntil(() => h.Said.Any(s => s.StartsWith("sim=")), TestWait.Default));
        Assert.Contains("sim=" + expected, h.Said);
    }

    [Fact]
    public void GetEnvKeysAreCaseInsensitiveAndReal()
    {
        using var r = new ApiCallRig();
        Scene s = r.H.Scene;
        int started = r.Api.llGetUnixTime() - 600;
        typeof(Scene).GetField("m_unixStartTime", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!
            .SetValue(s, started);
        Assert.Equal(started.ToString(), r.Api.llGetEnv("REGION_START_TIME"));
        Assert.Equal(started.ToString(), r.Api.llGetEnv("region_start_time"));
        Assert.Equal(s.Frame.ToString(), r.Api.llGetEnv("frame_number"));   // the test scene runs no frames
        Assert.Equal("Phlox", r.Api.llGetEnv("script_engine"));
        Assert.Equal(s.RegionInfo.RegionSizeX.ToString(), r.Api.llGetEnv("region_size_x"));
        Assert.Equal(s.RegionInfo.RegionSizeY.ToString(), r.Api.llGetEnv("region_size_y"));
        Assert.Equal("", r.Api.llGetEnv("inworldz"));
        Assert.Equal("", r.Api.llGetEnv("halcyon"));
        Assert.Equal("20", r.Api.llGetEnv("chat_range"));
        Assert.InRange(int.Parse(r.Api.llGetEnv("region_up_time")), 598, 700);
    }

    // ---------------------------------------------------------------- agent lists

    [Fact]
    public void AnAgentInGodModeIsANullKeyInLlGetAgentList()
    {
        using var r = new ApiCallRig();
        ScenePresence god = r.AddAvatar();
        ScenePresence plain = r.AddAvatar();
        god.IsViewerUIGod = true;
        var list = r.Api.llGetAgentList(AGENT_LIST_REGION, ApiCallRig.L()).Data.Select(o => o.ToString()).ToList();
        Assert.Equal(2, list.Count);
        Assert.Contains(UUID.Zero.ToString(), list);
        Assert.Contains(plain.UUID.ToString(), list);
        Assert.DoesNotContain(god.UUID.ToString(), list);
        // iwGetAgentList keeps hiding gods.
        var iw = r.Api.iwGetAgentList(AGENT_LIST_REGION, Vector3.Zero, Vector3.Zero, ApiCallRig.L()).Data.Select(o => o.ToString()).ToList();
        Assert.Equal(new[] { plain.UUID.ToString() }, iw);
    }

    [Fact]
    public void IwGetAgentListReturnsTheRequestedDetails()
    {
        using var r = new ApiCallRig();
        ScenePresence sp = r.AddAvatar();
        var d = r.Api.iwGetAgentList(AGENT_LIST_REGION, Vector3.Zero, Vector3.Zero, ApiCallRig.L(OBJECT_NAME, OBJECT_POS));
        Assert.Equal(2, d.Length);
        Assert.Equal(sp.Name, d.Data[0]);
        Assert.Equal(sp.AbsolutePosition, d.Data[1]);
    }

    [Fact]
    public void IwGetAgentListBoxNeedsBothCornersTakesEitherOrderAndWildcardsAZeroAxis()
    {
        using var r = new ApiCallRig();
        ScenePresence sp = r.AddAvatar();
        sp.AbsolutePosition = new Vector3(100, 100, 30);
        string id = sp.UUID.ToString();
        int Count(Vector3 a, Vector3 b) => r.Api.iwGetAgentList(AGENT_LIST_REGION, a, b, ApiCallRig.L()).Data.Count(o => o.ToString() == id);

        Assert.Equal(1, Count(Vector3.Zero, new Vector3(50, 50, 50)));                     // one corner zero: no box
        Assert.Equal(1, Count(new Vector3(120, 120, 40), new Vector3(90, 90, 20)));        // corners swapped
        Assert.Equal(1, Count(new Vector3(90, 90, 0), new Vector3(120, 120, 0)));          // z 0/0: any height
        Assert.Equal(0, Count(new Vector3(1, 1, 1), new Vector3(50, 50, 50)));
    }

    // ---------------------------------------------------------------- llDie

    [Fact]
    public void LlDieInAnAttachmentDoesNothing()
    {
        using var h = new SchedulerHarness();
        SceneObjectGroup g = h.Prim.ParentGroup;
        g.IsAttachment = true;
        g.AttachedAvatar = UUID.Random();
        h.RezScript("default { state_entry() { llDie(); llSay(0, \"still here\"); } }");
        Assert.True(h.PumpUntil(() => h.Said.Contains("still here"), TestWait.Default));
        Assert.False(g.IsDeleted);
    }

    [Fact]
    public void NothingRunsAfterLlDie()
    {
        using var h = new SchedulerHarness();
        UUID item = h.RezScript("default { state_entry() { llSay(0, \"before\"); llDie(); llSay(0, \"after\"); } }");
        Assert.True(h.PumpUntil(() => h.Said.Contains("before"), TestWait.Default));
        Assert.True(h.PumpUntil(() => h.Prim.ParentGroup.IsDeleted, TestWait.Default));
        h.Pump(50);
        Assert.DoesNotContain("after", h.Said);
    }

    // ---------------------------------------------------------------- rez errors (Halcyon iwRezAt :3155-3245), iwRezPrim

    [Fact]
    public void AMissingItemShoutsAndSleeps()
    {
        using var r = new ApiCallRig();
        var (ms, ret) = r.Accounted(api => api.iwRezAt("nothing", 0, r.H.Prim.AbsolutePosition, Vector3.Zero, Quaternion.Identity, 0));
        Assert.Equal(UUID.Zero.ToString(), ret);
        Assert.Equal(100, ms);
        Assert.Contains(r.Errors, e => e.Contains("Unable to create requested object. Inventory item 'nothing' not found."));
    }

    [Fact]
    public void AnItemThatIsNotAnObjectHasItsOwnTextAndNoSleep()
    {
        using var r = new ApiCallRig();
        r.H.Prim.Inventory.AddInventoryItem(new TaskInventoryItem
        {
            ItemID = UUID.Random(), AssetID = UUID.Random(), Name = "a note",
            Type = (int)AssetType.Notecard, InvType = (int)InventoryType.Notecard,
        }, false);
        var (ms, _) = r.Accounted(api => api.iwRezAt("a note", 0, r.H.Prim.AbsolutePosition, Vector3.Zero, Quaternion.Identity, 0));
        Assert.Equal(0, ms);
        Assert.Contains(r.Errors, e => e.Contains("Inventory item 'a note' is something other than an object."));
    }

    [Fact]
    public void TooFarHasNoSleep()
    {
        using var r = new ApiCallRig();
        var (ms, _) = r.Accounted(api => api.iwRezAt("x", 0, r.H.Prim.AbsolutePosition + new Vector3(20, 0, 0), Vector3.Zero, Quaternion.Identity, 0));
        Assert.Equal(0, ms);
        Assert.Contains(r.Errors, e => e.Contains("Position exceeds 10m distance limit."));
    }

    [Fact]
    public void IwRezPrimSaysItIsNotImplemented()
    {
        using var r = new ApiCallRig();
        string ret = r.Api.iwRezPrim(ApiCallRig.L(), ApiCallRig.L(), ApiCallRig.L(), r.H.Prim.AbsolutePosition, Vector3.Zero, Quaternion.Identity, 0);
        Assert.Equal(UUID.Zero.ToString(), ret);
        Assert.Contains(r.Errors, e => e.Contains("Command not implemented: iwRezPrim"));
    }

    // ---------------------------------------------------------------- iwLinkStandTarget

    [Fact]
    public void AStandTargetIsSaved()
    {
        using var r = new ApiCallRig();
        r.H.Prim.ParentGroup.HasGroupChanged = false;
        r.Api.iwLinkStandTarget(1, new Vector3(1, 0, 0), Quaternion.Identity);
        Assert.Equal(new Vector3(1, 0, 0), r.H.Prim.StandOffset);
        Assert.True(r.H.Prim.ParentGroup.HasGroupChanged);
    }
}
