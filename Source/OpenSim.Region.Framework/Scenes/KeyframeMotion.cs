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

using System.Timers;
using OpenMetaverse;
using OpenSim.Framework;
using OpenSim.Region.PhysicsModules.SharedBase;
using Microsoft.Extensions.Logging;
using Timer = System.Timers.Timer;

namespace OpenSim.Region.Framework.Scenes;

public class KeyframeTimer
{
    private static Dictionary<Scene, KeyframeTimer> m_timers =
            new Dictionary<Scene, KeyframeTimer>();

    private Timer m_timer;
    private Dictionary<KeyframeMotion, object> m_motions = new Dictionary<KeyframeMotion, object>();
    private object m_lockObject = new object();
    private object m_timerLock = new object();
    private const double m_tickDuration = 50.0;

    public double TickDuration
    {
        get { return m_tickDuration; }
    }

    public KeyframeTimer(Scene scene)
    {
        m_timer = new Timer();
        m_timer.Interval = TickDuration;
        m_timer.AutoReset = true;
        m_timer.Elapsed += OnTimer;
    }

    public void Start()
    {
        lock (m_timer)
        {
            if (!m_timer.Enabled)
                m_timer.Start();
        }
    }

    private void OnTimer(object sender, ElapsedEventArgs ea)
    {
        if (!Monitor.TryEnter(m_timerLock))
            return;

        try
        {
            List<KeyframeMotion> motions;

            lock (m_lockObject)
            {
                motions = new List<KeyframeMotion>(m_motions.Keys);
            }

            foreach (KeyframeMotion m in motions)
            {
                try
                {
                    m.OnTimer(TickDuration);
                }
                catch (Exception)
                {
                    // Don't stop processing
                }
            }
        }
        catch (Exception)
        {
            // Keep running no matter what
        }
        finally
        {
            Monitor.Exit(m_timerLock);
        }
    }

    /// <summary>Whether any keyframed motion in the scene is running now.</summary>
    internal static bool HasMovingMotion(Scene scene)
    {
        KeyframeTimer timer;

        lock (m_timers)
        {
            if (!m_timers.TryGetValue(scene, out timer))
                return false;
        }

        lock (timer.m_lockObject)
        {
            foreach (KeyframeMotion motion in timer.m_motions.Keys)
            {
                if (motion.IsMoving)
                    return true;
            }
        }

        return false;
    }

    public static void Add(KeyframeMotion motion)
    {
        KeyframeTimer timer;

        if (motion.Scene == null)
            return;

        lock (m_timers)
        {
            if (!m_timers.TryGetValue(motion.Scene, out timer))
            {
                timer = new KeyframeTimer(motion.Scene);
                m_timers[motion.Scene] = timer;

                if (!SceneManager.Instance.AllRegionsReady)
                {
                    // Start the timers only once all the regions are ready. This is required
                    // when using megaregions, because the megaregion is correctly configured
                    // only after all the regions have been loaded. (If we don't do this then
                    // when the prim moves it might think that it crossed into a region.)
                    SceneManager.Instance.OnRegionsReadyStatusChange += delegate(SceneManager sm)
                    {
                        if (sm.AllRegionsReady)
                            timer.Start();
                    };
                }

                // Check again, in case the regions were started while we were adding the event handler
                if (SceneManager.Instance.AllRegionsReady)
                {
                    timer.Start();
                }
            }
        }

        lock (timer.m_lockObject)
        {
            timer.m_motions[motion] = null;
        }
    }

    public static void Remove(KeyframeMotion motion)
    {
        KeyframeTimer timer;

        if (motion.Scene == null)
            return;

        lock (m_timers)
        {
            if (!m_timers.TryGetValue(motion.Scene, out timer))
            {
                return;
            }
        }

        lock (timer.m_lockObject)
        {
            timer.m_motions.Remove(motion);
        }
    }
}

[Serializable]
public class KeyframeMotion
{
    //private static readonly ILogger m_log = LoggerProvider.CreateLogger(MethodBase.GetCurrentMethod().DeclaringType);

    public enum PlayMode : int
    {
        Forward = 0,
        Reverse = 1,
        Loop = 2,
        PingPong = 3
    };

    [Flags]
    public enum DataFormat : int
    {
        Translation = 2,
        Rotation = 1
    }

    [Serializable]
    public struct Keyframe
    {
        public Vector3? Position;
        public Quaternion? Rotation;
        public Quaternion StartRotation;
        public int TimeMS;
        public int TimeTotal;
        public Vector3 AngularVelocity;
        public Vector3 StartPosition;
    };

    private Vector3 m_serializedPosition;
    private Vector3 m_basePosition;
    private Quaternion m_baseRotation;

    private Keyframe m_currentFrame;

    private List<Keyframe> m_frames = new List<Keyframe>();

    private Keyframe[] m_keyframes;

    // skip timer events.
    //timer.stop doesn't assure there aren't event threads still being fired
    [NonSerialized()]
    private bool m_timerStopped;

    [NonSerialized()]
    private bool m_isCrossing;

    [NonSerialized()]
    private bool m_waitingCrossing;

    // retry position for cross fail
    [NonSerialized()]
    private Vector3 m_nextPosition;

    [NonSerialized()]
    private SceneObjectGroup m_group;

    private PlayMode m_mode = PlayMode.Forward;
    private DataFormat m_data = DataFormat.Translation | DataFormat.Rotation;

    private bool m_running = false;

    // set while the object waits for the avatars that crossed with it: the motion is set up but not started
    [NonSerialized()]
    private bool m_holdStart;

    [NonSerialized()]
    private bool m_selected = false;

    private int m_iterations = 0;

    private int m_skipLoops = 0;

    [NonSerialized()]
    private Scene m_scene;

    public Scene Scene
    {
        get { return m_scene; }
    }

    public DataFormat Data
    {
        get { return m_data; }
    }

    public bool Selected
    {
        set
        {
            if (m_group != null)
            {
                if (!value)
                {
                    // Once we're let go, recompute positions
                    if (m_selected)
                        UpdateSceneObject(m_group);
                }
                else
                {
                    // Save selection position in case we get moved
                    if (!m_selected)
                    {
                        StopTimer();
                        m_serializedPosition = m_group.AbsolutePosition;
                    }
                }
            }
            m_isCrossing = false;
            m_waitingCrossing = false;
            m_selected = value;
            UpdatePhysicsHint();
        }
    }

    internal bool IsMoving => m_running && !m_timerStopped && !m_selected;

    private void StartTimer()
    {
        lock (m_frames)
        {
            KeyframeTimer.Add(this);
            m_lasttickMS = Util.GetTimeStampMS();
            m_timerStopped = false;
        }
    }

    private void StopTimer()
    {
        lock (m_frames)
            m_timerStopped = true;
    }

    public static KeyframeMotion FromData(SceneObjectGroup grp, Byte[] data)
    {
        KeyframeMotion newMotion = null;

        try
        {
            // ONLY the explicit KFM1 format is accepted. Legacy BinaryFormatter
            // blobs (and any malformed / short / oversized input) are refused by
            // returning null - callers treat that as "no keyframe motion", which
            // is the intended graceful degradation. We never BinaryFormatter-
            // deserialize this (possibly foreign) byte[].
            if (data == null || data.Length < 8 || data.Length > KFM_MAX_BYTES)
                return null;

            using (MemoryStream ms = new MemoryStream(data, false))
            using (BinaryReader br = new BinaryReader(ms))
            {
                if (br.ReadByte() != (byte)'K' || br.ReadByte() != (byte)'F' ||
                    br.ReadByte() != (byte)'M' || br.ReadByte() != (byte)'1')
                    return null;
                if (br.ReadUInt32() != KFM_VERSION)
                    return null;

                newMotion = new KeyframeMotion();

                newMotion.m_serializedPosition = ReadVector3(br);
                newMotion.m_basePosition = ReadVector3(br);
                newMotion.m_baseRotation = ReadQuaternion(br);
                newMotion.m_currentFrame = ReadKeyframe(br);

                int frameCount = br.ReadInt32();
                if (frameCount < 0 || frameCount > KFM_MAX_FRAMES)
                    return null;
                List<Keyframe> frames = new List<Keyframe>(frameCount);
                for (int i = 0; i < frameCount; i++)
                    frames.Add(ReadKeyframe(br));
                newMotion.m_frames = frames;

                int kfCount = br.ReadInt32();
                if (kfCount < -1 || kfCount > KFM_MAX_FRAMES)
                    return null;
                if (kfCount < 0)
                    newMotion.m_keyframes = null;
                else
                {
                    Keyframe[] kfs = new Keyframe[kfCount];
                    for (int i = 0; i < kfCount; i++)
                        kfs[i] = ReadKeyframe(br);
                    newMotion.m_keyframes = kfs;
                }

                newMotion.m_mode = (PlayMode)br.ReadInt32();
                newMotion.m_data = (DataFormat)br.ReadInt32();
                newMotion.m_running = br.ReadBoolean();
                newMotion.m_iterations = br.ReadInt32();
                newMotion.m_skipLoops = br.ReadInt32();
            }

            newMotion.m_group = grp;

            if (grp != null)
            {
                newMotion.m_scene = grp.Scene;
                if (grp.IsSelected)
                    newMotion.m_selected = true;
            }

//                newMotion.m_timerStopped = false;
//                newMotion.m_running = true;
            newMotion.m_isCrossing = false;
            newMotion.m_waitingCrossing = false;
        }
        catch
        {
            newMotion = null;
        }

        return newMotion;
    }

    public void UpdateSceneObject(SceneObjectGroup grp)
    {
        m_isCrossing = false;
        m_waitingCrossing = false;
        StopTimer();

        if (grp == null)
            return;

        m_group = grp;
        m_scene = grp.Scene;


        lock (m_frames)
        {
            Vector3 grppos = grp.AbsolutePosition;
            Vector3 offset = grppos - m_serializedPosition;
            // avoid doing it more than once
            // current this will happen draging a prim to other region
            m_serializedPosition = grppos;

            m_basePosition += offset;
            m_currentFrame.Position += offset;

            m_nextPosition += offset;

            for (int i = 0; i < m_frames.Count; i++)
            {
                Keyframe k = m_frames[i];
                k.Position += offset;
                m_frames[i] = k;
            }
        }

        if (m_running)
            Start();
    }

    // ---- KFM1 safe serialization format ----
    // Explicit length-prefixed binary, replaces the old BinaryFormatter blob.
    // Magic 'K''F''M''1' + uint version, then the serializable fields written
    // by hand. No type names in the stream; nothing arbitrary is instantiated.
    private const uint KFM_VERSION = 1;
    private const int  KFM_MAX_FRAMES = 1 << 20;          // sanity bound on counts
    private const int  KFM_MAX_BYTES  = 16 * 1024 * 1024; // sanity bound on blob size

    // Parameterless ctor used only by FromData() to build an instance we then
    // populate field-by-field from a KFM1 blob.
    private KeyframeMotion()
    {
        m_timerStopped = true;
        m_isCrossing = false;
        m_waitingCrossing = false;
    }

    public KeyframeMotion(SceneObjectGroup grp, PlayMode mode, DataFormat data)
    {
        m_mode = mode;
        m_data = data;

        m_group = grp;
        if (grp != null)
        {
            m_basePosition = grp.AbsolutePosition;
            m_baseRotation = grp.GroupRotation;
            m_scene = grp.Scene;
        }

        m_timerStopped = true;
        m_isCrossing = false;
        m_waitingCrossing = false;
    }

    public void SetKeyframes(Keyframe[] frames)
    {
        m_keyframes = frames;
    }

    public KeyframeMotion Copy(SceneObjectGroup newgrp)
    {
        StopTimer();

        KeyframeMotion newmotion = new KeyframeMotion(null, m_mode, m_data);

        newmotion.m_group = newgrp;
        newmotion.m_scene = newgrp.Scene;

        if (m_keyframes != null)
        {
            newmotion.m_keyframes = new Keyframe[m_keyframes.Length];
            m_keyframes.CopyTo(newmotion.m_keyframes, 0);
        }

        lock (m_frames)
        {
            newmotion.m_frames = new List<Keyframe>(m_frames);

            newmotion.m_basePosition = m_basePosition;
            newmotion.m_baseRotation = m_baseRotation;

            if (m_selected)
                newmotion.m_serializedPosition = m_serializedPosition;
            else
            {
                if (m_group != null)
                    newmotion.m_serializedPosition = m_group.AbsolutePosition;
                else
                    newmotion.m_serializedPosition = m_serializedPosition;
            }

            newmotion.m_currentFrame = m_currentFrame;

            newmotion.m_iterations = m_iterations;
            newmotion.m_running = m_running;
        }

        if (m_running && !m_waitingCrossing)
            StartTimer();

        return newmotion;
    }

    public void Delete()
    {
        m_running = false;
        StopTimer();
        m_isCrossing = false;
        m_waitingCrossing = false;
        m_frames.Clear();
        m_keyframes = null;
        UpdatePhysicsHint();
    }

    /// <summary>
    /// Tells the root prim's physics actor whether this motion is moving it now (PhysicsActor.MovedByKeyframedMotion):
    /// running, and not held still by a selection. Also called when the actor is made, which can be after the start.
    /// </summary>
    public void UpdatePhysicsHint()
    {
        PhysicsActor pa = m_group?.RootPart?.PhysActor;
        if (pa is not null)
            pa.MovedByKeyframedMotion = m_running && !m_selected;
    }

    public void Start()
    {
        m_isCrossing = false;
        m_waitingCrossing = false;
        if (m_keyframes != null && m_group != null && m_keyframes.Length > 0)
        {
            if (m_holdStart)
            {
                StopTimer();
                m_running = true;
                return;
            }

            StartTimer();
            m_running = true;
            UpdatePhysicsHint();
            m_group.Scene.WakeFromIdle("keyframed motion");
            m_group.Scene.EventManager.TriggerMovingStartEvent(m_group.RootPart.LocalId);
        }
        else
        {
            StopTimer();
            m_running = false;
            UpdatePhysicsHint();
        }
    }

    /// <summary>
    /// Until <see cref="ReleaseHold"/>, <see cref="Start"/> sets the motion up without running it: used for an object
    /// that arrived with avatars, which must be on it before it moves.
    /// </summary>
    public void HoldStart()
    {
        m_holdStart = true;
    }

    public void ReleaseHold()
    {
        if (!m_holdStart)
            return;

        m_holdStart = false;
        if (m_running)
            Start();
    }

    public void Stop()
    {
        StopTimer();
        bool running = m_running;
        m_running = false;
        m_isCrossing = false;
        m_waitingCrossing = false;

        m_basePosition = m_group.AbsolutePosition;
        m_baseRotation = m_group.GroupRotation;

        UpdatePhysicsHint();
        m_group.RootPart.Velocity = Vector3.Zero;
        m_group.RootPart.AngularVelocity = Vector3.Zero;
//            m_group.SendGroupRootTerseUpdate();
        m_group.RootPart.ScheduleTerseUpdate();
        m_frames.Clear();
        if(running)
            m_group.Scene.EventManager.TriggerMovingEndEvent(m_group.RootPart.LocalId);
    }

    public void Pause()
    {
        StopTimer();
        bool running = m_running;
        m_running = false;

        UpdatePhysicsHint();
        m_group.RootPart.Velocity = Vector3.Zero;
        m_group.RootPart.AngularVelocity = Vector3.Zero;
//            m_skippedUpdates = 1000;
//            m_group.SendGroupRootTerseUpdate();
        m_group.RootPart.ScheduleTerseUpdate();
        if(running)
            m_group.Scene.EventManager.TriggerMovingEndEvent(m_group.RootPart.LocalId);
    }

    public void Suspend()
    {
        lock (m_frames)
        {
            if (m_timerStopped)
                return;
            m_timerStopped = true;
        }
    }

    public void Resume()
    {
        lock (m_frames)
        {
            if (!m_timerStopped)
                return;
            if (m_running && !m_waitingCrossing)
                StartTimer();
//                m_skippedUpdates = 1000;
        }
    }

    private void GetNextList()
    {
        m_frames.Clear();
        Vector3 pos = m_basePosition;
        Quaternion rot = m_baseRotation;

        if (m_mode == PlayMode.Loop || m_mode == PlayMode.PingPong || m_iterations == 0)
        {
            int direction = 1;
            if (m_mode == PlayMode.Reverse || ((m_mode == PlayMode.PingPong) && ((m_iterations & 1) != 0)))
                direction = -1;

            int start = 0;
            int end = m_keyframes.Length;

            if (direction < 0)
            {
                start = m_keyframes.Length - 1;
                end = -1;
            }

            for (int i = start; i != end ; i += direction)
            {
                Keyframe k = m_keyframes[i];

                k.StartPosition = pos;
                if (k.Position.HasValue)
                {
                    k.Position = (k.Position * direction);
//                        k.Velocity = (Vector3)k.Position / (k.TimeMS / 1000.0f);
                    k.Position += pos;
                }
                else
                {
                    k.Position = pos;
//                        k.Velocity = Vector3.Zero;
                }

                k.StartRotation = rot;
                if (k.Rotation.HasValue)
                {
                    Quaternion rotation = k.Rotation.Value;
                    if (direction == -1)
                        k.Rotation = Quaternion.Conjugate(in rotation);
                    k.Rotation = rot * k.Rotation;
                }
                else
                {
                    k.Rotation = rot;
                }

/* ang vel not in use for now

                float angle = 0;

                float aa = k.StartRotation.X * k.StartRotation.X + k.StartRotation.Y * k.StartRotation.Y + k.StartRotation.Z * k.StartRotation.Z + k.StartRotation.W * k.StartRotation.W;
                float bb = ((Quaternion)k.Rotation).X * ((Quaternion)k.Rotation).X + ((Quaternion)k.Rotation).Y * ((Quaternion)k.Rotation).Y + ((Quaternion)k.Rotation).Z * ((Quaternion)k.Rotation).Z + ((Quaternion)k.Rotation).W * ((Quaternion)k.Rotation).W;
                float aa_bb = aa * bb;

                if (aa_bb == 0)
                {
                    angle = 0;
                }
                else
                {
                    float ab = k.StartRotation.X * ((Quaternion)k.Rotation).X +
                               k.StartRotation.Y * ((Quaternion)k.Rotation).Y +
                               k.StartRotation.Z * ((Quaternion)k.Rotation).Z +
                               k.StartRotation.W * ((Quaternion)k.Rotation).W;
                    float q = (ab * ab) / aa_bb;

                    if (q > 1.0f)
                    {
                        angle = 0;
                    }
                    else
                    {
                        angle = (float)Math.Acos(2 * q - 1);
                    }
                }

                k.AngularVelocity = (new Vector3(0, 0, 1) * (Quaternion)k.Rotation) * (angle / (k.TimeMS / 1000));
*/
                k.TimeTotal = k.TimeMS;

                m_frames.Add(k);

                pos = (Vector3)k.Position;
                rot = (Quaternion)k.Rotation;

            }

            m_basePosition = pos;
            m_baseRotation = rot;

            m_iterations++;
        }
    }

    public void OnTimer(double tickDuration)
    {
        if (!Monitor.TryEnter(m_frames))
            return;
        if (m_timerStopped)
            KeyframeTimer.Remove(this);
        else
            DoOnTimer(tickDuration);
        Monitor.Exit(m_frames);
    }

    private void Done()
    {
        KeyframeTimer.Remove(this);
        m_timerStopped = true;
        m_running = false;
        m_isCrossing = false;
        m_waitingCrossing = false;

        m_basePosition = m_group.AbsolutePosition;
        m_baseRotation = m_group.GroupRotation;

        UpdatePhysicsHint();
        m_group.RootPart.Velocity = Vector3.Zero;
        m_group.RootPart.AngularVelocity = Vector3.Zero;
//            m_group.SendGroupRootTerseUpdate();
        m_group.RootPart.ScheduleTerseUpdate();
        m_frames.Clear();
    }

//        [NonSerialized()] Vector3 m_lastPosUpdate;
//        [NonSerialized()] Quaternion m_lastRotationUpdate;
    [NonSerialized()] Vector3 m_currentVel;
//        [NonSerialized()] int m_skippedUpdates;
    [NonSerialized()] double m_lasttickMS;

    private void DoOnTimer(double tickDuration)
    {
        if (m_skipLoops > 0)
        {
            m_skipLoops--;
            return;
        }

        if (m_group == null)
            return;

//            bool update = false;

        if (m_selected)
        {
            if (m_group.RootPart.Velocity != Vector3.Zero)
            {
                m_group.RootPart.Velocity = Vector3.Zero;
//                    m_skippedUpdates = 1000;
//                    m_group.SendGroupRootTerseUpdate();
                m_group.RootPart.ScheduleTerseUpdate();
            }
            return;
        }

        if (m_isCrossing)
        {
            // if crossing and timer running then cross failed
            // wait some time then
            // retry to set the position that evtually caused the outbound
            // if still outside region this will call startCrossing below
            m_isCrossing = false;
//                m_skippedUpdates = 1000;
            m_group.AbsolutePosition = m_nextPosition;

            if (!m_isCrossing)
            {
                StopTimer();
                StartTimer();
            }
            return;
        }

        double nowMS = Util.GetTimeStampMS();

        if (m_frames.Count == 0)
        {
            lock (m_frames)
            {
                GetNextList();

                if (m_frames.Count == 0)
                {
                    Done();
                    m_group.Scene.EventManager.TriggerMovingEndEvent(m_group.RootPart.LocalId);
                    return;
                }

                m_currentFrame = m_frames[0];
            }
            m_nextPosition = m_group.AbsolutePosition;
            m_currentVel = (Vector3)m_currentFrame.Position - m_nextPosition;
            m_currentVel /= (m_currentFrame.TimeMS * 0.001f);

            m_currentFrame.TimeMS += (int)tickDuration;
            m_lasttickMS = nowMS - 50f;
//                update = true;
        }

        int elapsed = (int)(nowMS - m_lasttickMS);
        if( elapsed > 3 * tickDuration)
            elapsed = (int)tickDuration;

        m_currentFrame.TimeMS -= elapsed;
        m_lasttickMS = nowMS;

        // Do the frame processing
        double remainingSteps = (double)m_currentFrame.TimeMS / tickDuration;

        if (remainingSteps <= 1.0)
        {
            m_group.RootPart.Velocity = Vector3.Zero;
            m_group.RootPart.AngularVelocity = Vector3.Zero;

            m_nextPosition = (Vector3)m_currentFrame.Position;
            m_group.AbsolutePosition = m_nextPosition;

            m_group.RootPart.RotationOffset = (Quaternion)m_currentFrame.Rotation;

            lock (m_frames)
            {
                m_frames.RemoveAt(0);
                if (m_frames.Count > 0)
                {
                    m_currentFrame = m_frames[0];
                    m_currentVel = (Vector3)m_currentFrame.Position - m_nextPosition;
                    m_currentVel /= (m_currentFrame.TimeMS * 0.001f);
                    m_group.RootPart.Velocity = m_currentVel;
                    m_currentFrame.TimeMS += (int)tickDuration;
                }
                else
                    m_group.RootPart.Velocity = Vector3.Zero;
            }
//                update = true;
        }
        else
        {
//                bool lastSteps = remainingSteps < 4;
    
            Vector3 currentPosition = m_group.AbsolutePosition;
            Vector3 motionThisFrame = (Vector3)m_currentFrame.Position - currentPosition;
            motionThisFrame /= (float)remainingSteps;

            m_nextPosition = currentPosition + motionThisFrame;

            Quaternion currentRotation = m_group.GroupRotation;
            if ((Quaternion)m_currentFrame.Rotation != currentRotation)
            {
                float completed = ((float)m_currentFrame.TimeTotal - (float)m_currentFrame.TimeMS) / (float)m_currentFrame.TimeTotal;
                Quaternion step = Quaternion.Slerp(m_currentFrame.StartRotation, (Quaternion)m_currentFrame.Rotation, completed);
                step.Normalize();
                m_group.RootPart.RotationOffset = step;
/*
                if (Math.Abs(step.X - m_lastRotationUpdate.X) > 0.001f
                    || Math.Abs(step.Y - m_lastRotationUpdate.Y) > 0.001f
                    || Math.Abs(step.Z - m_lastRotationUpdate.Z) > 0.001f)
                    update = true;
*/
            }

            m_group.AbsolutePosition = m_nextPosition;
//                if(lastSteps)
//                    m_group.RootPart.Velocity = Vector3.Zero;
//                else
                m_group.RootPart.Velocity = m_currentVel;
/*
            if(!update && (
//                    lastSteps ||
                m_skippedUpdates * tickDuration > 0.5 ||
                Math.Abs(m_nextPosition.X - currentPosition.X) > 5f ||
                Math.Abs(m_nextPosition.Y - currentPosition.Y) > 5f ||
                Math.Abs(m_nextPosition.Z - currentPosition.Z) > 5f
                ))
            {
                update = true;
            }
            else
                m_skippedUpdates++;
*/
        }
//            if(update)
//            {
//                m_lastPosUpdate = m_nextPosition;
//                m_lastRotationUpdate = m_group.GroupRotation; 
//                m_skippedUpdates = 0;
//                m_group.SendGroupRootTerseUpdate();
            m_group.RootPart.ScheduleTerseUpdate();
//            }
    }

    public Byte[] Serialize()
    {
        bool timerWasStopped;
        lock (m_frames)
        {
            timerWasStopped = m_timerStopped;
        }
        StopTimer();

        SceneObjectGroup tmp = m_group;
        m_group = null;

        using (MemoryStream ms = new MemoryStream())
        {
            if (!m_selected && tmp != null)
                m_serializedPosition = tmp.AbsolutePosition;

            // Write the explicit KFM1 format (no BinaryFormatter). bw wraps ms;
            // we do not dispose bw so ms stays open for ToArray() below (ms is
            // disposed by its own using).
            BinaryWriter bw = new BinaryWriter(ms);
            bw.Write((byte)'K');
            bw.Write((byte)'F');
            bw.Write((byte)'M');
            bw.Write((byte)'1');
            bw.Write(KFM_VERSION);

            WriteVector3(bw, m_serializedPosition);
            WriteVector3(bw, m_basePosition);
            WriteQuaternion(bw, m_baseRotation);
            WriteKeyframe(bw, m_currentFrame);

            List<Keyframe> frames = m_frames;
            bw.Write(frames == null ? 0 : frames.Count);
            if (frames != null)
            {
                for (int i = 0; i < frames.Count; i++)
                    WriteKeyframe(bw, frames[i]);
            }

            if (m_keyframes == null)
                bw.Write(-1);
            else
            {
                bw.Write(m_keyframes.Length);
                for (int i = 0; i < m_keyframes.Length; i++)
                    WriteKeyframe(bw, m_keyframes[i]);
            }

            bw.Write((int)m_mode);
            bw.Write((int)m_data);
            bw.Write(m_running);
            bw.Write(m_iterations);
            bw.Write(m_skipLoops);
            bw.Flush();

            m_group = tmp;
            if (!timerWasStopped && m_running && !m_waitingCrossing)
                StartTimer();

            return ms.ToArray();
        }
    }

    // ---- KFM1 primitive (de)serialization helpers ----

    private static void WriteVector3(BinaryWriter bw, Vector3 v)
    {
        bw.Write(v.X);
        bw.Write(v.Y);
        bw.Write(v.Z);
    }

    private static Vector3 ReadVector3(BinaryReader br)
    {
        float x = br.ReadSingle();
        float y = br.ReadSingle();
        float z = br.ReadSingle();
        return new Vector3(x, y, z);
    }

    private static void WriteQuaternion(BinaryWriter bw, Quaternion q)
    {
        bw.Write(q.X);
        bw.Write(q.Y);
        bw.Write(q.Z);
        bw.Write(q.W);
    }

    private static Quaternion ReadQuaternion(BinaryReader br)
    {
        float x = br.ReadSingle();
        float y = br.ReadSingle();
        float z = br.ReadSingle();
        float w = br.ReadSingle();
        return new Quaternion(x, y, z, w);
    }

    private static void WriteKeyframe(BinaryWriter bw, Keyframe kf)
    {
        bw.Write(kf.Position.HasValue);
        if (kf.Position.HasValue)
            WriteVector3(bw, kf.Position.Value);

        bw.Write(kf.Rotation.HasValue);
        if (kf.Rotation.HasValue)
            WriteQuaternion(bw, kf.Rotation.Value);

        WriteQuaternion(bw, kf.StartRotation);
        bw.Write(kf.TimeMS);
        bw.Write(kf.TimeTotal);
        WriteVector3(bw, kf.AngularVelocity);
        WriteVector3(bw, kf.StartPosition);
    }

    private static Keyframe ReadKeyframe(BinaryReader br)
    {
        Keyframe kf = new Keyframe();
        if (br.ReadBoolean())
            kf.Position = ReadVector3(br);
        if (br.ReadBoolean())
            kf.Rotation = ReadQuaternion(br);
        kf.StartRotation = ReadQuaternion(br);
        kf.TimeMS = br.ReadInt32();
        kf.TimeTotal = br.ReadInt32();
        kf.AngularVelocity = ReadVector3(br);
        kf.StartPosition = ReadVector3(br);
        return kf;
    }

    public void StartCrossingCheck()
    {
        // timer will be restart by crossingFailure
        // or never since crossing worked and this
        // should be deleted
        StopTimer();

        m_isCrossing = true;
        m_waitingCrossing = true;

        // to remove / retune to smoth crossings
        if (m_group.RootPart.Velocity != Vector3.Zero)
        {
            m_group.RootPart.Velocity = Vector3.Zero;
//                m_skippedUpdates = 1000;
//                m_group.SendGroupRootTerseUpdate();
            m_group.RootPart.ScheduleTerseUpdate();
        }
    }

    public void CrossingFailure()
    {
        m_waitingCrossing = false;

        if (m_group != null)
        {
            m_group.RootPart.Velocity = Vector3.Zero;
//                m_skippedUpdates = 1000;
//                m_group.SendGroupRootTerseUpdate();
            m_group.RootPart.ScheduleTerseUpdate();

            if (m_running)
            {
                StopTimer();
                m_skipLoops = 1200; // 60 seconds
                StartTimer();
            }
        }
    }
}
