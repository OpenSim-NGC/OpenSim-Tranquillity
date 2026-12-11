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
using System.Globalization;
using System.Reflection;
using OpenMetaverse;
using System.Text;
using Npgsql;

using Microsoft.Extensions.Logging;
using OpenSim.Framework;

namespace OpenSim.Data.PGSQL;

public class PGSQLGenericTableHandler<T> : PGSqlFramework where T : class, new()
{
    private static readonly ILogger m_log = LoggerProvider.CreateLogger(MethodBase.GetCurrentMethod().DeclaringType);

    protected string m_ConnectionString;
    protected PGSQLManager m_database; //used for parameter type translation
    protected Dictionary<string, FieldInfo> m_Fields =
            new Dictionary<string, FieldInfo>(StringComparer.OrdinalIgnoreCase);

    protected Dictionary<string, string> m_FieldTypes = new Dictionary<string, string>();

    protected List<string> m_ColumnNames = null;
    protected string m_Realm;
    protected FieldInfo m_DataField = null;

    protected virtual Assembly Assembly
    {
        get { return GetType().Assembly; }
    }

    public PGSQLGenericTableHandler(
        string connectionString, string realm, string storeName)
        : base(connectionString)
    {
        m_Realm = realm;

        m_ConnectionString = connectionString;

        if (storeName != String.Empty)
        {
            using (NpgsqlConnection conn = new NpgsqlConnection(m_ConnectionString))
            {
                conn.Open();
                Migration m = new Migration(conn, GetType().Assembly, storeName);
                m.Update();
            }

        }
        m_database = new PGSQLManager(m_ConnectionString);

        Type t = typeof(T);
        FieldInfo[] fields = t.GetFields(BindingFlags.Public |
                                         BindingFlags.Instance |
                                         BindingFlags.DeclaredOnly);

        LoadFieldTypes();

        if (fields.Length == 0)
            return;

        foreach (FieldInfo f in fields)
        {
            if (f.Name != "Data")
                m_Fields[f.Name] = f;
            else
                m_DataField = f;
        }

    }

    private void LoadFieldTypes()
    {
        m_FieldTypes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        // The columns of the table the store's statements use: the one the search path finds. A table of the same
        // name in another schema (a backup copy, another install) is not this store's.
        string query = string.Format(@"select c.column_name, c.data_type
                        from information_schema.columns c
                        join pg_class t on t.oid = to_regclass(lower('{0}'))
                        join pg_namespace n on n.oid = t.relnamespace
                       where c.table_schema = n.nspname and c.table_name = t.relname
                       order by c.ordinal_position", m_Realm);
        using (NpgsqlConnection conn = new NpgsqlConnection(m_ConnectionString))
        using (NpgsqlCommand cmd = new NpgsqlCommand(query, conn))
        {
            conn.Open();
            using (NpgsqlDataReader rdr = cmd.ExecuteReader())
            {
                while (rdr.Read())
                {
                    // the names are looked up ignoring case: of two columns that differ only in case, the first
                    // one's type is kept
                    m_FieldTypes.TryAdd((string)rdr[0], (string)rdr[1]);
                }
            }
        }
    }

    private void CheckColumnNames(NpgsqlDataReader reader)
    {
        if (m_ColumnNames != null)
            return;

        // filled, then published whole: a query on another thread uses the list as soon as it is set
        List<string> columnNames = new List<string>();

        DataTable schemaTable = reader.GetSchemaTable();

        foreach (DataRow row in schemaTable.Rows)
        {
            if (row["ColumnName"] != null &&
                    (!m_Fields.ContainsKey(row["ColumnName"].ToString())))
                columnNames.Add(row["ColumnName"].ToString());

        }

        m_ColumnNames = columnNames;
    }

    // TODO GET CONSTRAINTS FROM POSTGRESQL
    private List<string> GetConstraints()
    {
        List<string> constraints = new List<string>();
        string query = string.Format(@"select
                    a.attname as column_name
                from
                    pg_class t,
                    pg_class i,
                    pg_index ix,
                    pg_attribute a
                where
                    t.oid = ix.indrelid
                    and i.oid = ix.indexrelid
                    and a.attrelid = t.oid
                    and a.attnum = ANY(ix.indkey)
                    and t.relkind = 'r'
                    and ix.indisunique = true
                    and t.oid = to_regclass(lower('{0}'))
            ;", m_Realm);

        using (NpgsqlConnection conn = new NpgsqlConnection(m_ConnectionString))
        using (NpgsqlCommand cmd = new NpgsqlCommand(query, conn))
        {
            conn.Open();
            using (NpgsqlDataReader rdr = cmd.ExecuteReader())
            {
                while (rdr.Read())
                {
                    // query produces 0 to many rows of single column, so always add the first item in each row
                    constraints.Add((string)rdr[0]);
                }
            }
            return constraints;
        }
    }

    public virtual T[] Get(string field, string key)
    {
        using (NpgsqlConnection conn = new NpgsqlConnection(m_ConnectionString))
        using (NpgsqlCommand cmd = new NpgsqlCommand())
        {
            if ( m_FieldTypes.TryGetValue(field, out string ftype) )
                cmd.Parameters.Add(m_database.CreateParameter(field, key, ftype));
            else
                cmd.Parameters.Add(m_database.CreateParameter(field, key));

            string query = $"SELECT * FROM {m_Realm} WHERE \"{field}\" = :{field}";

            cmd.Connection = conn;
            cmd.CommandText = query;
            conn.Open();
            return DoQuery(cmd);
        }
    }

    /// <summary>The rows whose <paramref name="field"/> is any of <paramref name="keys"/>, each key a parameter.</summary>
    public virtual T[] Get(string field, string[] keys)
    {
        if (keys == null || keys.Length == 0)
            return new T[0];

        using (NpgsqlConnection conn = new NpgsqlConnection(m_ConnectionString))
        using (NpgsqlCommand cmd = new NpgsqlCommand())
        {
            m_FieldTypes.TryGetValue(field, out string ftype);
            var names = new List<string>(keys.Length);
            for (int i = 0; i < keys.Length; i++)
            {
                string name = field + i.ToString();
                cmd.Parameters.Add(ftype is null
                    ? m_database.CreateParameter(name, keys[i])
                    : m_database.CreateParameter(name, keys[i], ftype));
                names.Add(":" + name);
            }

            cmd.Connection = conn;
            cmd.CommandText = $"SELECT * FROM {m_Realm} WHERE \"{field}\" IN ({string.Join(",", names)})";
            conn.Open();
            return DoQuery(cmd);
        }
    }

    public virtual T[] Get(string[] fields, string[] keys)
    {
        if (fields.Length != keys.Length)
            return new T[0];

        List<string> terms = new List<string>();

        using (NpgsqlConnection conn = new NpgsqlConnection(m_ConnectionString))
        using (NpgsqlCommand cmd = new NpgsqlCommand())
        {

            for (int i = 0; i < fields.Length; i++)
            {
                if ( m_FieldTypes.TryGetValue(fields[i], out string ftype) )
                    cmd.Parameters.Add(m_database.CreateParameter(fields[i], keys[i], ftype));
                else
                    cmd.Parameters.Add(m_database.CreateParameter(fields[i], keys[i]));

                terms.Add(" \"" + fields[i] + "\" = :" + fields[i]);
            }

            string where = String.Join(" AND ", terms.ToArray());

            string query = String.Format("SELECT * FROM {0} WHERE {1}",
                    m_Realm, where);

            cmd.Connection = conn;
            cmd.CommandText = query;
            conn.Open();
            return DoQuery(cmd);
        }
    }

    protected T[] DoQuery(NpgsqlCommand cmd)
    {
        List<T> result = new List<T>();
        if (cmd.Connection == null)
        {
            cmd.Connection = new NpgsqlConnection(m_ConnectionString);
        }
        if (cmd.Connection.State == ConnectionState.Closed)
        {
            cmd.Connection.Open();
        }
        using (NpgsqlDataReader reader = cmd.ExecuteReader())
        {
            if (reader == null)
                return new T[0];

            CheckColumnNames(reader);

            while (reader.Read())
            {
                T row = new T();

                foreach (string name in m_Fields.Keys)
                {
                    if (m_Fields[name].GetValue(row) is bool)
                    {
                        int v = Convert.ToInt32(reader[name]);
                        m_Fields[name].SetValue(row, v != 0 ? true : false);
                    }
                    else if (m_Fields[name].GetValue(row) is UUID)
                    {
                        UUID uuid = UUID.Zero;

                        UUID.TryParse(reader[name].ToString(), out uuid);
                        m_Fields[name].SetValue(row, uuid);
                    }
                    else if (m_Fields[name].GetValue(row) is int)
                    {
                        int v = Convert.ToInt32(reader[name]);
                        m_Fields[name].SetValue(row, v);
                    }
                    else
                    {
                        m_Fields[name].SetValue(row, reader[name]);
                    }
                }

                if (m_DataField != null)
                {
                    Dictionary<string, string> data =
                            new Dictionary<string, string>();

                    foreach (string col in m_ColumnNames)
                    {
                        // Keep a date in a form that Store and a field key read back exactly, whatever the
                        // process culture: PostgreSQL timestamps carry microseconds.
                        object value = reader[col];
                        data[col] = value is DateTime dt
                            ? dt.ToString("yyyy-MM-dd HH:mm:ss.FFFFFF", CultureInfo.InvariantCulture)
                            : value.ToString();

                        if (data[col] == null)
                            data[col] = String.Empty;
                    }

                    m_DataField.SetValue(row, data);
                }

                result.Add(row);
            }
            return result.ToArray();
        }
    }

    public virtual T[] Get(string where)
    {
        using (NpgsqlConnection conn = new NpgsqlConnection(m_ConnectionString))
        using (NpgsqlCommand cmd = new NpgsqlCommand())
        {

            string query = String.Format("SELECT * FROM {0} WHERE {1}",
                    m_Realm, where);
            cmd.Connection = conn;
            cmd.CommandText = query;
            //m_log.LogWarning("[PGSQLGenericTable]: SELECT {0} WHERE {1}", m_Realm, where);

            conn.Open();
            return DoQuery(cmd);
        }
    }

    public virtual T[] Get(string where, NpgsqlParameter parameter)
    {
        using (NpgsqlConnection conn = new NpgsqlConnection(m_ConnectionString))
            using (NpgsqlCommand cmd = new NpgsqlCommand())
        {

            string query = String.Format("SELECT * FROM {0} WHERE {1}",
                                         m_Realm, where);
            cmd.Connection = conn;
            cmd.CommandText = query;
            //m_log.LogWarning("[PGSQLGenericTable]: SELECT {0} WHERE {1}", m_Realm, where);

            cmd.Parameters.Add(parameter);

            conn.Open();
            return DoQuery(cmd);
        }
    }

    public virtual bool Store(T row)
    {
        List<string> constraintFields = GetConstraints();
        List<KeyValuePair<string, string>> constraints = new List<KeyValuePair<string, string>>();

        using (NpgsqlConnection conn = new NpgsqlConnection(m_ConnectionString))
        using (NpgsqlCommand cmd = new NpgsqlCommand())
        {

            StringBuilder query = new StringBuilder();
            List<String> names = new List<String>();
            List<String> values = new List<String>();

            foreach (FieldInfo fi in m_Fields.Values)
            {
                names.Add(fi.Name);
                values.Add(":" + fi.Name);
                // Temporarily return more information about what field is unexpectedly null for
                // http://opensimulator.org/mantis/view.php?id=5403.  This might be due to a bug in the
                // InventoryTransferModule or we may be required to substitute a DBNull here.
                if (fi.GetValue(row) == null)
                    throw new NullReferenceException(
                        string.Format(
                            "[PGSQL GENERIC TABLE HANDLER]: Trying to store field {0} for {1} which is unexpectedly null",
                            fi.Name, row));

                if (constraintFields.Count > 0 && constraintFields.Contains(fi.Name))
                {
                    constraints.Add(new KeyValuePair<string, string>(fi.Name, fi.GetValue(row).ToString() ));
                }

                if (m_FieldTypes.TryGetValue(fi.Name, out string ftype))
                    cmd.Parameters.Add(m_database.CreateParameter(fi.Name, fi.GetValue(row), ftype));
                else
                    cmd.Parameters.Add(m_database.CreateParameter(fi.Name, fi.GetValue(row)));
            }

            if (m_DataField != null)
            {
                Dictionary<string, string> data =
                        (Dictionary<string, string>)m_DataField.GetValue(row);

                foreach (KeyValuePair<string, string> kvp in data)
                {
                    if (constraintFields.Count > 0 && constraintFields.Contains(kvp.Key))
                    {
                        constraints.Add(new KeyValuePair<string, string>(kvp.Key, kvp.Key));
                    }
                    names.Add(kvp.Key);
                    values.Add(":" + kvp.Key);

                    if (m_FieldTypes.TryGetValue(kvp.Key, out string ftype))
                        cmd.Parameters.Add(m_database.CreateParameter("" + kvp.Key, kvp.Value, ftype));
                    else
                        cmd.Parameters.Add(m_database.CreateParameter("" + kvp.Key, kvp.Value));
                }

            }

            query.AppendFormat("UPDATE {0} SET ", m_Realm);
            int i = 0;
            for (i = 0; i < names.Count - 1; i++)
            {
                query.AppendFormat("\"{0}\" = {1}, ", names[i], values[i]);
            }
            query.AppendFormat("\"{0}\" = {1} ", names[i], values[i]);
            if (constraints.Count > 0)
            {
                List<string> terms = new List<string>();
                for (int j = 0; j < constraints.Count; j++)
                {
                    terms.Add(String.Format(" \"{0}\" = :{0}", constraints[j].Key));
                }
                string where = String.Join(" AND ", terms.ToArray());
                query.AppendFormat(" WHERE {0} ", where);

            }
            cmd.Connection = conn;
            cmd.CommandText = query.ToString();

            conn.Open();
            if (cmd.ExecuteNonQuery() > 0)
            {
                //m_log.LogWarning("[PGSQLGenericTable]: Updating {0}", m_Realm);
                return true;
            }
            else
            {
                // assume record has not yet been inserted

                query = new StringBuilder();
                query.AppendFormat("INSERT INTO {0} (\"", m_Realm);
                query.Append(String.Join("\",\"", names.ToArray()));
                query.Append("\") values (" + String.Join(",", values.ToArray()) + ")");
                cmd.Connection = conn;
                cmd.CommandText = query.ToString();

                // m_log.LogWarning("[PGSQLGenericTable]: Inserting into {0} sql {1}", m_Realm, cmd.CommandText);

                if (conn.State != ConnectionState.Open)
                    conn.Open();
                if (cmd.ExecuteNonQuery() > 0)
                    return true;
            }

            return false;
        }
    }

    public virtual bool Delete(string field, string key)
    {
        return Delete(new string[] { field }, new string[] { key });
    }

    public virtual bool Delete(string[] fields, string[] keys)
    {
        if (fields.Length != keys.Length)
            return false;

        List<string> terms = new List<string>();

        using (NpgsqlConnection conn = new NpgsqlConnection(m_ConnectionString))
        using (NpgsqlCommand cmd = new NpgsqlCommand())
        {
            for (int i = 0; i < fields.Length; i++)
            {
                if (m_FieldTypes.TryGetValue(fields[i], out string ftype))
                    cmd.Parameters.Add(m_database.CreateParameter(fields[i], keys[i], ftype));
                else
                    cmd.Parameters.Add(m_database.CreateParameter(fields[i], keys[i]));

                terms.Add(" \"" + fields[i] + "\" = :" + fields[i]);
            }

            string where = String.Join(" AND ", terms.ToArray());

            string query = String.Format("DELETE FROM {0} WHERE {1}", m_Realm, where);

            cmd.Connection = conn;
            cmd.CommandText = query;
            conn.Open();

            if (cmd.ExecuteNonQuery() > 0)
            {
                //m_log.LogWarning("[PGSQLGenericTable]: " + deleteCommand);
                return true;
            }
            return false;
        }
    }
    public long GetCount(string field, string key)
    {
        return GetCount(new string[] { field }, new string[] { key });
    }

    public long GetCount(string[] fields, string[] keys)
    {
        if (fields.Length != keys.Length)
            return 0;

        List<string> terms = new List<string>();

        using (NpgsqlCommand cmd = new NpgsqlCommand())
        {
            for (int i = 0; i < fields.Length; i++)
            {
                cmd.Parameters.AddWithValue(fields[i], new Guid(keys[i]));
                terms.Add("\"" + fields[i] + "\" = :" + fields[i]);
            }

            string where = String.Join(" and ", terms.ToArray());

            string query = String.Format("select count(*) from {0} where {1}",
                                         m_Realm, where);

            cmd.CommandText = query;

            Object result = DoQueryScalar(cmd);

            return Convert.ToInt64(result);
        }
    }

    public long GetCount(string where)
    {
        using (NpgsqlCommand cmd = new NpgsqlCommand())
        {
            string query = String.Format("select count(*) from {0} where {1}",
                                         m_Realm, where);

            cmd.CommandText = query;

            object result = DoQueryScalar(cmd);

            return Convert.ToInt64(result);
        }
    }

    public object DoQueryScalar(NpgsqlCommand cmd)
    {
        using (NpgsqlConnection dbcon = new NpgsqlConnection(m_ConnectionString))
        {
            dbcon.Open();
            cmd.Connection = dbcon;

            return cmd.ExecuteScalar();
        }
    }
}
