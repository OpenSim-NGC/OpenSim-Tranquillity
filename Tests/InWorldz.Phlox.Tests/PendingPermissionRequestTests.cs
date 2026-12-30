/* Copyright (c) 2026 Legion Builds
 *
 * This Source Code Form is subject to the terms of the Mozilla Public
 * License, v. 2.0. If a copy of the MPL was not distributed with this
 * file, You can obtain one at https://mozilla.org/MPL/2.0/.
 */

using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using InWorldz.Phlox.VM;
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
/// A permission request still waiting for its answer ends with a reset, an owner change, and the script leaving the
/// region (an unload: a crossing, a derez). SL wiki llRequestExperiencePermissions
/// (https://wiki.secondlife.com/wiki/LlRequestExperiencePermissions): a permission request still outstanding is lost when the
/// script is derezzed, moves to another region, or is reset. The llRequestPermissions page
/// (https://wiki.secondlife.com/wiki/LlRequestPermissions) says nothing
/// on a waiting request; its only rule on two requests is that the response coming last decides the granted permissions,
/// so the same rule is applied to it. An answer that arrives after the
/// request ended installs nothing and posts no event; the Experience request's timeout is stopped with it.
/// </summary>
// Runs in parallel: each test has its own harness or regions (7380, 7380) and (7380, 7379), used by no other test;
// avatars, items and Experience modules are its own. Nothing process-wide is changed.
public class PendingPermissionRequestTests
{
    private const int TriggerAnimation = 0x10, Experience = 0x2000;
    private const int ExperiencePerms = 0x4 | 0x10 | 0x20 | 0x400 | 0x800 | 0x1000;
    private const string Phlox = "InWorldz.Phlox";

    /// <summary>Driven over channel 7: "ask KEY MASK", "xp KEY", "reset".</summary>
    private const string Asker = @"
        default {
            state_entry() { llListen(7, """", NULL_KEY, """"); llSay(0, ""entry""); }
            listen(integer c, string n, key k, string m) {
                list w = llParseString2List(m, ["" ""], []);
                string cmd = llList2String(w, 0);
                if (cmd == ""ask"") { llRequestPermissions(llList2Key(w, 1), (integer)llList2String(w, 2)); llSay(0, ""asked""); }
                else if (cmd == ""xp"") { llRequestExperiencePermissions(llList2Key(w, 1), """"); llSay(0, ""asked""); }
                else if (cmd == ""reset"") llResetScript();
            }
            run_time_permissions(integer p) { llSay(0, ""rtp="" + (string)p); }
            experience_permissions(key a) { llSay(0, ""xp="" + (string)a); }
            experience_permissions_denied(key a, integer r) { llSay(0, ""xpdenied="" + (string)a + "" "" + (string)r); }
        }";

    /// <summary>The estate allows the Experience; nobody has answered it yet, so a request asks. Every write is recorded.</summary>
    internal class RecordingEstate : ExperienceWithdrawnTests.ChangingEstate
    {
        public readonly List<string> Writes = new();
        public bool FailWrites { get; set; }
        /// <summary>The module method that throws from now on.</summary>
        public volatile string Throws;
        public volatile int Properties;
        /// <summary>Runs right after a permission was saved.</summary>
        public Action Saved;

        /// <param name="consent">The module saves an answer in one step with the check for a block, as ExperienceModule does.</param>
        public static RecordingEstate Create(UUID experience, out IExperienceModule module, bool consent = false)
        {
            module = consent ? Create<IExperienceConsentModule, RecordingEstate>() : Create<IExperienceModule, RecordingEstate>();
            var stub = (RecordingEstate)(object)module;
            stub.Experience = experience;
            stub.Visitor = UUID.Random();   // nobody this test asks
            stub.Allowed.Add(experience);
            return stub;
        }

        protected override object Invoke(MethodInfo m, object[] a)
        {
            bool grants = m.Name == nameof(IExperienceConsentModule.GrantUnlessBlocked);
            if (grants && VisitorBlocked) return ExperiencePermission.Blocked;
            if (grants ? (bool)a[3] : m.Name.StartsWith("Set", StringComparison.Ordinal))
            {
                lock (Writes) Writes.Add(m.Name);
                if (!FailWrites) Saved?.Invoke();
            }
            if (grants)
            {
                if (FailWrites) return ExperiencePermission.None;
                ((Action)a[4])();
                return ExperiencePermission.Allowed;
            }
            if (m.Name == nameof(IExperienceModule.GetExperienceInfo) && Throws != m.Name)
            {
                var info = (ExperienceInfo)base.Invoke(m, a);
                if (info != null) info.properties = Properties;
                return info;
            }
            if (m.Name == Throws) throw new InvalidOperationException("no answer from " + m.Name);
            if (m.Name == nameof(IExperienceModule.SetExperiencePermissions) ||
                m.Name == nameof(IExperienceModule.SetExperiencePermission))
                return !FailWrites;
            return base.Invoke(m, a);
        }
    }

    private sealed class Rig : IDisposable
    {
        public readonly SchedulerHarness H = new();
        public readonly UUID Exp = UUID.Random(), Item = UUID.Random();
        public readonly RecordingEstate Estate;
        public readonly TestClient Client;

        public Rig(bool consent = false)
        {
            Estate = RecordingEstate.Create(Exp, out IExperienceModule module, consent);
            H.Scene.RegisterModuleInterface(module);
            Client = (TestClient)SceneHelpers.AddScenePresence(H.Scene, UUID.Random()).ControllingClient;
            var inv = TaskInventoryHelpers.AddScript(H.Scene.AssetService, H.Prim, Item, UUID.Random(), "asker", Asker);
            inv.ExperienceID = Exp;
            Assert.True(H.Prim.Inventory.CreateScriptInstance(Item, 0, false, Phlox, 0));
            H.Prim.ParentGroup.ResumeScripts();
            Assert.True(H.PumpUntil(() => H.Said.Contains("entry")), SavedStateRig.SaidText(H));
        }

        public void Command(string msg, string expect)
        {
            int before = H.Said.Count(s => s == expect);
            H.Scene.SimChat(msg, ChatTypeEnum.Region, 7, H.Prim.AbsolutePosition, "tester", UUID.Random(), false);
            Assert.True(H.PumpUntil(() => H.Said.Count(s => s == expect) > before), "no '" + expect + "' after '" + msg + "': " + SavedStateRig.SaidText(H));
        }

        /// <summary>The request is sent, and the dialog reached the avatar.</summary>
        public void Ask(bool experience)
        {
            int asked = Client.ScriptQuestions.Count;
            Command(experience ? "xp " + Client.AgentId : "ask " + Client.AgentId + " " + TriggerAnimation, "asked");
            Assert.True(H.PumpUntil(() => Client.ScriptQuestions.Count > asked), "no question was sent");
            Assert.True(Waiting(Api), "the request is not waiting");
        }

        public LSLSystemAPI Api => ((Dictionary<UUID, LSLSystemAPI>)SavedStateRig.Field(SavedStateRig.Exe(H), "m_Apis"))[Item];

        public void Answer(bool experience)
            => Client.FireScriptAnswer(H.Prim.UUID, Item, experience ? Experience : TriggerAnimation);

        public void Dispose() => H.Dispose();
    }

    /// <summary>The API still holds a request waiting for an answer (either kind).</summary>
    private static bool Waiting(LSLSystemAPI api)
        => SavedStateRig.Field(api, "m_waitingForScriptAnswer") != null
           || ((ICollection)SavedStateRig.Field(api, "m_pendingExpPerms")).Count != 0;

    private static bool Answered(IEnumerable<string> said)
        => said.Any(s => s.StartsWith("rtp=", StringComparison.Ordinal) || s.StartsWith("xp", StringComparison.Ordinal));

    private static bool ExperienceAnswered(IEnumerable<string> said)
        => said.Any(s => s.StartsWith("xp=", StringComparison.Ordinal) || s.StartsWith("xpdenied=", StringComparison.Ordinal));

    /// <summary>The late answer is given; nothing may come of it within the window.</summary>
    private static void AnswerLate(Rig r, bool experience)
    {
        r.H.ClearSaid(r.Item);
        r.Answer(experience);
        r.H.PumpUntilIdle(TimeSpan.FromSeconds(2));   // a window for what must NOT happen
        Assert.False(Answered(r.H.Said), SavedStateRig.SaidText(r.H));
        Assert.Equal(0, r.H.Prim.Inventory.GetInventoryItem(r.Item).PermsMask);
        lock (r.Estate.Writes) Assert.Empty(r.Estate.Writes);
    }

    // ── a normal answer ──────────────────────────────────────────────────────

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AnAnswerToAWaitingRequestIsTaken(bool experience)
    {
        using var r = new Rig();
        r.Ask(experience);
        r.Answer(experience);
        string expect = experience ? "xp=" + r.Client.AgentId : "rtp=" + TriggerAnimation;
        Assert.True(r.H.PumpUntil(() => r.H.Said.Contains(expect)), SavedStateRig.SaidText(r.H));
        Assert.Equal(experience ? ExperiencePerms : TriggerAnimation, r.H.Prim.Inventory.GetInventoryItem(r.Item).PermsMask);
        Assert.False(Waiting(r.Api));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AFailedExperienceGrantIsDeniedAndNotInstalled(bool consent)
    {
        using var r = new Rig(consent);
        r.Estate.FailWrites = true;
        r.Ask(true);
        r.Answer(true);

        string agent = r.Client.AgentId.ToString();
        string denied = "xpdenied=" + agent + " 13";
        Assert.True(r.H.PumpUntil(() => ExperienceAnswered(r.H.Said)), SavedStateRig.SaidText(r.H));
        Assert.Contains(denied, r.H.Said);
        Assert.DoesNotContain(r.H.Said, s => s == "xp=" + agent);
        Assert.Equal(0, r.H.Prim.Inventory.GetInventoryItem(r.Item).PermsMask);
        Assert.False(Waiting(r.Api));
    }

    /// <summary>The dialog is answered with yes; the script must hear this denial and get nothing.</summary>
    private static void YesIsDenied(Rig r, int error)
    {
        r.Answer(true);
        Assert.True(r.H.PumpUntil(() => ExperienceAnswered(r.H.Said)), SavedStateRig.SaidText(r.H));
        Assert.Equal(new[] { "xpdenied=" + r.Client.AgentId + " " + error }, r.H.Said.Where(s => ExperienceAnswered(new[] { s })));
        Assert.Equal(0, r.H.Prim.Inventory.GetInventoryItem(r.Item).PermsMask);
        lock (r.Estate.Writes) Assert.Empty(r.Estate.Writes);
        Assert.False(Waiting(r.Api));
    }

    /// <summary>The script's prim is another Experience's from now on, which the estate allows too.</summary>
    private static UUID PutIntoAnother(Rig r)
    {
        UUID other = UUID.Random();
        lock (r.Estate.Allowed) { r.Estate.Other = other; r.Estate.Allowed.Add(other); }
        Assert.Equal(1, r.Api.llSetExperienceKey(other.ToString()));
        Assert.Equal(other, r.H.Prim.Inventory.GetInventoryItem(r.Item).ExperienceID);
        return other;
    }

    [Fact]
    public void AYesToTheOldExperienceIsNotOneToTheNew()
    {
        using var r = new Rig(consent: true);
        r.Ask(true);
        PutIntoAnother(r);
        Assert.False(Waiting(r.Api));

        // The old dialog is still open, and its answer would look the same as one to a new dialog
        int asked = r.Client.ScriptQuestions.Count;
        r.Command("xp " + r.Client.AgentId, "asked");
        Assert.True(r.H.PumpUntil(() => r.H.Said.Contains("xpdenied=" + r.Client.AgentId + " 18")), SavedStateRig.SaidText(r.H));
        Assert.Equal(asked, r.Client.ScriptQuestions.Count);
        AnswerLate(r, true);

        r.Ask(true);
        r.Answer(true);
        Assert.True(r.H.PumpUntil(() => r.H.Said.Contains("xp=" + r.Client.AgentId)), SavedStateRig.SaidText(r.H));
        Assert.Equal(ExperiencePerms, r.H.Prim.Inventory.GetInventoryItem(r.Item).PermsMask);
    }

    [Fact]
    public void AnotherExperienceEndsTheGrantOfTheOldOne()
    {
        using var r = new Rig(consent: true);
        r.Ask(true);
        r.Answer(true);
        Assert.True(r.H.PumpUntil(() => r.H.Said.Contains("xp=" + r.Client.AgentId)), SavedStateRig.SaidText(r.H));
        TaskInventoryItem item = r.H.Prim.Inventory.GetInventoryItem(r.Item);
        r.H.Prim.ParentGroup.HasGroupChanged = false;

        Assert.Equal(1, r.Api.llSetExperienceKey(r.Exp.ToString()));   // the one it is in
        Assert.Equal(ExperiencePerms, item.PermsMask);
        Assert.False(r.H.Prim.ParentGroup.HasGroupChanged);

        PutIntoAnother(r);
        Assert.Equal(0, item.PermsMask);
        Assert.Equal(UUID.Zero, r.Api.HeldExperienceGrant());
    }

    [Fact]
    public void AnotherExperienceLeavesAnOrdinaryGrantAndIsSaved()
    {
        using var r = new Rig(consent: true);
        r.Ask(false);
        r.Answer(false);
        Assert.True(r.H.PumpUntil(() => r.H.Said.Contains("rtp=" + TriggerAnimation)), SavedStateRig.SaidText(r.H));
        r.H.Prim.ParentGroup.HasGroupChanged = false;
        PutIntoAnother(r);
        Assert.Equal(TriggerAnimation, r.H.Prim.Inventory.GetInventoryItem(r.Item).PermsMask);
        Assert.True(r.H.Prim.ParentGroup.HasGroupChanged);
    }

    /// <summary>The script goes to another Experience while the yes to the old one is saved.</summary>
    [Fact]
    public void AnExperienceSetDuringTheSaveGetsNoGrant()
    {
        using var r = new Rig(consent: true);
        r.Ask(true);
        r.H.ClearSaid(r.Item);
        r.Estate.Saved = () => PutIntoAnother(r);
        r.Answer(true);
        lock (r.Estate.Writes) Assert.NotEmpty(r.Estate.Writes);
        r.H.PumpUntilIdle(TimeSpan.FromSeconds(2));
        Assert.False(ExperienceAnswered(r.H.Said), SavedStateRig.SaidText(r.H));
        Assert.Equal(0, r.H.Prim.Inventory.GetInventoryItem(r.Item).PermsMask);
    }

    /// <summary>Both kinds of dialog are open: each answer goes to its own.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void BothKindsOfDialogGetTheirOwnAnswer(bool experienceFirst)
    {
        using var r = new Rig(consent: true);
        r.Ask(true);
        r.Ask(false);
        r.H.ClearSaid(r.Item);   // the commands
        foreach (bool experience in new[] { experienceFirst, !experienceFirst })
        {
            r.Answer(experience);
            string expect = experience ? "xp=" + r.Client.AgentId : "rtp=" + TriggerAnimation;
            Assert.True(r.H.PumpUntil(() => r.H.Said.Contains(expect)), SavedStateRig.SaidText(r.H));
            Assert.Equal(experience ? ExperiencePerms : TriggerAnimation, r.H.Prim.Inventory.GetInventoryItem(r.Item).PermsMask);
        }
        Assert.True(2 == r.H.Said.Count(s => Answered(new[] { s })), SavedStateRig.SaidText(r.H));
        Assert.False(Waiting(r.Api));
    }

    /// <summary>
    /// An attachment put on by an Experience's grant names that Experience, and comes on only where it can run: before the
    /// object changes hands. With an ordinary grant the Experience that the script is in has no say.
    /// </summary>
    [Theory]
    [InlineData(true, "", true)]
    [InlineData(true, "avatar", true)]
    [InlineData(true, "script", true)]
    [InlineData(true, "", false)]
    [InlineData(true, "avatar", false)]
    [InlineData(true, "script", false)]
    [InlineData(false, "avatar script", true)]
    public void AttachingAsksWhereTheGrantIsFrom(bool experience, string refused, bool temp)
    {
        const int attach = 0x20;   // PERMISSION_ATTACH
        using var r = new Rig(consent: true);
        r.H.Scene.RegisterModuleInterface(RecordingAttachments.Create(out RecordingAttachments attachments));
        UUID owner = r.H.Prim.OwnerID, wearer = r.Client.AgentId;
        if (experience)
        {
            r.Ask(true);
            r.Answer(true);
            Assert.True(r.H.PumpUntil(() => r.H.Said.Contains("xp=" + wearer)), SavedStateRig.SaidText(r.H));
        }
        else
        {
            r.Command("ask " + wearer + " " + attach, "asked");
            Assert.True(r.H.PumpUntil(() => r.Client.ScriptQuestions.Count == 1), "no question was sent");
            r.Client.FireScriptAnswer(r.H.Prim.UUID, r.Item, attach);
        }
        r.H.Prim.ParentGroup.AbsolutePosition = new Vector3(200, 200, 25);
        r.Estate.NotAllowedAt = position => refused.Contains(position == r.H.Prim.AbsolutePosition ? "script" : "avatar");
        if (!temp) r.H.Prim.OwnerID = owner = wearer;   // llAttachToAvatar is only for the owner

        if (temp) r.Api.llAttachToAvatarTemp(1);
        else r.Api.llAttachToAvatar(1);

        bool worn = !experience || refused == "";
        Assert.Equal(worn ? wearer : owner, r.H.Prim.OwnerID);
        object[] args;
        lock (attachments.Calls) args = attachments.Invocations.LastOrDefault(i => i.Name == "AttachObject").Args;
        Assert.Equal(worn, args != null);
        if (worn) Assert.Equal(experience ? r.Exp : UUID.Zero, (UUID)args[6]);
    }

    /// <summary>The block comes after the check of the old dialog's answer, and before the answer is saved.</summary>
    [Fact]
    public void ABlockSetBetweenTheCheckAndTheSaveStays()
    {
        using var r = new Rig(consent: true);
        r.Ask(true);
        r.Estate.VisitorBlocked = true;   // only the saving step sees it: the avatar isn't the Visitor
        YesIsDenied(r, 4);
    }

    [Fact]
    public void AYesToAnOldDialogIsDeniedWhenTheScriptIsInAnotherExperienceNow()
    {
        using var r = new Rig();
        r.Ask(true);
        r.H.Prim.Inventory.GetInventoryItem(r.Item).ExperienceID = UUID.Random();
        YesIsDenied(r, 5);
    }

    /// <summary>The region has taken the script out, but the engine hasn't unloaded it yet.</summary>
    [Fact]
    public void AYesForARemovedScriptSavesNothing()
    {
        using var r = new Rig();
        r.Ask(true);
        r.H.Scene.EventManager.TriggerRemoveScript(r.H.Prim.LocalId, r.Item);
        r.Answer(true);

        Assert.Equal(0, r.H.Prim.Inventory.GetInventoryItem(r.Item).PermsMask);
        lock (r.Estate.Writes) Assert.Empty(r.Estate.Writes);
    }

    /// <summary>
    /// The engine handles the news that another avatar's grant ended while this avatar's yes is being saved: the news
    /// waits for the dialog, and must then see the new grant.
    /// </summary>
    [Fact]
    public void ANewGrantOutlivesTheNewsOfAnotherAvatarsBlock()
    {
        using var r = new Rig(consent: true);
        r.Ask(true);
        LSLSystemAPI api = r.Api;
        var news = new Thread(() => api.ExperienceGrantEndedByCore(UUID.Random(), r.Exp)) { IsBackground = true };
        r.Estate.Saved = () =>
        {
            news.Start();
            SpinWait.SpinUntil(() => (news.ThreadState & (ThreadState.WaitSleepJoin | ThreadState.Stopped)) != 0, 10000);
            Assert.Equal(ThreadState.WaitSleepJoin, news.ThreadState & ThreadState.WaitSleepJoin);
        };
        r.Answer(true);
        Assert.True(news.Join(10000));

        Assert.Equal(ExperiencePerms, r.H.Prim.Inventory.GetInventoryItem(r.Item).PermsMask);
        Assert.True(api.HoldsExperienceGrantFrom(r.Client.AgentId));
    }

    /// <summary>The script lets go of the controls at the moment the core ends its grant: nothing of the grant comes back.</summary>
    [Fact]
    public void LettingGoOfTheControlsDoesNotBringBackAGrantTheCoreEnded()
    {
        using var r = new Rig(consent: true);
        r.Ask(true);
        r.Answer(true);
        LSLSystemAPI api = r.Api;
        TaskInventoryItem item = r.H.Prim.Inventory.GetInventoryItem(r.Item);
        Assert.Equal(ExperiencePerms, item.PermsMask);
        var release = new Thread(api.llReleaseControls) { IsBackground = true };
        lock (item)
        {
            release.Start();
            Assert.True(SpinWait.SpinUntil(() => (release.ThreadState & (ThreadState.WaitSleepJoin | ThreadState.Stopped)) != 0, 10000));
            Thread.Sleep(50);
            item.PermsGranter = UUID.Zero;
            item.PermsMask = 0;
        }
        Assert.True(release.Join(10000));

        Assert.Equal(0, item.PermsMask);
        Assert.Equal(UUID.Zero, item.PermsGranter);
    }

    /// <summary>The estate's trusted list is the last thing looked at before the dialog.</summary>
    [Fact]
    public void AnAvatarThatLeftDuringTheLookupsIsNotAsked()
    {
        using var r = new Rig();
        UUID agent = r.Client.AgentId;
        r.Estate.TrustedRead = () => r.H.Scene.CloseAgent(agent, false);
        r.Command("xp " + agent, "asked");

        Assert.True(r.H.PumpUntil(() => r.H.Said.Contains("xpdenied=" + agent + " 4")), SavedStateRig.SaidText(r.H));
        Assert.Empty(r.Client.ScriptQuestions);
        Assert.False(Waiting(r.Api));
    }

    /// <summary>
    /// A closing client has told its listeners already, while its avatar is still in the region. Or the avatar has given up
    /// its client.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AnAvatarWhoseConnectionIsClosingIsNotAsked(bool gone)
    {
        using var r = new Rig();
        r.Client.IsActive = false;
        ScenePresence sp = r.H.Scene.GetScenePresence(r.Client.AgentId);
        if (gone) r.Estate.TrustedRead = () => sp.ControllingClient = null;
        r.Command("xp " + r.Client.AgentId, "asked");

        Assert.True(r.H.PumpUntil(() => r.H.Said.Contains("xpdenied=" + r.Client.AgentId + " 4")), SavedStateRig.SaidText(r.H));
        Assert.Empty(r.Client.ScriptQuestions);
        Assert.False(Waiting(r.Api));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void NothingIsGivenWhenTheAvatarLeftDuringTheSave(bool toTheNextRegion)
    {
        using var r = new Rig(consent: true);
        r.Ask(true);
        UUID agent = r.Client.AgentId;
        r.Estate.Saved = () =>
        {
            if (toTheNextRegion) r.H.Scene.GetScenePresence(agent).IsChildAgent = true;
            else r.H.Scene.CloseAgent(agent, false);
        };
        r.Answer(true);

        Assert.True(r.H.PumpUntil(() => r.H.Said.Contains("xpdenied=" + agent + " 4")), SavedStateRig.SaidText(r.H));
        Assert.DoesNotContain(r.H.Said, s => s.StartsWith("xp=", StringComparison.Ordinal));
        Assert.Equal(0, r.H.Prim.Inventory.GetInventoryItem(r.Item).PermsMask);
    }

    /// <param name="lastMoment">The estate does it after the region looked for the last time, just before the grant.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void NoGrantStaysWhenTheEstateWithdrewTheExperienceDuringTheSave(bool lastMoment)
    {
        using var r = new Rig(consent: true);
        r.Ask(true);
        void Withdraw()
        {
            r.Estate.AllowedRead = null;
            lock (r.Estate.Allowed) r.Estate.Blocked.Add(r.Exp);
        }
        r.Estate.Saved = () => { if (lastMoment) r.Estate.AllowedRead = Withdraw; else Withdraw(); };
        r.Answer(true);

        string denied = "xpdenied=" + r.Client.AgentId + " 17";
        Assert.True(r.H.PumpUntil(() => r.H.Said.Contains(denied)), SavedStateRig.SaidText(r.H));
        Assert.Equal(lastMoment, r.H.Said.Contains("xp=" + r.Client.AgentId));
        Assert.Equal(0, r.H.Prim.Inventory.GetInventoryItem(r.Item).PermsMask);
    }

    [Theory]
    [InlineData((int)ExperienceFlags.Disabled, 8)]
    [InlineData((int)ExperienceFlags.Suspended, 9)]
    public void AYesToAnOldDialogIsDeniedWhenTheExperienceWasSwitchedOff(int properties, int error)
    {
        using var r = new Rig();
        r.Ask(true);
        r.Estate.Properties = properties;
        YesIsDenied(r, error);
    }

    [Fact]
    public void AYesToAnOldDialogDoesNotUndoABlockSetSince()
    {
        using var r = new Rig();
        r.Ask(true);
        r.Estate.VisitorBlocked = true;
        r.Estate.Visitor = r.Client.AgentId;
        YesIsDenied(r, 4);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AYesToAnOldDialogIsDeniedWhenTheEstateWithdrewTheExperience(bool blocked)
    {
        using var r = new Rig();
        r.Ask(true);
        lock (r.Estate.Allowed)
        {
            if (blocked) r.Estate.Blocked.Add(r.Exp);
            else r.Estate.Allowed.Clear();
        }
        YesIsDenied(r, 17);
    }

    [Theory]
    [InlineData(nameof(IExperienceModule.GetEstateBlockedExperiences), 13)]
    [InlineData(nameof(IExperienceModule.GetExperienceInfo), 6)]
    public void AYesThatCannotBeCheckedIsDenied(string throws, int error)
    {
        using var r = new Rig();
        r.Ask(true);
        r.Estate.Throws = throws;
        YesIsDenied(r, error);
    }

    [Fact]
    public void AYesIsAStorageFailureWhenTheAvatarsBlocksCannotBeRead()
    {
        using var r = new Rig();
        r.Ask(true);
        r.H.Scene.RegisterModuleInterface(StubProxy.Create<IExperienceService>((method, args) =>
            method.Name == nameof(IExperienceService.FetchExperiencePermissions) ? throw new InvalidOperationException("service down") : (false, null)));
        YesIsDenied(r, 13);
    }

    [Fact]
    public void AFailedLookupAfterTheGrantWasSavedLeavesTheGrantAndEndsTheDialog()
    {
        using var r = new Rig();
        r.Ask(true);
        r.Estate.Saved = () => r.Estate.Throws = nameof(IExperienceModule.GetExperienceInfo);
        r.Answer(true);

        Assert.True(r.H.PumpUntil(() => ExperienceAnswered(r.H.Said)), SavedStateRig.SaidText(r.H));
        Assert.Contains("xp=" + r.Client.AgentId, r.H.Said);
        Assert.Equal(ExperiencePerms, r.H.Prim.Inventory.GetInventoryItem(r.Item).PermsMask);
        lock (r.Estate.Writes) Assert.Single(r.Estate.Writes);
        Assert.False(Waiting(r.Api));
    }

    [Fact]
    public void AnAcceptedAnswerWithoutABackendIsDeniedAsNotFound()
    {
        using var r = new Rig();
        r.Ask(true);
        IExperienceModule module = (IExperienceModule)r.Estate;
        r.H.Scene.UnregisterModuleInterface(module);
        r.Answer(true);

        string agent = r.Client.AgentId.ToString();
        string denied = "xpdenied=" + agent + " 6";
        Assert.True(r.H.PumpUntil(() => ExperienceAnswered(r.H.Said)), SavedStateRig.SaidText(r.H));
        Assert.Contains(denied, r.H.Said);
        Assert.DoesNotContain(r.H.Said, s => s == "xp=" + agent);
        Assert.Equal(0, r.H.Prim.Inventory.GetInventoryItem(r.Item).PermsMask);
        Assert.False(Waiting(r.Api));
    }

    // ── a reset ──────────────────────────────────────────────────────────────

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ALateAnswerAfterAResetInstallsNothing(bool experience)
    {
        using var r = new Rig();
        r.Ask(experience);
        r.Command("reset", "entry");
        AnswerLate(r, experience);
        Assert.False(Waiting(r.Api), "the reset left the request waiting");
    }

    // ── an owner change ──────────────────────────────────────────────────────

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ALateAnswerAfterAnOwnerChangeInstallsNothing(bool experience)
    {
        using var r = new Rig();
        r.Ask(experience);
        // The owner change's own end of permissions forgets the Control record: that says it has run.
        var interp = (Interpreter)r.H.InterpreterFor(r.Item);
        lock (interp.ScriptState.EventQueueLock)
            interp.ScriptState.MiscAttributes[(int)RuntimeState.MiscAttr.Control] = new object[] { 1, 1, 0 };
        UUID buyer = UUID.Random();
        r.H.Prim.ParentGroup.SetOwner(buyer, UUID.Zero);
        r.H.Prim.Inventory.ChangeInventoryOwner(buyer);
        Assert.True(r.H.PumpUntil(() => !interp.ScriptState.MiscAttributes.ContainsKey((int)RuntimeState.MiscAttr.Control)),
            "the owner change did not reach the script");
        AnswerLate(r, experience);
        Assert.False(Waiting(r.Api), "the owner change left the request waiting");
    }

    // ── a crossing ───────────────────────────────────────────────────────────

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ALateAnswerAfterACrossingInstallsNothingOnEitherSide(bool experience)
    {
        var (a, b) = VehicleCrossingStateTests.TwoRegions(7380);
        using var ra = a;
        using var rb = b;
        UUID exp = UUID.Random();
        var estateA = RecordingEstate.Create(exp, out IExperienceModule moduleA);
        a.Scene.RegisterModuleInterface(moduleA);
        var estateB = RecordingEstate.Create(exp, out IExperienceModule moduleB);
        b.Scene.RegisterModuleInterface(moduleB);
        var client = (TestClient)SceneHelpers.AddScenePresence(a.Scene, UUID.Random()).ControllingClient;

        var sog = SceneHelpers.AddSceneObject(a.Scene, "Example Vehicle", UUID.Random());
        sog.AbsolutePosition = new Vector3(128, 3, 30);
        UUID objectId = sog.UUID, item = UUID.Random();
        var inv = TaskInventoryHelpers.AddScript(a.Scene.AssetService, sog.RootPart, item, UUID.Random(), "asker", Asker);
        inv.ExperienceID = exp;
        sog.CreateScriptInstances(0, true, a.Engine.Name, 1);
        Assert.True(VehicleCrossingStateTests.WaitFor(() => a.Heard("entry")), a.Text());

        int asked = client.ScriptQuestions.Count;
        a.Scene.SimChat(experience ? "xp " + client.AgentId : "ask " + client.AgentId + " " + TriggerAnimation,
            ChatTypeEnum.Region, 7, sog.AbsolutePosition, "tester", UUID.Random(), false);
        Assert.True(VehicleCrossingStateTests.WaitFor(() => client.ScriptQuestions.Count > asked), "no question was sent: " + a.Text());
        LSLSystemAPI apiA = VehicleCrossingStateTests.Api(a, item);
        Assert.True(VehicleCrossingStateTests.WaitFor(() => Waiting(apiA)), "the request is not waiting");

        sog.UpdateGroupPosition(new Vector3(128, -5, 30));
        Assert.True(VehicleCrossingStateTests.WaitFor(() => b.Scene.GetSceneObjectGroup(objectId) != null), "the object did not reach region B");
        Assert.True(VehicleCrossingStateTests.WaitFor(() => VehicleCrossingStateTests.Api(b, item) != null), "the script did not start in region B");
        Assert.True(VehicleCrossingStateTests.WaitFor(() => VehicleCrossingStateTests.Api(a, item) == null), "the script is still loaded in region A");
        Assert.False(Waiting(apiA), "the crossing left the request waiting in region A");

        lock (a.Said) a.Said.Clear();
        lock (b.Said) b.Said.Clear();
        client.FireScriptAnswer(objectId, item, experience ? Experience : TriggerAnimation);
        System.Threading.Thread.Sleep(2000);   // a window for what must NOT happen; both regions' schedulers run on their own threads
        lock (a.Said) Assert.False(Answered(a.Said), a.Text());
        lock (b.Said) Assert.False(Answered(b.Said), b.Text());
        Assert.Equal(0, b.Scene.GetSceneObjectGroup(objectId).RootPart.Inventory.GetInventoryItem(item).PermsMask);
        lock (estateA.Writes) Assert.Empty(estateA.Writes);
        lock (estateB.Writes) Assert.Empty(estateB.Writes);
    }
}
