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

/// <summary>Who asked an avatar for permissions, and gets its answer. Held weakly: the script has to keep it.</summary>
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
    /// <summary>The open dialogs of one script that name the same permissions for the same Experience: their answers look alike.</summary>
    private sealed class Dialog
    {
        /// <summary>Zero in a dialog of llRequestPermissions.</summary>
        public UUID Experience;
        public int Permissions, Open;
        /// <summary>The one that asked last. It can be gone.</summary>
        public WeakReference<IExperienceDialogOwner> Owner;
    }

    private sealed class Script
    {
        public UUID Prim;
        public readonly List<Dialog> Dialogs = new();
        /// <summary>Answers that could be to more than one of the dialogs. Those answered still count in Dialogs.</summary>
        public int Unplaced;

        public void Add(UUID experience, int permissions, IExperienceDialogOwner owner)
        {
            Dialog dialog = Dialogs.Find(d => d.Experience == experience && d.Permissions == permissions);
            if (dialog == null)
                Dialogs.Add(dialog = new Dialog { Experience = experience, Permissions = permissions });
            dialog.Owner = new WeakReference<IExperienceDialogOwner>(owner);
            dialog.Open++;
        }

        /// <summary>
        /// The dialogs that an answer can be to: any for a no. A yes names the permissions asked for, without those that an
        /// older viewer doesn't know. It is the Experience's only when it can be no other.
        /// </summary>
        public List<Dialog> AnsweredWith(int answer)
        {
            if (answer == 0)
                return new List<Dialog>(Dialogs);
            Dialog exact = Dialogs.Find(d => d.Experience.IsZero() && d.Permissions == answer);
            if (exact != null)
                return new List<Dialog> { exact };
            List<Dialog> fitting = Dialogs.FindAll(d => (answer & ~d.Permissions) == 0);
            if (fitting.Count == 0)
                fitting = new List<Dialog>(Dialogs);
            List<Dialog> ordinary = fitting.FindAll(d => d.Experience.IsZero());
            return ordinary.Count > 0 ? ordinary : fitting;
        }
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
            Script asker = dialogs.Get(prim, script);
            if (asker.Dialogs.Exists(d => d.Experience.IsNotZero() && d.Experience != experience))
                return false;
            asker.Add(experience, permissions, owner);
        }
        // A connection that was closing already can have told its listeners before this was one
        if (!client.IsActive)
            dialogs.Closed(client);
        return true;
    }

    /// <summary>To be called before a dialog of llRequestPermissions is shown, whose answer looks much the same.</summary>
    public static void NoteOrdinary(IClientAPI client, UUID prim, UUID script, int asked, IExperienceDialogOwner owner)
    {
        ExperienceDialogs dialogs = For(client);
        lock (dialogs.m_scripts)
            dialogs.Get(prim, script).Add(UUID.Zero, asked, owner);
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
        // Whom to tell, and of which Experience; each once
        List<(IExperienceDialogOwner Owner, UUID Experience)> told = new();
        void Tell(Dialog dialog)
        {
            if (dialog.Owner.TryGetTarget(out IExperienceDialogOwner owner) && !told.Contains((owner, dialog.Experience)))
                told.Add((owner, dialog.Experience));
        }

        lock (m_scripts)
        {
            if (!m_scripts.TryGetValue(script, out Script asked) || asked.Prim != prim)
                return;

            List<Dialog> open = asked.Dialogs, answered = asked.AnsweredWith(answer);
            answered.ForEach(Tell);
            if (answered.Count > 1)
                asked.Unplaced++;   // which dialog is gone shows with the answers to the others
            else if (--answered[0].Open == 0)
                open.Remove(answered[0]);

            if (open.Sum(d => d.Open) <= asked.Unplaced)
                m_scripts.Remove(script);
            else if (open.Count == 1)
                (open[0].Open, asked.Unplaced) = (open[0].Open - asked.Unplaced, 0);
        }

        foreach ((IExperienceDialogOwner owner, UUID experience) in told)
        {
            if (experience.IsZero())
                owner.OrdinaryDialogAnswered(client, answer);
            else
                owner.ExperienceDialogAnswered(client, experience, answer != 0);
        }
    }

    private void Closed(IClientAPI client)
    {
        client.OnScriptAnswer -= Answered;
        client.OnConnectionClosed -= Closed;

        Dialog[] open;
        lock (m_scripts)
        {
            open = m_scripts.Values.SelectMany(s => s.Dialogs).Where(d => d.Experience.IsNotZero()).ToArray();
            m_scripts.Clear();
        }
        foreach (Dialog dialog in open)
        {
            if (dialog.Owner.TryGetTarget(out IExperienceDialogOwner owner))
                owner.ExperienceDialogAnswered(client, dialog.Experience, false);
        }
    }
}
