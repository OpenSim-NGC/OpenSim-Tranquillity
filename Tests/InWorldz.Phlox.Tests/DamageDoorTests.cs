/* Copyright (c) 2026 Legion Builds
 *
 * This Source Code Form is subject to the terms of the Mozilla Public
 * License, v. 2.0. If a copy of the MPL was not distributed with this
 * file, You can obtain one at https://mozilla.org/MPL/2.0/.
 */

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using OpenMetaverse;
using OpenSim.Region.Framework.Scenes;
using OpenSim.Region.PhysicsModules.SharedBase;
using OpenSim.Tests.Common;
using Xunit;

namespace InWorldz.Phlox.Tests;

/// <summary>
/// Damage reaches ScenePresence.Health through ONE door, ApplyDamage, and nothing
/// changes for the caller: a collision with a Damage-bearing prim, a fall onto the ground and a
/// scripted llAdjustDamage take exactly what they took before, and Health 0 still fires
/// EventManager.OnAvatarKilled. These are characterisation tests - green before the refactor, green
/// after - so the PART 2 events can hang off the door without moving a number.
/// </summary>
// No longer in "phlox-state": this class touches no process-wide state, so it runs in parallel.
public class DamageDoorTests
{
    private static ScenePresence Vulnerable(SchedulerHarness h)
    {
        var client = h.AddClient();
        var sp = h.Scene.GetScenePresence(client.AgentId);
        Assert.NotNull(sp);
        sp.Invulnerable = false;                       // the test scene has no damage parcel
        h.Scene.RegionInfo.RegionSettings.AllowDamage = true;
        Assert.Equal(100f, sp.Health);
        return sp;
    }

    private static void Collide(ScenePresence sp, uint localId, float relativeSpeed)
    {
        var cp = new ContactPoint(Vector3.Zero, Vector3.UnitZ, 0f) { RelativeSpeed = relativeSpeed };
        sp.PhysicsCollisionUpdate(new CollisionEventUpdate(new Dictionary<uint, ContactPoint> { { localId, cp } }));
    }

    [Fact]
    public void CollisionWithADamagePrimTakesItsDamageAndTheDamagePrimDies()
    {
        using var h = new SchedulerHarness();
        var sp = Vulnerable(h);
        var sog = SceneHelpers.AddSceneObject(h.Scene, "spike", UUID.Random());
        sog.Damage = 10f;

        Collide(sp, sog.RootPart.LocalId, 0f);

        Assert.Equal(90f, sp.Health);
        Assert.Null(h.Scene.GetSceneObjectPart(sog.RootPart.LocalId));   // llSetDamage prims die on contact
    }

    [Fact]
    public void GroundFallTakesTheVelocitySquaredRule()
    {
        using var h = new SchedulerHarness();
        var sp = Vulnerable(h);

        Collide(sp, 0, -10f);                          // 0.01 * 10 * 10

        Assert.Equal(99f, sp.Health, 3);
        Collide(sp, 0, -4f);                           // under the -5 threshold: nothing
        Assert.Equal(99f, sp.Health, 3);
    }

    // PART 1 drove this through llAdjustDamage(key, amount), the OpenSim-form door; PART 2 gave that name
    // its SL signature (number, new_damage), so the scripted door is llDamage now - same door, same numbers.
    [Fact]
    public void ScriptedDamageTakesTheAmountAndAHealClampsAt100()
    {
        using var h = new SchedulerHarness();
        var sp = Vulnerable(h);
        h.RezScript("default { state_entry() { llDamage(\"" + sp.UUID + "\", 30, DAMAGE_TYPE_GENERIC); llSay(0, \"h=\" + (string)llGetHealth(\"" + sp.UUID + "\")); llDamage(\"" + sp.UUID + "\", -50, DAMAGE_TYPE_GENERIC); llSay(0, \"h2=\" + (string)llGetHealth(\"" + sp.UUID + "\")); } }");
        // Until the script has said both lines (was a fixed 3 s window, too short under load)
        var until = DateTime.UtcNow.AddSeconds(30);
        while (DateTime.UtcNow < until && !h.Said.Any(s => s.StartsWith("h2=", StringComparison.Ordinal))) h.PumpOnce();

        Assert.Contains("h=70.000000", h.Said);
        Assert.Contains("h2=100.000000", h.Said);
        Assert.Equal(100f, sp.Health);
    }

    [Fact]
    public void HealthReachingZeroFiresOnAvatarKilledOnce()
    {
        using var h = new SchedulerHarness();
        var sp = Vulnerable(h);
        var kills = new List<(uint killer, UUID who)>();
        h.Scene.EventManager.OnAvatarKilled += (k, who) => kills.Add((k, who.UUID));
        var sog = SceneHelpers.AddSceneObject(h.Scene, "cannonball", UUID.Random());
        sog.Damage = 100f;

        Collide(sp, sog.RootPart.LocalId, 0f);

        Assert.Equal(0f, sp.Health);
        Assert.Single(kills);
        Assert.Equal((sog.RootPart.LocalId, sp.UUID), kills[0]);
    }

    private static readonly TimeSpan Long = TimeSpan.FromSeconds(30);

    /// <summary>The avatar wears a script, so its collision damage may have to wait for on_damage.</summary>
    private static void WearAScript(SchedulerHarness h, ScenePresence sp)
    {
        var worn = SceneHelpers.AddSceneObject(h.Scene, "worn", sp.UUID);
        h.RezScriptInto(worn.RootPart, @"default { state_entry() { llSay(0, ""up""); } }");
        h.PumpUntil(() => h.Said.Contains("up"));
        Assert.Contains("up", h.Said);
        worn.AttachedAvatar = sp.UUID;
        sp.AddAttachment(worn);
    }

    private static uint Bullet(SchedulerHarness h, float damage)
    {
        var sog = SceneHelpers.AddSceneObject(h.Scene, "bullet " + damage, UUID.Random());
        sog.Damage = damage;
        return sog.RootPart.LocalId;
    }

    /// <summary>
    /// The physics step goes on while on_damage runs, and the bullet is gone at once, so it cannot hit again. Hits made
    /// meanwhile land after that one, as one batch.
    /// </summary>
    [Fact]
    public void ACollisionDoesNotHoldUpTheRegionWhileOnDamageRuns()
    {
        using var h = new SchedulerHarness();
        var sp = Vulnerable(h);
        WearAScript(h, sp);
        using var running = new ManualResetEventSlim();
        using var goOn = new ManualResetEventSlim();
        using var landed = new CountdownEvent(3);
        var batches = new List<string>();
        h.Scene.EventManager.OnAvatarDamage += (_, _) => { running.Set(); goOn.Wait(Long); };
        h.Scene.EventManager.OnAvatarDamageApplied += (_, batch) =>
        {
            batches.Add(string.Join("+", batch.Select(d => d.Amount)));
            landed.Signal(batch.Count);
        };

        uint first = Bullet(h, 10f);
        Task step = Task.Run(() => Collide(sp, first, 0f));
        try
        {
            Assert.True(running.Wait(Long), "on_damage did not run");
            Assert.True(step.Wait(TimeSpan.FromSeconds(10)), "the physics step waits for on_damage");
            Assert.Null(h.Scene.GetSceneObjectPart(first));
            Assert.Equal(100f, sp.Health);
            Collide(sp, Bullet(h, 5f), 0f);
            Collide(sp, Bullet(h, 3f), 0f);
        }
        finally
        {
            goOn.Set();
        }

        Assert.True(landed.Wait(Long), "the damage did not land");
        Assert.Equal(new[] { "10", "5+3" }, batches);
        Assert.Equal(82f, sp.Health);
    }

    /// <summary>
    /// Hits that waited count physics frame by physics frame, whether they are applied together (after 10) or not (after
    /// 100): healing does not undo a death in the frame before it but still heals, and what it gives above 100 does not
    /// take up later damage.
    /// </summary>
    [Theory]
    [InlineData(10f, 95f, -20f, 20f, 1)]
    [InlineData(10f, -50f, 30f, 70f, 0)]
    [InlineData(100f, 5f, -20f, 20f, 1)]
    public void HitsThatWaitedCountFrameByFrame(float first, float second, float third, float health, int deaths)
        => WhileOnDamageRuns(first, (h, sp) =>
        {
            Collide(sp, Bullet(h, second), 0f);
            Collide(sp, Bullet(h, third), 0f);
        }, health, deaths);

    /// <summary>
    /// A hit that a script makes into healing does nothing after a death in an earlier frame, whether both are applied
    /// together (after 10) or not (after 100).
    /// </summary>
    [Theory]
    [InlineData(10f, 95f)]
    [InlineData(100f, 5f)]
    public void AHitMadeIntoHealingDoesNotCountAfterTheDeath(float first, float second)
        => WhileOnDamageRuns(first, (h, sp) =>
        {
            h.Scene.EventManager.OnAvatarDamage += (_, batch) =>
            {
                foreach (DamageEntry d in batch.Where(d => d.Amount == 7f))
                    d.Adjust(-10f, UUID.Random(), "armour");
            };
            Collide(sp, Bullet(h, second), 0f);
            Collide(sp, Bullet(h, 7f), 0f);
            Collide(sp, Bullet(h, -20f), 0f);
        }, 20f, 1);

    /// <summary>A physics frame with many hits before it is still applied as one: its healing prevents the death.</summary>
    [Fact]
    public void AFrameIsNotDividedWhenManyHitsWait()
        => WhileOnDamageRuns(10f, (h, sp) =>
        {
            for (int i = 0; i < 31; i++)
                Collide(sp, Bullet(h, 1f), 0f);
            var contact = new ContactPoint(Vector3.Zero, Vector3.UnitZ, 0f);
            sp.PhysicsCollisionUpdate(new CollisionEventUpdate(new Dictionary<uint, ContactPoint>
                { { Bullet(h, 70f), contact }, { Bullet(h, -20f), contact } }));
        }, 9f, 0);

    /// <summary>Makes a hit, and more while on_damage runs for it, and waits for the health and deaths that follow.</summary>
    private static void WhileOnDamageRuns(float first, Action<SchedulerHarness, ScenePresence> more, float health, int deaths)
    {
        using var h = new SchedulerHarness();
        var sp = Vulnerable(h);
        WearAScript(h, sp);
        using var running = new ManualResetEventSlim();
        using var goOn = new ManualResetEventSlim();
        int kills = 0;
        h.Scene.EventManager.OnAvatarDamage += (_, _) => { running.Set(); goOn.Wait(Long); };
        h.Scene.EventManager.OnAvatarKilled += (_, _) => Interlocked.Increment(ref kills);

        uint bullet = Bullet(h, first);
        Task step = Task.Run(() => Collide(sp, bullet, 0f));
        try
        {
            Assert.True(running.Wait(Long), "on_damage did not run");
            Assert.True(step.Wait(TimeSpan.FromSeconds(10)), "the physics step waits for on_damage");
            more(h, sp);
        }
        finally
        {
            goOn.Set();
        }

        SpinWait.SpinUntil(() => sp.Health == health && Volatile.Read(ref kills) == deaths, TimeSpan.FromSeconds(10));
        Assert.Equal((health, deaths), (sp.Health, Volatile.Read(ref kills)));
    }

    /// <summary>A hit from before the avatar died does not hurt it once it lives again, and its scripts do not hear of it.</summary>
    [Fact]
    public void AHitThatWaitedDoesNotOutliveTheAvatar()
    {
        using var h = new SchedulerHarness();
        var sp = Vulnerable(h);
        Assert.True(h.Scene.CombatSettings.TrySet("invulnerability_time", "0", out _));
        WearAScript(h, sp);
        using var running = new ManualResetEventSlim();
        using var goOn = new ManualResetEventSlim();
        using var alive = new ManualResetEventSlim();
        using var last = new ManualResetEventSlim();
        var landed = new List<float>();
        var asked = new List<float>();
        h.Scene.EventManager.OnAvatarDamage += (_, batch) =>
        {
            lock (asked) asked.AddRange(batch.Select(d => d.Amount));
            running.Set();
            goOn.Wait(Long);
        };
        h.Scene.EventManager.OnAvatarDamageApplied += (_, batch) =>
        {
            lock (landed) landed.AddRange(batch.Select(d => d.Amount));
            if (batch.Exists(d => d.Amount == 3f)) last.Set();
        };
        h.Scene.EventManager.OnAvatarKilled += (_, dead) => { dead.setHealthWithUpdate(100f); alive.Set(); };

        uint fatal = Bullet(h, 100f);
        Task step = Task.Run(() => Collide(sp, fatal, 0f));
        try
        {
            Assert.True(running.Wait(Long), "on_damage did not run");
            Assert.True(step.Wait(TimeSpan.FromSeconds(10)), "the physics step waits for on_damage");
            Collide(sp, Bullet(h, 5f), 0f);
        }
        finally
        {
            goOn.Set();
        }
        Assert.True(alive.Wait(Long), "the avatar did not die");
        Collide(sp, Bullet(h, 3f), 0f);

        Assert.True(last.Wait(Long), "the last hit did not land");
        lock (landed) Assert.Equal(new[] { 100f, 3f }, landed);
        lock (asked) Assert.Equal(new[] { 100f, 3f }, asked);
        Assert.Equal(97f, sp.Health);
    }

    /// <summary>
    /// Something else kills the avatar, which lives again, or takes it away, while on_damage runs for a hit: that hit
    /// does nothing any more.
    /// </summary>
    [Theory]
    [InlineData("dies")]
    [InlineData("crosses")]
    [InlineData("is protected")]
    public void AHitDoesNothingWhenTheAvatarIsNoLongerThereToTakeIt(string what)
    {
        using var h = new SchedulerHarness();
        var sp = Vulnerable(h);
        Assert.True(h.Scene.CombatSettings.TrySet("invulnerability_time", "0", out _));
        var landed = new List<float>();
        h.Scene.EventManager.OnAvatarDamageApplied += (_, batch) => landed.AddRange(batch.Select(d => d.Amount));
        h.Scene.EventManager.OnAvatarKilled += (_, dead) => dead.setHealthWithUpdate(100f);
        h.Scene.EventManager.OnAvatarDamage += (_, batch) =>
        {
            if (batch[0].Amount != 10f)
                return;
            if (what == "dies") sp.ApplyDamage(UUID.Random(), UUID.Random(), 0, 200f, 0, true);
            else if (what == "crosses") sp.IsInTransit = true;
            else sp.Invulnerable = true;
        };

        sp.ApplyDamage(UUID.Random(), UUID.Random(), 0, 10f, 0, true);

        Assert.Equal(what == "dies" ? new[] { 200f } : Array.Empty<float>(), landed);
        Assert.Equal(100f, sp.Health);
    }

    /// <summary>
    /// Where no script is worn, or none may adjust damage, it lands within the step, and nothing is asked that could
    /// hold it up.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ACollisionLandsAtOnceWhereNoScriptCanAdjustIt(bool worn)
    {
        using var h = new SchedulerHarness();
        var sp = Vulnerable(h);
        if (worn)
        {
            Assert.True(h.Scene.CombatSettings.TrySet("allow_damage_adjust", "0", out _));
            WearAScript(h, sp);
        }
        int thread = 0;
        bool asked = false;
        h.Scene.EventManager.OnAvatarDamage += (_, _) => asked = true;
        h.Scene.EventManager.OnAvatarDamageApplied += (_, _) => thread = System.Environment.CurrentManagedThreadId;

        Collide(sp, Bullet(h, 10f), 0f);

        Assert.Equal(System.Environment.CurrentManagedThreadId, thread);
        Assert.False(asked);
        Assert.Equal(90f, sp.Health);
    }

    /// <summary>
    /// While on_damage runs for llSetHealth, the health can still change - the region's heartbeat heals under the same
    /// lock - and the health that was asked for is what the avatar has in the end.
    /// </summary>
    [Fact]
    public void SettingTheHealthDoesNotKeepOthersFromItWhileOnDamageRuns()
    {
        using var h = new SchedulerHarness();
        var sp = Vulnerable(h);
        sp.setHealthWithUpdate(40f);
        bool healed = false;
        float during = 0f;
        h.Scene.EventManager.OnAvatarDamage += (_, _) =>
        {
            healed = Task.Run(() => sp.Heal(20f)).Wait(TimeSpan.FromSeconds(10));
            during = sp.Health;
        };

        sp.SetHealthAbsolute(UUID.Random(), UUID.Random(), 0, 10f);

        Assert.True(healed, "healing waited for on_damage");
        Assert.Equal(60f, during);
        Assert.Equal(10f, sp.Health);
    }

    /// <summary>
    /// Health that a script set lower before the avatar died is not set afterwards, neither in its next life nor while
    /// it is dead, where it would heal.
    /// </summary>
    [Theory]
    [InlineData(100f, false)]
    [InlineData(0f, false)]
    [InlineData(100f, true)]
    [InlineData(0f, true)]
    public void AHealthSetBeforeADeathIsNotSetAfterIt(float after, bool whileOnDamageRuns)
    {
        using var h = new SchedulerHarness();
        var sp = Vulnerable(h);
        Assert.True(h.Scene.CombatSettings.TrySet("invulnerability_time", "0", out _));
        h.Scene.EventManager.OnAvatarKilled += (_, dead) => dead.setHealthWithUpdate(after);
        DamageEntry set = sp.DamageToHealth(UUID.Random(), UUID.Random(), 0, 40f);
        void Kill() => sp.ApplyDamage(UUID.Random(), UUID.Random(), 0, 200f, 0, true);
        if (whileOnDamageRuns)
            h.Scene.EventManager.OnAvatarDamage += (_, batch) => { if (batch[0] == set) Kill(); };
        else
            Kill();

        sp.ApplyDamage(new List<DamageEntry> { set }, true);
        Assert.Equal(after, sp.Health);
        sp.SetHealthAbsolute(UUID.Random(), UUID.Random(), 0, 40f);
        Assert.Equal(40f, sp.Health);
    }

    /// <summary>What a script makes of llSetHealth in on_damage counts, not the health that was asked for.</summary>
    [Fact]
    public void OnDamageCanStillAdjustASetHealth()
    {
        using var h = new SchedulerHarness();
        var sp = Vulnerable(h);
        h.Scene.EventManager.OnAvatarDamage += (_, batch) => batch[0].Adjust(batch[0].Amount / 2f, UUID.Random(), "armour");

        sp.SetHealthAbsolute(UUID.Random(), UUID.Random(), 0, 40f);

        Assert.Equal(70f, sp.Health);
    }
}
