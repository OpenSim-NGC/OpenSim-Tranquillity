/* Copyright (c) 2026 Legion Builds
 *
 * This Source Code Form is subject to the terms of the Mozilla Public
 * License, v. 2.0. If a copy of the MPL was not distributed with this
 * file, You can obtain one at https://mozilla.org/MPL/2.0/.
 */

using System.Collections.Generic;
using System.Reflection;
using Nini.Config;
using OpenMetaverse;
using OpenSim.Framework;
using OpenSim.Region.Framework.Interfaces;
using OpenSim.Region.Framework.Scenes;
using OpenSim.Services.Interfaces;
using OpenSim.Tests.Common;
using Xunit;

namespace OpenSim.Region.CoreModules.Avatar.Friends.Tests;

public class CallingCardIncomingTests : OpenSimTestCase
{
    public override void SetUp()
    {
        base.SetUp();
        Util.FireAndForgetMethod = FireAndForgetMethod.None;
    }

    public override void Dispose()
    {
        Util.FireAndForgetMethod = Util.DefaultFireAndForgetMethod;
        base.Dispose();
    }

    [Fact]
    public void IncomingOffer_OnALoadedRegion_PutsACardInTheRecipientsInventory()
    {
        TestScene scene = new SceneHelpers().SetupScene();
        SceneHelpers.SetupSceneModules(scene, new CallingCardModule());
        UserAccount sender = UserAccountHelpers.CreateUserWithInventory(scene, TestHelpers.ParseTail(0x1));
        UserAccount recipient = UserAccountHelpers.CreateUserWithInventory(scene, TestHelpers.ParseTail(0x2));
        SceneHelpers.AddScenePresence(scene, recipient);

        scene.EventManager.TriggerIncomingInstantMessage(new GridInstantMessage
        {
            fromAgentID = sender.PrincipalID.Guid,
            toAgentID = recipient.PrincipalID.Guid,
            dialog = 211,
        });

        InventoryFolderBase cards = scene.InventoryService.GetFolderForType(recipient.PrincipalID, FolderType.CallingCard);
        Assert.Single(scene.InventoryService.GetFolderItems(recipient.PrincipalID, cards.ID));
    }

    [Fact]
    public void IncomingOffer_WhenNoCardCanBeMade_SendsNothing()
    {
        TestScene scene = new SceneHelpers().SetupScene();
        SceneHelpers.SetupSceneModules(scene, new CallingCardModule());
        UserAccount sender = UserAccountHelpers.CreateUserWithInventory(scene, TestHelpers.ParseTail(0x1));
        UserAccount recipient = UserAccountHelpers.CreateUserWithInventory(scene, TestHelpers.ParseTail(0x2));
        ScenePresence presence = SceneHelpers.AddScenePresence(scene, recipient);
        List<UUID> offeredBy = new();
        ((TestClient)presence.ControllingClient).OnReceivedOfferCallingCard += (from, _) => offeredBy.Add(from);
        // A sender with no account here, such as a Hypergrid visitor: no card can be made for them.
        UUID stranger = TestHelpers.ParseTail(0x3);

        foreach (UUID from in new[] { sender.PrincipalID, stranger })
        {
            scene.EventManager.TriggerIncomingInstantMessage(new GridInstantMessage
            {
                fromAgentID = from.Guid,
                toAgentID = recipient.PrincipalID.Guid,
                dialog = 211,
            });
        }

        Assert.Equal(sender.PrincipalID, Assert.Single(offeredBy));
    }
}
