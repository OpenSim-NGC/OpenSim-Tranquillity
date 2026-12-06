/*
 * Copyright (c) 2025, Tranquillity - OpenSimulator NGC
 * Utopia Skye LLC
 *
 * This Source Code Form is subject to the terms of the
 * Mozilla Public License, v. 2.0. If a copy of the MPL was not distributed
 * with this file, You can obtain one at http://mozilla.org/MPL/2.0/.
 */

using Nini.Config;
using OpenMetaverse;
using OpenSim.Framework;
using OpenSim.Region.CoreModules.World.Permissions;
using OpenSim.Tests.Common;

namespace OpenSim.Region.Framework.Scenes.Tests;

/// <summary>
/// The object flags a viewer is sent for a prim deeded to a group. The viewer shows a prim as group owned when
/// ObjectGroupOwned is set.
/// </summary>
public class GroupOwnedClientFlagsTests : OpenSimTestCase
{
    private static readonly UUID Creator = TestHelpers.ParseTail(0x1);
    private static readonly UUID Member = TestHelpers.ParseTail(0x2);
    private static readonly UUID Stranger = TestHelpers.ParseTail(0x3);
    private static readonly UUID Group = TestHelpers.ParseTail(0x100);

    private static TestScene NewScene()
    {
        TestScene scene = new SceneHelpers().SetupScene();
        IConfigSource config = new IniConfigSource();
        config.AddConfig("Startup").Set("serverside_object_permissions", true);
        SceneHelpers.SetupSceneModules(scene, config, new object[] { new DefaultPermissionsModule() });
        return scene;
    }

    private static SceneObjectPart AddPrim(TestScene scene, UUID owner, UUID group)
    {
        SceneObjectGroup sog = SceneHelpers.AddSceneObject(scene, "prim", Creator);
        sog.SetOwner(owner, group);
        return sog.RootPart;
    }

    [Fact]
    public void GenerateClientFlags_GroupMemberAndDeededPrim_SetsObjectGroupOwned()
    {
        TestScene scene = NewScene();
        SceneObjectPart part = AddPrim(scene, Group, Group);
        ScenePresence sp = SceneHelpers.AddScenePresence(scene, Member);
        ((TestClient)sp.ControllingClient).GroupMemberships[Group] = 0;

        uint flags = scene.Permissions.GenerateClientFlags(part, sp);

        Assert.True((flags & (uint)PrimFlags.ObjectGroupOwned) != 0,
            $"a member's flags for a deeded prim lack ObjectGroupOwned: 0x{flags:x}");
        Assert.True((flags & (uint)PrimFlags.ObjectAnyOwner) != 0, $"flags 0x{flags:x}");
        Assert.True((flags & (uint)PrimFlags.ObjectYouOwner) == 0,
            $"a member without object powers is not an owner: 0x{flags:x}");
    }

    [Fact]
    public void GenerateClientFlags_MemberWithObjectManipulate_SetsGroupOwnedAndYouOwner()
    {
        TestScene scene = NewScene();
        SceneObjectPart part = AddPrim(scene, Group, Group);
        ScenePresence sp = SceneHelpers.AddScenePresence(scene, Member);
        ((TestClient)sp.ControllingClient).GroupMemberships[Group] = (ulong)GroupPowers.ObjectManipulate;

        uint flags = scene.Permissions.GenerateClientFlags(part, sp);

        Assert.True((flags & (uint)PrimFlags.ObjectGroupOwned) != 0,
            $"a member's flags for a deeded prim lack ObjectGroupOwned: 0x{flags:x}");
        Assert.True((flags & (uint)PrimFlags.ObjectYouOwner) != 0, $"flags 0x{flags:x}");
    }

    [Fact]
    public void GenerateClientFlags_NonMemberAndDeededPrim_LeavesObjectGroupOwnedClear()
    {
        TestScene scene = NewScene();
        SceneObjectPart part = AddPrim(scene, Group, Group);
        ScenePresence sp = SceneHelpers.AddScenePresence(scene, Stranger);

        uint flags = scene.Permissions.GenerateClientFlags(part, sp);

        Assert.True((flags & (uint)PrimFlags.ObjectGroupOwned) == 0, $"flags 0x{flags:x}");
    }

    [Fact]
    public void GenerateClientFlags_MemberAndPrimSharedWithGroup_LeavesObjectGroupOwnedClear()
    {
        TestScene scene = NewScene();
        SceneObjectPart part = AddPrim(scene, Creator, Group);
        ScenePresence sp = SceneHelpers.AddScenePresence(scene, Member);
        ((TestClient)sp.ControllingClient).GroupMemberships[Group] = (ulong)GroupPowers.ObjectManipulate;

        uint flags = scene.Permissions.GenerateClientFlags(part, sp);

        Assert.True((flags & (uint)PrimFlags.ObjectGroupOwned) == 0, $"flags 0x{flags:x}");
    }

    // The flag says who owns the prim, so a handler cannot set it on a prim its group does not own.
    [Fact]
    public void GenerateClientFlags_HandlerSetsGroupOwnedOnPrimNotDeeded_FlagIsMasked()
    {
        TestScene scene = new SceneHelpers().SetupScene();
        SceneObjectPart part = AddPrim(scene, Creator, Group);
        ScenePresence sp = SceneHelpers.AddScenePresence(scene, Member);
        scene.Permissions.OnGenerateClientFlags += (_, _, cur) => cur | (uint)PrimFlags.ObjectGroupOwned;

        uint flags = scene.Permissions.GenerateClientFlags(part, sp);

        Assert.True((flags & (uint)PrimFlags.ObjectGroupOwned) == 0, $"flags 0x{flags:x}");
    }
}
