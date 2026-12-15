/*
 * Copyright (c) 2025, Tranquillity - OpenSimulator NGC
 * Utopia Skye LLC
 *
 * This Source Code Form is subject to the terms of the
 * Mozilla Public License, v. 2.0. If a copy of the MPL was not distributed
 * with this file, You can obtain one at http://mozilla.org/MPL/2.0/.
 */

using Nini.Config;
using OpenMetaverse;
using OpenSim.Data;
using OpenSim.Framework;
using OpenSim.OfflineIM;
using OpenSim.Server.Base;
using OpenSim.Tests.Common;
using Xunit;
using Assert = Xunit.Assert;

namespace OpenSim.Server.Handlers.Tests;

/// <summary>
/// "Offline Message Module V2" on a SQLite standalone: the real OfflineIMService with no OfflineMessageURL, its store
/// taken from [DatabaseService] as on a default standalone. A SQLite store keeps one connection per table type for
/// the process, so every test here shares one database, with recipients of its own.
/// </summary>
[Collection("SQLite stores")]
public class SqliteOfflineIMStoreTests
{
    private const int MaxOfflineIMs = 3;

    private static readonly string s_dir = Environment.GetEnvironmentVariable("SQLITE_QUERY_TEST_DIR")
        is { Length: > 0 } dir ? dir : AppContext.BaseDirectory;
    private static readonly string s_connection =
        "Data Source=" + Path.Combine(s_dir, "offlineim-" + Guid.NewGuid().ToString("N") + ".db") + ";Version=3";

    private static readonly System.Lazy<OfflineIMService> s_service = new(() =>
    {
        var config = new IniConfigSource();
        IConfig db = config.AddConfig("DatabaseService");
        db.Set("StorageProvider", "OpenSim.Data.SQLite.dll");
        db.Set("ConnectionString", s_connection);
        config.AddConfig("Messaging").Set("MaxOfflineIMs", MaxOfflineIMs.ToString());
        return new OfflineIMService(config);
    });

    private static GridInstantMessage Message(UUID from, UUID to, string text) => new()
    {
        fromAgentID = from.Guid,
        fromAgentName = "Sender",
        toAgentID = to.Guid,
        dialog = (byte)InstantMessageDialog.MessageFromAgent,
        message = text,
        imSessionID = UUID.Random().Guid,
        binaryBucket = [],
    };

    [Fact]
    public void AStoredMessageIsDeliveredOnceThenDeleted()
    {
        UUID from = UUID.Random(), to = UUID.Random();

        Assert.True(s_service.Value.StoreMessage(Message(from, to, "first"), out string reason), reason);
        Assert.True(s_service.Value.StoreMessage(Message(from, to, "second <&> é"), out reason), reason);

        List<GridInstantMessage> got = s_service.Value.GetMessages(to);
        Assert.Equal(["first", "second <&> é"], got.Select(m => m.message).Order());
        Assert.All(got, m => Assert.Equal(from.Guid, m.fromAgentID));
        Assert.All(got, m => Assert.Equal(to.Guid, m.toAgentID));

        Assert.Empty(s_service.Value.GetMessages(to));
    }

    [Fact]
    public void MessagesBeyondTheCapAreRefusedForThatRecipientOnly()
    {
        UUID from = UUID.Random(), full = UUID.Random(), other = UUID.Random();
        for (int i = 0; i < MaxOfflineIMs; i++)
            Assert.True(s_service.Value.StoreMessage(Message(from, full, "m" + i), out string reason), reason);

        Assert.False(s_service.Value.StoreMessage(Message(from, full, "one too many"), out string refused));
        Assert.NotEmpty(refused);
        Assert.True(s_service.Value.StoreMessage(Message(from, other, "still room"), out string ok), ok);

        Assert.Equal(MaxOfflineIMs, s_service.Value.GetMessages(full).Count);
        // once delivered, the recipient has room again
        Assert.True(s_service.Value.StoreMessage(Message(from, full, "after delivery"), out string again), again);
    }

    [Fact]
    public void DeletingAUsersMessagesRemovesThoseToAndFromThem()
    {
        UUID user = UUID.Random(), friend = UUID.Random(), bystander = UUID.Random();
        Assert.True(s_service.Value.StoreMessage(Message(friend, user, "to the user"), out string reason), reason);
        Assert.True(s_service.Value.StoreMessage(Message(user, friend, "from the user"), out reason), reason);
        Assert.True(s_service.Value.StoreMessage(Message(bystander, friend, "unrelated"), out reason), reason);

        s_service.Value.DeleteMessages(user);

        Assert.Empty(s_service.Value.GetMessages(user));
        Assert.Equal(["unrelated"], s_service.Value.GetMessages(friend).Select(m => m.message));
    }

    [Fact]
    public void TheStoreDeletesMessagesOlderThanTwoWeeks()
    {
        _ = s_service.Value;   // the service's store runs the migration on this database
        IOfflineIMData store = ServerUtils.LoadPlugin<IOfflineIMData>("OpenSim.Data.SQLite.dll",
            new object[] { s_connection, "im_offline" });
        Assert.NotNull(store);

        UUID to = UUID.Random();
        OfflineIMData Row(string message, string? stamp)
        {
            var data = new Dictionary<string, string> { ["Message"] = message };
            if (stamp is not null)
                data["TMStamp"] = stamp;
            return new OfflineIMData { PrincipalID = to, FromID = UUID.Random(), Data = data };
        }
        string old = DateTime.UtcNow.AddDays(-15).ToString("yyyy-MM-dd HH:mm:ss");
        string recent = DateTime.UtcNow.AddDays(-13).ToString("yyyy-MM-dd HH:mm:ss");
        Assert.True(store.Store(Row("old", old)));
        Assert.True(store.Store(Row("recent", recent)));
        Assert.True(store.Store(Row("new", null)));
        Assert.Equal(3, store.GetCount("PrincipalID", to.ToString()));

        store.DeleteOld();

        Assert.Equal(["new", "recent"], store.Get("PrincipalID", to.ToString()).Select(r => r.Data["Message"]).Order());
    }

    /// <summary>A message transfer module that only raises its undelivered event, as one shared by every region.</summary>
    private sealed class UndeliveredOnly : OpenSim.Region.Framework.Interfaces.IMessageTransferModule
    {
        public event OpenSim.Region.Framework.Interfaces.UndeliveredMessage? OnUndeliveredMessage;

        public void SendInstantMessage(GridInstantMessage im,
            OpenSim.Region.Framework.Interfaces.MessageResultNotification result, bool ToRootOnly = false) => result(false);

        public void HandleUndeliverableMessage(GridInstantMessage im,
            OpenSim.Region.Framework.Interfaces.MessageResultNotification result)
        {
            var handlers = OnUndeliveredMessage;
            handlers?.Invoke(im);
            result(handlers != null);
        }

        public int Handlers => OnUndeliveredMessage?.GetInvocationList().Length ?? 0;
    }

    /// <summary>
    /// A region restart removes the region from the module and adds it again. The module used to let go of the
    /// transfer module's undelivered event on any region's removal and only take it again when it had no transfer
    /// module at all, so after one restart no undelivered message was stored, in any region, until the server
    /// restarted. The handler now stays attached while a region is loaded, and is attached again after the last one.
    /// </summary>
    [Fact]
    public void AnUndeliveredMessageIsStoredAfterARegionRestarts()
    {
        var config = new IniConfigSource();
        IConfig db = config.AddConfig("DatabaseService");
        db.Set("StorageProvider", "OpenSim.Data.SQLite.dll");
        db.Set("ConnectionString", s_connection);
        IConfig messaging = config.AddConfig("Messaging");
        messaging.Set("OfflineMessageModule", "Offline Message Module V2");
        messaging.Set("MaxOfflineIMs", MaxOfflineIMs.ToString());

        var transfer = new UndeliveredOnly();
        var sh = new SceneHelpers();
        var alpha = sh.SetupScene("Alpha", UUID.Random(), 1000, 1000);
        var beta = sh.SetupScene("Beta", UUID.Random(), 1001, 1000);
        alpha.RegisterModuleInterface<OpenSim.Region.Framework.Interfaces.IMessageTransferModule>(transfer);
        beta.RegisterModuleInterface<OpenSim.Region.Framework.Interfaces.IMessageTransferModule>(transfer);

        var module = new OfflineIMRegionModule();
        module.Initialise(config);
        module.AddRegion(alpha);
        module.AddRegion(beta);
        module.RegionLoaded(alpha);
        module.RegionLoaded(beta);
        Assert.Equal(1, transfer.Handlers);

        bool Undelivered(string text, out UUID to)
        {
            to = UUID.Random();
            bool delivered = false;
            transfer.HandleUndeliverableMessage(Message(UUID.Random(), to, text), ok => delivered = ok);
            return delivered;
        }

        // Beta restarts, Alpha stays up
        module.RemoveRegion(beta);
        module.AddRegion(beta);
        module.RegionLoaded(beta);
        Assert.Equal(1, transfer.Handlers);
        Assert.True(Undelivered("after Beta restarted", out UUID first));
        Assert.Equal(["after Beta restarted"], module.GetMessages(first).Select(m => m.message));

        // every region restarts, one after the other, then both at once
        module.RemoveRegion(alpha);
        module.RemoveRegion(beta);
        Assert.Equal(0, transfer.Handlers);
        module.AddRegion(alpha);
        module.RegionLoaded(alpha);
        module.AddRegion(beta);
        module.RegionLoaded(beta);
        Assert.Equal(1, transfer.Handlers);
        Assert.True(Undelivered("after both restarted", out UUID second));
        Assert.Equal(["after both restarted"], module.GetMessages(second).Select(m => m.message));
    }

    /// <summary>
    /// Regions are added and removed on other threads, under the region list's lock. Looking up the sender of an
    /// undelivered message (FindClient, FindScene) and Close used the list without that lock, so a region coming or
    /// going at the same moment could fail the lookup ("Collection was modified"). Each now waits for the lock.
    /// </summary>
    [Fact]
    public async Task TheRegionListIsReadAndClearedOnlyUnderItsLock()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        const System.Reflection.BindingFlags Private =
            System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance;
        var module = new OfflineIMRegionModule();
        object list = typeof(OfflineIMRegionModule).GetField("m_SceneList", Private)!.GetValue(module)!;
        System.Reflection.MethodInfo findClient = typeof(OfflineIMRegionModule).GetMethod("FindClient", Private)!;
        System.Reflection.MethodInfo findScene = typeof(OfflineIMRegionModule).GetMethod("FindScene", Private)!;

        using var held = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        Task holder = Task.Run(() =>
        {
            lock (list)
            {
                held.Set();
                release.Wait(ct);
            }
        }, ct);
        held.Wait(ct);

        Task[] users =
        [
            Task.Run(() => findClient.Invoke(module, [UUID.Random()]), ct),
            Task.Run(() => findScene.Invoke(module, [UUID.Random()]), ct),
            Task.Run(module.Close, ct),
        ];
        await Task.Delay(300, ct);
        Assert.All(users, t => Assert.False(t.IsCompleted, "the region list was used while another thread held its lock"));

        release.Set();
        await Task.WhenAll(users).WaitAsync(TimeSpan.FromSeconds(10), ct);
        await holder;
    }
}

/// <summary>A region whose offline IM store cannot be loaded runs without offline messages instead of stopping.</summary>
[Collection("LogCapture")]
public class OfflineIMModuleMissingStoreTests
{
    [Fact]
    public void AProviderWithoutAnOfflineIMStoreDisablesTheModuleWithAnError()
    {
        var config = new IniConfigSource();
        IConfig messaging = config.AddConfig("Messaging");
        messaging.Set("OfflineMessageModule", "Offline Message Module V2");
        messaging.Set("StorageProvider", "OpenSim.Framework.dll");   // loads, but has no IOfflineIMData

        var module = new OfflineIMRegionModule();
        using (var log = new LogCapture())
        {
            module.Initialise(config);

            Assert.Equal(Microsoft.Extensions.Logging.LogLevel.Error, log.LevelOf("Offline messages are disabled"));
            Assert.True(log.Contains("OpenSim.Framework.dll"));
        }

        // disabled: the region does not offer the offline IM service
        var scene = new SceneHelpers().SetupScene();
        module.AddRegion(scene);
        Assert.Null(scene.RequestModuleInterface<OpenSim.Services.Interfaces.IOfflineIMService>());
    }
}
