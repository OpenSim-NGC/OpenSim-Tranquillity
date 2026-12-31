/* Copyright (c) 2026 KanikaBreed
 *
 * This Source Code Form is subject to the terms of the Mozilla Public
 * License, v. 2.0. If a copy of the MPL was not distributed with this
 * file, You can obtain one at https://mozilla.org/MPL/2.0/.
 */

using System.Reflection;
using OpenMetaverse;
using OpenSim.Framework;
using OpenSim.Region.Framework.Interfaces;
using OpenSim.Region.Framework.Scenes;
using OpenSim.Region.Framework.Scenes.Scripting;
using OpenSim.Region.PhysicsModules.SharedBase;
using OpenSim.Tests.Common;
using Xunit;
using PermissionMask = OpenSim.Framework.PermissionMask;

namespace InWorldz.Phlox.Tests;

/// <summary>
/// llRezObjectWithParams (https://wiki.secondlife.com/wiki/LlRezObjectWithParams), called from a script in each engine.
/// </summary>
[Collection("phlox-yengine")]
public class RezObjectWithParamsTests : IDisposable
{
    private readonly SchedulerHarness h = new(withYEngine: true);
    private readonly UUID _owner;

    // A quarter turn to the left
    private static readonly Quaternion s_left = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, MathF.PI / 2);

    public RezObjectWithParamsTests()
    {
        _owner = h.AddClient().AgentId;
        h.Prim.OwnerID = _owner;
        h.Prim.ParentGroup.AbsolutePosition = new Vector3(100, 110, 30);
    }

    public void Dispose() => h.Dispose();

    private void AddChild(Action<SceneObjectGroup> make = null)
    {
        SceneObjectGroup child = SceneHelpers.CreateSceneObject(1, _owner, "child", 0x500);
        make?.Invoke(child);
        TaskInventoryHelpers.AddSceneObject(h.Scene.AssetService, h.Prim, "child", UUID.Random(), child, UUID.Random());
    }

    private SceneObjectGroup Rezzed() => h.Scene.GetSceneObjectGroups().FirstOrDefault(g => g.RezzerID == h.Prim.UUID);

    private SceneObjectGroup Rez(bool yengine, string rules, Action<SceneObjectGroup> make = null)
    {
        AddChild(make);
        string source = "default { object_rez(key id) { llSay(0, \"rezzed\"); } state_entry() { llRezObjectWithParams(\"child\", [" + rules + "]); } }";
        if (yengine)
            SchedulerHarnessYEngine.Rez(h, h.Prim, source);
        else
            h.RezScriptInto(h.Prim, source);
        Assert.True(h.PumpUntil(() => h.Said.Contains("rezzed"), TimeSpan.FromSeconds(20)), "said: " + string.Join(" | ", h.Said));
        SceneObjectGroup rezzed = Rezzed();
        Assert.NotNull(rezzed);
        return rezzed;
    }

    private static void Near(Vector3 expected, Vector3 actual) =>
        Assert.True(Vector3.Distance(expected, actual) < 0.01f, $"expected {expected}, was {actual}");

    private static CollisionEventUpdate Hit(uint id) =>
        new(new Dictionary<uint, ContactPoint> { { id, new ContactPoint(Vector3.Zero, Vector3.UnitZ, 0f) } });

    private bool GoneAfterAMoment(SceneObjectGroup group)
    {
        Thread.Sleep(150);
        h.Scene.Update(1);
        return group.IsDeleted;
    }

    [Theory, InlineData(false), InlineData(true)]
    public void RelativeToTheRezzer_IsTurnedWithIt(bool yengine)
    {
        h.Prim.ParentGroup.UpdateGroupRotationR(s_left);

        SceneObjectGroup rezzed = Rez(yengine, "REZ_POS, <2.0, 0.0, 0.0>, TRUE, TRUE, REZ_ROT, llEuler2Rot(<PI_BY_TWO, 0.0, 0.0>), TRUE");

        Near(new Vector3(100, 112, 30), rezzed.AbsolutePosition);       // forward of the rezzer
        // Rolled on its own axis, then turned with the rezzer
        Near(Vector3.UnitY, Vector3.UnitX * rezzed.GroupRotation);
        Near(Vector3.UnitZ, Vector3.UnitY * rezzed.GroupRotation);
    }

    [Theory, InlineData(false), InlineData(true)]
    public void WithoutParameters_ItIsWhereTheRezzerIs_AsItWasMade(bool yengine)
    {
        SceneObjectGroup rezzed = Rez(yengine, "", child => child.RootPart.AddFlag(PrimFlags.Phantom));

        Near(new Vector3(100, 110, 30), rezzed.AbsolutePosition);
        Assert.True(rezzed.IsPhantom);
        Assert.False(rezzed.UsesPhysics);
    }

    [Theory, InlineData(false), InlineData(true)]
    public void Flags_AreGivenToTheObject(bool yengine)
    {
        SceneObjectGroup rezzed = Rez(yengine, "REZ_FLAGS, REZ_FLAG_PHYSICAL | REZ_FLAG_TEMP | REZ_FLAG_BLOCK_GRAB_OBJECT");

        Assert.True(rezzed.UsesPhysics);
        Assert.True(rezzed.IsTemporary);
        Assert.False(rezzed.IsPhantom);
        Assert.True(rezzed.BlockGrabOverride);
    }

    [Theory]
    [InlineData(false, "<1.0, 0.0, 0.0>", SceneObjectGroup.axisSelect.STATUS_ROTATE_X)]
    [InlineData(true, "<1.0, 0.0, 0.0>", SceneObjectGroup.axisSelect.STATUS_ROTATE_X)]
    [InlineData(false, "<0.0, 0.0, 1.0>", SceneObjectGroup.axisSelect.STATUS_ROTATE_Z)]
    [InlineData(true, "<0.0, 0.0, 1.0>", SceneObjectGroup.axisSelect.STATUS_ROTATE_Z)]
    public void LockAxes_LocksThoseAxesOnly(bool yengine, string locks, SceneObjectGroup.axisSelect expected)
    {
        Assert.Equal((byte)expected, Rez(yengine, "REZ_LOCK_AXES, " + locks).RootPart.RotationAxisLocks);
    }

    [Theory, InlineData(false), InlineData(true)]
    public void SpinForceDamageAndSounds_AreGivenToTheObject(bool yengine)
    {
        UUID hum = UUID.Random(), thud = UUID.Random();
        ISoundModule sounds = DispatchProxy.Create<ISoundModule, Sounds>();
        h.Scene.RegisterModuleInterface(sounds);

        // The object is rolled over: its own Z points down
        SceneObjectGroup rezzed = Rez(yengine, "REZ_ROT, llEuler2Rot(<PI, 0.0, 0.0>), FALSE, REZ_OMEGA, <0.0, 0.0, 1.0>, TRUE, 0.5, 1.0, "
            + "REZ_ACCEL, <0.0, 0.0, 3.0>, TRUE, REZ_DAMAGE, 40, REZ_DAMAGE_TYPE, 5, "
            + $"REZ_SOUND, \"{hum}\", 0.5, TRUE, REZ_SOUND_COLLIDE, \"{thud}\", 0.25");

        Assert.True(SpinWait.SpinUntil(() => ((Sounds)(object)sounds).Looped == hum, 5000));
        Near(new Vector3(0, 0, -0.5f), rezzed.RootPart.AngularVelocity);
        Near(new Vector3(0, 0, -3f), rezzed.RootPart.Force);
        Assert.Equal((40f, 5), (rezzed.Damage, rezzed.RootPart.DamageType));
        Assert.Equal((thud, 0.25), (rezzed.RootPart.CollisionSound, rezzed.RootPart.CollisionSoundVolume));
    }

    public class Sounds : DispatchProxy
    {
        public UUID Looped;
        public int Collisions;

        protected override object Invoke(MethodInfo method, object[] args)
        {
            if (method.Name == nameof(ISoundModule.LoopSound))
                Looped = (UUID)args[1];
            if (method.Name == nameof(ISoundModule.TriggerCollisionSound))
                Collisions++;
            Type type = method.ReturnType;
            return type.IsValueType && type != typeof(void) ? Activator.CreateInstance(type) : null;
        }
    }

    [Theory, InlineData(false), InlineData(true)]
    public void DieOnCollide_GoesAfterTheFirstThingItHits_ButNotItsOwner(bool yengine)
    {
        SceneObjectGroup bullet = Rez(yengine, "REZ_FLAGS, REZ_FLAG_DIE_ON_COLLIDE | REZ_FLAG_NO_COLLIDE_OWNER");
        Assert.True(SpinWait.SpinUntil(() => bullet.DieOnCollide, 5000));

        bullet.RootPart.PhysicsCollision(Hit(h.Scene.GetScenePresence(_owner).LocalId));
        Assert.False(GoneAfterAMoment(bullet));

        bullet.RootPart.PhysicsCollision(Hit(0));       // the ground
        // What it hit is told of it a little later, and its scripts ask about the object then
        h.Scene.Update(1);
        Assert.False(bullet.IsDeleted);
        Assert.True(GoneAfterAMoment(bullet));
    }

    [Theory, InlineData(false), InlineData(true)]
    public void DieOnNoRezzer_GoesWithItsRezzer(bool yengine)
    {
        SceneObjectGroup rezzed = Rez(yengine, "REZ_FLAGS, REZ_FLAG_DIE_ON_NO_REZZER");
        Assert.True(SpinWait.SpinUntil(() => rezzed.DieWithRezzer, 5000));
        Assert.False(GoneAfterAMoment(rezzed));

        h.Scene.DeleteSceneObject(h.Prim.ParentGroup, false);

        Assert.True(GoneAfterAMoment(rezzed));
    }

    [Fact]
    public void DieOnNoRezzer_WithoutAKnownRezzer_Stays()
    {
        SceneObjectGroup made = SceneHelpers.AddSceneObject(h.Scene, "made", _owner);
        made.RezzerID = UUID.Zero;
        made.DieWithRezzer = true;
        Assert.False(GoneAfterAMoment(made));

        made.RezzerID = UUID.Random();
        made.DieWithRezzer = true;
        Assert.True(GoneAfterAMoment(made));
    }

    [Theory, InlineData(false, true), InlineData(true, true), InlineData(false, false), InlineData(true, false)]
    public void DieOnNoEntry_GoesWhenAParcelDoesNotLetItIn_UnlessItsOwnerCannotCopyIt(bool yengine, bool copy)
    {
        h.Scene.LandChannel = new StripLand(h.Scene, (128, _owner), (256, UUID.Random()));
        h.Scene.Permissions.OnObjectEntry += (_, _, pos) => pos.X < 128;
        SceneObjectGroup rezzed = Rez(yengine, "REZ_FLAGS, REZ_FLAG_DIE_ON_NOENTRY");
        Assert.True(SpinWait.SpinUntil(() => rezzed.DieAtNoEntry, 5000));
        rezzed.RootPart.BaseMask = (uint)PermissionMask.All;
        rezzed.RootPart.OwnerMask = (uint)(copy ? PermissionMask.All : PermissionMask.All & ~PermissionMask.Copy);
        rezzed.InvalidateDeepEffectivePerms();

        rezzed.AbsolutePosition = new Vector3(120, 110, 30);
        Assert.False(GoneAfterAMoment(rezzed));
        rezzed.AbsolutePosition = new Vector3(140, 110, 30);
        Assert.Equal(copy, GoneAfterAMoment(rezzed));
    }

    [Fact]
    public void TheStatusFlags_CanBeSetByAScript_InBothEngines()
    {
        const string Source = "default { state_entry() { llSetStatus(STATUS_DIE_AT_NO_ENTRY | STATUS_DIE_ON_NO_REZZER, TRUE); "
            + "llSetStatus(STATUS_DIE_AT_NO_ENTRY, FALSE); llSay(0, \"s \" + (string)llGetStatus(STATUS_DIE_AT_NO_ENTRY) + (string)llGetStatus(STATUS_DIE_ON_NO_REZZER)); } }";
        h.Prim.ParentGroup.RezzerID = _owner;

        h.RezScriptInto(h.Prim, Source);
        SchedulerHarnessYEngine.Rez(h, h.Prim, Source);

        Assert.True(h.PumpUntil(() => h.Said.Count(s => s == "s 01") == 2, TimeSpan.FromSeconds(20)), string.Join(" | ", h.Said));
        Assert.False(GoneAfterAMoment(h.Prim.ParentGroup));
    }

    // Before the object is in the region: its scripts, and what it hits first, find them
    [Fact]
    public void TheObjectHasItsFlags_AndItsRezzer_BeforeItIsInTheRegion()
    {
        SceneObjectGroup gun = SceneHelpers.AddSceneObject(h.Scene, 2, _owner, "gun", 0x700);
        SceneObjectGroup bullet = SceneHelpers.CreateSceneObject(1, _owner, "bullet", 0x800);

        ScriptRez.Read(gun.Parts.First(p => !p.IsRoot), [1, 0x178], Assert.Fail).Prepare(bullet);

        Assert.True(bullet.DieOnCollide && bullet.DieAtNoEntry && bullet.DieWithRezzer && bullet.NoCollideOwner && bullet.NoCollideFamily);
        // The object, whichever of its prims rezzed it
        Assert.Equal(gun.UUID, bullet.RezzerID);
    }

    [Fact]
    public void ACopy_HasNoneOfTheFlags()
    {
        SceneObjectGroup made = SceneHelpers.AddSceneObject(h.Scene, "made", _owner);
        made.DieOnCollide = made.DieAtNoEntry = made.DieWithRezzer = made.NoCollideOwner = made.NoCollideFamily = true;

        var copy = (SceneObjectGroup)made.CloneForNewScene();

        Assert.False(copy.DieOnCollide || copy.DieAtNoEntry || copy.DieWithRezzer || copy.NoCollideOwner || copy.NoCollideFamily);
    }

    [Fact]
    public void AnObjectInTransit_DiesWhenItComesBack()
    {
        SceneObjectGroup made = SceneHelpers.AddSceneObject(h.Scene, "made", _owner);
        made.DieOnCollide = true;
        made.RootPart.PhysicsCollision(Hit(0));
        made.inTransit = true;
        Assert.False(GoneAfterAMoment(made));

        made.inTransit = false;
        Assert.True(GoneAfterAMoment(made));
    }

    [Fact]
    public void ALinkedObject_IsNoLongerWatched()
    {
        SceneObjectGroup root = SceneHelpers.AddSceneObject(h.Scene, "root", _owner), part = SceneHelpers.AddSceneObject(h.Scene, "part", _owner);
        part.RezzerID = h.Prim.UUID;
        part.DieWithRezzer = true;
        Assert.Equal(1, Watched());

        root.LinkToGroup(part);

        Assert.Equal(0, Watched());

        int Watched()
        {
            const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;
            object dying = typeof(Scene).GetField("m_dying", Private).GetValue(h.Scene);
            return ((System.Collections.ICollection)dying.GetType().GetField("m_withRezzer", Private).GetValue(dying)).Count;
        }
    }

    [Fact]
    public void AStartStringThatIsNoString_IsAnError()
    {
        string said = null;
        Assert.Null(ScriptRez.Read(h.Prim, [13, 5], text => said = text));
        Assert.Contains("wrong type", said);
    }

    [Fact]
    public void AFamily_MakesNoEventsAndNoDamageAmongItself()
    {
        SceneObjectGroup one = SceneHelpers.AddSceneObject(h.Scene, "one", _owner), two = SceneHelpers.AddSceneObject(h.Scene, "two", _owner);
        SceneObjectGroup stranger = SceneHelpers.AddSceneObject(h.Scene, "stranger", _owner);
        one.RezzerID = two.RezzerID = h.Prim.UUID;
        stranger.RezzerID = UUID.Random();
        one.NoCollideFamily = true;
        one.DieOnCollide = two.DieOnCollide = true;

        // Both ways, though only one has the flag
        one.RootPart.PhysicsCollision(Hit(two.RootPart.LocalId));
        two.RootPart.PhysicsCollision(Hit(one.RootPart.LocalId));
        Assert.False(GoneAfterAMoment(one));
        Assert.False(two.IsDeleted);

        one.RootPart.PhysicsCollision(Hit(stranger.RootPart.LocalId));
        Assert.True(GoneAfterAMoment(one));
    }

    [Fact]
    public void AnIgnoredCollision_MakesASound_AndNoEvent()
    {
        ISoundModule sounds = DispatchProxy.Create<ISoundModule, Sounds>();
        h.Scene.RegisterModuleInterface(sounds);
        List<uint> told = [];
        h.Scene.EventManager.OnScriptColliderStart += (id, _) => told.Add(id);
        SceneObjectGroup one = SceneHelpers.AddSceneObject(h.Scene, "one", _owner), two = SceneHelpers.AddSceneObject(h.Scene, "two", _owner);
        one.RezzerID = two.RezzerID = h.Prim.UUID;
        one.RootPart.SetScriptEvents(UUID.Random(), (ulong)scriptEvents.collision_start);
        one.RootPart.AddFlag(PrimFlags.Physics);
        (one.RootPart.CollisionSoundType, one.RootPart.CollisionSound, one.RootPart.CollisionSoundVolume) = (1, UUID.Random(), 1f);
        CollisionEventUpdate hit = new(new Dictionary<uint, ContactPoint>
            { { two.RootPart.LocalId, new ContactPoint(Vector3.Zero, Vector3.UnitZ, 0f) { RelativeSpeed = -3f } } });

        Thread.Sleep(1300);     // a new object makes no collision sounds
        one.NoCollideFamily = true;
        one.RootPart.PhysicsCollision(hit);
        Assert.Equal(1, ((Sounds)(object)sounds).Collisions);
        Assert.Empty(told);

        one.RootPart.PhysicsCollision(new CollisionEventUpdate());
        one.NoCollideFamily = false;
        one.RootPart.PhysicsCollision(hit);
        Assert.Equal([one.RootPart.LocalId], told);
    }

    // The item may be gone from the rezzer by then, so nothing may go wrong
    [Fact]
    public void Physical_EndsAKeyframedMotionThatWasRunning()
    {
        SceneObjectGroup made = SceneHelpers.CreateSceneObject(1, _owner, "made", 0x900);
        var motion = new KeyframeMotion(made, KeyframeMotion.PlayMode.Loop, KeyframeMotion.DataFormat.Translation);
        typeof(KeyframeMotion).GetField("m_running", BindingFlags.Instance | BindingFlags.NonPublic).SetValue(motion, true);
        made.RootPart.KeyframeMotion = motion;
        made.RootPart.AngularVelocity = Vector3.UnitZ;

        ScriptRez.Read(h.Prim, [1, 2], Assert.Fail).Prepare(made);

        Assert.Null(made.RootPart.KeyframeMotion);
        Assert.Equal(Vector3.Zero, made.RootPart.AngularVelocity);
        Assert.True((made.RootPart.Flags & PrimFlags.Physics) != 0);
    }

    [Fact]
    public void BlockGrab_IsThePrims_AndBlockGrabObjectTheObjects_InBothEngines()
    {
        const string Source = "default { state_entry() { llSetStatus(STATUS_BLOCK_GRAB, FALSE); llSetStatus(STATUS_BLOCK_GRAB_OBJECT, TRUE); "
            + "llSay(0, \"s \" + (string)llGetStatus(STATUS_BLOCK_GRAB) + (string)llGetStatus(STATUS_BLOCK_GRAB_OBJECT)); } }";

        h.RezScriptInto(h.Prim, Source);
        SchedulerHarnessYEngine.Rez(h, h.Prim, Source);

        Assert.True(h.PumpUntil(() => h.Said.Count(s => s == "s 01") == 2, TimeSpan.FromSeconds(20)), string.Join(" | ", h.Said));
        Assert.True(h.Prim.ParentGroup.BlockGrabOverride);
    }

    [Fact]
    public void AFamily_IsWhatOneObjectRezzed_WhicheverOfItsPrims()
    {
        SceneObjectGroup gun = SceneHelpers.AddSceneObject(h.Scene, 2, _owner, "gun", 0x700);
        SceneObjectPart barrel = gun.Parts.First(p => !p.IsRoot);
        SceneObjectGroup bullet = SceneHelpers.CreateSceneObject(1, _owner, "bullet", 0x500);
        TaskInventoryItem item = TaskInventoryHelpers.AddSceneObject(h.Scene.AssetService, barrel, "bullet", UUID.Random(), bullet, UUID.Random());
        SceneObjectGroup one = Shoot(null);
        SceneObjectGroup two = Shoot(ScriptRez.Read(barrel, [1, 0x48], Assert.Fail).Prepare);      // no collide family, die on collide
        Assert.Equal((barrel.UUID, gun.UUID), (one.RezzerID, two.RezzerID));
        h.Scene.DeleteSceneObject(gun, false);

        two.RootPart.PhysicsCollision(Hit(one.RootPart.LocalId));

        Assert.False(GoneAfterAMoment(two));

        SceneObjectGroup Shoot(Action<SceneObjectGroup> prepare) => Assert.Single(h.Scene.RezObject(
            barrel, item, _owner, UUID.Zero, new Vector3(100, 110, 30), Quaternion.Identity, Vector3.Zero, 0, true, false, false, prepare));
    }

    // An item of several objects, which Phlox rezzes
    [Fact]
    public void LocalSpin_IsAboutEachObjectsOwnAxis()
    {
        SceneObjectGroup one = SceneHelpers.CreateSceneObject(1, _owner, "one", 0x600), two = SceneHelpers.CreateSceneObject(1, _owner, "two", 0x650);
        two.UpdateGroupRotationR(Quaternion.CreateFromAxisAngle(Vector3.UnitX, MathF.PI));
        AssetBase asset = AssetHelpers.CreateAsset(UUID.Random(), new CoalescedSceneObjects(_owner, one, two));
        h.Scene.AssetService.Store(asset);
        h.Prim.Inventory.AddInventoryItem(new TaskInventoryItem
        {
            Name = "both", AssetID = asset.FullID, ItemID = UUID.Random(), OwnerID = _owner,
            Type = (int)AssetType.Object, InvType = (int)InventoryType.Object
        }, true);

        h.RezScriptInto(h.Prim, "default { state_entry() { llRezObjectWithParams(\"both\", [REZ_OMEGA, <0.0, 0.0, 1.0>, TRUE, 0.5, 1.0]); llSay(0, \"rezzed\"); } }");
        Assert.True(h.PumpUntil(() => h.Said.Contains("rezzed"), TimeSpan.FromSeconds(20)));

        List<SceneObjectGroup> rezzed = h.Scene.GetSceneObjectGroups().Where(g => g.RezzerID == h.Prim.UUID).OrderBy(g => g.GroupRotation.X).ToList();
        Assert.Equal(2, rezzed.Count);
        foreach (SceneObjectGroup group in rezzed)
            Near(new Vector3(0, 0, 0.5f) * group.GroupRotation, group.RootPart.AngularVelocity);
        Assert.Contains(rezzed, g => g.RootPart.AngularVelocity.Z < -0.4f);
    }

    [Fact]
    public void ABulletThatIgnoresItsOwner_DoesNotHurtThem()
    {
        h.Scene.RegionInfo.RegionSettings.AllowDamage = true;
        ScenePresence owner = h.Scene.GetScenePresence(_owner), other = h.Scene.GetScenePresence(h.AddClient().AgentId);
        owner.Invulnerable = other.Invulnerable = false;
        SceneObjectGroup bullet = SceneHelpers.AddSceneObject(h.Scene, "bullet", _owner);
        bullet.Damage = 10f;
        bullet.NoCollideOwner = true;

        owner.PhysicsCollisionUpdate(Hit(bullet.RootPart.LocalId));
        Assert.Equal(100f, owner.Health);
        Assert.False(bullet.IsDeleted);

        other.PhysicsCollisionUpdate(Hit(bullet.RootPart.LocalId));
        Assert.Equal(90f, other.Health);
    }

    [Fact]
    public void AnObjectThatDiesOnCollide_IsToldOfItsCollisions()
    {
        SceneObjectPart part = SceneHelpers.AddSceneObject(h.Scene, "bullet", _owner).RootPart;
        var actor = new Subscriber();
        part.PhysActor = actor;
        part.CollisionSoundType = -1;

        part.ParentGroup.DieOnCollide = true;
        Assert.True(actor.Subscribed);
        part.ParentGroup.DieOnCollide = false;
        Assert.False(actor.Subscribed);
    }

    private sealed class Subscriber : NullPhysicsActor
    {
        public bool Subscribed;
        public override void SubscribeEvents(int ms) => Subscribed = true;
        public override void UnSubscribeEvents() => Subscribed = false;
    }

    [Fact]
    public void Velocity_IsTurnedWithTheRezzer_AndTakesItsVelocity()
    {
        h.Prim.ParentGroup.UpdateGroupRotationR(s_left);
        h.Prim.Velocity = new Vector3(0, 0, 7);

        Near(new Vector3(0, 5, 0), Read(new Vector3(5, 0, 0), 1, 0).Velocity);
        Near(new Vector3(5, 0, 7), Read(new Vector3(5, 0, 0), 0, 1).Velocity);

        ScriptRez Read(Vector3 velocity, int local, int inherit) => ScriptRez.Read(h.Prim, [4, velocity, local, inherit], Assert.Fail);
    }

    // A gun that is worn shoots where its wearer looks
    [Fact]
    public void AnAttachment_TurnsWithItsWearer()
    {
        ScenePresence wearer = h.Scene.GetScenePresence(_owner);
        wearer.Rotation = s_left;
        SceneObjectGroup gun = SceneHelpers.AddSceneObject(h.Scene, "gun", _owner);
        gun.AttachedAvatar = _owner;
        gun.RootPart.SetParentLocalId(wearer.LocalId);
        gun.IsAttachment = true;

        ScriptRez rez = ScriptRez.Read(gun.RootPart, [4, new Vector3(5, 0, 0), 1, 0, 3, Quaternion.Identity, 1], Assert.Fail);

        Near(new Vector3(0, 5, 0), rez.Velocity);
        Near(Vector3.UnitY, Vector3.UnitX * rez.Rotation);
    }
}
