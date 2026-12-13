/*
 * Copyright (c) Contributors, http://opensimulator.org/
 * See CONTRIBUTORS.TXT for a full list of copyright holders.
 *
 * Redistribution and use in source and binary forms, with or without
 * modification, are permitted provided that the following conditions are met:
 *     * Redistributions of source code must retain the above copyright
 *       notice, this list of conditions and the following disclaimer.
 *     * Redistributions in binary form must reproduce the above copyright
 *       notice, this list of conditions and the following disclaimer in the
 *       documentation and/or other materials provided with the distribution.
 *     * Neither the name of the OpenSimulator Project nor the
 *       names of its contributors may be used to endorse or promote products
 *       derived from this software without specific prior written permission.
 *
 * THIS SOFTWARE IS PROVIDED BY THE DEVELOPERS ``AS IS'' AND ANY
 * EXPRESS OR IMPLIED WARRANTIES, INCLUDING, BUT NOT LIMITED TO, THE IMPLIED
 * WARRANTIES OF MERCHANTABILITY AND FITNESS FOR A PARTICULAR PURPOSE ARE
 * DISCLAIMED. IN NO EVENT SHALL THE CONTRIBUTORS BE LIABLE FOR ANY
 * DIRECT, INDIRECT, INCIDENTAL, SPECIAL, EXEMPLARY, OR CONSEQUENTIAL DAMAGES
 * (INCLUDING, BUT NOT LIMITED TO, PROCUREMENT OF SUBSTITUTE GOODS OR SERVICES;
 * LOSS OF USE, DATA, OR PROFITS; OR BUSINESS INTERRUPTION) HOWEVER CAUSED AND
 * ON ANY THEORY OF LIABILITY, WHETHER IN CONTRACT, STRICT LIABILITY, OR TORT
 * (INCLUDING NEGLIGENCE OR OTHERWISE) ARISING IN ANY WAY OUT OF THE USE OF THIS
 * SOFTWARE, EVEN IF ADVISED OF THE POSSIBILITY OF SUCH DAMAGE.
 */

using MySqlConnector;
using OpenMetaverse;
using OpenSim.Data;
using OpenSim.Data.MySQL;
using Xunit;
using Assert = Xunit.Assert;

namespace OpenSim.Server.Handlers.Tests;

/// <summary>
/// The MySQL Groups V2 tables keep what people type in any script: an emoji, Cyrillic and CJK in a group's name and
/// charter, a role's name and title, and a notice's sender, subject, message and attachment name.
/// </summary>
public sealed class MySqlGroupsTextTests : IDisposable
{
    private readonly List<Action> m_cleanup = new();

    public void Dispose()
    {
        foreach (Action a in m_cleanup)
            a();
    }

    private IGroupsData Store()
    {
        string server = Environment.GetEnvironmentVariable(MySQLServerFactAttribute.EnvVar)
            ?? throw new InvalidOperationException($"Set {MySQLServerFactAttribute.EnvVar} to run the MySQL test.");
        string name = "groupstext_" + Guid.NewGuid().ToString("N");
        string admin = new MySqlConnectionStringBuilder(server) { Database = "", Pooling = false }.ConnectionString;
        string conn = new MySqlConnectionStringBuilder(server) { Database = name }.ConnectionString;
        Exec(admin, $"CREATE DATABASE `{name}`");
        m_cleanup.Add(() =>
        {
            using (var c = new MySqlConnection(conn))
                MySqlConnection.ClearPool(c);
            Exec(admin, $"DROP DATABASE IF EXISTS `{name}`");
        });
        m_conn = conn;
        return new MySQLGroupsData(conn, "os_groups");
    }

    private string m_conn = string.Empty;

    private static void Exec(string conn, string sql)
    {
        using var c = new MySqlConnection(conn);
        c.Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = sql;
        cmd.ExecuteNonQuery();
    }

    private const string Text = "Bricks 🧱 Кирпичи 煉瓦";

    [MySQLServerFact]
    public void TextInAnyScriptIsKept()
    {
        IGroupsData s = Store();
        UUID g = UUID.Random(), role = UUID.Random(), notice = UUID.Random();

        Assert.True(s.StoreGroup(new GroupData
        {
            GroupID = g,
            Data = new Dictionary<string, string>
            {
                ["Location"] = "", ["Name"] = Text, ["Charter"] = "Charter: " + Text, ["InsigniaID"] = UUID.Zero.ToString(),
                ["FounderID"] = UUID.Random().ToString(), ["MembershipFee"] = "0", ["OpenEnrollment"] = "0",
                ["ShowInList"] = "1", ["AllowPublish"] = "0", ["MaturePublish"] = "0", ["OwnerRoleID"] = role.ToString(),
            },
        }));
        Assert.True(s.StoreRole(new RoleData
        {
            GroupID = g,
            RoleID = role,
            Data = new Dictionary<string, string>
            {
                ["Name"] = "Role " + Text, ["Description"] = "About " + Text, ["Title"] = "Title " + Text, ["Powers"] = "0",
            },
        }));
        Assert.True(s.StoreNotice(new NoticeData
        {
            GroupID = g,
            NoticeID = notice,
            Data = new Dictionary<string, string>
            {
                ["TMStamp"] = "1", ["FromName"] = "Иван Петров 🙂", ["Subject"] = "Subject " + Text,
                ["Message"] = "Message " + Text, ["HasAttachment"] = "1", ["AttachmentType"] = "7",
                ["AttachmentName"] = "Notecard " + Text, ["AttachmentItemID"] = UUID.Random().ToString(),
                ["AttachmentOwnerID"] = UUID.Random().ToString(),
            },
        }));

        GroupData group = s.RetrieveGroup(g);
        Assert.Equal(Text, group.Data["Name"]);
        Assert.Equal("Charter: " + Text, group.Data["Charter"]);
        Assert.Equal(g, s.RetrieveGroup(Text).GroupID);   // found by its name

        RoleData r = s.RetrieveRole(g, role);
        Assert.Equal("Role " + Text, r.Data["Name"]);
        Assert.Equal("About " + Text, r.Data["Description"]);
        Assert.Equal("Title " + Text, r.Data["Title"]);

        NoticeData n = s.RetrieveNotice(notice);
        Assert.Equal("Иван Петров 🙂", n.Data["FromName"]);
        Assert.Equal("Subject " + Text, n.Data["Subject"]);
        Assert.Equal("Message " + Text, n.Data["Message"]);
        Assert.Equal("Notecard " + Text, n.Data["AttachmentName"]);
    }

    private static GroupData Group(string name) => new()
    {
        GroupID = UUID.Random(),
        Data = new Dictionary<string, string>
        {
            ["Location"] = "", ["Name"] = name, ["Charter"] = "", ["InsigniaID"] = UUID.Zero.ToString(),
            ["FounderID"] = UUID.Random().ToString(), ["MembershipFee"] = "0", ["OpenEnrollment"] = "0",
            ["ShowInList"] = "1", ["AllowPublish"] = "0", ["MaturePublish"] = "0", ["OwnerRoleID"] = UUID.Zero.ToString(),
        },
    };

    [MySQLServerFact]
    public void AGroupIsFoundByItsNameWhateverTheCase()
    {
        IGroupsData s = Store();
        GroupData bricks = Group("Кирпичи 🧱");
        Assert.True(s.StoreGroup(bricks));

        // the service refuses a name another group has by looking it up: the lookup ignores case, as before
        Assert.Equal(bricks.GroupID, s.RetrieveGroup("кирпичи 🧱").GroupID);
        Assert.Equal(bricks.GroupID, s.RetrieveGroup("КИРПИЧИ 🧱").GroupID);
    }

    [MySQLServerFact]
    public void AVisitorWithANonLatinNameCanBeAMember()
    {
        IGroupsData s = Store();
        GroupData g = Group("Visitors " + Guid.NewGuid().ToString("N")[..8]);
        Assert.True(s.StoreGroup(g));
        string visitor = UUID.Random() + ";http://elsewhere.example:8002/;Анна Смирнова";
        Assert.True(s.StoreMember(new MembershipData
        {
            GroupID = g.GroupID,
            PrincipalID = visitor,
            Data = new Dictionary<string, string>
            {
                ["SelectedRoleID"] = UUID.Zero.ToString(), ["Contribution"] = "0", ["ListInProfile"] = "1",
                ["AcceptNotices"] = "1", ["AccessToken"] = UUID.Random().ToString(),
            },
        }));
        Assert.Equal(visitor, s.RetrieveMember(g.GroupID, visitor).PrincipalID);
    }

    [MySQLServerFact]
    public void EveryGroupsColumnIsUtf8mb4AndATableLeftBehindIsNamed()
    {
        IGroupsData s = Store();
        Assert.True(s.StoreGroup(Group("Any")));   // the store has migrated
        Assert.Empty(MySQLGroupsData.TablesNotUtf8mb4(m_conn, "os_groups"));

        // as if version 6 had failed on one table: it is named, at start, for the operator to convert
        Exec(m_conn, "ALTER TABLE `os_groups_bans` CONVERT TO CHARACTER SET latin1");
        Assert.Equal(new[] { "os_groups_bans" }, MySQLGroupsData.TablesNotUtf8mb4(m_conn, "os_groups"));
    }
}
