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

using System.Collections.Concurrent;
using System.Reflection;
using OpenMetaverse;
using OpenSim.Framework;
using OpenSim.Region.Framework.Interfaces;

using Microsoft.Extensions.Logging;

namespace OpenSim.Region.Framework.Scenes;

class DeleteToInventoryHolder
{
    public DeRezAction action;
    public IClientAPI remoteClient;
    public Dictionary<SceneObjectGroup, UUID> owners;
    public UUID folderID;
    public bool permissionToDelete;
}

/// <summary>
/// Asynchronously derez objects.  This is used to derez large number of objects to inventory without holding
/// up the main client thread.
/// </summary>
public class AsyncSceneObjectGroupDeleter
{
    private static readonly ILogger m_log = LoggerProvider.CreateLogger(MethodBase.GetCurrentMethod().DeclaringType);
    /// <value>
    /// Is the deleter currently enabled?
    /// </value>
    public bool Enabled;
    private Scene m_scene;

    private readonly ConcurrentQueue<DeleteToInventoryHolder> m_inventoryDeletes = new();
    private readonly object m_threadLock = new();
    private bool m_running;

    public AsyncSceneObjectGroupDeleter(Scene scene)
    {
        m_scene = scene;
    }

    /// <summary>
    /// Delete the given object from the scene
    /// </summary>
    public void DeleteToInventory(DeRezAction action, UUID folderID,
            List<SceneObjectGroup> objectGroups, IClientAPI remoteClient,
            bool permissionToDelete)
    {
        DeleteToInventoryHolder dtis = new DeleteToInventoryHolder();
        dtis.action = action;
        dtis.folderID = folderID;
        dtis.remoteClient = remoteClient;
        dtis.permissionToDelete = permissionToDelete;

        dtis.owners = objectGroups.Distinct().ToDictionary(g => g, g => g.OwnerID);
        lock (m_threadLock)
        {
            m_inventoryDeletes.Enqueue(dtis);
            if (m_running)
                return;
            m_running = true;
        }
        if (Enabled)
            Util.FireAndForget(_ => InventoryDeQueueAndDelete());
        else
            InventoryDeQueueAndDelete();
    }

    private void CopyBundle(IInventoryAccessModule inventory, DeleteToInventoryHolder request, List<SceneObjectGroup> groups)
    {
        // Acquire in a consistent order, independent of the selection order.
        var locks = groups.OrderBy(g => g.UUID).Select(g => g.OwnershipLock).ToArray();
        int acquired = 0;
        try
        {
            for (; acquired < locks.Length; acquired++)
                Monitor.Enter(locks[acquired]);
            if (groups.Any(g => g.IsDeleted || g.inTransit || g.IsAttachment || g.OwnerID != request.owners[g]))
                return;

            var saved = inventory.CopyToInventory(request.action, request.folderID, groups, request.remoteClient, false);
            if (!request.permissionToDelete)
                return;
            if (saved is not [{ }] && groups[0].OwnerID.IsNotZero())
            {
                m_log.LogWarning("[ASYNC DELETER]: Inventory refused a bundle of {0} objects. Kept in region.", groups.Count);
                return;
            }
            foreach (var group in groups)
                m_scene.DeleteSceneObject(group, false);
        }
        finally
        {
            while (acquired > 0)
                Monitor.Exit(locks[--acquired]);
        }
    }

    /// <summary>
    /// Move the next object in the queue to inventory.  Then delete it properly from the scene.
    /// </summary>
    /// <returns></returns>
    public void InventoryDeQueueAndDelete()
    {
        int count = 0;
        while (true)
        {
            DeleteToInventoryHolder request;
            lock (m_threadLock)
            {
                if (!m_inventoryDeletes.TryDequeue(out request))
                {
                    m_running = false;
                    return;
                }
            }
            var inventory = m_scene.RequestModuleInterface<IInventoryAccessModule>();
            if (inventory == null)
                continue;
            foreach (var bundle in request.owners.Keys.GroupBy(g =>
                inventory.CoalesceMultipleObjectsToInventory ? request.owners[g] : g.UUID))
            {
                try
                {
                    CopyBundle(inventory, request, bundle.ToList());
                }
                catch (Exception e)
                {
                    m_log.LogError(e, "[ASYNC DELETER]: Failed to process an inventory bundle");
                }
            }
            count += request.owners.Count;
            if (count > 256)
            {
                Thread.Sleep(50);
                count = 0;
            }
        }
    }
}
