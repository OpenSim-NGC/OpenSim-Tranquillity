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

using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using OpenMetaverse;
using OpenSim.Framework;

namespace OpenSim.Region.ScriptEngine.Shared;

/// <summary>The script that asked an avatar for permissions, and gets its answer.</summary>
public interface IExperienceDialogOwner
{
    /// <param name="accepted">False as well when the avatar's connection closed without an answer.</param>
    void ExperienceDialogAnswered(IClientAPI client, UUID experience, bool accepted);

    /// <summary>The answer to a dialog of llRequestPermissions.</summary>
    /// <param name="answer">The permissions the avatar gives; 0 is a no.</param>
    void OrdinaryDialogAnswered(IClientAPI client, int answer);
}

/// <summary>
/// The permission dialogs that a viewer still shows. A viewer's answer names the script and the permissions, but not the
/// Experience, so while a dialog for one Experience is open the script must not show one for another: the yes to the old
/// dialog would count for the new Experience. This outlives the script's instance, as the dialog on the screen does when
/// the script is recompiled.
/// </summary>
public sealed class ExperienceDialogs
{
    private sealed class Script
    {
        public UUID Prim, Experience;
        /// <summary>What the Experience's dialog names. Script engines name different ones.</summary>
        public int Permissions;
        public int Open, OrdinaryOpen;
        /// <summary>Dialogs answered with a no while both kinds were open. They still count in Open or OrdinaryOpen.</summary>
        public int Unplaced;
        /// <summary>The instance that asked last. It can be gone.</summary>
        public WeakReference<IExperienceDialogOwner> Owner;
        /// <summary>The permissions named in the OrdinaryOpen dialogs of llRequestPermissions.</summary>
        public readonly HashSet<int> Ordinary = new();
        /// <summary>The instance that asked last in one of those.</summary>
        public IExperienceDialogOwner OrdinaryOwner;
    }

    private static readonly ConditionalWeakTable<IClientAPI, ExperienceDialogs> s_clients = new();

    private readonly Dictionary<UUID, Script> m_scripts = new();

    private ExperienceDialogs(IClientAPI client)
    {
        client.OnScriptAnswer += Answered;
        client.OnConnectionClosed += Closed;
    }

    /// <summary>
    /// To be called before a dialog for the Experience is shown. False when it must not be: one for another Experience of
    /// the same script is still open.
    /// </summary>
    /// <param name="permissions">The permissions this dialog names, which a yes gives back.</param>
    public static bool TryOpen(IClientAPI client, UUID prim, UUID script, UUID experience, int permissions, IExperienceDialogOwner owner)
    {
        ExperienceDialogs dialogs = For(client);
        lock (dialogs.m_scripts)
        {
            Script asked = dialogs.Get(prim, script);
            if (asked.Open > 0 && asked.Experience != experience)
                return false;
            asked.Experience = experience;
            asked.Permissions = permissions;
            asked.Owner = new WeakReference<IExperienceDialogOwner>(owner);
            asked.Open++;
            return true;
        }
    }

    /// <summary>To be called before a dialog of llRequestPermissions is shown, whose answer looks much the same.</summary>
    public static void NoteOrdinary(IClientAPI client, UUID prim, UUID script, int asked, IExperienceDialogOwner owner)
    {
        ExperienceDialogs dialogs = For(client);
        lock (dialogs.m_scripts)
        {
            Script asker = dialogs.Get(prim, script);
            asker.Ordinary.Add(asked);
            asker.OrdinaryOwner = owner;
            asker.OrdinaryOpen++;
        }
    }

    private static ExperienceDialogs For(IClientAPI client)
    {
        // The table can make more than one when two scripts ask at once, and each would listen to the client
        lock (s_clients)
            return s_clients.GetValue(client, c => new ExperienceDialogs(c));
    }

    private Script Get(UUID prim, UUID script)
    {
        if (!m_scripts.TryGetValue(script, out Script asked))
            m_scripts[script] = asked = new Script();
        asked.Prim = prim;
        return asked;
    }

    private void Answered(IClientAPI client, UUID prim, UUID script, int answer)
    {
        IExperienceDialogOwner owner = null, ordinaryOwner = null;
        UUID experience;
        lock (m_scripts)
        {
            if (!m_scripts.TryGetValue(script, out Script asked) || asked.Prim != prim)
                return;

            experience = asked.Experience;
            bool both = asked.Open > 0 && asked.OrdinaryOpen > 0;
            if (both && answer == 0)
            {
                // A no can be either's: both are told, and which dialog is gone shows with the answers to the others.
                asked.Unplaced++;
                asked.Owner.TryGetTarget(out owner);
                ordinaryOwner = asked.OrdinaryOwner;
            }
            // With both open, a yes is the Experience's only when it can be no other. (A yes names the permissions asked
            // for, without those that an older viewer doesn't know.)
            else if (both ? answer != asked.Permissions || asked.Ordinary.Contains(answer) : asked.OrdinaryOpen > 0)
            {
                asked.OrdinaryOpen--;
                ordinaryOwner = asked.OrdinaryOwner;
            }
            else
            {
                asked.Open--;
                asked.Owner.TryGetTarget(out owner);
            }

            if (asked.Open + asked.OrdinaryOpen == asked.Unplaced)
                asked.Open = asked.OrdinaryOpen = asked.Unplaced = 0;
            else if (asked.OrdinaryOpen == 0)
                (asked.Open, asked.Unplaced) = (asked.Open - asked.Unplaced, 0);
            else if (asked.Open == 0)
                (asked.OrdinaryOpen, asked.Unplaced) = (asked.OrdinaryOpen - asked.Unplaced, 0);

            if (asked.OrdinaryOpen == 0)
            {
                asked.Ordinary.Clear();
                asked.OrdinaryOwner = null;
                if (asked.Open == 0)
                    m_scripts.Remove(script);
            }
        }
        owner?.ExperienceDialogAnswered(client, experience, answer != 0);
        ordinaryOwner?.OrdinaryDialogAnswered(client, answer);
    }

    private void Closed(IClientAPI client)
    {
        client.OnScriptAnswer -= Answered;
        client.OnConnectionClosed -= Closed;

        Script[] waiting;
        lock (m_scripts)
        {
            waiting = m_scripts.Values.Where(s => s.Open > 0).ToArray();
            m_scripts.Clear();
        }
        foreach (Script asked in waiting)
        {
            if (asked.Owner.TryGetTarget(out IExperienceDialogOwner owner))
                owner.ExperienceDialogAnswered(client, asked.Experience, false);
        }
    }
}
