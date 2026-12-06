/*
 * Copyright (c) 2026, Tranquillity - OpenSimulator NGC
 * Utopia Skye LLC
 *
 * This Source Code Form is subject to the terms of the
 * Mozilla Public License, v. 2.0. If a copy of the MPL was not distributed
 * with this file, You can obtain one at http://mozilla.org/MPL/2.0/.
 */

using System.Globalization;
using Npgsql;
using OpenMetaverse;
using OpenSim.Data;
using OpenSim.Data.PGSQL;
using Xunit;
using Assert = Xunit.Assert;

namespace OpenSim.Server.Handlers.Tests;

/// <summary>
/// The Presence LastSeen column on a real PostgreSQL server: a fetched row can be stored again unchanged, and the
/// fetched LastSeen value can be used as a field key. Each test uses its own database and drops it afterwards.
/// </summary>
public sealed class PGSQLPresenceStoreTests : IDisposable
{
    private readonly List<Action> m_cleanup = new();

    public void Dispose()
    {
        foreach (Action a in m_cleanup)
            a();
    }

    private (PGSQLPresenceData, string) Store()
    {
        string? server = Environment.GetEnvironmentVariable(PGSQLServerFactAttribute.EnvVar);
        Assert.False(string.IsNullOrEmpty(server), PGSQLServerFactAttribute.EnvVar + " is not set");
        string name = "presence_" + Guid.NewGuid().ToString("N");
        string admin = new NpgsqlConnectionStringBuilder(server) { Database = "postgres", Pooling = false }.ConnectionString;
        string conn = new NpgsqlConnectionStringBuilder(server) { Database = name }.ConnectionString;

        Execute(admin, $"CREATE DATABASE \"{name}\"");
        m_cleanup.Add(() =>
        {
            using (NpgsqlConnection c = new NpgsqlConnection(conn))
                NpgsqlConnection.ClearPool(c);
            Execute(admin, $"DROP DATABASE IF EXISTS \"{name}\" WITH (FORCE)");
        });
        return (new PGSQLPresenceData(conn, "Presence"), conn);
    }

    private static void Execute(string connectionString, string sql)
    {
        using NpgsqlConnection c = new NpgsqlConnection(connectionString);
        c.Open();
        using NpgsqlCommand cmd = new NpgsqlCommand(sql, c);
        cmd.ExecuteNonQuery();
    }

    private static object? LastSeen(string connectionString, UUID sessionID)
    {
        using NpgsqlConnection c = new NpgsqlConnection(connectionString);
        c.Open();
        using NpgsqlCommand cmd = new NpgsqlCommand("SELECT \"LastSeen\" FROM Presence WHERE \"SessionID\" = @s", c);
        cmd.Parameters.AddWithValue("s", sessionID.Guid);
        return cmd.ExecuteScalar();
    }

    private static UUID LoggedIn(PGSQLPresenceData db)
    {
        UUID sessionID = UUID.Random();
        PresenceData login = new PresenceData
        {
            UserID = UUID.Random().ToString(),
            RegionID = UUID.Zero,
            SessionID = sessionID,
            Data = new Dictionary<string, string> { ["SecureSessionID"] = UUID.Random().ToString() }
        };
        Assert.True(db.Store(login), "the login session was not stored");
        return sessionID;
    }

    private static T InCulture<T>(string cultureName, Func<T> action)
    {
        CultureInfo savedCulture = CultureInfo.CurrentCulture;
        CultureInfo savedUICulture = CultureInfo.CurrentUICulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo(cultureName);
            CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo(cultureName);
            return action();
        }
        finally
        {
            CultureInfo.CurrentCulture = savedCulture;
            CultureInfo.CurrentUICulture = savedUICulture;
        }
    }

    [PGSQLServerFact]
    public void Store_FetchedSessionWithNullLastSeen_IsStoredWithNullLastSeen()
    {
        (PGSQLPresenceData db, string conn) = Store();
        UUID sessionID = LoggedIn(db);
        Assert.Equal(DBNull.Value, LastSeen(conn, sessionID));

        PresenceData fetched = db.Get(sessionID);
        bool stored = db.Store(fetched);

        Assert.True(stored, "the fetched session was not stored again");
        Assert.Equal(DBNull.Value, LastSeen(conn, sessionID));
    }

    [PGSQLServerFact]
    public void Store_FetchedReportedSessionUnderEnUs_IsStoredUnchanged()
    {
        (PGSQLPresenceData db, string conn) = Store();
        UUID sessionID = LoggedIn(db);
        UUID regionID = UUID.Random();
        Assert.True(db.ReportAgent(sessionID, regionID), "ReportAgent did not update the session");
        object? reported = LastSeen(conn, sessionID);
        Assert.IsType<DateTime>(reported);

        bool stored = InCulture("en-US", () => db.Store(db.Get(sessionID)));

        Assert.True(stored, "the fetched reported session was not stored again");
        Assert.Equal(reported, LastSeen(conn, sessionID));
        Assert.Equal(regionID, db.Get(sessionID).RegionID);
    }

    [PGSQLServerFact]
    public void GetAndDelete_ByFetchedLastSeen_FindAndRemoveTheRow()
    {
        (PGSQLPresenceData db, string conn) = Store();
        UUID sessionID = LoggedIn(db);
        Assert.True(db.ReportAgent(sessionID, UUID.Random()), "ReportAgent did not update the session");

        (PresenceData[] found, bool deleted) = InCulture("en-US", () =>
        {
            string lastSeen = db.Get(sessionID).Data["LastSeen"];
            return (db.Get("LastSeen", lastSeen), db.Delete("LastSeen", lastSeen));
        });

        Assert.Equal(sessionID, Assert.Single(found).SessionID);
        Assert.True(deleted, "Delete by the fetched LastSeen removed nothing");
        Assert.Null(db.Get(sessionID));
    }
}
