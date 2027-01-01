/* Copyright (c) 2026 Covey Stores
 *
 * This Source Code Form is subject to the terms of the Mozilla Public
 * License, v. 2.0. If a copy of the MPL was not distributed with this
 * file, You can obtain one at https://mozilla.org/MPL/2.0/.
 */

using Xunit;

namespace InWorldz.Phlox.Tests;

/// <summary>A state change clears the event queue: https://wiki.secondlife.com/wiki/State</summary>
public class StateChangeQueueTests
{
    [Fact]
    public void LinkMessages_SentBeforeAStateChange_AreDropped()
    {
        using var rig = new ApiCallRig(source: @"
integer _count;
default
{
    state_entry() { state before; }
}

state before
{
    state_entry()
    {
        llSetTimerEvent(0.3);
        llMessageLinked(LINK_THIS, 1, """", """");
        llMessageLinked(LINK_THIS, 2, """", """");
        state after;
    }
}

state after
{
    state_entry() { llSleep(0.2); }
    link_message(integer sender, integer number, string text, key id) { ++_count; }
    timer() { llSetTimerEvent(0.0); llSay(0, ""came "" + (string)_count); }
}");

        Assert.True(rig.H.PumpUntil(() => rig.H.SaidOn.Any(m => m.Message.StartsWith("came")), TestWait.Default));
        Assert.Contains(rig.H.SaidOn, m => m.Message == "came 0");
    }
}
