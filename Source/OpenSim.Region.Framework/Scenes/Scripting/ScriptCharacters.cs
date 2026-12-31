/*
 * Copyright (c) Contributors, http://opensimulator.org/
 * See CONTRIBUTORS.TXT for a full list of copyright holders.
 *
 * Redistribution and use in source and binary forms, with or without
 * modification, are permitted provided that the following conditions are met:
 *     * Redistributions of source code must retain the above copyright
 *       notice, this list of conditions and the following disclaimer.
 *     * Redistributions in binary form must reproduce the above copyright
 *       notice, this list of conditions and the following disclaimer in the
 *       documentation and/or other materials provided with the distribution.
 *     * Neither the name of the OpenSimulator Project nor the
 *       names of its contributors may be used to endorse or promote products
 *       derived from this software without specific prior written permission.
 *
 * THIS SOFTWARE IS PROVIDED BY THE DEVELOPERS ``AS IS'' AND ANY
 * EXPRESS OR IMPLIED WARRANTIES, INCLUDING, BUT NOT LIMITED TO, THE IMPLIED
 * WARRANTIES OF MERCHANTABILITY AND FITNESS FOR A PARTICULAR PURPOSE ARE
 * DISCLAIMED. IN NO EVENT SHALL THE CONTRIBUTORS BE LIABLE FOR ANY
 * DIRECT, INDIRECT, INCIDENTAL, SPECIAL, EXEMPLARY, OR CONSEQUENTIAL DAMAGES
 * (INCLUDING, BUT NOT LIMITED TO, PROCUREMENT OF SUBSTITUTE GOODS OR SERVICES;
 * LOSS OF USE, DATA, OR PROFITS; OR BUSINESS INTERRUPTION) HOWEVER CAUSED AND
 * ON ANY THEORY OF LIABILITY, WHETHER IN CONTRACT, STRICT LIABILITY, OR TORT
 * (INCLUDING NEGLIGENCE OR OTHERWISE) ARISING IN ANY WAY OUT OF THE USE OF THIS
 * SOFTWARE, EVEN IF ADVISED OF THE POSSIBILITY OF SUCH DAMAGE.
 */


using System.Runtime.CompilerServices;
using OpenMetaverse;
using OpenSim.Framework;
using OpenSim.Region.Framework.Interfaces;

namespace OpenSim.Region.Framework.Scenes.Scripting;

/// <summary>
/// The pathfinding character functions (https://wiki.secondlife.com/wiki/Category:LSL_Pathfinding) for every script
/// engine. A prim has at most one character, a bot of IBotManager. Without a bot manager nothing happens.
///
/// There is no navmesh: a character walks straight to where it is sent.
/// </summary>
public static class ScriptCharacters
{
    // The characters of each region, by the local id of their prim
    private static readonly ConditionalWeakTable<Scene, Dictionary<uint, UUID>> s_scenes = new();

    // The bot stays its maker's when the prim is sold, so it is asked for what it does as that owner: it is the
    // prim's scripts that direct it.
    private static bool TryGet(SceneObjectPart host, out IBotManager manager, out UUID botID, out UUID owner)
    {
        Scene scene = host.ParentGroup.Scene;
        manager = scene.RequestModuleInterface<IBotManager>();
        botID = owner = UUID.Zero;
        if (manager is null || !s_scenes.TryGetValue(scene, out Dictionary<uint, UUID> characters))
            return false;
        lock (characters)
        {
            if (!characters.TryGetValue(host.LocalId, out botID))
                return false;
        }
        owner = manager.GetBotOwner(botID);
        return true;
    }

    private static Dictionary<uint, UUID> CharactersOf(Scene scene)
    {
        lock (s_scenes)
        {
            if (!s_scenes.TryGetValue(scene, out Dictionary<uint, UUID> characters))
            {
                characters = [];
                s_scenes.Add(scene, characters);
                scene.EventManager.OnObjectBeingRemovedFromScene += group =>
                {
                    // The prim is deleted, taken or leaves the region
                    foreach (SceneObjectPart part in group.Parts)
                        Remove(scene, characters, part.LocalId);
                };
            }
            return characters;
        }
    }

    private static void Remove(Scene scene, Dictionary<uint, UUID> characters, uint localID)
    {
        UUID botID;
        lock (characters)
        {
            if (!characters.Remove(localID, out botID))
                return;
        }
        IBotManager manager = scene.RequestModuleInterface<IBotManager>();
        manager?.RemoveBot(botID, manager.GetBotOwner(botID));
    }

    /// <summary>Makes the prim's character, in place of the one it had.</summary>
    /// <param name="scriptID">The script that gets the character's path_update events.</param>
    public static void Create(SceneObjectPart host, UUID scriptID, float speed)
    {
        Delete(host);
        Scene scene = host.ParentGroup.Scene;
        IBotManager manager = scene.RequestModuleInterface<IBotManager>();
        if (manager is null)
            return;

        UUID botID = manager.CreateBot(scene, "Char", host.LocalId.ToString(), host.AbsolutePosition, scriptID, host.OwnerID, out _);
        if (botID.IsZero())
            return;
        if (speed != 1f)
            manager.SetBotSpeed(botID, speed, manager.GetBotOwner(botID));

        // Another script of the prim may have made one in the meantime
        Dictionary<uint, UUID> characters = CharactersOf(scene);
        UUID replaced;
        lock (characters)
        {
            characters.Remove(host.LocalId, out replaced);
            characters[host.LocalId] = botID;
        }
        if (replaced.IsNotZero())
            manager.RemoveBot(replaced, manager.GetBotOwner(replaced));

        // Or the prim is gone, and was before there was a character to take along
        if (host.ParentGroup.IsDeleted)
            Remove(scene, characters, host.LocalId);
    }

    public static void Delete(SceneObjectPart host)
    {
        Scene scene = host.ParentGroup.Scene;
        if (s_scenes.TryGetValue(scene, out Dictionary<uint, UUID> characters))
            Remove(scene, characters, host.LocalId);
    }

    public static void SetSpeed(SceneObjectPart host, float speed)
    {
        if (TryGet(host, out IBotManager manager, out UUID botID, out UUID owner))
            manager.SetBotSpeed(botID, speed, owner);
    }

    public static void Stop(SceneObjectPart host)
    {
        if (TryGet(host, out IBotManager manager, out UUID botID, out UUID owner))
            manager.StopMovement(botID, owner);
    }

    public static void NavigateTo(SceneObjectPart host, Vector3 position)
    {
        if (TryGet(host, out IBotManager manager, out UUID botID, out UUID owner))
            manager.SetBotNavigationPoints(botID, [position], [TravelMode.Walk], [], owner);
    }

    public static void Pursue(SceneObjectPart host, UUID target)
    {
        if (TryGet(host, out IBotManager manager, out UUID botID, out UUID owner))
            manager.StartFollowingAvatar(botID, target, [], owner);
    }

    /// <summary>Runs another 30 m away from an avatar.</summary>
    public static void Evade(SceneObjectPart host, UUID target)
    {
        ScenePresence avatar = host.ParentGroup.Scene.GetScenePresence(target);
        if (avatar is null || !TryGet(host, out IBotManager manager, out UUID botID, out UUID owner))
            return;
        Vector3 from = avatar.AbsolutePosition;
        FleeFrom(host, from, Vector3.Distance(manager.GetBotPosition(botID, owner), from) + 30f);
    }

    /// <summary>Runs until the character is this far from a point, or stops short of the region's edge.</summary>
    public static void FleeFrom(SceneObjectPart host, Vector3 from, float distance)
    {
        if (!TryGet(host, out IBotManager manager, out UUID botID, out UUID owner))
            return;

        Vector3 direction = manager.GetBotPosition(botID, owner) - from;
        float separation = direction.Length();
        if (!float.IsFinite(separation) || !float.IsFinite(distance))
            return;
        if (separation >= distance)
        {
            // Far enough: whatever it was doing could take it back
            manager.StopMovement(botID, owner);
            return;
        }

        // No direction is away from the point it stands on
        direction = separation < 0.01f ? Vector3.UnitX : direction / separation;
        Vector3 away = from + direction * distance;
        RegionInfo region = host.ParentGroup.Scene.RegionInfo;
        away.X = Math.Clamp(away.X, 1f, region.RegionSizeX - 2f);
        away.Y = Math.Clamp(away.Y, 1f, region.RegionSizeY - 2f);
        manager.SetBotNavigationPoints(botID, [away], [TravelMode.Run], [], owner);
    }

    public static void WanderWithin(SceneObjectPart host, Vector3 origin, Vector3 distances)
    {
        if (TryGet(host, out IBotManager manager, out UUID botID, out UUID owner))
            manager.WanderWithin(botID, origin, distances, [], owner);
    }

    /// <summary>
    /// Goes from point to point, and round again until the script stops it. False when there are not the two points a
    /// patrol needs.
    /// </summary>
    public static bool Patrol(SceneObjectPart host, List<Vector3> points)
    {
        if (points.Count < 2)
            return false;
        // BOT_MOVEMENT_TYPE, BOT_MOVEMENT_FLAG_FOLLOW_INDEFINITELY
        if (TryGet(host, out IBotManager manager, out UUID botID, out UUID owner))
            manager.SetBotNavigationPoints(botID, points, points.ConvertAll(_ => TravelMode.Walk), new Dictionary<int, object> { [0] = 1 }, owner);
        return true;
    }

    /// <summary>Whether a character can go to a point, which makes that point its own closest one. Any of the region.</summary>
    public static bool IsNavigable(Scene scene, Vector3 point) =>
        point.X >= 0 && point.X < scene.RegionInfo.RegionSizeX
        && point.Y >= 0 && point.Y < scene.RegionInfo.RegionSizeY && float.IsFinite(point.Z);
}
