/*
 * Copyright (c) 2025, Tranquillity - OpenSimulator NGC
 * Utopia Skye LLC
 *
 * This Source Code Form is subject to the terms of the
 * Mozilla Public License, v. 2.0. If a copy of the MPL was not distributed
 * with this file, You can obtain one at http://mozilla.org/MPL/2.0/.
 */

using OpenMetaverse;
using OpenMetaverse.Packets;
using OpenSim.Framework;
using OpenSim.Framework.Monitoring;
using OpenSim.Region.Framework.Scenes;
using OpenSim.Tests.Common;
using Xunit;

namespace OpenSim.Region.ClientStack.LindenUDP.Tests;

/// <summary>
/// A search module answers a client's search by asking a search service, and one that does not answer keeps it waiting
/// for the whole HTTP timeout. The client's other packets waited behind it, the logout among them, and the map's land
/// sales and events were asked for on the thread that takes in the packets of every client in the region.
/// </summary>
public class SearchPacketQueueTests : OpenSimTestCase
{
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(20);

    private readonly ManualResetEventSlim m_searching = new();
    private readonly ManualResetEventSlim m_answer = new();
    private readonly Scene m_scene;
    private readonly LLClientView m_client;

    public SearchPacketQueueTests()
    {
        Util.FireAndForgetMethod = FireAndForgetMethod.QueueUserWorkItem;
        StatsManager.SimExtraStats = new SimExtraStatsCollector();
        m_scene = new SceneHelpers().SetupScene("search", UUID.Random(), 7730, 7730);
        TestLLUDPServer udp = ClientStackHelpers.AddUdpServer(m_scene);
        UUID agent = UUID.Random();
        ClientStackHelpers.AddChildClient(m_scene, udp, agent, UUID.Random(), 734652);
        ScenePresence sp = null;
        Assert.True(SpinWait.SpinUntil(() => (sp = m_scene.GetScenePresence(agent)) is not null, Patience), "the client did not connect");
        m_client = (LLClientView)sp.ControllingClient;
    }

    public override void Dispose()
    {
        m_answer.Set();
        m_client.Close();
        Util.FireAndForgetMethod = Util.DefaultFireAndForgetMethod;
        base.Dispose();
    }

    // The search service that does not answer until it is told to, by Dispose at the latest
    private void Search()
    {
        m_searching.Set();
        m_answer.Wait();
    }

    public static TheoryData<PacketType> Searches => new()
    {
        PacketType.DirFindQuery, PacketType.DirPlacesQuery, PacketType.DirClassifiedQuery, PacketType.DirLandQuery,
        PacketType.DirPopularQuery, PacketType.EventInfoRequest, PacketType.MapItemRequest
    };

    [Theory]
    [MemberData(nameof(Searches))]
    public void ALogoutDoesNotWaitForASearch(PacketType search)
    {
        m_client.OnDirFindQuery += (_, _, _, _, _) => Search();
        m_client.OnDirPlacesQuery += (_, _, _, _, _, _, _) => Search();
        m_client.OnDirClassifiedQuery += (_, _, _, _, _, _) => Search();
        m_client.OnDirLandQuery += (_, _, _, _, _, _, _) => Search();
        m_client.OnDirPopularQuery += (_, _, _) => Search();
        m_client.OnEventInfoRequest += (_, _) => Search();
        m_client.OnMapItemRequest += (_, _, _, _, _, _) => Search();
        using ManualResetEventSlim loggedOut = new();
        m_client.OnLogout += _ => loggedOut.Set();

        // On a thread of its own, as the region's packets are: before, the map's request came back only with the answer
        Task takesIn = Task.Run(() => m_client.ProcessInPacket(SearchPacket(search)));
        Assert.True(m_searching.Wait(Patience), "the search was not asked for");
        Assert.True(takesIn.Wait(TimeSpan.FromSeconds(5)), "the region's packets waited for the search");

        m_client.ProcessInPacket(new LogoutRequestPacket());
        Assert.True(loggedOut.Wait(TimeSpan.FromSeconds(5)), "the logout waited for the search");
        Assert.False(m_answer.IsSet);
    }

    /// <summary>The avatars on the map come from the region itself, and are answered while a search is still waiting.</summary>
    [Fact]
    public void TheAvatarsOnTheMapDoNotWaitForASearch()
    {
        List<uint> asked = new();
        m_client.OnDirFindQuery += (_, _, _, _, _) => Search();
        m_client.OnMapItemRequest += (_, _, _, _, itemType, _) => { lock (asked) asked.Add(itemType); };

        m_client.ProcessInPacket(SearchPacket(PacketType.DirFindQuery));
        Assert.True(m_searching.Wait(Patience), "the search was not asked for");
        m_client.ProcessInPacket(MapItems(GridItemType.AgentLocations));
        lock (asked)
            Assert.Equal(new[] { (uint)GridItemType.AgentLocations }, asked);
    }

    [Fact]
    public void ASearchAnsweredAfterTheClientLeftHarmsNothing()
    {
        using ManualResetEventSlim answered = new();
        m_client.OnDirPopularQuery += (client, queryID, _) =>
        {
            Search();
            client.SendDirPopularReply(queryID, new[] { new DirPopularReplyData { name = "place" } });
            client.SendAgentAlertMessage("Unable to search at this time.", false);
            answered.Set();
        };
        m_client.ProcessInPacket(SearchPacket(PacketType.DirPopularQuery));
        Assert.True(m_searching.Wait(Patience), "the search was not asked for");

        m_client.Close();
        m_answer.Set();

        Assert.True(answered.Wait(Patience), "the answer to a client that left threw");
        Assert.True(SpinWait.SpinUntil(() => m_client.m_searchPacketProcess.Workers == 0, Patience), "the search kept its thread");
    }

    /// <summary>
    /// The map's requests come from the region's packet thread, which must not meet the queue of a client that is being
    /// closed as it is taken away.
    /// </summary>
    [Fact]
    public void ARequestThatMeetsTheClosingOfItsQueueIsDropped()
    {
        for (int i = 0; i < 3000; i++)
        {
            JobEngine queue = new("test", "test", 0);
            queue.Start();
            using Barrier together = new(2);
            Task stop = Task.Run(() => { together.SignalAndWait(); queue.Stop(); });
            together.SignalAndWait();
            for (int j = 0; j < 20; j++)
                queue.QueueJob("job", () => { });
            stop.Wait();
            Assert.False(queue.QueueJob("job", () => { }));
        }
    }

    private static Packet SearchPacket(PacketType type) => type switch
    {
        PacketType.DirFindQuery => new DirFindQueryPacket { QueryData = new() { QueryText = Utils.StringToBytes("text") } },
        PacketType.DirPlacesQuery => new DirPlacesQueryPacket
            { QueryData = new() { QueryText = Utils.StringToBytes("text"), SimName = Utils.StringToBytes("") } },
        PacketType.DirClassifiedQuery => new DirClassifiedQueryPacket { QueryData = new() { QueryText = Utils.StringToBytes("text") } },
        PacketType.MapItemRequest => MapItems(GridItemType.LandForSale),
        _ => Packet.BuildPacket(type)
    };

    private static MapItemRequestPacket MapItems(GridItemType type)
        => new() { RequestData = new() { ItemType = (uint)type } };
}
