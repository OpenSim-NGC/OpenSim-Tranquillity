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

using System.Data;
using System.Data.SQLite;
using Microsoft.Extensions.Logging;
using OpenMetaverse;
using OpenSim.Framework;

namespace OpenSim.Data.SQLite;

public class SQLiteUserAccountData : SQLiteGenericTableHandler<UserAccountData>, IUserAccountData
{
    private static readonly ILogger m_log = LoggerProvider.CreateLogger(typeof(SQLiteUserAccountData));

    /// <summary>
    /// The columns UserAccount versions 4 and 5 add, which the account service writes on every account. A version that
    /// fails is recorded as done (Migration.Update), and SQLite has no ADD COLUMN IF NOT EXISTS: a database where one of
    /// them was already added by hand (v1.1.2 could not create an account without DisplayName) failed version 4 on the
    /// duplicate column and never got the other, and every account creation then failed.
    /// </summary>
    private static readonly (string Name, string Definition)[] s_addedColumns =
    {
        ("DisplayName", "VARCHAR(31) NULL"),
        ("NameChanged", "INTEGER NULL DEFAULT 0"),
        ("UserCountry", "VARCHAR(100) NOT NULL DEFAULT ''"),
    };

    private static readonly object s_columnsLock = new();
    private static readonly HashSet<string> s_columnsChecked = new(StringComparer.OrdinalIgnoreCase);

    public SQLiteUserAccountData(string connectionString, string realm)
            : base(connectionString, realm, "UserAccount")
    {
        lock (s_columnsLock)
        {
            if (s_columnsChecked.Add(m_Realm))
                AddMissingColumns(m_Connection, m_Realm);
        }
    }

    /// <summary>
    /// Adds to the accounts table <paramref name="realm"/> any of the columns versions 4 and 5 add that it lacks, after
    /// the migrations ran; returns the columns added. Nothing when the table does not exist.
    /// </summary>
    public static IReadOnlyList<string> AddMissingColumns(SQLiteConnection connection, string realm)
    {
        var present = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        using (SQLiteCommand cmd = new SQLiteCommand($"PRAGMA table_info(`{realm}`)", connection))
        using (IDataReader r = cmd.ExecuteReader())
            while (r.Read())
                present.Add(r["name"].ToString());

        var added = new List<string>();
        if (present.Count == 0)
            return added;
        foreach (var (name, definition) in s_addedColumns)
        {
            if (present.Contains(name))
                continue;
            using SQLiteCommand add = new SQLiteCommand($"ALTER TABLE `{realm}` ADD `{name}` {definition}", connection);
            add.ExecuteNonQuery();
            added.Add(name);
            m_log.LogWarning("[SQLITE USER ACCOUNTS]: {0} had no {1} column, though its migrations are recorded as done; added it",
                realm, name);
        }
        return added;
    }

    public UserAccountData[] GetUsers(UUID scopeID, string query)
    {
        // Words shorter than three characters are not searched.
        string[] words = UserSearchWords.From(query);

        if (words.Length == 0)
            return new UserAccountData[0];

        if (words.Length > 2)
            return new UserAccountData[0];

        using (SQLiteCommand cmd = new SQLiteCommand())
        {
            if (words.Length == 1)
            {
                cmd.CommandText = String.Format("select * from {0} where (ScopeID=:ScopeID or ScopeID='00000000-0000-0000-0000-000000000000') and (FirstName like :search or LastName like :search)",
                    m_Realm);
                cmd.Parameters.Add(new SQLiteParameter(":ScopeID", scopeID.ToString()));
                cmd.Parameters.Add(new SQLiteParameter(":search", words[0] + "%"));
            }
            else
            {
                cmd.CommandText = String.Format("select * from {0} where (ScopeID=:ScopeID or ScopeID='00000000-0000-0000-0000-000000000000') and (FirstName like :searchFirst or LastName like :searchLast)",
                    m_Realm);
                cmd.Parameters.Add(new SQLiteParameter(":ScopeID", scopeID.ToString()));
                cmd.Parameters.Add(new SQLiteParameter(":searchFirst", words[0] + "%"));
                cmd.Parameters.Add(new SQLiteParameter(":searchLast", words[1] + "%"));
            }

            return DoQuery(cmd);
        }
    }

    /// <summary>
    /// The accounts matching a condition the account service builds (GetUserAccounts' id list,
    /// GetUserAccountsWhere), in the scope or the default one, as the MySQL and PostgreSQL stores do. It returned
    /// nothing at all, so every multi-account lookup on a SQLite grid or standalone came back empty.
    /// </summary>
    public UserAccountData[] GetUsersWhere(UUID scopeID, string where)
    {
        using (SQLiteCommand cmd = new SQLiteCommand())
        {
            if (!scopeID.IsZero())
            {
                where = "(ScopeID=:ScopeID or ScopeID='00000000-0000-0000-0000-000000000000') and (" + where + ")";
                cmd.Parameters.Add(new SQLiteParameter(":ScopeID", scopeID.ToString()));
            }

            cmd.CommandText = String.Format("select * from {0} where " + where, m_Realm);

            return DoQuery(cmd);
        }
    }
}
