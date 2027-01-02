/* Copyright (c) 2026 KanikaBreed
 *
 * This Source Code Form is subject to the terms of the Mozilla Public
 * License, v. 2.0. If a copy of the MPL was not distributed with this
 * file, You can obtain one at https://mozilla.org/MPL/2.0/.
 */

using System.Reflection;
using OpenMetaverse;
using OpenSim.Region.Framework.Interfaces;
using OpenSim.Region.Framework.Scenes;
using Xunit;

namespace InWorldz.Phlox.Tests;

/// <summary>
/// The pathfinding character functions called from a script. What each does is ScriptCharacters, tested with the shared
/// script API; this is that Phlox uses it, and hands it the values of its own lists.
/// </summary>
public class CharacterTests
{
    // Stands in for the bot module: the characters there are, and what the last one was told
    public class Bots : DispatchProxy
    {
        public Scene MadeIn;
        public UUID Owner = UUID.Random();
        public readonly List<UUID> All = [];
        public readonly List<float> Speeds = [];
        public List<Vector3> Path;
        public Dictionary<int, object> Options;
        public UUID AskedAs;
        public int Stops;

        protected override object Invoke(MethodInfo method, object[] args)
        {
            switch (method.Name)
            {
                case nameof(IBotManager.CreateBot):
                    MadeIn = args[0] as Scene;
                    args[^1] = string.Empty;
                    All.Add(UUID.Random());
                    return All[^1];
                case nameof(IBotManager.GetBotOwner):
                    return Owner;
                case nameof(IBotManager.GetBotPosition):
                    return new Vector3(200, 100, 25);
                case nameof(IBotManager.RemoveBot):
                    AskedAs = (UUID)args[1];
                    All.Remove((UUID)args[0]);
                    return null;
                case nameof(IBotManager.SetBotSpeed):
                    Speeds.Add((float)args[1]);
                    return true;
                case nameof(IBotManager.StopMovement):
                    Stops++;
                    AskedAs = (UUID)args[1];
                    return null;
                case nameof(IBotManager.SetBotNavigationPoints):
                    Path = (List<Vector3>)args[1];
                    Options = (Dictionary<int, object>)args[3];
                    return null;
            }
            Type type = method.ReturnType;
            return type.IsValueType && type != typeof(void) ? Activator.CreateInstance(type) : null;
        }
    }

    // Runs the statements in a prim at 128, 128
    private static void Run(string statements, Action<SchedulerHarness, Bots> check)
    {
        using var h = new SchedulerHarness();
        IBotManager manager = DispatchProxy.Create<IBotManager, Bots>();
        h.Scene.RegisterModuleInterface(manager);
        h.Prim.ParentGroup.UpdateGroupPosition(new Vector3(128, 128, 25));
        h.RezScript("default { state_entry() { " + statements + " llSay(0, \"done\"); } }");
        Assert.True(h.PumpUntil(() => h.Said.Contains("done"), TestWait.Default), string.Join(" | ", h.Said));
        check(h, (Bots)(object)manager);
    }

    [Fact]
    public void ACharacter_IsMadeInTheScriptsRegion_AndGoesWithItsPrim() =>
        Run("llCreateCharacter([]);", (h, bots) =>
        {
            Assert.Single(bots.All);
            Assert.Same(h.Scene, bots.MadeIn);

            h.Scene.DeleteSceneObject(h.Prim.ParentGroup, false);

            Assert.Empty(bots.All);
            Assert.Equal(bots.Owner, bots.AskedAs);     // whoever owns the prim by now
        });

    [Fact]
    public void ACharacterOfASoldPrim_IsRemovedAsItsMaker() =>
        Run("llCreateCharacter([]); llDeleteCharacter();", (_, bots) =>
        {
            Assert.Empty(bots.All);
            Assert.Equal(bots.Owner, bots.AskedAs);
        });

    // An integer speed, or an option that is no integer, stopped the script
    [Fact]
    public void Options_OfAnyType_AreRead() =>
        Run("""llCreateCharacter(["x", 1, CHARACTER_DESIRED_SPEED, 3]); llUpdateCharacter([CHARACTER_DESIRED_SPEED, 2.5, CHARACTER_DESIRED_SPEED, "x"]);""",
            (_, bots) => Assert.Equal([3f, 2.5f], bots.Speeds));

    [Fact]
    public void llFleeFrom_RunsUntilTheCharacterIsThatFarFromThePoint() =>
        Run("llCreateCharacter([]); llFleeFrom(<190.0, 100.0, 25.0>, 20.0, []);",
            (_, bots) => Assert.Equal([new Vector3(210, 100, 25)], bots.Path));

    [Fact]
    public void llPatrolPoints_GoesRound_AndNeedsTwoPoints()
    {
        Run("llCreateCharacter([]); llPatrolPoints([<10.0, 10.0, 25.0>, <20.0, 10.0, 25.0>], []);", (_, bots) =>
        {
            Assert.Equal([new Vector3(10, 10, 25), new Vector3(20, 10, 25)], bots.Path);
            Assert.Equal(1, bots.Options[0]);
        });
        Run("llCreateCharacter([]); llPatrolPoints([<10.0, 10.0, 25.0>], []);", (h, bots) =>
        {
            Assert.Null(bots.Path);
            Assert.Contains(h.Said, s => s.Contains("llPatrolPoints: needs at least two points"));
        });
    }

    [Fact]
    public void llExecCharacterCmd_StopsForBothStops() =>
        Run("llCreateCharacter([]); llExecCharacterCmd(CHARACTER_CMD_STOP, []); llExecCharacterCmd(CHARACTER_CMD_SMOOTH_STOP, []); llExecCharacterCmd(CHARACTER_CMD_JUMP, [1.0]);",
            (_, bots) =>
            {
                Assert.Equal(2, bots.Stops);
                Assert.Equal(bots.Owner, bots.AskedAs);     // whoever owns the prim by now
            });

    [Fact]
    public void llGetClosestNavPoint_OutsideTheRegion_IsNone() =>
        Run("""llSay(0, llList2CSV(llGetClosestNavPoint(<10.0, 20.0, 30.0>, []))); llSay(0, "outside " + (string)llGetListLength(llGetClosestNavPoint(<300.0, 20.0, 30.0>, [])));""",
            (h, _) =>
            {
                Assert.Contains(h.Said, s => s.StartsWith("<10.0", StringComparison.Ordinal));
                Assert.Contains("outside 0", h.Said);
            });
}
