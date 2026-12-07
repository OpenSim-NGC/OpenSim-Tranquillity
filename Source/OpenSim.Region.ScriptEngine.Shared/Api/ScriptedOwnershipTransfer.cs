/*
 * Copyright (c) InWorldz Halcyon Developers
 * Copyright (c) Contributors, http://opensimulator.org/
 *
 * Ported from LSL_Api.cs
 * Massively adapted by InWorldz, LLC in March 2011
 */

/*
 * Copyright (c) 2015, InWorldz Halcyon Developers
 * All rights reserved.
 *
 * Redistribution and use in source and binary forms, with or without
 * modification, are permitted provided that the following conditions are met:
 *
 *   * Redistributions of source code must retain the above copyright notice, this
 *     list of conditions and the following disclaimer.
 *
 *   * Redistributions in binary form must reproduce the above copyright notice,
 *     this list of conditions and the following disclaimer in the documentation
 *     and/or other materials provided with the distribution.
 *
 *   * Neither the name of halcyon nor the names of its
 *     contributors may be used to endorse or promote products derived from
 *     this software without specific prior written permission.
 *
 * THIS SOFTWARE IS PROVIDED BY THE COPYRIGHT HOLDERS AND CONTRIBUTORS "AS IS"
 * AND ANY EXPRESS OR IMPLIED WARRANTIES, INCLUDING, BUT NOT LIMITED TO, THE
 * IMPLIED WARRANTIES OF MERCHANTABILITY AND FITNESS FOR A PARTICULAR PURPOSE ARE
 * DISCLAIMED. IN NO EVENT SHALL THE COPYRIGHT HOLDER OR CONTRIBUTORS BE LIABLE
 * FOR ANY DIRECT, INDIRECT, INCIDENTAL, SPECIAL, EXEMPLARY, OR CONSEQUENTIAL
 * DAMAGES (INCLUDING, BUT NOT LIMITED TO, PROCUREMENT OF SUBSTITUTE GOODS OR
 * SERVICES; LOSS OF USE, DATA, OR PROFITS; OR BUSINESS INTERRUPTION) HOWEVER
 * CAUSED AND ON ANY THEORY OF LIABILITY, WHETHER IN CONTRACT, STRICT LIABILITY,
 * OR TORT (INCLUDING NEGLIGENCE OR OTHERWISE) ARISING IN ANY WAY OUT OF THE USE
 * OF THIS SOFTWARE, EVEN IF ADVISED OF THE POSSIBILITY OF SUCH DAMAGE.
 */

// Ownership propagation is shared with Phlox temporary attachments.
using System.Runtime.CompilerServices;
using OpenMetaverse;
using OpenSim.Framework;
using OpenSim.Region.Framework.Interfaces;
using OpenSim.Region.Framework.Scenes;
using static OpenSim.Region.ScriptEngine.Shared.ScriptBase.ScriptBaseClass;

namespace OpenSim.Region.ScriptEngine.Shared.Api;

public static class ScriptedOwnershipTransfer
{
    private static readonly ConditionalWeakTable<SceneObjectGroup, object> transferLocks = new();

    public static int Transfer(Scene scene, SceneObjectPart host, string recipient, int flags, int optionCount,
        Action clearGrant, Action<string> reportError)
    {
        if (host?.ParentGroup is not { } group || scene == null) return TRANSFER_NO_PERMS;
        // TAKE can stop all the scripts in this linkset. A competing script must
        // be able to finish instead of waiting for the script stopping it.
        object gate = transferLocks.GetOrCreateValue(group);
        if (!Monitor.TryEnter(gate)) return TRANSFER_THROTTLE;
        try
        {
            if (group.IsDeleted || group.inTransit) return TRANSFER_NO_PERMS;
            if (group.IsAttachment) return TRANSFER_NO_ATTACHMENT;
            if (optionCount != 0 || flags is not (0 or TRANSFER_FLAG_TAKE or TRANSFER_FLAG_COPY)) return TRANSFER_BAD_OPTS;
            if (!UUID.TryParse(recipient, out UUID id) || id == UUID.Zero ||
                !scene.TryGetScenePresence(id, out ScenePresence target) || target.IsChildAgent)
                return TRANSFER_NO_TARGET;

            uint perms = group.EffectiveOwnerPerms;
            if (group.OwnerID != host.OwnerID || (perms & (uint)OpenSim.Framework.PermissionMask.Transfer) == 0 ||
                (flags == TRANSFER_FLAG_COPY && (perms & (uint)OpenSim.Framework.PermissionMask.Copy) == 0))
                return TRANSFER_NO_PERMS;

            if (flags == 0)
            {
                if (group.OwnerID != id)
                    ChangeOwner(scene, group, target, clearGrant);
                return TRANSFER_OK;
            }

            var access = scene.RequestModuleInterface<IInventoryAccessModule>();
            var action = flags == TRANSFER_FLAG_TAKE ? DeRezAction.Take : DeRezAction.TakeCopy;
            var items = access?.CopyToInventory(action, UUID.Zero, [group], target.ControllingClient, false);
            if (items is not [{ }])
            {
                reportError("llTransferOwnership: the object could not be put in the agent's inventory");
                return TRANSFER_NO_PERMS;
            }
            if (flags == TRANSFER_FLAG_TAKE)
                scene.DeleteSceneObject(group, false);
            return TRANSFER_OK;
        }
        finally
        {
            Monitor.Exit(gate);
        }
    }

    public static void ChangeOwner(Scene scene, SceneObjectGroup grp, ScenePresence wearer, Action clearGrant)
    {
        grp.SetOwner(wearer.UUID, wearer.ControllingClient.ActiveGroupId);
        bool propagate = scene.Permissions.PropagatePermissions();
        foreach (SceneObjectPart part in grp.Parts)
        {
            if (propagate)
            {
                part.Inventory.ChangeInventoryOwner(wearer.UUID);
                part.ApplyNextOwnerPermissions();
            }
            else
            {
                // SL resets every grant on a change of owner; ChangeInventoryOwner does it when propagating.
                foreach (TaskInventoryItem inv in part.Inventory.GetInventoryItems())
                {
                    inv.PermsGranter = UUID.Zero;
                    inv.PermsMask = 0;
                }
            }
            part.TriggerScriptChangedEvent(Changed.OWNER);
        }
        if (propagate) grp.InvalidateDeepEffectivePerms();
        clearGrant();

        grp.RootPart.ObjectSaleType = 0;
        grp.RootPart.SalePrice = 10;
        grp.HasGroupChanged = true;
        grp.RootPart.SendPropertiesToClient(wearer.ControllingClient);
        grp.RootPart.ScheduleFullUpdate();
    }
}
