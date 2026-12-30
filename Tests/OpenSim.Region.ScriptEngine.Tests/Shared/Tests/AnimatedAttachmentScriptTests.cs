/* Copyright (c) 2026 Legion Builds
 *
 * This Source Code Form is subject to the terms of the Mozilla Public
 * License, v. 2.0. If a copy of the MPL was not distributed with this
 * file, You can obtain one at https://mozilla.org/MPL/2.0/.
 */

using Nini.Config;
using OpenMetaverse;
using OpenSim.Framework;
using OpenSim.Region.CoreModules.Avatar.Attachments;
using OpenSim.Region.CoreModules.Framework.InventoryAccess;
using OpenSim.Region.Framework.Scenes;
using OpenSim.Region.ScriptEngine.Shared.Api;
using OpenSim.Tests.Common;
using static OpenSim.Region.ScriptEngine.Shared.ScriptBase.ScriptBaseClass;
using LslList = OpenSim.Region.ScriptEngine.Shared.LSL_Types.list;

namespace OpenSim.Region.ScriptEngine.Shared.Tests;

/// <summary>Scripts and the number of animated mesh objects an avatar may wear ([Attachments] MaxAnimatedAttachments).</summary>
public class AnimatedAttachmentScriptTests : OpenSimTestCase
{
    private readonly Scene scene = new SceneHelpers().SetupScene();
    private readonly MockScriptEngine engine = new();
    private readonly ScenePresence avatar;

    public AnimatedAttachmentScriptTests()
    {
        var config = new IniConfigSource();
        config.AddConfig("XEngine").Set("Enabled", true);
        config.AddConfig("Modules").Set("InventoryAccessModule", "BasicInventoryAccessModule");
        config.AddConfig("Attachments").Set("MaxAnimatedAttachments", 4);
        SceneHelpers.SetupSceneModules(scene, config, new AttachmentsModule(), new BasicInventoryAccessModule());
        engine.Initialise(config);
        engine.AddRegion(scene);
        avatar = SceneHelpers.AddScenePresence(scene, UUID.Random());
    }

    private SceneObjectGroup Mesh(bool animated, UUID owner)
    {
        SceneObjectGroup group = SceneHelpers.AddSceneObject(scene, "mesh", owner);
        group.RootPart.Shape.SculptEntry = true;
        group.RootPart.Shape.SculptType = (byte)SculptType.Mesh;
        group.RootPart.Shape.SculptTexture = UUID.Random();
        group.RootPart.Shape.AnimeshEnabled = animated;
        return group;
    }

    private SceneObjectGroup Worn(bool animated)
    {
        SceneObjectGroup group = Mesh(animated, avatar.UUID);
        Assert.True(scene.AttachmentsModule.AttachObject(avatar, group, (uint)AttachmentPoint.Chest, true, false, true, UUID.Zero));
        return group;
    }

    private LSL_Api Api(SceneObjectGroup group, TaskInventoryItem? script = null)
    {
        var api = new LSL_Api();
        api.Initialize(engine, group.RootPart, script ?? new TaskInventoryItem());
        return api;
    }

    private static void SetAnimated(LSL_Api api, bool on) => api.llSetPrimitiveParams(new LslList(PRIM_TYPE,
        PRIM_TYPE_SCULPT, UUID.Random().ToString(), PRIM_SCULPT_TYPE_MESH | (on ? PRIM_SCULPT_FLAG_ANIMESH : 0)));

    [Fact]
    public void TheSlotsAreThoseOfTheRegion()
    {
        LSL_Api api = Api(SceneHelpers.AddSceneObject(scene));
        string Get(params object[] details)
            => string.Join(",", api.llGetObjectDetails(avatar.UUID.ToString(), new LslList(details)).Data);
        void Expect(int count, int slots)
        {
            Assert.Equal($"{count}", Get(OBJECT_ANIMATED_COUNT));
            Assert.Equal($"{slots}", Get(OBJECT_ANIMATED_SLOTS_AVAILABLE));
            Assert.Equal($"{count},{slots}", Get(OBJECT_ANIMATED_COUNT, OBJECT_ANIMATED_SLOTS_AVAILABLE));
        }

        Expect(0, 4);
        SceneObjectGroup pet = Worn(true);
        Expect(1, 3);
        // switched off it is an ordinary mesh again
        SetAnimated(Api(pet), false);
        Expect(0, 4);
        for (int worn = 1; worn <= 4; worn++)
        {
            Worn(true);
            Expect(worn, 4 - worn);
        }
    }

    [Fact]
    public void AScriptDoesNotSwitchAWornObjectToAnimatedWithoutASlot()
    {
        SceneObjectGroup worn = Worn(false), pet = Worn(true);
        for (int i = 0; i < 3; i++)
            Worn(true);

        SetAnimated(Api(worn), true);
        Assert.False(worn.IsAnimatedMesh);

        SetAnimated(Api(pet), false);
        SetAnimated(Api(worn), true);
        Assert.True(worn.IsAnimatedMesh);

        SceneObjectGroup ground = Mesh(false, avatar.UUID);
        SetAnimated(Api(ground), true);
        Assert.True(ground.IsAnimatedMesh);
    }

    [Fact]
    public void ATemporaryAttachmentThatIsRefusedKeepsItsOwner()
    {
        for (int i = 0; i < 3; i++)
            Worn(true);
        SceneObjectGroup last = Worn(true);
        UUID owner = UUID.Random();
        SceneObjectGroup demo = Mesh(true, owner);
        var script = new TaskInventoryItem { PermsGranter = avatar.UUID, PermsMask = PERMISSION_ATTACH };

        Api(demo, script).llAttachToAvatarTemp(ATTACH_CHEST);
        Assert.False(demo.IsAttachment);
        Assert.Equal(owner, demo.OwnerID);

        SetAnimated(Api(last), false);
        Api(demo, script).llAttachToAvatarTemp(ATTACH_CHEST);
        Assert.True(demo.IsAttachment);
        Assert.Equal(avatar.UUID, demo.OwnerID);
    }
}
