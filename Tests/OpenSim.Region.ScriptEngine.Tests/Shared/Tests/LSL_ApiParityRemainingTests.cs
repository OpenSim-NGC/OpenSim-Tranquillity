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
using OpenSim.Region.ScriptEngine.Shared.ScriptBase;
using OpenSim.Region.ScriptEngine.Yengine.Tests;
using OpenSim.Tests.Common;

using LSL_Integer = OpenSim.Region.ScriptEngine.Shared.LSL_Types.LSLInteger;
using LSL_List = OpenSim.Region.ScriptEngine.Shared.LSL_Types.list;
using LSL_String = OpenSim.Region.ScriptEngine.Shared.LSL_Types.LSLString;
using LSL_Vector = OpenSim.Region.ScriptEngine.Shared.LSL_Types.Vector3;

namespace OpenSim.Region.ScriptEngine.Shared.Tests;

/// <summary>
/// Game-control reads report the "no data" case when no viewer sends
/// game-controller state, and llGetRegionLightDir falls back to the
/// default light direction without an environment module.
/// </summary>
public class LSL_ApiParityRemainingTests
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
    public void llGetGameControlMode_NoViewerData_ReturnsNoDataDefaults()
    {
        LSL_Api api = MakeApi();

        Assert.Equal(-1, api.llGetGameControlMode(new LSL_String(UUID.Random().ToString())).value);
        Assert.Equal(0, api.llGetGameControlModeAxes(new LSL_String(UUID.Random().ToString())).Length);
        Assert.Equal(0, api.llGetGameControlModeButtons(new LSL_String(UUID.Random().ToString())).value);
    }

    [Fact]
    public void llGetRegionLightDir_NoEnvironmentModule_ReturnsDefaultDirection()
    {
        LSL_Api api = MakeApi();

        LSL_Vector dir = api.llGetRegionLightDir();

        Assert.Equal(0.0, dir.x, 6);
        Assert.Equal(0.7071068, dir.y, 6);
        Assert.Equal(0.7071068, dir.z, 6);
    }

    /// <summary>The names and values of LL's lsl_definitions</summary>
    private static readonly Dictionary<string, int> s_constants = new()
    {
        { "PERMISSION_GAME_CONTROL", 0x100000 },
        { "GAME_CONTROL_MODE_AVATAR", 0 },
        { "GAME_CONTROL_MODE_MOUSELOOK", 1 },
        { "GAME_CONTROL_MODE_FLYCAM", 2 },
        { "GAME_CONTROL_MODE_CAPTIVE", 3 },
        { "GAME_CONTROL_MODE_CURSOR", 4 },
        { "GAME_CONTROL_AXIS_LEFTX", 0 },
        { "GAME_CONTROL_AXIS_STRAFE", 0 },
        { "GAME_CONTROL_AXIS_TRUCK", 0 },
        { "GAME_CONTROL_AXIS_ADVANCE", 1 },
        { "GAME_CONTROL_AXIS_DOLLY", 1 },
        { "GAME_CONTROL_AXIS_LEFTY", 1 },
        { "GAME_CONTROL_AXIS_PAN", 2 },
        { "GAME_CONTROL_AXIS_RIGHTX", 2 },
        { "GAME_CONTROL_AXIS_TURN", 2 },
        { "GAME_CONTROL_AXIS_LOOK", 3 },
        { "GAME_CONTROL_AXIS_RIGHTY", 3 },
        { "GAME_CONTROL_AXIS_TILT", 3 },
        { "GAME_CONTROL_AXIS_BOOM", 4 },
        { "GAME_CONTROL_AXIS_LEFT_TRIGGER", 4 },
        { "GAME_CONTROL_AXIS_RISE", 4 },
        { "GAME_CONTROL_AXIS_TRIGGERLEFT", 4 },
        { "GAME_CONTROL_AXIS_RIGHT_TRIGGER", 5 },
        { "GAME_CONTROL_AXIS_ROLL", 5 },
        { "GAME_CONTROL_AXIS_TRIGGERRIGHT", 5 },
        { "GAME_CONTROL_AXIS_ZOOM", 6 },
        { "GAME_CONTROL_BUTTON_A", 0x1 },
        { "GAME_CONTROL_BUTTON_JUMP", 0x1 },
        { "GAME_CONTROL_BUTTON_SOUTH", 0x1 },
        { "GAME_CONTROL_BUTTON_ZOOM_OUT", 0x1 },
        { "GAME_CONTROL_BUTTON_B", 0x2 },
        { "GAME_CONTROL_BUTTON_CROUCH", 0x2 },
        { "GAME_CONTROL_BUTTON_EAST", 0x2 },
        { "GAME_CONTROL_BUTTON_PAN_RIGHT", 0x2 },
        { "GAME_CONTROL_BUTTON_PAN_LEFT", 0x4 },
        { "GAME_CONTROL_BUTTON_SIT", 0x4 },
        { "GAME_CONTROL_BUTTON_WEST", 0x4 },
        { "GAME_CONTROL_BUTTON_X", 0x4 },
        { "GAME_CONTROL_BUTTON_NORTH", 0x8 },
        { "GAME_CONTROL_BUTTON_Y", 0x8 },
        { "GAME_CONTROL_BUTTON_ZOOM_IN", 0x8 },
        { "GAME_CONTROL_BUTTON_BACK", 0x10 },
        { "GAME_CONTROL_BUTTON_SELECT", 0x10 },
        { "GAME_CONTROL_BUTTON_TOGGLE_ALT_ZOOM", 0x10 },
        { "GAME_CONTROL_BUTTON_TOGGLE_CURSOR", 0x10 },
        { "GAME_CONTROL_BUTTON_GUIDE", 0x20 },
        { "GAME_CONTROL_BUTTON_HOME", 0x20 },
        { "GAME_CONTROL_BUTTON_TOGGLE_SPEAK", 0x20 },
        { "GAME_CONTROL_BUTTON_START", 0x40 },
        { "GAME_CONTROL_BUTTON_TOGGLE_FOLLOW", 0x40 },
        { "GAME_CONTROL_BUTTON_TOGGLE_MOUSELOOK", 0x40 },
        { "GAME_CONTROL_BUTTON_LEFTSTICK", 0x80 },
        { "GAME_CONTROL_BUTTON_RESET", 0x80 },
        { "GAME_CONTROL_BUTTON_RIGHTSTICK", 0x100 },
        { "GAME_CONTROL_BUTTON_TOGGLE_FLYCAM", 0x100 },
        { "GAME_CONTROL_BUTTON_CURSOR_BUTTON_LEFT", 0x200 },
        { "GAME_CONTROL_BUTTON_LEFTSHOULDER", 0x200 },
        { "GAME_CONTROL_BUTTON_ROLL_CCW", 0x200 },
        { "GAME_CONTROL_BUTTON_CURSOR_BUTTON_RIGHT", 0x400 },
        { "GAME_CONTROL_BUTTON_RIGHTSHOULDER", 0x400 },
        { "GAME_CONTROL_BUTTON_ROLL_CW", 0x400 },
        { "GAME_CONTROL_BUTTON_ADVANCE_FORWARD", 0x800 },
        { "GAME_CONTROL_BUTTON_DOLLY_FORWARD", 0x800 },
        { "GAME_CONTROL_BUTTON_DPAD_UP", 0x800 },
        { "GAME_CONTROL_BUTTON_ADVANCE_BACK", 0x1000 },
        { "GAME_CONTROL_BUTTON_DOLLY_BACK", 0x1000 },
        { "GAME_CONTROL_BUTTON_DPAD_DOWN", 0x1000 },
        { "GAME_CONTROL_BUTTON_DPAD_LEFT", 0x2000 },
        { "GAME_CONTROL_BUTTON_STRAFE_LEFT", 0x2000 },
        { "GAME_CONTROL_BUTTON_TRUCK_LEFT", 0x2000 },
        { "GAME_CONTROL_BUTTON_DPAD_RIGHT", 0x4000 },
        { "GAME_CONTROL_BUTTON_STRAFE_RIGHT", 0x4000 },
        { "GAME_CONTROL_BUTTON_TRUCK_RIGHT", 0x4000 },
        { "GAME_CONTROL_BUTTON_MISC1", 0x8000 },
        { "GAME_CONTROL_BUTTON_PADDLE1", 0x10000 },
        { "GAME_CONTROL_BUTTON_PADDLE2", 0x20000 },
        { "GAME_CONTROL_BUTTON_PADDLE3", 0x40000 },
        { "GAME_CONTROL_BUTTON_PADDLE4", 0x80000 },
        { "GAME_CONTROL_BUTTON_TOUCHPAD", 0x100000 },
    };

    [Fact]
    public void Constants_HaveSecondLifesValues()
    {
        foreach ((string name, int value) in s_constants)
        {
            FieldInfo field = typeof(ScriptBaseClass).GetField(name);
            Assert.True(field is not null, name + " is missing");
            Assert.True(value.Equals(field.GetValue(null)), name + " is " + field.GetValue(null));
        }
    }

    [Fact]
    public void Constants_CanBeUsedInAScript()
    {
        Assert.Empty(YEngineCompiler.CompileUseOf(s_constants.Keys));
    }

    // An experience's store: UpdateKeyValue, GetKeys and DeleteKey answer as the service does
    public class StoreStub : DispatchProxy
    {
        public readonly SortedDictionary<string, string> Values = [];
        public bool Refuses;
        public bool CannotList;
        public bool CannotBeReached;

        protected override object Invoke(MethodInfo method, object[] args)
        {
            if (CannotBeReached)
                throw new InvalidOperationException("Experience service request failed");
            switch (method.Name)
            {
                case nameof(IExperienceModule.CreateKeyValue):
                    return Values.TryAdd((string)args[1], (string)args[2]) ? "success" : "exists";
                case nameof(IExperienceModule.GetKeyValue):
                    return Values.GetValueOrDefault((string)args[1]);
                case nameof(IExperienceModule.UpdateKeyValue):
                    if (!Values.TryGetValue((string)args[1], out string old))
                        return "missing";
                    if ((bool)args[3] && old != (string)args[4])
                        return "mismatch";
                    Values[(string)args[1]] = (string)args[2];
                    return "success";
                case nameof(IExperienceModule.GetKeys):
                    return CannotList ? [] : Values.Keys.Skip((int)args[1]).Take((int)args[2]).ToArray();
                case nameof(IExperienceModule.GetKeyCount):
                    return Values.Count;
                case nameof(IExperienceModule.DeleteKey):
                    return Refuses ? "failed" : Values.Remove((string)args[1]) ? "success" : "missing";
            }
            Type type = method.ReturnType;
            return type.IsValueType && type != typeof(void) ? Activator.CreateInstance(type) : null;
        }
    }

    private static LSL_Api MakeApi(out StoreStub store, out SceneObjectPart part)
    {
        Scene scene = new SceneHelpers().SetupScene();
        IExperienceModule module = DispatchProxy.Create<IExperienceModule, StoreStub>();
        store = (StoreStub)(object)module;
        scene.RegisterModuleInterface(module);
        UUID experience = UUID.Random();
        scene.RegionInfo.EstateSettings.AddKeyExperience(experience);
        part = SceneHelpers.AddSceneObject(scene).RootPart;
        var api = new LSL_Api();
        api.Initialize(new StubEngine(scene), part, new TaskInventoryItem { ItemID = UUID.Random(), ExperienceID = experience });
        return api;
    }

    [Theory]
    [InlineData("stale", "0,15", "current")]        // XP_ERROR_RETRY_UPDATE
    [InlineData("current", "1,new", "new")]
    [InlineData("", "1,new", "new")]
    public void llUpdateKeyValueSL_WritesOnlyOverTheValueItIsGiven(string check, string answer, string stored)
    {
        LSL_Api api = MakeApi(out StoreStub store, out _);
        store.Values["k"] = "current";

        Assert.Equal(answer, (string)api.llUpdateKeyValueSL("k", "new", check));
        Assert.Equal(stored, store.Values["k"]);
    }

    [Fact]
    public void KeyValueSL_AnswersWhatTheStoreDid()
    {
        LSL_Api api = MakeApi(out _, out _);

        Assert.Equal("0,14", (string)api.llReadKeyValueSL("k"));     // XP_ERROR_KEY_NOT_FOUND
        Assert.Equal("1,v", (string)api.llCreateKeyValueSL("k", "v"));
        Assert.Equal("0,13", (string)api.llCreateKeyValueSL("k", "v"));     // XP_ERROR_STORAGE_EXCEPTION
        Assert.Equal("1,v", (string)api.llReadKeyValueSL("k"));
    }

    [Fact]
    public void KeyValueSL_AStoreThatCannotBeReached_IsAStorageErrorAndNoScriptError()
    {
        LSL_Api api = MakeApi(out StoreStub store, out _);
        store.CannotBeReached = true;

        Assert.Equal("0,13", (string)api.llCreateKeyValueSL("k", "v"));
        Assert.Equal("0,13", (string)api.llReadKeyValueSL("k"));
        Assert.Equal("0,13", (string)api.llUpdateKeyValueSL("k", "v", ""));
        Assert.Equal(-1, api.llClearKeyValue().value);
    }

    [Fact]
    public void llClearKeyValue_ClearsEveryKey_OrSaysItDidNot()
    {
        LSL_Api api = MakeApi(out StoreStub store, out _);
        for (int i = 0; i < 10001; i++)
            store.Values["key" + i] = "";

        store.Refuses = true;
        Assert.Equal(-1, api.llClearKeyValue().value);
        store.Refuses = false;
        store.CannotList = true;
        Assert.Equal(-1, api.llClearKeyValue().value);
        store.CannotList = false;
        Assert.Equal(0, api.llClearKeyValue().value);
        Assert.Empty(store.Values);
    }

    [Theory]
    [InlineData(0, true)]
    [InlineData(ScriptBaseClass.ALL_SIDES, true)]
    [InlineData(1, false)]
    [InlineData(256, false)]
    [InlineData(-256, false)]
    public void MaterialOverrides_AreReadOnlyFromAFaceThePrimHas(int face, bool found)
    {
        LSL_Api api = MakeApi(out _, out SceneObjectPart part);
        part.Shape.RenderMaterials = new Primitive.RenderMaterials
        {
            overrides = [new Primitive.RenderMaterials.RenderMaterialOverrideEntry { te_index = 0, data = "{'rf':r0.5}" }]
        };

        Assert.Equal(found, ((string)api.llGetMaterialOverride(face, new LSL_List())).Length > 0);
        Assert.Equal(found, api.llGetLinkGLTFOverrides(ScriptBaseClass.LINK_THIS, face).Length > 0);
    }
}
