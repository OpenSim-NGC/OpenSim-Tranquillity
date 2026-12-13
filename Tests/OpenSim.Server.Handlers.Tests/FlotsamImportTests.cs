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

using System.Data.SQLite;
using System.Reflection;
using OpenMetaverse;
using OpenSim.Data;
using OpenSim.Groups;
using Xunit;
using V2Import = OpenSim.Groups.FlotsamGroupsImport;
using Assert = Xunit.Assert;

namespace OpenSim.Server.Handlers.Tests;

/// <summary>
/// The Flotsam import read from Flotsam tables in a SQLite file (the import reads any DbConnection), into the SQLite
/// Groups V2 store: a group the store refuses, a second run with and without update, and active groups of avatars V2
/// already knows. Runs without a database server.
/// </summary>
[Collection("SQLite stores")]
public sealed class FlotsamImportTests : IDisposable
{
    private readonly string m_file = Path.Combine(Path.GetTempPath(), "flotsam-" + Guid.NewGuid().ToString("N") + ".db");
    private readonly IGroupsData m_v2 = (IGroupsData)typeof(GroupsServiceBase)
        .GetField("m_Database", BindingFlags.Instance | BindingFlags.NonPublic)!
        .GetValue(SqliteGroupsStoreTests.Service)!;

    private const string Schema = """
        CREATE TABLE osagent (AgentID varchar(128) NOT NULL default '', ActiveGroupID varchar(128) NOT NULL default '',
          PRIMARY KEY (AgentID));
        CREATE TABLE osgroup (GroupID varchar(128) NOT NULL default '', Name varchar(255) NOT NULL default '',
          Charter text NOT NULL default '', InsigniaID varchar(128) NOT NULL default '',
          FounderID varchar(128) NOT NULL default '', MembershipFee int NOT NULL default 0,
          OpenEnrollment varchar(255) NOT NULL default '', ShowInList int NOT NULL default 0,
          AllowPublish int NOT NULL default 0, MaturePublish int NOT NULL default 0,
          OwnerRoleID varchar(128) NOT NULL default '', PRIMARY KEY (GroupID));
        CREATE TABLE osgroupinvite (InviteID varchar(128) NOT NULL default '', GroupID varchar(128) NOT NULL default '',
          RoleID varchar(128) NOT NULL default '', AgentID varchar(128) NOT NULL default '',
          TMStamp timestamp NOT NULL default CURRENT_TIMESTAMP, PRIMARY KEY (InviteID));
        CREATE TABLE osgroupmembership (GroupID varchar(128) NOT NULL default '', AgentID varchar(128) NOT NULL default '',
          SelectedRoleID varchar(128) NOT NULL default '', Contribution int NOT NULL default 0,
          ListInProfile int NOT NULL default 1, AcceptNotices int NOT NULL default 1, PRIMARY KEY (GroupID, AgentID));
        CREATE TABLE osgroupnotice (GroupID varchar(128) NOT NULL default '', NoticeID varchar(128) NOT NULL default '',
          Timestamp int NOT NULL default 0, FromName varchar(255) NOT NULL default '',
          Subject varchar(255) NOT NULL default '', Message text NOT NULL default '',
          BinaryBucket text NOT NULL default '', PRIMARY KEY (GroupID, NoticeID));
        CREATE TABLE osgrouprolemembership (GroupID varchar(128) NOT NULL default '', RoleID varchar(128) NOT NULL default '',
          AgentID varchar(128) NOT NULL default '', PRIMARY KEY (GroupID, RoleID, AgentID));
        CREATE TABLE osrole (GroupID varchar(128) NOT NULL default '', RoleID varchar(128) NOT NULL default '',
          Name varchar(255) NOT NULL default '', Description varchar(255) NOT NULL default '',
          Title varchar(255) NOT NULL default '', Powers bigint NOT NULL default 0, PRIMARY KEY (GroupID, RoleID));
        """;

    public FlotsamImportTests() => Sql(Schema);

    public void Dispose()
    {
        SQLiteConnection.ClearAllPools();
        try { File.Delete(m_file); } catch (IOException) { }
    }

    private SQLiteConnection Open() => new("Data Source=" + m_file + ";Version=3;Pooling=False");

    private void Sql(string sql)
    {
        using var c = Open();
        c.Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = sql;
        cmd.ExecuteNonQuery();
    }

    private V2Import.Report Import(IGroupsData target, bool dryRun = false, bool update = false)
        => new V2Import(Open, target).Run(dryRun, update);

    /// <summary>A Flotsam group with an Everyone and an Officers role, a founder and a member, an invitation and a notice.</summary>
    private (UUID Group, UUID Officers, string Founder, string Member) FlotsamGroup(string name)
    {
        UUID g = UUID.Random(), officers = UUID.Random();
        string founder = UUID.Random().ToString(), member = UUID.Random().ToString();
        Sql($"INSERT INTO osgroup (GroupID, Name, Charter, FounderID, OwnerRoleID, ShowInList) VALUES ('{g}', '{name}', 'A charter', '{founder}', '{officers}', 1)");
        Sql($"INSERT INTO osrole VALUES ('{g}', '{UUID.Zero}', 'Everyone', '', 'Member', {(ulong)GroupsService.DefaultEveryonePowers})");
        Sql($"INSERT INTO osrole VALUES ('{g}', '{officers}', 'Officers', '', 'Officer', {(ulong)GroupsService.OfficersPowers})");
        Sql($"INSERT INTO osgroupmembership (GroupID, AgentID, SelectedRoleID) VALUES ('{g}', '{founder}', '{officers}')");
        Sql($"INSERT INTO osgroupmembership (GroupID, AgentID, SelectedRoleID) VALUES ('{g}', '{member}', '{UUID.Zero}')");
        Sql($"INSERT INTO osgrouprolemembership VALUES ('{g}', '{UUID.Zero}', '{founder}')");
        Sql($"INSERT INTO osgrouprolemembership VALUES ('{g}', '{officers}', '{founder}')");
        Sql($"INSERT INTO osgrouprolemembership VALUES ('{g}', '{UUID.Zero}', '{member}')");
        Sql($"INSERT INTO osgroupinvite (InviteID, GroupID, RoleID, AgentID) VALUES ('{UUID.Random()}', '{g}', '{UUID.Zero}', '{UUID.Random()}')");
        Sql($"INSERT INTO osgroupnotice VALUES ('{g}', '{UUID.Random()}', 1, 'Founder', 'Hello', 'Welcome', '')");
        return (g, officers, founder, member);
    }

    /// <summary>Passes every call to the store, but refuses to store the groups named.</summary>
    public class Refusing : DispatchProxy
    {
        public IGroupsData? Inner;
        public HashSet<UUID> Refused = new();

        protected override object? Invoke(MethodInfo? method, object?[]? args)
        {
            ArgumentNullException.ThrowIfNull(method);
            if (method.Name == nameof(IGroupsData.StoreGroup) && args?[0] is GroupData g && Refused.Contains(g.GroupID))
                return false;
            try { return method.Invoke(Inner, args); }
            catch (TargetInvocationException e) { throw e.InnerException ?? e; }
        }

        public static IGroupsData Around(IGroupsData inner, params UUID[] refused)
        {
            IGroupsData proxy = Create<IGroupsData, Refusing>();
            var r = (Refusing)(object)proxy;
            r.Inner = inner;
            r.Refused = new HashSet<UUID>(refused);
            return proxy;
        }
    }

    [Fact]
    public void AGroupTheStoreRefusesIsReportedAndNoneOfItsRowsAreCopied()
    {
        string tag = Guid.NewGuid().ToString("N")[..8];
        var kept = FlotsamGroup("Kept " + tag);
        var refused = FlotsamGroup("Refused " + tag);

        V2Import.Report r = Import(Refusing.Around(m_v2, refused.Group));

        Assert.Equal(1, r.Groups);
        Assert.Equal(1, r.GroupsNotStored);
        Assert.Contains(r.Skipped, s => s.Contains(refused.Group.ToString()) && s.Contains("refused"));
        Assert.Contains("1 groups the store refused", r.ToString());
        // the group kept is there with its rows; the refused one has none
        Assert.NotNull(m_v2.RetrieveGroup(kept.Group));
        Assert.NotNull(m_v2.RetrieveMember(kept.Group, kept.Member));
        Assert.Null(m_v2.RetrieveGroup(refused.Group));
        Assert.Empty(m_v2.RetrieveRoles(refused.Group));
        Assert.Empty(m_v2.RetrieveMembers(refused.Group));
        Assert.Empty(m_v2.RetrieveRolesMembers(refused.Group));
        Assert.Empty(m_v2.RetrieveNotices(refused.Group));
        // 2 roles, 2 members, 3 role memberships, 1 invitation, 1 notice: those of the group kept only
        Assert.Equal(2, r.Roles);
        Assert.Equal(2, r.Members);
        Assert.Equal(3, r.RoleMembers);
        Assert.Equal(1, r.Invites);
        Assert.Equal(1, r.Notices);

        // once the store takes it, the next run copies it
        V2Import.Report again = Import(m_v2);
        Assert.Equal(1, again.Groups);
        Assert.Equal(0, again.GroupsNotStored);
        Assert.NotNull(m_v2.RetrieveMember(refused.Group, refused.Founder));
    }

    [Fact]
    public void ASecondRunCopiesWhatGroupsAlreadyCopiedLackOnlyWithUpdate()
    {
        string tag = Guid.NewGuid().ToString("N")[..8];
        var g = FlotsamGroup("Catch up " + tag);
        Assert.Equal(1, Import(m_v2).Groups);

        // meanwhile, in V2: the officers' title changed and someone was banned; in Flotsam: a new member, a new role
        // held by the founder, a new invitation and a new notice, and the banned avatar joined
        RoleData officers = m_v2.RetrieveRole(g.Group, g.Officers);
        officers.Data["Title"] = "Changed in V2";
        Assert.True(m_v2.StoreRole(officers));
        string banned = UUID.Random().ToString();
        Assert.True(m_v2.StoreBan(new BanData { GroupID = g.Group, PrincipalID = banned, Data = new() { ["BanTime"] = "1" } }));

        string newcomer = UUID.Random().ToString();
        UUID builders = UUID.Random(), invite = UUID.Random(), notice = UUID.Random();
        Sql($"INSERT INTO osgroupmembership (GroupID, AgentID) VALUES ('{g.Group}', '{newcomer}')");
        Sql($"INSERT INTO osgroupmembership (GroupID, AgentID) VALUES ('{g.Group}', '{banned}')");
        Sql($"INSERT INTO osrole VALUES ('{g.Group}', '{builders}', 'Builders', '', 'Builder', 0)");
        Sql($"INSERT INTO osgrouprolemembership VALUES ('{g.Group}', '{builders}', '{g.Founder}')");
        Sql($"UPDATE osrole SET Title = 'Changed in Flotsam' WHERE RoleID = '{g.Officers}'");
        Sql($"INSERT INTO osgroupinvite (InviteID, GroupID, RoleID, AgentID) VALUES ('{invite}', '{g.Group}', '{UUID.Zero}', '{UUID.Random()}')");
        // an invitation V2 has for someone, and another one in Flotsam for the same person: V2's is kept
        string invitee = UUID.Random().ToString();
        UUID v2Invite = UUID.Random(), flotsamInvite = UUID.Random();
        Assert.True(m_v2.StoreInvitation(new InvitationData { InviteID = v2Invite, GroupID = g.Group, RoleID = g.Officers, PrincipalID = invitee, Data = new() }));
        Sql($"INSERT INTO osgroupinvite (InviteID, GroupID, RoleID, AgentID) VALUES ('{flotsamInvite}', '{g.Group}', '{UUID.Zero}', '{invitee}')");
        Sql($"INSERT INTO osgroupnotice VALUES ('{g.Group}', '{notice}', 2, 'Founder', 'Later', 'News', '')");

        // without update the group is left as it is, as before
        V2Import.Report plain = Import(m_v2);
        Assert.Equal(0, plain.Groups);
        Assert.Equal(1, plain.GroupsAlreadyThere);
        Assert.Equal(0, plain.GroupsUpdated);
        Assert.Equal(0, plain.Members);
        Assert.Null(m_v2.RetrieveMember(g.Group, newcomer));

        // the dry run with update counts what is missing and writes nothing
        V2Import.Report dry = Import(m_v2, dryRun: true, update: true);
        Assert.Equal(1, dry.GroupsUpdated);
        Assert.Equal(1, dry.Members);
        Assert.Null(m_v2.RetrieveMember(g.Group, newcomer));

        V2Import.Report update = Import(m_v2, update: true);
        Assert.Equal(0, update.Groups);
        Assert.Equal(1, update.GroupsUpdated);
        Assert.Equal(1, update.Roles);         // Builders
        Assert.Equal(1, update.Members);       // the newcomer; the banned avatar is not added
        Assert.Equal(2, update.RoleMembers);   // founder in Builders, the newcomer in Everyone
        Assert.Equal(1, update.Invites);
        Assert.Equal(1, update.Notices);
        Assert.Contains(update.Skipped, s => s.Contains(banned) && s.Contains("banned"));

        Assert.NotNull(m_v2.RetrieveMember(g.Group, newcomer));
        Assert.NotNull(m_v2.RetrieveRoleMember(g.Group, UUID.Zero, newcomer));
        Assert.NotNull(m_v2.RetrieveRoleMember(g.Group, builders, g.Founder));
        Assert.Null(m_v2.RetrieveMember(g.Group, banned));
        Assert.NotNull(m_v2.RetrieveInvitation(invite));
        Assert.Equal(v2Invite, m_v2.RetrieveInvitation(g.Group, invitee).InviteID);
        Assert.Equal(g.Officers, m_v2.RetrieveInvitation(g.Group, invitee).RoleID);
        Assert.NotNull(m_v2.RetrieveNotice(notice));
        // what V2 has is not overwritten
        Assert.Equal("Changed in V2", m_v2.RetrieveRole(g.Group, g.Officers).Data["Title"]);

        // and again: nothing is missing any more
        V2Import.Report third = Import(m_v2, update: true);
        Assert.Equal(0, third.Roles + third.Members + third.RoleMembers + third.Invites + third.Notices);
    }

    [Fact]
    public void AnActiveGroupIsCopiedForAnAvatarV2KnowsWithoutOne()
    {
        string tag = Guid.NewGuid().ToString("N")[..8];
        var g = FlotsamGroup("Active " + tag);
        string stranger = UUID.Random().ToString();          // not a member of the group
        string chosen = UUID.Random().ToString();            // a member who has an active group in V2 already
        UUID other = UUID.Random();
        Sql($"INSERT INTO osgroupmembership (GroupID, AgentID) VALUES ('{g.Group}', '{chosen}')");
        Sql($"INSERT INTO osagent VALUES ('{g.Founder}', '{g.Group}')");
        Sql($"INSERT INTO osagent VALUES ('{g.Member}', '{g.Group}')");
        Sql($"INSERT INTO osagent VALUES ('{stranger}', '{g.Group}')");
        Sql($"INSERT INTO osagent VALUES ('{chosen}', '{g.Group}')");

        // the founder and the member logged in to a region running V2 already: rows with no active group
        Assert.True(m_v2.StorePrincipal(new PrincipalData { PrincipalID = g.Founder, ActiveGroupID = UUID.Zero }));
        Assert.True(m_v2.StorePrincipal(new PrincipalData { PrincipalID = g.Member, ActiveGroupID = UUID.Zero }));
        Assert.True(m_v2.StorePrincipal(new PrincipalData { PrincipalID = chosen, ActiveGroupID = other }));

        V2Import.Report r = Import(m_v2);

        Assert.Equal(2, r.Principals);
        Assert.Equal(g.Group, m_v2.RetrievePrincipal(g.Founder).ActiveGroupID);
        Assert.Equal(g.Group, m_v2.RetrievePrincipal(g.Member).ActiveGroupID);
        Assert.Equal(other, m_v2.RetrievePrincipal(chosen).ActiveGroupID);   // kept
        Assert.Null(m_v2.RetrievePrincipal(stranger));                        // not a member: no active group given
    }
}
