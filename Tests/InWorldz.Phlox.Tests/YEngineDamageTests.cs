/* Copyright (c) 2026 Legion Builds
 *
 * This Source Code Form is subject to the terms of the Mozilla Public
 * License, v. 2.0. If a copy of the MPL was not distributed with this
 * file, You can obtain one at https://mozilla.org/MPL/2.0/.
 */

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using OpenMetaverse;
using OpenSim.Region.Framework.Scenes;
using OpenSim.Region.PhysicsModules.SharedBase;
using OpenSim.Tests.Common;
using Xunit;

namespace InWorldz.Phlox.Tests;

/// <summary>
/// The SL damage events (https://wiki.secondlife.com/wiki/On_damage, Final_damage, On_death) in scripts the real
/// YEngine compiles and runs on its own threads, worn by the avatar that is hit. Each result is read from what the
/// script says and from the avatar's health.
/// </summary>
[Collection("phlox-yengine")]
public class YEngineDamageTests
{
    private readonly ITestOutputHelper _out;
    public YEngineDamageTests(ITestOutputHelper o) => _out = o;

    private static ScenePresence Vulnerable(SchedulerHarness h)
    {
        var sp = h.Scene.GetScenePresence(h.AddClient().AgentId);
        h.Scene.RegionInfo.RegionSettings.AllowDamage = true;
        sp.Invulnerable = false;
        return sp;
    }

    private static UUID Wear(SchedulerHarness h, ScenePresence sp, string source, string upLine = "up")
    {
        var worn = SceneHelpers.AddSceneObject(h.Scene, "worn", sp.UUID);
        UUID item = SchedulerHarnessYEngine.Rez(h, worn.RootPart, source);
        // Pumped at least once, even when YEngine's own thread is quicker: until Phlox's scheduler has run on this
        // thread, Phlox waits for on_damage to be handled by a scheduler that nothing here is running.
        int looks = 0;
        Assert.True(PumpUntil(h, () => looks++ > 0 && h.Said.Contains(upLine)), "the worn script did not start");
        worn.AttachedAvatar = sp.UUID;
        sp.AddAttachment(worn);
        return item;
    }

    /// <summary>A line that never comes fails in seconds, not at the harness's default cap.</summary>
    private static bool PumpUntil(SchedulerHarness h, Func<bool> done) => h.PumpUntil(done, TimeSpan.FromSeconds(20));

    private void Dump(SchedulerHarness h) => _out.WriteLine("said=[" + string.Join(" | ", h.Said) + "]");

    private const string Halver = @"default {
        state_entry() { llSay(0, ""up""); }
        on_damage(integer n) {
            list d = llDetectedDamage(0);
            llAdjustDamage(7, 0.0);
            llAdjustDamage(0, llList2Float(d, 0) / 2.0);
            llSay(0, ""od "" + (string)n + "" "" + (string)llRound(llList2Float(d, 0)) + "" now "" + (string)llRound(llList2Float(llDetectedDamage(0), 0)));
        }
        final_damage(integer n) {
            list d = llDetectedDamage(0);
            llSay(0, ""fd "" + (string)llRound(llList2Float(d, 0)) + "" type "" + (string)llList2Integer(d, 1) + "" of "" + (string)llRound(llList2Float(d, 2)));
        }
        on_death() { llSay(0, ""dead""); }
    }";

    [Fact]
    public void OnDamageAdjustsFinalDamageReportsAndOnDeathFires()
    {
        using var h = new SchedulerHarness(withYEngine: true);
        var sp = Vulnerable(h);
        Wear(h, sp, Halver);

        sp.ApplyDamage(UUID.Random(), UUID.Random(), 0, 20f, 5, true);
        PumpUntil(h, () => h.Said.Any(s => s.StartsWith("fd")));
        Dump(h);
        Assert.Contains("od 1 20 now 10", h.Said);
        Assert.Contains("fd 10 type 5 of 20", h.Said);
        Assert.Equal(90f, sp.Health);
        // An index outside the batch is ignored without an error (wiki, llAdjustDamage)
        Assert.DoesNotContain(h.SaidOn, s => s.Channel == 0x7FFFFFFF);

        sp.ApplyDamage(UUID.Random(), UUID.Random(), 0, 400f, 0, true);
        Assert.True(PumpUntil(h, () => h.Said.Contains("dead")), "on_death did not fire");
        Assert.Equal(0f, sp.Health);
    }

    [Fact]
    public void ABulletIsStillKnownInFinalDamage()
    {
        using var h = new SchedulerHarness(withYEngine: true);
        var sp = Vulnerable(h);
        Wear(h, sp, @"default {
            state_entry() { llSay(0, ""up""); }
            on_damage(integer n) { llSay(0, ""on "" + llDetectedName(0) + "" "" + (string)llDetectedRezzer(0)); }
            final_damage(integer n) { llSleep(0.3); llSay(0, ""final "" + llDetectedName(0) + "" "" + (string)llDetectedRezzer(0)); }
        }");
        var gun = UUID.Random();
        var bullet = SceneHelpers.AddSceneObject(h.Scene, "bullet", UUID.Random());
        bullet.Damage = 10f;
        bullet.RezzerID = gun;

        sp.PhysicsCollisionUpdate(new CollisionEventUpdate(new Dictionary<uint, ContactPoint>
            { { bullet.RootPart.LocalId, new ContactPoint(Vector3.Zero, Vector3.UnitZ, 0f) } }));
        Assert.Null(h.Scene.GetSceneObjectPart(bullet.UUID));
        PumpUntil(h, () => h.Said.Any(s => s.StartsWith("final")));

        Dump(h);
        Assert.Contains("on bullet " + gun, h.Said);
        Assert.Contains("final bullet " + gun, h.Said);
    }

    [Fact]
    public void LlDamageFromTheTargetsOwnAttachmentSkipsOnDamage()
    {
        using var h = new SchedulerHarness(withYEngine: true);
        var sp = Vulnerable(h);
        Wear(h, sp, @"default {
            state_entry() { llSay(0, ""up""); llSetTimerEvent(1.0); }
            timer() { llSetTimerEvent(0.0); llDamage(""" + sp.UUID + @""", 10.0, DAMAGE_TYPE_GENERIC); llSay(0, ""shot""); }
            on_damage(integer n) { llSay(0, ""od""); }
            final_damage(integer n) { llSay(0, ""fd""); }
        }");
        PumpUntil(h, () => h.Said.Contains("fd"));
        h.PumpFor(TimeSpan.FromMilliseconds(300));

        Dump(h);
        Assert.Contains("fd", h.Said);
        Assert.DoesNotContain("od", h.Said);
        Assert.Equal(90f, sp.Health);
    }

    /// <summary>
    /// A worn script that has an on_damage handler but cannot run it now - stopped, or in a state without one - does
    /// not hold the damage up. The fastest of several hits is measured, so a busy machine does not fail it.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AScriptThatWillNotRunOnDamageDoesNotDelayTheDamage(bool stopped)
    {
        using var h = new SchedulerHarness(withYEngine: true);
        var sp = Vulnerable(h);
        UUID item = Wear(h, sp, @"default {
            state_entry() { " + (stopped ? "" : "state quiet;") + @" llSay(0, ""up""); }
            on_damage(integer n) { llSay(0, ""od""); }
        }
        state quiet { state_entry() { llSay(0, ""up""); } }");
        if (stopped) h.YEngine.SetScriptState(item, false, false);

        long best = long.MaxValue;
        for (int i = 0; i < 8; i++)
        {
            var sw = Stopwatch.StartNew();
            sp.ApplyDamage(UUID.Random(), UUID.Random(), 0, 1f, 0, true);
            best = Math.Min(best, sw.ElapsedMilliseconds);
        }

        _out.WriteLine("fastest hit " + best + " ms");
        Assert.Equal(92f, sp.Health);
        Assert.True(best < 150, "each hit waited " + best + " ms");
    }

    [Fact]
    public void LlAdjustDamageOutsideOnDamageIsAnError()
    {
        using var h = new SchedulerHarness(withYEngine: true);
        SchedulerHarnessYEngine.Rez(h, h.Prim, @"default { state_entry() { llAdjustDamage(0, 1.0); llSay(0, ""after""); } }");
        PumpUntil(h, () => h.Said.Contains("after"));
        Assert.Contains(h.SaidOn, s => s.Channel == 0x7FFFFFFF && s.Message.Contains("llAdjustDamage"));
    }

    [Fact]
    public void LlGetEnvGivesTheCombatSettingsAndTheCombatChannelCanBeRestricted()
    {
        using var h = new SchedulerHarness(withYEngine: true);
        Assert.True(h.Scene.CombatSettings.TrySet("damage_limit", "12.5", out _));
        Assert.True(h.Scene.CombatSettings.TrySet("restrict_combat_log", "on", out _));
        SchedulerHarnessYEngine.Rez(h, h.Prim, @"default { state_entry() {
            llRegionSay(COMBAT_CHANNEL, ""no1""); llSay(COMBAT_CHANNEL, ""no2""); llShout(COMBAT_CHANNEL, ""no3""); llWhisper(COMBAT_CHANNEL, ""no4"");
            llSay(0, ""env "" + llGetEnv(""damage_limit"") + ""|"" + llGetEnv(""restrict_combat_log"") + ""|"" + llGetEnv(""no_such_key"") + ""|"" + COMBAT_LOG_ID);
        } }");
        PumpUntil(h, () => h.Said.Any(s => s.StartsWith("env")));
        Dump(h);
        Assert.Contains("env 12.5|1||45e0fcfa-2268-4490-a51c-3e51bdfe80d1", h.Said);
        Assert.DoesNotContain(h.Said, s => s.StartsWith("no"));
    }
}
