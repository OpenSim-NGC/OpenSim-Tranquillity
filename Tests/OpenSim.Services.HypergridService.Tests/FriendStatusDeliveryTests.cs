/* Copyright (c) 2026 PlaySim contributors
 * SPDX-License-Identifier: MPL-2.0
 */
using System.Net;
using System.Net.Sockets;
using System.Text;
using UUID = OpenMetaverse.UUID;
using OpenSim.Services.Connectors.Friends;
using OpenSim.Services.Interfaces;
using Xunit;

namespace OpenSim.Services.HypergridService.Tests;

public class FriendStatusDeliveryTests
{
    [Fact]
    public async Task ARefusedStatusIsRetriedUntilTheRegionAcceptsIt()
    {
        using var portProbe = new TcpListener(IPAddress.Loopback, 0);
        portProbe.Start();
        int port = ((IPEndPoint)portProbe.LocalEndpoint).Port;
        portProbe.Stop();
        string address = $"http://127.0.0.1:{port}/";
        using var listener = new HttpListener();
        listener.Prefixes.Add(address);
        listener.Start();
        var connector = new FriendsSimConnector();
        var region = new GridRegion { ServerURI = address };
        UUID user = UUID.Random();
        string friend = UUID.Random().ToString();
        Assert.True(connector.StatusNotify(region, user, friend, true));
        foreach (bool accepted in new[] { false, true })
        {
            var context = await listener.GetContextAsync().WaitAsync(TimeSpan.FromSeconds(12), TestContext.Current.CancellationToken);
            using var reader = new StreamReader(context.Request.InputStream);
            string body = await reader.ReadToEndAsync(TestContext.Current.CancellationToken);
            Assert.Contains(user.ToString(), body);
            Assert.Contains(friend, body);
            byte[] reply = Encoding.UTF8.GetBytes($"<ServerResponse><RESULT>{accepted}</RESULT></ServerResponse>");
            context.Response.Close(reply, false);
        }
    }
}
