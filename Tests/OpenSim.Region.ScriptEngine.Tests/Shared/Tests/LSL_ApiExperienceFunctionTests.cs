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
        public IConfigSource ConfigSource => new IniConfigSource();
        public string ScriptEngineName => "Stub";
        public string ScriptEnginePath => "";
        public string ScriptClassName => typeof(LSL_Api).AssemblyQualifiedName;
        public string ScriptBaseClassName => typeof(LSL_Api).AssemblyQualifiedName;
        public string[] ScriptReferencedAssemblies => null;
        public ParameterInfo[] ScriptBaseClassParameters => null;
        public IScriptWorkItem QueueEventHandler(object parms) => null;
        public void CancelScriptEvent(UUID itemID, string eventName) { }
        public bool PostScriptEvent(UUID itemID, EventParams parms) => false;
        public bool PostObjectEvent(uint localID, EventParams parms) => false;
        public bool PostObjectLinksetDataEvent(uint localID, int action, ReadOnlySpan<char> name, ReadOnlySpan<char> value) => false;
        public DetectParams GetDetectParams(UUID item, int number) => null;
        public void SetMinEventDelay(UUID itemID, double delay) { }
        public int GetStartParameter(UUID itemID) => 0;
        public void SetScriptState(UUID itemID, bool state, bool self) { }
        public bool GetScriptState(UUID itemID) => true;
        public void SetState(UUID itemID, string newState) { }
        public void ApiResetScript(UUID itemID) { }
        public void ResetScript(UUID itemID) { }
        public IScriptApi GetApi(UUID itemID, string name) => null;
        public void SleepScript(UUID itemID, int delay) { }
    }

    private sealed class FakeExperienceModule : IExperienceModule
    {
        public readonly HashSet<(UUID, UUID)> Admins = new();
        public readonly List<(UUID, UUID)> Forgotten = new();
        public readonly Dictionary<UUID, Dictionary<UUID, bool>> Permissions = new();
        public readonly Dictionary<UUID, ExperienceInfo> Infos = new();

        public ExperiencePermission GetExperiencePermission(UUID avatar_id, UUID experience_id) => ExperiencePermission.None;
        public bool SetExperiencePermission(UUID avatar_id, UUID experience_id, ExperiencePermission perm) => true;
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
            => Permissions.TryGetValue(agent_id, out Dictionary<UUID, bool> rows) ? rows : new Dictionary<UUID, bool>();
        public UUID[] GetAdminExperiences(UUID agent_id) => Array.Empty<UUID>();
        public UUID[] GetConributorExperiences(UUID agent_id) => Array.Empty<UUID>();
        public ExperienceInfo GetExperienceInfo(UUID experience_id, bool fetch = false) => null;
        public ExperienceInfo[] GetExperienceInfos(UUID[] experience_ids, bool fetch = false)
            => Array.ConvertAll(experience_ids, id => Infos.TryGetValue(id, out ExperienceInfo info) ? info : null);
        public ExperienceInfo[] FindExperiencesByName(string query) => Array.Empty<ExperienceInfo>();
        public UUID[] GetGroupExperiences(UUID group_id) => Array.Empty<UUID>();
        public ExperienceInfo UpdateExperienceInfo(ExperienceInfo info) => info;
        public bool IsExperienceAdmin(UUID agent_id, UUID experience_id) => Admins.Contains((agent_id, experience_id));
        public bool IsExperienceContributor(UUID agent_id, UUID experience_id) => false;
        public UUID[] GetEstateAllowedExperiences() => Array.Empty<UUID>();
        public UUID[] GetEstateKeyExperiences() => Array.Empty<UUID>();
        public UUID[] GetEstateBlockedExperiences() => Array.Empty<UUID>();
        public bool IsExperienceEnabled(UUID experience_id) => true;
        public string GetKeyValue(UUID experience, string key) => null;
        public string CreateKeyValue(UUID experience, string key, string value) => "success";
        public string UpdateKeyValue(UUID experience, string key, string val, bool check, string original) => "success";
        public string DeleteKey(UUID experience, string key) => "success";
        public int GetKeyCount(UUID experience) => 0;
        public string[] GetKeys(UUID experience, int start, int count) => Array.Empty<string>();
        public int GetSize(UUID experience) => 0;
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
    public void llGetExperienceList_ReturnsAllowedRowsAsKeyNamePairs()
    {
        (LSL_Api api, FakeExperienceModule module, UUID owner) = MakeApiWithModule();
        // A third party sees only experiences its owner administers: x only.
        UUID agent = UUID.Random(), x = UUID.Random(), y = UUID.Random(), blocked = UUID.Random();
        module.Admins.Add((owner, x));
        module.Permissions[agent] = new Dictionary<UUID, bool>
        {
            [x] = true, [y] = true, [blocked] = false, [UUID.Random()] = true
        };
        module.Infos[x] = new ExperienceInfo { public_id = x, name = "First" };
        module.Infos[y] = new ExperienceInfo { public_id = y, name = "Second" };
        module.Infos[blocked] = new ExperienceInfo { public_id = blocked, name = "Blocked" };

        LSL_List list = api.llGetExperienceList(new LSL_String(agent.ToString()));

        Assert.Equal(2, list.Length);
        Assert.Equal(x.ToString(), list[0].ToString());
        Assert.Equal("First", list[1].ToString());
    }

    [Fact]
    public void llGetExperienceList_SelfQueryReturnsAllAllowedExperiences()
    {
        (LSL_Api api, FakeExperienceModule module, UUID owner) = MakeApiWithModule();
        UUID x = UUID.Random(), y = UUID.Random();
        module.Permissions[owner] = new Dictionary<UUID, bool> { [x] = true, [y] = true };
        module.Infos[x] = new ExperienceInfo { public_id = x, name = "First" };
        module.Infos[y] = new ExperienceInfo { public_id = y, name = "Second" };

        LSL_List list = api.llGetExperienceList(new LSL_String(owner.ToString()));

        Assert.Equal(4, list.Length);
        Assert.Equal(x.ToString(), list[0].ToString());
        Assert.Equal(y.ToString(), list[2].ToString());
    }
}
