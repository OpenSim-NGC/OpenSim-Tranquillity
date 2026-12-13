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

using System.Reflection;
using Microsoft.Extensions.Logging;
using OpenSim.Framework;
using OpenMetaverse;
using MySqlConnector;

namespace OpenSim.Data.MySQL;

public class MySQLGroupsData : IGroupsData
{
    private static readonly ILogger m_log = LoggerProvider.CreateLogger(MethodBase.GetCurrentMethod().DeclaringType);
    private static int s_charsetChecked;

    private MySqlGroupsGroupsHandler m_Groups;
    private MySqlGroupsMembershipHandler m_Membership;
    private MySqlGroupsRolesHandler m_Roles;
    private MySqlGroupsRoleMembershipHandler m_RoleMembership;
    private MySqlGroupsInvitesHandler m_Invites;
    private MySqlGroupsNoticesHandler m_Notices;
    private MySqlGroupsPrincipalsHandler m_Principals;
    private MySqlGroupsBansHandler m_Bans;

    public MySQLGroupsData(string connectionString, string realm)
    {
        m_Groups = new MySqlGroupsGroupsHandler(connectionString, realm + "_groups", realm + "_Store");
        m_Membership = new MySqlGroupsMembershipHandler(connectionString, realm + "_membership");
        m_Roles = new MySqlGroupsRolesHandler(connectionString, realm + "_roles");
        m_RoleMembership = new MySqlGroupsRoleMembershipHandler(connectionString, realm + "_rolemembership");
        m_Invites = new MySqlGroupsInvitesHandler(connectionString, realm + "_invites");
        m_Notices = new MySqlGroupsNoticesHandler(connectionString, realm + "_notices");
        m_Principals = new MySqlGroupsPrincipalsHandler(connectionString, realm + "_principals");
        m_Bans = new MySqlGroupsBansHandler(connectionString, realm + "_bans");

        if (Interlocked.Exchange(ref s_charsetChecked, 1) == 0)
            WarnIfNotUtf8mb4(connectionString, realm);
    }

    /// <summary>
    /// os_groups_Store version 6 converts the groups tables to utf8mb4. A failed migration step is recorded as done
    /// (Migration.Update), so if the conversion failed (for example on a server without large index prefixes) it
    /// is never tried again: say so at start, with what to run.
    /// </summary>
    private static void WarnIfNotUtf8mb4(string connectionString, string realm)
    {
        try
        {
            IReadOnlyList<string> tables = TablesNotUtf8mb4(connectionString, realm);
            if (tables.Count == 0)
                return;
            m_log.LogWarning("[MYSQL GROUPS]: {0} are not utf8mb4 (os_groups_Store version 6 did not apply; see its migration " +
                "warning), so group names, notices and members with an emoji or a non-Latin name cannot be stored. On " +
                "MySQL 5.7 or MariaDB 10.2 or later with large index prefixes, run for each: ALTER TABLE `<table>` " +
                "ROW_FORMAT=DYNAMIC, CONVERT TO CHARACTER SET utf8mb4 COLLATE utf8mb4_general_ci;",
                string.Join(", ", tables));
        }
        catch (Exception e)
        {
            m_log.LogDebug("[MYSQL GROUPS]: could not check the groups tables' character set: {0}", e.Message);
        }
    }

    /// <summary>The groups tables (<paramref name="realm"/>_*) of the connection's database with a column that is not utf8mb4.</summary>
    public static IReadOnlyList<string> TablesNotUtf8mb4(string connectionString, string realm)
    {
        using var c = new MySqlConnection(connectionString);
        c.Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "SELECT DISTINCT TABLE_NAME FROM information_schema.COLUMNS WHERE TABLE_SCHEMA = DATABASE() " +
            "AND TABLE_NAME LIKE ?prefix AND CHARACTER_SET_NAME IS NOT NULL AND CHARACTER_SET_NAME <> 'utf8mb4' ORDER BY TABLE_NAME";
        cmd.Parameters.AddWithValue("?prefix", realm.Replace("_", "\\_") + "\\_%");
        var tables = new List<string>();
        using (var r = cmd.ExecuteReader())
            while (r.Read())
                tables.Add(r.GetString(0));
        return tables;
    }

    #region groups table
    public bool StoreGroup(GroupData data)
    {
        return m_Groups.Store(data);
    }

    public GroupData RetrieveGroup(UUID groupID)
    {
        GroupData[] groups = m_Groups.Get("GroupID", groupID.ToString());
        if (groups.Length > 0)
            return groups[0];

        return null;
    }

    public GroupData RetrieveGroup(string name)
    {
        GroupData[] groups = m_Groups.Get("Name", name);
        if (groups.Length > 0)
            return groups[0];

        return null;
    }

    public GroupData[] RetrieveGroups(string pattern)
    {
        if (string.IsNullOrEmpty(pattern))
            return m_Groups.Get("ShowInList=1");

        return m_Groups.SearchListed(pattern);
    }

    public bool DeleteGroup(UUID groupID)
    {
        return m_Groups.Delete("GroupID", groupID.ToString());
    }

    public int GroupsCount()
    {
        return (int)m_Groups.GetCount("Location=\"\"");
    }

    #endregion

    #region membership table
    public MembershipData[] RetrieveMembers(UUID groupID)
    {
        return m_Membership.Get("GroupID", groupID.ToString());
    }

    public MembershipData RetrieveMember(UUID groupID, string pricipalID)
    {
        MembershipData[] m = m_Membership.Get(new string[] { "GroupID", "PrincipalID" },
                                              new string[] { groupID.ToString(), pricipalID });
        if (m != null && m.Length > 0)
            return m[0];

        return null;
    }

    public MembershipData[] RetrieveMemberships(string pricipalID)
    {
        return m_Membership.Get("PrincipalID", pricipalID.ToString());
    }

    public bool StoreMember(MembershipData data)
    {
        return m_Membership.Store(data);
    }

    public bool DeleteMember(UUID groupID, string pricipalID)
    {
        return m_Membership.Delete(new string[] { "GroupID", "PrincipalID" },
                                   new string[] { groupID.ToString(), pricipalID });
    }

    public int MemberCount(UUID groupID)
    {
        return (int)m_Membership.GetCount("GroupID", groupID.ToString());
    }
    #endregion

    #region roles table
    public bool StoreRole(RoleData data)
    {
        return m_Roles.Store(data);
    }

    public RoleData RetrieveRole(UUID groupID, UUID roleID)
    {
        RoleData[] data = m_Roles.Get(new string[] { "GroupID", "RoleID" },
                                      new string[] { groupID.ToString(), roleID.ToString() });

        if (data != null && data.Length > 0)
            return data[0];

        return null;
    }

    public RoleData[] RetrieveRoles(UUID groupID)
    {
        //return m_Roles.RetrieveRoles(groupID);
        return m_Roles.Get("GroupID", groupID.ToString());
    }

    public bool DeleteRole(UUID groupID, UUID roleID)
    {
        return m_Roles.Delete(new string[] { "GroupID", "RoleID" },
                              new string[] { groupID.ToString(), roleID.ToString() });
    }

    public int RoleCount(UUID groupID)
    {
        return (int)m_Roles.GetCount("GroupID", groupID.ToString());
    }


    #endregion

    #region rolememberhip table
    public RoleMembershipData[] RetrieveRolesMembers(UUID groupID)
    {
        RoleMembershipData[] data = m_RoleMembership.Get("GroupID", groupID.ToString());

        return data;
    }

    public RoleMembershipData[] RetrieveRoleMembers(UUID groupID, UUID roleID)
    {
        RoleMembershipData[] data = m_RoleMembership.Get(new string[] { "GroupID", "RoleID" },
                                                         new string[] { groupID.ToString(), roleID.ToString() });

        return data;
    }

    public RoleMembershipData[] RetrieveMemberRoles(UUID groupID, string principalID)
    {
        RoleMembershipData[] data = m_RoleMembership.Get(new string[] { "GroupID", "PrincipalID" },
                                                         new string[] { groupID.ToString(), principalID });

        return data;
    }

    public RoleMembershipData RetrieveRoleMember(UUID groupID, UUID roleID, string principalID)
    {
        RoleMembershipData[] data = m_RoleMembership.Get(new string[] { "GroupID", "RoleID", "PrincipalID" },
                                                         new string[] { groupID.ToString(), roleID.ToString(), principalID.ToString() });

        if (data != null && data.Length > 0)
            return data[0];

        return null;
    }

    public int RoleMemberCount(UUID groupID, UUID roleID)
    {
        return (int)m_RoleMembership.GetCount(new string[] { "GroupID", "RoleID" },
                                              new string[] { groupID.ToString(), roleID.ToString() });
    }

    public bool StoreRoleMember(RoleMembershipData data)
    {
        return m_RoleMembership.Store(data);
    }

    public bool DeleteRoleMember(RoleMembershipData data)
    {
        return m_RoleMembership.Delete(new string[] { "GroupID", "RoleID", "PrincipalID"},
                                       new string[] { data.GroupID.ToString(), data.RoleID.ToString(), data.PrincipalID });
    }

    public bool DeleteMemberAllRoles(UUID groupID, string principalID)
    {
        return m_RoleMembership.Delete(new string[] { "GroupID", "PrincipalID" },
                                       new string[] { groupID.ToString(), principalID });
    }

    #endregion

    #region principals table
    public bool StorePrincipal(PrincipalData data)
    {
        return m_Principals.Store(data);
    }

    public PrincipalData RetrievePrincipal(string principalID)
    {
        PrincipalData[] p = m_Principals.Get("PrincipalID", principalID);
        if (p != null && p.Length > 0)
            return p[0];

        return null;
    }

    public bool DeletePrincipal(string principalID)
    {
        return m_Principals.Delete("PrincipalID", principalID);
    }
    #endregion

    #region invites table

    public bool StoreInvitation(InvitationData data)
    {
        return m_Invites.Store(data);
    }

    public InvitationData RetrieveInvitation(UUID inviteID)
    {
        InvitationData[] invites = m_Invites.Get("InviteID", inviteID.ToString());

        if (invites != null && invites.Length > 0)
            return invites[0];

        return null;
    }

    public InvitationData RetrieveInvitation(UUID groupID, string principalID)
    {
        InvitationData[] invites = m_Invites.Get(new string[] { "GroupID", "PrincipalID" },
                                                 new string[] { groupID.ToString(), principalID });

        if (invites != null && invites.Length > 0)
            return invites[0];

        return null;
    }

    public bool DeleteInvite(UUID inviteID)
    {
        return m_Invites.Delete("InviteID", inviteID.ToString());
    }

    public void DeleteOldInvites()
    {
        m_Invites.DeleteOld();
    }

    #endregion

    #region notices table

    public bool StoreNotice(NoticeData data)
    {
        return m_Notices.Store(data);
    }

    public NoticeData RetrieveNotice(UUID noticeID)
    {
        NoticeData[] notices = m_Notices.Get("NoticeID", noticeID.ToString());

        if (notices != null && notices.Length > 0)
            return notices[0];

        return null;
    }

    public NoticeData[] RetrieveNotices(UUID groupID)
    {
        NoticeData[] notices = m_Notices.Get("GroupID", groupID.ToString());

        return notices;
    }

    public bool DeleteNotice(UUID noticeID)
    {
        return m_Notices.Delete("NoticeID", noticeID.ToString());
    }

    public void DeleteOldNotices()
    {
        m_Notices.DeleteOld();
    }

    #endregion

    #region combinations
    public MembershipData RetrievePrincipalGroupMembership(string principalID, UUID groupID)
    {
        // TODO
        return null;
    }
    public MembershipData[] RetrievePrincipalGroupMemberships(string principalID)
    {
        // TODO
        return null;
    }

    #region bans table
    public BanData[] RetrieveBans(UUID groupID) => m_Bans.Get("GroupID", groupID.ToString());

    public BanData RetrieveBan(UUID groupID, string principalID)
    {
        BanData[] bans = m_Bans.Get(new string[] { "GroupID", "PrincipalID" }, new string[] { groupID.ToString(), principalID });
        return bans.Length > 0 ? bans[0] : null;
    }

    public bool StoreBan(BanData data) => m_Bans.Store(data);

    public bool DeleteBan(UUID groupID, string principalID)
        => m_Bans.Delete(new string[] { "GroupID", "PrincipalID" }, new string[] { groupID.ToString(), principalID });
    #endregion

    #region lookups of many rows
    public GroupData[] RetrieveGroupsByID(UUID[] groupIDs)
        => GroupsBatch.Get(groupIDs ?? [], ids => m_Groups.Get("GroupID", ids));

    public RoleData[] RetrieveRolesOfGroups(UUID[] groupIDs)
        => GroupsBatch.Get(groupIDs ?? [], ids => m_Roles.Get("GroupID", ids));

    public RoleMembershipData[] RetrievePrincipalRoles(string principalID)
        => m_RoleMembership.Get("PrincipalID", principalID);
    #endregion

    #endregion
}

public class MySqlGroupsGroupsHandler : MySQLGenericTableHandler<GroupData>
{
    protected override Assembly Assembly
    {
        // WARNING! Moving migrations to this assembly!!!
        get { return GetType().Assembly; }
    }

    public MySqlGroupsGroupsHandler(string connectionString, string realm, string store)
        : base(connectionString, realm, store)
    {
    }

    /// <summary>
    /// The listed groups whose name contains <paramref name="text"/>. The text is a parameter, never part of the
    /// statement, and its % and _ match only themselves.
    /// </summary>
    public GroupData[] SearchListed(string text)
    {
        using (MySqlCommand cmd = new MySqlCommand())
        {
            cmd.CommandText = $"select * from {m_Realm} where ShowInList=1 AND Name LIKE ?pattern ESCAPE '{SqlLike.Escape}'";
            cmd.Parameters.AddWithValue("?pattern", "%" + SqlLike.PrefixPattern(text));
            return DoQuery(cmd);
        }
    }
}

public class MySqlGroupsMembershipHandler : MySQLGenericTableHandler<MembershipData>
{
    protected override Assembly Assembly
    {
        // WARNING! Moving migrations to this assembly!!!
        get { return GetType().Assembly; }
    }

    public MySqlGroupsMembershipHandler(string connectionString, string realm)
        : base(connectionString, realm, string.Empty)
    {
    }

}

public class MySqlGroupsRolesHandler : MySQLGenericTableHandler<RoleData>
{
    protected override Assembly Assembly
    {
        // WARNING! Moving migrations to this assembly!!!
        get { return GetType().Assembly; }
    }

    public MySqlGroupsRolesHandler(string connectionString, string realm)
        : base(connectionString, realm, string.Empty)
    {
    }

}

public class MySqlGroupsRoleMembershipHandler : MySQLGenericTableHandler<RoleMembershipData>
{
    protected override Assembly Assembly
    {
        // WARNING! Moving migrations to this assembly!!!
        get { return GetType().Assembly; }
    }

    public MySqlGroupsRoleMembershipHandler(string connectionString, string realm)
        : base(connectionString, realm, string.Empty)
    {
    }

}

public class MySqlGroupsInvitesHandler : MySQLGenericTableHandler<InvitationData>
{
    protected override Assembly Assembly
    {
        // WARNING! Moving migrations to this assembly!!!
        get { return GetType().Assembly; }
    }

    public MySqlGroupsInvitesHandler(string connectionString, string realm)
        : base(connectionString, realm, string.Empty)
    {
    }

    public void DeleteOld()
    {
        uint now = (uint)Util.UnixTimeSinceEpoch();

        using (MySqlCommand cmd = new MySqlCommand())
        {
            cmd.CommandText = String.Format("delete from {0} where TMStamp < NOW() - INTERVAL 2 WEEK", m_Realm);

            ExecuteNonQuery(cmd);
        }

    }
}

public class MySqlGroupsNoticesHandler : MySQLGenericTableHandler<NoticeData>
{
    protected override Assembly Assembly
    {
        // WARNING! Moving migrations to this assembly!!!
        get { return GetType().Assembly; }
    }

    public MySqlGroupsNoticesHandler(string connectionString, string realm)
        : base(connectionString, realm, string.Empty)
    {
    }

    public void DeleteOld()
    {
        uint now = (uint)Util.UnixTimeSinceEpoch();

        using (MySqlCommand cmd = new MySqlCommand())
        {
            cmd.CommandText = String.Format("delete from {0} where TMStamp < ?tstamp", m_Realm);
            cmd.Parameters.AddWithValue("?tstamp", now - 14 * 24 * 60 * 60); // > 2 weeks old

            ExecuteNonQuery(cmd);
        }

    }
}

public class MySqlGroupsPrincipalsHandler : MySQLGenericTableHandler<PrincipalData>
{
    protected override Assembly Assembly
    {
        // WARNING! Moving migrations to this assembly!!!
        get { return GetType().Assembly; }
    }

    public MySqlGroupsPrincipalsHandler(string connectionString, string realm)
        : base(connectionString, realm, string.Empty)
    {
    }
}

public class MySqlGroupsBansHandler : MySQLGenericTableHandler<BanData>
{
    protected override Assembly Assembly => GetType().Assembly;

    public MySqlGroupsBansHandler(string connectionString, string realm)
        : base(connectionString, realm, string.Empty)
    {
    }
}
