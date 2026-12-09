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
using OpenSim.Data;
using OpenSim.Data.SQLite;
using Xunit;
using Assert = Xunit.Assert;

namespace OpenSim.Server.Handlers.Tests;

/// <summary>
/// A SQLite accounts table from v1.1.2 where the operator had added DisplayName by hand (v1.1.2 could not create an
/// account without it): UserAccount version 4 fails on the duplicate column, is recorded as done, and NameChanged is
/// never added, so every account the service creates fails. The store adds what is missing.
/// </summary>
public sealed class SqliteUserAccountColumnsTests : IDisposable
{
    private readonly string m_file = Path.Combine(Path.GetTempPath(), "useraccount-columns-" + Guid.NewGuid().ToString("N") + ".db");
    private readonly SQLiteConnection m_conn;

    public SqliteUserAccountColumnsTests()
    {
        m_conn = new SQLiteConnection("Data Source=" + m_file + ";Version=3;Pooling=False");
        m_conn.Open();
    }

    public void Dispose()
    {
        m_conn.Dispose();
        SQLiteConnection.ClearAllPools();
        try { File.Delete(m_file); } catch (IOException) { }
    }

    private void Exec(string sql)
    {
        using var cmd = new SQLiteCommand(sql, m_conn);
        cmd.ExecuteNonQuery();
    }

    private HashSet<string> Columns()
    {
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        using var cmd = new SQLiteCommand("PRAGMA table_info(UserAccounts)", m_conn);
        using var r = cmd.ExecuteReader();
        while (r.Read())
            names.Add(r["name"].ToString()!);
        return names;
    }

    /// <summary>The database as the v1.1.2 operator left it: UserAccount at version 3, DisplayName added by hand.</summary>
    private void V112WithDisplayNameAddedByHand()
    {
        new Migration(m_conn, typeof(SQLiteUserAccountData).Assembly, "UserAccount").Update();
        Exec("ALTER TABLE UserAccounts DROP COLUMN UserCountry");
        Exec("ALTER TABLE UserAccounts DROP COLUMN NameChanged");
        Exec("UPDATE migrations SET version = 3 WHERE name = 'UserAccount'");
        Assert.Contains("DisplayName", Columns());
    }

    [Fact]
    public void AColumnAFailedVersionDidNotAddIsAdded()
    {
        V112WithDisplayNameAddedByHand();

        // the upgrade: version 4 fails on DisplayName and is recorded as done; version 5 adds UserCountry
        new Migration(m_conn, typeof(SQLiteUserAccountData).Assembly, "UserAccount").Update();
        Assert.DoesNotContain("NameChanged", Columns());

        IReadOnlyList<string> added = SQLiteUserAccountData.AddMissingColumns(m_conn, "UserAccounts");

        Assert.Equal(new[] { "NameChanged" }, added);
        Assert.Contains("NameChanged", Columns());
        // an account as the service writes it can be stored
        Exec("INSERT INTO UserAccounts (PrincipalID, ScopeID, FirstName, LastName, Email, ServiceURLs, Created, " +
             "DisplayName, NameChanged, UserCountry) VALUES ('11111111-1111-1111-1111-111111111111', " +
             "'00000000-0000-0000-0000-000000000000', 'Test', 'User', '', '', 0, '', 0, '')");
    }

    [Fact]
    public void ATableWithEveryColumnIsLeftAsItIs()
    {
        new Migration(m_conn, typeof(SQLiteUserAccountData).Assembly, "UserAccount").Update();
        HashSet<string> before = Columns();

        Assert.Empty(SQLiteUserAccountData.AddMissingColumns(m_conn, "UserAccounts"));
        Assert.Equal(before.OrderBy(c => c), Columns().OrderBy(c => c));
    }

    [Fact]
    public void NoTableNothingToDo() => Assert.Empty(SQLiteUserAccountData.AddMissingColumns(m_conn, "NoSuchTable"));
}
