/* Copyright (c) 2026 OpenSimulator NGC contributors
 *
 * This Source Code Form is subject to the terms of the Mozilla Public
 * License, v. 2.0. If a copy of the MPL was not distributed with this
 * file, You can obtain one at https://mozilla.org/MPL/2.0/.
 */

using System.Collections.Concurrent;
using System.Data;
using Microsoft.Extensions.Logging;
using MySqlConnector;
using OpenMetaverse;
using OpenSim.Region.Framework.Interfaces;
using OpenSim.Region.Framework.Scenes;

namespace OpenSim.Region.CoreModules.Scripting.EmailModules;

// Every writer locks the recipient row before changing its queue. Separate simulator
// processes can therefore enforce the same queue bound and consume a message once.
internal sealed class GridObjectMail : IDisposable
{
    private readonly string connectionString;
    private readonly string host = Guid.NewGuid().ToString();
    private readonly ILogger log;
    private readonly Timer maintenance;
    private readonly object[] gates = Enumerable.Range(0, 32).Select(_ => new object()).ToArray();
    private readonly ConcurrentDictionary<UUID, bool> listening = new();
    private readonly ConcurrentDictionary<UUID, bool> pending = new();
    private long nextAttempt;
    private long nextError;
    private int maintaining;

    private readonly int maxQueue;

    public GridObjectMail(string settings, ILogger logger, int maxQueueSize)
    {
        connectionString = new MySqlConnectionStringBuilder(settings).ConnectionString;
        log = logger;
        maxQueue = Math.Max(1, maxQueueSize);
        maintenance = new Timer(Maintain, null, TimeSpan.FromMinutes(5), TimeSpan.FromMinutes(5));
    }

    private bool WithConnection(Action<MySqlConnection> action)
    {
        if (Environment.TickCount64 < Interlocked.Read(ref nextAttempt))
            return false;
        try
        {
            using var db = new MySqlConnection(connectionString);
            db.Open();
            action(db);
            return true;
        }
        catch (MySqlException e)
        {
            // Driver error messages can include deployment information.
            long now = Environment.TickCount64;
            if (e.IsTransient || e.Number == 1042)
                Interlocked.Exchange(ref nextAttempt, now + 5000);
            long expected = Interlocked.Read(ref nextError);
            if (now >= expected && Interlocked.CompareExchange(ref nextError, now + 60000, expected) == expected)
                log.LogWarning("[EMAIL]: Shared object mail database operation failed (MySQL {Number})", e.Number);
            return false;
        }
        catch (Exception e) when (e is InvalidOperationException or TimeoutException or System.IO.IOException
                                    or System.Net.Sockets.SocketException or ObjectDisposedException)
        {
            // Never let a mail store failure escape into a script call or the scene.
            long now = Environment.TickCount64;
            long expected = Interlocked.Read(ref nextError);
            if (now >= expected && Interlocked.CompareExchange(ref nextError, now + 60000, expected) == expected)
                log.LogWarning("[EMAIL]: Shared object mail database operation failed ({Type})", e.GetType().Name);
            return false;
        }
    }

    private MySqlCommand Command(MySqlConnection db, string sql, UUID recipient, MySqlTransaction tx = null)
    {
        var cmd = new MySqlCommand(sql, db, tx);
        cmd.Parameters.AddWithValue("@recipient", recipient.ToString());
        cmd.Parameters.AddWithValue("@host", host);
        return cmd;
    }

    public void SetListening(UUID id, bool enabled)
    {
        lock (gates[(uint)id.GetHashCode() % gates.Length])
        {
            if (enabled == listening.ContainsKey(id))
            {
                if (pending.ContainsKey(id))
                    Apply(id, enabled, retry: true);
                return;
            }
            if (enabled)
                listening[id] = true;
            else
                listening.TryRemove(id, out _);
            pending[id] = enabled;
            Apply(id, enabled);
        }
    }

    private void Apply(UUID id, bool enabled, bool retry = false)
    {
        if (enabled ? Register(id, retry) : Remove(id))
            pending.TryRemove(id, out _);
    }

    private bool Register(UUID id, bool retry) => WithConnection(db =>
    {
        // Only a fresh listener transition can take ownership at a crossing.
        // A delayed retry may fill a missing lease, but cannot replace one.
        const string insert = "INSERT INTO object_mailboxes(recipient,host_id,refreshed) VALUES (@recipient,@host,UTC_TIMESTAMP())";
        using var cmd = Command(db, insert + (retry
            ? " ON DUPLICATE KEY UPDATE refreshed=IF(host_id=@host,UTC_TIMESTAMP(),refreshed)"
            : " ON DUPLICATE KEY UPDATE host_id=@host, refreshed=UTC_TIMESTAMP()"), id);
        cmd.ExecuteNonQuery();
    });

    private bool Remove(UUID id) => WithConnection(db =>
    {
        using var cmd = Command(db, "DELETE FROM object_mailboxes WHERE recipient=@recipient AND host_id=@host", id);
        cmd.ExecuteNonQuery();
    });

    public void Send(UUID id, Email mail) => WithConnection(db =>
    {
        using var tx = db.BeginTransaction(IsolationLevel.ReadCommitted);
        using var cmd = Command(db, """
            SELECT host_id FROM object_mailboxes WHERE recipient=@recipient
              AND refreshed > UTC_TIMESTAMP() - INTERVAL 1 DAY FOR UPDATE
            """, id, tx);
        if (cmd.ExecuteScalar() == null)
            return;
        cmd.CommandText = """
            INSERT INTO object_mail(recipient,sent,sender,subject,body,created)
            SELECT @recipient,@sent,@sender,@subject,@body,UTC_TIMESTAMP() FROM DUAL
            WHERE (SELECT COUNT(*) FROM object_mail WHERE recipient=@recipient
                   AND created > UTC_TIMESTAMP() - INTERVAL 30 MINUTE) < @limit
            """;
        cmd.Parameters.AddWithValue("@sent", mail.time);
        cmd.Parameters.AddWithValue("@sender", mail.sender);
        cmd.Parameters.AddWithValue("@subject", mail.subject);
        cmd.Parameters.AddWithValue("@body", mail.message);
        cmd.Parameters.AddWithValue("@limit", maxQueue);
        cmd.ExecuteNonQuery();
        tx.Commit();
    });

    public Email Receive(UUID id, string sender, string subject)
    {
        if (!listening.ContainsKey(id))
            return null;
        Email result = null;
        WithConnection(db =>
        {
            // Empty polls need only an indexed lookup. Lock and recheck if mail is waiting.
            using var check = Command(db, """
                SELECT 1 FROM object_mail WHERE recipient=@recipient
                  AND created > UTC_TIMESTAMP() - INTERVAL 30 MINUTE LIMIT 1
                """, id);
            if (check.ExecuteScalar() == null)
                return;
            using var tx = db.BeginTransaction(IsolationLevel.ReadCommitted);
            using var cmd = Command(db, "SELECT 1 FROM object_mailboxes WHERE recipient=@recipient AND host_id=@host FOR UPDATE", id, tx);
            if (cmd.ExecuteScalar() == null)
                return;
            cmd.CommandText = """
                SELECT COUNT(*) FROM object_mail WHERE recipient=@recipient
                AND created > UTC_TIMESTAMP() - INTERVAL 30 MINUTE
                """;
            int count = Convert.ToInt32(cmd.ExecuteScalar());
            if (count == 0)
                return;
            // Send keeps at most maxQueue live messages per prim; the LIMIT makes that bound
            // hold for the read too, whatever is in the table.
            cmd.CommandText = """
                SELECT id,sender,subject FROM object_mail WHERE recipient=@recipient
                AND created > UTC_TIMESTAMP() - INTERVAL 30 MINUTE ORDER BY id LIMIT @limit
                """;
            cmd.Parameters.AddWithValue("@limit", maxQueue);
            ulong? chosen = null;
            using (var rows = cmd.ExecuteReader())
            {
                while (rows.Read())
                {
                    if (EmailModule.Matches(sender, rows.GetString(1))
                        && EmailModule.Matches(subject, rows.GetString(2)))
                    {
                        chosen = rows.GetUInt64(0);
                        break;
                    }
                }
            }
            if (!chosen.HasValue)
                return;
            cmd.Parameters.AddWithValue("@id", chosen.Value);
            cmd.CommandText = "SELECT sent,sender,subject,body FROM object_mail WHERE id=@id";
            Email mail;
            using (var row = cmd.ExecuteReader())
            {
                if (!row.Read())
                    return;
                mail = new Email { time = row.GetString(0), sender = row.GetString(1),
                    subject = row.GetString(2), message = row.GetString(3), numLeft = count - 1 };
            }
            cmd.CommandText = "DELETE FROM object_mail WHERE id=@id";
            cmd.ExecuteNonQuery();
            tx.Commit();
            result = mail;
        });
        return result;
    }

    public void RemoveRegion(Scene scene)
    {
        foreach (UUID id in listening.Keys)
            if (scene.GetSceneObjectPart(id) != null)
                SetListening(id, false);
    }

    private void Maintain(object state)
    {
        if (Interlocked.Exchange(ref maintaining, 1) != 0)
            return;
        try
        {
            foreach (UUID id in pending.Keys)
            {
                lock (gates[(uint)id.GetHashCode() % gates.Length])
                    if (pending.TryGetValue(id, out bool enabled))
                        Apply(id, enabled, retry: true);
            }
            WithConnection(db =>
            {
                using var cmd = Command(db, "UPDATE object_mailboxes SET refreshed=UTC_TIMESTAMP() WHERE host_id=@host", UUID.Zero);
                int refreshed = cmd.ExecuteNonQuery();
                if (refreshed < listening.Count)
                {
                    // After a long outage, restore missing leases without reclaiming moved objects.
                    cmd.CommandText = "INSERT IGNORE INTO object_mailboxes(recipient,host_id,refreshed) VALUES(@recipient,@host,UTC_TIMESTAMP())";
                    foreach (UUID id in listening.Keys)
                    {
                        lock (gates[(uint)id.GetHashCode() % gates.Length])
                        {
                            if (!listening.ContainsKey(id))
                                continue;
                            cmd.Parameters["@recipient"].Value = id.ToString();
                            cmd.ExecuteNonQuery();
                        }
                    }
                }
                cmd.CommandText = "DELETE FROM object_mail WHERE created <= UTC_TIMESTAMP() - INTERVAL 30 MINUTE LIMIT 500";
                cmd.ExecuteNonQuery();
                cmd.CommandText = "DELETE FROM object_mailboxes WHERE refreshed <= UTC_TIMESTAMP() - INTERVAL 1 DAY LIMIT 100";
                cmd.ExecuteNonQuery();
            });
        }
        finally { Volatile.Write(ref maintaining, 0); }
    }

    public void Dispose()
    {
        using var stopped = new ManualResetEvent(false);
        if (maintenance.Dispose(stopped))
            stopped.WaitOne();
        WithConnection(db =>
        {
            using var cmd = Command(db, "DELETE FROM object_mailboxes WHERE host_id=@host", UUID.Zero);
            cmd.ExecuteNonQuery();
        });
    }
}
