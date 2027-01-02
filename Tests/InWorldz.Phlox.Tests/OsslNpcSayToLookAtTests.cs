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
using OpenMetaverse.Packets;
using OpenSim.Region.CoreModules.Avatar.Attachments;
using OpenSim.Region.CoreModules.Avatar.AvatarFactory;
using OpenSim.Region.CoreModules.Avatar.Chat;
using OpenSim.Region.CoreModules.Framework.InventoryAccess;
using OpenSim.Region.CoreModules.Framework.UserManagement;
using OpenSim.Region.Framework.Interfaces;
using OpenSim.Region.Framework.Scenes;
using OpenSim.Region.OptionalModules.World.NPC;
using OpenSim.Tests.Common;
using Xunit;

namespace InWorldz.Phlox.Tests;

/// <summary>
/// osNpcSayTo and osNpcLookAt, with one NPC and its owner in the region. YEngine is there because the harness then has the
/// core WorldComm, which every region has and which carries osNpcSayTo.
/// </summary>
[Collection("phlox-yengine")]
public class OsslNpcSayToLookAtTests : IDisposable
{
    private const int DebugChannel = 0x7FFFFFFF;
    private readonly SchedulerHarness H;
    private readonly TestClient m_owner;
    private readonly UUID m_npc;

    public OsslNpcSayToLookAtTests()
    {
        H = new SchedulerHarness(cfg =>
        {
            cfg.AddConfig("NPC").Set("Enabled", "true");
            cfg.AddConfig("OSSL").Set("OSFunctionThreatLevel", "High");
            cfg.AddConfig("Modules").Set("InventoryAccessModule", "BasicInventoryAccessModule");
            cfg.AddConfig("Chat");
        }, withYEngine: true);
        SceneHelpers.SetupSceneModules(H.Scene, H.Config, new AvatarFactoryModule(), new UserManagementModule(),
            new AttachmentsModule(), new NPCModule(), new BasicInventoryAccessModule(), new BotManager(), new ChatModule());
        m_owner = H.AddClient();
        H.Prim.OwnerID = m_owner.AgentId;
        H.RezScript("default { state_entry() { llSay(0, \"npc=\" + (string)osNpcCreate(\"Test\", \"Npc\", llGetPos() + <2,0,0>, \"\")); } }");
        Assert.True(H.PumpUntil(() => H.Said.Any(s => s.StartsWith("npc=")), TestWait.Default), "no NPC: " + Errors);
        m_npc = UUID.Parse(H.Said.First(s => s.StartsWith("npc=")).Substring(4));
        Assert.True(H.Scene.GetScenePresence(m_npc)?.IsNPC);
    }

    public void Dispose() => H.Dispose();

    private string Errors => string.Join(" | ", H.SaidOn.Where(s => s.Channel == DebugChannel).Select(s => s.Message));

    private void Listener(SceneObjectPart part, string tag)
    {
        H.RezScriptInto(part, "default { state_entry() { llListen(0, \"\", \"\", \"\"); llListen(7, \"\", \"\", \"\"); llSay(99, \"ready " + tag + "\"); } " +
            "listen(integer c, string n, key k, string m) { llSay(99, \"" + tag + " heard \" + (string)c + \":\" + n + \":\" + (string)k + \":\" + m); } }");
        Assert.True(H.PumpUntil(() => H.Said.Contains("ready " + tag), TestWait.Default), "the listener never loaded: " + Errors);
    }

    private List<string> HeardLines => H.Said.Where(s => s.Contains(" heard ")).OrderBy(s => s, StringComparer.Ordinal).ToList();

    private void Run(string body, SceneObjectPart from = null)
    {
        H.ClearSaid(UUID.Zero);
        H.RezScriptInto(from ?? H.Prim, "default { state_entry() { " + body + " llSay(99, \"done\"); } }");
        Assert.True(H.PumpUntil(() => H.Said.Contains("done"), TestWait.Default), "the script did not finish: " + Errors);
        H.PumpFor(TimeSpan.FromMilliseconds(500));   // listens are answered on another thread
        H.PumpUntilIdle(TimeSpan.FromSeconds(5));
    }

    private SceneObjectPart Prim(string name, UUID owner) => SceneHelpers.AddSceneObject(H.Scene, name, owner).RootPart;

    private SceneObjectPart Worn(ScenePresence sp, string name)
    {
        var part = Prim(name, sp.UUID);
        part.ParentGroup.AttachedAvatar = sp.UUID;
        part.ParentGroup.IsAttachment = true;
        part.ParentGroup.AttachmentPoint = (uint)AttachmentPoint.Chest;
        sp.AddAttachment(part.ParentGroup);
        return part;
    }

    [Fact]
    public void SayToReachesThePrimNamedOnceInTheNpcsName()
    {
        var target = Prim("target", UUID.Random());
        Listener(target, "TARGET");
        Listener(Prim("other", UUID.Random()), "OTHER");
        Run($"osNpcSayTo(\"{m_npc}\", \"{target.UUID}\", 7, \"for you\");");
        Assert.Equal(new[] { $"TARGET heard 7:Test Npc:{m_npc}:for you" }, HeardLines);
        Assert.Empty(Errors);
    }

    [Fact]
    public void SayToAnAvatarReachesWhatTheyWearAndOnChannelZeroTheirChat()
    {
        var client = H.AddClient();
        var chat = new List<string>();
        var others = new List<string>();
        client.OnReceivedChatMessage += (m, t, p, n, f, o, s, a) => { lock (chat) chat.Add(n + ":" + f + ":" + m); };
        m_owner.OnReceivedChatMessage += (m, t, p, n, f, o, s, a) => { lock (others) others.Add(m); };
        Listener(Worn(H.Scene.GetScenePresence(client.AgentId), "worn"), "WORN");
        lock (chat) chat.Clear();

        Run($"osNpcSayTo(\"{m_npc}\", \"{client.AgentId}\", 7, \"seven\"); osNpcSayTo(\"{m_npc}\", \"{client.AgentId}\", 0, \"zero\");");
        Assert.Contains($"WORN heard 7:Test Npc:{m_npc}:seven", HeardLines);
        Assert.Single(HeardLines, l => l.EndsWith(":seven"));
        lock (chat)
        {
            Assert.Equal(new[] { $"Test Npc:{m_npc}:zero" }, chat.Where(c => c.EndsWith("zero")));
            Assert.DoesNotContain(chat, c => c.EndsWith("seven"));
        }
        lock (others) Assert.DoesNotContain(others, m => m == "zero" || m == "seven");
        Assert.Empty(Errors);
    }

    [Fact]
    public void SayToByAnotherOwnersScriptOrWithABadKeyIsNotHeard()
    {
        var target = Prim("target", UUID.Random());
        Listener(target, "TARGET");
        Run($"osNpcSayTo(\"{m_npc}\", \"{target.UUID}\", 7, \"not yours\");", Prim("stranger", UUID.Random()));
        Assert.Empty(HeardLines);
        Run($"osNpcSayTo(\"{m_owner.AgentId}\", \"{target.UUID}\", 7, \"no npc\"); osNpcSayTo(\"x\", \"{target.UUID}\", 7, \"bad\"); " +
            $"osNpcSayTo(\"{m_npc}\", \"x\", 7, \"bad\"); osNpcSayTo(\"{m_npc}\", NULL_KEY, 7, \"nobody\");");
        Assert.Empty(HeardLines);
    }

    [Fact]
    public void SayToIsCutAtTheChatLimit()
    {
        var target = Prim("target", UUID.Random());
        H.RezScriptInto(target, "default { state_entry() { llListen(7, \"\", \"\", \"\"); llSay(99, \"ready\"); } " +
            "listen(integer c, string n, key k, string m) { llSay(99, \"length \" + (string)llStringLength(m)); } }");
        Assert.True(H.PumpUntil(() => H.Said.Contains("ready"), TestWait.Default), "the listener never loaded: " + Errors);
        Run($"string s = \"0123456789abcdef\"; integer i; for (i = 0; i < 7; ++i) s += s; osNpcSayTo(\"{m_npc}\", \"{target.UUID}\", 7, s);");
        Assert.Contains("length 1024", H.Said);   // 2048 sent
    }

    [Fact]
    public void LookAtTellsEveryViewerWhereTheNpcLooks()
    {
        var other = H.AddClient();
        m_owner.SentViewerEffects.Clear();
        other.SentViewerEffects.Clear();
        Run($"llSay(99, \"rc=\" + (string)osNpcLookAt(\"{m_npc}\", NPCLOOKAT_FOCUS, \"{H.Prim.UUID}\", <1.5, -2, 3>));");
        Assert.Contains("rc=0", H.Said);
        foreach (var client in new[] { m_owner, other })
        {
            ViewerEffectPacket.EffectBlock effect = Assert.Single(client.SentViewerEffects);
            Assert.Equal((byte)EffectType.LookAt, effect.Type);
            Assert.Equal(m_npc, effect.AgentID);
            Assert.Equal(57, effect.TypeData.Length);
            Assert.Equal(m_npc, new UUID(effect.TypeData, 0));
            Assert.Equal(H.Prim.UUID, new UUID(effect.TypeData, 16));
            Assert.Equal(new Vector3d(1.5, -2, 3), new Vector3d(effect.TypeData, 32));
            Assert.Equal(8, effect.TypeData[56]);
        }
        Assert.Empty(Errors);
    }

    [Fact]
    public void LookAtWithNobodyInTheRegionIsDoneAtOnce()
    {
        H.Dispose();
        using var empty = new ApiCallRig();
        Assert.Equal(0, empty.Api.osNpcLookAt("x", 99, "x", Vector3.Zero));
    }

    [Fact]
    public void LookAtAnswersWithUpstreamsCodes()
    {
        m_owner.SentViewerEffects.Clear();
        string At(string npc, string type, string target) => $"llSay(99, (string)osNpcLookAt(\"{npc}\", {type}, \"{target}\", ZERO_VECTOR));";
        string npc = m_npc.ToString(), zero = UUID.Zero.ToString();
        Run(At(npc, "-1", zero) + At(npc, "NPCLOOKAT_CLEAR + 1", zero) + At("x", "0", zero) + At(UUID.Random().ToString(), "0", zero) +
            At(m_owner.AgentId.ToString(), "0", zero) + At(npc, "0", "x") + At(npc, "0", UUID.Random().ToString()));
        Assert.Equal(new[] { "-1", "-1", "-2", "-3", "-3", "-4", "-5", "done" }, H.Said);
        Assert.Empty(m_owner.SentViewerEffects);
        Run(At(npc, "NPCLOOKAT_NONE", m_owner.AgentId.ToString()) + At(npc, "NPCLOOKAT_CLEAR", zero));
        Assert.Equal(new[] { "0", "0", "done" }, H.Said);
        Assert.Equal(2, m_owner.SentViewerEffects.Count);
    }
}
