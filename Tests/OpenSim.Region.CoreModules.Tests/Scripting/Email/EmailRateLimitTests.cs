/*
 * Copyright (c) 2026 OpenSim contributors
 *
 * This Source Code Form is subject to the terms of the
 * Mozilla Public License, v. 2.0. If a copy of the MPL was not distributed
 * with this file, You can obtain one at http://mozilla.org/MPL/2.0/.
 */

using System.Net;
using System.Net.Sockets;
using Nini.Config;
using OpenMetaverse;
using OpenSim.Region.CoreModules.Scripting.EmailModules;
using OpenSim.Region.Framework.Scenes;
using OpenSim.Tests.Common;
using Xunit;

namespace OpenSim.Region.CoreModules.Tests.Scripting.Email;

/// <summary>
/// The llEmail limits for mail sent out by SMTP. MailsToSMTPAddressPerHour took its default from
/// MailsToPrimAddressPerHour (50, not the documented 10) and its refill rate from MailsToPrimAddressPerHour too; the
/// region's SMTP_MailsPerDay refilled with the wrong sign, so it drained as time passed and, a day after the start,
/// no mail went out at all. Each mail allowed out connects to a local listener, which is all these tests count.
/// </summary>
public sealed class EmailRateLimitTests : IDisposable
{
    private readonly TcpListener m_smtp = new(IPAddress.Loopback, 0);
    private int m_connections;
    private readonly CancellationTokenSource m_stop = new();

    public EmailRateLimitTests()
    {
        m_smtp.Start();
        _ = Task.Run(async () =>
        {
            while (!m_stop.IsCancellationRequested)
            {
                try
                {
                    using TcpClient client = await m_smtp.AcceptTcpClientAsync(m_stop.Token);
                    Interlocked.Increment(ref m_connections);
                }
                catch
                {
                    return;
                }
            }
        });
    }

    public void Dispose()
    {
        m_stop.Cancel();
        m_smtp.Stop();
    }

    internal (EmailModule Module, UUID ObjectId) Start(Action<IConfig>? smtp = null)
    {
        IniConfigSource config = new();
        config.AddConfig("Startup").Set("emailmodule", "DefaultEmailModule");
        IConfig s = config.AddConfig("SMTP");
        s.Set("enabled", "true");
        s.Set("enableEmailToSMTP", "true");
        s.Set("SMTP_SERVER_HOSTNAME", "127.0.0.1");
        s.Set("SMTP_SERVER_PORT", ((IPEndPoint)m_smtp.LocalEndpoint).Port.ToString());
        s.Set("host_domain_header_from", "example.invalid");
        smtp?.Invoke(s);

        EmailModule module = new();
        module.Initialise(config);
        Scene scene = new SceneHelpers().SetupScene();
        module.AddRegion(scene);
        SceneObjectGroup sender = SceneHelpers.AddSceneObject(scene, "mailer", UUID.Random());
        return (module, sender.UUID);
    }

    private int Send(EmailModule module, UUID objectId, IEnumerable<string> addresses)
    {
        int before = m_connections;
        foreach (string address in addresses)
            module.SendEmail(objectId, UUID.Random(), address, "subject", "body");
        // Connections are made inside SendEmail; give the accept loop a moment to count the last one.
        Thread.Sleep(200);
        return m_connections - before;
    }

    [Fact]
    public void SendEmail_MailsToSMTPAddressPerHourNotSet_TenToOneAddress()
    {
        var (module, objectId) = Start();

        Assert.Equal(10, Send(module, objectId, Enumerable.Repeat("someone@example.invalid", 15)));
    }

    [Fact]
    public void SendEmail_MailsToSMTPAddressPerHourSet_ThatManyToOneAddressAndOthersStillGo()
    {
        var (module, objectId) = Start(s => s.Set("MailsToSMTPAddressPerHour", "3"));

        Assert.Equal(3, Send(module, objectId, Enumerable.Repeat("someone@example.invalid", 5)));
        Assert.Equal(1, Send(module, objectId, ["other@example.invalid"]));
    }

    [Fact]
    public void SendEmail_SMTPMailsPerDay_IsTheRegionLimit()
    {
        var (module, objectId) = Start(s => s.Set("SMTP_MailsPerDay", "4"));

        Assert.Equal(4, Send(module, objectId, Enumerable.Range(0, 6).Select(i => $"a{i}@example.invalid")));
    }
}
