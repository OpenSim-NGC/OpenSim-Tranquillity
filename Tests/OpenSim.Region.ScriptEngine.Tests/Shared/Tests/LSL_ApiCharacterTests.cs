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
using OpenSim.Region.ScriptEngine.Yengine;
using OpenSim.Region.ScriptEngine.Yengine.Tests;
using OpenSim.Tests.Common;

using LSL_List = OpenSim.Region.ScriptEngine.Shared.LSL_Types.list;
using LSL_Vector = OpenSim.Region.ScriptEngine.Shared.LSL_Types.Vector3;

namespace OpenSim.Region.ScriptEngine.Shared.Tests;

/// <summary>
/// Character functions degrade to no-ops without a bot manager, and
/// llGetClosestNavPoint echoes the requested point when there is no
/// navmesh, as Phlox reports it.
/// </summary>
public class LSL_ApiCharacterTests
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
    public void llGetClosestNavPoint_NoNavmesh_ReturnsRequestedPoint()
    {
        LSL_Api api = MakeApi();

        LSL_List result = api.llGetClosestNavPoint(new LSL_Vector(10, 20, 30), new LSL_List());

        Assert.Single(result.Data);
        LSL_Vector point = (LSL_Vector)result.Data[0];
        Assert.Equal(10.0, point.x);
        Assert.Equal(20.0, point.y);
        Assert.Equal(30.0, point.z);
    }

    [Fact]
    public void CharacterFunctions_NoBotManager_AreNoOps()
    {
        LSL_Api api = MakeApi();

        api.llCreateCharacter(new LSL_List());
        api.llNavigateTo(new LSL_Vector(1, 2, 3), new LSL_List());
        api.llDeleteCharacter();
    }

    /// <summary>The names and values of LL's lsl_definitions</summary>
    private static readonly Dictionary<string, int> s_constants = new()
    {
        { "PU_SLOWDOWN_DISTANCE_REACHED", 0x00 },
        { "PU_GOAL_REACHED", 0x01 },
        { "PU_FAILURE_INVALID_START", 0x02 },
        { "PU_FAILURE_INVALID_GOAL", 0x03 },
        { "PU_FAILURE_UNREACHABLE", 0x04 },
        { "PU_FAILURE_TARGET_GONE", 0x05 },
        { "PU_FAILURE_NO_VALID_DESTINATION", 0x06 },
        { "PU_EVADE_HIDDEN", 0x07 },
        { "PU_EVADE_SPOTTED", 0x08 },
        { "PU_FAILURE_NO_NAVMESH", 0x09 },
        { "PU_FAILURE_DYNAMIC_PATHFINDING_DISABLED", 10 },
        { "PU_FAILURE_PARCEL_UNREACHABLE", 11 },
        { "PU_FAILURE_OTHER", 1000000 },
        { "PURSUIT_OFFSET", 1 },
        { "PURSUIT_FUZZ_FACTOR", 3 },
        { "PURSUIT_INTERCEPT", 4 },
        { "PURSUIT_GOAL_TOLERANCE", 5 },
        { "PATROL_PAUSE_AT_WAYPOINTS", 0 },
        { "WANDER_PAUSE_AT_WAYPOINTS", 0 },
        { "FORCE_DIRECT_PATH", 1 },
        { "REQUIRE_LINE_OF_SIGHT", 2 },
        { "VERTICAL", 0 },
        { "HORIZONTAL", 1 },
        { "TRAVERSAL_TYPE_SLOW", 0 },
        { "TRAVERSAL_TYPE_FAST", 1 },
        { "TRAVERSAL_TYPE_NONE", 2 },
        { "TRAVERSAL_TYPE", 7 },
        { "GCNP_RADIUS", 0 },
        { "GCNP_STATIC", 1 },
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

    // Stands in for the bot module: one character, and where it was last sent
    public class BotManagerStub : DispatchProxy
    {
        public static readonly UUID Bot = UUID.Random();
        public Vector3 Position;
        public Vector3 SentTo;

        protected override object Invoke(MethodInfo method, object[] args)
        {
            switch (method.Name)
            {
                case nameof(IBotManager.CreateBot):
                    args[^1] = string.Empty;
                    return Bot;
                case nameof(IBotManager.GetBotPosition):
                    return Position;
                case nameof(IBotManager.SetBotNavigationPoints):
                    SentTo = ((List<Vector3>)args[1]).Single();
                    return null;
            }
            Type type = method.ReturnType;
            return type.IsValueType && type != typeof(void) ? Activator.CreateInstance(type) : null;
        }
    }

    // A character at the position, made by a prim at 128, 128 in a region of 512 x 512 m
    private static LSL_Api MakeCharacter(Vector3 position, out BotManagerStub bots)
    {
        Scene scene = new SceneHelpers().SetupScene("large", UUID.Random(), 1000, 1000, 512, 512, new IniConfigSource());
        IBotManager manager = DispatchProxy.Create<IBotManager, BotManagerStub>();
        bots = (BotManagerStub)(object)manager;
        bots.Position = position;
        scene.RegisterModuleInterface(manager);

        SceneObjectPart part = SceneHelpers.AddSceneObject(scene).RootPart;
        part.ParentGroup.AbsolutePosition = new Vector3(128, 128, 25);
        var api = new LSL_Api();
        api.Initialize(new StubEngine(scene), part, new TaskInventoryItem { ItemID = UUID.Random() });
        api.llCreateCharacter(new LSL_List());
        return api;
    }

    [Fact]
    public void llFleeFrom_RunsFromWhereTheCharacterIs_NotFromTheScriptedPrim()
    {
        LSL_Api api = MakeCharacter(new Vector3(200, 100, 25), out BotManagerStub bots);

        api.llFleeFrom(new LSL_Vector(190, 100, 25), 20.0, new LSL_List());

        Assert.Equal(new Vector3(220, 100, 25), bots.SentTo);
    }

    [Theory]
    [InlineData(400, 390, 420)]     // past 256 m, where a larger region goes on
    [InlineData(505, 495, 510)]     // the region's own edge
    [InlineData(5, 15, 1)]
    public void llFleeFrom_StaysInTheRegion_WhateverItsSize(float at, float from, float expected)
    {
        LSL_Api api = MakeCharacter(new Vector3(at, 100, 25), out BotManagerStub bots);

        api.llFleeFrom(new LSL_Vector(from, 100, 25), 20.0, new LSL_List());

        Assert.Equal(new Vector3(expected, 100, 25), bots.SentTo);
    }

    // The bot module posts path_update with a plain array for its list. That stopped the script with an
    // InvalidCastException, as an event's arguments go through here.
    [Fact]
    public void AnEventsPlainArray_BecomesAList()
    {
        Assert.Equal(0, TypeCast.ObjectToList(new object[0]).Length);

        LSL_List list = new("a");
        Assert.Same(list, TypeCast.ObjectToList(list));
    }
}
