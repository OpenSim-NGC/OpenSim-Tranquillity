/* Copyright (c) 2026 Legion Builds
 *
 * This Source Code Form is subject to the terms of the Mozilla Public
 * License, v. 2.0. If a copy of the MPL was not distributed with this
 * file, You can obtain one at https://mozilla.org/MPL/2.0/.
 */

using System.Reflection;
using System.Runtime.CompilerServices;
using OpenMetaverse;
using OpenSim.Services.Connectors.Friends;
using OpenSim.Services.Interfaces;
using Xunit;
using FriendInfo = OpenSim.Services.Interfaces.FriendInfo;
using GridRegion = OpenSim.Services.Interfaces.GridRegion;

namespace OpenSim.Services.HypergridService.Tests;

/// <summary>
/// When a resident of another grid ends a Hypergrid friendship, their grid asks this grid's
/// <see cref="HGFriendsService.DeleteFriendship"/> to delete it here too. A resident of this grid who is
/// online is told at once, through the region they are in, as when a friend on this grid ends a friendship.
/// </summary>
public class HGFriendshipDeleteNotifyTests
{
    private const string Secret = "a1b2c3d4";

    private static readonly UUID ForeignUser = new("11111111-1111-1111-1111-111111111111");
    private static readonly UUID LocalUser = new("22222222-2222-2222-2222-222222222222");
    private static readonly UUID LocalRegion = new("33333333-3333-3333-3333-333333333333");

    // The service keeps its services in static fields, so every test here sets all of them.
    private sealed class Wiring : HGFriendsService
    {
        private Wiring() : base(null, null, null) { }

        public static HGFriendsService Service(IFriendsService friends, IPresenceService presence, IGridService grid,
            FriendsSimConnector gridSimConn, IFriendsSimConnector localSimConn)
        {
            m_FriendsService = friends;
            m_PresenceService = presence;
            m_GridService = grid;
            m_FriendsSimConnector = gridSimConn;
            m_FriendsLocalSimConnector = localSimConn;
            // the constructor would read the configuration; every service it needs is set above
            return (HGFriendsService)RuntimeHelpers.GetUninitializedObject(typeof(HGFriendsService));
        }
    }

    private sealed class RecordingSimConnector : FriendsSimConnector
    {
        public readonly List<(GridRegion Region, UUID From, UUID To)> Terminated = new();

        public override bool FriendshipTerminated(GridRegion region, UUID userID, UUID friendID)
        {
            Terminated.Add((region, userID, friendID));
            return true;
        }
    }

    // DispatchProxy needs a public, unsealed proxy type.
    public class Stub : DispatchProxy
    {
        private Func<string, object[], object> m_answer;

        public static T Create<T>(Func<string, object[], object> answer) where T : class
        {
            T proxy = Create<T, Stub>();
            ((Stub)(object)proxy).m_answer = answer;
            return proxy;
        }

        protected override object Invoke(MethodInfo targetMethod, object[] args)
        {
            object result = m_answer(targetMethod.Name, args);
            if (result != null || targetMethod.ReturnType == typeof(void))
                return result;
            return targetMethod.ReturnType.IsValueType ? Activator.CreateInstance(targetMethod.ReturnType) : null;
        }
    }

    // The local user's side of the friendship, as the foreign grid's friend offer stored it.
    private static IFriendsService FriendsWithForeignUser(List<string> deleted) => Stub.Create<IFriendsService>((name, args) =>
    {
        switch (name)
        {
            case "GetFriends" when args[0].ToString() == LocalUser.ToString():
                return new[] { new FriendInfo
                {
                    PrincipalID = LocalUser,
                    Friend = ForeignUser + ";http://other.example:8002/;Foreign User;" + Secret,
                    MyFlags = 1,
                    TheirFlags = 1
                } };
            case "GetFriends":
                return Array.Empty<FriendInfo>();
            case "Delete":
                deleted.Add(args[0] + " " + args[1]);
                return true;
        }
        return null;
    });

    private static IPresenceService Presence(bool localUserOnline) => Stub.Create<IPresenceService>((name, args) =>
        name == "GetAgents" && localUserOnline && ((string[])args[0]).Contains(LocalUser.ToString())
            ? new[] { new PresenceInfo { UserID = LocalUser.ToString(), RegionID = LocalRegion } }
            : name == "GetAgents" ? Array.Empty<PresenceInfo>() : null);

    private static readonly GridRegion Region = new() { RegionID = LocalRegion, RegionName = "Home", ServerURI = "http://region.example:9000/" };

    private static IGridService Grid() => Stub.Create<IGridService>((name, args) =>
        name == "GetRegionByUUID" && (UUID)args[1] == LocalRegion ? Region : null);

    private static FriendInfo DeleteRequest() => new() { PrincipalID = LocalUser, Friend = ForeignUser.ToString() };

    [Fact]
    public void OnlineLocalUserIsToldThroughTheirRegion()
    {
        List<string> deleted = new();
        RecordingSimConnector sims = new();
        HGFriendsService service = Wiring.Service(FriendsWithForeignUser(deleted), Presence(localUserOnline: true), Grid(), sims, null);

        Assert.True(service.DeleteFriendship(DeleteRequest(), Secret));

        Assert.Equal(2, deleted.Count);
        var call = Assert.Single(sims.Terminated);
        Assert.Same(Region, call.Region);
        Assert.Equal(ForeignUser, call.From);
        Assert.Equal(LocalUser, call.To);
    }

    [Fact]
    public void OfflineLocalUserIsNotSentAnything()
    {
        List<string> deleted = new();
        RecordingSimConnector sims = new();
        HGFriendsService service = Wiring.Service(FriendsWithForeignUser(deleted), Presence(localUserOnline: false), Grid(), sims, null);

        Assert.True(service.DeleteFriendship(DeleteRequest(), Secret));

        Assert.Equal(2, deleted.Count);
        Assert.Empty(sims.Terminated);
    }

    [Fact]
    public void WrongSecretDeletesNothingAndTellsNobody()
    {
        List<string> deleted = new();
        RecordingSimConnector sims = new();
        HGFriendsService service = Wiring.Service(FriendsWithForeignUser(deleted), Presence(localUserOnline: true), Grid(), sims, null);

        Assert.False(service.DeleteFriendship(DeleteRequest(), "wrong"));

        Assert.Empty(deleted);
        Assert.Empty(sims.Terminated);
    }

    [Fact]
    public void StandaloneTellsTheLocalFriendsModule()
    {
        List<string> deleted = new();
        RecordingSimConnector sims = new();
        List<(UUID From, UUID To)> told = new();
        IFriendsSimConnector friendsModule = Stub.Create<IFriendsSimConnector>((name, args) =>
        {
            if (name == "LocalFriendshipTerminated")
            {
                told.Add(((UUID)args[0], (UUID)args[1]));
                return true;
            }
            return null;
        });
        HGFriendsService service = Wiring.Service(FriendsWithForeignUser(deleted), Presence(localUserOnline: true), Grid(), sims, friendsModule);

        Assert.True(service.DeleteFriendship(DeleteRequest(), Secret));

        Assert.Equal((ForeignUser, LocalUser), Assert.Single(told));
        Assert.Empty(sims.Terminated);
    }
}
