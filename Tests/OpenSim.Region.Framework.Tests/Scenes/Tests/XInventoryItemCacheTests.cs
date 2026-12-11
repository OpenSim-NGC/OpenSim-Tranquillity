/*
 * Copyright (c) 2025, Tranquillity - OpenSimulator NGC
 * Utopia Skye LLC
 *
 * This Source Code Form is subject to the terms of the
 * Mozilla Public License, v. 2.0. If a copy of the MPL was not distributed
 * with this file, You can obtain one at http://mozilla.org/MPL/2.0/.
 */

using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using OpenMetaverse;
using OpenSim.Framework;
using OpenSim.Server.Base;
using OpenSim.Server.Handlers.Inventory;
using OpenSim.Services.Connectors;
using OpenSim.Tests.Common;
using Xunit;

namespace OpenSim.Region.Framework.Scenes.Tests;

/// <summary>
/// XInventoryServicesConnector keeps the items it reads for 30 seconds. After a move, the region reads each moved item
/// back through the connector and sends it to the viewer (Scene.MoveInventoryItem), so a copy cached from before the
/// move puts the item back in its old folder in the viewer. A read that fails is not kept either.
///
/// The same holds for a delete or an update: a copy cached from before it must not outlive it, and an update does not
/// cache the caller's object, since the server may keep fields it was sent.
///
/// The inventory server is a listener on 127.0.0.1 holding one item and answering GETITEM, GETMULTIPLEITEMS,
/// MOVEITEMS, DELETEITEMS and UPDATEITEM as the inventory server handler does. The tests hold a change or a GETITEM
/// at the server to make a read and a change overlap. WebUtil's shared HTTP handlers are process-wide; this project
/// runs its test classes one at a time (AssemblyInfo.cs) and the test puts the previous handlers back.
/// </summary>
public class XInventoryItemCacheTests : OpenSimTestCase
{
    private static readonly TimeSpan s_wait = TimeSpan.FromSeconds(30);
    private static readonly UUID s_owner = new UUID("2d7a4f0e-8b13-4c59-a6e2-91f3d5c0b847");
    private static readonly UUID s_oldFolder = new UUID("8e1c5b27-3d6f-4a90-b4c8-0f2e7a9d1635");
    private static readonly UUID s_newFolder = new UUID("c3f09a6d-52e4-4b17-8d3a-6b5e0f1c27a9");

    private readonly SocketsHttpHandler m_savedRedir;
    private readonly SocketsHttpHandler m_savedNoRedir;
    private readonly HttpListener m_listener = new();
    private readonly XInventoryServicesConnector m_connector;

    // The server's item, its folder and name, and whether it has been deleted.
    private readonly InventoryItemBase m_item;
    private UUID m_folder = s_oldFolder;
    private string m_name = "notecard";
    private bool m_deleted;
    private int m_getItems;

    // Set once the server has deleted or purged a folder: the item, which was below it, is gone.
    private bool m_itemGone;

    // Hooks the tests set to hold a request at the server.
    private Action m_onMove;
    private Action m_onDelete;
    private Action m_onUpdate;
    private Action m_onGetItemRead;
    private bool m_breakNextGetItem;

    public XInventoryItemCacheTests()
    {
        m_savedRedir = WebUtil.SharedSocketsHttpHandler;
        m_savedNoRedir = WebUtil.SharedSocketsHttpHandlerNoRedir;
        WebUtil.SetupHTTPClients(false, false, null, 4);

        int port;
        using (TcpListener probe = new(IPAddress.Loopback, 0))
        {
            probe.Start();
            port = ((IPEndPoint)probe.LocalEndpoint).Port;
            probe.Stop();
        }
        string url = $"http://127.0.0.1:{port}/";
        m_listener.Prefixes.Add(url);
        m_listener.Start();
        _ = Task.Run(Serve);

        m_connector = new XInventoryServicesConnector(url);
        m_item = new InventoryItemBase(UUID.Random(), s_owner)
        {
            AssetID = UUID.Random(),
            AssetType = (int)AssetType.Notecard,
            InvType = (int)InventoryType.Notecard,
            Name = "notecard",
            Description = string.Empty,
            CreatorId = s_owner.ToString(),
            CreatorData = string.Empty,
            Folder = s_oldFolder,
        };
    }

    public override void Dispose()
    {
        m_listener.Close();
        SocketsHttpHandler ours = WebUtil.SharedSocketsHttpHandler;
        SocketsHttpHandler oursNoRedir = WebUtil.SharedSocketsHttpHandlerNoRedir;
        WebUtil.SharedSocketsHttpHandler = m_savedRedir;
        WebUtil.SharedSocketsHttpHandlerNoRedir = m_savedNoRedir;
        ours?.Dispose();
        oursNoRedir?.Dispose();
        base.Dispose();
    }

    private async Task Serve()
    {
        while (m_listener.IsListening)
        {
            HttpListenerContext ctx;
            try { ctx = await m_listener.GetContextAsync(); }
            catch { return; }

            // Each request on its own, so a held request does not hold the others.
            _ = Task.Run(() => Answer(ctx));
        }
    }

    private void Answer(HttpListenerContext ctx)
    {
        string body;
        using (StreamReader reader = new(ctx.Request.InputStream))
            body = reader.ReadToEnd();
        Dictionary<string, object> request = ServerUtils.ParseQueryString(body);

        Dictionary<string, object> result = new();
        switch (request["METHOD"].ToString())
        {
            case "GETITEM":
                Interlocked.Increment(ref m_getItems);
                if (m_itemGone)
                {
                    // The server's answer for an item it does not have: no "item".
                    m_onGetItemRead?.Invoke();
                    break;
                }
                if (m_breakNextGetItem)
                {
                    // A reply the connector cannot read an item from.
                    m_breakNextGetItem = false;
                    result["unexpected"] = "reply";
                    break;
                }
                if (m_deleted)
                {
                    // The inventory server handler answers an empty result for an item it does not have.
                    break;
                }
                InventoryItemBase copy = (InventoryItemBase)m_item.Clone();
                copy.Folder = m_folder;
                copy.Name = m_name;
                result["item"] = ServerEncodes(copy);
                m_onGetItemRead?.Invoke();
                break;

            case "GETMULTIPLEITEMS":
                if (m_deleted)
                {
                    result["item_0"] = "NULL";
                    break;
                }
                InventoryItemBase one = (InventoryItemBase)m_item.Clone();
                one.Folder = m_folder;
                one.Name = m_name;
                result["item_0"] = ServerEncodes(one);
                break;

            case "DELETEITEMS":
                m_onDelete?.Invoke();
                m_deleted = true;
                result["RESULT"] = "True";
                break;

            case "UPDATEITEM":
                m_onUpdate?.Invoke();
                // As XInventoryService.UpdateItem: the name is stored, the inventory type is kept as it was.
                m_name = request["Name"].ToString();
                result["RESULT"] = "True";
                break;

            case "MOVEITEMS":
                m_onMove?.Invoke();
                m_folder = s_newFolder;
                result["RESULT"] = "True";
                break;

            case "PURGEFOLDER":
            case "DELETEFOLDERS":
                m_itemGone = true;
                result["RESULT"] = "True";
                break;
        }

        byte[] bytes = Encoding.UTF8.GetBytes(ServerUtils.BuildXmlResponse(result));
        ctx.Response.ContentType = "text/xml";
        ctx.Response.ContentLength64 = bytes.Length;
        ctx.Response.OutputStream.Write(bytes);
        ctx.Response.Close();
    }

    private static Dictionary<string, object> ServerEncodes(InventoryItemBase item)
    {
        object handler = RuntimeHelpers.GetUninitializedObject(typeof(XInventoryConnectorPostHandler));
        MethodInfo encode = typeof(XInventoryConnectorPostHandler).GetMethod("EncodeItem", BindingFlags.NonPublic | BindingFlags.Instance);
        return (Dictionary<string, object>)encode.Invoke(handler, new object[] { item });
    }

    private bool Move()
    {
        InventoryItemBase moved = (InventoryItemBase)m_item.Clone();
        moved.Folder = s_newFolder;
        return m_connector.MoveItems(s_owner, new List<InventoryItemBase> { moved });
    }

    private bool Delete()
    {
        return m_connector.DeleteItems(s_owner, new List<UUID> { m_item.ID });
    }

    private bool Update(string name)
    {
        InventoryItemBase updated = (InventoryItemBase)m_item.Clone();
        updated.Name = name;
        return m_connector.UpdateItem(updated);
    }

    [Fact]
    public async Task AnItemReadWhileItIsBeingMovedIsReadInItsNewFolderAfterTheMove()
    {
        Assert.Equal(s_oldFolder, m_connector.GetItem(s_owner, m_item.ID).Folder);

        using ManualResetEventSlim moveArrived = new(false);
        using ManualResetEventSlim releaseMove = new(false);
        m_onMove = () =>
        {
            moveArrived.Set();
            releaseMove.Wait(s_wait);
        };

        Task<bool> move = Task.Run(Move);
        Assert.True(moveArrived.Wait(s_wait, TestContext.Current.CancellationToken), "the move did not reach the server");

        // Read while the server has the move but has not done it yet: the item is still in its old folder.
        Assert.Equal(s_oldFolder, m_connector.GetItem(s_owner, m_item.ID).Folder);

        releaseMove.Set();
        Assert.True(await move.WaitAsync(s_wait, TestContext.Current.CancellationToken));

        Assert.Equal(s_newFolder, m_connector.GetItem(s_owner, m_item.ID).Folder);
    }

    [Fact]
    public async Task AnItemFetchedWhileItIsBeingMovedIsFetchedInItsNewFolderAfterTheMove()
    {
        using ManualResetEventSlim moveArrived = new(false);
        using ManualResetEventSlim releaseMove = new(false);
        m_onMove = () =>
        {
            moveArrived.Set();
            releaseMove.Wait(s_wait);
        };

        Task<bool> move = Task.Run(Move);
        Assert.True(moveArrived.Wait(s_wait, TestContext.Current.CancellationToken), "the move did not reach the server");

        Assert.Equal(s_oldFolder, m_connector.GetMultipleItems(s_owner, new[] { m_item.ID })[0].Folder);

        releaseMove.Set();
        Assert.True(await move.WaitAsync(s_wait, TestContext.Current.CancellationToken));

        Assert.Equal(s_newFolder, m_connector.GetMultipleItems(s_owner, new[] { m_item.ID })[0].Folder);
    }

    [Fact]
    public async Task AnItemReadBeforeAMoveButAnsweredAfterItIsReadInItsNewFolderAfterTheMove()
    {
        using ManualResetEventSlim readDone = new(false);
        using ManualResetEventSlim releaseRead = new(false);
        m_onGetItemRead = () =>
        {
            m_onGetItemRead = null;
            readDone.Set();
            releaseRead.Wait(s_wait);
        };

        // The server reads the item in its old folder; its answer is held until the move is done.
        Task<InventoryItemBase> read = Task.Run(() => m_connector.GetItem(s_owner, m_item.ID));
        Assert.True(readDone.Wait(s_wait, TestContext.Current.CancellationToken), "the read did not reach the server");

        Assert.True(Move());

        releaseRead.Set();
        Assert.Equal(s_oldFolder, (await read.WaitAsync(s_wait, TestContext.Current.CancellationToken)).Folder);

        Assert.Equal(s_newFolder, m_connector.GetItem(s_owner, m_item.ID).Folder);
    }

    [Fact]
    public void AReadThatFailsIsAskedAgain()
    {
        m_breakNextGetItem = true;
        Assert.Null(m_connector.GetItem(s_owner, m_item.ID));

        InventoryItemBase item = m_connector.GetItem(s_owner, m_item.ID);

        Assert.NotNull(item);
        Assert.Equal(m_item.ID, item.ID);
        Assert.Equal(2, m_getItems);
    }

    [Fact]
    public async Task GetItem_ReadWhileTheItemIsBeingDeleted_IsNotFoundAfterTheDelete()
    {
        Assert.NotNull(m_connector.GetItem(s_owner, m_item.ID));

        using ManualResetEventSlim deleteArrived = new(false);
        using ManualResetEventSlim releaseDelete = new(false);
        m_onDelete = () =>
        {
            deleteArrived.Set();
            releaseDelete.Wait(s_wait);
        };

        Task<bool> delete = Task.Run(Delete);
        Assert.True(deleteArrived.Wait(s_wait, TestContext.Current.CancellationToken), "the delete did not reach the server");

        // Read while the server has the delete but has not done it yet: the item is still there.
        Assert.NotNull(m_connector.GetItem(s_owner, m_item.ID));

        releaseDelete.Set();
        Assert.True(await delete.WaitAsync(s_wait, TestContext.Current.CancellationToken));

        Assert.Null(m_connector.GetItem(s_owner, m_item.ID));
    }

    [Fact]
    public async Task GetMultipleItems_FetchedWhileTheItemIsBeingDeleted_IsNotFoundAfterTheDelete()
    {
        using ManualResetEventSlim deleteArrived = new(false);
        using ManualResetEventSlim releaseDelete = new(false);
        m_onDelete = () =>
        {
            deleteArrived.Set();
            releaseDelete.Wait(s_wait);
        };

        Task<bool> delete = Task.Run(Delete);
        Assert.True(deleteArrived.Wait(s_wait, TestContext.Current.CancellationToken), "the delete did not reach the server");

        Assert.NotNull(m_connector.GetMultipleItems(s_owner, new[] { m_item.ID })[0]);

        releaseDelete.Set();
        Assert.True(await delete.WaitAsync(s_wait, TestContext.Current.CancellationToken));

        Assert.Null(m_connector.GetMultipleItems(s_owner, new[] { m_item.ID })[0]);
    }

    [Fact]
    public async Task GetItem_ReadBeforeADeleteButAnsweredAfterIt_IsNotFoundAfterTheDelete()
    {
        using ManualResetEventSlim readDone = new(false);
        using ManualResetEventSlim releaseRead = new(false);
        m_onGetItemRead = () =>
        {
            m_onGetItemRead = null;
            readDone.Set();
            releaseRead.Wait(s_wait);
        };

        // The server reads the item before the delete; its answer is held until the delete is done.
        Task<InventoryItemBase> read = Task.Run(() => m_connector.GetItem(s_owner, m_item.ID));
        Assert.True(readDone.Wait(s_wait, TestContext.Current.CancellationToken), "the read did not reach the server");

        Assert.True(Delete());

        releaseRead.Set();
        Assert.NotNull(await read.WaitAsync(s_wait, TestContext.Current.CancellationToken));

        Assert.Null(m_connector.GetItem(s_owner, m_item.ID));
    }

    [Fact]
    public async Task GetItem_ReadBeforeAnUpdateButAnsweredAfterIt_ReturnsTheUpdatedItem()
    {
        using ManualResetEventSlim readDone = new(false);
        using ManualResetEventSlim releaseRead = new(false);
        m_onGetItemRead = () =>
        {
            m_onGetItemRead = null;
            readDone.Set();
            releaseRead.Wait(s_wait);
        };

        // The server reads the item before the update; its answer is held until the update is done.
        Task<InventoryItemBase> read = Task.Run(() => m_connector.GetItem(s_owner, m_item.ID));
        Assert.True(readDone.Wait(s_wait, TestContext.Current.CancellationToken), "the read did not reach the server");

        Assert.True(Update("renamed"));

        releaseRead.Set();
        Assert.Equal("notecard", (await read.WaitAsync(s_wait, TestContext.Current.CancellationToken)).Name);

        Assert.Equal("renamed", m_connector.GetItem(s_owner, m_item.ID).Name);
    }

    [Fact]
    public async Task GetItem_ReadWhileTheItemIsBeingUpdated_ReturnsTheUpdatedItemAfterTheUpdate()
    {
        Assert.Equal("notecard", m_connector.GetItem(s_owner, m_item.ID).Name);

        using ManualResetEventSlim updateArrived = new(false);
        using ManualResetEventSlim releaseUpdate = new(false);
        m_onUpdate = () =>
        {
            updateArrived.Set();
            releaseUpdate.Wait(s_wait);
        };

        Task<bool> update = Task.Run(() => Update("renamed"));
        Assert.True(updateArrived.Wait(s_wait, TestContext.Current.CancellationToken), "the update did not reach the server");

        Assert.Equal("notecard", m_connector.GetItem(s_owner, m_item.ID).Name);

        releaseUpdate.Set();
        Assert.True(await update.WaitAsync(s_wait, TestContext.Current.CancellationToken));

        Assert.Equal("renamed", m_connector.GetItem(s_owner, m_item.ID).Name);
    }

    [Fact]
    public void UpdateItem_ServerKeepsAFieldItWasSent_NextReadReturnsWhatTheServerStored()
    {
        InventoryItemBase sent = (InventoryItemBase)m_item.Clone();
        sent.Name = "renamed";
        sent.InvType = (int)InventoryType.Object;

        Assert.True(m_connector.UpdateItem(sent));
        sent.Name = "changed by the caller afterwards";
        InventoryItemBase read = m_connector.GetItem(s_owner, m_item.ID);

        Assert.NotSame(sent, read);
        Assert.Equal("renamed", read.Name);
        Assert.Equal((int)InventoryType.Notecard, read.InvType);
    }
    // A folder purge or delete removes everything below the folder, at any depth. The connector cannot tell from a
    // cached item whether its folder was below the one removed, so the owner's cached items must not outlive it.

    [Fact]
    public void AnItemBelowAPurgedFolderIsNotReadFromTheCacheAfterThePurge()
    {
        Assert.NotNull(m_connector.GetItem(s_owner, m_item.ID));

        // Empty Trash: the item's folder is a subfolder of the one purged.
        Assert.True(m_connector.PurgeFolder(new InventoryFolderBase(UUID.Random(), s_owner)));

        Assert.Null(m_connector.GetItem(s_owner, m_item.ID));
    }

    [Fact]
    public void AnItemInADeletedFolderIsNotReadFromTheCacheAfterTheDelete()
    {
        Assert.NotNull(m_connector.GetItem(s_owner, m_item.ID));

        Assert.True(m_connector.DeleteFolders(s_owner, new List<UUID> { s_oldFolder }, false));

        Assert.Null(m_connector.GetItem(s_owner, m_item.ID));
    }

    [Fact]
    public void AnItemBelowAPurgedFolderOfNoKnownOwnerIsNotReadFromTheCacheAfterThePurge()
    {
        Assert.NotNull(m_connector.GetItem(s_owner, m_item.ID));

        // A folder given by its id alone, as the inventory server handler builds one.
        Assert.True(m_connector.PurgeFolder(new InventoryFolderBase(UUID.Random())));

        Assert.Null(m_connector.GetItem(s_owner, m_item.ID));
    }

    [Fact]
    public async Task AnItemReadBeforeAPurgeButAnsweredAfterItIsNotKept()
    {
        using ManualResetEventSlim readDone = new(false);
        using ManualResetEventSlim releaseRead = new(false);
        m_onGetItemRead = () =>
        {
            m_onGetItemRead = null;
            readDone.Set();
            releaseRead.Wait(s_wait);
        };

        // The server reads the item before the purge; its answer is held until the purge is done.
        Task<InventoryItemBase> read = Task.Run(() => m_connector.GetItem(s_owner, m_item.ID));
        Assert.True(readDone.Wait(s_wait, TestContext.Current.CancellationToken), "the read did not reach the server");

        Assert.True(m_connector.PurgeFolder(new InventoryFolderBase(UUID.Random(), s_owner)));

        releaseRead.Set();
        Assert.NotNull(await read.WaitAsync(s_wait, TestContext.Current.CancellationToken));

        Assert.Null(m_connector.GetItem(s_owner, m_item.ID));
    }
}
