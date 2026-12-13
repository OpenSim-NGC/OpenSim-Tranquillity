/*
 * Copyright (c) 2026, Tranquillity - OpenSimulator NGC
 * Utopia Skye LLC
 *
 * This Source Code Form is subject to the terms of the
 * Mozilla Public License, v. 2.0. If a copy of the MPL was not distributed
 * with this file, You can obtain one at http://mozilla.org/MPL/2.0/.
 */

using System.Collections.Generic;
using Npgsql;
using OpenMetaverse;
using OpenSim.Data;
using OpenSim.Data.PGSQL;
using OpenSim.Framework;
using Xunit;

namespace OpenSim.Server.Handlers.Tests;

/// <summary>
/// The Groups service deletes notices and invitations older than two weeks once a day. On PostgreSQL the statements
/// cast "TMStamp" to abstime, a type PostgreSQL 12 removed, so they failed and nothing was ever deleted.
///
/// Opt-in (OPENSIM_TEST_PGSQL): each test gets a new database, dropped when it ends. No process-wide state.
/// </summary>
public sealed class PGSQLGroupsCleanupTests : IDisposable
{
    private Action? m_cleanup;

    public void Dispose()
    {
        try { m_cleanup?.Invoke(); } catch { /* best effort */ }
        m_cleanup = null;
    }

    [PGSQLServerFact]
    public void DeleteOldNotices_DeletesNoticesOlderThanTwoWeeks()
    {
        string conn = NewDatabase();
        PGSQLGroupsData store = new PGSQLGroupsData(conn, "os_groups");
        UUID group = UUID.Random();
        uint now = (uint)Util.UnixTimeSinceEpoch();
        NoticeData old = Notice(group, now - 15 * 24 * 3600);
        NoticeData recent = Notice(group, now - 13 * 24 * 3600);
        Assert.True(store.StoreNotice(old));
        Assert.True(store.StoreNotice(recent));

        store.DeleteOldNotices();

        Assert.Null(store.RetrieveNotice(old.NoticeID));
        Assert.NotNull(store.RetrieveNotice(recent.NoticeID));
    }

    [PGSQLServerFact]
    public void DeleteOldInvites_DeletesInvitationsOlderThanTwoWeeks()
    {
        string conn = NewDatabase();
        PGSQLGroupsData store = new PGSQLGroupsData(conn, "os_groups");
        UUID group = UUID.Random();
        InvitationData old = Invitation(group);
        InvitationData recent = Invitation(group);
        Assert.True(store.StoreInvitation(old));
        Assert.True(store.StoreInvitation(recent));
        // The column defaults to now() on insert; date the rows back as the days pass.
        Execute(conn, $"UPDATE os_groups_invites SET \"TMStamp\" = now() - interval '15 days' WHERE \"InviteID\" = '{old.InviteID}'");
        Execute(conn, $"UPDATE os_groups_invites SET \"TMStamp\" = now() - interval '13 days' WHERE \"InviteID\" = '{recent.InviteID}'");

        store.DeleteOldInvites();

        Assert.Null(store.RetrieveInvitation(old.InviteID));
        Assert.NotNull(store.RetrieveInvitation(recent.InviteID));
    }

    private static NoticeData Notice(UUID group, uint stamp) => new()
    {
        GroupID = group,
        NoticeID = UUID.Random(),
        Data = new Dictionary<string, string>
        {
            ["TMStamp"] = stamp.ToString(), ["FromName"] = "Test", ["Subject"] = "s", ["Message"] = "m",
            ["HasAttachment"] = "0", ["AttachmentType"] = "0", ["AttachmentName"] = "",
            ["AttachmentItemID"] = UUID.Zero.ToString(), ["AttachmentOwnerID"] = "",
        },
    };

    private static InvitationData Invitation(UUID group) => new()
    {
        InviteID = UUID.Random(), GroupID = group, RoleID = UUID.Zero,
        PrincipalID = UUID.Random().ToString(), Data = new Dictionary<string, string>(),
    };

    private string NewDatabase()
    {
        string server = Environment.GetEnvironmentVariable(PGSQLServerFactAttribute.EnvVar)!;
        string name = "groupsclean_" + Guid.NewGuid().ToString("N");
        string admin = new NpgsqlConnectionStringBuilder(server) { Database = "postgres", Pooling = false }.ConnectionString;
        string conn = new NpgsqlConnectionStringBuilder(server) { Database = name }.ConnectionString;

        Execute(admin, $"CREATE DATABASE \"{name}\"");
        m_cleanup = () =>
        {
            using (NpgsqlConnection c = new NpgsqlConnection(conn))
                NpgsqlConnection.ClearPool(c);
            Execute(admin, $"DROP DATABASE IF EXISTS \"{name}\"");
        };
        return conn;
    }

    private static void Execute(string conn, string sql)
    {
        using NpgsqlConnection c = new NpgsqlConnection(conn);
        c.Open();
        using NpgsqlCommand cmd = new NpgsqlCommand(sql, c);
        cmd.ExecuteNonQuery();
    }
}
