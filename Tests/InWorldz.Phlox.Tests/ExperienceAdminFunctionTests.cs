/*
 * Copyright (c) 2026 Legion Builds
 *
 * This Source Code Form is subject to the terms of the
 * Mozilla Public License, v. 2.0. If a copy of the MPL was not distributed
 * with this file, You can obtain one at http://mozilla.org/MPL/2.0/.
 */

using System;
using System.Collections.Generic;
using System.Reflection;
using InWorldz.Phlox.Types;
using OpenMetaverse;
using OpenSim.Framework;
using OpenSim.Region.Framework.Interfaces;
using OpenSim.Region.Framework.Scenes;
using OpenSim.Services.Interfaces;
using Phlox.ScriptEngine;
using Xunit;

namespace InWorldz.Phlox.Tests;

/// <summary>
/// llClearExperience, llClearExperiencePermissions, llGetExperienceList and llSetExperienceKey, ported from
/// YEngine's Shared implementations: admin-gated clears over IExperienceModule, the experience list as
/// keys, and experience-key assignment for admins of enabled experiences. All refuse cleanly
/// without an experience module.
/// </summary>
public class ExperienceAdminFunctionTests
{
    private sealed class FakeModule
    {
        private bool Forget(UUID agent, UUID experience)
        {
            Forgotten.Add((agent, experience));
            return true;
        }

        public readonly HashSet<(UUID, UUID)> Admins = new();
        public readonly List<(UUID, UUID)> Forgotten = new();
        public readonly Dictionary<UUID, Dictionary<UUID, bool>> Permissions = new();
        public readonly HashSet<UUID> Enabled = new();

        public IExperienceModule Create()
        {
            return Fake<IExperienceModule>.Create((MethodInfo m, object[] a) => m.Name switch
            {
                "IsExperienceAdmin" => Admins.Contains(((UUID)a[0], (UUID)a[1])),
                "ForgetExperiencePermissions" => Forget((UUID)a[0], (UUID)a[1]),
                "FetchExperiencePermissions" => Permissions.TryGetValue((UUID)a[0], out Dictionary<UUID, bool> rows) ? rows : new Dictionary<UUID, bool>(),
                "IsExperienceEnabled" => Enabled.Contains((UUID)a[0]),
                _ => null
            });
        }
    }

    private static LSLSystemAPI Api(SchedulerHarness h, UUID itemID, out UUID owner)
    {
        owner = UUID.Random();
        h.Prim.OwnerID = owner;
        return new LSLSystemAPI(h.Engine, h.Prim, h.Prim.LocalId, itemID);
    }

    private static UUID AddScriptItem(SceneObjectPart prim)
    {
        var item = new TaskInventoryItem
        {
            ItemID = UUID.Random(), AssetID = UUID.Random(), Name = "script",
            Type = (int)AssetType.LSLText, InvType = (int)InventoryType.LSL
        };
        prim.Inventory.AddInventoryItem(item, false);
        return item.ItemID;
    }

    [Fact]
    public void NoExperienceModule_AllRefuseCleanly()
    {
        using var h = new SchedulerHarness();
        UUID itemID = AddScriptItem(h.Prim);
        LSLSystemAPI api = Api(h, itemID, out _);

        Assert.Equal(0, api.llSetExperienceKey(UUID.Random().ToString()));
        Assert.Equal(0, api.llGetExperienceList(UUID.Random().ToString()).Length);
        var error = Record.Exception(() =>
        {
            api.llClearExperience(UUID.Random().ToString(), UUID.Random().ToString());
            api.llClearExperiencePermissions(UUID.Random().ToString());
        });
        Assert.Null(error);
    }

    [Fact]
    public void LlClearExperience_OnlyAnAdminClears()
    {
        using var h = new SchedulerHarness();
        var fake = new FakeModule();
        UUID itemID = AddScriptItem(h.Prim);
        LSLSystemAPI api = Api(h, itemID, out UUID owner);
        UUID agent = UUID.Random(), experience = UUID.Random();
        fake.Permissions[agent] = new Dictionary<UUID, bool> { [experience] = true };
        h.Scene.RegisterModuleInterface<IExperienceModule>(fake.Create());

        api.llClearExperience(agent.ToString(), experience.ToString());
        Assert.Empty(fake.Forgotten);

        fake.Admins.Add((owner, experience));
        api.llClearExperience(agent.ToString(), experience.ToString());
        Assert.Equal(new[] { (agent, experience) }, fake.Forgotten);
    }

    [Fact]
    public void LlClearExperiencePermissions_ClearsOnlyAdministeredExperiences()
    {
        using var h = new SchedulerHarness();
        var fake = new FakeModule();
        UUID itemID = AddScriptItem(h.Prim);
        LSLSystemAPI api = Api(h, itemID, out UUID owner);
        UUID agent = UUID.Random(), mine = UUID.Random(), theirs = UUID.Random();
        // mine is allowed, theirs is blocked: clearing walks every permission row, not the owned list.
        fake.Permissions[agent] = new Dictionary<UUID, bool> { [mine] = true, [theirs] = false };
        fake.Admins.Add((owner, mine));
        h.Scene.RegisterModuleInterface<IExperienceModule>(fake.Create());

        api.llClearExperiencePermissions(agent.ToString());

        Assert.Equal(new[] { (agent, mine) }, fake.Forgotten);
    }

    public interface IConsentModule : IExperienceConsentModule, IRegionExperienceModule { }

    /// <summary>The avatar's block is its own: with a module that can look and forget in one step, that decides.</summary>
    [Fact]
    public void ClearingAnExperienceLeavesTheAvatarsOwnBlock()
    {
        using var h = new SchedulerHarness();
        var fake = new FakeModule();
        LSLSystemAPI api = Api(h, AddScriptItem(h.Prim), out UUID owner);
        UUID agent = UUID.Random(), blocked = UUID.Random(), allowed = UUID.Random(), foreign = UUID.Random();
        fake.Permissions[agent] = new Dictionary<UUID, bool> { [blocked] = false, [allowed] = true, [foreign] = true };
        fake.Admins.Add((owner, blocked));
        fake.Admins.Add((owner, allowed));
        h.Scene.RegisterModuleInterface<IExperienceModule>(fake.Create());

        api.llClearExperience(agent.ToString(), blocked.ToString());
        Assert.Empty(fake.Forgotten);
        api.llClearExperiencePermissions(agent.ToString());
        Assert.Equal(new[] { (agent, allowed) }, fake.Forgotten);

        var cleared = new List<(UUID, UUID, UUID)>();
        UUID region = h.Scene.RegionInfo.RegionID;
        h.Scene.UnregisterModuleInterface(h.Scene.RequestModuleInterface<IExperienceModule>());
        h.Scene.RegisterModuleInterface<IExperienceModule>(Fake<IConsentModule>.Create((m, a) =>
        {
            switch (m.Name)
            {
                case "IsExperienceAdmin": return a.Length == 3 && (UUID)a[0] == region && fake.Admins.Contains(((UUID)a[1], (UUID)a[2]));
                case "FetchExperiencePermissions": return fake.Permissions[(UUID)a[0]];
                case "ForgetUnlessBlocked": cleared.Add(((UUID)a[0], (UUID)a[1], (UUID)a[2])); return true;
                default: return null;
            }
        }));
        api.llClearExperiencePermissions(agent.ToString());
        Assert.Equal(new[] { (region, agent, blocked), (region, agent, allowed) }, cleared);
        Assert.Single(fake.Forgotten);
    }

    [Fact]
    public void PermissionsThatCannotBeReadAreNone()
    {
        using var h = new SchedulerHarness();
        LSLSystemAPI api = Api(h, AddScriptItem(h.Prim), out UUID owner);
        h.Scene.RegisterModuleInterface<IExperienceModule>(Fake<IExperienceModule>.Create((m, _) => m.Name switch
        {
            "FetchExperiencePermissions" => throw new InvalidOperationException("no answer"),
            "ForgetExperiencePermissions" => throw new InvalidOperationException("nothing is known to be allowed"),
            "IsExperienceAdmin" => true,
            _ => null
        }));
        Assert.Equal(0, api.llGetExperienceList(owner.ToString()).Length);
        api.llClearExperiencePermissions(owner.ToString());
        api.llClearExperience(owner.ToString(), UUID.Random().ToString());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void LlGetExperienceList_HasTheAllowedKeys_OfAnotherAvatarThoseTheOwnerAdministers(bool ofTheOwner)
    {
        using var h = new SchedulerHarness();
        var fake = new FakeModule();
        UUID itemID = AddScriptItem(h.Prim);
        LSLSystemAPI api = Api(h, itemID, out UUID owner);
        UUID agent = ofTheOwner ? owner : UUID.Random(), mine = UUID.Random(), theirs = UUID.Random(), blocked = UUID.Random();
        fake.Admins.Add((owner, mine));
        fake.Admins.Add((owner, blocked));
        fake.Permissions[agent] = new Dictionary<UUID, bool> { [mine] = true, [theirs] = true, [blocked] = false };
        h.Scene.RegisterModuleInterface<IExperienceModule>(fake.Create());

        LSLList list = api.llGetExperienceList(agent.ToString());

        Assert.Equal(ofTheOwner ? 2 : 1, list.Length);
        Assert.Equal(mine.ToString(), list.GetLSLStringItem(0));
        if (ofTheOwner) Assert.Equal(theirs.ToString(), list.GetLSLStringItem(1));
    }

    [Fact]
    public void LlSetExperienceKey_OnlyAdminOfEnabledExperience()
    {
        using var h = new SchedulerHarness();
        var fake = new FakeModule();
        UUID itemID = AddScriptItem(h.Prim);
        LSLSystemAPI api = Api(h, itemID, out UUID owner);
        UUID experience = UUID.Random();
        h.Scene.RegisterModuleInterface<IExperienceModule>(fake.Create());

        Assert.Equal(0, api.llSetExperienceKey(experience.ToString())); // not an admin
        fake.Admins.Add((owner, experience));
        Assert.Equal(0, api.llSetExperienceKey(experience.ToString())); // disabled
        fake.Enabled.Add(experience);
        Assert.Equal(1, api.llSetExperienceKey(experience.ToString()));
        Assert.Equal(experience, h.Prim.Inventory.GetInventoryItem(itemID).ExperienceID);
    }
}
