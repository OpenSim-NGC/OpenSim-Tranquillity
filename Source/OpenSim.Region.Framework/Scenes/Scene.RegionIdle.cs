/* Copyright (c) 2026 Legion Builds
 *
 * This Source Code Form is subject to the terms of the Mozilla Public
 * License, v. 2.0. If a copy of the MPL was not distributed with this
 * file, You can obtain one at https://mozilla.org/MPL/2.0/.
 */

using Microsoft.Extensions.Logging;
using Nini.Config;
using OpenSim.Region.PhysicsModules.SharedBase;

namespace OpenSim.Region.Framework.Scenes;

/// <summary>
/// [RegionIdle]: a region with no agents and nothing in motion runs its heartbeat slowly. Off by default.
/// </summary>
/// <remarks>
/// Only the heartbeat slows down. Physics is still stepped with the normal <see cref="FrameTime"/>, one step per
/// frame, and script engines, their timers and sensors, and keyframed motion run on their own threads. Work the
/// heartbeat does every N frames (backups, temporary object cleanup) counts <see cref="ScheduleFrame"/>, which
/// advances by the number of normal frames an idle frame stands for, so it keeps its schedule.
/// </remarks>
public partial class Scene
{
    // Below this the gap between frames would approach the 4 and 5 seconds after which the region reports itself
    // unhealthy and restarts a heartbeat it takes for stalled.
    private const float MinIdleFrameRate = 0.5f;

    // How often an awake region looks whether it can idle.
    private const long IdleCheckMS = 1000;

    // Speeds (squared) below this are a physical object at rest.
    private const float RestSpeedSquared = 1e-4f;

    private bool m_idleEnabled;
    private int m_idleAfterSeconds = 60;
    private float m_idleFrameRate = 1f;

    private readonly object m_idleLock = new();
    private readonly ManualResetEventSlim m_idleWake = new(false);
    private volatile bool m_idle;
    private long? m_quietSince;
    private long m_nextIdleCheck;

    private uint m_scheduleFrame;
    private uint m_scheduleStep = 1;

    /// <summary>The millisecond clock the quiet time is measured with.</summary>
    public Func<long> IdleClock { get; set; } = () => Environment.TickCount64;

    public bool IdleModeEnabled => m_idleEnabled;

    public bool IsIdle => m_idle;

    /// <summary>The frame number periodic heartbeat work is scheduled by.</summary>
    public uint ScheduleFrame => m_scheduleFrame;

    /// <summary>The time from the start of one heartbeat frame to the start of the next.</summary>
    public double HeartbeatIntervalMS => m_idle ? 1000.0 / m_idleFrameRate : FrameTime * 1000.0;

    private void ReadRegionIdleConfig()
    {
        IConfig config = m_config.Configs["RegionIdle"];
        if (config is null)
            return;

        m_idleEnabled = config.GetBoolean("Enabled", false);
        m_idleAfterSeconds = Math.Max(1, config.GetInt("IdleAfterSeconds", m_idleAfterSeconds));
        m_idleFrameRate = Math.Clamp(config.GetFloat("IdleFrameRate", m_idleFrameRate),
            MinIdleFrameRate, Math.Max(MinIdleFrameRate, 1f / FrameTime));
    }

    /// <summary>
    /// Something needs the region: it runs at full rate from now, and for at least the quiet time.
    /// </summary>
    public void WakeFromIdle(string reason)
    {
        if (!m_idleEnabled)
            return;

        lock (m_idleLock)
        {
            m_quietSince = IdleClock();

            if (!m_idle)
                return;

            m_idle = false;
            m_idleWake.Set();
        }

        m_log.LogInformation("[REGION IDLE]: {Region} woke: {Reason}", Name, reason);
    }

    /// <summary>Idle the region once it has had nothing to do for the quiet time; wake it if it has.</summary>
    public void EvaluateIdle()
    {
        if (!m_idleEnabled)
            return;

        string busy = IdleBlocker();
        if (busy is not null)
        {
            WakeFromIdle(busy);
            return;
        }

        lock (m_idleLock)
        {
            long now = IdleClock();
            m_quietSince ??= now;

            if (m_idle || now - m_quietSince.Value < m_idleAfterSeconds * 1000L)
                return;

            m_idleWake.Reset();
            m_idle = true;
        }

        m_log.LogInformation("[REGION IDLE]: {Region} is idle: {Rate} frames per second", Name, m_idleFrameRate);
    }

    /// <summary>What keeps the region from idling, or null.</summary>
    private string IdleBlocker()
    {
        if (m_sceneGraph.GetScenePresences().Count > 0)
            return "agent in the region";

        if (!m_loginArrivals.IsEmpty)
            return "login on its way";

        if (KeyframeTimer.HasMovingMotion(this))
            return "keyframed motion";

        bool moving = false;
        m_sceneGraph.ForEachSOG(group =>
        {
            if (!moving && group.RootPart?.PhysActor is PhysicsActor actor && actor.IsPhysical
                && (actor.Velocity.LengthSquared() > RestSpeedSquared
                    || actor.RotationalVelocity.LengthSquared() > RestSpeedSquared))
                moving = true;
        });

        return moving ? "physical object moving" : null;
    }

    private void CheckIdleFromHeartbeat()
    {
        // Not before the region has finished starting (frame 20 is when it enables logins).
        if (!m_idleEnabled || Frame <= 20)
            return;

        if (!m_idle)
        {
            long now = IdleClock();
            if (now < m_nextIdleCheck)
                return;
            m_nextIdleCheck = now + IdleCheckMS;
        }

        EvaluateIdle();
    }

    /// <summary>Whether work done every <paramref name="frames"/> frames falls in this heartbeat frame.</summary>
    private bool IsDue(int frames)
        => m_scheduleFrame / frames != (m_scheduleFrame - m_scheduleStep) / frames;
}
