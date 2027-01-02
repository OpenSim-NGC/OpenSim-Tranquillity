/* Copyright (c) 2026 KanikaBreed
 *
 * This Source Code Form is subject to the terms of the Mozilla Public
 * License, v. 2.0. If a copy of the MPL was not distributed with this
 * file, You can obtain one at https://mozilla.org/MPL/2.0/.
 */

#nullable disable

using System.Reflection;
using Nini.Config;
using OpenMetaverse;
using OpenSim.Framework;
using OpenSim.Region.CoreModules.World.Land;
using OpenSim.Region.Framework.Interfaces;
using OpenSim.Region.Framework.Scenes;
using OpenSim.Region.ScriptEngine.Interfaces;
using OpenSim.Region.ScriptEngine.Shared;
using OpenSim.Region.ScriptEngine.Shared.Api;
using OpenSim.Services.Interfaces;
using OpenSim.Tests.Common;

using LSL_Integer = OpenSim.Region.ScriptEngine.Shared.LSL_Types.LSLInteger;
using LSL_List = OpenSim.Region.ScriptEngine.Shared.LSL_Types.list;
using LSL_String = OpenSim.Region.ScriptEngine.Shared.LSL_Types.LSLString;

namespace OpenSim.Region.ScriptEngine.Shared.Tests;

/// <summary>
/// The experience functions refuse cleanly when the region has no
/// experience module loaded.
/// </summary>
public class LSL_ApiExperienceFunctionTests
{
    private sealed class StubEngine : IScriptEngine
    {
        public StubEngine(Scene world) => World = world;
        public Scene World { get; }
        public IScriptModule ScriptModule => null;
        public IConfig Config => new IniConfigSource().AddConfig("XEngine");
        /// <summary>OSSL_Api reads this once for all tests of the process, so it has to be what the others set.</summary>
        public IConfigSource ConfigSource
        {
            get
            {
                var source = new IniConfigSource();
                IConfig ossl = source.AddConfig("OSSL");
                ossl.Set("DebuggerSafe", false);
                ossl.Set("AllowOSFunctions", "true");
                ossl.Set("OSFunctionThreatLevel", "Severe");
                return source;
            }
        }
        public string ScriptEngineName => "Stub";
        public string ScriptEnginePath => "";
        public string ScriptClassName => typeof(LSL_Api).AssemblyQualifiedName;
        public string ScriptBaseClassName => typeof(LSL_Api).AssemblyQualifiedName;
        public string[] ScriptReferencedAssemblies => null;
        public ParameterInfo[] ScriptBaseClassParameters => null;
        public IScriptWorkItem QueueEventHandler(object parms) => null;
        public void CancelScriptEvent(UUID itemID, string eventName) { }
        public readonly List<string> Events = new();
        public bool PostScriptEvent(UUID itemID, EventParams parms)
        {
            Events.Add(parms.EventName + " " + string.Join(" ", parms.Params));
            return true;
        }
        public bool PostObjectEvent(uint localID, EventParams parms) => false;
        public bool PostObjectLinksetDataEvent(uint localID, int action, ReadOnlySpan<char> name, ReadOnlySpan<char> value) => false;
        public DetectParams GetDetectParams(UUID item, int number) => null;
        public void SetMinEventDelay(UUID itemID, double delay) { }
        public int GetStartParameter(UUID itemID) => 0;
        public void SetScriptState(UUID itemID, bool state, bool self) { }
        public bool Stopped;
        public bool GetScriptState(UUID itemID) => !Stopped;
        public void SetState(UUID itemID, string newState) { }
        public void ApiResetScript(UUID itemID) { }
        public void ResetScript(UUID itemID) { }
        /// <summary>The instance that runs the script now.</summary>
        public LSL_Api Running;
        public IScriptApi GetApi(UUID itemID, string name) => Running;
        public void SleepScript(UUID itemID, int delay) { }
    }

    private class FakeExperienceModule : IExperienceModule
    {
        public readonly HashSet<(UUID, UUID)> Admins = new();
        public readonly List<(UUID, UUID)> Forgotten = new();
        public readonly Dictionary<UUID, Dictionary<UUID, bool>> Permissions = new();
        public readonly Dictionary<UUID, ExperienceInfo> Infos = new();
        public bool FailReads, FailWrites;
        /// <summary>Runs while a function asks whether the Experience still counts.</summary>
        public Action DuringCheck;

        public ExperiencePermission GetExperiencePermission(UUID avatar_id, UUID experience_id)
            => !Permissions.TryGetValue(avatar_id, out Dictionary<UUID, bool> rows) || !rows.TryGetValue(experience_id, out bool allowed) ? ExperiencePermission.None
                : allowed ? ExperiencePermission.Allowed : ExperiencePermission.Blocked;
        public bool SetExperiencePermission(UUID avatar_id, UUID experience_id, ExperiencePermission perm)
        {
            if (FailWrites)
                return false;
            if (!Permissions.TryGetValue(avatar_id, out Dictionary<UUID, bool> rows))
                Permissions[avatar_id] = rows = new Dictionary<UUID, bool>();
            rows[experience_id] = perm == ExperiencePermission.Allowed;
            return true;
        }
        public bool SetExperiencePermissions(UUID avatar_id, UUID experience_id, bool allow) => true;
        public bool ForgetExperiencePermissions(UUID avatar_id, UUID experience_id)
        {
            Forgotten.Add((avatar_id, experience_id));
            return true;
        }
        public UUID[] GetAllowedExperiences(UUID avatar_id) => Array.Empty<UUID>();
        public UUID[] GetBlockedExperiences(UUID avatar_id) => Array.Empty<UUID>();
        public UUID[] GetAgentExperiences(UUID agent_id) => Array.Empty<UUID>();
        public Dictionary<UUID, bool> FetchExperiencePermissions(UUID agent_id)
            => FailReads ? throw new InvalidOperationException("no answer") : Permissions.TryGetValue(agent_id, out Dictionary<UUID, bool> rows) ? rows : new Dictionary<UUID, bool>();
        public UUID[] GetAdminExperiences(UUID agent_id) => Array.Empty<UUID>();
        public UUID[] GetConributorExperiences(UUID agent_id) => Array.Empty<UUID>();
        public ExperienceInfo GetExperienceInfo(UUID experience_id, bool fetch = false)
        {
            DuringCheck?.Invoke();
            return Info(experience_id);
        }
        private ExperienceInfo Info(UUID experience_id)
            => FailReads ? throw new InvalidOperationException("no answer") : Infos.TryGetValue(experience_id, out ExperienceInfo info) ? info : null;
        public ExperienceInfo[] GetExperienceInfos(UUID[] experience_ids, bool fetch = false)
            => Array.ConvertAll(experience_ids, id => Infos.TryGetValue(id, out ExperienceInfo info) ? info : null);
        public ExperienceInfo[] FindExperiencesByName(string query) => Array.Empty<ExperienceInfo>();
        public UUID[] GetGroupExperiences(UUID group_id) => Array.Empty<UUID>();
        public ExperienceInfo UpdateExperienceInfo(ExperienceInfo info) => info;
        public virtual bool IsExperienceAdmin(UUID agent_id, UUID experience_id) => Admins.Contains((agent_id, experience_id));
        public bool IsExperienceContributor(UUID agent_id, UUID experience_id) => false;
        public bool IsExperienceAllowedAt(Scene scene, UUID avatar_id, UUID experience_id, Vector3 position) => true;
        public UUID[] GetEstateAllowedExperiences() => Array.Empty<UUID>();
        public UUID[] GetEstateKeyExperiences() => Array.Empty<UUID>();
        public UUID[] GetEstateBlockedExperiences() => Array.Empty<UUID>();
        public void CheckAttachments(ScenePresence avatar) { }
        public bool IsExperienceEnabled(UUID experience_id) => true;
        public string GetKeyValue(UUID experience, string key) => null;
        public string CreateKeyValue(UUID experience, string key, string value) => "success";
        public string UpdateKeyValue(UUID experience, string key, string val, bool check, string original) => "success";
        public string DeleteKey(UUID experience, string key) => "success";
        public int GetKeyCount(UUID experience) => 0;
        public string[] GetKeys(UUID experience, int start, int count) => Array.Empty<string>();
        public int GetSize(UUID experience) => 0;
    }

    /// <summary>Checks, saves and grants in one step, as ExperienceModule does.</summary>
    private sealed class FakeConsentModule : FakeExperienceModule, IExperienceConsentModule, IRegionExperienceModule
    {
        /// <summary>The script's owner is in this region, and not in the one that a call without a region looks at.</summary>
        public UUID Region;
        public override bool IsExperienceAdmin(UUID agent_id, UUID experience_id) => false;
        public bool IsExperienceAdmin(UUID regionId, UUID agent_id, UUID experience_id) => regionId == Region && Admins.Contains((agent_id, experience_id));
        public UUID[] GetEstateAllowedExperiences(UUID regionId) => Array.Empty<UUID>();
        public UUID[] GetEstateKeyExperiences(UUID regionId) => Array.Empty<UUID>();
        public UUID[] GetEstateBlockedExperiences(UUID regionId) => Array.Empty<UUID>();
        public (UUID[] Allowed, UUID[] Trusted, UUID[] Blocked) GetEstateExperiences(UUID regionId) => (Array.Empty<UUID>(), Array.Empty<UUID>(), Array.Empty<UUID>());

        public readonly List<(UUID, UUID, UUID)> Cleared = new();
        /// <summary>Runs just before the step.</summary>
        public Action BeforeGrant;

        public ExperiencePermission GrantUnlessBlocked(UUID regionId, UUID avatar_id, UUID experience_id, bool save, Action grant)
        {
            BeforeGrant?.Invoke();
            ExperiencePermission known = GetExperiencePermission(avatar_id, experience_id);
            if (known != ExperiencePermission.Blocked && save)
                known = SetExperiencePermission(avatar_id, experience_id, ExperiencePermission.Allowed) ? ExperiencePermission.Allowed : ExperiencePermission.None;
            if (known == ExperiencePermission.Allowed)
                grant();
            return known;
        }

        public bool ForgetUnlessBlocked(UUID regionId, UUID avatar_id, UUID experience_id)
        {
            Cleared.Add((regionId, avatar_id, experience_id));
            return true;
        }

        /// <summary>What the service has stored, when that is not what the region knows.</summary>
        public Func<ExperiencePermission?> Stored;

        public ExperiencePermission? ReadPermission(UUID regionId, UUID avatar_id, UUID experience_id)
            => Stored != null ? Stored() : GetExperiencePermission(avatar_id, experience_id);
    }

    /// <summary>A script in an Experience that the estate allows, and an avatar it can ask.</summary>
    private sealed class Rig
    {
        public readonly Scene Scene = new SceneHelpers().SetupScene();
        public readonly SceneObjectPart Part;
        public readonly TaskInventoryItem Item;
        public readonly StubEngine Engine;
        public readonly FakeExperienceModule Module;
        public readonly LSL_Api Api = new();
        public readonly TestClient Client;
        public readonly UUID Experience = UUID.Random(), Other = UUID.Random();

        public Rig(bool consent = true)
        {
            Part = SceneHelpers.AddSceneObject(Scene).RootPart;
            Module = consent ? new FakeConsentModule { Region = Scene.RegionInfo.RegionID } : new FakeExperienceModule();
            Scene.RegisterModuleInterface<IExperienceModule>(Module);
            foreach (UUID id in new[] { Experience, Other })
            {
                Module.Infos[id] = new ExperienceInfo { public_id = id, name = "Example" };
                Module.Admins.Add((Part.OwnerID, id));
            }
            Scene.RegionInfo.EstateSettings.AllowedExperiences = new[] { Experience, Other };
            Engine = new StubEngine(Scene);
            var item = new TaskInventoryItem { ItemID = UUID.Random(), Name = "script", InvType = (int)InventoryType.LSL, Type = (int)AssetType.LSLText, ExperienceID = Experience };
            Part.Inventory.AddInventoryItem(item, false);
            Item = Part.Inventory.GetInventoryItem(item.ItemID);
            Api.Initialize(Engine, Part, Item);
            Engine.Running = Api;
            Client = AddAvatar();
        }

        public TestClient AddAvatar() => (TestClient)SceneHelpers.AddScenePresence(Scene, UUID.Random()).ControllingClient;

        public void Ask(TestClient client = null) => Api.llRequestExperiencePermissions((client ?? Client).AgentId.ToString(), "");

        public void Answer(bool yes, TestClient client = null) => (client ?? Client).FireScriptAnswer(Part.UUID, Item.ItemID, yes ? Mask : 0);

        public void AssertGranted(TestClient client = null)
        {
            Assert.Equal((client ?? Client).AgentId, Item.PermsGranter);
            Assert.Equal(Mask, Item.PermsMask);
            Assert.Equal("experience_permissions " + (client ?? Client).AgentId, Engine.Events.Last());
        }

        public void AssertDenied(int error)
        {
            Assert.Equal(new[] { "experience_permissions_denied " + Client.AgentId + " " + error }, Engine.Events);
            Assert.Equal(UUID.Zero, Item.PermsGranter);
            Assert.Equal(0, Item.PermsMask);
        }
    }

    /// <summary>What an Experience gives in this engine (llRequestExperiencePermissions).</summary>
    private const int Mask = 408628;

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AYesIsSavedAndGivesTheScriptItsPermissions(bool consent)
    {
        var r = new Rig(consent);
        r.Ask();
        r.Answer(true);

        r.AssertGranted();
        Assert.True(r.Module.Permissions[r.Client.AgentId][r.Experience]);
        r.Answer(true);   // a second click
        Assert.Single(r.Engine.Events);
    }

    [Theory]
    [InlineData("said no", 4)]
    [InlineData("blocked", 4)]
    [InlineData("left", 4)]
    [InlineData("disabled", 8)]
    [InlineData("suspended", 9)]
    [InlineData("withdrawn", 17)]
    [InlineData("unknown", 7)]
    [InlineData("lookup fails", 6)]
    [InlineData("save fails", 13)]
    public void AnOldDialogsAnswerCountsOnlyWhileTheExperienceIsStillAllowed(string why, int error)
    {
        foreach (bool consent in new[] { true, false })
        {
            var r = new Rig(consent);
            r.Ask();
            switch (why)
            {
                case "blocked": r.Module.Permissions[r.Client.AgentId] = new Dictionary<UUID, bool> { [r.Experience] = false }; break;
                case "left": r.Scene.CloseAgent(r.Client.AgentId, false); break;
                case "disabled": r.Module.Infos[r.Experience].properties = (int)ExperienceFlags.Disabled; break;
                case "suspended": r.Module.Infos[r.Experience].properties = (int)ExperienceFlags.Suspended; break;
                case "withdrawn": r.Scene.RegionInfo.EstateSettings.AllowedExperiences = Array.Empty<UUID>(); break;
                case "unknown": r.Module.Infos.Clear(); break;
                case "lookup fails": r.Module.FailReads = true; break;
                case "save fails": r.Module.FailWrites = true; break;
            }
            r.Answer(why != "said no");

            r.AssertDenied(error);
            Assert.False(r.Module.Permissions.TryGetValue(r.Client.AgentId, out Dictionary<UUID, bool> rows) && rows[r.Experience]);
            r.Engine.Events.Clear();
            r.Answer(true);   // the dialog is gone
            Assert.Empty(r.Engine.Events);
        }
    }

    [Fact]
    public void AnExperienceAllowedBeforeGrantsWithNoDialogUnlessItIsBlockedMeanwhile()
    {
        var r = new Rig();
        r.Module.Permissions[r.Client.AgentId] = new Dictionary<UUID, bool> { [r.Experience] = true };
        r.Ask();
        r.AssertGranted();
        Assert.Empty(r.Client.ScriptQuestions);

        r = new Rig();
        var rows = r.Module.Permissions[r.Client.AgentId] = new Dictionary<UUID, bool> { [r.Experience] = true };
        ((FakeConsentModule)r.Module).BeforeGrant = () => rows[r.Experience] = false;
        r.Ask();
        r.AssertDenied(4);
    }

    /// <summary>What the region knows is from an earlier visit; the avatar changed it on another simulator.</summary>
    [Theory]
    [InlineData(false, ExperiencePermission.None, 0)]
    [InlineData(false, ExperiencePermission.Blocked, 4)]
    [InlineData(false, null, 13)]
    [InlineData(true, ExperiencePermission.None, 0)]
    [InlineData(true, ExperiencePermission.Blocked, 4)]
    [InlineData(true, null, 13)]
    public void AnAnswerFromAnEarlierVisitIsReadAgain(bool known, ExperiencePermission? stored, int error)
    {
        var r = new Rig();
        var module = (FakeConsentModule)r.Module;
        r.Module.Permissions[r.Client.AgentId] = new Dictionary<UUID, bool> { [r.Experience] = known };
        module.BeforeGrant = () => r.Module.Permissions.Clear();   // the module finds that it is not stored
        module.Stored = () =>
        {
            if (stored == ExperiencePermission.None)
                r.Module.Permissions.Clear();   // it is known here from then on
            return stored;
        };
        r.Ask();

        if (error != 0)
        {
            r.AssertDenied(error);
            return;
        }
        Assert.Single(r.Client.ScriptQuestions);
        Assert.Empty(r.Engine.Events);
        module.BeforeGrant = null;
        r.Answer(true);
        r.AssertGranted();
    }

    /// <summary>A closing client has told its listeners already, while its avatar is still in the region.</summary>
    [Fact]
    public void AnAvatarWhoseConnectionIsClosingIsDeniedAtOnce()
    {
        var r = new Rig();
        r.Client.IsActive = false;
        r.Ask();
        r.AssertDenied(4);
        r.Client.Close();   // whatever it still tells
        r.AssertDenied(4);

        r = new Rig();
        r.Scene.GetScenePresence(r.Client.AgentId).ControllingClient = null;   // given up as the avatar leaves
        r.Ask();
        r.AssertDenied(4);
    }

    [Theory]
    [InlineData(true, "withdrawn", 17)]
    [InlineData(false, "withdrawn", 17)]
    [InlineData(false, "next region", 4)]
    [InlineData(false, "logged out", 4)]
    public void NothingIsGivenWhenThatChangesDuringTheSave(bool saved, string what, int error)
    {
        var r = new Rig();
        if (saved)
            r.Module.Permissions[r.Client.AgentId] = new Dictionary<UUID, bool> { [r.Experience] = true };
        ((FakeConsentModule)r.Module).BeforeGrant = () =>
        {
            switch (what)
            {
                case "withdrawn": r.Scene.RegionInfo.EstateSettings.AllowedExperiences = Array.Empty<UUID>(); break;
                case "next region": r.Scene.GetScenePresence(r.Client.AgentId).IsChildAgent = true; break;
                case "logged out": r.Scene.CloseAgent(r.Client.AgentId, false); break;
            }
        };
        r.Ask();
        if (!saved)
            r.Answer(true);
        r.AssertDenied(error);
    }

    [Fact]
    public void EveryAvatarAskedCanAnswer()
    {
        var r = new Rig();
        TestClient second = r.AddAvatar();
        r.Ask();
        r.Ask(second);
        r.Answer(true, second);
        r.AssertGranted(second);
        r.Answer(true);
        r.AssertGranted();
    }

    [Fact]
    public void AnAnswerToAnotherDialogOfTheSameAvatarIsNotTaken()
    {
        var r = new Rig();
        r.Ask();
        r.Client.FireScriptAnswer(r.Part.UUID, UUID.Random(), Mask);          // another script in the prim
        r.Api.llRequestPermissions(r.Client.AgentId.ToString(), 0x2);         // PERMISSION_DEBIT
        r.Client.FireScriptAnswer(r.Part.UUID, r.Item.ItemID, 0x2);

        Assert.DoesNotContain(r.Engine.Events, e => e.StartsWith("experience_", StringComparison.Ordinal));
        Assert.False(r.Module.Permissions.ContainsKey(r.Client.AgentId));
        r.Answer(true);
        r.AssertGranted();
    }

    [Fact]
    public void AYesToTheOldExperienceIsNotOneToTheNew()
    {
        var r = new Rig();
        r.Ask();
        Assert.Equal(1, r.Api.llSetExperienceKey(new LSL_String(r.Other.ToString())).value);
        // The old dialog is still open, and its answer would look the same as one to a new dialog
        int asked = r.Client.ScriptQuestions.Count;
        r.Ask();
        Assert.Equal(asked, r.Client.ScriptQuestions.Count);
        r.AssertDenied(18);
        r.Engine.Events.Clear();

        r.Answer(true);
        Assert.Empty(r.Engine.Events);
        Assert.Equal(0, r.Item.PermsMask);
        Assert.False(r.Module.Permissions.ContainsKey(r.Client.AgentId));

        r.Ask();
        r.Answer(true);
        r.AssertGranted();
        Assert.Equal(new[] { r.Other }, r.Module.Permissions[r.Client.AgentId].Keys);
    }

    /// <summary>The script asked twice, so the viewer shows two dialogs for the old Experience.</summary>
    [Fact]
    public void EveryDialogForTheOldExperienceIsAnsweredBeforeTheNewOneIsAsked()
    {
        var r = new Rig();
        r.Ask();
        r.Ask();
        r.Answer(true);
        r.AssertGranted();
        r.Api.llSetExperienceKey(new LSL_String(r.Other.ToString()));
        r.Engine.Events.Clear();

        r.Ask();
        r.AssertDenied(18);
        r.Answer(true);   // the second old dialog
        Assert.False(r.Module.Permissions[r.Client.AgentId].ContainsKey(r.Other));
        Assert.Equal(0, r.Item.PermsMask);

        r.Ask();
        r.Answer(true);
        r.AssertGranted();
        Assert.True(r.Module.Permissions[r.Client.AgentId][r.Other]);
    }

    /// <summary>A no does not say which dialog it answers, so the Experience's may still be on the screen.</summary>
    [Fact]
    public void ANoToAnOrdinaryDialogDoesNotEndTheExperiences()
    {
        var r = new Rig();
        r.Ask();
        r.Api.llRequestPermissions(r.Client.AgentId.ToString(), 0x2);   // PERMISSION_DEBIT
        r.Answer(false);
        r.Api.llSetExperienceKey(new LSL_String(r.Other.ToString()));
        int asked = r.Client.ScriptQuestions.Count;
        r.Ask();
        Assert.Equal(asked, r.Client.ScriptQuestions.Count);

        r.Answer(true);   // the old Experience's
        Assert.False(r.Module.Permissions.ContainsKey(r.Client.AgentId));
        r.Ask();
        Assert.Equal(asked + 1, r.Client.ScriptQuestions.Count);
    }

    /// <summary>Each answer goes to the dialog it belongs to, whichever comes first.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void BothKindsOfDialogGetTheirOwnAnswer(bool experienceFirst)
    {
        const int debit = 0x2;
        var r = new Rig();
        r.Api.llRequestPermissions(r.Client.AgentId.ToString(), debit);
        r.Ask();
        r.Client.FireScriptAnswer(r.Part.UUID, UUID.Random(), debit);   // another script in the prim
        Assert.Empty(r.Engine.Events);

        string[] expected = { "run_time_permissions " + debit, "experience_permissions " + r.Client.AgentId };
        foreach (bool experience in new[] { experienceFirst, !experienceFirst })
        {
            r.Client.FireScriptAnswer(r.Part.UUID, r.Item.ItemID, experience ? Mask : debit);
            Assert.Equal(expected[experience ? 1 : 0], r.Engine.Events.Last());
            Assert.Equal(experience ? Mask : debit, r.Item.PermsMask);
        }
        Assert.Equal(2, r.Engine.Events.Count);
        Assert.True(r.Module.Permissions[r.Client.AgentId][r.Experience]);
    }

    /// <summary>Which dialog a no belonged to shows once the others are answered: none is waited for longer.</summary>
    [Theory]
    [InlineData(0x2)]
    [InlineData(0)]
    public void ANoIsPlacedByTheAnswersToTheOthers(int second)
    {
        var r = new Rig();
        r.Ask();
        r.Api.llRequestPermissions(r.Client.AgentId.ToString(), 0x2);   // PERMISSION_DEBIT
        r.Answer(false);
        r.Client.FireScriptAnswer(r.Part.UUID, r.Item.ItemID, second);
        Assert.Equal("run_time_permissions " + second, r.Engine.Events.Last());

        r.Api.llSetExperienceKey(new LSL_String(r.Other.ToString()));
        r.Ask();
        r.Answer(true);
        r.AssertGranted();
        Assert.Equal(new[] { r.Other }, r.Module.Permissions[r.Client.AgentId].Keys);
    }

    /// <summary>While an ordinary dialog is open another avatar's grant came: the no to the dialog takes nothing from it.</summary>
    [Fact]
    public void ANoTakesNothingFromAnotherAvatarsGrant()
    {
        var r = new Rig();
        TestClient second = r.AddAvatar();
        r.Api.llRequestPermissions(r.Client.AgentId.ToString(), 0x2);
        r.Ask(second);
        r.Answer(true, second);
        r.AssertGranted(second);

        r.Answer(false);

        Assert.Equal("run_time_permissions 0", r.Engine.Events.Last());
        Assert.Equal(second.AgentId, r.Item.PermsGranter);
        Assert.Equal(Mask, r.Item.PermsMask);
        r.Api.llRequestPermissions(r.Client.AgentId.ToString(), 0x2);
        r.Client.FireScriptAnswer(r.Part.UUID, r.Item.ItemID, 0x2);
        Assert.Equal(r.Client.AgentId, r.Item.PermsGranter);
        Assert.Equal(0x2, r.Item.PermsMask);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ANoToAnOrdinaryDialogLeavesTheExperiencesGrant(bool released)
    {
        var r = new Rig();
        r.Api.llRequestPermissions(r.Client.AgentId.ToString(), 0x2);
        r.Ask();
        r.Answer(true);
        if (released) r.Api.llReleaseControls();
        int granted = r.Item.PermsMask;
        Assert.Equal(released, granted != Mask);

        r.Answer(false);

        Assert.Equal("run_time_permissions 0", r.Engine.Events.Last());
        Assert.Equal(r.Client.AgentId, r.Item.PermsGranter);
        Assert.Equal(granted, r.Item.PermsMask);
    }

    /// <summary>One of the ordinary dialogs names exactly what an Experience gives.</summary>
    [Theory]
    [InlineData("ordinary", "experience", "debit")]
    [InlineData("ordinary", "debit", "experience")]
    [InlineData("debit", "ordinary", "experience")]
    public void EachOfThreeDialogsGetsItsOwnAnswer(params string[] order)
    {
        var r = new Rig();
        r.Ask();
        r.Api.llRequestPermissions(r.Client.AgentId.ToString(), Mask);
        r.Api.llRequestPermissions(r.Client.AgentId.ToString(), 0x2);   // PERMISSION_DEBIT
        foreach (string dialog in order)
        {
            r.Client.FireScriptAnswer(r.Part.UUID, r.Item.ItemID, dialog == "debit" ? 0x2 : Mask);
            Assert.Equal(dialog switch
            {
                "debit" => "run_time_permissions 2",
                "ordinary" => "run_time_permissions " + Mask,
                _ => "experience_permissions " + r.Client.AgentId,
            }, r.Engine.Events.Last());
        }
        Assert.Equal(3, r.Engine.Events.Count);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AStoppedScriptGetsNothing(bool beforeTheAnswer)
    {
        var r = new Rig();
        r.Ask();
        if (beforeTheAnswer) r.Engine.Stopped = true;
        else ((FakeConsentModule)r.Module).BeforeGrant = () => r.Engine.Stopped = true;
        r.Answer(true);

        Assert.Empty(r.Engine.Events);
        Assert.Equal(0, r.Item.PermsMask);
        Assert.Equal(!beforeTheAnswer, r.Module.Permissions.ContainsKey(r.Client.AgentId));
    }

    [Fact]
    public void AResetWhileTheYesIsTakenEndsTheRequest()
    {
        var r = new Rig();
        r.Ask();
        ((FakeConsentModule)r.Module).BeforeGrant = r.Api.ForgetPermissionRequests;
        r.Answer(true);
        Assert.Empty(r.Engine.Events);
        Assert.Equal(0, r.Item.PermsMask);
    }

    /// <summary>What the script asks after its reset does not bring the older requests back.</summary>
    [Fact]
    public void AnAnswerFromBeforeTheResetIsIgnoredWhenTheScriptAskedAgain()
    {
        var r = new Rig();
        TestClient second = r.AddAvatar();
        r.Ask();
        r.Api.llRequestPermissions(r.Client.AgentId.ToString(), 0x2);
        r.Api.ForgetPermissionRequests();
        r.Ask(second);
        r.Api.llRequestPermissions(second.AgentId.ToString(), 0x2);

        r.Answer(true);
        r.Client.FireScriptAnswer(r.Part.UUID, r.Item.ItemID, 0x2);
        Assert.Empty(r.Engine.Events);
        Assert.Equal(0, r.Item.PermsMask);
        Assert.False(r.Module.Permissions.ContainsKey(r.Client.AgentId));

        r.Answer(true, second);
        r.AssertGranted(second);
        r.Api.ForgetPermissionRequests();
        r.Api.llRequestPermissions(r.Client.AgentId.ToString(), 0x4);
        second.FireScriptAnswer(r.Part.UUID, r.Item.ItemID, 0x2);
        Assert.Single(r.Engine.Events);
    }

    [Fact]
    public void AnAnswerAfterAResetIsIgnored()
    {
        var r = new Rig();
        r.Ask();
        r.Api.llRequestPermissions(r.Client.AgentId.ToString(), 0x2);
        r.Api.ForgetPermissionRequests();

        r.Answer(true);
        r.Client.FireScriptAnswer(r.Part.UUID, r.Item.ItemID, 0x2);

        Assert.Empty(r.Engine.Events);
        Assert.Equal(0, r.Item.PermsMask);
        Assert.False(r.Module.Permissions.ContainsKey(r.Client.AgentId));
        r.Ask();
        r.Answer(true);
        r.AssertGranted();
    }

    private sealed class Asker : IExperienceDialogOwner
    {
        public void ExperienceDialogAnswered(IClientAPI client, UUID experience, bool accepted) { }
        public void OrdinaryDialogAnswered(IClientAPI client, int answer) { }
    }

    [Fact]
    public void ScriptsThatAskAtTheSameMomentListenToTheClientOnce()
    {
        var asker = new Asker();
        for (int round = 0; round < 200; round++)
        {
            int listeners = 0;
            var client = StubProxy.Create<IClientAPI>((method, _) =>
            {
                if (method.Name == "add_OnScriptAnswer") Interlocked.Increment(ref listeners);
                return (false, null);
            });
            using var together = new Barrier(4);
            Thread[] scripts = Enumerable.Range(0, 4).Select(_ => new Thread(() =>
            {
                together.SignalAndWait();
                ExperienceDialogs.NoteOrdinary(client, UUID.Random(), UUID.Random(), 0x2, asker);
            })).ToArray();
            foreach (Thread script in scripts) script.Start();
            foreach (Thread script in scripts) script.Join();
            Assert.Equal(1, listeners);
        }
    }

    /// <summary>The ordinary dialog names exactly what an Experience gives.</summary>
    [Fact]
    public void AYesToAnOrdinaryDialogIsNeverOneToTheExperience()
    {
        var r = new Rig();
        r.Ask();
        r.Api.llRequestPermissions(r.Client.AgentId.ToString(), Mask);
        r.Answer(true);
        Assert.False(r.Module.Permissions.ContainsKey(r.Client.AgentId));
        r.Answer(true);
        Assert.True(r.Module.Permissions[r.Client.AgentId][r.Experience]);
    }

    /// <summary>An older viewer leaves out the permissions it doesn't know, and then names just what an Experience gives.</summary>
    [Fact]
    public void AYesWithAPermissionLeftOutIsNotOneToTheExperience()
    {
        var r = new Rig();
        r.Ask();
        r.Api.llRequestPermissions(r.Client.AgentId.ToString(), Mask | 0x40000000);
        r.Answer(true);
        Assert.Equal("run_time_permissions " + Mask, r.Engine.Events.Last());
        Assert.False(r.Module.Permissions.ContainsKey(r.Client.AgentId));
    }

    /// <summary>The answer fits two ordinary dialogs, and must not use up the one whose answer looks like the Experience's.</summary>
    [Fact]
    public void AYesThatFitsTwoOrdinaryDialogsDoesNotMakeTheNextOneTheExperiences()
    {
        var r = new Rig();
        r.Ask();
        r.Api.llRequestPermissions(r.Client.AgentId.ToString(), Mask);
        r.Api.llRequestPermissions(r.Client.AgentId.ToString(), 0x4 | 0x40000000);
        r.Client.FireScriptAnswer(r.Part.UUID, r.Item.ItemID, 0x4);
        Assert.Equal(new[] { "run_time_permissions 4" }, r.Engine.Events);
        r.Answer(true);
        Assert.Equal("run_time_permissions " + Mask, r.Engine.Events.Last());
        Assert.False(r.Module.Permissions.ContainsKey(r.Client.AgentId));

        r.Answer(true);
        r.AssertGranted();
        r.Api.llSetExperienceKey(new LSL_String(r.Other.ToString()));
        r.Ask();
        r.Answer(true);   // none of the old dialogs is waited for any longer
        r.AssertGranted();
        Assert.True(r.Module.Permissions[r.Client.AgentId][r.Other]);
    }

    /// <summary>What the avatar said yes to can't be given any more: what the script has from another avatar stays.</summary>
    [Theory]
    [InlineData("withdrawn")]
    [InlineData("next region")]
    public void AGrantThatFailsLeavesAnotherAvatars(string what)
    {
        var r = new Rig();
        TestClient second = r.AddAvatar();
        const int controls = 0x4;   // PERMISSION_TAKE_CONTROLS
        r.Ask();
        r.Api.llRequestPermissions(second.AgentId.ToString(), controls);
        second.FireScriptAnswer(r.Part.UUID, r.Item.ItemID, controls);
        r.Api.llTakeControls(1, 1, 0);
        ((FakeConsentModule)r.Module).BeforeGrant = () =>
        {
            if (what == "withdrawn") r.Scene.RegionInfo.EstateSettings.AllowedExperiences = Array.Empty<UUID>();
            else r.Scene.GetScenePresence(r.Client.AgentId).IsChildAgent = true;
        };

        r.Answer(true);

        Assert.StartsWith("experience_permissions_denied " + r.Client.AgentId, r.Engine.Events.Last(), StringComparison.Ordinal);
        Assert.Equal(second.AgentId, r.Item.PermsGranter);
        Assert.Equal(controls, r.Item.PermsMask);
        Assert.True(r.Scene.GetScenePresence(second.AgentId).HasScriptControls(r.Item.ItemID));
    }

    /// <summary>The script holds one avatar's controls when the answer of another, or a no of its own, ends that grant.</summary>
    [Theory]
    [InlineData("another's yes")]
    [InlineData("another's yes to the experience")]
    [InlineData("its own no")]
    public void TheControlsGoWithTheGrantTheyCameWith(string answer)
    {
        var r = new Rig();
        TestClient second = r.AddAvatar();
        const int controls = 0x4;   // PERMISSION_TAKE_CONTROLS
        r.Api.llRequestPermissions(r.Client.AgentId.ToString(), controls);
        r.Api.llRequestPermissions(second.AgentId.ToString(), controls);
        r.Client.FireScriptAnswer(r.Part.UUID, r.Item.ItemID, controls);
        r.Api.llTakeControls(1, 1, 0);
        ScenePresence first = r.Scene.GetScenePresence(r.Client.AgentId);
        Assert.True(first.HasScriptControls(r.Item.ItemID));

        switch (answer)
        {
            case "another's yes": second.FireScriptAnswer(r.Part.UUID, r.Item.ItemID, controls); break;
            case "its own no":
                r.Api.llRequestPermissions(r.Client.AgentId.ToString(), controls);
                r.Client.FireScriptAnswer(r.Part.UUID, r.Item.ItemID, 0);
                break;
            default: r.Ask(second); r.Answer(true, second); break;
        }

        Assert.False(first.HasScriptControls(r.Item.ItemID));
    }

    /// <summary>A call finds that the avatar allows the Experience no more, before anything else ended the grant.</summary>
    [Fact]
    public void AGrantThatACallFindsWithdrawnGivesTheControlsBack()
    {
        var r = new Rig();
        r.Ask();
        r.Answer(true);
        r.Api.llTakeControls(1, 1, 0);
        ScenePresence presence = r.Scene.GetScenePresence(r.Client.AgentId);
        Assert.True(presence.HasScriptControls(r.Item.ItemID));
        Assert.Equal(Mask, (int)r.Api.llGetPermissions());

        r.Module.Permissions.Clear();

        Assert.Equal(0, (int)r.Api.llGetPermissions());
        Assert.False(presence.HasScriptControls(r.Item.ItemID));
        Assert.Equal(UUID.Zero, r.Item.PermsGranter);
    }

    /// <summary>The no is being taken when the other avatar's yes to the Experience comes in between.</summary>
    [Fact]
    public void ANoTakesNothingFromAGrantOfTheSameMoment()
    {
        var r = new Rig();
        TestClient second = r.AddAvatar();
        r.Api.llRequestPermissions(r.Client.AgentId.ToString(), 0x2);
        r.Ask(second);
        Assert.Equal(r.Client.AgentId, r.Item.PermsGranter);
        object grants = typeof(LSL_Api).GetField("m_experienceLock", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(r.Api)!;
        var no = new Thread(() => r.Answer(false));
        lock (grants)
        {
            no.Start();
            Assert.True(SpinWait.SpinUntil(() => (no.ThreadState & ThreadState.WaitSleepJoin) != 0, 10000));
            r.Answer(true, second);
            r.AssertGranted(second);
        }
        Assert.True(no.Join(10000));

        Assert.Equal("run_time_permissions 0", r.Engine.Events.Last());
        Assert.Equal(second.AgentId, r.Item.PermsGranter);
        Assert.Equal(Mask, r.Item.PermsMask);
    }

    /// <summary>A grant that needs no answer does not come between the look at the old one and its end.</summary>
    [Fact]
    public void AGrantWithNoDialogWaitsForAnAnswerThatIsBeingTaken()
    {
        var r = new Rig();
        object grants = typeof(LSL_Api).GetField("m_experienceLock", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(r.Api)!;
        r.Scene.StoreExtraSetting("auto_grant_all_perms", "true");
        var ask = new Thread(() => r.Api.llRequestPermissions(r.Client.AgentId.ToString(), 0x2));
        lock (grants)
        {
            ask.Start();
            Assert.False(ask.Join(500));
            Assert.Equal(UUID.Zero, r.Item.PermsGranter);
        }
        Assert.True(ask.Join(10000));
        Assert.Equal(r.Client.AgentId, r.Item.PermsGranter);
    }

    /// <summary>The request ended when the script was put into another Experience, also when it is back in the first one.</summary>
    [Fact]
    public void AnAnswerFromBeforeAnotherExperienceIsIgnored()
    {
        var r = new Rig();
        r.Ask();
        r.Api.llRequestPermissions(r.Client.AgentId.ToString(), 0x2);
        r.Api.llSetExperienceKey(new LSL_String(r.Other.ToString()));
        r.Api.llSetExperienceKey(new LSL_String(r.Experience.ToString()));
        r.Answer(true);
        Assert.Empty(r.Engine.Events);
        Assert.False(r.Module.Permissions.ContainsKey(r.Client.AgentId));

        r.Client.FireScriptAnswer(r.Part.UUID, r.Item.ItemID, 0x2);   // that request goes on
        Assert.Equal("run_time_permissions 2", r.Engine.Events.Last());
        r.Ask();
        r.Answer(true);
        r.AssertGranted();
    }

    /// <summary>
    /// The script was saved again while its dialog was open: the item keeps its id, a new instance runs. The old request
    /// is lost, and its dialog still can't be taken for one of another Experience.
    /// </summary>
    [Fact]
    public void ADialogOutlivesTheInstanceThatAsked()
    {
        var r = new Rig();
        r.Ask();
        var next = new LSL_Api();
        next.Initialize(r.Engine, r.Part, r.Item);
        r.Engine.Running = next;
        next.llSetExperienceKey(new LSL_String(r.Other.ToString()));
        next.llRequestExperiencePermissions(r.Client.AgentId.ToString(), "");
        r.AssertDenied(18);
        r.Engine.Events.Clear();

        r.Answer(true);
        Assert.Empty(r.Engine.Events);
        Assert.False(r.Module.Permissions.ContainsKey(r.Client.AgentId));

        next.llRequestExperiencePermissions(r.Client.AgentId.ToString(), "");
        r.Answer(true);
        r.AssertGranted();
        Assert.Single(r.Engine.Events);
        Assert.Equal(new[] { r.Other }, r.Module.Permissions[r.Client.AgentId].Keys);
    }

    /// <summary>The script was saved again and has not asked yet: the answer to the old request is not one to the new instance.</summary>
    [Fact]
    public void AnAnswerToAnInstanceThatIsGoneIsIgnored()
    {
        var r = new Rig();
        r.Ask();
        var next = new LSL_Api();
        next.Initialize(r.Engine, r.Part, r.Item);
        r.Engine.Running = next;

        r.Answer(true);
        Assert.Empty(r.Engine.Events);
        Assert.Equal(0, r.Item.PermsMask);
        Assert.False(r.Module.Permissions.ContainsKey(r.Client.AgentId));
    }

    [Fact]
    public void ANoEndsOnlyTheGrantOfTheAvatarThatSaidIt()
    {
        var r = new Rig();
        TestClient second = r.AddAvatar();
        r.Ask();
        r.Ask();
        r.Ask(second);
        r.Answer(true, second);
        r.Answer(false);
        Assert.Equal("experience_permissions_denied " + r.Client.AgentId + " 4", r.Engine.Events.Last());
        Assert.Equal(second.AgentId, r.Item.PermsGranter);
        Assert.Equal(Mask, r.Item.PermsMask);

        r.Answer(true);
        r.AssertGranted();
        r.Ask(second);
        r.Module.Permissions.Remove(r.Client.AgentId);
        r.Ask();
        r.Engine.Events.Clear();
        r.Item.PermsGranter = r.Client.AgentId;
        r.Answer(false);
        r.AssertDenied(4);
    }

    [Fact]
    public void AnExperienceSetWhileTheYesIsTakenGetsNoGrant()
    {
        var r = new Rig();
        r.Ask();
        ((FakeConsentModule)r.Module).BeforeGrant = () => r.Api.llSetExperienceKey(new LSL_String(r.Other.ToString()));
        r.Answer(true);

        Assert.Empty(r.Engine.Events);
        Assert.Equal(0, r.Item.PermsMask);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(0x4)]            // PERMISSION_TAKE_CONTROLS: llReleaseControls
    [InlineData(0x4 | 0x800)]    // and PERMISSION_CONTROL_CAMERA: the avatar stood up
    public void LlSetExperienceKeyEndsTheOldExperiencesGrantAndIsSaved(int released)
    {
        var r = new Rig();
        r.Ask();
        r.Answer(true);
        r.Api.llTakeControls(1, 1, 0);
        ScenePresence presence = r.Scene.GetScenePresence(r.Client.AgentId);
        Assert.True(presence.HasScriptControls(r.Item.ItemID));
        r.Part.ParentGroup.HasGroupChanged = false;
        r.Part.Inventory.ForceInventoryPersistence(false);

        Assert.Equal(1, r.Api.llSetExperienceKey(new LSL_String(r.Experience.ToString())).value);   // the one it is in
        r.AssertGranted();
        Assert.False(r.Part.ParentGroup.HasGroupChanged);

        r.Part.ParentGroup.RemoveScriptsPermissions(presence, released);
        r.Item.PermsMask &= ~released;   // that looks at running scripts only, and there is none here
        if (released != 0) presence.UnRegisterControlEventsToScript(r.Part.LocalId, r.Item.ItemID);
        Assert.Equal(1, r.Api.llSetExperienceKey(new LSL_String(r.Other.ToString())).value);
        Assert.Equal(r.Other, r.Item.ExperienceID);
        Assert.Equal(UUID.Zero, r.Item.PermsGranter);
        Assert.Equal(0, r.Item.PermsMask);
        Assert.False(presence.HasScriptControls(r.Item.ItemID));
        Assert.True(r.Part.ParentGroup.HasGroupChanged);
    }

    [Fact]
    public void LlSetExperienceKeyLeavesAnOrdinaryGrant()
    {
        var r = new Rig();
        r.Item.PermsGranter = r.Client.AgentId;
        r.Item.PermsMask = 0x14;   // PERMISSION_TAKE_CONTROLS | PERMISSION_TRIGGER_ANIMATION
        r.Api.llSetExperienceKey(new LSL_String(r.Other.ToString()));
        Assert.Equal(r.Client.AgentId, r.Item.PermsGranter);
        Assert.Equal(0x14, r.Item.PermsMask);
    }

    [Fact]
    public void ClearingAnExperienceLeavesTheAvatarsOwnBlock()
    {
        var agent = new LSL_String(UUID.Random().ToString());
        var plain = new Rig(consent: false);
        plain.Module.Permissions[new UUID(agent.m_string)] = new Dictionary<UUID, bool> { [plain.Experience] = false, [plain.Other] = true };
        plain.Api.llClearExperience(agent, new LSL_String(plain.Experience.ToString()));
        Assert.Empty(plain.Module.Forgotten);
        plain.Api.llClearExperiencePermissions(agent);
        Assert.Equal(new[] { (new UUID(agent.m_string), plain.Other) }, plain.Module.Forgotten);

        // ExperienceModule looks and forgets in one step. A blocked one is given to it too: it ends what the avatar gave
        // before it blocked the Experience on another simulator.
        var r = new Rig();
        UUID id = new(agent.m_string), region = r.Scene.RegionInfo.RegionID, foreign = UUID.Random();
        var cleared = ((FakeConsentModule)r.Module).Cleared;
        r.Api.llClearExperience(agent, new LSL_String(r.Experience.ToString()));
        Assert.Equal(new[] { (region, id, r.Experience) }, cleared);
        cleared.Clear();
        r.Module.Permissions[id] = new Dictionary<UUID, bool> { [r.Experience] = false, [r.Other] = true, [foreign] = true };
        r.Api.llClearExperiencePermissions(agent);
        Assert.Equal(new[] { (region, id, r.Experience), (region, id, r.Other) }, cleared);
        Assert.Empty(r.Module.Forgotten);
    }

    [Fact]
    public void PermissionsThatCannotBeReadAreNone()
    {
        var r = new Rig(consent: false);
        r.Module.FailReads = true;
        var agent = new LSL_String(r.Client.AgentId.ToString());
        Assert.Equal(0, r.Api.llGetExperienceList(agent).Length);
        r.Api.llClearExperiencePermissions(agent);
        r.Api.llClearExperience(agent, new LSL_String(r.Experience.ToString()));
        Assert.Empty(r.Module.Forgotten);
    }

    /// <summary>What an Experience puts on comes off where it can't run: the attachment has to say which one it was.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AnAttachmentIsTheExperiencesWhenTheGrantIs(bool experience)
    {
        var r = new Rig();
        r.Part.OwnerID = r.Client.AgentId;
        if (experience)
        {
            r.Ask();
            r.Answer(true);
            r.AssertGranted();
        }
        else
            (r.Item.PermsGranter, r.Item.PermsMask) = (r.Client.AgentId, 0x20 /* PERMISSION_ATTACH */);
        var module = DispatchProxy.Create<IAttachmentsModule, Attached>();
        r.Scene.AttachmentsModule = module;

        r.Api.llAttachToAvatar(1);

        Assert.Equal(experience ? r.Experience : UUID.Zero, Assert.Single(((Attached)(object)module).Experiences));
    }

    public class Attached : DispatchProxy
    {
        public readonly List<UUID> Experiences = new();

        protected override object Invoke(MethodInfo method, object[] args)
        {
            if (method.Name != nameof(IAttachmentsModule.AttachObject))
                throw new NotSupportedException(method.Name);
            Experiences.Add((UUID)args[6]);
            return true;
        }
    }

    /// <summary>The avatar is on the parcel at x 10, the script on the one at x 200.</summary>
    [Theory]
    [InlineData("", true, 1, 1)]
    [InlineData("avatar", true, 0, -7 /* ENV_NO_EXPERIENCE_LAND */)]
    [InlineData("script", true, 0, -7)]
    [InlineData("", false, 0, -2 /* ENV_NO_EXPERIENCE_PERMISSION */)]
    public void TheExperienceNeedsTheLandOfTheAvatarAndOfTheScript(string blocks, bool allowed, int inExperience, int environment)
    {
        var r = new Rig();
        var sent = DispatchProxy.Create<IEventQueue, SentEnvironments>();
        r.Scene.RegisterModuleInterface(sent);
        r.Api.Initialize(r.Engine, r.Part, r.Item);
        UUID avatar = r.Client.AgentId;
        r.Module.Permissions[avatar] = new Dictionary<UUID, bool> { [r.Experience] = allowed };
        r.Part.ParentGroup.AbsolutePosition = new Vector3(200, 10, 30);
        r.Scene.GetScenePresence(avatar).AbsolutePosition = new Vector3(10, 10, 30);
        var land = DispatchProxy.Create<ILandChannel, TwoParcels>();
        foreach (string who in new[] { "avatar", "script" })
        {
            var parcel = new LandObject(UUID.Zero, false, r.Scene);
            if (blocks == who)
                parcel.LandData.BlockedExperiences = new[] { r.Experience };
            ((TwoParcels)(object)land).Parcels.Add(parcel);
        }
        r.Scene.LandChannel = land;
        var agent = new LSL_String(avatar.ToString());

        Assert.Equal(inExperience, r.Api.llAgentInExperience(avatar.ToString()).value);
        Assert.Equal(environment, r.Api.llReplaceAgentEnvironment(agent, 0f, new LSL_String("")).value);
        Assert.Equal(environment, r.Api.llSetAgentEnvironment(agent, 0f, new LSL_List()).value);
        Assert.Equal(environment == 1 ? 2 : 0, ((SentEnvironments)(object)sent).Count);
    }

    /// <summary>The object with the script is moved onto land that blocks the Experience. The avatar stays where it was.</summary>
    [Theory]
    [InlineData("llSetAgentRot")]
    [InlineData("llGetAgentRot")]
    [InlineData("llGetCameraFOV")]
    [InlineData("llGetCameraAspect")]
    [InlineData("llWorldPosToHUD")]
    [InlineData("llOpenFloater")]
    [InlineData("osLocalTeleportAgent")]
    [InlineData("DropAttachment")]
    [InlineData("DropAttachmentAt")]
    public void APermissionEndsWhenItIsUsedWhereTheExperienceMayNotRun(string function)
    {
        var r = new Rig();
        r.Ask();
        r.Answer(true);
        r.AssertGranted();
        ScenePresence avatar = r.Scene.GetScenePresence(r.Client.AgentId);
        avatar.AbsolutePosition = new Vector3(10, 10, 30);
        Quaternion facing = avatar.Rotation;
        r.Part.ParentGroup.AbsolutePosition = new Vector3(200, 10, 30);
        var land = DispatchProxy.Create<ILandChannel, TwoParcels>();
        ((TwoParcels)(object)land).Parcels.Add(new LandObject(UUID.Zero, false, r.Scene));
        var blocked = new LandObject(UUID.Zero, false, r.Scene);
        blocked.LandData.BlockedExperiences = new[] { r.Experience };
        ((TwoParcels)(object)land).Parcels.Add(blocked);
        r.Scene.LandChannel = land;
        var turned = new LSL_Types.Quaternion(0, 0, 1, 0);

        object api = r.Api;
        if (!function.StartsWith("ll"))
        {
            var ossl = new OSSL_Api();
            ossl.Initialize(r.Engine, r.Part, r.Item);
            api = ossl;
        }
        MethodInfo method = api.GetType().GetMethod(function, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
        method.Invoke(api, Array.ConvertAll(method.GetParameters(), x => x.ParameterType == typeof(LSL_Types.Quaternion) ? turned
            : x.ParameterType == typeof(LSL_String) ? new LSL_String(avatar.UUID.ToString())
            : x.ParameterType == typeof(LSL_Types.Vector3) ? new LSL_Types.Vector3(50, 50, 30)
            : x.ParameterType == typeof(LSL_List) ? new LSL_List()
            : x.ParameterType == typeof(bool) ? true : Activator.CreateInstance(x.ParameterType)));

        Assert.Equal(UUID.Zero, r.Item.PermsGranter);
        Assert.Equal(0, r.Item.PermsMask);
        Assert.Equal(facing, avatar.Rotation);
        Assert.Equal(new Vector3(10, 10, 30), avatar.AbsolutePosition);
    }

    /// <summary>The Experience's permission ends, and another avatar allows the script to teleport it, during one call.</summary>
    [Fact]
    public void AnotherAvatarsPermissionDoesNotTeleportThisOne()
    {
        var r = new Rig();
        r.Ask();
        r.Answer(true);
        TestClient other = r.AddAvatar();
        ScenePresence avatar = r.Scene.GetScenePresence(r.Client.AgentId);
        Vector3 before = avatar.AbsolutePosition;
        r.Scene.RegionInfo.EstateSettings.BlockedExperiences = new[] { r.Experience };
        r.Module.DuringCheck = () =>
        {
            r.Item.PermsGranter = other.AgentId;
            r.Item.PermsMask = 0x1000;   // PERMISSION_TELEPORT
        };
        var ossl = new OSSL_Api();
        ossl.Initialize(r.Engine, r.Part, r.Item);

        ossl.osLocalTeleportAgent(new LSL_String(avatar.UUID.ToString()), new LSL_Types.Vector3(50, 50, 30), new LSL_Types.Vector3(),
            new LSL_Types.Vector3(1, 0, 0), 0);

        Assert.Equal(other.AgentId, r.Item.PermsGranter);
        Assert.Equal(before, avatar.AbsolutePosition);
    }

    public class TwoParcels : DispatchProxy
    {
        public readonly List<ILandObject> Parcels = new();

        protected override object Invoke(MethodInfo method, object[] args)
            => method.Name == nameof(ILandChannel.GetLandObject) && args[0] is Vector3 position
                ? Parcels[position.X < 128 ? 0 : 1] : throw new NotSupportedException(method.Name);
    }

    public class SentEnvironments : DispatchProxy
    {
        public int Count;

        protected override object Invoke(MethodInfo method, object[] args)
        {
            if (method.Name == nameof(IEventQueue.SendEnvironmentUpdate))
                Count++;
            return method.ReturnType.IsValueType && method.ReturnType != typeof(void) ? Activator.CreateInstance(method.ReturnType) : null;
        }
    }

    private static LSL_Api MakeApi()
    {
        Scene scene = new SceneHelpers().SetupScene();
        SceneObjectPart part = SceneHelpers.AddSceneObject(scene).RootPart;
        var api = new LSL_Api();
        api.Initialize(new StubEngine(scene), part, new TaskInventoryItem { ItemID = UUID.Random() });
        return api;
    }

    private static (LSL_Api api, FakeExperienceModule module, UUID owner) MakeApiWithModule()
        => MakeApiWithModule(UUID.Random());

    private static (LSL_Api api, FakeExperienceModule module, UUID owner) MakeApiWithModule(UUID scriptExperience)
    {
        Scene scene = new SceneHelpers().SetupScene();
        SceneObjectPart part = SceneHelpers.AddSceneObject(scene).RootPart;
        var module = new FakeExperienceModule();
        scene.RegisterModuleInterface<IExperienceModule>(module);
        var api = new LSL_Api();
        api.Initialize(new StubEngine(scene), part,
            new TaskInventoryItem { ItemID = UUID.Random(), ExperienceID = scriptExperience });
        return (api, module, part.OwnerID);
    }

    [Fact]
    public void llSetExperienceKey_NoExperienceModule_ReturnsZero()
    {
        LSL_Api api = MakeApi();

        Assert.Equal(0, api.llSetExperienceKey(new LSL_String(UUID.Random().ToString())).value);
    }

    [Fact]
    public void llGetExperienceList_NoExperienceModule_ReturnsEmptyList()
    {
        LSL_Api api = MakeApi();

        Assert.Equal(0, api.llGetExperienceList(new LSL_String(UUID.Random().ToString())).Length);
    }

    [Fact]
    public void llClearExperience_NoExperienceModule_DoesNotThrow()
    {
        LSL_Api api = MakeApi();

        api.llClearExperience(new LSL_String(UUID.Random().ToString()), new LSL_String(UUID.Random().ToString()));
        api.llClearExperiencePermissions(new LSL_String(UUID.Random().ToString()));
    }

    [Fact]
    public void llClearExperiencePermissions_ClearsOnlyAdministeredRows()
    {
        (LSL_Api api, FakeExperienceModule module, UUID owner) = MakeApiWithModule();
        UUID agent = UUID.Random(), mine = UUID.Random(), theirs = UUID.Random();
        // mine is allowed, theirs is blocked: clearing walks every permission row, not the owned list.
        module.Permissions[agent] = new Dictionary<UUID, bool> { [mine] = true, [theirs] = false };
        module.Admins.Add((owner, mine));

        api.llClearExperiencePermissions(new LSL_String(agent.ToString()));

        Assert.Equal(new[] { (agent, mine) }, module.Forgotten);
    }

    [Fact]
    public void llGetExperienceList_OfAnotherAvatarHasTheKeysTheOwnerAdministers()
    {
        (LSL_Api api, FakeExperienceModule module, UUID owner) = MakeApiWithModule();
        UUID agent = UUID.Random(), mine = UUID.Random(), blocked = UUID.Random();
        module.Admins.Add((owner, mine));
        module.Admins.Add((owner, blocked));
        module.Permissions[agent] = new Dictionary<UUID, bool> { [mine] = true, [blocked] = false, [UUID.Random()] = true };

        LSL_List list = api.llGetExperienceList(new LSL_String(agent.ToString()));

        Assert.Equal(new[] { mine.ToString() }, list.Data.Select(o => o.ToString()));
        Assert.IsType<LSL_String>(list.Data[0]);
    }

    [Fact]
    public void llGetExperienceList_OfTheOwnerHasEveryKeyItAllowed()
    {
        (LSL_Api api, FakeExperienceModule module, UUID owner) = MakeApiWithModule();
        UUID x = UUID.Random(), y = UUID.Random();
        module.Permissions[owner] = new Dictionary<UUID, bool> { [x] = true, [y] = true, [UUID.Random()] = false };

        LSL_List list = api.llGetExperienceList(new LSL_String(owner.ToString()));

        Assert.Equal(new[] { x.ToString(), y.ToString() }, list.Data.Select(o => o.ToString()));
    }
}
