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
using OpenSim.Framework;
using OpenSim.Region.Framework.Scenes;
using OpenSim.Region.PhysicsModules.SharedBase;
using OpenSim.Tests.Common;
using Xunit;

namespace InWorldz.Phlox.Tests;

/// <summary>
/// The SL damage events off the one door, in SL order: on_damage (before, adjustable,
/// waited on), apply, final_damage (what landed), on_death. Wiki: on_damage, final_damage,
/// llDetectedDamage ([damage, damage_type, original_damage]), llAdjustDamage(number, new_damage), llDamage.
/// The harness drives the scheduler by hand, so the region-side call that waits on on_damage runs on a
/// second thread while the test thread pumps - the same shape as production, where physics or an async
/// syscall thread waits and the script thread runs the handlers.
/// </summary>
// No longer in "phlox-state": this class touches no process-wide state, so it runs in parallel.
public class DamageEventsTests
{
    private readonly ITestOutputHelper _out;
    public DamageEventsTests(ITestOutputHelper o) { _out = o; }

    private static ScenePresence Vulnerable(SchedulerHarness h)
    {
        var client = h.AddClient();
        var sp = h.Scene.GetScenePresence(client.AgentId);
        Assert.NotNull(sp);
        sp.Invulnerable = false;
        h.Scene.RegionInfo.RegionSettings.AllowDamage = true;
        return sp;
    }

    private static void Wear(ScenePresence sp, SceneObjectGroup sog)
    {
        sog.AttachedAvatar = sp.UUID;
        sp.AddAttachment(sog);
    }

    /// <summary>Run the region-side damage on another thread and pump the scheduler until it returns.</summary>
    private static void DamageWhilePumping(SchedulerHarness h, Action damage, Func<bool> landed, int maxMs = 30000)
    {
        var t = Task.Run(damage);
        var sw = System.Diagnostics.Stopwatch.StartNew();
        while (!t.IsCompleted && sw.ElapsedMilliseconds < maxMs) h.PumpOnce();
        Assert.True(t.IsCompleted, "the damage call did not return");
        t.GetAwaiter().GetResult();
        h.PumpFor(TimeSpan.FromMilliseconds(300));   // let final_damage handlers run
        h.PumpUntil(landed);                         // And wait for the line the caller asserts
    }

    private const string Halver = @"default {
        state_entry() { llSay(0, ""up""); }
        on_damage(integer n) {
            list d = llDetectedDamage(0);
            llSay(0, ""od="" + (string)n + "":"" + (string)llList2Float(d, 0) + ""/"" + (string)llList2Integer(d, 1) + ""/"" + (string)llList2Float(d, 2) + "" from "" + llDetectedKey(0));
            llAdjustDamage(0, llList2Float(d, 0) / 2.0);
        }
        final_damage(integer n) {
            list d = llDetectedDamage(0);
            llSay(0, ""fd="" + (string)n + "":"" + (string)llList2Float(d, 0) + ""/"" + (string)llList2Integer(d, 1) + ""/"" + (string)llList2Float(d, 2));
        }
    }";

    [Fact]
    public void OnDamageCanHalveTheDamageAndFinalDamageReportsWhatLanded()
    {
        using var h = new SchedulerHarness();
        var sp = Vulnerable(h);
        h.RezScript(Halver);
        h.PumpUntil(() => h.Said.Contains("up"));
        Assert.Contains("up", h.Said);
        Wear(sp, h.Prim.ParentGroup);

        var src = UUID.Random();
        DamageWhilePumping(h, () => sp.ApplyDamage(src, UUID.Random(), 0, 20f, 5 /* DAMAGE_TYPE_FIRE */, true),
            () => h.Said.Contains("fd=1:10.000000/5/20.000000"));

        _out.WriteLine("said=[" + string.Join(" | ", h.Said) + "]");
        Assert.Contains(h.Said, s => s.StartsWith("od=1:20.000000/5/20.000000 from " + src));
        Assert.Contains("fd=1:10.000000/5/20.000000", h.Said);
        Assert.Equal(90f, sp.Health);
    }

    [Fact]
    public void AnAttachmentWithoutOnDamageStillGetsFinalDamage()
    {
        using var h = new SchedulerHarness();
        var sp = Vulnerable(h);
        h.RezScript(Halver);
        var second = SceneHelpers.AddSceneObject(h.Scene, "second attachment", sp.UUID);
        h.RezScriptInto(second.RootPart, @"default {
            state_entry() { llSay(0, ""up2""); }
            final_damage(integer n) { llSay(0, ""fd2="" + (string)llList2Float(llDetectedDamage(0), 0)); }
        }");
        h.PumpUntil(() => h.Said.Contains("up") && h.Said.Contains("up2"));
        Assert.Contains("up", h.Said);
        Assert.Contains("up2", h.Said);
        Wear(sp, h.Prim.ParentGroup);
        Wear(sp, second);

        DamageWhilePumping(h, () => sp.ApplyDamage(UUID.Random(), UUID.Random(), 0, 20f, 0, true),
            () => h.Said.Contains("fd2=10.000000"));

        _out.WriteLine("said=[" + string.Join(" | ", h.Said) + "]");
        Assert.Contains("fd2=10.000000", h.Said);       // the halver's adjustment is what everyone sees land
        Assert.Equal(90f, sp.Health);
    }

    [Fact]
    public void LlDamageFromAPrimReachesTheWornAttachmentWithThePrimAsDetectedKey()
    {
        using var h = new SchedulerHarness();
        var sp = Vulnerable(h);
        // the worn attachment: a second prim so the harness prim can be the shooter
        var worn = SceneHelpers.AddSceneObject(h.Scene, "worn", sp.UUID);
        h.RezScriptInto(worn.RootPart, @"default {
            state_entry() { llSay(0, ""wup""); }
            on_damage(integer n) { llSay(0, ""hit by "" + llDetectedKey(0) + "" owner "" + llDetectedOwner(0) + "" amt "" + (string)llList2Float(llDetectedDamage(0), 0)); }
        }");
        h.PumpUntil(() => h.Said.Contains("wup"));
        Assert.Contains("wup", h.Said);
        Wear(sp, worn);

        h.RezScript("default { state_entry() { llDamage(\"" + sp.UUID + "\", 10, DAMAGE_TYPE_GENERIC); llSay(0, \"shot\"); } }");
        var sw = System.Diagnostics.Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < 30000 && !(h.Said.Any(s => s.StartsWith("hit by")) && h.Said.Contains("shot"))) h.PumpOnce();
        h.PumpFor(TimeSpan.FromMilliseconds(300));

        _out.WriteLine("said=[" + string.Join(" | ", h.Said) + "]");
        Assert.Contains("hit by " + h.Prim.UUID + " owner " + h.Prim.OwnerID + " amt 10.000000", h.Said);
        Assert.Contains("shot", h.Said);
        Assert.Equal(90f, sp.Health);
    }

    [Fact]
    public void LlAdjustDamageOutsideOnDamageIsAnErrorNotAChange()
    {
        using var h = new SchedulerHarness();
        var sp = Vulnerable(h);
        h.RezScript("default { state_entry() { llAdjustDamage(0, 1.0); llSay(0, \"after\"); } }");
        h.PumpFor(TimeSpan.FromSeconds(1));
        h.PumpUntil(() => h.Said.Contains("after") && h.SaidOn.Any(s => s.Channel == 0x7FFFFFFF && s.Message.Contains("llAdjustDamage")));

        Assert.Contains("after", h.Said);
        Assert.Contains(h.SaidOn, s => s.Channel == 0x7FFFFFFF && s.Message.Contains("llAdjustDamage"));
        Assert.Equal(100f, sp.Health);
    }

    private const string Reporter = @"default {
        state_entry() { llSay(0, ""rup""); }
        on_damage(integer n) { llSay(0, ""on "" + (string)n + "" "" + llDetectedName(0) + "" rez "" + (string)llDetectedRezzer(0)); }
        final_damage(integer n) { llSay(0, ""final "" + (string)n + "" "" + llDetectedName(0) + "" rez "" + (string)llDetectedRezzer(0)); }
    }";

    private static void WearReporter(SchedulerHarness h, ScenePresence sp)
    {
        var worn = SceneHelpers.AddSceneObject(h.Scene, "reporter", sp.UUID);
        h.RezScriptInto(worn.RootPart, Reporter);
        h.PumpUntil(() => h.Said.Contains("rup"));
        Assert.Contains("rup", h.Said);
        Wear(sp, worn);
    }

    /// <summary>
    /// A bullet dies on contact, but both damage events still say what it was and who fired it:
    /// final_damage runs after it has left the scene.
    /// </summary>
    [Fact]
    public void ABulletIsStillKnownInOnDamageAndFinalDamage()
    {
        using var h = new SchedulerHarness();
        var sp = Vulnerable(h);
        WearReporter(h, sp);
        var gun = UUID.Random();
        var bullet = SceneHelpers.AddSceneObject(h.Scene, "bullet", UUID.Random());
        bullet.Damage = 10f;
        bullet.RezzerID = gun;
        uint id = bullet.RootPart.LocalId;

        DamageWhilePumping(h, () => sp.PhysicsCollisionUpdate(new CollisionEventUpdate(new Dictionary<uint, ContactPoint>
            { { id, new ContactPoint(Vector3.Zero, Vector3.UnitZ, 0f) } })), () => h.Said.Any(s => s.StartsWith("final")));

        _out.WriteLine("said=[" + string.Join(" | ", h.Said) + "]");
        Assert.Contains("on 1 bullet rez " + gun, h.Said);
        Assert.Contains("final 1 bullet rez " + gun, h.Said);
        Assert.Equal(90f, sp.Health);
        Assert.Null(h.Scene.GetSceneObjectPart(id));
    }

    /// <summary>A linked bullet that touches with two prims in one frame still deals its damage once.</summary>
    [Fact]
    public void ALinkedBulletDealsItsDamageOnce()
    {
        using var h = new SchedulerHarness();
        var sp = Vulnerable(h);
        var bullet = SceneHelpers.CreateSceneObject(2, UUID.Random(), "bullet", 0x40);
        h.Scene.AddNewSceneObject(bullet, false);
        bullet.Damage = 10f;
        var contacts = bullet.Parts.ToDictionary(p => p.LocalId, _ => new ContactPoint(Vector3.Zero, Vector3.UnitZ, 0f));
        Assert.Equal(2, contacts.Count);

        sp.PhysicsCollisionUpdate(new CollisionEventUpdate(contacts));

        Assert.Equal(90f, sp.Health);
        Assert.All(contacts.Keys, id => Assert.Null(h.Scene.GetSceneObjectPart(id)));
    }

    /// <summary>Damage allowed on the parcel alone is enough for llDamage; allowed nowhere, it does nothing.</summary>
    [Theory]
    [InlineData(true, 90f)]
    [InlineData(false, 100f)]
    public void LlDamageFollowsTheParcelWhenTheRegionForbidsDamage(bool parcelAllows, float expected)
    {
        using var h = new SchedulerHarness();
        var sp = Vulnerable(h);
        h.Scene.RegionInfo.RegionSettings.AllowDamage = false;
        // The scene's stand-in land channel makes a new parcel for each lookup, so its flags cannot be set
        var lmm = new OpenSim.Region.CoreModules.World.Land.LandManagementModule();
        SceneHelpers.SetupSceneModules(h.Scene, h.Config, lmm);
        lmm.EventManagerOnNoLandDataFromStorage();
        LandData land = h.Scene.GetLandData(h.Prim.GetWorldPosition());
        Assert.NotNull(land);
        if (parcelAllows) land.Flags |= (uint)ParcelFlags.AllowDamage;
        else land.Flags &= ~(uint)ParcelFlags.AllowDamage;
        sp.Invulnerable = false;

        h.RezScript("default { state_entry() { llDamage(\"" + sp.UUID + "\", 10, DAMAGE_TYPE_GENERIC); llSay(0, \"shot\"); } }");
        h.PumpUntil(() => h.Said.Contains("shot"));

        Assert.Contains("shot", h.Said);
        Assert.Equal(expected, sp.Health);
    }

    /// <summary>SL wiki, llDamage: on_damage is not raised for an attachment of the target; final_damage is.</summary>
    [Fact]
    public void DamageFromTheTargetsOwnAttachmentSkipsOnDamage()
    {
        using var h = new SchedulerHarness();
        var sp = Vulnerable(h);
        WearReporter(h, sp);
        Wear(sp, h.Prim.ParentGroup);

        h.RezScript("default { state_entry() { llDamage(\"" + sp.UUID + "\", 10, DAMAGE_TYPE_GENERIC); llSay(0, \"shot\"); } }");
        h.PumpUntil(() => h.Said.Contains("shot") && h.Said.Any(s => s.StartsWith("final")));
        h.PumpFor(TimeSpan.FromMilliseconds(300));

        _out.WriteLine("said=[" + string.Join(" | ", h.Said) + "]");
        Assert.DoesNotContain(h.Said, s => s.StartsWith("on "));
        Assert.Contains(h.Said, s => s.StartsWith("final 1 "));
        Assert.Equal(90f, sp.Health);
    }

    /// <summary>The same for the object the target sits on.</summary>
    [Fact]
    public void DamageFromTheTargetsSeatSkipsOnDamage()
    {
        using var h = new SchedulerHarness();
        var sp = Vulnerable(h);
        WearReporter(h, sp);
        h.Prim.SitTargetPosition = new Vector3(0, 0, 1);
        sp.AbsolutePosition = h.Prim.AbsolutePosition;
        sp.HandleAgentRequestSit(sp.ControllingClient, sp.UUID, h.Prim.UUID, Vector3.Zero);
        sp.HandleAgentSit(sp.ControllingClient, sp.UUID);
        Assert.Same(h.Prim, sp.ParentPart);

        sp.ApplyDamage(h.Prim.UUID, h.Prim.OwnerID, h.Prim.LocalId, 10f, 0, true);
        h.PumpUntil(() => h.Said.Any(s => s.StartsWith("final")));

        Assert.DoesNotContain(h.Said, s => s.StartsWith("on "));
        Assert.Contains(h.Said, s => s.StartsWith("final 1 "));
        Assert.Equal(90f, sp.Health);
    }
}
