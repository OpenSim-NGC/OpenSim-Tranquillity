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
using System.Diagnostics;
using System.Reflection;
using OpenMetaverse;
using OpenSim.Data;
using OpenSim.Data.SQLite;
using Xunit;
using Assert = Xunit.Assert;

namespace OpenSim.Server.Handlers.Tests;

/// <summary>
/// A store's statement that meets another connection's lock on the same file waits for it: under login load a login
/// read the active gestures from inventory.db while account creation wrote folders through the folder handler's own
/// connection, and failed with "database is locked" (SQLITE_BUSY, after System.Data.SQLite's 3 quick prepare retries).
/// </summary>
[Collection("SQLite stores")]
public sealed class SqliteBusyUnderLoadTests
{
    private static readonly string s_dir = Environment.GetEnvironmentVariable("SQLITE_QUERY_TEST_DIR")
        is { Length: > 0 } dir ? dir : AppContext.BaseDirectory;

    /// <summary>
    /// The connection the inventory item handler really uses. It is static per handler type, so the first
    /// SQLiteXInventoryData made in this process chose its file.
    /// </summary>
    private static SQLiteConnection ItemConnection()
    {
        _ = new SQLiteXInventoryData(
            "Data Source=" + Path.Combine(s_dir, "busy-" + Guid.NewGuid().ToString("N") + ".db") + ";Version=3",
            string.Empty);
        FieldInfo f = typeof(SQLiteGenericTableHandler<XInventoryItem>).GetField("m_Connection",
            BindingFlags.NonPublic | BindingFlags.Static)!;
        return (SQLiteConnection)f.GetValue(null)!;
    }

    [Fact]
    public void AStoresConnectionWaitsForAnotherConnectionsLock()
    {
        SQLiteConnection c = ItemConnection();
        long timeout;
        lock (c)
        {
            using var cmd = new SQLiteCommand("PRAGMA busy_timeout", c);
            timeout = Convert.ToInt64(cmd.ExecuteScalar());
        }

        Assert.Equal(SQLiteUtil.BusyTimeoutMs, timeout);
    }

    [Fact]
    public void ALoginsGestureReadWaitsWhileAnotherConnectionWritesTheSameFile()
    {
        SQLiteConnection items = ItemConnection();
        var store = new SQLiteXInventoryData(items.ConnectionString, string.Empty);

        // Another connection to the file (the folder handler's, in the server) writes: it holds the write lock, and
        // changes the schema, so the reader must read it again under that lock.
        using var writer = new SQLiteConnection("Data Source=" + items.FileName + ";Version=3");
        writer.Open();
        using (var begin = new SQLiteCommand("BEGIN EXCLUSIVE; CREATE TABLE busy_" + Guid.NewGuid().ToString("N") + " (x INTEGER);", writer))
            begin.ExecuteNonQuery();

        var hold = TimeSpan.FromMilliseconds(1500);
        Task release = Task.Run(async () =>
        {
            await Task.Delay(hold);
            using var commit = new SQLiteCommand("COMMIT", writer);
            commit.ExecuteNonQuery();
        });

        var sw = Stopwatch.StartNew();
        XInventoryItem[] gestures = store.GetActiveGestures(UUID.Random());
        sw.Stop();
        release.Wait();

        Assert.Empty(gestures);
        Assert.True(sw.Elapsed >= hold - TimeSpan.FromMilliseconds(200), $"answered in {sw.ElapsedMilliseconds} ms, while the lock was held");
    }

    [Theory]
    [InlineData("URI=file:inventory.db;UseUTF16Encoding=True", "URI=file:inventory.db;UseUTF16Encoding=True;BusyTimeout=30000")]
    [InlineData("URI=file:Asset.db", "URI=file:Asset.db;BusyTimeout=30000")]
    [InlineData("Data Source=x.db;Version=3;", "Data Source=x.db;Version=3;BusyTimeout=30000")]
    [InlineData("Data Source=x.db;busytimeout=500", "Data Source=x.db;busytimeout=500")]
    public void TheBusyTimeoutIsAddedUnlessOneIsGiven(string given, string expected)
    {
        Assert.Equal(expected, SQLiteUtil.WithBusyTimeout(given));
    }
}
