/* Copyright (c) 2026 OpenSimulator NGC contributors
 *
 * This Source Code Form is subject to the terms of the Mozilla Public
 * License, v. 2.0. If a copy of the MPL was not distributed with this
 * file, You can obtain one at https://mozilla.org/MPL/2.0/.
 */

using MySqlConnector;
using Nini.Config;
using OpenMetaverse;
using OpenSim.Region.CoreModules.Scripting.EmailModules;
using OpenSim.Tests.Common;
using OpenSim.Region.Framework.Scenes;
using Xunit;

namespace OpenSim.Region.CoreModules.Tests.Scripting;

public class ObjectMailTests : OpenSimTestCase
{
    private static (EmailModule Mail, UUID Prim) Region(string name, uint x, string? database = null, bool external = true)
    {
        var (mail, part, _) = RegionWithPart(name, x, database, external);
        return (mail, part.UUID);
    }

    private static (EmailModule Mail, SceneObjectPart Part, UUID Script) RegionWithPart(string name, uint x, string? database = null, bool external = true)
    {
        var config = new IniConfigSource();
        config.AddConfig("Startup").Set("emailmodule", "DefaultEmailModule");
        var smtp = config.AddConfig("SMTP");
        smtp.Set("enabled", true);
        smtp.Set("enableEmailToSMTP", false);
        smtp.Set("enableEmailToExternalObjects", external);
        smtp.Set("MailsToPrimAddressPerHour", 1000);
        if (database != null)
            smtp.Set("ObjectMailConnectionString", database);
        var scene = new SceneHelpers().SetupScene(name, UUID.Random(), x, 1000);
        var mail = new EmailModule();
        SceneHelpers.SetupSceneModules(scene, config, mail);
        var part = SceneHelpers.AddSceneObject(scene, name, UUID.Random()).RootPart;
        var script = UUID.Random();
        part.SetScriptEvents(script, (ulong)scriptEvents.email);
        return (mail, part, script);
    }

    public class PausedMailbox : System.Reflection.DispatchProxy
    {
        public readonly ManualResetEventSlim Removing = new();
        public readonly ManualResetEventSlim Resume = new();
        public bool Listening;
        protected override object? Invoke(System.Reflection.MethodInfo? method, object?[]? args)
        {
            if (method?.Name == "RemovePartMailBox")
            {
                Removing.Set();
                Resume.Wait(TimeSpan.FromSeconds(10));
                Listening = false;
            }
            if (method?.Name == "AddPartMailBox")
                Listening = true;
            return null;
        }
    }

    [Fact]
    public async Task LastRemovalCannotOvertakeNewListener()
    {
        var scene = new SceneHelpers().SetupScene();
        var module = System.Reflection.DispatchProxy.Create<OpenSim.Region.Framework.Interfaces.IEmailModule, PausedMailbox>();
        scene.RegisterModuleInterface<OpenSim.Region.Framework.Interfaces.IEmailModule>(module);
        var mailbox = (PausedMailbox)module;
        var part = SceneHelpers.AddSceneObject(scene).RootPart;
        var first = UUID.Random();
        part.SetScriptEvents(first, (ulong)scriptEvents.email);
        var remove = Task.Run(() => part.RemoveScriptEvents(first), TestContext.Current.CancellationToken);
        try
        {
            Assert.True(mailbox.Removing.Wait(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken));
            var add = Task.Run(() => part.SetScriptEvents(UUID.Random(), (ulong)scriptEvents.email), TestContext.Current.CancellationToken);
            await Task.WhenAny(add, Task.Delay(300, TestContext.Current.CancellationToken));
            mailbox.Resume.Set();
            await Task.WhenAll(remove, add);
            Assert.True(mailbox.Listening);
        }
        finally { mailbox.Resume.Set(); }
    }

    [Fact]
    public void LocalMailHonorsSubjectWithWildcardSender()
    {
        var (mail, id) = Region("Local", 1000);
        try
        {
            mail.SendEmail(id, id, id + "@lsl.opensim.local", "first", "one");
            mail.SendEmail(id, id, id + "@lsl.opensim.local", "second", "two");
            Assert.Equal("second", mail.GetNextEmail(id, "", "second")?.subject);
            Assert.Equal("first", mail.GetNextEmail(id, "", "")?.subject);
        }
        finally { mail.Close(); }
    }

    [Fact]
    public void RemovingAnotherScriptPreservesTheInboxUntilTheLastListenerLeaves()
    {
        var config = new IniConfigSource();
        config.AddConfig("Startup");
        var smtp = config.AddConfig("SMTP");
        smtp.Set("enabled", true);
        smtp.Set("enableEmailToSMTP", false);
        var mail = new EmailModule();
        var scene = new SceneHelpers().SetupScene();
        SceneHelpers.SetupSceneModules(scene, config, mail);
        var part = SceneHelpers.AddSceneObject(scene).RootPart;
        var listener = UUID.Random();
        var other = UUID.Random();
        part.SetScriptEvents(listener, (ulong)scriptEvents.email);
        part.SetScriptEvents(other, (ulong)scriptEvents.touch);
        string target = part.UUID + "@lsl.opensim.local";
        mail.SendEmail(part.UUID, part.OwnerID, target, "keep", "one");
        part.RemoveScriptEvents(other);
        Assert.Equal("keep", mail.GetNextEmail(part.UUID, "", "")?.subject);

        // A state without an email event keeps the mailbox: mail sent meanwhile waits.
        part.SetScriptEvents(listener, (ulong)scriptEvents.touch);
        mail.SendEmail(part.UUID, part.OwnerID, target, "waits", "two");
        Assert.Equal("waits", mail.GetNextEmail(part.UUID, "", "")?.subject);
        part.SetScriptEvents(listener, (ulong)scriptEvents.email);
        mail.SendEmail(part.UUID, part.OwnerID, target, "kept", "three");
        part.SetScriptEvents(listener, 0);
        part.SetScriptEvents(listener, (ulong)scriptEvents.email);
        Assert.Equal("kept", mail.GetNextEmail(part.UUID, "", "")?.subject);

        // Removing the last script that handled email removes the mailbox and its mail.
        mail.SendEmail(part.UUID, part.OwnerID, target, "discard", "four");
        part.RemoveScriptEvents(listener);
        Assert.Null(mail.GetNextEmail(part.UUID, "", ""));
        mail.SendEmail(part.UUID, part.OwnerID, target, "no mailbox", "five");
        Assert.Null(mail.GetNextEmail(part.UUID, "", ""));
    }

    [ObjectMailMySqlFact]
    public void TwoIndependentSimulatorsCanExchangeFilteredMail()
    {
        var options = new MySqlConnectionStringBuilder(Environment.GetEnvironmentVariable("OPENSIM_TEST_MYSQL")!);
        using var admin = new MySqlConnection(options.ConnectionString);
        admin.Open();
        string db = "test_object_mail_" + Guid.NewGuid().ToString("N");
        using var command = admin.CreateCommand();
        command.CommandText = $"CREATE DATABASE `{db}`";
        command.ExecuteNonQuery();
        try
        {
            admin.ChangeDatabase(db);
            command.CommandText = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "object-mail.mysql.sql"));
            command.ExecuteNonQuery();
            options.Database = db;
            var (a, sender) = Region("Origin", 1000, options.ConnectionString);
            var (b, recipientPart, recipientScript) = RegionWithPart("Destination", 1001, options.ConnectionString);
            UUID recipient = recipientPart.UUID;
            try
            {
                // A failed claim on A is retried only after B owns the lease.
                var moved = UUID.Random();
                command.CommandText = "RENAME TABLE object_mailboxes TO unavailable";
                command.ExecuteNonQuery();
                try { a.AddPartMailBox(moved); }
                finally
                {
                    command.CommandText = "RENAME TABLE unavailable TO object_mailboxes";
                    command.ExecuteNonQuery();
                }
                b.AddPartMailBox(moved);
                command.CommandText = "SELECT host_id FROM object_mailboxes WHERE recipient=@moved";
                command.Parameters.AddWithValue("@moved", moved.ToString());
                var currentOwner = command.ExecuteScalar();
                Assert.NotNull(currentOwner);
                a.AddPartMailBox(moved);
                Assert.Equal(currentOwner, command.ExecuteScalar());

                string target = recipient + "@lsl.secondlife.com";
                a.SendEmail(sender, sender, target, "other", "keep");
                a.SendEmail(sender, sender, target, "update", "v2");
                Assert.Null(b.GetNextEmail(recipient, "different", "update"));
                var mail = b.GetNextEmail(recipient, "", "UPDATE");
                Assert.NotNull(mail);
                Assert.Equal(sender + "@lsl.opensim.local", mail.sender);
                Assert.Contains("Region: Origin", mail.message);
                Assert.EndsWith("\n\nv2", mail.message);
                Assert.Equal(1, mail.numLeft);
                b.SendEmail(recipient, recipient, mail.sender, "received", "ok");
                Assert.Equal("received", a.GetNextEmail(sender, "", "")?.subject);
                Assert.Equal("other", b.GetNextEmail(recipient, "", "")?.subject);
                Assert.Null(b.GetNextEmail(recipient, "", ""));
                // Competing dequeues may consume a message only once.
                a.SendEmail(sender, sender, target, "once", "single");
                var consumers = Enumerable.Range(0, 8).AsParallel()
                    .Select(_ => b.GetNextEmail(recipient, "", "once")).Where(item => item != null).ToList();
                Assert.Single(consumers);
                b.RemovePartMailBox(recipient);
                a.SendEmail(sender, sender, target, "discard", "after removal");
                b.AddPartMailBox(recipient);
                Assert.Null(b.GetNextEmail(recipient, "", ""));
                // A state without an email event keeps the shared mailbox: mail sent meanwhile waits.
                recipientPart.SetScriptEvents(recipientScript, (ulong)scriptEvents.touch);
                a.SendEmail(sender, sender, target, "state", "kept");
                Assert.Equal("state", b.GetNextEmail(recipient, "", "")?.subject);
                recipientPart.SetScriptEvents(recipientScript, (ulong)scriptEvents.email);
                for (int i = 0; i < 51; i++)
                    a.SendEmail(sender, sender, target, i.ToString(), "bounded");
                Assert.Null(b.GetNextEmail(recipient, "", "50"));
                Assert.Equal(49, b.GetNextEmail(recipient, "", "0").numLeft);

                var (local, localId) = Region("LocalOnly", 1002, options.ConnectionString, false);
                try
                {
                    local.SendEmail(localId, localId, target, "disabled", "external objects disabled");
                    Assert.Null(b.GetNextEmail(recipient, "", "disabled"));
                    local.SendEmail(localId, localId, localId + "@lsl.opensim.local", "local", "ok");
                    Assert.Equal("local", local.GetNextEmail(localId, "", "")?.subject);
                }
                finally { local.Close(); }
            }
            finally { b.Close(); a.Close(); }
        }
        finally
        {
            command.CommandText = $"DROP DATABASE `{db}`";
            command.ExecuteNonQuery();
        }
    }
}

public sealed class ObjectMailMySqlFactAttribute : FactAttribute
{
    public ObjectMailMySqlFactAttribute()
    {
        if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("OPENSIM_TEST_MYSQL")))
            Skip = "Requires an isolated MySQL test server (OPENSIM_TEST_MYSQL).";
    }
}
