/* Copyright (c) 2026 Covey Stores
 *
 * This Source Code Form is subject to the terms of the Mozilla Public
 * License, v. 2.0. If a copy of the MPL was not distributed with this
 * file, You can obtain one at https://mozilla.org/MPL/2.0/.
 */

using OpenMetaverse;
using OpenSim.Region.Framework.Scenes;
using OpenSim.Tests.Common;
using Xunit;

namespace InWorldz.Phlox.Tests;

/// <summary>An unusual value from a script is answered, refused or reported. It does not stop the script.</summary>
[Collection("phlox-yengine")]
public class ScriptKeepsRunningTests
{
    private static string Said(bool yengine, string statements)
    {
        using SchedulerHarness h = new(withYEngine: true);
        string source = $$"""
            integer lowest() { return -2147483647 - 1; }
            integer minus() { return -1; }
            default
            {
                state_entry()
                {
                    {{statements}}
                }
            }
            """;
        if (yengine)
            SchedulerHarnessYEngine.Rez(h, h.Prim, source);
        else
            h.RezScript(source);

        Assert.True(h.PumpUntil(() => h.SaidOn.Any(m => m.Channel == 7), TimeSpan.FromSeconds(20)),
            "the script stopped: " + string.Join("\n", h.SaidOn.TakeLast(3)));
        return h.SaidOn.First(m => m.Channel == 7).Message;
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void WrongValuesInLists_LeaveTheScriptRunning(bool yengine)
    {
        string said = Said(yengine, """
            llSetKeyframedMotion([<0.0, 0.0, 1.0>, ZERO_ROTATION, "x"], []);
            llSetKeyframedMotion([<0.0, 0.0, 1.0>, 1.0], [KFM_DATA, 0]);
            llSetKeyframedMotion([], [KFM_COMMAND]);
            llSetPayPrice(1, [1, "x"]);
            llSetPrimitiveParams([PRIM_COLOR, "x", <1.0, 1.0, 1.0>, 1.0]);
            llSay(7, "on");
            """);

        Assert.Equal("on", said);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void NumbersOutOfRange_LeaveTheScriptRunning(bool yengine)
    {
        string said = Said(yengine, """
            string sides = (string)llGetLinkNumberOfSides(99);
            string item = llGetInventoryName(INVENTORY_ALL, -1);
            llSay(7, sides + "|" + item + "|" + (string)(1e3 + 1.0));
            """);

        Assert.Equal("0||1001.000000", said);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void LinksetDataPattern_ThatIsNoExpression_MatchesNothing(bool yengine)
    {
        string said = Said(yengine, """
            llLinksetDataWrite("a", "1");
            string found = llList2CSV(llLinksetDataFindKeys("(", 0, 0)) + (string)llLinksetDataCountFound("(");
            llSay(7, found + llList2CSV(llLinksetDataDeleteFound("(", "")) + llLinksetDataRead("a"));
            """);

        Assert.Equal("00, 01", said);
    }

    /// <summary>.NET throws for this division, because 2147483648 does not fit; Second Life's answers are these.</summary>
    [Fact]
    public void LowestIntegerDividedByMinusOne_OnPhlox_LeavesTheScriptRunning()
    {
        Assert.Equal("-2147483648 0", Said(false, """llSay(7, (string)(lowest() / minus()) + " " + (string)(lowest() % minus()));"""));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Targets_AreNumberedFromOneInEachObject(bool yengine)
    {
        string said = Said(yengine, """
            string numbers = (string)llTarget(llGetPos(), 1.0);
            numbers += (string)llTarget(ZERO_VECTOR, 1.0);
            numbers += (string)llRotTarget(ZERO_ROTATION, 1.0);
            llSay(7, numbers);
            """);

        Assert.Equal("123", said);
    }

    /// <summary>Two questions open at once each bring their answer, and another script's answer is not this script's.</summary>
    [Fact]
    public void PermissionQuestions_AskedTogetherOnYEngine_AreEachAnswered()
    {
        using SchedulerHarness h = new(withYEngine: true);
        var owner = (TestClient)SceneHelpers.AddScenePresence(h.Scene, h.Prim.OwnerID).ControllingClient;
        SchedulerHarnessYEngine.Rez(h, h.Prim, """
            default
            {
                state_entry()
                {
                    llRequestPermissions(llGetOwner(), PERMISSION_TRIGGER_ANIMATION);
                    llRequestPermissions(llGetOwner(), PERMISSION_TRACK_CAMERA);
                    llSay(7, "asked");
                }
                run_time_permissions(integer p) { llSay(7, (string)p); }
            }
            """);
        Assert.True(h.PumpUntil(() => h.SaidOn.Any(m => m == (7, "asked")), TimeSpan.FromSeconds(20)));
        UUID script = h.Prim.Inventory.GetInventoryItems().Single().ItemID;

        owner.FireScriptAnswer(h.Prim.UUID, UUID.Random(), 4);
        owner.FireScriptAnswer(h.Prim.UUID, script, 16);
        owner.FireScriptAnswer(h.Prim.UUID, script, 1024);

        Assert.True(h.PumpUntil(() => h.SaidOn.Count(m => m.Channel == 7) >= 3, TimeSpan.FromSeconds(10)),
            string.Join("\n", h.SaidOn.TakeLast(3)));
        Assert.Equal(["asked", "16", "1024"], h.SaidOn.Where(m => m.Channel == 7).Select(m => m.Message));
    }
}

/// <summary>As ScriptKeepsRunningTests, for a function that needs the core's request module.</summary>
[Collection("phlox-http")]
public class HttpOptionWithoutValueTests
{
    [Fact]
    public void YEngine_AnOptionWithoutItsValue_DoesNotStopTheScript()
    {
        using var r = new PhloxOutboundFilterTests.Rig(except: port => "127.0.0.1:" + port, withYEngine: true);

        SchedulerHarnessYEngine.Rez(r.H, r.H.Prim, $$"""
            default
            {
                state_entry()
                {
                    key id = llHTTPRequest({{PhloxOutboundFilterTests.Lsl(r.Loopback())}}, [HTTP_METHOD], "");
                    llSay(7, "after " + (string)id);
                }
            }
            """);

        r.PumpUntil(() => r.H.SaidOn.Any(m => m.Channel == 7), 10);
        Assert.Contains((7, "after "), r.H.SaidOn);
    }
}
