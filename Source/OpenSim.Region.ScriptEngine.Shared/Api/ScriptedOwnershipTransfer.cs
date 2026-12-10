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

/// <summary>
/// llTransferOwnership. The call offers the object to the recipient in a dialog and returns
/// TRANSFER_OK once the offer is made; nothing changes until the recipient answers Accept.
/// Ignoring, declining or blocking the offer (viewers do not show dialogs from muted owners
/// or objects) leaves the object as it was, and the script cannot tell, as in Second Life.
/// Everything is checked again when the answer arrives.
/// </summary>
public static class ScriptedOwnershipTransfer
{
    public const string AcceptLabel = "Accept";
    public const string DeclineLabel = "Decline";

    // An object has one offer at a time and a resident a few, so a script cannot queue
    // dialogs, or (with an accepted offer) items, faster than the recipient answers them.
    public const int MaxOffersPerRecipient = 3;
    public const long OfferLifetimeMs = 120_000;

    private static readonly ConditionalWeakTable<SceneObjectGroup, object> transferLocks = new();
    private static readonly ConditionalWeakTable<Scene, OfferBook> offerBooks = new();

    private sealed class Offer
    {
        public SceneObjectGroup Group;
        public UUID Owner;
        public UUID Recipient;
        public int Flags;
        public long Expires;
        public Action ClearGrant;
        public Action<string> ReportError;
    }

    private sealed class OfferBook
    {
        public readonly Dictionary<int, Offer> ByChannel = new();

        public void Purge(long now)
        {
            foreach (var expired in ByChannel.Where(kv => kv.Value.Expires <= now || kv.Value.Group.IsDeleted).Select(kv => kv.Key).ToList())
                ByChannel.Remove(expired);
        }
    }

    public static int Transfer(Scene scene, SceneObjectPart host, string recipient, int flags, int optionCount,
        Action clearGrant, Action<string> reportError)
    {
        if (host?.ParentGroup is not { } group || scene == null) return TRANSFER_NO_PERMS;
        if (group.IsDeleted || group.inTransit) return TRANSFER_NO_PERMS;
        if (group.IsAttachment) return TRANSFER_NO_ATTACHMENT;
        if (optionCount != 0 || flags is not (0 or TRANSFER_FLAG_TAKE or TRANSFER_FLAG_COPY)) return TRANSFER_BAD_OPTS;
        if (!UUID.TryParse(recipient, out UUID id) || id.IsZero() ||
            !scene.TryGetScenePresence(id, out ScenePresence target) || target.IsChildAgent)
            return TRANSFER_NO_TARGET;
        if (!HasPermissions(group, flags)) return TRANSFER_NO_PERMS;
        if (flags == 0 && group.OwnerID == id) return TRANSFER_OK;

        OfferBook book = offerBooks.GetValue(scene, s =>
        {
            var created = new OfferBook();
            s.EventManager.OnChatFromClient += (sender, chat) => Answer(s, created, chat);
            return created;
        });

        int channel;
        long now = Environment.TickCount64;
        lock (book)
        {
            book.Purge(now);
            if (book.ByChannel.Values.Any(o => o.Group == group)
                || book.ByChannel.Values.Count(o => o.Recipient == id) >= MaxOffersPerRecipient)
                return TRANSFER_THROTTLE;
            do channel = -Random.Shared.Next(0x10000000, int.MaxValue);
            while (book.ByChannel.ContainsKey(channel));
            book.ByChannel[channel] = new Offer
            {
                Group = group, Owner = group.OwnerID, Recipient = id, Flags = flags,
                Expires = now + OfferLifetimeMs, ClearGrant = clearGrant, ReportError = reportError
            };
        }

        string what = flags switch
        {
            TRANSFER_FLAG_TAKE => "this object, taken into your inventory",
            TRANSFER_FLAG_COPY => "a copy of this object, in your inventory",
            _ => "ownership of this object where it is"
        };
        string first = "", last = "";
        scene.UserManagementModule?.GetUserName(group.OwnerID, out first, out last);
        target.ControllingClient.SendDialog(group.Name, group.UUID, group.OwnerID, first ?? "", last ?? "",
            $"'{group.Name}' is offering you {what}. Accept it?", UUID.Zero, channel, [AcceptLabel, DeclineLabel]);
        return TRANSFER_OK;
    }

    private static bool HasPermissions(SceneObjectGroup group, int flags)
    {
        uint perms = group.EffectiveOwnerPerms;
        return (perms & (uint)OpenSim.Framework.PermissionMask.Transfer) != 0 &&
               (flags != TRANSFER_FLAG_COPY || (perms & (uint)OpenSim.Framework.PermissionMask.Copy) != 0);
    }

    private static void Answer(Scene scene, OfferBook book, OSChatMessage chat)
    {
        if (chat.Channel >= 0)
            return;
        UUID from = chat.Sender?.AgentId ?? chat.SenderUUID;
        Offer offer;
        lock (book)
        {
            if (!book.ByChannel.TryGetValue(chat.Channel, out offer) || offer.Recipient != from)
                return;
            book.ByChannel.Remove(chat.Channel);
        }
        if (offer.Expires > Environment.TickCount64 && chat.Message == AcceptLabel)
            Complete(scene, offer);
    }

    private static void Complete(Scene scene, Offer offer)
    {
        SceneObjectGroup group = offer.Group;
        // TAKE can stop all the scripts in this linkset. A competing script must
        // be able to finish instead of waiting for the script stopping it.
        object gate = transferLocks.GetOrCreateValue(group);
        if (!Monitor.TryEnter(gate))
        {
            offer.ReportError("llTransferOwnership: the object was busy when the offer was accepted");
            return;
        }
        try
        {
            if (group.IsDeleted || group.inTransit || group.IsAttachment || group.OwnerID != offer.Owner
                || !HasPermissions(group, offer.Flags)
                || !scene.TryGetScenePresence(offer.Recipient, out ScenePresence target) || target.IsChildAgent)
            {
                offer.ReportError("llTransferOwnership: the object or the recipient changed before the offer was accepted");
                return;
            }

            if (offer.Flags == 0)
            {
                ChangeOwner(scene, group, target, offer.ClearGrant);
                return;
            }

            var access = scene.RequestModuleInterface<IInventoryAccessModule>();
            var action = offer.Flags == TRANSFER_FLAG_TAKE ? DeRezAction.Take : DeRezAction.TakeCopy;
            var items = access?.CopyToInventory(action, UUID.Zero, [group], target.ControllingClient, false);
            if (items is not [{ }])
            {
                offer.ReportError("llTransferOwnership: the object could not be put in the agent's inventory");
                return;
            }
            if (offer.Flags == TRANSFER_FLAG_TAKE)
                scene.DeleteSceneObject(group, false);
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
