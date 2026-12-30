/* Copyright (c) 2026 Legion Builds
 *
 * This Source Code Form is subject to the terms of the Mozilla Public
 * License, v. 2.0. If a copy of the MPL was not distributed with this
 * file, You can obtain one at https://mozilla.org/MPL/2.0/.
 */

using System;
using System.Threading;
using System.Reflection;
using System.IO;
using System.Linq;
using InWorldz.Phlox.Serialization;
using InWorldz.Phlox.Types;
using InWorldz.Phlox.VM;
using Nini.Config;
using OpenMetaverse;
using OpenSim.Framework;
using OpenSim.Region.Framework.Interfaces;
using OpenSim.Region.Framework.Scenes;
using OpenSim.Services.Interfaces;
using OpenSim.Tests.Common;
using Phlox.ScriptEngine;
using ProtoBuf;
using Xunit;

namespace InWorldz.Phlox.Tests;

/// <summary>
/// A grant from an Experience (llRequestExperiencePermissions) is held by the script item as SL's list, granted by the
/// agent, and noted as that Experience's. After a restore it comes back by the rules other grants follow: from this
/// simulator's state database whole, when the object's owner is the owner noted; from carried state only when
/// llRequestExperiencePermissions would grant it now with no dialog (the script is still in that Experience, the
/// Experience is allowed here, the granter is here and still allows it), and a granter not here yet leaves it waiting as a
/// claim, decided when that avatar arrives anywhere in the region. No run_time_permissions and no experience_permissions
/// is posted by a restore. The script's Experience is its item's: a grant noted with an Experience the item does not name
/// ends at the restore, with no event. A grant from this simulator's state database whose Experience the land no longer
/// lets run ends at the restore, with one experience_permissions_denied.
/// </summary>
// Runs in parallel: each test has its own harnesses, avatars, items, assets and Experience module (registered on its own
// scene), and rows under random item ids in the state database every harness shares; nothing process-wide is changed.
public class ExperienceGrantRestoreTests
{
    /// <summary>SL's list: TAKE_CONTROLS | TRIGGER_ANIMATION | ATTACH | TRACK_CAMERA | CONTROL_CAMERA | TELEPORT.</summary>
    private const int ExperiencePerms = 0x4 | 0x10 | 0x20 | 0x400 | 0x800 | 0x1000;
    private const int Debit = 0x2, TakeControls = 0x4;
    private const int RegionStart = 0, NewRez = 1;
    private const string Phlox = "InWorldz.Phlox";

    /// <summary>Driven over channel 7: "xp KEY", "ask KEY MASK", "reset". A touch reports the grant.</summary>
    private const string Game = @"
        default {
            state_entry() { llListen(7, """", NULL_KEY, """"); llSay(0, ""entry""); }
            touch_start(integer t) { llSay(0, ""perms="" + (string)llGetPermissions() + "" key="" + (string)llGetPermissionsKey()); }
            listen(integer c, string n, key k, string m) {
                list w = llParseString2List(m, ["" ""], []);
                string cmd = llList2String(w, 0);
                if (cmd == ""xp"") llRequestExperiencePermissions(llList2Key(w, 1), """");
                else if (cmd == ""ask"") llRequestPermissions(llList2Key(w, 1), (integer)llList2String(w, 2));
                else if (cmd == ""reset"") llResetScript();
            }
            experience_permissions(key a) { llSay(0, ""xp="" + (string)a); }
            experience_permissions_denied(key a, integer r) { llSay(0, ""xpdenied="" + (string)r); }
            run_time_permissions(integer p) { llSay(0, ""rtp="" + (string)p); }
        }";

    // ── helpers ──────────────────────────────────────────────────────────────

    private static void Command(SchedulerHarness h, string msg, string expect = null)
    {
        int before = expect == null ? 0 : h.Said.Count(s => s == expect);
        h.Scene.SimChat(msg, ChatTypeEnum.Region, 7, h.Prim.AbsolutePosition, "tester", UUID.Random(), false);
        if (expect != null)
            Assert.True(h.PumpUntil(() => h.Said.Count(s => s == expect) > before), "no '" + expect + "' after '" + msg + "': " + SavedStateRig.SaidText(h));
        else
            h.PumpUntilIdle(TimeSpan.FromSeconds(5));
    }

    private static string Report(SchedulerHarness h, UUID item)
    {
        int before = h.Said.Count(s => s.StartsWith("perms=", StringComparison.Ordinal));
        h.PostTouch(item);
        Assert.True(h.PumpUntil(() => h.Said.Count(s => s.StartsWith("perms=", StringComparison.Ordinal)) > before), SavedStateRig.SaidText(h));
        return h.Said.Last(s => s.StartsWith("perms=", StringComparison.Ordinal));
    }

    private static string Perms(int mask, UUID key) => "perms=" + mask + " key=" + key;

    /// <summary>No permission event of either kind was posted.</summary>
    private static void NoPermissionEvents(SchedulerHarness h)
    {
        Assert.DoesNotContain(h.Said, s => s.StartsWith("rtp=", StringComparison.Ordinal));
        Assert.DoesNotContain(h.Said, s => s.StartsWith("xp=", StringComparison.Ordinal));
        Assert.DoesNotContain(h.Said, s => s.StartsWith("xpdenied=", StringComparison.Ordinal));
    }

    private static LSLSystemAPI Api(SchedulerHarness h, UUID item)
        => ((System.Collections.Generic.Dictionary<UUID, LSLSystemAPI>)SavedStateRig.Field(SavedStateRig.Exe(h), "m_Apis"))[item];

    private static void SetOwner(SceneObjectGroup g, UUID owner)
    {
        foreach (SceneObjectPart p in g.Parts) p.OwnerID = owner;
    }

    /// <summary>The region knows one Experience, allowed in its estate and granted by <paramref name="grantedBy"/>.</summary>
    private static void Region(SchedulerHarness h, UUID experience, UUID grantedBy)
        => h.Scene.RegisterModuleInterface<IExperienceModule>(OneExperience.Create(experience, grantedBy));

    private static SerializedRuntimeState RowState(UUID item) => StateManager.Decode(SavedStateRig.Row(item)!.Value.Blob);

    /// <summary>
    /// The game script, compiled into <paramref name="experience"/>, runs in a first region owned by
    /// <paramref name="owner"/>; <paramref name="visitor"/>, who allowed the Experience, is asked and grants silently. The
    /// script is saved as a region stop does.
    /// </summary>
    private static void GrantAndSave(UUID owner, UUID visitor, UUID experience, UUID asset, UUID item, Action<SchedulerHarness> after = null)
    {
        using var h1 = new SchedulerHarness();
        SetOwner(h1.Prim.ParentGroup, owner);
        Region(h1, experience, visitor);
        SceneHelpers.AddScenePresence(h1.Scene, visitor);
        var inv = TaskInventoryHelpers.AddScript(h1.Scene.AssetService, h1.Prim, item, asset, "game", Game);
        inv.ExperienceID = experience;
        Assert.True(h1.Prim.Inventory.CreateScriptInstance(item, 0, false, Phlox, RegionStart));
        h1.Prim.ParentGroup.ResumeScripts();
        Assert.True(h1.PumpUntil(() => h1.Said.Contains("entry")), SavedStateRig.SaidText(h1));
        Command(h1, "xp " + visitor, "xp=" + visitor);
        after?.Invoke(h1);
        h1.PumpUntilIdle(TimeSpan.FromSeconds(2));
        h1.SaveState(item);
        SavedStateRig.WaitForWrites(h1);
    }

    /// <summary>A region restart: a new region holding the same item, started by the core's region-start path.</summary>
    private static SchedulerHarness Restart(UUID owner, UUID asset, UUID item, UUID experience)
    {
        var h2 = new SchedulerHarness();
        SetOwner(h2.Prim.ParentGroup, owner);
        var inv = TaskInventoryHelpers.AddScript(h2.Scene.AssetService, h2.Prim, item, asset, "game", Game);
        inv.ExperienceID = experience;
        inv.PermsGranter = UUID.Random();   // whatever the region database held; the core zeroes it at the start
        inv.PermsMask = Debit;
        Assert.Equal(1, h2.Prim.ParentGroup.CreateScriptInstances(0, false, Phlox, RegionStart));
        h2.Prim.ParentGroup.ResumeScripts();
        Assert.True(h2.PumpUntil(() => h2.InterpreterFor(item) != null), "the script did not load");
        h2.PumpUntilIdle(TimeSpan.FromSeconds(5));
        Assert.DoesNotContain("entry", h2.Said);   // restored, not started fresh
        return h2;
    }

    /// <summary>
    /// The game script's state as an object would carry it, its grant fields set by <paramref name="forge"/>, handed to a
    /// new object owned by <paramref name="owner"/> whose script item is compiled into <paramref name="itemExperience"/>,
    /// and started by the core as a rez.
    /// </summary>
    private static UUID RezWithCarried(SchedulerHarness h, UUID owner, UUID itemExperience, Action<SerializedRuntimeState> forge,
                                       out SceneObjectGroup copy)
    {
        var asset = UUID.Random();
        var source = UUID.Random();
        TaskInventoryHelpers.AddScript(h.Scene.AssetService, h.Prim, source, asset, "source", Game);
        Assert.True(h.Prim.Inventory.CreateScriptInstance(source, 0, false, Phlox, NewRez));
        Assert.True(h.PumpUntil(() => h.Said.Contains("entry")), SavedStateRig.SaidText(h));
        h.PumpUntilIdle(TimeSpan.FromSeconds(2));
        SerializedRuntimeState st = StateManager.Decode(StateManager.CaptureBlob((Interpreter)h.InterpreterFor(source)));
        forge(st);
        byte[] blob;
        using (var ms = new MemoryStream()) { Serializer.Serialize(ms, st); blob = ms.ToArray(); }
        SavedStateRig.PostRemove(h, h.Prim, source);
        h.Prim.Inventory.RemoveInventoryItem(source);
        h.PumpUntilIdle(TimeSpan.FromSeconds(2));

        copy = SceneHelpers.AddSceneObject(h.Scene, "Example Copy", owner);
        copy.AbsolutePosition = h.Prim.AbsolutePosition + new Vector3(4, 0, 0);
        var item = UUID.Random();
        var inv = TaskInventoryHelpers.AddScript(h.Scene.AssetService, copy.RootPart, item, asset, "copy", Game);
        inv.ExperienceID = itemExperience;
        SavedStateRig.States(h).Carry(item, asset, blob);
        h.ClearSaid(item);
        Assert.Equal(1, copy.CreateScriptInstances(0, true, Phlox, NewRez));
        Assert.True(h.PumpUntil(() => h.InterpreterFor(item) != null), "the rezzed script did not load");
        h.PumpUntilIdle(TimeSpan.FromSeconds(5));
        Assert.DoesNotContain("entry", h.Said);   // restored from the carried state, not started fresh
        return item;
    }

    private static void Forge(SerializedRuntimeState st, UUID granter, int mask, UUID owner, UUID? experience)
    {
        st.PermsGranter = granter.ToString();
        st.GrantedPermsMask = mask;
        st.PermsOwner = owner.ToString();
        st.PermsExperience = experience?.ToString();
    }

    private static int MaskOf(SceneObjectGroup g, UUID item) => g.RootPart.Inventory.GetInventoryItem(item).PermsMask;

    // ── the grant itself ─────────────────────────────────────────────────────

    [Fact]
    public void AnExperienceGrantGivesTheScriptSlsListFromTheAgent()
    {
        using var h = new SchedulerHarness();
        UUID experience = UUID.Random(), visitor = UUID.Random(), item = UUID.Random();
        Region(h, experience, visitor);
        SceneHelpers.AddScenePresence(h.Scene, visitor);
        var inv = TaskInventoryHelpers.AddScript(h.Scene.AssetService, h.Prim, item, UUID.Random(), "game", Game);
        inv.ExperienceID = experience;
        Assert.True(h.Prim.Inventory.CreateScriptInstance(item, 0, false, Phlox, RegionStart));
        h.Prim.ParentGroup.ResumeScripts();
        Assert.True(h.PumpUntil(() => h.Said.Contains("entry")), SavedStateRig.SaidText(h));

        Command(h, "xp " + visitor, "xp=" + visitor);
        Assert.Equal(Perms(ExperiencePerms, visitor), Report(h, item));
    }

    // ── a restart: the row comes back whole for the same owner ───────────────

    [Fact]
    public void ARestartGivesAnExperienceGrantBackWholeWithNoEvent()
    {
        UUID owner = UUID.Random(), visitor = UUID.Random(), experience = UUID.Random(), asset = UUID.Random(), item = UUID.Random();
        GrantAndSave(owner, visitor, experience, asset, item);
        SerializedRuntimeState row = RowState(item);
        Assert.Equal(experience.ToString(), row.PermsExperience);
        Assert.Equal(visitor.ToString(), row.PermsGranter);
        Assert.Equal(ExperiencePerms, row.GrantedPermsMask);

        // The region after the restart has no Experience module at all: a row is trusted and restored whole.
        using var h2 = Restart(owner, asset, item, experience);
        Assert.Equal(Perms(ExperiencePerms, visitor), Report(h2, item));
        NoPermissionEvents(h2);

        // Still noted as the Experience's grant: the next row says so again.
        h2.SaveState(item);
        SavedStateRig.WaitForWrites(h2);
        Assert.Equal(experience.ToString(), RowState(item).PermsExperience);
    }

    [Fact]
    public void ARestartUnderAnotherOwnerGivesNoExperienceGrantBack()
    {
        UUID owner = UUID.Random(), visitor = UUID.Random(), experience = UUID.Random(), asset = UUID.Random(), item = UUID.Random();
        GrantAndSave(owner, visitor, experience, asset, item);

        using var h2 = Restart(UUID.Random(), asset, item, experience);
        Assert.Equal(Perms(0, UUID.Zero), Report(h2, item));
        NoPermissionEvents(h2);
    }

    // ── carried state: only what the Experience would grant now with no dialog ─

    [Fact]
    public void CarriedExperienceGrantComesBackWhenTheExperienceWouldGrantItSilently()
    {
        using var h = new SchedulerHarness();
        UUID owner = h.Prim.OwnerID, visitor = UUID.Random(), experience = UUID.Random();
        Region(h, experience, visitor);
        SceneHelpers.AddScenePresence(h.Scene, visitor);   // here, not seated on the object and not wearing it
        var item = RezWithCarried(h, owner, experience, st => Forge(st, visitor, ExperiencePerms, owner, experience), out var copy);
        Assert.Equal(ExperiencePerms, MaskOf(copy, item));
        Assert.Equal(Perms(ExperiencePerms, visitor), Report(h, item));
        Assert.False(Api(h, item).HasGrantClaim);
        NoPermissionEvents(h);
    }

    /// <summary>The estate trusts the Experience, and stops doing so while the grant that comes with the object is saved.</summary>
    [Fact]
    public void CarriedExperienceGrantEndsWhenTheEstateWithdrewTheExperienceDuringTheSave()
    {
        using var h = new SchedulerHarness();
        UUID owner = h.Prim.OwnerID, visitor = UUID.Random(), experience = UUID.Random();
        var estate = PendingPermissionRequestTests.RecordingEstate.Create(experience, out IExperienceModule module, consent: true);
        lock (estate.Allowed) { estate.Allowed.Clear(); estate.Trusted.Add(experience); }
        estate.Saved = () => { lock (estate.Allowed) estate.Trusted.Clear(); };
        h.Scene.RegisterModuleInterface(module);
        SceneHelpers.AddScenePresence(h.Scene, visitor);
        var item = RezWithCarried(h, owner, experience, st => Forge(st, visitor, ExperiencePerms, owner, experience), out var copy);

        lock (estate.Writes) Assert.NotEmpty(estate.Writes);
        Assert.True(h.PumpUntil(() => h.Said.Contains("xpdenied=17")), SavedStateRig.SaidText(h));
        Assert.Equal(0, MaskOf(copy, item));
    }

    [Fact]
    public void CarriedExperienceGrantWaitsAgainWhenItsGranterLeftDuringTheSave()
    {
        using var h = new SchedulerHarness();
        UUID owner = h.Prim.OwnerID, visitor = UUID.Random(), experience = UUID.Random();
        var estate = PendingPermissionRequestTests.RecordingEstate.Create(experience, out IExperienceModule module, consent: true);
        lock (estate.Allowed) { estate.Allowed.Clear(); estate.Trusted.Add(experience); }
        h.Scene.RegisterModuleInterface(module);
        ScenePresence sp = SceneHelpers.AddScenePresence(h.Scene, visitor);
        estate.Saved = () => sp.IsChildAgent = true;
        var item = RezWithCarried(h, owner, experience, st => Forge(st, visitor, ExperiencePerms, owner, experience), out var copy);

        lock (estate.Writes) Assert.NotEmpty(estate.Writes);
        Assert.Equal(0, MaskOf(copy, item));
        Assert.True(Api(h, item).HasGrantClaim);

        estate.Saved = null;
        sp.IsChildAgent = false;
        h.Scene.EventManager.TriggerOnMakeRootAgent(sp);
        Assert.True(h.PumpUntil(() => MaskOf(copy, item) == ExperiencePerms), "the claim was not decided on arrival");
        NoPermissionEvents(h);
    }

    /// <summary>
    /// The granter blocked the Experience on its last visit, and allowed it elsewhere since. The claim is decided before the
    /// region has read that.
    /// </summary>
    [Fact]
    public void ABlockFromAnEarlierVisitDoesNotEndTheClaim()
    {
        using var h = new SchedulerHarness();
        UUID owner = h.Prim.OwnerID, visitor = UUID.Random(), experience = UUID.Random();
        var module = new OpenSim.Region.ClientStack.LindenCaps.ExperienceModule();
        IExperienceService service = ExperienceBlockedByAvatarTests.StubExperienceService.Create();
        var stub = (ExperienceBlockedByAvatarTests.StubExperienceService)(object)service;
        h.Scene.RegisterModuleInterface(service);
        h.Scene.RegionInfo.EstateSettings.AllowedExperiences = new[] { experience };
        var config = new IniConfigSource();
        config.AddConfig("Experience").Set("Enabled", "true");
        SceneHelpers.SetupSceneModules(h.Scene, config, module);
        ScenePresence sp = SceneHelpers.AddScenePresence(h.Scene, visitor);
        Assert.True(SpinWait.SpinUntil(() => Volatile.Read(ref stub.Fetches) == 2, 10000));   // as a new client, and as it arrived
        Assert.True(module.SetExperiencePermissions(visitor, experience, false));
        sp.IsChildAgent = true;
        h.Scene.EventManager.TriggerOnMakeChildAgent(sp);
        stub.Stored[(visitor, experience)] = true;
        var item = RezWithCarried(h, owner, experience, st => Forge(st, visitor, ExperiencePerms, owner, experience), out var copy);
        Assert.True(Api(h, item).HasGrantClaim);

        object store = typeof(OpenSim.Region.ClientStack.LindenCaps.ExperienceModule)
            .GetMethod("PermissionsStoreLock", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(module, new object[] { visitor });
        lock (store)   // the reading for its arrival waits
        {
            sp.IsChildAgent = false;
            h.Scene.EventManager.TriggerOnMakeRootAgent(sp);
            Assert.True(h.PumpUntil(() => !Api(h, item).HasGrantClaim), "the claim was not decided on arrival");
        }
        Assert.Equal(ExperiencePerms, MaskOf(copy, item));
    }

    /// <summary>
    /// The region knows a yes from the granter's last visit, which was forgotten elsewhere since. A trusted Experience gives
    /// its grant without one.
    /// </summary>
    [Fact]
    public void AForgottenYesDoesNotEndATrustedExperiencesGrant()
    {
        using var h = new SchedulerHarness();
        UUID owner = h.Prim.OwnerID, visitor = UUID.Random(), experience = UUID.Random();
        var module = new OpenSim.Region.ClientStack.LindenCaps.ExperienceModule();
        IExperienceService service = ExperienceBlockedByAvatarTests.StubExperienceService.Create();
        var stub = (ExperienceBlockedByAvatarTests.StubExperienceService)(object)service;
        h.Scene.RegisterModuleInterface(service);
        h.Scene.RegionInfo.EstateSettings.KeyExperiences = new[] { experience };
        var config = new IniConfigSource();
        config.AddConfig("Experience").Set("Enabled", "true");
        SceneHelpers.SetupSceneModules(h.Scene, config, module);
        ScenePresence sp = SceneHelpers.AddScenePresence(h.Scene, visitor);
        Assert.True(SpinWait.SpinUntil(() => Volatile.Read(ref stub.Fetches) == 2, 10000));   // as a new client, and as it arrived
        Assert.True(module.SetExperiencePermissions(visitor, experience, true));
        sp.IsChildAgent = true;
        h.Scene.EventManager.TriggerOnMakeChildAgent(sp);
        Assert.True(stub.Stored.TryRemove((visitor, experience), out _));
        sp.IsChildAgent = false;   // back, and not read again yet

        var item = RezWithCarried(h, owner, experience, st => Forge(st, visitor, ExperiencePerms, owner, experience), out var copy);

        Assert.True(h.PumpUntil(() => MaskOf(copy, item) == ExperiencePerms), "the grant is gone");
        Assert.True(stub.Stored[(visitor, experience)]);
    }

    [Fact]
    public void CarriedExperienceGrantWaitsForItsGranterAndTheirArrivalAnywhereDecidesIt()
    {
        using var h = new SchedulerHarness();
        UUID owner = h.Prim.OwnerID, visitor = UUID.Random(), experience = UUID.Random();
        Region(h, experience, visitor);
        var item = RezWithCarried(h, owner, experience, st => Forge(st, visitor, ExperiencePerms, owner, experience), out var copy);
        Assert.Equal(0, MaskOf(copy, item));
        Assert.True(Api(h, item).HasGrantClaim);

        var sp = SceneHelpers.AddScenePresence(h.Scene, visitor);   // arrives, neither seated on it nor wearing it
        h.Scene.EventManager.TriggerOnMakeRootAgent(sp);
        Assert.True(h.PumpUntil(() => MaskOf(copy, item) == ExperiencePerms), "the claim was not decided on arrival");
        Assert.False(Api(h, item).HasGrantClaim);
        Assert.Equal(Perms(ExperiencePerms, visitor), Report(h, item));
        NoPermissionEvents(h);
    }

    /// <summary>
    /// A carried grant is held to the decision llRequestExperiencePermissions makes: an Experience the estate blocks, one
    /// it neither allows nor trusts, and one the granter has blocked give nothing back and leave no claim.
    /// </summary>
    [Theory]
    [InlineData("blocked in the region")]
    [InlineData("not allowed in the region")]
    [InlineData("blocked by the avatar")]
    public void CarriedExperienceGrantIsNotRestoredWhereTheExperienceWouldBeDenied(string why)
    {
        using var h = new SchedulerHarness();
        UUID owner = h.Prim.OwnerID, visitor = UUID.Random(), experience = UUID.Random();
        var estate = ExperienceWithdrawnTests.ChangingEstate.Create(experience, visitor, out IExperienceModule module);
        h.Scene.RegisterModuleInterface(module);
        if (why == "blocked in the region") estate.Blocked.Add(experience);
        else if (why == "not allowed in the region") estate.Allowed.Clear();
        else estate.VisitorBlocked = true;
        SceneHelpers.AddScenePresence(h.Scene, visitor);
        var item = RezWithCarried(h, owner, experience, st => Forge(st, visitor, ExperiencePerms, owner, experience), out var copy);
        Assert.Equal(0, MaskOf(copy, item));
        Assert.False(Api(h, item).HasGrantClaim, why);
        Assert.Equal(Perms(0, UUID.Zero), Report(h, item));
        NoPermissionEvents(h);
    }

    [Fact]
    public void ForgedCarriedExperienceTheScriptIsNotInRestoresNothing()
    {
        using var h = new SchedulerHarness();
        UUID owner = h.Prim.OwnerID, visitor = UUID.Random(), experience = UUID.Random(), named = UUID.Random();
        Region(h, experience, visitor);
        SceneHelpers.AddScenePresence(h.Scene, visitor);
        // The state names an Experience the script item is not compiled into.
        var item = RezWithCarried(h, owner, experience, st => Forge(st, visitor, ExperiencePerms, owner, named), out var copy);
        Assert.Equal(0, MaskOf(copy, item));
        Assert.False(Api(h, item).HasGrantClaim);
        NoPermissionEvents(h);
    }

    [Fact]
    public void ForgedCarriedExperienceNamedByAScriptInNoExperienceRestoresNothing()
    {
        using var h = new SchedulerHarness();
        UUID owner = h.Prim.OwnerID, visitor = UUID.Random(), experience = UUID.Random();
        Region(h, experience, visitor);
        SceneHelpers.AddScenePresence(h.Scene, visitor);
        var item = RezWithCarried(h, owner, UUID.Zero, st => Forge(st, visitor, ExperiencePerms, owner, experience), out var copy);
        Assert.Equal(0, MaskOf(copy, item));
        Assert.False(Api(h, item).HasGrantClaim);
    }

    [Fact]
    public void ForgedCarriedExperienceFromAGranterWhoHasNotAllowedItRestoresNothing()
    {
        using var h = new SchedulerHarness();
        UUID owner = h.Prim.OwnerID, visitor = UUID.Random(), experience = UUID.Random();
        Region(h, experience, UUID.Random());   // someone else allowed it; the visitor never did
        SceneHelpers.AddScenePresence(h.Scene, visitor);
        var item = RezWithCarried(h, owner, experience, st => Forge(st, visitor, ExperiencePerms, owner, experience), out var copy);
        Assert.Equal(0, MaskOf(copy, item));
        Assert.Equal(Perms(0, UUID.Zero), Report(h, item));
        Assert.False(Api(h, item).HasGrantClaim);
        NoPermissionEvents(h);
    }

    [Fact]
    public void ForgedExperienceClaimFromAGranterWhoHasNotAllowedItRestoresNothingOnArrival()
    {
        using var h = new SchedulerHarness();
        UUID owner = h.Prim.OwnerID, visitor = UUID.Random(), experience = UUID.Random();
        Region(h, experience, UUID.Random());
        var item = RezWithCarried(h, owner, experience, st => Forge(st, visitor, ExperiencePerms, owner, experience), out var copy);
        Assert.True(Api(h, item).HasGrantClaim);   // waiting, acting on nothing

        var sp = SceneHelpers.AddScenePresence(h.Scene, visitor);
        h.Scene.EventManager.TriggerOnMakeRootAgent(sp);
        Assert.True(h.PumpUntil(() => !Api(h, item).HasGrantClaim), "the claim was not decided on arrival");
        Assert.Equal(0, MaskOf(copy, item));
        NoPermissionEvents(h);
    }

    [Fact]
    public void ForgedCarriedExperienceGrantHoldingDebitGivesOnlyTheExperiencesList()
    {
        using var h = new SchedulerHarness();
        UUID owner = h.Prim.OwnerID, visitor = UUID.Random(), experience = UUID.Random();
        Region(h, experience, visitor);
        SceneHelpers.AddScenePresence(h.Scene, visitor);
        var item = RezWithCarried(h, owner, experience, st => Forge(st, visitor, ExperiencePerms | Debit, owner, experience), out var copy);
        Assert.Equal(ExperiencePerms, MaskOf(copy, item));
    }

    // ── the script's Experience is its item's, never the state's ─────────────

    private static SerializedPostedEvent QueuedExperienceGrant(UUID agent)
        => SerializedPostedEvent.FromPostedEvent(new PostedEvent
        {
            EventType = SupportedEventList.Events.EXPERIENCE_PERMISSIONS,
            Args = new object[] { agent.ToString() }
        });

    /// <summary>
    /// Carried state names an Experience and a grant from it while the script item names none (an object whose item lost
    /// its Experience on the way here, or forged state): the granter is not here yet, and no claim is left waiting for them.
    /// </summary>
    [Fact]
    public void CarriedExperienceGrantForAnItemInNoExperienceLeavesNoClaim()
    {
        using var h = new SchedulerHarness();
        UUID owner = h.Prim.OwnerID, visitor = UUID.Random(), experience = UUID.Random();
        Region(h, experience, visitor);
        var item = RezWithCarried(h, owner, UUID.Zero, st => Forge(st, visitor, ExperiencePerms, owner, experience), out var copy);
        Assert.Equal(0, MaskOf(copy, item));
        Assert.False(Api(h, item).HasGrantClaim);
        Assert.False(Api(h, item).HasExperienceClaimFor(visitor));

        var sp = SceneHelpers.AddScenePresence(h.Scene, visitor);   // arrives: nothing was waiting for them
        h.Scene.EventManager.TriggerOnMakeRootAgent(sp);
        h.PumpUntilIdle(TimeSpan.FromSeconds(3));
        Assert.Equal(0, MaskOf(copy, item));
        Assert.Equal(Perms(0, UUID.Zero), Report(h, item));
        NoPermissionEvents(h);
    }

    /// <summary>
    /// Carried state for an item in no Experience, its granter here, with an experience_permissions event still on its
    /// queue: no grant, and the event is not delivered.
    /// </summary>
    [Fact]
    public void CarriedExperienceGrantAndQueuedGrantEventForAnItemInNoExperienceGiveNothing()
    {
        using var h = new SchedulerHarness();
        UUID owner = h.Prim.OwnerID, visitor = UUID.Random(), experience = UUID.Random();
        Region(h, experience, visitor);
        SceneHelpers.AddScenePresence(h.Scene, visitor);
        var item = RezWithCarried(h, owner, UUID.Zero, st =>
        {
            Forge(st, visitor, ExperiencePerms, owner, experience);
            st.EventQueue = new[] { QueuedExperienceGrant(visitor) };
        }, out var copy);
        Assert.Equal(0, MaskOf(copy, item));
        Assert.False(Api(h, item).HasGrantClaim);
        Assert.Equal(Perms(0, UUID.Zero), Report(h, item));
        NoPermissionEvents(h);
    }

    /// <summary>The same carried state for an item that names that Experience keeps both the grant and the queued event.</summary>
    [Fact]
    public void CarriedExperienceGrantAndQueuedGrantEventForAnItemInThatExperienceAreKept()
    {
        using var h = new SchedulerHarness();
        UUID owner = h.Prim.OwnerID, visitor = UUID.Random(), experience = UUID.Random();
        Region(h, experience, visitor);
        SceneHelpers.AddScenePresence(h.Scene, visitor);
        var item = RezWithCarried(h, owner, experience, st =>
        {
            Forge(st, visitor, ExperiencePerms, owner, experience);
            st.EventQueue = new[] { QueuedExperienceGrant(visitor) };
        }, out var copy);
        Assert.True(h.PumpUntil(() => h.Said.Contains("xp=" + visitor)), "the queued event was not delivered: " + SavedStateRig.SaidText(h));
        Assert.Equal(ExperiencePerms, MaskOf(copy, item));
        Assert.Equal(Perms(ExperiencePerms, visitor), Report(h, item));
        Assert.Equal(1, h.Said.Count(s => s == "xp=" + visitor));
    }

    /// <summary>
    /// The engine's own row for a script whose item still names the Experience, saved by a real region stop (Scene.Close,
    /// the final save after the scene is emptied), gives the grant back whole on the next start, still that Experience's.
    /// </summary>
    [Fact]
    public void ARowForAnItemThatStillNamesTheExperienceSurvivesARegionStopAndStart()
    {
        UUID owner = UUID.Random(), visitor = UUID.Random(), experience = UUID.Random(), asset = UUID.Random(), item = UUID.Random();
        using (var h1 = new SchedulerHarness())
        {
            SetOwner(h1.Prim.ParentGroup, owner);
            Region(h1, experience, visitor);
            SceneHelpers.AddScenePresence(h1.Scene, visitor);
            var inv = TaskInventoryHelpers.AddScript(h1.Scene.AssetService, h1.Prim, item, asset, "game", Game);
            inv.ExperienceID = experience;
            Assert.True(h1.Prim.Inventory.CreateScriptInstance(item, 0, false, Phlox, RegionStart));
            h1.Prim.ParentGroup.ResumeScripts();
            Assert.True(h1.PumpUntil(() => h1.Said.Contains("entry")), SavedStateRig.SaidText(h1));
            Command(h1, "xp " + visitor, "xp=" + visitor);
            h1.PumpUntilIdle(TimeSpan.FromSeconds(2));
            h1.StopRegionAsTheSimulatorDoes();
        }
        Assert.Equal(experience.ToString(), RowState(item).PermsExperience);

        using var h2 = Restart(owner, asset, item, experience);
        Assert.Equal(Perms(ExperiencePerms, visitor), Report(h2, item));
        NoPermissionEvents(h2);
        h2.SaveState(item);
        SavedStateRig.WaitForWrites(h2);
        Assert.Equal(experience.ToString(), RowState(item).PermsExperience);
    }

    /// <summary>A row noting an Experience the item no longer names gives nothing back and says nothing.</summary>
    [Fact]
    public void ARowForAnItemThatNoLongerNamesTheExperienceGivesNoGrantBack()
    {
        UUID owner = UUID.Random(), visitor = UUID.Random(), experience = UUID.Random(), asset = UUID.Random(), item = UUID.Random();
        GrantAndSave(owner, visitor, experience, asset, item);

        using var h2 = Restart(owner, asset, item, UUID.Zero);
        Assert.Equal(Perms(0, UUID.Zero), Report(h2, item));
        Assert.False(Api(h2, item).HasGrantClaim);
        NoPermissionEvents(h2);
        h2.SaveState(item);
        SavedStateRig.WaitForWrites(h2);
        Assert.Null(RowState(item).PermsGranter);
        Assert.Null(RowState(item).PermsExperience);
    }

    // ── a restart onto land where the Experience can no longer run ───────────

    /// <summary>
    /// A region restart whose region has an Experience module that answers as <paramref name="estate"/> does. The game
    /// script's grant came from <paramref name="experience"/>; its granter is not in the region.
    /// </summary>
    private static SchedulerHarness RestartWithEstate(UUID owner, UUID asset, UUID item, UUID experience, Action<ExperienceWithdrawnTests.ChangingEstate> estate, UUID visitor, IExperienceService service = null)
    {
        var h2 = new SchedulerHarness();
        SetOwner(h2.Prim.ParentGroup, owner);
        var state = ExperienceWithdrawnTests.ChangingEstate.Create(experience, visitor, out IExperienceModule module);
        estate(state);
        h2.Scene.RegisterModuleInterface(module);
        if (service != null) h2.Scene.RegisterModuleInterface(service);
        var inv = TaskInventoryHelpers.AddScript(h2.Scene.AssetService, h2.Prim, item, asset, "game", Game);
        inv.ExperienceID = experience;
        Assert.Equal(1, h2.Prim.ParentGroup.CreateScriptInstances(0, false, Phlox, RegionStart));
        h2.Prim.ParentGroup.ResumeScripts();
        Assert.True(h2.PumpUntil(() => h2.InterpreterFor(item) != null), "the script did not load");
        h2.PumpUntilIdle(TimeSpan.FromSeconds(5));
        Assert.DoesNotContain("entry", h2.Said);
        return h2;
    }

    [Fact]
    public void ARestartWhereTheLandStillAllowsTheExperienceKeepsItsGrantSilently()
    {
        UUID owner = UUID.Random(), visitor = UUID.Random(), experience = UUID.Random(), asset = UUID.Random(), item = UUID.Random();
        GrantAndSave(owner, visitor, experience, asset, item);

        using var h2 = RestartWithEstate(owner, asset, item, experience, _ => { }, visitor);
        Assert.Equal(Perms(ExperiencePerms, visitor), Report(h2, item));
        NoPermissionEvents(h2);
    }

    /// <summary>
    /// SL wiki experience_permissions_denied (https://wiki.secondlife.com/wiki/Experience_permissions_denied), for an
    /// experience that can no longer run: the grant ends, and the script is told
    /// once with XP_ERROR_NOT_PERMITTED_LAND (17), at the start, not when its granter next moves.
    /// </summary>
    [Theory]
    [InlineData("no longer allowed")]
    [InlineData("blocked by the estate")]
    public void ARestartWhereTheLandNoLongerLetsTheExperienceRunEndsItsGrantWithOneDenial(string why)
    {
        UUID owner = UUID.Random(), visitor = UUID.Random(), experience = UUID.Random(), asset = UUID.Random(), item = UUID.Random();
        GrantAndSave(owner, visitor, experience, asset, item);

        using var h2 = RestartWithEstate(owner, asset, item, experience, e =>
        {
            if (why == "no longer allowed") e.Allowed.Clear();
            else e.Blocked.Add(experience);
        }, visitor);
        Assert.True(h2.PumpUntil(() => h2.Said.Contains("xpdenied=17")), why + ": " + SavedStateRig.SaidText(h2));
        Assert.Equal(Perms(0, UUID.Zero), Report(h2, item));
        Assert.Equal(0, h2.Prim.Inventory.GetInventoryItem(item).PermsMask);
        Assert.Equal(1, h2.Said.Count(s => s.StartsWith("xpdenied=", StringComparison.Ordinal)));
        Assert.DoesNotContain(h2.Said, s => s.StartsWith("xp=", StringComparison.Ordinal));

        // The ended grant is not in the next row either.
        h2.SaveState(item);
        SavedStateRig.WaitForWrites(h2);
        Assert.Null(RowState(item).PermsGranter);
    }

    // ── what ends the note ───────────────────────────────────────────────────

    /// <summary>The granter blocked the Experience while the region was down, so no sweep of the core could end the grant here.</summary>
    [Fact]
    public void ARestartAfterTheGranterBlockedTheExperienceEndsItsGrantWithOneDenial()
    {
        UUID owner = UUID.Random(), visitor = UUID.Random(), experience = UUID.Random(), asset = UUID.Random(), item = UUID.Random();
        GrantAndSave(owner, visitor, experience, asset, item);

        using var h2 = RestartWithEstate(owner, asset, item, experience, e => e.VisitorBlocked = true, visitor);
        Assert.True(h2.PumpUntil(() => h2.Said.Contains("xpdenied=4"), TimeSpan.FromSeconds(30)), SavedStateRig.SaidText(h2));
        Assert.Equal(Perms(0, UUID.Zero), Report(h2, item));
        h2.PumpUntilIdle(TimeSpan.FromSeconds(1));
        Assert.Equal(1, h2.Said.Count(s => s.StartsWith("xpdenied=", StringComparison.Ordinal)));
    }

    /// <summary>The read for a block has its answer, but the region has not heard it yet.</summary>
    internal class SlowReadEstate : ExperienceWithdrawnTests.ChangingEstate
    {
        public readonly ManualResetEventSlim Read = new(), Go = new();

        public static new SlowReadEstate Create(UUID experience, UUID visitor, out IExperienceModule module)
        {
            module = Create<IExperienceModule, SlowReadEstate>();
            var stub = (SlowReadEstate)(object)module;
            stub.Experience = experience;
            stub.Visitor = visitor;
            stub.Allowed.Add(experience);
            return stub;
        }

        protected override object Invoke(MethodInfo m, object[] a)
        {
            object answer = base.Invoke(m, a);
            if (m.Name == nameof(IExperienceModule.GetExperiencePermission) && Thread.CurrentThread.Name?.StartsWith("Phlox experience state", StringComparison.Ordinal) == true)
            {
                Read.Set();
                Go.Wait(TimeSpan.FromSeconds(60));
            }
            return answer;
        }
    }

    /// <summary>
    /// A second script's grant comes back while the read for the first one's runs. The avatar can have blocked the
    /// Experience after that read, so its answer says nothing of the second.
    /// </summary>
    [Fact]
    public void AGrantThatCameBackDuringTheReadIsCheckedByTheNextOne()
    {
        UUID owner = UUID.Random(), visitor = UUID.Random(), experience = UUID.Random();
        UUID asset = UUID.Random(), item = UUID.Random(), asset2 = UUID.Random(), item2 = UUID.Random();
        GrantAndSave(owner, visitor, experience, asset, item);
        GrantAndSave(owner, visitor, experience, asset2, item2);

        using var h2 = new SchedulerHarness();
        SetOwner(h2.Prim.ParentGroup, owner);
        var estate = SlowReadEstate.Create(experience, visitor, out IExperienceModule module);
        h2.Scene.RegisterModuleInterface(module);
        void Start(UUID id, UUID script)
        {
            TaskInventoryHelpers.AddScript(h2.Scene.AssetService, h2.Prim, id, script, "game" + id, Game).ExperienceID = experience;
            Assert.True(h2.Prim.Inventory.CreateScriptInstance(id, 0, false, Phlox, RegionStart));
            h2.Prim.ParentGroup.ResumeScripts();
            Assert.True(h2.PumpUntil(() => h2.InterpreterFor(id) != null && Api(h2, id).HasUncheckedGrant(out _, out _)), "not restored");
        }
        try
        {
            Start(item, asset);
            Assert.True(h2.PumpUntil(() => estate.Read.IsSet, TimeSpan.FromSeconds(30)), "no read");
            lock (estate.Allowed) estate.VisitorBlocked = true;
            Start(item2, asset2);
        }
        finally { estate.Go.Set(); }
        Assert.True(h2.PumpUntil(() => !Api(h2, item).HasUncheckedGrant(out _, out _), TimeSpan.FromSeconds(30)), "not checked");
        Assert.True(Api(h2, item2).HasUncheckedGrant(out _, out _));

        SavedStateRig.Exe(h2).ReadExperienceStatesNow();
        Assert.True(h2.PumpUntil(() => h2.Said.Contains("xpdenied=4"), TimeSpan.FromSeconds(30)), SavedStateRig.SaidText(h2));
        Assert.Equal(0, h2.Prim.Inventory.GetInventoryItem(item2).PermsMask);
    }

    /// <summary>
    /// The simulator kept running with another region, and still has what the avatar allowed at its last visit. The avatar
    /// blocked the Experience elsewhere since.
    /// </summary>
    [Fact]
    public void TheBlockIsReadFromTheServiceAndNotFromTheSimulatorsMemory()
    {
        UUID owner = UUID.Random(), visitor = UUID.Random(), experience = UUID.Random(), asset = UUID.Random(), item = UUID.Random();
        GrantAndSave(owner, visitor, experience, asset, item);
        var service = ExperienceStateTests.StateService.Create(new ExperienceInfo { public_id = experience, name = "Example Experience" });
        service.Permissions[(visitor, experience)] = false;

        using var h2 = RestartWithEstate(owner, asset, item, experience, _ => { }, visitor, (IExperienceService)(object)service);
        Assert.True(h2.PumpUntil(() => h2.Said.Contains("xpdenied=4"), TimeSpan.FromSeconds(30)), SavedStateRig.SaidText(h2));
        Assert.Equal(0, h2.Prim.Inventory.GetInventoryItem(item).PermsMask);
    }

    /// <summary>
    /// The script asks for ordinary permissions before the region has read the block. Until that is answered it holds the
    /// Experience's grant, which must still end.
    /// </summary>
    [Fact]
    public void AnOrdinaryRequestDoesNotKeepTheGrantOfABlockedExperience()
    {
        UUID owner = UUID.Random(), visitor = UUID.Random(), experience = UUID.Random(), asset = UUID.Random(), item = UUID.Random();
        GrantAndSave(owner, visitor, experience, asset, item);
        using var h2 = RestartWithTheReadHeld(owner, visitor, experience, asset, item, out SlowReadEstate estate, out TestClient client);
        try
        {
            Ask(h2, visitor, client);
            Assert.Equal(ExperiencePerms & ~TakeControls, h2.Prim.Inventory.GetInventoryItem(item).PermsMask);
        }
        finally { estate.Go.Set(); }

        Assert.True(h2.PumpUntil(() => h2.Said.Contains("xpdenied=4"), TimeSpan.FromSeconds(30)), SavedStateRig.SaidText(h2));
        Assert.Equal(0, h2.Prim.Inventory.GetInventoryItem(item).PermsMask);
    }

    /// <summary>The avatar says yes to an ordinary request before the region has read its block: that yes is not the Experience's.</summary>
    [Fact]
    public void AnOrdinaryYesOutlivesTheNewsOfABlock()
    {
        UUID owner = UUID.Random(), visitor = UUID.Random(), experience = UUID.Random(), asset = UUID.Random(), item = UUID.Random();
        GrantAndSave(owner, visitor, experience, asset, item);
        using var h2 = RestartWithTheReadHeld(owner, visitor, experience, asset, item, out SlowReadEstate estate, out TestClient client);
        try
        {
            Ask(h2, visitor, client);
            client.FireScriptAnswer(h2.Prim.UUID, item, 16);
            Assert.True(h2.PumpUntil(() => h2.Said.Contains("rtp=16")), SavedStateRig.SaidText(h2));
            Assert.False(Api(h2, item).HasUncheckedGrant(out _, out _));
        }
        finally { estate.Go.Set(); }

        h2.PumpUntilIdle(TimeSpan.FromSeconds(5));
        Assert.Equal(Perms(16, visitor), Report(h2, item));
        Assert.DoesNotContain(h2.Said, s => s.StartsWith("xpdenied=", StringComparison.Ordinal));
    }

    /// <summary>The same for an avatar that sits on the object, which gives the permissions with no dialog.</summary>
    [Fact]
    public void AGrantToASeatedAvatarsObjectOutlivesTheNewsOfABlock()
    {
        UUID owner = UUID.Random(), visitor = UUID.Random(), experience = UUID.Random(), asset = UUID.Random(), item = UUID.Random();
        GrantAndSave(owner, visitor, experience, asset, item);
        using var h2 = RestartWithTheReadHeld(owner, visitor, experience, asset, item, out SlowReadEstate estate, out _);
        try
        {
            ScenePresence sp = h2.Scene.GetScenePresence(visitor);
            sp.AbsolutePosition = h2.Prim.AbsolutePosition + new Vector3(1, 1, 0);   // within sit range
            sp.HandleAgentRequestSit(sp.ControllingClient, sp.UUID, h2.Prim.UUID, Vector3.Zero);
            Assert.True(h2.Prim.ParentGroup.HasSittingAvatar(visitor), "not seated");
            Command(h2, "ask " + visitor + " 16", "rtp=16");
        }
        finally { estate.Go.Set(); }

        h2.PumpUntilIdle(TimeSpan.FromSeconds(5));
        Assert.Equal(Perms(16, visitor), Report(h2, item));
        Assert.DoesNotContain(h2.Said, s => s.StartsWith("xpdenied=", StringComparison.Ordinal));
    }

    /// <summary>
    /// The seated avatar's yes to the Experience is taken at the moment the script asks it for one ordinary permission. The
    /// later grant counts whole: the Experience's permissions never become ordinary ones.
    /// </summary>
    [Fact]
    public void AnExperiencesGrantDoesNotBecomeAnOrdinaryOne()
    {
        UUID owner = UUID.Random(), visitor = UUID.Random(), experience = UUID.Random(), asset = UUID.Random(), item = UUID.Random();
        GrantAndSave(owner, visitor, experience, asset, item);
        using var h2 = RestartWithEstate(owner, asset, item, experience, _ => { }, visitor);
        ScenePresence sp = SceneHelpers.AddScenePresence(h2.Scene, visitor);
        sp.AbsolutePosition = h2.Prim.AbsolutePosition + new Vector3(1, 1, 0);   // within sit range
        sp.HandleAgentRequestSit(sp.ControllingClient, sp.UUID, h2.Prim.UUID, Vector3.Zero);
        Assert.True(h2.Prim.ParentGroup.HasSittingAvatar(visitor), "not seated");
        LSLSystemAPI api = Api(h2, item);
        var ask = new Thread(() => api.llRequestPermissions(visitor.ToString(), 16)) { IsBackground = true };
        lock (SavedStateRig.Field(api, "m_experienceGrantLock"))
        {
            ask.Start();
            SpinWait.SpinUntil(() => (ask.ThreadState & (ThreadState.WaitSleepJoin | ThreadState.Stopped)) != 0, 10000);
            typeof(LSLSystemAPI).GetMethod("SetExperienceGrant", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(api, new object[] { experience, visitor });
        }
        Assert.True(ask.Join(10000));

        Assert.Equal(16, h2.Prim.Inventory.GetInventoryItem(item).PermsMask);
        Assert.False(api.HoldsExperienceGrantFrom(visitor));
    }

    private static void Ask(SchedulerHarness h, UUID visitor, TestClient client)
    {
        int asked = client.ScriptQuestions.Count;
        Command(h, "ask " + visitor + " 16");
        Assert.True(h.PumpUntil(() => client.ScriptQuestions.Count > asked), "the script never asked: " + SavedStateRig.SaidText(h));
    }

    private static SchedulerHarness RestartWithTheReadHeld(UUID owner, UUID visitor, UUID experience, UUID asset, UUID item,
                                                           out SlowReadEstate estate, out TestClient client)
    {
        var h = new SchedulerHarness();
        SetOwner(h.Prim.ParentGroup, owner);
        SlowReadEstate slow = estate = SlowReadEstate.Create(experience, visitor, out IExperienceModule module);
        estate.VisitorBlocked = true;
        h.Scene.RegisterModuleInterface(module);
        client = (TestClient)SceneHelpers.AddScenePresence(h.Scene, visitor).ControllingClient;
        TaskInventoryHelpers.AddScript(h.Scene.AssetService, h.Prim, item, asset, "game", Game).ExperienceID = experience;
        Assert.True(h.Prim.Inventory.CreateScriptInstance(item, 0, false, Phlox, RegionStart));
        h.Prim.ParentGroup.ResumeScripts();
        Assert.True(h.PumpUntil(() => slow.Read.IsSet, TimeSpan.FromSeconds(30)), "no read");
        return h;
    }

    /// <summary>Another avatar's yes is taken at the moment the region hears that the first one has blocked the Experience.</summary>
    [Fact]
    public void AnotherAvatarsNewGrantOutlivesTheNewsOfAnOldBlock()
    {
        UUID owner = UUID.Random(), visitor = UUID.Random(), experience = UUID.Random(), asset = UUID.Random(), item = UUID.Random(), other = UUID.Random();
        GrantAndSave(owner, visitor, experience, asset, item);
        using var h2 = RestartWithEstate(owner, asset, item, experience, _ => { }, visitor);
        LSLSystemAPI api = Api(h2, item);
        Assert.True(api.HasUncheckedGrant(out _, out _));
        TaskInventoryItem held = h2.Prim.Inventory.GetInventoryItem(item);
        var news = new Thread(() => api.GrantChecked(experience, visitor, true)) { IsBackground = true };
        lock (SavedStateRig.Field(api, "m_experienceGrantLock"))
        {
            news.Start();
            SpinWait.SpinUntil(() => (news.ThreadState & (ThreadState.WaitSleepJoin | ThreadState.Stopped)) != 0, 10000);
            held.PermsGranter = other;
            held.PermsMask = ExperiencePerms;
            typeof(LSLSystemAPI).GetMethod("NoteExperienceGrant", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(api, new object[] { experience, other });
        }
        Assert.True(news.Join(10000));
        h2.PumpUntilIdle(TimeSpan.FromSeconds(5));

        Assert.Equal(other, held.PermsGranter);
        Assert.Equal(ExperiencePerms, held.PermsMask);
        Assert.DoesNotContain(h2.Said, s => s.StartsWith("xpdenied=", StringComparison.Ordinal));
    }

    /// <summary>The read that looks for a block is over: the grant stays, and is not looked at again.</summary>
    [Fact]
    public void ARestartWhereTheGranterStillAllowsTheExperienceIsCheckedOnce()
    {
        UUID owner = UUID.Random(), visitor = UUID.Random(), experience = UUID.Random(), asset = UUID.Random(), item = UUID.Random();
        GrantAndSave(owner, visitor, experience, asset, item);

        using var h2 = RestartWithEstate(owner, asset, item, experience, _ => { }, visitor);
        Assert.True(h2.PumpUntil(() => !Api(h2, item).HasUncheckedGrant(out _, out _), TimeSpan.FromSeconds(30)), "not checked");
        Assert.Equal(Perms(ExperiencePerms, visitor), Report(h2, item));
        NoPermissionEvents(h2);
    }

    /// <summary>
    /// The dialog of llRequestPermissions changes nothing until it is answered: a row saved before that still says whose
    /// grant the script holds, so a restart asks for the block. The answer's grant is no Experience's.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AnAnswerToLlRequestPermissionsEndsTheExperienceNote(bool answered)
    {
        UUID owner = UUID.Random(), visitor = UUID.Random(), experience = UUID.Random(), asset = UUID.Random(), item = UUID.Random();
        GrantAndSave(owner, visitor, experience, asset, item, h1 =>
        {
            var client = (TestClient)h1.Scene.GetScenePresence(visitor).ControllingClient;
            Ask(h1, visitor, client);
            if (!answered) return;
            client.FireScriptAnswer(h1.Prim.UUID, item, 16);
            Assert.True(h1.PumpUntil(() => h1.Said.Contains("rtp=16")), SavedStateRig.SaidText(h1));
        });
        SerializedRuntimeState row = RowState(item);
        Assert.Equal(visitor.ToString(), row.PermsGranter);
        Assert.Equal(answered ? 16 : ExperiencePerms & ~TakeControls, row.GrantedPermsMask);
        Assert.Equal(answered ? null : experience.ToString(), row.PermsExperience);

        using var h2 = RestartWithEstate(owner, asset, item, experience, e => e.VisitorBlocked = true, visitor);
        if (answered)
            Assert.False(Api(h2, item).HasUncheckedGrant(out _, out _));
        else
            Assert.True(h2.PumpUntil(() => h2.Said.Contains("xpdenied=4"), TimeSpan.FromSeconds(30)), SavedStateRig.SaidText(h2));
        Assert.Equal(answered ? Perms(16, visitor) : Perms(0, UUID.Zero), Report(h2, item));
    }

    [Fact]
    public void LlResetScriptLeavesNoExperienceGrantInTheNextRow()
    {
        UUID owner = UUID.Random(), visitor = UUID.Random(), experience = UUID.Random(), asset = UUID.Random(), item = UUID.Random();
        GrantAndSave(owner, visitor, experience, asset, item, h1 =>
        {
            h1.ClearSaid(item);
            Command(h1, "reset", "entry");
        });
        SerializedRuntimeState row = RowState(item);
        Assert.Null(row.PermsGranter);
        Assert.Equal(0, row.GrantedPermsMask);
        Assert.Null(row.PermsExperience);
    }

    // ── old rows, old carried states, older builds ───────────────────────────

    /// <summary>A row written before tag 29 holds a grant with no Experience noted: it restores whole, as any grant.</summary>
    [Fact]
    public void AnOldRowWithNoExperienceTagRestoresAsAnyGrant()
    {
        UUID owner = UUID.Random(), visitor = UUID.Random(), experience = UUID.Random(), asset = UUID.Random(), item = UUID.Random();
        GrantAndSave(owner, visitor, experience, asset, item);
        var saved = SavedStateRig.Row(item)!.Value;
        SerializedRuntimeState st = StateManager.Decode(saved.Blob);
        st.PermsExperience = null;   // as every earlier build wrote it
        using (var ms = new MemoryStream())
        {
            Serializer.Serialize(ms, st);
            SavedStateRig.PutRow(item, asset, ms.ToArray(), saved.SavedAt);
        }

        using var h2 = Restart(owner, asset, item, experience);
        Assert.Equal(Perms(ExperiencePerms, visitor), Report(h2, item));
        NoPermissionEvents(h2);
        h2.SaveState(item);
        SavedStateRig.WaitForWrites(h2);
        Assert.Null(RowState(item).PermsExperience);
    }

    /// <summary>
    /// A carried state written before tag 29 holds a grant with no Experience noted: it is an ordinary grant, a claim the
    /// granter meets only by sitting on the object or wearing it, not by arriving elsewhere in the region.
    /// </summary>
    [Fact]
    public void AnOldCarriedStateWithNoExperienceTagRestoresAsAnyGrant()
    {
        using var h = new SchedulerHarness();
        UUID owner = h.Prim.OwnerID, visitor = UUID.Random(), experience = UUID.Random();
        Region(h, experience, visitor);
        var item = RezWithCarried(h, owner, experience, st => Forge(st, visitor, ExperiencePerms, owner, null), out var copy);
        Assert.True(Api(h, item).HasGrantClaim);
        Assert.False(Api(h, item).HasExperienceClaimFor(visitor));

        var sp = SceneHelpers.AddScenePresence(h.Scene, visitor);   // arrives, neither seated on it nor wearing it
        h.Scene.EventManager.TriggerOnMakeRootAgent(sp);
        h.PumpUntilIdle(TimeSpan.FromSeconds(3));
        Assert.Equal(0, MaskOf(copy, item));
        Assert.True(Api(h, item).HasGrantClaim);   // still waiting for a seat or a wearer, as before
        NoPermissionEvents(h);
    }

    /// <summary>
    /// A grant the land ended (its avatar entered a parcel where the Experience can no longer run) stays ended across a
    /// real region stop (Scene.Close) and start: the row holds no grant, and the restored script holds none.
    /// </summary>
    [Fact]
    public void AGrantTheLandEndedStaysEndedAfterARegionStopAndStart()
    {
        UUID owner = UUID.Random(), experience = UUID.Random(), visitor = UUID.Random(), asset = UUID.Random(), item = UUID.Random();
        using (var h1 = new SchedulerHarness())
        {
            SetOwner(h1.Prim.ParentGroup, owner);
            var estate = ExperienceWithdrawnTests.ChangingEstate.Create(experience, visitor, out IExperienceModule module);
            h1.Scene.RegisterModuleInterface(module);
            ScenePresence sp = SceneHelpers.AddScenePresence(h1.Scene, visitor);
            var inv = TaskInventoryHelpers.AddScript(h1.Scene.AssetService, h1.Prim, item, asset, "game", Game);
            inv.ExperienceID = experience;
            Assert.True(h1.Prim.Inventory.CreateScriptInstance(item, 0, false, Phlox, RegionStart));
            h1.Prim.ParentGroup.ResumeScripts();
            Assert.True(h1.PumpUntil(() => h1.Said.Contains("entry")), SavedStateRig.SaidText(h1));
            Command(h1, "xp " + visitor, "xp=" + visitor);

            lock (estate.Allowed) estate.Allowed.Clear();
            h1.Scene.EventManager.TriggerAvatarEnteringNewParcel(sp, 1, h1.Scene.RegionInfo.RegionID);
            Assert.True(h1.PumpUntil(() => h1.Said.Contains("xpdenied=17")), SavedStateRig.SaidText(h1));
            h1.PumpUntilIdle(TimeSpan.FromSeconds(2));
            h1.StopRegionAsTheSimulatorDoes();
        }
        SerializedRuntimeState row = RowState(item);
        Assert.Equal(0, row.GrantedPermsMask);
        Assert.True(string.IsNullOrEmpty(row.PermsGranter), "the row holds a granter");
        Assert.True(string.IsNullOrEmpty(row.PermsExperience), "the row notes an Experience");

        using var h2 = Restart(owner, asset, item, experience);
        Assert.Equal(Perms(0, UUID.Zero), Report(h2, item));
        NoPermissionEvents(h2);
    }

    /// <summary>The older contract (no tag 29) reads a state this build writes: protobuf skips the unknown field.</summary>
    [ProtoContract]
    public class OlderState
    {
        [ProtoMember(1, IsRequired = true)] public int IP;
        [ProtoMember(2, IsRequired = true)] public int LSLState;
        [ProtoMember(9, IsRequired = true)] public RuntimeState.Status RunState;
        [ProtoMember(16)] public string PermsGranter;
        [ProtoMember(17)] public int GrantedPermsMask;
        [ProtoMember(27)] public string BytecodeIdentity;
        [ProtoMember(28)] public string PermsOwner;
    }

    [Fact]
    public void AnOlderBuildReadsAStateThatNotesAnExperienceGrant()
    {
        UUID granter = UUID.Random(), owner = UUID.Random();
        var st = new SerializedRuntimeState { LSLState = 3, BytecodeIdentity = "b" };
        Forge(st, granter, ExperiencePerms, owner, UUID.Random());
        byte[] blob;
        using (var ms = new MemoryStream()) { Serializer.Serialize(ms, st); blob = ms.ToArray(); }
        using var read = new MemoryStream(blob);
        var older = Serializer.Deserialize<OlderState>(read);
        Assert.Equal(3, older.LSLState);
        Assert.Equal("b", older.BytecodeIdentity);
        Assert.Equal(granter.ToString(), older.PermsGranter);
        Assert.Equal(ExperiencePerms, older.GrantedPermsMask);
        Assert.Equal(owner.ToString(), older.PermsOwner);
    }
}
