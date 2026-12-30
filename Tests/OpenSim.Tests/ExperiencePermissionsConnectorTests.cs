/*
 * Copyright (c) 2026, Tranquillity - OpenSimulator NGC
 * Utopia Skye LLC
 *
 * This Source Code Form is subject to the terms of the
 * Mozilla Public License, v. 2.0. If a copy of the MPL was not distributed
 * with this file, You can obtain one at http://mozilla.org/MPL/2.0/.
 */

using System.Net;
using System.Net.Sockets;
using System.Text;
using OpenMetaverse;
using OpenSim.Services.Connectors;

namespace OpenSim.Tests;

/// <summary>An avatar's permissions as the grid server answers them: a failure must not look like an avatar without any.</summary>
public class ExperiencePermissionsConnectorTests
{
    private const string Allowed = "11111111-0000-4000-8000-000000000839", Blocked = "22222222-0000-4000-8000-000000000839";

    [Fact]
    public void ThePermissionsAreRead()
    {
        Dictionary<UUID, bool> permissions = Fetch(200, "<?xml version=\"1.0\"?><ServerResponse>" +
            $"<uuid_0>{Allowed}</uuid_0><perm_0>True</perm_0><uuid_1>{Blocked}</uuid_1><perm_1>False</perm_1></ServerResponse>");

        Assert.Equal(new Dictionary<UUID, bool> { [UUID.Parse(Allowed)] = true, [UUID.Parse(Blocked)] = false }, permissions);
    }

    [Theory]
    [InlineData("<?xml version=\"1.0\"?><ServerResponse />")]
    [InlineData("<ServerResponse></ServerResponse>")]
    public void AnAvatarWithoutPermissionsHasNone(string reply)
    {
        Assert.Empty(Fetch(200, reply));
    }

    [Theory]
    [InlineData(200, "<?xml version=\"1.0\"?><ServerResponse><result>Failure</result></ServerResponse>")]
    [InlineData(200, "")]
    [InlineData(200, "<html><body>Bad gateway</body></html>")]
    [InlineData(200, "<ServerResponse><uuid_0>" + Blocked + "</uuid_0>")]
    [InlineData(200, "<ServerResponse><uuid_0>" + Blocked + "</uuid_0></ServerResponse>")]
    [InlineData(200, "<ServerResponse><uuid_0>no id</uuid_0><perm_0>False</perm_0></ServerResponse>")]
    [InlineData(500, "")]
    public void AFailureIsNotAnAvatarWithoutPermissions(int status, string reply)
    {
        Assert.ThrowsAny<Exception>(() => Fetch(status, reply));
    }

    private static Dictionary<UUID, bool> Fetch(int status, string reply)
    {
        using TcpListener probe = new(IPAddress.Loopback, 0);
        probe.Start();
        string uri = $"http://127.0.0.1:{((IPEndPoint)probe.LocalEndpoint).Port}";
        probe.Stop();
        using HttpListener server = new();
        server.Prefixes.Add(uri + "/");
        server.Start();
        Task answer = Task.Run(async () =>
        {
            HttpListenerContext context = await server.GetContextAsync();
            context.Response.StatusCode = status;
            context.Response.Close(Encoding.UTF8.GetBytes(reply), false);
        });
        try
        {
            return new ExperienceServicesConnector(uri).FetchExperiencePermissions(UUID.Random());
        }
        finally
        {
            Assert.True(answer.Wait(10_000), "no request came");
        }
    }
}
