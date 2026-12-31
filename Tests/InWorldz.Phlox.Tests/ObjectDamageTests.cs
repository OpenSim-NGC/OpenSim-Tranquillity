/* Copyright (c) 2026 Legion Builds
 *
 * This Source Code Form is subject to the terms of the Mozilla Public
 * License, v. 2.0. If a copy of the MPL was not distributed with this
 * file, You can obtain one at https://mozilla.org/MPL/2.0/.
 */

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using OpenMetaverse;
using OpenSim.Framework;
using OpenSim.Region.Framework.Scenes;
using OpenSim.Region.Framework.Scenes.Serialization;
using OpenSim.Region.PhysicsModules.SharedBase;
using OpenSim.Tests.Common;
using Xunit;

namespace InWorldz.Phlox.Tests;

/// <summary>
/// Combat 2.0 for objects, in both engines: damage events, health, bullets, seats, llDamage's throttle, rezzing with
/// damage and the DAMAGEABLE sensor filter (https://wiki.secondlife.com/wiki/Category:LSL_Combat2).
/// </summary>
[Collection("phlox-yengine")]
public class ObjectDamageTests : IDisposable
{
    private readonly SchedulerHarness h = new(withYEngine: true);

    public ObjectDamageTests() => h.Scene.RegionInfo.RegionSettings.AllowDamage = true;

    public void Dispose() => h.Dispose();

    private ScenePresence Avatar()
    {
        var sp = h.Scene.GetScenePresence(h.AddClient().AgentId);
        sp.Invulnerable = false;
        return sp;
    }

    private SceneObjectGroup Object(string name) => SceneHelpers.AddSceneObject(h.Scene, name, UUID.Random());

    private SceneObjectGroup Linkset(string name)
    {
        var sog = SceneHelpers.CreateSceneObject(2, UUID.Random(), name, 0x100 + (int)(m_next++ * 0x10));
        h.Scene.AddNewSceneObject(sog, false);
        return sog;
    }
    private int m_next;

    /// <summary>Starts a script and waits for its "up".</summary>
    private void Start(bool yengine, SceneObjectPart part, string source)
    {
        int before = h.Said.Count(s => s == "up");
        if (yengine) SchedulerHarnessYEngine.Rez(h, part, source);
        else h.RezScriptInto(part, source);
        WaitFor(() => h.Said.Count(s => s == "up") > before);
    }

    // At least one pump, which Phlox's scheduler needs before it takes events
    private void WaitFor(Func<bool> done)
    {
        int looks = 0;
        Assert.True(h.PumpUntil(() => looks++ > 0 && done(), TimeSpan.FromSeconds(20)), "said: " + string.Join(" | ", h.Said));
    }

    private void Pumping(Action hit)
    {
        var t = Task.Run(hit);
        Assert.True(h.PumpUntil(() => t.IsCompleted, TimeSpan.FromSeconds(30)), "the hit did not return");
        t.GetAwaiter().GetResult();
    }

    private void Damage(SceneObjectPart source, UUID target, float amount, int type = 0)
        => Pumping(() => Assert.True(h.Scene.DealDamage(source, target, amount, type)));

    private static CollisionEventUpdate Contact(uint id) => new(new Dictionary<uint, ContactPoint>
        { { id, new ContactPoint(Vector3.Zero, Vector3.UnitZ, 0.1f) } });

    private void Sit(ScenePresence sp, SceneObjectPart seat)
    {
        seat.SitTargetPosition = new Vector3(0, 0, 1);
        sp.AbsolutePosition = seat.GetWorldPosition() + new Vector3(0, 0, 1);
        sp.HandleAgentRequestSit(sp.ControllingClient, sp.UUID, seat.UUID, Vector3.Zero);
        sp.HandleAgentSit(sp.ControllingClient, sp.UUID);
        Assert.Same(seat, sp.ParentPart);
        sp.Invulnerable = false;
    }

    private const string Reporter = @"default {
        state_entry() { llSay(0, ""up""); }
        final_damage(integer n) {
            list d = llDetectedDamage(0);
            llSay(0, ""hit "" + (string)llDetectedLinkNumber(0) + "" "" + (string)((integer)llList2Float(d, 0)) + "" "" + (string)llList2Integer(d, 1) + "" "" + (string)((integer)llList2Float(d, 2)));
        }
    }";

    private const string Halver = @"default {
        state_entry() { llSay(0, ""up""); }
        on_damage(integer n) { llAdjustDamage(0, llList2Float(llDetectedDamage(0), 0) / 2.0); }
    }";

    // The way the wiki's object health scripts work
    private const string HealthScript = @"default {
        state_entry() {
            llSetLinkPrimitiveParamsFast(LINK_THIS, [PRIM_HEALTH, 100.0]);
            llSay(0, ""up"");
        }
        final_damage(integer n) {
            float health = llGetHealth(llGetKey());
            while (n--) health -= llList2Float(llDetectedDamage(n), 0);
            if (health < 0.0) health = 0.0;
            llSetLinkPrimitiveParamsFast(LINK_THIS, [PRIM_HEALTH, health]);
            llSay(0, ""health "" + (string)((integer)health) + "" ""
                + (string)((integer)llList2Float(llGetObjectDetails(llGetKey(), [OBJECT_HEALTH]), 0)) + "" ""
                + (string)((integer)llList2Float(llGetPrimitiveParams([PRIM_HEALTH]), 0)));
        }
    }";

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AScriptedObjectKeepsItsOwnHealth(bool yengine)
    {
        var crate = Object("crate");
        var gun = Object("gun");
        Start(yengine, crate.RootPart, HealthScript);
        Assert.Equal(100f, crate.RootPart.Health);

        Damage(gun.RootPart, crate.UUID, 30f);
        WaitFor(() => h.Said.Contains("health 70 70 70"));
        Damage(gun.RootPart, crate.UUID, 250f);
        WaitFor(() => h.Said.Contains("health 0 0 0"));
        Assert.False(crate.IsDeleted);   // what happens at 0 is the script's business
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void EveryScriptInTheObjectIsToldWhichPrimWasHit(bool yengine)
    {
        var target = Linkset("target");
        Start(yengine, target.RootPart, Reporter);
        Start(yengine, target.GetLinkNumPart(2), Reporter);
        Start(yengine, target.RootPart, Halver);

        Damage(Object("gun").RootPart, target.GetLinkNumPart(2).UUID, 40f, 5);

        WaitFor(() => h.Said.Count(s => s == "hit 2 20 5 40") == 2);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ABulletDamagesADamageableObjectAndDies(bool yengine)
    {
        var target = Linkset("target");
        Start(yengine, target.RootPart, Reporter);
        var bullet = Object("bullet");
        bullet.SetCollisionDamage(25f, 6);

        Pumping(() => bullet.RootPart.PhysicsCollision(Contact(target.GetLinkNumPart(2).LocalId)));

        WaitFor(() => h.Said.Contains("hit 2 25 6 25"));
        Assert.True(bullet.IsDeleted);
    }

    /// <summary>
    /// The physics step does not wait for on_damage, which is held here until the last bullet has hit. The bullets then
    /// land one after the other, in the order they hit.
    /// </summary>
    [Fact]
    public void BulletsDoNotHoldUpThePhysicsStep()
    {
        var target = Object("target");
        Start(false, target.RootPart, @"default {
            state_entry() { llSay(0, ""up""); }
            on_damage(integer n) { while (n--) llAdjustDamage(n, 1.0); }
            final_damage(integer n) { integer i; for (i = 0; i < n; ++i) llSay(0, ""type "" + (string)llList2Integer(llDetectedDamage(i), 1)); }
        }");
        var bullets = Enumerable.Range(0, 10).Select(i =>
        {
            var b = Object("bullet");
            b.SetCollisionDamage(25f, i);
            return b;
        }).ToArray();

        using var stepped = new System.Threading.ManualResetEventSlim();
        bool waited = false;
        h.Scene.EventManager.OnObjectDamage += (_, _) => waited = waited || !stepped.Wait(TimeSpan.FromSeconds(20));
        foreach (var b in bullets) b.RootPart.PhysicsCollision(Contact(target.LocalId));
        stepped.Set();
        Assert.All(bullets, b => Assert.True(b.IsDeleted));

        WaitFor(() => h.Said.Count(s => s.StartsWith("type ")) == 10);
        Assert.False(waited, "the physics step waited for on_damage");
        Assert.Equal(Enumerable.Range(0, 10).Select(i => "type " + i), h.Said.Where(s => s.StartsWith("type ")));
    }

    [Fact]
    public void ABulletIsNotSpentOnWhatItCannotDamage()
    {
        var bullet = Object("bullet");
        bullet.SetCollisionDamage(25f);
        var wall = Object("wall");
        bullet.RootPart.PhysicsCollision(Contact(wall.LocalId));
        bullet.RootPart.PhysicsCollision(Contact(0));   // the ground
        Assert.False(bullet.IsDeleted);

        var target = Object("target");
        Start(false, target.RootPart, Reporter);
        h.Scene.RegionInfo.RegionSettings.AllowDamage = false;
        bullet.RootPart.PhysicsCollision(Contact(target.LocalId));
        Assert.False(bullet.IsDeleted);
        bool reported = false;
        h.Scene.EventManager.OnObjectDamageApplied += (_, _) => reported = true;   // before DealDamage returns
        Damage(bullet.RootPart, target.UUID, 10f);
        Assert.False(reported);
        h.Scene.RegionInfo.RegionSettings.AllowDamage = true;
        Damage(bullet.RootPart, target.UUID, 10f);
        Assert.True(reported);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void DamageToASeatedAvatarGoesThroughItsSeat(bool yengine)
    {
        var chair = Object("chair");
        var gun = Object("gun");
        Start(yengine, chair.RootPart, Halver);
        var sp = Avatar();
        Sit(sp, chair.RootPart);

        Damage(gun.RootPart, sp.UUID, 40f);
        Assert.Equal(80f, sp.Health);           // the seat halved it
        Damage(gun.RootPart, chair.UUID, 20f);
        Assert.Equal(70f, sp.Health);           // and passes on what hits itself

        chair.RootPart.SitFlagsStored = 0x20;   // SIT_FLAG_NO_DAMAGE
        Damage(gun.RootPart, sp.UUID, 40f);
        Assert.Equal(70f, sp.Health);

        // What the seat or the avatar's own attachment does to it goes straight to the avatar
        Damage(chair.RootPart, sp.UUID, 10f);
        Assert.Equal(60f, sp.Health);
        var worn = Object("worn");
        worn.AttachedAvatar = sp.UUID;
        Damage(worn.RootPart, sp.UUID, 10f);
        Assert.Equal(50f, sp.Health);
    }

    /// <summary>The land under the seat decides, not that under the avatar.</summary>
    [Theory]
    [InlineData(20f, 100f)]
    [InlineData(80f, 60f)]
    public void DamageThroughASeatNeedsDamageLandUnderTheSeat(float seatX, float health)
    {
        var land = new StripLand(h.Scene, (50, UUID.Random()), (256, UUID.Random()));
        land.GetLandObject(60, 10).LandData.Flags |= (uint)ParcelFlags.AllowDamage;
        h.Scene.LandChannel = land;
        h.Scene.RegionInfo.RegionSettings.AllowDamage = false;
        var chair = Object("chair");
        chair.AbsolutePosition = new Vector3(seatX, 10f, 25f);
        var gun = Object("gun");
        gun.AbsolutePosition = new Vector3(60f, 10f, 25f);
        var sp = Avatar();
        Sit(sp, chair.RootPart);
        sp.OffsetPosition = new Vector3(60f - seatX, 0f, 0f);   // over the damage land either way
        Assert.True(h.Scene.AllowsDamageAt(sp.AbsolutePosition));

        Damage(gun.RootPart, sp.UUID, 40f);

        Assert.Equal(health, sp.Health);
    }

    [Fact]
    public void ABulletOnAVehicleHurtsEveryoneAboard()
    {
        var car = Linkset("car");
        var driver = Avatar();
        var passenger = Avatar();
        Sit(driver, car.RootPart);
        Sit(passenger, car.GetLinkNumPart(2));
        var bullet = Object("bullet");
        bullet.SetCollisionDamage(30f);

        bullet.RootPart.PhysicsCollision(Contact(car.LocalId));   // as furniture it takes no notice
        Assert.False(bullet.IsDeleted);
        Assert.Equal(100f, driver.Health);

        car.RootPart.AddFlag(PrimFlags.Physics);
        Assert.True(car.UsesPhysics);
        bullet.RootPart.PhysicsCollision(Contact(car.LocalId));
        Assert.True(bullet.IsDeleted);
        WaitFor(() => driver.Health == 70f && passenger.Health == 70f);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void LlDamageStopsAtTenCallsInThirtySeconds(bool yengine)
    {
        var target = Avatar();
        var gun = Object("gun");
        Start(yengine, gun.RootPart, @"default { state_entry() {
            integer i;
            for (i = 0; i < 12; ++i) llDamage(""" + target.UUID + @""", 1.0, 0);
            llDamage(""" + target.UUID + @""", -0.5, 0);
            llSay(0, ""up"");
        } }");
        WaitFor(() => target.Health == 90.5f);   // ten landed, and healing is not counted
        Assert.False(h.Scene.DealDamage(gun.RootPart, target.UUID, 1f, 0));
        Assert.True(h.Scene.DealDamage(gun.RootPart, Avatar().UUID, 1f, 0));       // another target
        Assert.True(h.Scene.DealDamage(Object("other").RootPart, target.UUID, 1f, 0));  // another source
        Assert.Contains(h.SaidOn, s => s.Channel == int.MaxValue && s.Message.Contains("at most 10 in 30 seconds"));
    }

    [Fact]
    public void TheLandownersObjectsAreNotThrottled()
    {
        var target = Avatar();
        var gun = Object("gun");
        h.Scene.LandChannel = new StripLand(h.Scene, (256, gun.OwnerID));
        target.Invulnerable = false;
        for (int i = 0; i < 15; i++)
            Assert.True(h.Scene.DealDamage(gun.RootPart, target.UUID, 1f, 0));
        Assert.Equal(85f, target.Health);
    }

    [Fact]
    public void ABulletWithNegativeDamageHeals()
    {
        var sp = Avatar();
        sp.ApplyDamage(UUID.Zero, UUID.Zero, 0, 60f, 0, true);
        var pill = Object("pill");
        pill.SetCollisionDamage(-25f);
        sp.PhysicsCollisionUpdate(Contact(pill.LocalId));
        Assert.Equal(65f, sp.Health);
        Assert.True(pill.IsDeleted);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ARezzedBulletHasTheDamageItWasRezzedWith(bool yengine)
    {
        var gun = Object("gun");
        float whenAdded = 0f;
        h.Scene.EventManager.OnObjectAddedToScene += sog => { if (sog != gun) whenAdded = sog.Damage; };
        TaskInventoryHelpers.AddSceneObject(h.Scene.AssetService, gun.RootPart, "bullet", UUID.Random(), gun.OwnerID);
        Start(yengine, gun.RootPart, @"default { state_entry() {
            llRezObjectWithParams(""bullet"", [REZ_DAMAGE, 35.0, REZ_DAMAGE_TYPE, DAMAGE_TYPE_FIRE]);
            llSay(0, ""up"");
        }
        object_rez(key id) {
            llSay(0, ""rezzed "" + llDumpList2String(llGetObjectDetails(id, [OBJECT_DAMAGE, OBJECT_DAMAGE_TYPE]), "" ""));
        } }");
        WaitFor(() => h.Said.Contains("rezzed 35.000000 5"));
        Assert.Equal(35f, whenAdded);   // before anything can touch it
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void TheSensorFindsOnlyObjectsThatHandleDamage(bool yengine)
    {
        var target = Object("target");
        Start(false, target.RootPart, Reporter);
        var plain = Object("plain");
        plain.RootPart.Health = 50f;   // health alone does not make it damageable
        var eye = Object("eye");
        Start(yengine, eye.RootPart, @"default {
            state_entry() { llSay(0, ""up""); llSensor("""", NULL_KEY, PASSIVE | ACTIVE | DAMAGEABLE, 90.0, PI); }
            sensor(integer n) {
                list names;
                while (n--) names += llDetectedName(n);
                llSay(0, ""saw "" + llDumpList2String(llListSort(names, 1, TRUE), "",""));
            }
            no_sensor() { llSay(0, ""saw nothing""); }
        }");
        WaitFor(() => h.Said.Any(s => s.StartsWith("saw")));
        Assert.Contains("saw target", h.Said);
    }

    /// <summary>DAMAGEABLE is the number of OpenSim's older NPC flag, which YEngine scripts use on its own.</summary>
    [Fact]
    public void AloneTheFlagStillFindsNpcsInYEngine()
    {
        var npcs = new OpenSim.Region.OptionalModules.World.NPC.NPCModule();
        var config = new Nini.Config.IniConfigSource();
        config.AddConfig("NPC").Set("Enabled", "true");
        npcs.Initialise(config);
        npcs.AddRegion(h.Scene);
        npcs.RegionLoaded(h.Scene);
        var target = Object("target");
        Start(false, target.RootPart, Reporter);
        var eye = Object("eye");
        npcs.CreateNPC("Test", "Bot", eye.AbsolutePosition + Vector3.UnitX, UUID.Random(), false, h.Scene, new AvatarAppearance());
        Start(true, eye.RootPart, @"default {
            state_entry() { llSay(0, ""up""); llSensor("""", NULL_KEY, 0x20, 90.0, PI); }
            sensor(integer n) { while (n--) llSay(0, ""saw "" + llDetectedName(n)); llSay(0, ""done""); }
            no_sensor() { llSay(0, ""done""); }
        }");
        WaitFor(() => h.Said.Contains("done"));
        Assert.Contains("saw Test Bot", h.Said);
        Assert.DoesNotContain("saw target", h.Said);
    }

    /// <summary>An llSensor from its own object; what it found, each as <paramref name="what"/> says, in order.</summary>
    private string Sense(bool yengine, string flags, Vector3 from, string what)
    {
        var eye = Object("eye");
        eye.AbsolutePosition = from;
        string id = "saw" + m_next++ + " ";
        Start(yengine, eye.RootPart, @"default {
            state_entry() { llSay(0, ""up""); llSensor("""", NULL_KEY, " + flags + @", 20.0, PI); }
            sensor(integer n) {
                list names;
                while (n--) names += " + what + @";
                llSay(0, """ + id + @""" + llDumpList2String(llListSort(names, 1, TRUE), "",""));
            }
            no_sensor() { llSay(0, """ + id + @"nothing""); }
        }");
        WaitFor(() => h.Said.Any(s => s.StartsWith(id)));
        h.Scene.DeleteSceneObject(eye, false);
        return h.Said.First(s => s.StartsWith(id))[id.Length..];
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AHandlerInAnyPrimMakesTheObjectDamageable(bool yengine)
    {
        var place = new Vector3(100f, 100f, 25f);
        var target = Linkset("target");
        target.AbsolutePosition = place;
        Start(false, target.GetLinkNumPart(2), Reporter);
        var plain = Object("plain");
        plain.AbsolutePosition = place;

        // PASSIVE | SCRIPTED | DAMAGEABLE
        Assert.Equal(target.Name + " 44", Sense(yengine, "SCRIPTED | DAMAGEABLE", place + Vector3.UnitX,
            "llDetectedName(n) + \" \" + (string)llDetectedType(n)"));

        Damage(plain.RootPart, target.UUID, 10f);
        WaitFor(() => h.Said.Contains("hit 1 10 0 10"));
    }

    /// <summary>
    /// SL: "an agent that can take damage". AGENT | 0x20 stays what it was here, AGENT | NPC: avatars and bots.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void TheSensorLeavesOutAvatarsThatTakeNoDamage(bool yengine)
    {
        var place = new Vector3(100f, 100f, 25f);
        ScenePresence hurt = Avatar(), safe = Avatar();
        hurt.AbsolutePosition = safe.AbsolutePosition = place;
        safe.Invulnerable = true;

        string found = Sense(yengine, "AGENT | ACTIVE | PASSIVE | DAMAGEABLE", place + Vector3.UnitX, "(string)llDetectedKey(n)");
        Assert.Contains(hurt.UUID.ToString(), found);
        Assert.DoesNotContain(safe.UUID.ToString(), found);

        string all = Sense(yengine, "AGENT | NPC", place + Vector3.UnitX, "(string)llDetectedKey(n)");
        Assert.Contains(hurt.UUID.ToString(), all);
        Assert.Contains(safe.UUID.ToString(), all);
    }

    /// <summary>
    /// The first bullet is held in on_damage while the passengers change, and the second behind it in the queue.
    /// </summary>
    [Fact]
    public void ABulletHurtsOnlyThoseWhoWereAboardWhenItHit()
    {
        var car = Linkset("car");
        Start(false, car.RootPart, Reporter);
        ScenePresence stays = Avatar(), leaves = Avatar(), arrives = Avatar();
        Sit(stays, car.RootPart);
        Sit(leaves, car.GetLinkNumPart(2));
        car.RootPart.AddFlag(PrimFlags.Physics);
        using var changed = new System.Threading.ManualResetEventSlim();
        using var held = new System.Threading.ManualResetEventSlim();
        h.Scene.EventManager.OnObjectDamage += (_, _) =>
        {
            held.Set();
            changed.Wait(TimeSpan.FromSeconds(20));
        };

        for (int i = 0; i < 2; i++)
        {
            var bullet = Object("bullet");
            bullet.SetCollisionDamage(30f);
            bullet.RootPart.PhysicsCollision(Contact(car.LocalId));
            // Two that arrive before the first is taken up are one batch, of which the script reports one hit
            Assert.True(held.Wait(TimeSpan.FromSeconds(20)), "on_damage did not come");
        }
        leaves.StandUp();
        Sit(arrives, car.GetLinkNumPart(2));
        changed.Set();

        WaitFor(() => stays.Health == 40f && h.Said.Count(s => s.StartsWith("hit")) == 2);
        Assert.Equal((100f, 100f), (leaves.Health, arrives.Health));
    }

    /// <summary>The first passenger's on_damage is a wait, in which the next one gets up.</summary>
    [Fact]
    public void WhoeverStandsUpBeforeTheirTurnIsNotHurt()
    {
        var car = Linkset("car");
        ScenePresence driver = Avatar(), passenger = Avatar();
        Sit(driver, car.RootPart);
        Sit(passenger, car.GetLinkNumPart(2));
        ScenePresence first = null;
        h.Scene.EventManager.OnAvatarDamage += (sp, _) =>
        {
            if (first is not null) return;
            first = sp;
            (sp == driver ? passenger : driver).StandUp();
        };

        Damage(Object("gun").RootPart, car.UUID, 30f);

        Assert.NotNull(first);
        Assert.Equal(70f, first.Health);
        Assert.Equal(100f, (first == driver ? passenger : driver).Health);
    }

    [Fact]
    public void ABulletThatKillsSomeoneAboardIsStillNamed()
    {
        SceneHelpers.SetupSceneModules(h.Scene, h.Config, new OpenSim.Region.CoreModules.Avatar.Combat.CombatModule.CombatModule());
        ScenePresence driver = Avatar(), shooter = Avatar();
        string died = null, fragged = null;
        ((OpenSim.Tests.Common.TestClient)driver.ControllingClient).OnReceivedAgentAlertMessage += (m, _) => died = m;
        ((OpenSim.Tests.Common.TestClient)shooter.ControllingClient).OnReceivedAlertMessage += m => fragged = m;
        var car = Object("car");
        Sit(driver, car.RootPart);
        car.RootPart.AddFlag(PrimFlags.Physics);
        var bullet = SceneHelpers.AddSceneObject(h.Scene, "bullet", shooter.UUID);
        bullet.SetCollisionDamage(100f);
        bool gone = false;
        h.Scene.EventManager.OnAvatarDamage += (_, _) =>
            gone = System.Threading.SpinWait.SpinUntil(() => h.Scene.GetSceneObjectPart(bullet.LocalId) is null, TimeSpan.FromSeconds(20));

        bullet.RootPart.PhysicsCollision(Contact(car.LocalId));

        h.PumpUntil(() => died != null && fragged != null, TimeSpan.FromSeconds(20));
        Assert.True(gone, "the bullet was still there");
        Assert.Equal("You got killed by " + shooter.Name + "!", died);
        Assert.Equal("You fragged " + driver.Name, fragged);
    }

    /// <summary>Damage that was dealt but has not landed yet does not follow a prim into another object.</summary>
    [Fact]
    public void DamageDoesNotFollowAPrimThatIsUnlinkedBeforeItLands()
    {
        var target = Linkset("target");
        SceneObjectPart child = target.GetLinkNumPart(2);
        Start(false, child, Reporter);
        int landed = 0;
        h.Scene.EventManager.OnObjectDamageApplied += (_, _) => landed++;
        var gun = Object("gun");

        Assert.True(h.Scene.PrepareDamage(gun.RootPart, child.UUID, 10f, 0, UUID.Zero, out Action deal));
        Pumping(deal);
        Assert.Equal(1, landed);
        Assert.True(h.Scene.PrepareDamage(gun.RootPart, child.UUID, 10f, 0, UUID.Zero, out deal));
        target.DelinkFromGroup(child.LocalId);
        Assert.NotSame(target, child.ParentGroup);
        Pumping(deal);
        Assert.Equal(1, landed);
    }

    /// <summary>Who sits down between a shot at the object and its landing is not hurt by it; who sat there is.</summary>
    [Fact]
    public void DamageDoesNotHurtWhoBoardsBeforeItLands()
    {
        ScenePresence driver = Avatar(), late = Avatar();
        var car = Object("car");
        Sit(driver, car.RootPart);

        Assert.True(h.Scene.PrepareDamage(Object("gun").RootPart, car.UUID, 10f, 0, UUID.Zero, out Action deal));
        Sit(late, car.RootPart);
        Assert.Equal(2, car.GetSittingAvatars().Count);
        Pumping(deal);

        Assert.Equal((90f, 100f), (driver.Health, late.Health));
    }

    /// <summary>Who dealt the damage is settled when it is dealt, also if an attachment comes off before it lands.</summary>
    [Fact]
    public void DamageFromAnAttachmentStaysItsOwnWhenThatComesOff()
    {
        ScenePresence sp = Avatar();
        var worn = Object("worn");
        worn.AttachedAvatar = sp.UUID;
        sp.AddAttachment(worn);
        bool asked = false;
        h.Scene.EventManager.OnAvatarDamage += (_, _) => asked = true;

        Assert.True(h.Scene.PrepareDamage(worn.RootPart, sp.UUID, 10f, 0, UUID.Zero, out Action deal));
        worn.AttachedAvatar = UUID.Zero;
        sp.RemoveAttachment(worn);
        Pumping(deal);

        Assert.False(asked);
        Assert.Equal(90f, sp.Health);
    }

    /// <summary>Whatever prim or passenger the script names, an object has one allowance.</summary>
    [Fact]
    public void EveryWayToHitOneObjectSharesItsAllowance()
    {
        var car = Linkset("car");
        ScenePresence driver = Avatar(), passenger = Avatar();
        Sit(driver, car.RootPart);
        Sit(passenger, car.GetLinkNumPart(2));
        var gun = Object("gun");
        UUID[] ways = { car.UUID, car.GetLinkNumPart(2).UUID, driver.UUID, passenger.UUID };

        for (int i = 0; i < 10; i++)
            Assert.True(h.Scene.DealDamage(gun.RootPart, ways[i % 4], 1f, 0));
        Assert.All(ways, way => Assert.False(h.Scene.DealDamage(gun.RootPart, way, 1f, 0)));
        Assert.Equal((90f, 90f), (driver.Health, passenger.Health));
    }

    [Fact]
    public void CallsThatCannotHurtAnyoneAreNotCounted()
    {
        var chair = Object("chair");
        chair.RootPart.SitFlagsStored = 0x20;   // SIT_FLAG_NO_DAMAGE
        ScenePresence sitter = Avatar(), other = Avatar();
        Sit(sitter, chair.RootPart);
        other.Invulnerable = true;
        var gun = Object("gun");
        for (int i = 0; i < 15; i++)
        {
            Assert.True(h.Scene.DealDamage(gun.RootPart, sitter.UUID, 1f, 0));
            Assert.True(h.Scene.DealDamage(gun.RootPart, other.UUID, 1f, 0));
        }

        chair.RootPart.SitFlagsStored = 0;
        other.Invulnerable = false;

        // Nor are those that a recent death makes useless, the target's or the dealer's
        Assert.True(h.Scene.CombatSettings.TrySet("invulnerability_time", "3600", out _));
        var dealer = Avatar();
        var theirs = SceneHelpers.AddSceneObject(h.Scene, "theirs", dealer.UUID);
        foreach (ScenePresence sp in new[] { sitter, other, dealer })
            sp.ApplyDamage(UUID.Zero, UUID.Zero, 0, 200f, 0, true);
        sitter.Health = other.Health = 100f;
        var third = Avatar();
        for (int i = 0; i < 15; i++)
        {
            Assert.True(h.Scene.DealDamage(gun.RootPart, sitter.UUID, 1f, 0));
            Assert.True(h.Scene.DealDamage(gun.RootPart, other.UUID, 1f, 0));
            Assert.True(h.Scene.DealDamage(theirs.RootPart, third.UUID, 1f, 0));
        }
        Assert.Equal((100f, 100f, 100f), (sitter.Health, other.Health, third.Health));
        Assert.True(h.Scene.CombatSettings.TrySet("invulnerability_time", "0", out _));
        Assert.True(h.Scene.DealDamage(theirs.RootPart, third.UUID, 1f, 0));
        Assert.Equal(99f, third.Health);

        Assert.True(h.Scene.DealDamage(gun.RootPart, sitter.UUID, 1f, 0));
        Assert.True(h.Scene.DealDamage(gun.RootPart, other.UUID, 1f, 0));
        Assert.Equal((99f, 99f), (sitter.Health, other.Health));
    }

    /// <summary>
    /// SL leaves on_damage out only for an avatar's own attachment and seat. The script that called llDamage has a
    /// handler too, which cannot run until the call returns, so the region does not wait for that one: every call would
    /// take 500 ms in Phlox and 250 ms in YEngine. The fastest of nine is judged, as any of them may be held up by
    /// something else.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AnObjectsOwnArmourAlsoWorksAgainstItself(bool yengine)
    {
        var target = Linkset("target");
        Start(yengine, target.GetLinkNumPart(2), Halver);
        Start(yengine, target.RootPart, Reporter);
        Start(yengine, target.RootPart, @"default {
            state_entry() {
                llDamage(llGetKey(), 40.0, 7);
                llSay(0, ""up"");
            }
        }");
        WaitFor(() => h.Said.Contains("hit 1 20 7 40"));

        var bomb = Object("bomb");
        Start(yengine, bomb.RootPart, @"default {
            state_entry() {
                integer i;
                float fastest = 1000.0;
                for (i = 0; i < 9; ++i) {
                    float start = llGetTime();
                    llDamage(llGetKey(), 1.0, 0);
                    float took = llGetTime() - start;
                    if (took < fastest) fastest = took;
                }
                llSay(0, ""took "" + (string)llRound(fastest * 1000.0));
                llSay(0, ""up"");
            }
            on_damage(integer n) { llSay(0, ""told""); }
        }");
        int took = int.Parse(h.Said.Single(s => s.StartsWith("took ")).AsSpan(5));
        Assert.True(took < 200, "the fastest of nine calls took " + took + " ms");
        WaitFor(() => h.Said.Count(s => s == "told") == 9);   // once the calls have returned
    }

    [Fact]
    public void AnObjectTakesNothingFromSomeoneWhoDiedMeanwhile()
    {
        Assert.True(h.Scene.CombatSettings.TrySet("invulnerability_time", "3600", out _));
        var target = Object("target");
        Start(false, target.RootPart, Reporter);
        var dealer = Avatar();
        var gun = SceneHelpers.AddSceneObject(h.Scene, "gun", dealer.UUID);
        bool died = false, reported = false;
        h.Scene.EventManager.OnObjectDamageApplied += (_, _) => reported = true;   // before DealDamage returns
        h.Scene.EventManager.OnObjectDamage += (_, _) =>
        {
            dealer.ApplyDamage(UUID.Zero, UUID.Zero, 0, 200f, 0, true);
            died = dealer.IsRecovering;
        };

        Damage(gun.RootPart, target.UUID, 10f);

        Assert.True(died);
        Assert.False(reported);
    }

    /// <summary>
    /// llDamage with 0 hurts nobody but is still an event, whose on_damage may turn it into something else. So a recent
    /// death, the target's or the dealer's, does not stop it.
    /// </summary>
    [Fact]
    public void ZeroIsReportedAlsoAfterADeath()
    {
        Assert.True(h.Scene.CombatSettings.TrySet("invulnerability_time", "3600", out _));
        ScenePresence dealer = Avatar(), stands = Avatar(), sits = Avatar();
        var chair = Object("chair");
        Sit(sits, chair.RootPart);
        foreach (ScenePresence sp in new[] { dealer, stands, sits })
            sp.ApplyDamage(UUID.Zero, UUID.Zero, 0, 200f, 0, true);
        Assert.True(dealer.IsRecovering && stands.IsRecovering && sits.IsRecovering);
        Assert.Same(chair.RootPart, sits.ParentPart);
        var target = Object("target");
        Start(false, target.RootPart, Reporter);
        var theirs = SceneHelpers.AddSceneObject(h.Scene, "theirs", dealer.UUID);
        var told = new List<UUID>();
        h.Scene.EventManager.OnObjectDamageApplied += (sog, batch) => { if (batch.Count == 1) told.Add(sog.UUID); };
        h.Scene.EventManager.OnAvatarDamageApplied += (sp, batch) => { if (batch.Count == 1) told.Add(sp.UUID); };

        foreach (UUID id in new[] { target.UUID, stands.UUID, sits.UUID })
        {
            Damage(theirs.RootPart, id, 1f, 7);
            Assert.Empty(told);
            Damage(theirs.RootPart, id, 0f, 7);
            Assert.Equal(new[] { id }, told);
            told.Clear();
        }
    }

    /// <summary>A sensor and the damage events say the same of a weapon that can itself be damaged.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void TheTargetIsToldThatTheWeaponIsDamageable(bool yengine)
    {
        var target = Object("target");
        Start(yengine, target.RootPart, @"default {
            state_entry() { llSay(0, ""up""); }
            final_damage(integer n) { llSay(0, ""type "" + (string)llDetectedType(0)); }
        }");
        var turret = Object("turret");
        Start(yengine, turret.RootPart, Reporter);

        Damage(turret.RootPart, target.UUID, 10f);
        WaitFor(() => h.Said.Any(s => s.StartsWith("type")));
        Assert.Equal("type 42", h.Said.First(s => s.StartsWith("type")));   // ACTIVE | SCRIPTED | DAMAGEABLE
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ScriptsReadBackWhatTheySet(bool yengine)
    {
        var prim = Object("prim");
        var sp = Avatar();
        sp.ApplyDamage(UUID.Zero, UUID.Zero, 0, 40f, 0, true);
        Start(yengine, prim.RootPart, @"default { state_entry() {
            llSetPrimitiveParams([PRIM_DAMAGE, -150.0, DAMAGE_TYPE_ACID, PRIM_HEALTH, 250.0]);
            llSay(0, llDumpList2String(llGetPrimitiveParams([PRIM_DAMAGE, PRIM_HEALTH]), "" ""));
            llSetDamage(12.0);
            llSay(0, llDumpList2String(llGetObjectDetails(llGetKey(), [OBJECT_HEALTH, OBJECT_DAMAGE, OBJECT_DAMAGE_TYPE]), "" ""));
            llSay(0, llDumpList2String(llGetObjectDetails(""" + sp.UUID + @""", [OBJECT_HEALTH, OBJECT_DAMAGE, OBJECT_DAMAGE_TYPE]), "" ""));
            llSay(0, ""up"");
        } }");
        Assert.Contains("-100.000000 1 250.000000", h.Said);
        Assert.Contains("250.000000 12.000000 1", h.Said);
        Assert.Contains("60.000000 0.000000 0", h.Said);
    }

    [Fact]
    public void WhatSeveralThreadsSetAtOnceIsAllSaved()
    {
        var part = Object("prim").RootPart;
        for (int i = 1; i <= 2000; i++)
        {
            System.Threading.Tasks.Parallel.Invoke(() => part.Health = i, () => part.SitFlagsStored = i, () => part.DamageType = i);
            Assert.True(part.DynAttrs.TryGetStore("OpenSim", "Combat", out var saved));
            Assert.Equal((i, i, i), (saved["health"].AsInteger(), saved["sit"].AsInteger(), saved["type"].AsInteger()));
        }
    }

    [Fact]
    public void DamageAndHealthAreSavedWithThePrimAndNotSharedWithACopy()
    {
        var sog = Linkset("vehicle");
        sog.SetCollisionDamage(-7.5f, 3);
        sog.GetLinkNumPart(2).Health = 42f;
        sog.GetLinkNumPart(2).SitFlagsStored = 0x20;

        var loaded = SceneObjectSerializer.FromXml2Format(SceneObjectSerializer.ToXml2Format(sog));
        var copy = sog.Copy(false);
        foreach (var other in new[] { loaded, copy })
        {
            Assert.Equal((-7.5f, 3), (other.Damage, other.RootPart.DamageType));
            Assert.Equal(42f, other.GetLinkNumPart(2).Health);
            Assert.True(other.GetLinkNumPart(2).IsSeatWithoutDamage);
        }

        copy.SetCollisionDamage(50f, 0);
        copy.GetLinkNumPart(2).Health = 1f;
        var again = SceneObjectSerializer.FromXml2Format(SceneObjectSerializer.ToXml2Format(sog));
        Assert.Equal((-7.5f, 3, 42f), (again.Damage, again.RootPart.DamageType, again.GetLinkNumPart(2).Health));
    }

    /// <summary>Someone aboard who dies, and lives again in the seat, while the object handles a hit is not hurt by it.</summary>
    [Fact]
    public void AHitOnTheSeatDoesNotHurtTheNextLifeOfWhoSitsThere()
    {
        Assert.True(h.Scene.CombatSettings.TrySet("invulnerability_time", "0", out _));
        ScenePresence driver = Avatar();
        var car = Object("car");
        Start(false, car.RootPart, Reporter);
        Sit(driver, car.RootPart);
        h.Scene.EventManager.OnAvatarKilled += (_, dead) => dead.setHealthWithUpdate(100f);
        h.Scene.EventManager.OnObjectDamage += (_, _) => driver.ApplyDamage(UUID.Random(), UUID.Random(), 0, 200f, 0, true);

        Damage(Object("gun").RootPart, car.UUID, 10f);

        Assert.Same(car.RootPart, driver.ParentPart);
        Assert.Equal(100f, driver.Health);
    }
}
