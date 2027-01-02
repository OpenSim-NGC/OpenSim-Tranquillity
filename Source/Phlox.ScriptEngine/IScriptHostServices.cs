/* Copyright (c) 2026 Legion Builds
 *
 * This Source Code Form is subject to the terms of the Mozilla Public
 * License, v. 2.0. If a copy of the MPL was not distributed with this
 * file, You can obtain one at https://mozilla.org/MPL/2.0/.
 */

using System;
using Nini.Config;
using OpenMetaverse;
using OpenSim.Framework;
using OpenSim.Region.Framework.Interfaces;
using OpenSim.Region.Framework.Scenes;
using OpenSim.Region.ScriptEngine.Interfaces;
using OpenSim.Region.ScriptEngine.Shared;
using Phlox.ScriptEngine.AsyncCommand;

namespace Phlox.ScriptEngine
{
    /// <summary>
    /// Seam A: what LSLSystemAPI needs from the engine that hosts its scripts, so that an engine other than PhloxEngine
    /// can construct and host it. The members are the ones the API used of PhloxEngine; PhloxEngine implements the
    /// interface with the members it already has, so Phlox behaves as before.
    /// </summary>
    public interface IScriptHostServices
    {
        // ---- the region and the engine's settings ----
        string Name { get; }
        Scene World { get; }
        IConfigSource ConfigSource { get; }
        IScriptModule ScriptModule { get; }
        /// <summary>The engine as the asynchronous command plugins and the other engines know it.</summary>
        IScriptEngine ScriptEngine { get; }
        ServiceCallDeferralMode ServiceCallDeferral { get; }
        bool AllowGodFunctions { get; }
        /// <summary>[LL-Functions] SecondLifeHash: llHash and llComputeHash's md5_sha1 give Second Life's values.</summary>
        bool SecondLifeHash => false;
        /// <summary>[LL-Functions] SecondLifeUsernames: llGetUsername and llRequestUsername give "first.last".</summary>
        bool SecondLifeUsernames => false;
        bool AutomaticLinkPermission { get; }
        /// <summary>[LL-Functions] SecondLifeHmac: llHMAC takes (private_key, message) as Second Life does.</summary>
        bool SecondLifeHmac => false;
        float MinTimerInterval { get; }
        /// <summary>[LL-Functions] SecondLifeOnlineStatus: DATA_ONLINE ignores "Only friends and groups know I'm online".</summary>
        bool SecondLifeOnlineStatus => false;

        // Halcyon's anti-abuse slowdowns, each on or off.
        bool ResetThrottle { get; }
        bool ChatThrottle { get; }
        bool BotThrottle { get; }
        bool PhysicsThrottle { get; }
        bool LinkMessageThrottle { get; }
        bool NotecardThrottle { get; }
        bool FormatStringThrottle { get; }
        bool HttpInFlightThrottle { get; }
        bool NotecardHalcyonTiming { get; }
        bool NotecardCacheEnabled { get; }
        PhloxNotecardCache NotecardCache { get; }
        int PhysicsFrameTimeAvg { get; }

        // ---- services the engine hands out; null when it has none ----
        IScriptOsslChecks Ossl { get; }
        IScriptListenService ListenManager { get; }
        IScriptStateTracker StateManager { get; }
        AsyncCommandManager AsyncCommands { get; }

        // ---- calls into the engine ----
        void SysReturn(UUID itemId, object retValue, int delay);
        void SysReturnSequenced(UUID itemId, object retValue, int delay, int seq);
        bool PostScriptEvent(UUID itemID, EventParams parms);
        bool PostObjectEvent(uint localID, EventParams parms);
        bool PostObjectLinksetDataEvent(uint localID, int action, ReadOnlySpan<char> name, ReadOnlySpan<char> value);
        int PostDataserverToPrim(SceneObjectPart part, UUID skip, UUID asker, string queryId, string data);
        bool HasScript(UUID itemID, out bool running);
        /// <summary>True when this engine runs the script and a runtime error stopped it.</summary>
        bool IsScriptTerminated(UUID itemID) => false;
        /// <summary>
        /// True when the region has removed the item's script from this engine and the engine has not unloaded that
        /// instance yet. Such an instance runs no further event and sets nothing up under the item's id: another engine
        /// may run the script by now. An engine that unloads at once never has one.</summary>
        bool HasLetGo(UUID itemID) => false;
        void SetTimerEvent(uint localID, UUID itemID, float sec);
        void SetMinEventDelay(UUID itemID, float seconds);
        void SetItemRunningFlag(uint localId, UUID itemId, bool running);
        void ResetScript(UUID itemID);
        void ApiResetScript(UUID itemID);
        void RequestParcelCheck(UUID itemId);
        void SendToWorldComm(Action<IWorldComm> send);
        float GetEventQueueFreeSpacePercentage(UUID itemID);
        void ExperienceGrantRestored();
        /// <summary>The grants this avatar gave from an Experience end where the land does not let it run.</summary>
        void RequestExperienceLandCheck(UUID agentId) { }
        void ExperienceCannotRun(UUID experience, int code);
    }
}
