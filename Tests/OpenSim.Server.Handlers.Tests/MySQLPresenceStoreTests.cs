/*
 * Copyright (c) 2026, Tranquillity - OpenSimulator NGC
 * Utopia Skye LLC
 *
 * This Source Code Form is subject to the terms of the
 * Mozilla Public License, v. 2.0. If a copy of the MPL was not distributed
 * with this file, You can obtain one at http://mozilla.org/MPL/2.0/.
 */

using System.Globalization;
using MySqlConnector;
using OpenMetaverse;
using OpenSim.Data;
using OpenSim.Data.MySQL;
using Xunit;
using Assert = Xunit.Assert;

namespace OpenSim.Server.Handlers.Tests;

/// <summary>
/// A Presence row fetched from a real MySQL server can be stored again unchanged, whatever the process culture.
/// Each test uses its own database and drops it afterwards.
/// </summary>
public sealed class MySQLPresenceStoreTests : IDisposable
{
    private readonly List<Action> m_cleanup = new();

    public void Dispose()
    {
        foreach (Action a in m_cleanup)
            a();
    }

    private (MySQLPresenceData, string) Store()
    {
        string? server = Environment.GetEnvironmentVariable(MySQLServerFactAttribute.EnvVar);
        Assert.False(string.IsNullOrEmpty(server), MySQLServerFactAttribute.EnvVar + " is not set");
        string name = "presence_" + Guid.NewGuid().ToString("N");
        string admin = new MySqlConnectionStringBuilder(server) { Database = "", Pooling = false }.ConnectionString;
        string conn = new MySqlConnectionStringBuilder(server) { Database = name }.ConnectionString;

        Execute(admin, $"CREATE DATABASE `{name}`");
        m_cleanup.Add(() =>
        {
            using (MySqlConnection c = new MySqlConnection(conn))
                MySqlConnection.ClearPool(c);
            Execute(admin, $"DROP DATABASE IF EXISTS `{name}`");
        });
        return (new MySQLPresenceData(conn, "Presence"), conn);
    }

    private static void Execute(string connectionString, string sql)
    {
        using MySqlConnection c = new MySqlConnection(connectionString);
        c.Open();
        using MySqlCommand cmd = c.CreateCommand();
        cmd.CommandText = sql;
        cmd.ExecuteNonQuery();
    }

    private static DateTime LastSeen(string connectionString, UUID sessionID)
    {
        using MySqlConnection c = new MySqlConnection(connectionString);
        c.Open();
        using MySqlCommand cmd = c.CreateCommand();
        cmd.CommandText = "SELECT LastSeen FROM Presence WHERE SessionID = @s";
        cmd.Parameters.AddWithValue("@s", sessionID.ToString());
        return Convert.ToDateTime(cmd.ExecuteScalar(), CultureInfo.InvariantCulture);
    }

    private void RestoreFetchedReportedSession(string cultureName)
    {
        (MySQLPresenceData db, string conn) = Store();
        UUID sessionID = UUID.Random();
        UUID regionID = UUID.Random();
        PresenceData login = new PresenceData
        {
            UserID = UUID.Random().ToString(),
            RegionID = UUID.Zero,
            SessionID = sessionID,
            Data = new Dictionary<string, string> { ["SecureSessionID"] = UUID.Random().ToString() }
        };
        Assert.True(db.Store(login), "the login session was not stored");
        Assert.True(db.ReportAgent(sessionID, regionID), "ReportAgent did not update the session");
        DateTime reported = LastSeen(conn, sessionID);

        CultureInfo savedCulture = CultureInfo.CurrentCulture;
        CultureInfo savedUICulture = CultureInfo.CurrentUICulture;
        bool stored;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo(cultureName);
            CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo(cultureName);
            PresenceData fetched = db.Get(sessionID);
            Assert.NotNull(fetched);
            stored = db.Store(fetched);
        }
        finally
        {
            CultureInfo.CurrentCulture = savedCulture;
            CultureInfo.CurrentUICulture = savedUICulture;
        }

        Assert.True(stored, $"a fetched Presence row could not be stored again under culture '{cultureName}'");
        Assert.Equal(reported, LastSeen(conn, sessionID));
        Assert.Equal(regionID, db.Get(sessionID).RegionID);
    }

    [MySQLServerFact]
    public void Store_FetchedReportedSessionUnderEnUs_IsStoredUnchanged()
    {
        RestoreFetchedReportedSession("en-US");
    }

    [MySQLServerFact]
    public void Store_FetchedReportedSessionUnderInvariantCulture_IsStoredUnchanged()
    {
        RestoreFetchedReportedSession("");
    }

    [MySQLServerFact]
    public void Store_FetchedReportedSessionUnderSvSe_IsStoredUnchanged()
    {
        RestoreFetchedReportedSession("sv-SE");
    }
}
