/*
 * Copyright (c) 2026, Tranquillity - OpenSimulator NGC
 * Utopia Skye LLC
 *
 * This Source Code Form is subject to the terms of the
 * Mozilla Public License, v. 2.0. If a copy of the MPL was not distributed
 * with this file, You can obtain one at http://mozilla.org/MPL/2.0/.
 */

using OpenMetaverse;
using OpenSim.Data;
using OpenSim.Services.AuthenticationService;
using OpenSim.Tests.Common;
using Xunit;
using Assert = Xunit.Assert;

namespace OpenSim.Server.Handlers.Tests;

/// <summary>
/// A web login key is used once: a login with it succeeds only when the key has been cleared in the store, and two
/// logins with the same key at the same time give one token, not two.
/// </summary>
public class WebkeyConsumeTests
{
    /// <summary>An auth store holding one row in memory. <see cref="StoreAnswer"/> is what Store returns.</summary>
    private sealed class OneRowStore
    {
        private readonly object m_lock = new();
        private readonly Dictionary<string, object> m_row;
        public bool StoreAnswer = true;
        public Barrier? ReadersMeet;
        public readonly IAuthenticationData Data;

        public OneRowStore(UUID principal, UUID key)
        {
            m_row = new Dictionary<string, object>
            {
                ["accountType"] = "UserAccount",
                ["webLoginKey"] = key.ToString(),
                ["passwordHash"] = "hash",
                ["passwordSalt"] = "salt",
            };
            Data = StubProxy.Create<IAuthenticationData>((method, args) =>
            {
                switch (method.Name)
                {
                    case nameof(IAuthenticationData.Get):
                        AuthenticationData copy;
                        lock (m_lock)
                            copy = new AuthenticationData { PrincipalID = principal, Data = new Dictionary<string, object>(m_row) };
                        // two logins read the row before either writes it, when the service lets them
                        ReadersMeet?.SignalAndWait(TimeSpan.FromSeconds(2));
                        return (true, copy);
                    case nameof(IAuthenticationData.Store):
                        if (!StoreAnswer)
                            return (true, false);
                        lock (m_lock)
                            foreach (KeyValuePair<string, object> kv in ((AuthenticationData)args[0]).Data)
                                m_row[kv.Key] = kv.Value;
                        return (true, true);
                    case nameof(IAuthenticationData.SetToken):
                        return (true, true);
                }
                return (false, null);
            });
        }

        public string Key
        {
            get { lock (m_lock) return (string)m_row["webLoginKey"]; }
        }
    }

    private static WebkeyAuthenticationService Service(OneRowStore store) =>
        UninitializedService.Create<WebkeyAuthenticationService>(("m_Database", store.Data));

    [Fact]
    public void Authenticate_StoreDoesNotClearTheKey_IsRefused()
    {
        UUID principal = UUID.Random();
        UUID key = UUID.Random();
        var store = new OneRowStore(principal, key) { StoreAnswer = false };

        string token = Service(store).Authenticate(principal, key.ToString(), 30);

        Assert.Equal(string.Empty, token);
    }

    [Fact]
    public void Authenticate_KeyClearedInTheStore_GivesATokenOnce()
    {
        UUID principal = UUID.Random();
        UUID key = UUID.Random();
        var store = new OneRowStore(principal, key);
        WebkeyAuthenticationService service = Service(store);

        Assert.NotEqual(string.Empty, service.Authenticate(principal, key.ToString(), 30));
        Assert.Equal(UUID.Zero.ToString(), store.Key);
        Assert.Equal(string.Empty, service.Authenticate(principal, key.ToString(), 30));
    }

    [Fact]
    public void Authenticate_TwoLoginsWithOneKeyAtOnce_GiveOneToken()
    {
        UUID principal = UUID.Random();
        UUID key = UUID.Random();
        var store = new OneRowStore(principal, key) { ReadersMeet = new Barrier(2) };
        WebkeyAuthenticationService service = Service(store);
        string[] tokens = new string[2];

        Thread[] logins = Enumerable.Range(0, 2)
            .Select(i => new Thread(() => tokens[i] = service.Authenticate(principal, key.ToString(), 30)) { IsBackground = true })
            .ToArray();
        foreach (Thread t in logins)
            t.Start();
        foreach (Thread t in logins)
            Assert.True(t.Join(TimeSpan.FromSeconds(20)), "a login did not finish");

        Assert.Single(tokens, t => t.Length > 0);
        store.ReadersMeet?.Dispose();
    }
}
