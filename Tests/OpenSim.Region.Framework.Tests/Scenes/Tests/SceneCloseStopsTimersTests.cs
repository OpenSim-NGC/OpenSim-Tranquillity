/*
 * Copyright (c) 2026 Legion Builds
 *
 * This Source Code Form is subject to the terms of the
 * Mozilla Public License, v. 2.0. If a copy of the MPL was not distributed
 * with this file, You can obtain one at http://mozilla.org/MPL/2.0/.
 */

using System.Reflection;
using System.Runtime.CompilerServices;
using Timer = System.Timers.Timer;
using Nini.Config;
using OpenMetaverse;
using OpenSim.Framework;
using OpenSim.Region.Framework.Interfaces;
using OpenSim.Services.Interfaces;
using OpenSim.Tests.Common;
using Xunit;

namespace OpenSim.Region.Framework.Scenes.Tests;

/// <summary>
/// A closed scene must not keep running its timers. Scene.Close() used to stop only the restart timer, so the
/// one-second watchdog, the world map refresh timer (which registers the region with the grid again each time it
/// fires) and the restart-notify timer stayed armed, and a closed scene stayed reachable from the timer queue.
/// </summary>
public class SceneCloseStopsTimersTests : OpenSimTestCase
{
    private const BindingFlags Instance = BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Instance;

    private static Timer TimerOf(Scene scene, string field) =>
        (Timer)typeof(Scene).GetField(field, Instance).GetValue(scene);

    private static IConfigSource MapRefreshConfig(int seconds)
    {
        IConfigSource config = new IniConfigSource();
        // The scene reads its map settings only when a [Startup] section exists.
        config.AddConfig("Startup");
        config.AddConfig("Map").Set("MaptileRefresh", seconds);
        return config;
    }

    /// <summary>Passes every call to the real grid service and counts RegisterRegion calls.</summary>
    public class GridCounter : DispatchProxy
    {
        public IGridService Inner;
        public int Registrations;

        protected override object Invoke(MethodInfo method, object[] args)
        {
            if (method.Name == nameof(IGridService.RegisterRegion))
                Interlocked.Increment(ref Registrations);
            try
            {
                return method.Invoke(Inner, args);
            }
            catch (TargetInvocationException e)
            {
                throw e.InnerException ?? e;
            }
        }
    }

    private sealed class EtcdCounter : IEtcdModule
    {
        public int Stores;

        public bool Store(string k, string v) { Stores++; return true; }
        public bool Store(string k, string v, int ttl) { Stores++; return true; }
        public string Get(string k) => null;
        public void Watch(string k, Action<string> callback) { }
        public void Delete(string k) { }
    }

    private static GridCounter CountRegistrations(Scene scene)
    {
        GridCounter counter = DispatchProxy.Create<IGridService, GridCounter>() as GridCounter;
        counter.Inner = scene.GridService;
        typeof(Scene).GetField("m_GridService", Instance).SetValue(scene, (IGridService)(object)counter);
        return counter;
    }

    [Fact]
    public void Close_StopsTheWatchdogTheMapRefreshAndTheRestartNotifyTimers()
    {
        SceneHelpers sh = new();
        TestScene scene = sh.SetupScene("closeTimers", UUID.Random(), 4710, 4710, MapRefreshConfig(60));

        Assert.True(TimerOf(scene, "m_timerWatchdog").Enabled, "the watchdog runs while the scene is open");
        Assert.True(TimerOf(scene, "m_mapGenerationTimer").Enabled, "the map refresh runs while the scene is open");

        scene.Close();

        Assert.False(TimerOf(scene, "m_timerWatchdog").Enabled);
        Assert.False(TimerOf(scene, "m_mapGenerationTimer").Enabled);
        Assert.False(TimerOf(scene, "m_restartWaitTimer").Enabled);
    }

    [Fact]
    public void ClosedScene_DoesNotRegisterTheRegionWhenTheMapRefreshElapses()
    {
        SceneHelpers sh = new();
        TestScene scene = sh.SetupScene("closeMapReg", UUID.Random(), 4711, 4710, MapRefreshConfig(1));
        GridCounter grid = CountRegistrations(scene);

        scene.Close();
        int afterClose = grid.Registrations;

        // The refresh interval is one second: the real timer would have fired twice in this window.
        Thread.Sleep(2500);
        Assert.Equal(afterClose, grid.Registrations);

        // A handler that was already queued when the scene closed does nothing either.
        scene.RegenerateMaptileAndReregister(this, null);
        Assert.Equal(afterClose, grid.Registrations);
    }

    [Fact]
    public void ClosedScene_WatchdogHandlerDoesNothing()
    {
        SceneHelpers sh = new();
        TestScene scene = sh.SetupScene("closeWatchdog", UUID.Random(), 4712, 4710);
        EtcdCounter etcd = new();
        scene.RegisterModuleInterface<IEtcdModule>(etcd);
        FieldInfo lastHealth = typeof(Scene).GetField("m_lastHealth", Instance);

        // The probe works: on an open scene the handler reports a changed health value to the module.
        lastHealth.SetValue(scene, int.MinValue);
        scene.TimerWatchdog(this, null);
        Assert.True(etcd.Stores > 0, "the handler reports health on an open scene");

        scene.Close();
        etcd.Stores = 0;
        lastHealth.SetValue(scene, int.MinValue);

        scene.TimerWatchdog(this, null);
        Assert.Equal(0, etcd.Stores);
    }

    [Fact]
    public void ClosedScene_RestartNotifyHandlerDoesNothing()
    {
        SceneHelpers sh = new();
        TestScene scene = sh.SetupScene("closeNotify", UUID.Random(), 4713, 4710);
        List<RegionInfo> pending =
            (List<RegionInfo>)typeof(Scene).GetField("m_regionRestartNotifyList", Instance).GetValue(scene);

        scene.Close();
        pending.Add(new RegionInfo());

        scene.RestartNotifyWaitElapsed(this, null);

        Assert.Single(pending);
    }

    [Fact]
    public void ClosedScene_CanBeGarbageCollected()
    {
        WeakReference closed = CloseASceneAndForget();

        for (int i = 0; i < 10 && closed.IsAlive; i++)
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
        }

        Assert.False(closed.IsAlive, "something still references the closed scene");
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference CloseASceneAndForget()
    {
        SceneHelpers sh = new();
        TestScene scene = sh.SetupScene("closeGc", UUID.Random(), 4714, 4710, MapRefreshConfig(60));
        // The way the region server closes a scene: out of the scene manager, then Close().
        SceneManager.Instance.CloseScene(scene);
        return new WeakReference(scene);
    }
}
