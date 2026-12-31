/* Copyright (c) 2026 Legion Builds
 *
 * This Source Code Form is subject to the terms of the Mozilla Public
 * License, v. 2.0. If a copy of the MPL was not distributed with this
 * file, You can obtain one at https://mozilla.org/MPL/2.0/.
 */

using System;
using System.Collections.Generic;
using System.Reflection;
using OpenMetaverse;
using OpenSim.Framework;
using OpenSim.Region.Framework.Interfaces;

namespace osWebRtcVoice.Tests
{
    /// <summary>A groups service: who is in the group and what powers each holds.</summary>
    public class FakeGroups : DispatchProxy
    {
        public static readonly Dictionary<UUID, ulong> Powers = new();

        /// <summary>How many times each method was called since a test last cleared this.</summary>
        public static readonly Dictionary<string, int> Calls = new();

        protected override object Invoke(MethodInfo method, object[] args)
        {
            lock (Calls) Calls[method.Name] = Calls.GetValueOrDefault(method.Name) + 1;
            switch (method.Name)
            {
                case nameof(IGroupsModule.GetMembershipData) when args.Length == 2:
                    return Powers.ContainsKey((UUID)args[1]) ? new GroupMembershipData { GroupID = (UUID)args[0] } : null;
                case nameof(IGroupsModule.GetFullGroupPowers):
                    return Powers.TryGetValue((UUID)args[0], out ulong p) ? p : 0UL;
                default:
                    Type rt = method.ReturnType;
                    return rt == typeof(void) || !rt.IsValueType ? null : Activator.CreateInstance(rt);
            }
        }
    }
}
