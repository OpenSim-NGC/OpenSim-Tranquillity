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
using OpenSim.Region.CoreModules.Avatar.Attachments;
using OpenSim.Region.CoreModules.Avatar.AvatarFactory;
using OpenSim.Region.CoreModules.Framework.InventoryAccess;
using OpenSim.Region.CoreModules.Framework.UserManagement;
using OpenSim.Region.Framework.Interfaces;
using OpenSim.Region.Framework.Scenes;
using OpenSim.Region.OptionalModules.World.NPC;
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
/// llGetClosestNavPoint gives back the requested point: there is no navmesh,
/// and a character walks straight to any point of the region.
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
        public Vector3 Position;
        public Vector3? SentTo;
        public List<Vector3> Path;
        public Dictionary<int, object> Options;
        public readonly List<UUID> Bots = [];
        public Action WhileCreating;
        public bool Stopped;
        public float Speed;

        protected override object Invoke(MethodInfo method, object[] args)
        {
            switch (method.Name)
            {
                case nameof(IBotManager.CreateBot):
                    args[^1] = string.Empty;
                    Action other = WhileCreating;
                    WhileCreating = null;
                    other?.Invoke();
                    Bots.Add(UUID.Random());
                    return Bots[^1];
                case nameof(IBotManager.SetBotSpeed):
                    Speed = (float)args[1];
                    return null;
                case nameof(IBotManager.StopMovement):
                    Stopped = true;
                    return null;
                case nameof(IBotManager.RemoveBot):
                    Bots.Remove((UUID)args[0]);
                    return null;
                case nameof(IBotManager.GetBotPosition):
                    return Position;
                case nameof(IBotManager.SetBotNavigationPoints):
                    Path = (List<Vector3>)args[1];
                    SentTo = Path[0];
                    Options = (Dictionary<int, object>)args[3];
                    return null;
            }
            Type type = method.ReturnType;
            return type.IsValueType && type != typeof(void) ? Activator.CreateInstance(type) : null;
        }
    }

    // A character at the position, made by a prim at 128, 128 in a region of 512 x 512 m
    private static LSL_Api MakeCharacter(Vector3 position, out BotManagerStub bots) => MakeCharacter(position, out bots, out _);

    private static LSL_Api MakeCharacter(Vector3 position, out BotManagerStub bots, out SceneObjectPart part)
    {
        Scene scene = new SceneHelpers().SetupScene("large", UUID.Random(), 1000, 1000, 512, 512, new IniConfigSource());
        IBotManager manager = DispatchProxy.Create<IBotManager, BotManagerStub>();
        bots = (BotManagerStub)(object)manager;
        bots.Position = position;
        scene.RegisterModuleInterface(manager);

        part = SceneHelpers.AddSceneObject(scene).RootPart;
        part.ParentGroup.AbsolutePosition = new Vector3(128, 128, 25);
        var api = new LSL_Api();
        api.Initialize(new StubEngine(scene), part, new TaskInventoryItem { ItemID = UUID.Random() });
        api.llCreateCharacter(new LSL_List());
        return api;
    }

    [Fact]
    public void llFleeFrom_RunsUntilItIsThatFarFromThePoint()
    {
        LSL_Api api = MakeCharacter(new Vector3(200, 100, 25), out BotManagerStub bots);

        api.llFleeFrom(new LSL_Vector(190, 100, 25), 20.0, new LSL_List());

        Assert.Equal(new Vector3(210, 100, 25), bots.SentTo);
    }

    [Fact]
    public void llFleeFrom_FarEnoughAlready_Stays()
    {
        LSL_Api api = MakeCharacter(new Vector3(200, 100, 25), out BotManagerStub bots);

        api.llFleeFrom(new LSL_Vector(170, 100, 25), 20.0, new LSL_List());

        Assert.Null(bots.SentTo);
        Assert.True(bots.Stopped);      // it may have been on its way there
    }

    [Theory]
    [InlineData(400, 390, 410)]     // past 256 m, where a larger region goes on
    [InlineData(505, 495, 510)]     // the region's own edge
    [InlineData(5, 15, 1)]
    [InlineData(200, 200, 220)]     // no direction is away from it: any will do
    public void llFleeFrom_StaysInTheRegion_WhateverItsSize(float at, float from, float expected)
    {
        LSL_Api api = MakeCharacter(new Vector3(at, 100, 25), out BotManagerStub bots);

        api.llFleeFrom(new LSL_Vector(from, 100, 25), 20.0, new LSL_List());

        Assert.Equal(new Vector3(expected, 100, 25), bots.SentTo);
    }

    [Fact]
    public void llPatrolPoints_GoesRound_AndNeedsTwoPoints()
    {
        LSL_Api api = MakeCharacter(new Vector3(200, 100, 25), out BotManagerStub bots);

        api.llPatrolPoints(new LSL_List(new LSL_Vector(10, 10, 25)), new LSL_List());
        Assert.Null(bots.Path);

        api.llPatrolPoints(new LSL_List(new LSL_Vector(10, 10, 25), new LSL_Vector(20, 10, 25)), new LSL_List());
        Assert.Equal([new Vector3(10, 10, 25), new Vector3(20, 10, 25)], bots.Path);
        Assert.Equal(1, bots.Options[0]);
    }

    [Theory]
    [InlineData(400, 1)]
    [InlineData(-0.5, 0)]
    [InlineData(512, 0)]
    public void llGetClosestNavPoint_OutsideTheRegion_IsNone(double x, int points)
    {
        LSL_Api api = MakeCharacter(new Vector3(200, 100, 25), out _);

        Assert.Equal(points, api.llGetClosestNavPoint(new LSL_Vector(x, 10, 25), new LSL_List()).Length);
    }

    [Fact]
    public void ACharacter_GoesWithItsPrim()
    {
        LSL_Api api = MakeCharacter(new Vector3(200, 100, 25), out BotManagerStub bots, out SceneObjectPart part);
        Assert.Single(bots.Bots);

        part.ParentGroup.Scene.DeleteSceneObject(part.ParentGroup, false);

        Assert.Empty(bots.Bots);
    }

    [Fact]
    public void APrimDeletedWhileItsCharacterIsMade_LeavesNone()
    {
        LSL_Api api = MakeCharacter(new Vector3(200, 100, 25), out BotManagerStub bots, out SceneObjectPart part);

        bots.WhileCreating = () => part.ParentGroup.Scene.DeleteSceneObject(part.ParentGroup, false);
        api.llCreateCharacter(new LSL_List());

        Assert.Empty(bots.Bots);
    }

    [Theory]
    [InlineData("x")]
    [InlineData("99999999999")]
    public void AnOptionThatIsNoNumber_IsPassedOver(string option)
    {
        LSL_Api api = MakeCharacter(new Vector3(200, 100, 25), out BotManagerStub bots);

        api.llCreateCharacter(new LSL_List(new LSL_Types.LSLString(option), new LSL_Types.LSLInteger(1)));

        Assert.Single(bots.Bots);
    }

    [Fact]
    public void ASpeedThatIsNoNumber_LeavesTheSpeed()
    {
        LSL_Api api = MakeCharacter(new Vector3(200, 100, 25), out BotManagerStub bots);
        LSL_Types.LSLInteger desiredSpeed = ScriptBaseClass.CHARACTER_DESIRED_SPEED;

        api.llCreateCharacter(new LSL_List(desiredSpeed, new LSL_Types.LSLFloat(2.5), desiredSpeed, new LSL_Types.LSLString("x")));

        Assert.Equal(2.5f, bots.Speed);
    }

    [Fact]
    public void TwoScriptsMakingACharacterAtOnce_LeaveOne()
    {
        LSL_Api api = MakeCharacter(new Vector3(200, 100, 25), out BotManagerStub bots);

        bots.WhileCreating = () => api.llCreateCharacter(new LSL_List());
        api.llCreateCharacter(new LSL_List());
        Assert.Single(bots.Bots);

        api.llDeleteCharacter();
        Assert.Empty(bots.Bots);
    }

    [Fact]
    public void ACharacter_IsMadeInTheScriptsRegion_WhereverItsOwnerIs()
    {
        IConfigSource config = new IniConfigSource();
        config.AddConfig("NPC").Set("Enabled", "true");
        config.AddConfig("Modules").Set("InventoryAccessModule", "BasicInventoryAccessModule");
        var helpers = new SceneHelpers();
        Scene other = helpers.SetupScene("other", UUID.Random(), 1000, 1000, config);
        Scene scene = helpers.SetupScene("home", UUID.Random(), 1001, 1000, config);
        var bots = new BotManager();
        SceneHelpers.SetupSceneModules([other, scene], config, new AvatarFactoryModule(), new UserManagementModule(),
            new AttachmentsModule(), new NPCModule(), new BasicInventoryAccessModule(), bots);
        try
        {
            SceneObjectPart part = SceneHelpers.AddSceneObject(scene, "maker", UUID.Random()).RootPart;
            var api = new LSL_Api();
            api.Initialize(new StubEngine(scene), part, new TaskInventoryItem { ItemID = UUID.Random() });

            api.llCreateCharacter(new LSL_List());

            Assert.NotNull(scene.GetScenePresence(Assert.Single(bots.GetAllBots())));

            // The prim is sold: its scripts still have their character
            part.ParentGroup.SetOwner(UUID.Random(), UUID.Zero);
            api.llDeleteCharacter();
            Assert.Empty(bots.GetAllBots());
        }
        finally { bots.Close(); }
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
