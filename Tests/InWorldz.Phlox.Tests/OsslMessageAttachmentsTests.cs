/* Copyright (c) 2026 Legion Builds
 *
 * This Source Code Form is subject to the terms of the Mozilla Public
 * License, v. 2.0. If a copy of the MPL was not distributed with this
 * file, You can obtain one at https://mozilla.org/MPL/2.0/.
 */

using System;
using System.Collections.Generic;
using System.Linq;
using OpenMetaverse;
using OpenSim.Region.Framework.Scenes;
using OpenSim.Tests.Common;
using Xunit;

namespace InWorldz.Phlox.Tests;

/// <summary>osMessageAttachments: osMessageObject to what an avatar wears, by attachment point and creator.</summary>
// Test grouping: no process-wide state, so the class runs in parallel.
public class OsslMessageAttachmentsTests : IDisposable
{
    private const int All = -65535, Invert = 1, ObjectCreator = 2, ScriptCreator = 4;
    private const string Hears = "default { state_entry() { llSay(0, \"ready \" + llGetObjectName()); } " +
                                 "dataserver(key q, string data) { llSay(0, llGetObjectName() + \" got \" + data + \" from \" + (string)q); } }";

    private readonly ApiCallRig R = new(cfg => cfg.AddConfig("OSSL").Set("OSFunctionThreatLevel", "Moderate"));
    private readonly ScenePresence m_avatar;

    public OsslMessageAttachmentsTests()
    {
        m_avatar = R.AddAvatar();
        R.Self.CreatorID = UUID.Random();
        Wear("chest", AttachmentPoint.Chest, R.H.Prim.CreatorID);
        Wear("skull", AttachmentPoint.Skull, R.Self.CreatorID, child: "skull child");
        Wear("chest2", AttachmentPoint.Chest, UUID.Random());
        Assert.True(R.H.PumpUntil(() => R.H.Said.Count(s => s.StartsWith("ready ")) == 4, TestWait.Default),
            "not every script loaded: " + string.Join(" | ", R.H.Said));
    }

    public void Dispose() => R.Dispose();

    private void Wear(string name, AttachmentPoint point, UUID creator, string child = null)
    {
        var sog = SceneHelpers.AddSceneObject(R.H.Scene, name, m_avatar.UUID);
        if (child != null) sog.LinkToGroup(SceneHelpers.AddSceneObject(R.H.Scene, child, m_avatar.UUID));
        sog.RootPart.CreatorID = creator;
        sog.AttachedAvatar = m_avatar.UUID;
        sog.IsAttachment = true;
        sog.AttachmentPoint = (uint)point;
        m_avatar.AddAttachment(sog);
        foreach (var part in sog.Parts) R.H.RezScriptInto(part, Hears);
    }

    /// <summary>The prims that hear a message, as often as they do, with its text and sender checked.</summary>
    private string Heard(int expected, Action send)
    {
        R.H.ClearSaid(R.Item);
        send();
        R.H.PumpUntil(() => R.H.Said.Count >= expected, TestWait.Default);
        R.H.PumpFor(TimeSpan.FromMilliseconds(500));   // the events are posted on another thread: time for one too many
        R.H.PumpUntilIdle(TimeSpan.FromSeconds(10));
        string tail = " got ping from " + R.H.Prim.UUID;
        Assert.All(R.H.Said, s => Assert.EndsWith(tail, s));
        return string.Join(",", R.H.Said.Select(s => s.Substring(0, s.Length - tail.Length)).OrderBy(s => s, StringComparer.Ordinal));
    }

    private const string Everybody = "chest,chest2,skull,skull child";

    public static TheoryData<object[], int, string> Cases => new()
    {
        { new object[] { 1 }, 0, "chest,chest2" },
        { new object[] { 2 }, 0, "skull,skull child" },
        { new object[] { 1, 2 }, 0, Everybody },
        { new object[] { 1, 2, 1 }, 0, "chest,chest,chest2,chest2,skull,skull child" },   // as upstream, once each time it is listed
        { new object[] { 40 }, 0, "" },
        { new object[] { All }, 0, Everybody },
        { Array.Empty<object>(), 0, "" },
        { new object[] { 0, -5 }, 0, "" },                          // no point at all
        { new object[] { 1 }, Invert, "skull,skull child" },
        { Array.Empty<object>(), Invert, Everybody },
        { new object[] { All }, Invert, "" },
        { new object[] { All }, ObjectCreator, "chest" },
        { new object[] { All }, ScriptCreator, "skull,skull child" },
        { new object[] { All }, ObjectCreator | ScriptCreator, "" },   // two different creators: nobody is both
        { new object[] { 1 }, Invert | ObjectCreator, "" },
        { new object[] { "1" }, 0, "chest,chest2" },
        { new object[] { 2, "x" }, 0, "" },                         // an entry that is no integer sends nothing
        { new object[] { 1f }, 0, "" },
    };

    [Theory]
    [MemberData(nameof(Cases))]
    public void TheAttachmentsOnThePointsListedHearIt(object[] points, int flags, string expected)
        => Assert.Equal(expected, Heard(expected.Split(',', StringSplitOptions.RemoveEmptyEntries).Length, () => R.Api.osMessageAttachments(m_avatar.UUID.ToString(), "ping", ApiCallRig.L(points), flags)));

    [Fact]
    public void AScriptSendsItWithTheConstants()
        => Assert.Equal("skull,skull child", Heard(2, () => R.H.RezScript(
            $"default {{ state_entry() {{ osMessageAttachments(\"{m_avatar.UUID}\", \"ping\", [ATTACH_CHEST], OS_ATTACH_MSG_INVERT_POINTS); }} }}")));

    [Fact]
    public void AnAvatarWhoIsNotHereAndABadKeySendNothing()
    {
        foreach (string to in new[] { "", "not a key", UUID.Zero.ToString(), UUID.Random().ToString(), R.H.Prim.UUID.ToString() })
            Assert.Equal("", Heard(0, () => R.Api.osMessageAttachments(to, "ping", ApiCallRig.L(All), 0)));
    }

    [Fact]
    public void ItNeedsTheModerateThreatLevel()
    {
        using var low = new ApiCallRig(cfg => cfg.AddConfig("OSSL").Set("OSFunctionThreatLevel", "Low"));
        low.H.RezScript($"default {{ state_entry() {{ osMessageAttachments(\"{UUID.Random()}\", \"ping\", [ATTACH_CHEST], 0); llSay(0, \"after\"); }} }}");
        Assert.True(low.H.PumpUntil(() => low.Errors.Any(e => e.Contains("osMessageAttachments permission denied")), TestWait.Default));
        low.H.PumpFor(TimeSpan.FromMilliseconds(500));
        low.H.PumpUntilIdle(TimeSpan.FromSeconds(5));
        Assert.DoesNotContain("after", low.H.Said);
    }
}
