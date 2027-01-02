/*
 * Copyright (c) 2026, Tranquillity contributors
 *
 * This Source Code Form is subject to the terms of the Mozilla Public
 * License, v. 2.0. If a copy of the MPL was not distributed with this
 * file, You can obtain one at https://mozilla.org/MPL/2.0/.
 */

using System.Collections.Specialized;
using System.Net;
using System.Net.Sockets;
using System.Threading.Tasks;
using MySqlConnector;
using Nini.Config;
using OpenMetaverse;
using OpenSim.Data.MySQL;
using OpenSim.Framework;
using OpenSim.Framework.ServiceAuth;
using OpenSim.Region.CoreModules.ServiceConnectorsOut.Experience;
using OpenSim.Server.Handlers.Experience;
using OpenSim.Services.ExperienceService;
using OpenSim.Services.Interfaces;
using OpenSim.Tests.Common;
using Xunit;
using Assert = Xunit.Assert;

namespace OpenSim.Server.Handlers.Tests;

/// <summary>
/// The MySQL Experience store against a real server: profile, permission and key-value
/// round trips, plus the empty-batch and missing-row cases the store must answer with
/// empty results rather than SQL errors. Each test uses its own database, dropped afterwards.
/// </summary>
public sealed class MySQLExperienceDataTests : IDisposable
{
    private readonly List<Action> m_cleanup = new();

    public void Dispose()
    {
        foreach (Action a in m_cleanup)
            a();
    }

    private MySqlExperienceData Store()
    {
        string? server = Environment.GetEnvironmentVariable(MySQLServerFactAttribute.EnvVar);
        Assert.False(string.IsNullOrEmpty(server), MySQLServerFactAttribute.EnvVar + " is not set");
        string name = "experience_" + Guid.NewGuid().ToString("N");
        string admin = new MySqlConnectionStringBuilder(server) { Database = "", Pooling = false }.ConnectionString;
        string conn = new MySqlConnectionStringBuilder(server) { Database = name, Pooling = false }.ConnectionString;

        Execute(admin, $"CREATE DATABASE `{name}`");
        m_cleanup.Add(() => Execute(admin, $"DROP DATABASE IF EXISTS `{name}`"));
        return new MySqlExperienceData(conn);
    }

    private static void Execute(string connectionString, string sql)
    {
        using MySqlConnection c = new MySqlConnection(connectionString);
        c.Open();
        using MySqlCommand cmd = c.CreateCommand();
        cmd.CommandText = sql;
        cmd.ExecuteNonQuery();
    }

    private static ExperienceInfoData Info(UUID id, UUID owner, string name = "Example")
        => new()
        {
            public_id = id,
            owner_id = owner,
            group_id = UUID.Zero,
            name = name,
            description = "A description",
            logo = UUID.Random(),
            marketplace = "https://example.invalid/marketplace",
            slurl = "http://example.invalid/slurl",
            maturity = 1,
            properties = 2
        };

    [MySQLServerFact]
    public void ProfileRoundTripPreservesEveryField()
    {
        MySqlExperienceData store = Store();
        ExperienceInfoData info = Info(UUID.Random(), UUID.Random());

        Assert.True(store.UpdateExperienceInfo(info));

        ExperienceInfoData[] fetched = store.GetExperienceInfos(new[] { info.public_id });
        ExperienceInfoData got = Assert.Single(fetched);
        Assert.Equal(info.public_id, got.public_id);
        Assert.Equal(info.owner_id, got.owner_id);
        Assert.Equal(info.group_id, got.group_id);
        Assert.Equal(info.name, got.name);
        Assert.Equal(info.description, got.description);
        Assert.Equal(info.logo, got.logo);
        Assert.Equal(info.marketplace, got.marketplace);
        Assert.Equal(info.slurl, got.slurl);
        Assert.Equal(info.maturity, got.maturity);
        Assert.Equal(info.properties, got.properties);
    }

    [MySQLServerFact]
    public void EmptyAndUnknownBatchesReturnEmpty()
    {
        MySqlExperienceData store = Store();

        Assert.Empty(store.GetExperienceInfos(Array.Empty<UUID>()));
        Assert.Empty(store.GetExperienceInfos(new[] { UUID.Random() }));
        Assert.Empty(store.GetExperiencesForGroups(Array.Empty<UUID>()));
        Assert.Empty(store.GetExperiencesForGroups(new[] { UUID.Random() }));
    }

    [MySQLServerFact]
    public void AgentAndGroupLookupsAndFindByName()
    {
        MySqlExperienceData store = Store();
        UUID owner = UUID.Random(), other = UUID.Random(), group = UUID.Random();
        ExperienceInfoData mine = Info(UUID.Random(), owner, "My Experience");
        mine.group_id = group;
        ExperienceInfoData theirs = Info(UUID.Random(), other, "Their Experience");

        store.UpdateExperienceInfo(mine);
        store.UpdateExperienceInfo(theirs);

        Assert.Equal(new[] { mine.public_id }, store.GetAgentExperiences(owner));
        Assert.Equal(new[] { mine.public_id }, store.GetGroupExperiences(group));
        Assert.Equal(new[] { mine.public_id }, store.GetExperiencesForGroups(new[] { group }));
        Assert.Equal(new[] { mine.public_id }, store.FindExperiences("My Exp").Select(i => i.public_id).ToArray());
        Assert.Empty(store.FindExperiences("No Such Experience"));
    }

    [MySQLServerFact]
    public void PermissionsSetOverwriteAndForget()
    {
        MySqlExperienceData store = Store();
        UUID avatar = UUID.Random(), experience = UUID.Random();

        Assert.Empty(store.GetExperiencePermissions(avatar));
        Assert.False(store.ForgetExperiencePermissions(avatar, experience));

        Assert.True(store.SetExperiencePermissions(avatar, experience, true));
        Assert.Equal(new Dictionary<UUID, bool> { [experience] = true }, store.GetExperiencePermissions(avatar));

        Assert.True(store.SetExperiencePermissions(avatar, experience, false));
        Assert.Equal(new Dictionary<UUID, bool> { [experience] = false }, store.GetExperiencePermissions(avatar));

        Assert.True(store.ForgetExperiencePermissions(avatar, experience));
        Assert.Empty(store.GetExperiencePermissions(avatar));
    }

    [MySQLServerFact]
    public void KeyValueRoundTripPaginationAndSize()
    {
        MySqlExperienceData store = Store();
        UUID experience = UUID.Random();

        Assert.Null(store.GetKeyValue(experience, "missing"));
        Assert.False(store.DeleteKey(experience, "missing"));
        Assert.Equal(0, store.GetKeyCount(experience));
        Assert.Equal(0, store.GetKeyValueSize(experience));

        Assert.True(store.SetKeyValue(experience, "alpha", "1"));
        Assert.True(store.SetKeyValue(experience, "beta", ""));
        Assert.True(store.SetKeyValue(experience, "gamma", "héllo"));

        Assert.Equal("1", store.GetKeyValue(experience, "alpha"));
        Assert.Equal(string.Empty, store.GetKeyValue(experience, "beta"));
        Assert.Equal("héllo", store.GetKeyValue(experience, "gamma"));
        Assert.Equal(3, store.GetKeyCount(experience));
        // Byte lengths, not character counts: "gamma" (5) + "héllo" (6 UTF-8 bytes) etc.
        Assert.Equal(5 + 1 + 4 + 0 + 5 + 6, store.GetKeyValueSize(experience));

        string[] first = store.GetKeys(experience, 0, 2);
        string[] second = store.GetKeys(experience, 2, 2);
        Assert.Equal(2, first.Length);
        Assert.Single(second);
        Assert.DoesNotContain(second[0], first);

        Assert.True(store.SetKeyValue(experience, "alpha", "2"));
        Assert.Equal("2", store.GetKeyValue(experience, "alpha"));
        Assert.Equal(3, store.GetKeyCount(experience));

        Assert.True(store.DeleteKey(experience, "alpha"));
        Assert.Null(store.GetKeyValue(experience, "alpha"));
        Assert.Equal(2, store.GetKeyCount(experience));
    }
}

/// <summary>
/// The local service layer over the MySQL store: key-value transaction results and
/// permission/profile round trips through <see cref="ExperienceService"/> itself.
/// </summary>
public sealed class MySQLExperienceServiceTests : IDisposable
{
    private readonly List<Action> m_cleanup = new();

    public void Dispose()
    {
        foreach (Action a in m_cleanup)
            a();
    }

    private ExperienceService Service()
    {
        string? server = Environment.GetEnvironmentVariable(MySQLServerFactAttribute.EnvVar);
        Assert.False(string.IsNullOrEmpty(server), MySQLServerFactAttribute.EnvVar + " is not set");
        string name = "experience_svc_" + Guid.NewGuid().ToString("N");
        string admin = new MySqlConnectionStringBuilder(server) { Database = "", Pooling = false }.ConnectionString;
        string conn = new MySqlConnectionStringBuilder(server) { Database = name, Pooling = false }.ConnectionString;

        using (MySqlConnection c = new MySqlConnection(admin))
        {
            c.Open();
            using MySqlCommand cmd = c.CreateCommand();
            cmd.CommandText = $"CREATE DATABASE `{name}`";
            cmd.ExecuteNonQuery();
        }
        m_cleanup.Add(() =>
        {
            using MySqlConnection c = new MySqlConnection(admin);
            c.Open();
            using MySqlCommand cmd = c.CreateCommand();
            cmd.CommandText = $"DROP DATABASE IF EXISTS `{name}`";
            cmd.ExecuteNonQuery();
        });

        var config = new IniConfigSource();
        IConfig section = config.AddConfig("ExperienceService");
        section.Set("StorageProvider", typeof(MySqlExperienceData).Assembly.Location + ":MySqlExperienceData");
        section.Set("ConnectionString", conn);
        return new ExperienceService(config);
    }

    [MySQLServerFact]
    public void KeyValueTransactionResults()
    {
        ExperienceService service = Service();
        UUID experience = UUID.Random();

        Assert.Equal("success", service.CreateKeyValue(experience, "k1", "v1"));
        Assert.Equal("exists", service.CreateKeyValue(experience, "k1", "other"));
        Assert.Equal("v1", service.GetKeyValue(experience, "k1"));

        Assert.Equal("mismatch", service.UpdateKeyValue(experience, "k1", "v2", check: true, original: "wrong"));
        Assert.Equal("v1", service.GetKeyValue(experience, "k1"));
        Assert.Equal("success", service.UpdateKeyValue(experience, "k1", "v2", check: true, original: "v1"));
        Assert.Equal("missing", service.UpdateKeyValue(experience, "absent", "v", check: false, original: null));

        Assert.Equal("missing", service.DeleteKey(experience, "absent"));
        Assert.Equal("success", service.DeleteKey(experience, "k1"));
        Assert.Null(service.GetKeyValue(experience, "k1"));
        Assert.Equal(0, service.GetKeyCount(experience));
        Assert.Equal(0, service.GetSize(experience));
    }

    [MySQLServerFact]
    public void ProfileAndPermissionRoundTripThroughService()
    {
        ExperienceService service = Service();
        UUID owner = UUID.Random(), avatar = UUID.Random();
        var info = new ExperienceInfo
        {
            public_id = UUID.Random(),
            owner_id = owner,
            name = "Service Experience",
            description = "Stored via the service",
            group_id = UUID.Zero,
            logo = UUID.Zero,
            marketplace = string.Empty,
            slurl = string.Empty,
            maturity = 0,
            properties = 0
        };

        Assert.NotNull(service.UpdateExperienceInfo(info));
        ExperienceInfo[] fetched = service.GetExperienceInfos(new[] { info.public_id });
        ExperienceInfo got = Assert.Single(fetched);
        Assert.Equal(info.public_id, got.public_id);
        Assert.Equal(info.name, got.name);

        Assert.True(service.UpdateExperiencePermissions(avatar, info.public_id, ExperiencePermission.Allowed));
        Assert.Equal(new Dictionary<UUID, bool> { [info.public_id] = true },
            service.FetchExperiencePermissions(avatar));
        Assert.True(service.UpdateExperiencePermissions(avatar, info.public_id, ExperiencePermission.None));
        Assert.Empty(service.FetchExperiencePermissions(avatar));
    }
}

/// <summary>
/// The remote path end to end: a region-side <see cref="RemoteExperienceServicesConnector"/>
/// over real HTTP against the real <see cref="ExperienceServerPostHandler"/> backed by
/// the MySQL store. Proves the wire round trip, not just the two ends in isolation.
/// </summary>
public sealed class RemoteExperienceConnectorTests : IDisposable
{
    private readonly List<Action> m_cleanup = new();

    public void Dispose()
    {
        foreach (Action a in m_cleanup)
            a();
    }

    private sealed class LoopbackServer : IDisposable
    {
        private readonly HttpListener m_listener = new();
        private readonly Task m_loop;
        public string BaseUri { get; }

        public LoopbackServer(IExperienceService service)
        {
            TcpListener probe = new TcpListener(IPAddress.Loopback, 0);
            probe.Start();
            int port = ((IPEndPoint)probe.LocalEndpoint).Port;
            probe.Stop();
            BaseUri = $"http://127.0.0.1:{port}";

            var handler = new ExperienceServerPostHandler(
                service, ServiceAuth.Create(new IniConfigSource(), "ExperienceService"));
            m_listener.Prefixes.Add(BaseUri + "/");
            m_listener.Start();
            m_loop = Task.Run(() => Serve(handler));
        }

        private async Task Serve(ExperienceServerPostHandler handler)
        {
            while (m_listener.IsListening)
            {
                HttpListenerContext ctx;
                try { ctx = await m_listener.GetContextAsync(); }
                catch { return; }
                try
                {
                    byte[] body;
                    using (MemoryStream ms = new MemoryStream())
                    {
                        ctx.Request.InputStream.CopyTo(ms);
                        body = ms.ToArray();
                    }
                    var request = new TestOSHttpRequest { Headers = new NameValueCollection(ctx.Request.Headers) };
                    var response = new TestOSHttpResponse();
                    byte[] reply = handler.Handle(ctx.Request.Url.AbsolutePath, new MemoryStream(body), request, response);
                    ctx.Response.StatusCode = response.StatusCode != 0 ? response.StatusCode : 200;
                    ctx.Response.ContentLength64 = reply.Length;
                    ctx.Response.OutputStream.Write(reply, 0, reply.Length);
                }
                catch { /* a broken exchange is the client's to notice */ }
                finally { ctx.Response.Close(); }
            }
        }

        public void Dispose()
        {
            m_listener.Close();
            try { m_loop.Wait(2000); } catch { }
        }
    }

    private (ExperienceService Local, RemoteExperienceServicesConnector Remote) Rig()
    {
        string? server = Environment.GetEnvironmentVariable(MySQLServerFactAttribute.EnvVar);
        Assert.False(string.IsNullOrEmpty(server), MySQLServerFactAttribute.EnvVar + " is not set");
        string name = "experience_remote_" + Guid.NewGuid().ToString("N");
        string admin = new MySqlConnectionStringBuilder(server) { Database = "", Pooling = false }.ConnectionString;
        string conn = new MySqlConnectionStringBuilder(server) { Database = name, Pooling = false }.ConnectionString;

        using (MySqlConnection c = new MySqlConnection(admin))
        {
            c.Open();
            using MySqlCommand cmd = c.CreateCommand();
            cmd.CommandText = $"CREATE DATABASE `{name}`";
            cmd.ExecuteNonQuery();
        }
        m_cleanup.Add(() =>
        {
            using MySqlConnection c = new MySqlConnection(admin);
            c.Open();
            using MySqlCommand cmd = c.CreateCommand();
            cmd.CommandText = $"DROP DATABASE IF EXISTS `{name}`";
            cmd.ExecuteNonQuery();
        });

        var localConfig = new IniConfigSource();
        IConfig localSection = localConfig.AddConfig("ExperienceService");
        localSection.Set("StorageProvider", typeof(MySqlExperienceData).Assembly.Location + ":MySqlExperienceData");
        localSection.Set("ConnectionString", conn);
        ExperienceService local = new ExperienceService(localConfig);

        LoopbackServer server2 = new LoopbackServer(local);
        m_cleanup.Add(server2.Dispose);

        var remoteConfig = new IniConfigSource();
        IConfig modules = remoteConfig.AddConfig("Modules");
        modules.Set("ExperienceServices", "RemoteExperienceServicesConnector");
        IConfig remoteSection = remoteConfig.AddConfig("ExperienceService");
        remoteSection.Set("ExperienceServerURI", server2.BaseUri);

        var remote = new RemoteExperienceServicesConnector();
        remote.Initialise(remoteConfig);
        return (local, remote);
    }

    [MySQLServerFact]
    public void KeyValuesAndPermissionsSurviveTheWire()
    {
        var (_, remote) = Rig();
        UUID experience = UUID.Random(), avatar = UUID.Random();

        Assert.Equal("success", remote.CreateKeyValue(experience, "wire", "value"));
        Assert.Equal("value", remote.GetKeyValue(experience, "wire"));
        Assert.Equal("exists", remote.CreateKeyValue(experience, "wire", "other"));
        Assert.Equal("success", remote.UpdateKeyValue(experience, "wire", "changed", check: true, original: "value"));
        Assert.Equal(1, remote.GetKeyCount(experience));
        Assert.Equal("success", remote.DeleteKey(experience, "wire"));
        Assert.Null(remote.GetKeyValue(experience, "wire"));

        Assert.True(remote.UpdateExperiencePermissions(avatar, experience, ExperiencePermission.Allowed));
        Assert.Equal(new Dictionary<UUID, bool> { [experience] = true }, remote.FetchExperiencePermissions(avatar));
        Assert.True(remote.UpdateExperiencePermissions(avatar, experience, ExperiencePermission.Blocked));
        Assert.Equal(new Dictionary<UUID, bool> { [experience] = false }, remote.FetchExperiencePermissions(avatar));
    }

    [MySQLServerFact]
    public void ProfilesSurviveTheWire()
    {
        var (_, remote) = Rig();
        var info = new ExperienceInfo
        {
            public_id = UUID.Random(),
            owner_id = UUID.Random(),
            name = "Remote Experience",
            description = "Created over HTTP",
            group_id = UUID.Zero,
            logo = UUID.Zero,
            marketplace = string.Empty,
            slurl = string.Empty,
            maturity = 0,
            properties = 0
        };

        Assert.NotNull(remote.UpdateExperienceInfo(info));
        ExperienceInfo[] fetched = remote.GetExperienceInfos(new[] { info.public_id });
        ExperienceInfo got = Assert.Single(fetched);
        Assert.Equal(info.name, got.name);
        Assert.Equal(new[] { info.public_id }, remote.GetAgentExperiences(info.owner_id));
        Assert.Contains(info.public_id, remote.FindExperiencesByName("Remote").Select(i => i.public_id));
    }
}
