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
using System.Reflection;
using OpenMetaverse;
using System.Data.SQLite;

using Microsoft.Extensions.Logging;
using OpenSim.Framework;

namespace OpenSim.Data.SQLite;

public class SQLiteAuthenticationData : SQLiteFramework, IAuthenticationData
{
    private static readonly ILogger m_log = LoggerProvider.CreateLogger(MethodBase.GetCurrentMethod().DeclaringType);

    private string m_Realm;
    private List<string> m_ColumnNames;
    private int m_LastExpire;

    protected static SQLiteConnection m_Connection;
    private static bool m_initialized = false;

    protected virtual Assembly Assembly
    {
        get { return GetType().Assembly; }
    }

    public SQLiteAuthenticationData(string connectionString, string realm)
            : base(connectionString)
    {
        m_Realm = realm;

        if (!m_initialized)
        {
            DllmapConfigHelper.RegisterAssembly(typeof(SQLiteConnection).Assembly);

            m_Connection = new SQLiteConnection(SQLiteUtil.WithBusyTimeout(connectionString));
            m_Connection.Open();

            Migration m = new Migration(m_Connection, Assembly, "AuthStore");
            m.Update();

            m_initialized = true;
        }
    }

    public AuthenticationData Get(UUID principalID)
    {
        AuthenticationData ret = new AuthenticationData();
        ret.Data = new Dictionary<string, object>();

        using (SQLiteCommand cmd = new SQLiteCommand("select * from `" + m_Realm + "` where UUID = :PrincipalID"))
        {
            cmd.Parameters.Add(new SQLiteParameter(":PrincipalID", principalID.ToString()));

            // Read and closed under the connection's lock: the connection is shared by every thread using the store,
            // and only the first row is read, so a reader left open kept its statement unfinished (with a read lock
            // on the file) until it was finalized.
            lock (m_Connection)
            {
                using (IDataReader result = ExecuteReader(cmd, m_Connection))
                {
                    try
                    {
                        if (!result.Read())
                            return null;

                        ret.PrincipalID = principalID;

                        if (m_ColumnNames == null)
                        {
                            // filled, then published whole: a query on another thread uses the list as soon as it is set
                            List<string> columnNames = new List<string>();

                            DataTable schemaTable = result.GetSchemaTable();
                            foreach (DataRow row in schemaTable.Rows)
                                columnNames.Add(row["ColumnName"].ToString());
                            m_ColumnNames = columnNames;
                        }

                        foreach (string s in m_ColumnNames)
                        {
                            if (s == "UUID")
                                continue;

                            ret.Data[s] = result[s].ToString();
                        }

                        return ret;
                    }
                    catch
                    {
                    }
                }
            }
        }

        return null;
    }

    public bool Store(AuthenticationData data)
    {
            data.Data.Remove("UUID");

        string[] fields = new List<string>(data.Data.Keys).ToArray();
        string[] values = new string[data.Data.Count];
        int i = 0;
        foreach (object o in data.Data.Values)
            values[i++] = o.ToString();

        using (SQLiteCommand cmd = new SQLiteCommand())
        {
            if (Get(data.PrincipalID) != null)
            {


                string update = "update `" + m_Realm + "` set ";
                bool first = true;
                foreach (string field in fields)
                {
                    if (!first)
                        update += ", ";
                    update += "`" + field + "` = :" + field;
                    cmd.Parameters.Add(new SQLiteParameter(":" + field, data.Data[field]));

                    first = false;
                }

                update += " where UUID = :UUID";
                cmd.Parameters.Add(new SQLiteParameter(":UUID", data.PrincipalID.ToString()));

                cmd.CommandText = update;
                try
                {
                    if (ExecuteNonQuery(cmd, m_Connection) < 1)
                    {
                        //CloseCommand(cmd);
                        return false;
                    }
                }
                catch (Exception e)
                {
                    m_log.LogError(e, "[SQLITE]: Exception storing authentication data");
                    //CloseCommand(cmd);
                    return false;
                }
            }
            else
            {
                string insert = "insert into `" + m_Realm + "` (`UUID`, `" +
                        String.Join("`, `", fields) +
                        "`) values (:UUID, :" + String.Join(", :", fields) + ")";

                cmd.Parameters.Add(new SQLiteParameter(":UUID", data.PrincipalID.ToString()));
                foreach (string field in fields)
                    cmd.Parameters.Add(new SQLiteParameter(":" + field, data.Data[field]));

                cmd.CommandText = insert;

                try
                {
                    if (ExecuteNonQuery(cmd, m_Connection) < 1)
                    {
                        return false;
                    }
                }
                catch (Exception e)
                {
                    Console.WriteLine(e.ToString());
                    return false;
                }
            }
        }

        return true;
    }

    public bool SetDataItem(UUID principalID, string item, string value)
    {
        if (!IsColumn(item))
            return false;

        using (SQLiteCommand cmd = new SQLiteCommand("update `" + m_Realm +
                "` set `" + item + "` = :value where UUID = :PrincipalID"))
        {
            cmd.Parameters.Add(new SQLiteParameter(":value", value));
            cmd.Parameters.Add(new SQLiteParameter(":PrincipalID", principalID.ToString()));

            if (ExecuteNonQuery(cmd, m_Connection) > 0)
                return true;
        }

        return false;
    }

    // The column name is part of the statement text, so it is checked against the table's own column list.
    private bool IsColumn(string name)
    {
        if (string.IsNullOrEmpty(name))
            return false;

        using (SQLiteCommand cmd = new SQLiteCommand(
                "select 1 from pragma_table_info(:realm) where name = :name collate nocase"))
        {
            cmd.Parameters.Add(new SQLiteParameter(":realm", m_Realm));
            cmd.Parameters.Add(new SQLiteParameter(":name", name));

            lock (m_Connection)
            {
                cmd.Connection = m_Connection;
                return cmd.ExecuteScalar() != null;
            }
        }
    }

    public bool SetPassword(UUID principalID, string passwordHash, string passwordSalt)
    {
        using SQLiteCommand cmd = new(
            "update `" + m_Realm + "` set `passwordHash` = :passwordHash, `passwordSalt` = :passwordSalt where UUID = :UUID");
        cmd.Parameters.Add(new SQLiteParameter(":passwordHash", passwordHash));
        cmd.Parameters.Add(new SQLiteParameter(":passwordSalt", passwordSalt));
        cmd.Parameters.Add(new SQLiteParameter(":UUID", principalID.ToString()));
        return ExecuteNonQuery(cmd, m_Connection) == 1;
    }

    public bool ConsumeWebLoginKey(UUID principalID, string key)
    {
        using SQLiteCommand cmd = new(
            "update `" + m_Realm + "` set `webLoginKey` = :cleared where UUID = :UUID and `webLoginKey` = :key");
        cmd.Parameters.Add(new SQLiteParameter(":cleared", UUID.Zero.ToString()));
        cmd.Parameters.Add(new SQLiteParameter(":UUID", principalID.ToString()));
        cmd.Parameters.Add(new SQLiteParameter(":key", key));
        return ExecuteNonQuery(cmd, m_Connection) == 1;
    }

    public bool SetToken(UUID principalID, string token, int lifetime)
    {
        if (System.Environment.TickCount - m_LastExpire > 30000)
            DoExpire();

        using (SQLiteCommand cmd = new SQLiteCommand("insert into tokens (UUID, token, validity) values (:PrincipalID, :token, datetime('now', 'localtime', :lifetime))"))
        {
            cmd.Parameters.Add(new SQLiteParameter(":PrincipalID", principalID.ToString()));
            cmd.Parameters.Add(new SQLiteParameter(":token", token));
            cmd.Parameters.Add(new SQLiteParameter(":lifetime", "+" + lifetime.ToString() + " minutes"));

            if (ExecuteNonQuery(cmd, m_Connection) > 0)
                return true;
        }

        return false;
    }

    public bool CheckToken(UUID principalID, string token, int lifetime)
    {
        if (System.Environment.TickCount - m_LastExpire > 30000)
            DoExpire();

        using (SQLiteCommand cmd = new SQLiteCommand("update tokens set validity = datetime('now', 'localtime', :lifetime) where UUID = :PrincipalID and token = :token and validity > datetime('now', 'localtime')"))
        {
            cmd.Parameters.Add(new SQLiteParameter(":lifetime", "+" + lifetime.ToString() + " minutes"));
            cmd.Parameters.Add(new SQLiteParameter(":PrincipalID", principalID.ToString()));
            cmd.Parameters.Add(new SQLiteParameter(":token", token));

            if (ExecuteNonQuery(cmd, m_Connection) > 0)
                return true;
        }

        return false;
    }

    private void DoExpire()
    {
        using (SQLiteCommand cmd = new SQLiteCommand("delete from tokens where validity < datetime('now', 'localtime')"))
            ExecuteNonQuery(cmd, m_Connection);

        m_LastExpire = System.Environment.TickCount;
    }
}