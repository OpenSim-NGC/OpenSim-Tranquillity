/*
 * Copyright (c) 2025, Tranquillity - OpenSimulator NGC
 * Utopia Skye LLC
 *
 * This Source Code Form is subject to the terms of the
 * Mozilla Public License, v. 2.0. If a copy of the MPL was not distributed
 * with this file, You can obtain one at http://mozilla.org/MPL/2.0/.
 */

using OpenSim.Framework;
using OpenSim.Region.CoreModules.Framework.InventoryAccess;
using OpenSim.Region.CoreModules.World.Permissions;
using OpenSim.Region.Framework.Interfaces;
using OpenSim.Tests.Common;
using FriendInfo = OpenSim.Services.Interfaces.FriendInfo;
using PermissionMask = OpenSim.Framework.PermissionMask;

namespace OpenSim.Region.Framework.Scenes.Tests;

/// <summary>
/// A friend the owner has granted the right to modify their objects may delete them, as they may edit and move
/// them, and may take them when they are transferable, as in Second Life. A taken object gets the next owner
/// permissions; a deleted one goes to the owner's Lost And Found. The grant is the one the owner gave the acting
/// friend.
/// </summary>
public class FriendObjectRightsTests : OpenSimTestCase
{
    private static readonly UUID Owner = TestHelpers.ParseTail(0x1);
    private static readonly UUID Friend = TestHelpers.ParseTail(0x2);
    private const uint NextOwnerMask = (uint)(PermissionMask.Copy | PermissionMask.Transfer | PermissionMask.Move);
    private const uint NoTransfer = (uint)(PermissionMask.All & ~PermissionMask.Transfer);

    private sealed class Rig
    {
        public readonly TestScene Scene = new SceneHelpers().SetupScene();
        public readonly StubFriends Friends = new();
        public readonly SceneObjectGroup Sog;
        public readonly ScenePresence Sp;

        public Rig(uint ownerMask = (uint)PermissionMask.All)
        {
            IConfigSource config = new IniConfigSource();
            config.AddConfig("Startup").Set("serverside_object_permissions", true);
            config.AddConfig("Modules").Set("InventoryAccessModule", "BasicInventoryAccessModule");
            SceneHelpers.SetupSceneModules(Scene, config,
                new object[] { new DefaultPermissionsModule(), new BasicInventoryAccessModule() });
            Scene.RegisterModuleInterface<IFriendsModule>(Friends);
            Scene.SceneObjectGroupDeleter.Enabled = false;

            UserAccountHelpers.CreateUserWithInventory(Scene, Owner);
            UserAccountHelpers.CreateUserWithInventory(Scene, Friend);

            Sog = SceneHelpers.AddSceneObject(Scene, 2, Owner, "part", 0x10);
            foreach (SceneObjectPart part in Sog.Parts)
            {
                part.BaseMask = ownerMask;
                part.OwnerMask = ownerMask;
                part.NextOwnerMask = NextOwnerMask;
            }
            Sog.InvalidateDeepEffectivePerms();

            Sp = SceneHelpers.AddScenePresence(Scene, Friend);
        }

        public void DeRez(DeRezAction action)
        {
            Scene.DeRezObjects(Sp.ControllingClient, new List<uint> { Sog.LocalId }, UUID.Zero, action, UUID.Zero);
            Scene.SceneObjectGroupDeleter.InventoryDeQueueAndDelete();
        }

        public List<InventoryItemBase> Items(UUID user, FolderType type)
        {
            InventoryFolderBase folder = Scene.InventoryService.GetFolderForType(user, type);
            Assert.NotNull(folder);
            return Scene.InventoryService.GetFolderItems(user, folder.ID);
        }

        public UUID ChildID => Sog.Parts.First(p => p != Sog.RootPart).UUID;
    }

    [Fact]
    public void CanDeleteObject_FriendWithModifyGrant_Allowed()
    {
        Rig r = new();
        r.Friends.Grant(Friend, Owner, (int)FriendRights.CanModifyObjects);

        Assert.True(r.Scene.Permissions.CanEditObject(r.Sog, r.Sp.ControllingClient), "edit");
        Assert.True(r.Scene.Permissions.CanDeleteObject(r.Sog, r.Sp.ControllingClient),
            "a friend with the owner's modify grant cannot delete the object");
    }

    [Fact]
    public void CanDeleteObjectByIDs_FriendWithModifyGrantOnChildPrim_Allowed()
    {
        Rig r = new();
        r.Friends.Grant(Friend, Owner, (int)FriendRights.CanModifyObjects);

        Assert.True(r.Scene.Permissions.CanDeleteObject(r.Sog.UUID, Friend),
            "a friend with the owner's modify grant cannot delete the object by its id");
        Assert.True(r.Scene.Permissions.CanDeleteObject(r.ChildID, Friend),
            "a friend with the owner's modify grant cannot delete the object by a child prim's id");
    }

    [Fact]
    public void CanTakeObject_FriendWithModifyGrantOnTransferableObject_Allowed()
    {
        Rig r = new();
        r.Friends.Grant(Friend, Owner, (int)FriendRights.CanModifyObjects);

        Assert.True(r.Scene.Permissions.CanTakeObject(r.Sog, r.Sp),
            "a friend with the owner's modify grant cannot take a transferable object");
    }

    [Fact]
    public void CanTakeObject_FriendWithModifyGrantOnNoTransferObject_Refused()
    {
        Rig r = new(NoTransfer);
        r.Friends.Grant(Friend, Owner, (int)FriendRights.CanModifyObjects);

        Assert.True(r.Scene.Permissions.CanDeleteObject(r.Sog, r.Sp.ControllingClient), "delete");
        Assert.False(r.Scene.Permissions.CanTakeObject(r.Sog, r.Sp),
            "a friend with the owner's modify grant can take a no-transfer object");
    }

    [Fact]
    public void Take_FriendWithModifyGrant_ObjectGoesToTheFriendWithNextOwnerPermissions()
    {
        Rig r = new();
        r.Friends.Grant(Friend, Owner, (int)FriendRights.CanModifyObjects);

        r.DeRez(DeRezAction.Take);

        Assert.True(r.Sog.IsDeleted, "the friend's take left the object in the region");
        InventoryItemBase item = Assert.Single(r.Items(Friend, FolderType.Object));
        Assert.Equal(Friend, item.Owner);
        Assert.Equal(0u, item.CurrentPermissions & (uint)PermissionMask.Modify);
        Assert.NotEqual(0u, item.CurrentPermissions & (uint)PermissionMask.Transfer);
        Assert.NotEqual(0u, item.Flags & (uint)InventoryItemFlags.ObjectSlamPerm);
    }

    [Fact]
    public void Take_FriendWithModifyGrantOnNoTransferObject_LeavesIt()
    {
        Rig r = new(NoTransfer);
        r.Friends.Grant(Friend, Owner, (int)FriendRights.CanModifyObjects);

        r.DeRez(DeRezAction.Take);

        Assert.False(r.Sog.IsDeleted);
        Assert.Empty(r.Items(Friend, FolderType.Object));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Delete_FriendWithModifyGrant_ObjectGoesToTheOwnersLostAndFound(bool useTrashOnDelete)
    {
        Rig r = new();
        r.Scene.m_useTrashOnDelete = useTrashOnDelete;
        r.Friends.Grant(Friend, Owner, (int)FriendRights.CanModifyObjects);

        r.DeRez(DeRezAction.Delete);

        Assert.True(r.Sog.IsDeleted, "the friend's delete left the object in the region");
        InventoryItemBase item = Assert.Single(r.Items(Owner, FolderType.LostAndFound));
        Assert.Equal(Owner, item.Owner);
        Assert.Empty(r.Items(Friend, FolderType.Object));
    }

    [Theory]
    [InlineData(0)]
    [InlineData((int)FriendRights.CanSeeOnline)]
    [InlineData((int)FriendRights.CanSeeOnMap)]
    public void DeleteAndTake_FriendWithoutModifyGrant_Refused(int rights)
    {
        Rig r = new();
        r.Friends.Grant(Friend, Owner, rights);

        Assert.False(r.Scene.Permissions.CanDeleteObject(r.Sog, r.Sp.ControllingClient));
        Assert.False(r.Scene.Permissions.CanDeleteObject(r.Sog.UUID, Friend));
        Assert.False(r.Scene.Permissions.CanDeleteObject(r.ChildID, Friend));
        Assert.False(r.Scene.Permissions.CanTakeObject(r.Sog, r.Sp));
    }

    // The grant runs one way: the owner granting a friend rights gives the owner nothing over the friend's objects.
    [Fact]
    public void DeleteAndTake_GrantGivenByTheActorNotTheOwner_Refused()
    {
        Rig r = new();
        r.Friends.Grant(Owner, Friend, (int)FriendRights.CanModifyObjects);

        Assert.False(r.Scene.Permissions.CanDeleteObject(r.Sog, r.Sp.ControllingClient));
        Assert.False(r.Scene.Permissions.CanDeleteObject(r.Sog.UUID, Friend));
        Assert.False(r.Scene.Permissions.CanTakeObject(r.Sog, r.Sp));
    }

    /// <summary>Rights by (user, friend who granted them), as GetRightsGrantedByFriend reads them.</summary>
    private sealed class StubFriends : IFriendsModule
    {
        private readonly Dictionary<(UUID, UUID), int> m_rights = new();

        public void Grant(UUID user, UUID grantedBy, int rights) => m_rights[(user, grantedBy)] = rights;

        public int GetRightsGrantedByFriend(UUID userID, UUID friendID)
            => m_rights.TryGetValue((userID, friendID), out int rights) ? rights : 0;

        public bool AreFriendsCached(UUID userID) => false;
        public FriendInfo[] GetFriendsFromCache(UUID userID) => [];
        public void AddFriendship(IClientAPI client, UUID friendID) { }
        public void RemoveFriendship(IClientAPI client, UUID exFriendID) { }
        public void GrantRights(IClientAPI remoteClient, UUID friendID, int perms) { }
        public void IsNowRoot(ScenePresence sp) { }
        public bool SendFriendsOnlineIfNeeded(IClientAPI client) => false;
        public bool IsFriendOnline(UUID userID, UUID friendID) => false;
        public void CacheFriendsOnline(UUID userID, List<UUID> friendsOnline, bool online) { }
        public void CacheFriendOnline(UUID userID, UUID friendOnline, bool online) { }
        public List<UUID> GetCachedFriendsOnline(UUID userID) => [];
        public bool IsFriend(UUID userID, UUID friendID) => false;
    }
}
