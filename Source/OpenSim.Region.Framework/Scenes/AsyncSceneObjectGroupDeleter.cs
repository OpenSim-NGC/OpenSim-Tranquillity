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
using System.Linq;
//using System.Reflection;
using OpenMetaverse;
using OpenSim.Framework;
using OpenSim.Region.Framework.Interfaces;

using Microsoft.Extensions.Logging;

namespace OpenSim.Region.Framework.Scenes;

class DeleteToInventoryHolder
{
    public DeRezAction action;
    public IClientAPI remoteClient;
    public List<SceneObjectGroup> objectGroups;
    public UUID folderID;
    public bool permissionToDelete;
}

/// <summary>
/// Asynchronously derez objects.  This is used to derez large number of objects to inventory without holding
/// up the main client thread.
/// </summary>
public class AsyncSceneObjectGroupDeleter
{
    private static readonly ILogger m_log = LoggerProvider.CreateLogger(typeof(AsyncSceneObjectGroupDeleter));
    /// <value>
    /// Is the deleter currently enabled?
    /// </value>
    public bool Enabled;
    private Scene m_scene;

    private readonly ConcurrentQueue<DeleteToInventoryHolder> m_inventoryDeletes = new();
    private readonly object m_threadLock = new();
    private readonly object m_drainLock = new();
    private readonly object m_pendingLock = new();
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
        dtis.objectGroups = objectGroups;
        dtis.remoteClient = remoteClient;
        dtis.permissionToDelete = permissionToDelete;

        if (m_scene.RequestModuleInterface<IInventoryAccessModule>() is null)
            return;

        if (permissionToDelete)
        {
            lock (m_pendingLock)
            {
                // An object another request is already taking is left to that request; the rest of this one goes on.
                dtis.objectGroups = objectGroups.FindAll(g => !g.IsDeletePending && !g.IsDeleted);
                if (dtis.objectGroups.Count == 0)
                    return;
                foreach (SceneObjectGroup g in dtis.objectGroups)
                    g.BeginDelivery();
            }
        }

        m_inventoryDeletes.Enqueue(dtis);

        // Deletion is deferred until the inventory copy reports success.
        ScheduleDrain();
    }

    private void ScheduleDrain()
    {
        lock (m_threadLock)
        {
            if (m_running)
                return;
            m_running = true;
        }

        if (Enabled)
            Util.FireAndForget(_ => InventoryDeQueueAndDelete());
        else
            InventoryDeQueueAndDelete();
    }

    private List<List<SceneObjectGroup>> Bundles(List<SceneObjectGroup> groups)
    {
        bool coalesce = m_scene.Config.Configs["Inventory"]?.GetBoolean("CoalesceMultipleObjectsToInventory", true) ?? true;
        if (coalesce)
            return groups.GroupBy(g => g.OwnerID).Select(g => g.ToList()).ToList();
        return groups.Select(g => new List<SceneObjectGroup> { g }).ToList();
    }

    private void ClearDeletePending(IEnumerable<SceneObjectGroup> groups, bool restore)
    {
        List<SceneObjectGroup> restored = new();
        lock (m_pendingLock)
        {
            foreach (SceneObjectGroup g in groups)
            {
                bool stays = restore && g.IsDeletePending &&
                    m_scene.SceneGraph.GetGroupByPrim(g.RootPart.LocalId) == g;
                g.EndDelivery(stays);
                if (stays)
                    restored.Add(g);
            }
        }

        // Updates that came while the object was marked deleted were not sent
        foreach (SceneObjectGroup g in restored)
            g.ScheduleGroupForFullUpdate();
    }

    /// <summary>
    /// Move the next object in the queue to inventory.  Then delete it properly from the scene.
    /// </summary>
    /// <returns></returns>
    public void InventoryDeQueueAndDelete()
    {
        lock (m_drainLock)
        {
            lock (m_threadLock)
            {
                if (m_inventoryDeletes.IsEmpty)
                {
                    m_running = false;
                    return;
                }
                m_running = true;
            }

            IInventoryAccessModule invAccess = m_scene.RequestModuleInterface<IInventoryAccessModule>();
            if (invAccess == null)
            {
                // No delivery is possible; leave the groups live and clear their pending state.
                while (m_inventoryDeletes.TryDequeue(out DeleteToInventoryHolder pending))
                {
                    if (pending.permissionToDelete)
                        ClearDeletePending(pending.objectGroups, true);
                }
                lock (m_threadLock)
                    m_running = false;
                return;
            }

            int count = 0;
            while (true)
            {
                while (m_inventoryDeletes.TryDequeue(out DeleteToInventoryHolder x))
                {
                    foreach (List<SceneObjectGroup> bundle in Bundles(x.objectGroups))
                    {
                        bool copied = false;
                        try
                        {
                            List<InventoryItemBase> items = invAccess.CopyToInventory(
                                x.action, x.folderID, bundle, x.remoteClient, false);
                            copied = items is not null && items.Count > 0 && !items.Contains(null);
                        }
                        catch (Exception ex)
                        {
                            // A failed copy must not delete the scene object.
                            m_log.LogWarning("[AsyncSceneObjectGroupDeleter]: CopyToInventory failed for {0} group(s): {1}",
                                bundle.Count, ex.Message);
                        }

                        if (!copied)
                        {
                            if (x.permissionToDelete)
                                ClearDeletePending(bundle, true);
                            continue;
                        }

                        if (x.permissionToDelete)
                        {
                            foreach (SceneObjectGroup g in bundle)
                            {
                                bool deleteCompleted = false;
                                try
                                {
                                    // Non-silent: the inventory copy succeeded, and viewers must
                                    // receive the kill message or they keep a ghost object.
                                    m_scene.DeleteSceneObject(g, false);
                                    deleteCompleted = true;
                                }
                                catch (Exception ex)
                                {
                                    // A pre-unlink failure leaves the group registered and must not be stranded hidden.
                                    m_log.LogWarning("[AsyncSceneObjectGroupDeleter]: DeleteSceneObject failed for {0}: {1}",
                                        g.UUID, ex.Message);
                                }
                                finally
                                {
                                    // The membership check in ClearDeletePending prevents restoring an unlinked group.
                                    ClearDeletePending(new[] { g }, !deleteCompleted);
                                }
                            }
                        }

                        count += bundle.Count;
                        if(count > 256)
                        {
                            Thread.Sleep(50); // throttle
                            count = 0;
                        }
                    }
                }

                lock (m_threadLock)
                {
                    if (m_inventoryDeletes.IsEmpty)
                    {
                        m_running = false;
                        return;
                    }
                }
            }
        }
    }
}
