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
 *     * Neither the name of the OpenSim Project nor the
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

using Nini.Config;
using OpenSim.Framework;
using OpenSim.Region.Framework.Interfaces;
using OpenMetaverse;
using OpenSim.Region.Framework.Scenes;
using TPFlags = OpenSim.Framework.Constants.TeleportFlags;

using Microsoft.Extensions.Logging;

namespace OpenSim.Region.CoreModules.Avatar.Combat.CombatModule;

public class CombatModule : ISharedRegionModule
{
    private static readonly ILogger m_log = LoggerProvider.CreateLogger(typeof(CombatModule));

    // The simulator console's commands act on these
    private readonly List<Scene> m_scenes = new();

    /// <summary>
    /// Region UUIDS indexed by AgentID
    /// </summary>
    //private Dictionary<UUID, UUID> m_rootAgents = new Dictionary<UUID, UUID>();

    /// <summary>
    /// Startup
    /// </summary>
    /// <param name="scene"></param>
    /// <param name="config"></param>
    public void Initialise(IConfigSource config)
    {
    }

    public void AddRegion(Scene scene)
    {
        scene.EventManager.OnAvatarKilled += KillAvatar;
        lock (m_scenes)
            m_scenes.Add(scene);
    }

    public void RemoveRegion(Scene scene)
    {
        scene.EventManager.OnAvatarKilled -= KillAvatar;
        lock (m_scenes)
            m_scenes.Remove(scene);
    }

    public void RegionLoaded(Scene scene)
    {
        AddRegionConsoleCommands(scene);
        AddSimulatorConsoleCommands();
    }

    public void PostInitialise()
    {
    }

    public void Close()
    {
    }

    public string Name
    {
        get { return "CombatModule"; }
    }

    public Type ReplaceableInterface
    {
        get { return null; }
    }

    private void KillAvatar(uint killerObjectLocalID, ScenePresence deadAvatar)
    {
        string deadAvatarMessage;
        ScenePresence killingAvatar = null;

        // check to see if it is an NPC and just remove it
        if(deadAvatar.IsNPC)
        {
            INPCModule NPCmodule = deadAvatar.Scene.RequestModuleInterface<INPCModule>();
            if (NPCmodule != null)
                NPCmodule.DeleteNPC(deadAvatar.UUID, deadAvatar.Scene);
            return;
        }

        if (killerObjectLocalID == 0)
            deadAvatarMessage = "You committed suicide!";
        else
        {
            // Try to get the avatar responsible for the killing
            killingAvatar = deadAvatar.Scene.GetScenePresence(killerObjectLocalID);
            if (killingAvatar == null)
            {
                // Try to get the object which was responsible for the killing
                SceneObjectPart part = deadAvatar.Scene.GetSceneObjectPart(killerObjectLocalID);
                UUID owner = part?.OwnerID ?? UUID.Zero;
                string name = part?.Name;
                // A bullet that hit what the avatar sits on is gone by now
                if (part == null && deadAvatar.KilledBy is { SourceCaptured: true } killedBy && killedBy.SourceLocalId == killerObjectLocalID)
                {
                    owner = killedBy.SourceOwner;
                    name = killedBy.SourceName;
                }
                if (name == null)
                {
                    // Cause of death: Unknown
                    deadAvatarMessage = "You died!";
                }
                else
                {
                    // Try to find the avatar wielding the killing object
                    killingAvatar = deadAvatar.Scene.GetScenePresence(owner);
                    if (killingAvatar == null)
                    {
                        IUserManagement userManager = deadAvatar.Scene.RequestModuleInterface<IUserManagement>();
                        string userName = "Unkown User";
                        if (userManager != null)
                            userName = userManager.GetUserName(owner);
                        deadAvatarMessage = String.Format("You impaled yourself on {0} owned by {1}!", name, userName);
                    }
                    else
                    {
                        //                            killingAvatarMessage = String.Format("You fragged {0}!", deadAvatar.Name);
                        deadAvatarMessage = String.Format("You got killed by {0}!", killingAvatar.Name);
                    }
                }
            }
            else
            {
//                    killingAvatarMessage = String.Format("You fragged {0}!", deadAvatar.Name);
                deadAvatarMessage = String.Format("You got killed by {0}!", killingAvatar.Name);
            }
        }
        try
        {
            deadAvatar.ControllingClient.SendAgentAlertMessage(deadAvatarMessage, true);
            if (killingAvatar != null)
                killingAvatar.ControllingClient.SendAlertMessage("You fragged " + deadAvatar.Firstname + " " + deadAvatar.Lastname);
        }
        catch (InvalidOperationException)
        { }

        CombatSettings combat = deadAvatar.Scene.CombatSettings;
        if (combat.RestoreHealth)
            deadAvatar.setHealthWithUpdate(100.0f);
        SendAway(deadAvatar, combat.DeathAction);
    }

    /// <summary>death_action. Where there is no landing point or telehub to go to, the avatar goes home.</summary>
    private static void SendAway(ScenePresence avatar, DeathAction action)
    {
        Scene scene = avatar.Scene;
        Vector3 target = Vector3.Zero;
        switch (action)
        {
            case DeathAction.None:
                return;
            case DeathAction.TeleportToLandingPoint:
                target = scene.LandChannel?.GetLandObject(avatar.AbsolutePosition)?.LandData.UserLocation ?? Vector3.Zero;
                break;
            case DeathAction.TeleportToTelehub:
                target = TelehubSpawnPoint(scene);
                break;
        }

        if (target.IsZero())
        {
            scene.TeleportClientHome(avatar.UUID, avatar.ControllingClient);
            return;
        }

        // Forced: the rules for a teleport the resident asks for (direct teleports off) would send it elsewhere or refuse
        scene.RequestTeleportLocation(avatar.ControllingClient, scene.RegionInfo.RegionHandle, target,
            avatar.Lookat, (uint)(TPFlags.ViaLocation | TPFlags.ForceRedirect));
        avatar.TeleportFlags &= ~TPFlags.ForceRedirect;
    }

    private static Vector3 TelehubSpawnPoint(Scene scene)
    {
        RegionSettings settings = scene.RegionInfo.RegionSettings;
        SceneObjectGroup hub = settings.TelehubObject.IsZero() ? null : scene.GetSceneObjectGroup(settings.TelehubObject);
        if (hub is null)
            return Vector3.Zero;
        List<SpawnPoint> points = settings.SpawnPoints();
        return points.Count == 0
            ? hub.AbsolutePosition
            : points[Random.Shared.Next(points.Count)].GetLocation(hub.AbsolutePosition, hub.GroupRotation);
    }

    // SL sets these in the viewer's Region Debug Console: set <name> <value>, get <name>, unset <name>
    // (https://wiki.secondlife.com/wiki/Region_Debug_Console). The console admits estate managers and gods only.
    private static void AddRegionConsoleCommands(Scene scene)
    {
        IRegionConsole console = scene.RequestModuleInterface<IRegionConsole>();
        if (console is null)
            return;

        // The console adds the agent's id after the words typed
        void Add(string verb, string name, string usage, string help, int words)
        {
            console.AddCommand("Combat", false, $"{verb} {name}", usage, help, (module, parms) =>
            {
                UUID agentID = new(parms[^1]);
                console.SendConsoleOutput(agentID, parms.Length - 1 == words
                    ? Run(scene, verb, name, words == 3 ? parms[2] : null)
                    : "Usage: " + usage);
            });
        }

        foreach ((string name, string help) in CombatSettings.All)
        {
            Add("set", name, $"set {name} <value>", help, 3);
            Add("get", name, $"get {name}", help, 2);
            Add("unset", name, $"unset {name}", "Back to the default: " + help, 2);
        }
    }

    private static readonly (string Verb, string Usage, string Help, int Words)[] s_simulatorCommands =
    {
        ("show", "combat show", "Show the region's combat settings", 2),
        ("set", "combat set <name> <value>", "Change a combat setting of the region", 4),
        ("unset", "combat unset <name>", "Put a combat setting of the region back to its default", 3),
    };

    // The console keeps a command for good but a region can be removed and loaded again, so the handler belongs to the
    // module, not to a region. Adding the same handler again does nothing.
    private void AddSimulatorConsoleCommands()
    {
        foreach ((string verb, string usage, string help, int _) in s_simulatorCommands)
            MainConsole.Instance?.Commands.AddCommand("Regions", false, "combat " + verb, usage, help, HandleSimulatorCommand);
    }

    /// <summary>A command acts on the region selected in the console, or on every region when none is.</summary>
    private void HandleSimulatorCommand(string module, string[] args)
    {
        (string verb, string usage, _, int words) = Array.Find(s_simulatorCommands, c => c.Verb == args[1]);
        Scene[] scenes;
        lock (m_scenes)
            scenes = m_scenes.ToArray();
        foreach (Scene scene in scenes)
        {
            if (MainConsole.Instance.ConsoleScene is not null && MainConsole.Instance.ConsoleScene != scene)
                continue;
            MainConsole.Instance.Output("{0}: {1}", scene.Name, args.Length == words
                ? Run(scene, verb, words > 2 ? args[2] : null, words > 3 ? args[3] : null)
                : "Usage: " + usage);
        }
    }

    /// <summary>One console command; the answer is what to show.</summary>
    private static string Run(Scene scene, string verb, string name, string value)
    {
        CombatSettings combat = scene.CombatSettings;
        try
        {
            switch (verb)
            {
                case "show":
                    return string.Join(Environment.NewLine,
                        CombatSettings.All.Select(s => $"{s.Name} = {combat.GetText(s.Name)}  ({s.Help})").Prepend(string.Empty));
                case "set":
                    if (!combat.TrySet(name, value, out string error))
                        return error;
                    break;
                case "unset":
                    if (!combat.Unset(name))
                        return $"There is no combat setting {name}";
                    break;
            }
            return $"{name} = {combat.GetText(name)}";
        }
        catch (Exception e)
        {
            m_log.LogError(e, "[COMBAT]: {Region}: could not {Verb} {Name}", scene.Name, verb, name);
            return $"{name} was not changed: it could not be saved";
        }
    }
}
