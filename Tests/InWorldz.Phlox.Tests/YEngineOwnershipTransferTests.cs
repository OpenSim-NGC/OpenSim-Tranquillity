/* Copyright (c) 2026 OpenSimulator NGC contributors
 *
 * This Source Code Form is subject to the terms of the Mozilla Public
 * License, v. 2.0. If a copy of the MPL was not distributed with this
 * file, You can obtain one at https://mozilla.org/MPL/2.0/.
 */

using OpenMetaverse;
using OpenSim.Framework;
using OpenSim.Region.CoreModules.Framework.InventoryAccess;
using OpenSim.Region.ScriptEngine.Shared.Api;
using OpenSim.Tests.Common;
using Xunit;

namespace InWorldz.Phlox.Tests;

[Collection("phlox-yengine")]
public class YEngineOwnershipTransferTests
{
    [Theory]
    [InlineData("TRANSFER_FLAG_COPY")]
    [InlineData("TRANSFER_FLAG_TAKE")]
    [InlineData("0")]
    public void RunningScriptTransfersItsOwnLinkset(string flag)
    {
        using var rig = new DataserverToPrimTests.Rig(
            cfg => cfg.AddConfig("Modules").Set("InventoryAccessModule", "BasicInventoryAccessModule"), withYEngine: true);
        var h = rig.H;
        SceneHelpers.SetupSceneModules(h.Scene, h.Config, new BasicInventoryAccessModule());
        UUID recipient = UUID.Random();
        UserAccountHelpers.CreateUserWithInventory(h.Scene, "Parcel", "Resident", recipient, "pw");
        var presence = SceneHelpers.AddScenePresence(h.Scene, recipient);
        int channel = 0;
        ((TestClient)presence.ControllingClient).OnReceivedDialog += (_, _, ch, _) => channel = ch;
        UUID originalOwner = h.Prim.OwnerID;
        h.Prim.Name = "scripted delivery";
        var folder = h.Scene.InventoryService.GetFolderForType(recipient, FolderType.Object);

        SchedulerHarnessYEngine.Rez(h, h.Prim, $$"""
            default {
                state_entry() {
                    integer result = llTransferOwnership("{{recipient}}", {{flag}}, []);
                    llSay(0, "transfer=" + (string)result);
                }
            }
            """);

        // The call offers; nothing moves until the recipient accepts.
        Assert.True(rig.PumpUntil(() => rig.Count("transfer=0") == 1 && channel != 0));
        Assert.Equal(originalOwner, h.Prim.OwnerID);
        Assert.DoesNotContain(h.Scene.InventoryService.GetFolderItems(recipient, folder.ID), item => item.Name == "scripted delivery");
        h.Scene.EventManager.TriggerOnChatFromClient(presence.ControllingClient, new OSChatMessage
        {
            Channel = channel, Message = ScriptedOwnershipTransfer.AcceptLabel, Sender = presence.ControllingClient,
            SenderUUID = recipient, Type = ChatTypeEnum.Region, Scene = h.Scene
        });

        if (flag == "0")
        {
            Assert.True(rig.PumpUntil(() => h.Prim.OwnerID == recipient));
        }
        else
        {
            bool taken = flag == "TRANSFER_FLAG_TAKE";
            Assert.True(rig.PumpUntil(() => h.Scene.InventoryService.GetFolderItems(recipient, folder.ID)
                .Any(item => item.Name == "scripted delivery") &&
                (!taken || h.Scene.GetSceneObjectGroup(h.Prim.UUID) == null)));
            if (!taken)
                Assert.Equal(originalOwner, h.Prim.OwnerID);
        }
    }
}
