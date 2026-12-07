/*
 * Copyright (c) 2026, Tranquillity - OpenSimulator NGC
 * Utopia Skye LLC
 *
 * This Source Code Form is subject to the terms of the
 * Mozilla Public License, v. 2.0. If a copy of the MPL was not distributed
 * with this file, You can obtain one at http://mozilla.org/MPL/2.0/.
 */

using System.Reflection;
using System.Runtime.ExceptionServices;

using OpenMetaverse;

using OpenSim.Region.Framework.Scenes;
using OpenSim.Services.Interfaces;

namespace OpenSim.Tests.Common;

/// <summary>
/// Sits in front of a scene's inventory service. It can hold reads of one item until several callers have arrived,
/// so that two requests are known to have read the item before either goes on, and it can make deletes fail.
/// Everything else goes to the real service.
/// </summary>
public class InventoryServiceGate : DispatchProxy
{
    private IInventoryService m_inner;
    private readonly ManualResetEventSlim m_open = new(true);
    private UUID m_heldItem;
    private int m_toHold;
    private int m_arrived;

    /// <summary>When true, DeleteItems answers false and deletes nothing.</summary>
    public bool FailDeletes { get; set; }

    /// <summary>How many held reads have arrived since <see cref="HoldReads"/>.</summary>
    public int Arrived => Volatile.Read(ref m_arrived);

    /// <summary>
    /// Put a gate in front of the scene's inventory service. Scene keeps the service it resolved in a protected field
    /// on first use, so registering a new module interface would not reach it.
    /// </summary>
    public static InventoryServiceGate Install(Scene scene)
    {
        IInventoryService proxy = Create<IInventoryService, InventoryServiceGate>();
        InventoryServiceGate gate = (InventoryServiceGate)(object)proxy;
        gate.m_inner = scene.InventoryService;
        typeof(Scene).GetField("m_InventoryService", BindingFlags.NonPublic | BindingFlags.Instance)!
            .SetValue(scene, proxy);
        return gate;
    }

    /// <summary>
    /// Hold reads of <paramref name="itemId"/> until <paramref name="readers"/> of them have arrived, or until
    /// <see cref="Open"/> is called. Reads that arrive after that pass straight through.
    /// </summary>
    public void HoldReads(UUID itemId, int readers)
    {
        m_heldItem = itemId;
        m_toHold = readers;
        Volatile.Write(ref m_arrived, 0);
        m_open.Reset();
    }

    public void Open() => m_open.Set();

    protected override object Invoke(MethodInfo targetMethod, object[] args)
    {
        if (FailDeletes && targetMethod.Name == nameof(IInventoryService.DeleteItems))
            return false;

        if (targetMethod.Name == nameof(IInventoryService.GetItem) && args.Length == 2 &&
            args[1] is UUID itemId && itemId == m_heldItem && !m_open.IsSet)
        {
            if (Interlocked.Increment(ref m_arrived) >= m_toHold)
                m_open.Set();
            m_open.Wait(TimeSpan.FromSeconds(30));
        }

        try
        {
            return targetMethod.Invoke(m_inner, args);
        }
        catch (TargetInvocationException e)
        {
            ExceptionDispatchInfo.Capture(e.InnerException!).Throw();
            throw;
        }
    }
}
