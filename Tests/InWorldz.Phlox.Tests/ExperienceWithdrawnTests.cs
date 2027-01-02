/* Copyright (c) 2026 Legion Builds
 *
 * This Source Code Form is subject to the terms of the Mozilla Public
 * License, v. 2.0. If a copy of the MPL was not distributed with this
 * file, You can obtain one at https://mozilla.org/MPL/2.0/.
 */

using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using InWorldz.Phlox.Types;
using OpenMetaverse;
using OpenSim.Framework;
using OpenSim.Region.Framework.Interfaces;
using OpenSim.Region.Framework.Scenes;
using OpenSim.Services.Interfaces;
using OpenSim.Tests.Common;
using Phlox.ScriptEngine;
using Xunit;

namespace InWorldz.Phlox.Tests;

/// <summary>
/// A grant from an Experience ends when its avatar enters a parcel on which that Experience is unable to run. SL wiki
/// experience_permissions_denied (https://wiki.secondlife.com/wiki/Experience_permissions_denied), for an experience
/// that can no longer run: the agent moved onto a parcel that the experience cannot run on. The script's item loses
/// the grant and the controls it took, and gets experience_permissions_denied with XP_ERROR_NOT_PERMITTED_LAND (17).
/// Where the Experience still runs nothing changes, and a grant that did not come from an Experience is left alone.
/// </summary>
// Runs in parallel: each test has its own harness, avatar, items and Experience module on its own scene.
public class ExperienceWithdrawnTests
{
    private const int ExperiencePerms = 0x4 | 0x10 | 0x20 | 0x400 | 0x800 | 0x1000;
    private const int RegionStart = 0;
    private const string Phlox = "InWorldz.Phlox";

    /// <summary>Driven over channel 7: "xp KEY", "ask KEY MASK", "take". A touch reports the grant.</summary>
    private const string Game = @"
        default {
            state_entry() { llListen(7, """", NULL_KEY, """"); llSay(0, ""entry""); }
            touch_start(integer t) { llSay(0, ""perms="" + (string)llGetPermissions() + "" key="" + (string)llGetPermissionsKey()); }
            listen(integer c, string n, key k, string m) {
                list w = llParseString2List(m, ["" ""], []);
                string cmd = llList2String(w, 0);
                if (cmd == ""xp"") llRequestExperiencePermissions(llList2Key(w, 1), """");
                else if (cmd == ""ask"") llRequestPermissions(llList2Key(w, 1), (integer)llList2String(w, 2));
                else if (cmd == ""take"") { llTakeControls(CONTROL_FWD, TRUE, FALSE); llSay(0, ""took""); }
            }
            experience_permissions(key a) { llSay(0, ""xp="" + (string)a); }
            experience_permissions_denied(key a, integer r) { llSay(0, ""xpdenied="" + (string)a + "" "" + (string)r); }
            run_time_permissions(integer p) { llSay(0, ""rtp="" + (string)p); }
        }";

    /// <summary>One Experience the visitor allowed; the estate's allowed, key and blocked lists can change.</summary>
    internal class ChangingEstate : DispatchProxy
    {
        public UUID Experience, Visitor;
        /// <summary>A second Experience that is known here.</summary>
        public UUID Other;
        /// <summary>Where the Experience can't run, as the module says when something is attached; null: nowhere.</summary>
        public Func<Vector3, bool> NotAllowedAt;
        public bool VisitorBlocked;
        /// <summary>Run each time the estate's blocked list is read.</summary>
        public Action BlockedRead;
        /// <summary>Run each time the estate's allowed list is read.</summary>
        public Action AllowedRead;
        /// <summary>Run each time the estate's trusted list is read.</summary>
        public Action TrustedRead;
        public readonly List<UUID> Allowed = new(), Trusted = new(), Blocked = new();

        public static ChangingEstate Create(UUID experience, UUID visitor, out IExperienceModule module)
        {
            module = Create<IExperienceModule, ChangingEstate>();
            var stub = (ChangingEstate)(object)module;
            stub.Experience = experience;
            stub.Visitor = visitor;
            stub.Allowed.Add(experience);
            return stub;
        }

        protected override object Invoke(MethodInfo m, object[] a)
        {
            if (m.Name == nameof(IExperienceModule.GetEstateBlockedExperiences)) BlockedRead?.Invoke();
            if (m.Name == nameof(IExperienceModule.GetEstateAllowedExperiences)) AllowedRead?.Invoke();
            if (m.Name == nameof(IExperienceModule.GetEstateKeyExperiences)) TrustedRead?.Invoke();
            lock (Allowed)
            {
                if (m.Name == nameof(IExperienceModule.GetExperiencePermission))
                    return (UUID)a[0] == Visitor && (UUID)a[1] == Experience
                        ? (VisitorBlocked ? ExperiencePermission.Blocked : ExperiencePermission.Allowed) : ExperiencePermission.None;
                if (m.Name == nameof(IExperienceModule.GetEstateAllowedExperiences)) return Allowed.ToArray();
                if (m.Name == nameof(IExperienceModule.GetEstateKeyExperiences)) return Trusted.ToArray();
                if (m.Name == nameof(IExperienceModule.GetEstateBlockedExperiences)) return Blocked.ToArray();
                if (m.Name == nameof(IExperienceModule.GetExperienceInfo))   // known to the service, and enabled
                    return (UUID)a[0] == Experience || !Other.IsZero() && (UUID)a[0] == Other
                        ? new ExperienceInfo { public_id = (UUID)a[0], name = "Example Experience" } : null;
                // Everyone administers both
                if (m.Name is nameof(IExperienceModule.IsExperienceAdmin) or nameof(IExperienceModule.IsExperienceEnabled)) return true;
                if (m.Name == nameof(IExperienceModule.IsExperienceAllowedAt)) return !(NotAllowedAt?.Invoke((Vector3)a[3]) ?? false);
                // A grant persists: the acceptance path reports denial 13 when the
                // store returns false, and the default false would deny every grant.
                if (m.Name == nameof(IExperienceModule.SetExperiencePermissions))
                    return true;
            }
            var rt = m.ReturnType;
            return rt == typeof(void) || !rt.IsValueType ? null : Activator.CreateInstance(rt);
        }
    }

    private sealed class Rig : IDisposable
    {
        public readonly SchedulerHarness H = new();
        public readonly UUID Experience = UUID.Random(), Visitor = UUID.Random(), Item = UUID.Random();
        public readonly ChangingEstate Estate;
        public readonly ScenePresence Sp;

        public Rig()
        {
            Estate = ChangingEstate.Create(Experience, Visitor, out IExperienceModule module);
            H.Scene.RegisterModuleInterface(module);
            Sp = SceneHelpers.AddScenePresence(H.Scene, Visitor);
            var inv = TaskInventoryHelpers.AddScript(H.Scene.AssetService, H.Prim, Item, UUID.Random(), "game", Game);
            inv.ExperienceID = Experience;
            Assert.True(H.Prim.Inventory.CreateScriptInstance(Item, 0, false, Phlox, RegionStart));
            H.Prim.ParentGroup.ResumeScripts();
            Assert.True(H.PumpUntil(() => H.Said.Contains("entry")), SavedStateRig.SaidText(H));
        }

        public void Command(string msg, string expect)
        {
            int before = H.Said.Count(s => s == expect);
            H.Scene.SimChat(msg, ChatTypeEnum.Region, 7, H.Prim.AbsolutePosition, "tester", UUID.Random(), false);
            Assert.True(H.PumpUntil(() => H.Said.Count(s => s == expect) > before), "no '" + expect + "' after '" + msg + "': " + SavedStateRig.SaidText(H));
        }

        public LSLSystemAPI Api => ((Dictionary<UUID, LSLSystemAPI>)SavedStateRig.Field(SavedStateRig.Exe(H), "m_Apis"))[Item];

        public string Report()
        {
            int before = H.Said.Count(s => s.StartsWith("perms=", StringComparison.Ordinal));
            H.PostTouch(Item);
            Assert.True(H.PumpUntil(() => H.Said.Count(s => s.StartsWith("perms=", StringComparison.Ordinal)) > before), SavedStateRig.SaidText(H));
            return H.Said.Last(s => s.StartsWith("perms=", StringComparison.Ordinal));
        }

        public void EnterParcel() => H.Scene.EventManager.TriggerAvatarEnteringNewParcel(Sp, 1, H.Scene.RegionInfo.RegionID);

        public void Dispose() => H.Dispose();
    }

    private static string Denied(UUID agent) => "xpdenied=" + agent + " 17";

    [Fact]
    public void TheGrantEndsWhenTheAvatarEntersAParcelWhereTheExperienceIsNoLongerAllowed()
    {
        using var r = new Rig();
        r.Command("xp " + r.Visitor, "xp=" + r.Visitor);
        Assert.Equal("perms=" + ExperiencePerms + " key=" + r.Visitor, r.Report());

        lock (r.Estate.Allowed) r.Estate.Allowed.Clear();
        r.EnterParcel();

        Assert.True(r.H.PumpUntil(() => r.H.Said.Contains(Denied(r.Visitor))), SavedStateRig.SaidText(r.H));
        Assert.Equal("perms=0 key=" + UUID.Zero, r.Report());
        Assert.Single(r.H.Said, s => s.StartsWith("xpdenied=", StringComparison.Ordinal));
        Assert.Equal(0, r.H.Prim.Inventory.GetInventoryItem(r.Item).PermsMask);
    }

    /// <summary>The estate's or a parcel's lists were edited: the avatar doesn't have to move for that.</summary>
    [Fact]
    public void TheGrantEndsAtOnceWhenTheLandsListsAreEdited()
    {
        using var r = new Rig();
        r.Command("xp " + r.Visitor, "xp=" + r.Visitor);

        r.H.Scene.EventManager.TriggerExperienceLandChanged(r.H.Scene);   // still allowed
        r.H.PumpUntilIdle(TimeSpan.FromSeconds(2));
        Assert.Equal("perms=" + ExperiencePerms + " key=" + r.Visitor, r.Report());

        lock (r.Estate.Allowed) r.Estate.Blocked.Add(r.Experience);
        r.H.Scene.EventManager.TriggerExperienceLandChanged(r.H.Scene);

        Assert.True(r.H.PumpUntil(() => r.H.Said.Contains(Denied(r.Visitor))), SavedStateRig.SaidText(r.H));
        Assert.Equal("perms=0 key=" + UUID.Zero, r.Report());
    }

    /// <summary>The avatar is on one parcel and the script on another: the Experience needs both.</summary>
    [Theory]
    [InlineData("", true)]
    [InlineData("avatar blocks", false)]
    [InlineData("script blocks", false)]
    [InlineData("avatar allows", false)]   // and the estate doesn't
    [InlineData("script allows", false)]
    [InlineData("avatar allows, script allows", true)]
    public void TheParcelsOfTheAvatarAndOfTheScriptCount(string lists, bool runs)
    {
        using var r = new Rig();
        var land = new StripLand(r.H.Scene, (128, UUID.Random()), (256, UUID.Random()));
        r.Sp.AbsolutePosition = new Vector3(40, 128, 25);
        r.H.Prim.ParentGroup.AbsolutePosition = new Vector3(210, 128, 25);
        foreach (string list in lists.Split(", ", StringSplitOptions.RemoveEmptyEntries))
        {
            LandData parcel = land.Parcels[list.StartsWith("avatar", StringComparison.Ordinal) ? 0 : 1].LandData;
            if (list.EndsWith("blocks", StringComparison.Ordinal))
                parcel.BlockedExperiences = new[] { r.Experience };
            else
            {
                parcel.AllowedExperiences = new[] { r.Experience };
                lock (r.Estate.Allowed) r.Estate.Allowed.Clear();
            }
        }
        r.H.Scene.LandChannel = land;

        r.H.Scene.SimChat("xp " + r.Visitor, ChatTypeEnum.Region, 7, r.H.Prim.AbsolutePosition, "tester", UUID.Random(), false);
        string answer = null;
        Assert.True(r.H.PumpUntil(() => (answer = r.H.Said.FirstOrDefault(s => s.StartsWith("xp=", StringComparison.Ordinal)
            || s.StartsWith("xpdenied=", StringComparison.Ordinal))) != null), SavedStateRig.SaidText(r.H));
        Assert.Equal(runs ? "xp=" + r.Visitor : Denied(r.Visitor), answer);
        Assert.Equal(runs ? 1 : 0, r.Api.llAgentInExperience(r.Visitor.ToString()));
        const int noPermission = -2;   // ENV_NO_EXPERIENCE_PERMISSION
        Assert.Equal(!runs, r.Api.llReplaceAgentEnvironment(r.Visitor.ToString(), 0f, "") == noPermission);
    }

    [Fact]
    public void TheGrantEndsWhenTheEstateBlocksTheExperience()
    {
        using var r = new Rig();
        r.Command("xp " + r.Visitor, "xp=" + r.Visitor);

        lock (r.Estate.Allowed) r.Estate.Blocked.Add(r.Experience);
        r.EnterParcel();

        Assert.True(r.H.PumpUntil(() => r.H.Said.Contains(Denied(r.Visitor))), SavedStateRig.SaidText(r.H));
        Assert.Equal("perms=0 key=" + UUID.Zero, r.Report());
    }

    /// <summary>The avatar says yes to an ordinary request while the script's land is looked at: that grant is not the Experience's.</summary>
    [Fact]
    public void AnOrdinaryYesDuringTheLandCheckIsKept()
    {
        using var r = new Rig();
        r.Command("xp " + r.Visitor, "xp=" + r.Visitor);
        var client = (TestClient)r.Sp.ControllingClient;
        int asked = client.ScriptQuestions.Count;
        r.H.Scene.SimChat("ask " + r.Visitor + " 16", ChatTypeEnum.Region, 7, r.H.Prim.AbsolutePosition, "tester", UUID.Random(), false);
        Assert.True(r.H.PumpUntil(() => client.ScriptQuestions.Count > asked), "the script never asked");

        lock (r.Estate.Allowed) r.Estate.Blocked.Add(r.Experience);
        bool answered = false;
        r.Estate.BlockedRead = () =>
        {
            if (answered) return;
            answered = true;
            client.FireScriptAnswer(r.H.Prim.UUID, r.Item, 16);
        };
        r.EnterParcel();

        Assert.True(r.H.PumpUntil(() => r.H.Said.Contains("rtp=16")), SavedStateRig.SaidText(r.H));
        Assert.Equal("perms=16 key=" + r.Visitor, r.Report());
        Assert.DoesNotContain(r.H.Said, s => s.StartsWith("xpdenied=", StringComparison.Ordinal));
    }

    [Fact]
    public void ControlsTakenUnderTheGrantAreReleased()
    {
        using var r = new Rig();
        r.Command("xp " + r.Visitor, "xp=" + r.Visitor);
        r.Command("take", "took");
        Assert.True(r.H.PumpUntil(() => r.Sp.HasScriptControls(r.Item)), "the controls were never taken");

        lock (r.Estate.Allowed) r.Estate.Allowed.Clear();
        r.EnterParcel();

        Assert.True(r.H.PumpUntil(() => r.H.Said.Contains(Denied(r.Visitor))), SavedStateRig.SaidText(r.H));
        Assert.False(r.Sp.HasScriptControls(r.Item), "the controls are still taken");
    }

    /// <summary>The avatar blocks the Experience while its grant is being ended for the land: the core has told the script.</summary>
    [Fact]
    public void AGrantThatABlockEndedMeanwhileIsNotDeniedTwice()
    {
        using var r = new Rig();
        r.Command("xp " + r.Visitor, "xp=" + r.Visitor);
        r.Command("take", "took");
        Assert.True(r.H.PumpUntil(() => r.Sp.HasScriptControls(r.Item)), "the controls were never taken");
        TaskInventoryItem item = r.H.Prim.Inventory.GetInventoryItem(r.Item);
        ((TestClient)r.Sp.ControllingClient).OnSendTakeControls = () =>
        {
            lock (item) { item.PermsGranter = UUID.Zero; item.PermsMask = 0; }
        };

        lock (r.Estate.Allowed) r.Estate.Allowed.Clear();
        r.EnterParcel();
        Assert.True(r.H.PumpUntil(() => !r.Sp.HasScriptControls(r.Item)), "the controls are still taken");
        Assert.Equal("perms=0 key=" + UUID.Zero, r.Report());   // after whatever the script was told

        Assert.DoesNotContain(r.H.Said, s => s.StartsWith("xpdenied=", StringComparison.Ordinal));
    }

    [Fact]
    public void WhereTheExperienceStillRunsTheGrantStays()
    {
        using var r = new Rig();
        r.Command("xp " + r.Visitor, "xp=" + r.Visitor);

        r.EnterParcel();
        // A trusted Experience that is no longer on the allowed list still runs here.
        lock (r.Estate.Allowed) { r.Estate.Allowed.Clear(); r.Estate.Trusted.Add(r.Experience); }
        r.EnterParcel();
        r.H.PumpUntilIdle(TimeSpan.FromSeconds(2));

        Assert.DoesNotContain(r.H.Said, s => s.StartsWith("xpdenied=", StringComparison.Ordinal));
        Assert.Equal("perms=" + ExperiencePerms + " key=" + r.Visitor, r.Report());
    }

    [Fact]
    public void AGrantThatDidNotComeFromTheExperienceIsLeftAlone()
    {
        using var r = new Rig();
        // The same avatar's grant, with the same bits, given otherwise than by the Experience (not noted as its grant).
        TaskInventoryItem item = r.H.Prim.Inventory.GetInventoryItem(r.Item);
        lock (r.H.Prim.TaskInventory) { item.PermsGranter = r.Visitor; item.PermsMask = ExperiencePerms; }

        lock (r.Estate.Allowed) r.Estate.Allowed.Clear();
        r.EnterParcel();
        r.H.PumpUntilIdle(TimeSpan.FromSeconds(2));

        Assert.DoesNotContain(r.H.Said, s => s.StartsWith("xpdenied=", StringComparison.Ordinal));
        Assert.Equal("perms=" + ExperiencePerms + " key=" + r.Visitor, r.Report());
    }
    /// <summary>
    /// A grant from the Experience replaces the grant the script held, and the controls it took for that other granter are
    /// released, as a new llRequestPermissions releases them (SL llRequestPermissions,
    /// https://wiki.secondlife.com/wiki/LlRequestPermissions: a script is allowed to hold permissions from only one
    /// agent at any moment).
    /// </summary>
    [Fact]
    public void AnExperienceGrantReleasesControlsTakenForAnotherGranter()
    {
        using var r = new Rig();
        var other = SceneHelpers.AddScenePresence(r.H.Scene, UUID.Random());
        TaskInventoryItem item = r.H.Prim.Inventory.GetInventoryItem(r.Item);
        lock (r.H.Prim.TaskInventory) { item.PermsGranter = other.UUID; item.PermsMask = 0x4; }
        r.Command("take", "took");
        Assert.True(r.H.PumpUntil(() => other.HasScriptControls(r.Item)), "the controls were never taken");

        r.Command("xp " + r.Visitor, "xp=" + r.Visitor);

        Assert.False(other.HasScriptControls(r.Item), "the other granter's controls are still taken");
        Assert.Equal("perms=" + ExperiencePerms + " key=" + r.Visitor, r.Report());
    }

    [Fact]
    public void RegionBlockRefusesExperienceGatedCalls()
    {
        using var r = new Rig();
        r.Estate.Blocked.Add(r.Experience);

        Assert.Equal(SlConst.ENV_NO_EXPERIENCE_PERMISSION,
            r.Api.llSetAgentEnvironment(r.Visitor.ToString(), 1.0f, new LSLList(new List<object>())));
    }

    [Fact]
    public void TrustedOnlyExperiencePassesThePermissionCheck()
    {
        using var r = new Rig();
        r.Estate.Allowed.Clear();
        r.Estate.Trusted.Add(r.Experience);

        Assert.Equal(SlConst.ENV_INVALID_RULE,
            r.Api.llSetAgentEnvironment(r.Visitor.ToString(), 1.0f, new LSLList(new List<object>())));
    }

}
