/*
 * Copyright (c) 2026, Tranquillity - OpenSimulator NGC
 * Utopia Skye LLC
 *
 * This Source Code Form is subject to the terms of the
 * Mozilla Public License, v. 2.0. If a copy of the MPL was not distributed
 * with this file, You can obtain one at http://mozilla.org/MPL/2.0/.
 */

using System.Reflection;
using MySqlConnector;
using Npgsql;
using OpenMetaverse;
using OpenSim.Data;
using OpenSim.Data.MySQL;
using OpenSim.Data.Null;
using OpenSim.Data.PGSQL;
using OpenSim.Data.SQLite;
using OpenSim.Framework;
using OpenSim.Services.AuthenticationService;
using OpenSim.Services.Interfaces;
using OpenSim.Tests.Common;
using Xunit;
using Assert = Xunit.Assert;

namespace OpenSim.Server.Handlers.Tests;

/// <summary>
/// Setting a password changes only the password hash and salt of an existing account. A web login key used while
/// the password is being set stays used, and the account type is kept. The SQLite and in-memory stores always run;
/// MySQL and PostgreSQL run when their servers are given (see <see cref="MySQLServerFactAttribute"/>).
/// </summary>
[Collection("SQLite stores")]
public sealed class SetPasswordKeepsOtherColumnsTests : IDisposable
{
    private const string NewPassword = "new password";
    private readonly List<Action> m_cleanup = new();

    public void Dispose()
    {
        foreach (Action a in m_cleanup)
            a();
    }

    /// <summary>
    /// Forwards every call to <paramref name="real"/>. The first Get is followed by a web login that uses the key,
    /// as if it ran between SetPassword's read of the row and its write.
    /// </summary>
    private static IAuthenticationData KeyUsedAfterFirstRead(IAuthenticationData real, UUID principal)
    {
        int reads = 0;
        return StubProxy.Create<IAuthenticationData>((method, args) =>
        {
            object? result;
            try
            {
                result = method.Invoke(real, args);
            }
            catch (TargetInvocationException e) when (e.InnerException is not null)
            {
                throw e.InnerException;
            }
            if (method.Name == nameof(IAuthenticationData.Get) && Interlocked.Increment(ref reads) == 1)
                Assert.True(real.SetDataItem(principal, "webLoginKey", UUID.Zero.ToString()), "the key was not used");
            return (true, result);
        });
    }

    private static void KeyUsedDuringSetPasswordStaysUsed(IAuthenticationData real)
    {
        UUID principal = UUID.Random();
        Assert.True(real.Store(new AuthenticationData
        {
            PrincipalID = principal,
            Data = new Dictionary<string, object>
            {
                ["accountType"] = "UserAccount",
                ["webLoginKey"] = UUID.Random().ToString(),
                ["passwordHash"] = "old hash",
                ["passwordSalt"] = "old salt",
            }
        }));
        PasswordAuthenticationService service = UninitializedService.Create<PasswordAuthenticationService>(
            ("m_Database", KeyUsedAfterFirstRead(real, principal)));

        Assert.True(service.SetPassword(principal, NewPassword));

        AuthenticationData row = real.Get(principal);
        Assert.Equal(UUID.Zero.ToString(), row.Data["webLoginKey"].ToString());
        Assert.Equal("UserAccount", row.Data["accountType"].ToString());
        string salt = row.Data["passwordSalt"].ToString()!;
        Assert.Equal(Util.Md5Hash(Util.Md5Hash(NewPassword) + ":" + salt), row.Data["passwordHash"].ToString());
    }

    [Fact]
    public void SetPassword_SQLiteStoreKeyUsedDuringTheChange_StaysUsed()
    {
        string dir = Environment.GetEnvironmentVariable("SQLITE_QUERY_TEST_DIR") is { Length: > 0 } d ? d : AppContext.BaseDirectory;
        string file = Path.Combine(dir, "set-password-" + Guid.NewGuid().ToString("N") + ".db");
        m_cleanup.Add(() => File.Delete(file));

        KeyUsedDuringSetPasswordStaysUsed(new SQLiteAuthenticationData("Data Source=" + file + ";Version=3", "auth"));
    }

    [Fact]
    public void SetPassword_NullStoreExistingAccount_KeepsAccountTypeAndKey()
    {
        // The in-memory store keeps one shared table for the process; a new principal is all this test touches.
        NullAuthenticationData store = new(string.Empty, "auth");
        UUID principal = UUID.Random();
        string key = UUID.Random().ToString();
        Assert.True(store.Store(new AuthenticationData
        {
            PrincipalID = principal,
            Data = new Dictionary<string, object>
            {
                ["accountType"] = "UserAccount",
                ["webLoginKey"] = key,
                ["passwordHash"] = "old hash",
                ["passwordSalt"] = "old salt",
            }
        }));
        PasswordAuthenticationService service = UninitializedService.Create<PasswordAuthenticationService>(("m_Database", store));

        Assert.True(service.SetPassword(principal, NewPassword));

        AuthInfo info = service.GetAuthInfo(principal);
        Assert.Equal("UserAccount", info.AccountType);
        Assert.Equal(key, info.WebLoginKey);
        Assert.Equal(Util.Md5Hash(Util.Md5Hash(NewPassword) + ":" + info.PasswordSalt), info.PasswordHash);
    }

    [Fact]
    public void SetPassword_NoAccountYet_CreatesOneWithoutAKey()
    {
        NullAuthenticationData store = new(string.Empty, "auth");
        UUID principal = UUID.Random();
        PasswordAuthenticationService service = UninitializedService.Create<PasswordAuthenticationService>(("m_Database", store));

        Assert.True(service.SetPassword(principal, NewPassword));

        AuthInfo info = service.GetAuthInfo(principal);
        Assert.Equal("UserAccount", info.AccountType);
        Assert.Equal(UUID.Zero.ToString(), info.WebLoginKey);
        Assert.Equal(Util.Md5Hash(Util.Md5Hash(NewPassword) + ":" + info.PasswordSalt), info.PasswordHash);
    }

    [MySQLServerFact]
    public void SetPassword_MySQLStoreKeyUsedDuringTheChange_StaysUsed()
    {
        string? server = Environment.GetEnvironmentVariable(MySQLServerFactAttribute.EnvVar);
        Assert.False(string.IsNullOrEmpty(server), MySQLServerFactAttribute.EnvVar + " is not set");
        string name = "setpassword_" + Guid.NewGuid().ToString("N");
        string admin = new MySqlConnectionStringBuilder(server) { Database = "", Pooling = false }.ConnectionString;
        string conn = new MySqlConnectionStringBuilder(server) { Database = name }.ConnectionString;
        ExecuteMySql(admin, $"CREATE DATABASE `{name}`");
        m_cleanup.Add(() =>
        {
            using (MySqlConnection c = new MySqlConnection(conn))
                MySqlConnection.ClearPool(c);
            ExecuteMySql(admin, $"DROP DATABASE IF EXISTS `{name}`");
        });

        KeyUsedDuringSetPasswordStaysUsed(new MySqlAuthenticationData(conn, "auth"));
    }

    [PGSQLServerFact]
    public void SetPassword_PGSQLStoreKeyUsedDuringTheChange_StaysUsed()
    {
        string? server = Environment.GetEnvironmentVariable(PGSQLServerFactAttribute.EnvVar);
        Assert.False(string.IsNullOrEmpty(server), PGSQLServerFactAttribute.EnvVar + " is not set");
        string name = "setpassword_" + Guid.NewGuid().ToString("N");
        string admin = new NpgsqlConnectionStringBuilder(server) { Database = "postgres", Pooling = false }.ConnectionString;
        string conn = new NpgsqlConnectionStringBuilder(server) { Database = name }.ConnectionString;
        ExecutePgsql(admin, $"CREATE DATABASE \"{name}\"");
        m_cleanup.Add(() =>
        {
            using (NpgsqlConnection c = new NpgsqlConnection(conn))
                NpgsqlConnection.ClearPool(c);
            ExecutePgsql(admin, $"DROP DATABASE IF EXISTS \"{name}\" WITH (FORCE)");
        });

        KeyUsedDuringSetPasswordStaysUsed(new PGSQLAuthenticationData(conn, "auth"));
    }

    private static void ExecuteMySql(string connectionString, string sql)
    {
        using MySqlConnection c = new MySqlConnection(connectionString);
        c.Open();
        using MySqlCommand cmd = c.CreateCommand();
        cmd.CommandText = sql;
        cmd.ExecuteNonQuery();
    }

    private static void ExecutePgsql(string connectionString, string sql)
    {
        using NpgsqlConnection c = new NpgsqlConnection(connectionString);
        c.Open();
        using NpgsqlCommand cmd = new NpgsqlCommand(sql, c);
        cmd.ExecuteNonQuery();
    }
}
