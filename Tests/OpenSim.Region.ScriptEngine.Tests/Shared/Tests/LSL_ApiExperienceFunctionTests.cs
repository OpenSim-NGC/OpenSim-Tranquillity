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

    private static LSL_Api MakeApi()
    {
        Scene scene = new SceneHelpers().SetupScene();
        SceneObjectPart part = SceneHelpers.AddSceneObject(scene).RootPart;
        var api = new LSL_Api();
        api.Initialize(new StubEngine(scene), part, new TaskInventoryItem { ItemID = UUID.Random() });
        return api;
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
}
