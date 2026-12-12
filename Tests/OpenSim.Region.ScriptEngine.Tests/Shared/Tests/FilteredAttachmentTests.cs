/* Copyright (c) 2026 Tranquillity contributors
 *
 * This Source Code Form is subject to the terms of the Mozilla Public
 * License, v. 2.0. If a copy of the MPL was not distributed with this
 * file, You can obtain one at https://mozilla.org/MPL/2.0/.
 */

using System.Reflection;
using Nini.Config;
using OpenMetaverse;
using OpenSim.Framework;
using OpenSim.Region.Framework.Interfaces;
using OpenSim.Region.Framework.Scenes;
using OpenSim.Region.ScriptEngine.Shared.Api;
using OpenSim.Services.Interfaces;
using OpenSim.Tests.Common;
using static OpenSim.Region.ScriptEngine.Shared.ScriptBase.ScriptBaseClass;
using LslList = OpenSim.Region.ScriptEngine.Shared.LSL_Types.list;

namespace OpenSim.Region.ScriptEngine.Shared.Tests;

public class FilteredAttachmentTests
{
    public class Experience : DispatchProxy
    {
        public bool Enabled = true;
        public bool Accepted = true;
        protected override object? Invoke(MethodInfo? method, object?[]? args) => method!.Name switch
        {
            nameof(IExperienceModule.IsExperienceEnabled) => Enabled,
            nameof(IExperienceModule.GetExperiencePermission) => Accepted ? ExperiencePermission.Allowed : ExperiencePermission.None,
            _ => throw new NotSupportedException(method.Name)
        };
    }

    private readonly Scene scene = new SceneHelpers().SetupScene();
    private readonly TaskInventoryItem script = new() { ExperienceID = UUID.Random() };
    private readonly LSL_Api api = new();
    private readonly ScenePresence avatar;
    private readonly Experience experience;

    public FilteredAttachmentTests()
    {
        var module = DispatchProxy.Create<IExperienceModule, Experience>();
        experience = (Experience)(object)module;
        scene.RegisterModuleInterface(module);
        var config = new IniConfigSource();
        config.AddConfig("XEngine").Set("Enabled", true);
        var engine = new MockScriptEngine();
        engine.Initialise(config);
        engine.AddRegion(scene);
        avatar = SceneHelpers.AddScenePresence(scene, UUID.Random());
        api.Initialize(engine, SceneHelpers.AddSceneObject(scene).RootPart, script);
    }

    private string Wear(uint point, UUID experienceId)
    {
        var group = SceneHelpers.AddSceneObject(scene, "attachment", avatar.UUID);
        group.AttachmentPoint = point;
        group.AttachedAvatar = avatar.UUID;
        group.IsAttachment = true;
        avatar.AddAttachment(group);
        group.RootPart.Inventory.AddInventoryItem(new TaskInventoryItem {
            ItemID = UUID.Random(), Name = "script", InvType = (int)InventoryType.LSL,
            Type = (int)AssetType.LSLText, ExperienceID = experienceId
        }, false);
        return group.UUID.ToString();
    }

    private string[] Query(params object[] options) =>
        api.llGetAttachedListFiltered(avatar.UUID.ToString(), new LslList(options)).Data.Select(x => x.ToString()!).ToArray();

    [Fact]
    public void FiltersPublicPointsInAttachmentOrder()
    {
        var chest = Wear(ATTACH_CHEST, UUID.Zero);
        Wear(ATTACH_HUD_TOP_LEFT, script.ExperienceID);
        var hand = Wear(ATTACH_RHAND, UUID.Zero);
        Assert.Equal(new[] { chest, hand }, Query());
        Assert.Equal(new[] { hand }, Query(FILTER_INCLUDE, ATTACH_RHAND));
        Assert.Equal(new[] { chest, hand }, Query(FILTER_INCLUDE, ATTACH_RHAND, FILTER_INCLUDE, ATTACH_CHEST));
    }

    [Fact]
    public void OnlyAnActiveAcceptedExperienceCanFindItsOwnHud()
    {
        scene.RegionInfo.EstateSettings.AllowedExperiences = new[] { script.ExperienceID };
        var mine = Wear(ATTACH_HUD_TOP_LEFT, script.ExperienceID);
        Wear(ATTACH_HUD_TOP_LEFT, UUID.Random());
        object[] options = { FILTER_FLAGS, FILTER_FLAG_HUDS, FILTER_INCLUDE, ATTACH_ANY_HUD };
        Assert.Equal(new[] { mine }, Query(options));
        experience.Accepted = false;
        Assert.Empty(Query(options));
        experience.Accepted = true;
        experience.Enabled = false;
        Assert.Empty(Query(options));
    }

    [Fact]
    public void UnknownAvatarReturnsTheScriptSentinel()
    {
        Assert.Equal("NOT FOUND", Assert.Single(api.llGetAttachedListFiltered(UUID.Random().ToString(), new LslList()).Data).ToString());
    }
}
