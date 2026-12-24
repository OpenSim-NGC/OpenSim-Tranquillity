/* Copyright (c) 2026 Legion Builds
 *
 * This Source Code Form is subject to the terms of the Mozilla Public
 * License, v. 2.0. If a copy of the MPL was not distributed with this
 * file, You can obtain one at https://mozilla.org/MPL/2.0/.
 */

using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using OpenMetaverse;
using OpenSim.Framework;
using OpenSim.Region.Framework.Scenes;
using OpenSim.Tests.Common;
using Xunit;

namespace InWorldz.Phlox.Tests;

/// <summary>
/// The combat log (https://wiki.secondlife.com/wiki/Combat_Log), as real scripts of both engines and the region's own
/// WorldComm get it.
/// </summary>
[Collection("phlox-yengine")]
public class CombatLogTests : IDisposable
{
    private const string NullKey = "00000000-0000-0000-0000-000000000000";
    private readonly SchedulerHarness h = new(withYEngine: true);
    private readonly List<string> m_messages = new();

    public CombatLogTests()
    {
        h.WorldComm.OnMessageDelivered += chat =>
        {
            if (chat.Channel != CombatSettings.CombatChannel || chat.SenderUUID != CombatLog.SenderID) return;
            lock (m_messages) m_messages.Add(chat.Message);
        };
    }

    public void Dispose() => h.Dispose();

    private ScenePresence Vulnerable()
    {
        var sp = h.Scene.GetScenePresence(h.AddClient().AgentId);
        h.Scene.RegionInfo.RegionSettings.AllowDamage = true;
        sp.Invulnerable = false;
        return sp;
    }

    /// <summary>The events of every message so far; each message is an array.</summary>
    private List<JsonElement> Events()
    {
        lock (m_messages)
            return m_messages.SelectMany(m => JsonDocument.Parse(m).RootElement.EnumerateArray().ToList()).ToList();
    }

    private List<JsonElement> WaitForEvents(int count)
    {
        Assert.True(h.PumpUntil(() => Events().Count >= count, TimeSpan.FromSeconds(20)), "only " + Events().Count + " events came");
        return Events();
    }

    private static string[] Keys(JsonElement e) => e.EnumerateObject().Select(p => p.Name).ToArray();

    [Fact]
    public void ADeadlyHitIsADamageAndThenADeathWithSLsKeys()
    {
        var sp = Vulnerable();
        var gun = SceneHelpers.AddSceneObject(h.Scene, "gun", UUID.Random());
        gun.AbsolutePosition = new Vector3(10.5f, 20.25f, 30f);
        gun.RezzerID = UUID.Random();
        Vector3 died = sp.AbsolutePosition;

        sp.ApplyDamage(gun.UUID, gun.OwnerID, gun.LocalId, 150f, 102, true);
        var events = WaitForEvents(2);

        Assert.Single(m_messages);   // together, in one message
        JsonElement damage = events[0], death = events[1];
        Assert.Equal(new[] { "damage", "event", "initial", "owner", "rezzer", "source", "target", "type" }, Keys(damage));
        Assert.Equal("DAMAGE", damage.GetProperty("event").GetString());
        Assert.Equal(150f, damage.GetProperty("damage").GetSingle());
        Assert.Equal(150f, damage.GetProperty("initial").GetSingle());
        Assert.Equal(102, damage.GetProperty("type").GetInt32());

        Assert.Equal(new[] { "event", "owner", "rezzer", "source", "source_pos", "target", "target_pos", "type" }, Keys(death));
        Assert.Equal("DEATH", death.GetProperty("event").GetString());
        Assert.Equal(new[] { 10.5f, 20.25f, 30f }, death.GetProperty("source_pos").EnumerateArray().Select(v => v.GetSingle()));
        Assert.Equal(new[] { died.X, died.Y, died.Z }, death.GetProperty("target_pos").EnumerateArray().Select(v => v.GetSingle()));
        foreach (JsonElement e in events)
        {
            Assert.Equal(gun.UUID.ToString(), e.GetProperty("source").GetString());
            Assert.Equal(gun.OwnerID.ToString(), e.GetProperty("owner").GetString());
            Assert.Equal(gun.RezzerID.ToString(), e.GetProperty("rezzer").GetString());
            Assert.Equal(sp.UUID.ToString(), e.GetProperty("target").GetString());
        }
    }

    /// <summary>The amounts are what was asked and what landed, and a fall has no source.</summary>
    [Fact]
    public void LimitsHealingAndAMissingSourceShowInTheLog()
    {
        var sp = Vulnerable();
        Assert.True(h.Scene.CombatSettings.TrySet("damage_limit", "5", out _));
        sp.ApplyDamage(UUID.Zero, UUID.Zero, 0, 40f, DamageEntry.TYPE_IMPACT, true);
        sp.ApplyDamage(UUID.Zero, UUID.Zero, 0, -3f, 0, true);
        sp.ApplyDamage(UUID.Zero, UUID.Zero, 0, 0f, 0, true);       // nothing asked, nothing done: no event
        sp.ApplyDamage(UUID.Zero, UUID.Zero, 0, 1f, 7, true);

        var events = WaitForEvents(3);
        Assert.Equal(new[] { (40f, 5f, -1), (-3f, -3f, 0), (1f, 1f, 7) }, events.Select(e =>
            (e.GetProperty("initial").GetSingle(), e.GetProperty("damage").GetSingle(), e.GetProperty("type").GetInt32())));
        Assert.All(events, e => Assert.Equal(NullKey, e.GetProperty("source").GetString()));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AnAdjustmentNamesThePrimAndTheScript(bool yengine)
    {
        var sp = Vulnerable();
        const string source = @"default {
            state_entry() { llSay(0, ""up""); }
            on_damage(integer n) { llAdjustDamage(0, 12.0); llAdjustDamage(0, 8.0); }
        }";
        var worn = SceneHelpers.AddSceneObject(h.Scene, "worn", sp.UUID);
        UUID item = yengine ? SchedulerHarnessYEngine.Rez(h, worn.RootPart, source) : h.RezScriptInto(worn.RootPart, source);
        int looks = 0;
        Assert.True(h.PumpUntil(() => looks++ > 0 && h.Said.Contains("up"), TimeSpan.FromSeconds(20)), "the worn script did not start");
        worn.AttachedAvatar = sp.UUID;
        sp.AddAttachment(worn);

        // Phlox's scheduler runs only while pumped, and the hit waits for it
        var hit = System.Threading.Tasks.Task.Run(() => sp.ApplyDamage(UUID.Random(), UUID.Zero, 0, 20f, 0, true));
        JsonElement damage = WaitForEvents(1)[0];
        hit.Wait();

        Assert.Equal(8f, damage.GetProperty("damage").GetSingle());
        Assert.Equal(20f, damage.GetProperty("initial").GetSingle());
        JsonElement mod = Assert.Single(damage.GetProperty("modifications").EnumerateArray());
        Assert.Equal(new[] { "events", "task_id" }, Keys(mod));
        Assert.Equal(worn.UUID.ToString(), mod.GetProperty("task_id").GetString());
        string script = worn.RootPart.Inventory.GetInventoryItem(item).Name;
        Assert.Equal(new[] { (12f, script), (8f, script) }, mod.GetProperty("events").EnumerateArray()
            .Select(e => (e.GetProperty("new_damage").GetSingle(), e.GetProperty("script").GetString())));
    }

    /// <summary>
    /// The log and the region's kill event name the same killer: whoever took the avatar from alive to dead. A heal in
    /// the same batch can bring the avatar back before the hit that counts.
    /// </summary>
    [Theory]
    [InlineData(0f, "first")]
    [InlineData(-50f, "second")]
    public void OneBatchHasOneKiller(float between, string killer)
    {
        var sp = Vulnerable();
        SceneObjectGroup Gun(string name) => SceneHelpers.AddSceneObject(h.Scene, name, UUID.Random());
        SceneObjectGroup first = Gun("first"), second = Gun("second"), medic = Gun("medic");
        static DamageEntry From(SceneObjectGroup gun, float amount) => new(gun.UUID, gun.OwnerID, gun.LocalId, amount, 0);
        uint killed = 0;
        h.Scene.EventManager.OnAvatarKilled += (id, _) => killed = id;

        sp.ApplyDamage(new List<DamageEntry> { From(first, 120f), From(medic, between), From(second, 60f) }, true);

        JsonElement death = WaitForEvents(between == 0f ? 3 : 4).Single(e => e.GetProperty("event").GetString() == "DEATH");
        SceneObjectGroup expected = killer == "first" ? first : second;
        Assert.Equal(expected.UUID.ToString(), death.GetProperty("source").GetString());
        Assert.Equal(expected.LocalId, killed);
    }

    [Fact]
    public void OfTooManyAdjustmentsTheLastOnesAreKept()
    {
        DamageEntry entry = new(UUID.Random(), UUID.Random(), 0, 100f, 0);
        for (int i = 1; i <= 40; i++)
            entry.Adjust(i, UUID.Zero, "script");
        Assert.Equal(40f, entry.Amount);
        Assert.Equal(Enumerable.Range(9, 32).Select(i => (float)i), entry.Modifications.Select(m => m.NewDamage));
    }

    /// <summary>The wiki's own listener, in both engines at once, and with the log closed to scripts.</summary>
    [Fact]
    public void AScriptHearsTheRegionsLogEvenWhereScriptsMayNotWriteToIt()
    {
        var sp = Vulnerable();
        Assert.True(h.Scene.CombatSettings.TrySet("restrict_combat_log", "on", out _));
        static string Listener(string engine) => @"default {
            state_entry() { llListen(COMBAT_CHANNEL, """", COMBAT_LOG_ID, """"); llSay(0, """ + engine + @" up""); }
            listen(integer c, string name, key id, string message) {
                list payloads = llJson2List(message);
                integer i;
                for (i = 0; i < llGetListLength(payloads); ++i) {
                    string payload = llList2String(payloads, i);
                    if (llJsonGetValue(payload, [""event""]) == ""DEATH"")
                        llSay(0, """ + engine + @" "" + llJsonGetValue(payload, [""target""]) + "" "" + (string)((integer)llJsonGetValue(payload, [""type""])));
                }
            }
        }";
        var other = SceneHelpers.AddSceneObject(h.Scene, "listener", UUID.Random());
        h.RezScript(Listener("phlox"));
        SchedulerHarnessYEngine.Rez(h, other.RootPart, Listener("yengine"));
        Assert.True(h.PumpUntil(() => h.Said.Contains("phlox up") && h.Said.Contains("yengine up"), TimeSpan.FromSeconds(20)));

        sp.ApplyDamage(UUID.Random(), UUID.Zero, 0, 200f, 5, true);

        string dead = " " + sp.UUID + " 5";
        h.PumpUntil(() => h.Said.Contains("phlox" + dead) && h.Said.Contains("yengine" + dead), TimeSpan.FromSeconds(20));
        Assert.Contains("phlox" + dead, h.Said);
        Assert.Contains("yengine" + dead, h.Said);
        Assert.Single(h.Said, s => s == "phlox" + dead);
    }

    [Fact]
    public void AnEventWithTooManyAdjustmentsStillFitsInAMessage()
    {
        var entry = new DamageEntry(UUID.Random(), UUID.Random(), 0, 50f, 0);
        for (int i = 0; i < 32; i++)
            entry.Adjust(i, UUID.Random(), new string('é', 250));
        h.Scene.CombatLog.Damage(UUID.Random(), new List<DamageEntry> { entry });

        JsonElement damage = WaitForEvents(1)[0];
        Assert.True(System.Text.Encoding.UTF8.GetByteCount(m_messages[0]) <= 4096);
        var last = damage.GetProperty("modifications").EnumerateArray().Last();
        Assert.Equal(31f, last.GetProperty("events")[0].GetProperty("new_damage").GetSingle());
    }

    [Fact]
    public void ABusyMomentGoesOutInSeveralMessagesAndLosesNothing()
    {
        var sp = Vulnerable();
        for (int i = 0; i < 60; i++)
            sp.ApplyDamage(UUID.Random(), UUID.Random(), 0, 0.5f, i, true);
        var events = WaitForEvents(60);
        Assert.Equal(Enumerable.Range(0, 60), events.Select(e => e.GetProperty("type").GetInt32()));
        Assert.True(m_messages.Count > 1);
        Assert.All(m_messages, m => Assert.True(m.Length <= 4096, m.Length + " bytes"));
    }
}
