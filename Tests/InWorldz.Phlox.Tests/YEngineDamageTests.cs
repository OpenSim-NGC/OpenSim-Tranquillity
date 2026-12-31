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
using System.Threading;
using Nini.Config;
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

    private static void OneWorker(IConfigSource config)
    {
        config.AddConfig("YEngine").Set("NumThreadScriptWorkers", 1);
        IConfig ossl = config.AddConfig("OSSL");
        ossl.Set("AllowOSFunctions", true);
        ossl.Set("OSFunctionThreatLevel", "Severe");
    }

    /// <summary>
    /// A script that deals damage waits without the engine's worker thread, so on_damage can run and adjust it even
    /// where there is only one. The script goes on after the damage has landed.
    /// </summary>
    [Theory]
    [InlineData("llDamage(target, 20.0, DAMAGE_TYPE_GENERIC)")]
    [InlineData("osCauseDamage(target, 20.0)")]
    [InlineData("llSetHealth(target, 80.0)")]
    public void OnDamageAdjustsAScriptsDamageWithOneWorkerThread(string deal)
    {
        using var h = new SchedulerHarness(OneWorker, withYEngine: true);
        // osCauseDamage asks the parcel; the scene's stand-in land channel makes a new one for each lookup
        var land = new OpenSim.Region.CoreModules.World.Land.LandManagementModule();
        SceneHelpers.SetupSceneModules(h.Scene, h.Config, land);
        land.EventManagerOnNoLandDataFromStorage();
        h.Scene.GetLandData(h.Prim.GetWorldPosition()).Flags |= (uint)OpenMetaverse.ParcelFlags.AllowDamage;
        var sp = Vulnerable(h);
        Wear(h, sp, Halver);

        SchedulerHarnessYEngine.Rez(h, h.Prim, @"default { state_entry() {
            key target = """ + sp.UUID + @""";
            " + deal + @";
            llSay(0, ""after "" + (string)llRound(llGetHealth(target)));
        } }");
        PumpUntil(h, () => h.Said.Any(s => s.StartsWith("after")) && h.Said.Any(s => s.StartsWith("fd")));

        Dump(h);
        Assert.Contains("od 1 20 now 10", h.Said);
        Assert.Contains("after 90", h.Said);
        Assert.Contains("fd 10 type 0 of 20", h.Said);
        Assert.Equal(90f, sp.Health);
    }

    /// <summary>A script that is reset while its damage waits is not woken from what it does next.</summary>
    [Fact]
    public void AResetScriptIsNotWokenByTheDamageItDealt()
    {
        using var h = new SchedulerHarness(OneWorker, withYEngine: true);
        var sp = Vulnerable(h);
        using var waiting = new ManualResetEventSlim();
        using var goOn = new ManualResetEventSlim();
        h.Scene.EventManager.OnAvatarDamage += (_, _) => { waiting.Set(); goOn.Wait(TimeSpan.FromSeconds(30)); };
        UUID shooter = SchedulerHarnessYEngine.Rez(h, h.Prim, @"default {
            state_entry() { if (llGetObjectDesc() == ""reset"") llSleep(300.0); llSay(0, ""woken""); }
            link_message(integer s, integer n, string m, key id) { llSetObjectDesc(""reset""); llDamage(""" + sp.UUID + @""", 20.0, DAMAGE_TYPE_GENERIC); llSay(0, ""not reset""); }
        }");
        Assert.True(PumpUntil(h, () => h.Said.Contains("woken")), "the shooter did not start");
        OpenSim.Region.ScriptEngine.Yengine.XMRInstance script = null;
        DateTime until = default;

        try
        {
            h.YEngine.PostScriptEvent(shooter, new OpenSim.Region.ScriptEngine.Shared.EventParams("link_message",
                new object[] { 0, 0, "shoot", "" }, null));
            Assert.True(PumpUntil(h, () => waiting.IsSet), "the damage did not come");
            h.YEngine.ResetScript(shooter);
            Assert.True(PumpUntil(h, () => (script = h.YEngine.m_SleepQueue.PeekHead())?.m_ItemID == shooter
                && script.m_SleepUntil > DateTime.UtcNow.AddSeconds(200)), "the shooter does not sleep");
            until = script.m_SleepUntil;
        }
        finally
        {
            goOn.Set();
        }
        Assert.True(PumpUntil(h, () => sp.Health == 80f), "the damage did not land");
        // The wake-up would follow at once; the sleep itself lasts far longer than this looks for it
        h.PumpUntil(() => script.m_SleepUntil != until, TimeSpan.FromSeconds(2));

        Dump(h);
        Assert.Equal(until, script.m_SleepUntil);
        Assert.Single(h.Said, "woken");
        Assert.DoesNotContain("not reset", h.Said);
        Assert.Equal(80f, sp.Health);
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
