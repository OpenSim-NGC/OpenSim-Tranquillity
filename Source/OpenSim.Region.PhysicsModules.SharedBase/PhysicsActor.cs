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

using System.Runtime.InteropServices;
using OpenSim.Framework;
using OpenMetaverse;

using Microsoft.Extensions.Logging;

namespace OpenSim.Region.PhysicsModules.SharedBase;

public delegate void PositionUpdate(Vector3 position);
public delegate void VelocityUpdate(Vector3 velocity);
public delegate void OrientationUpdate(Quaternion orientation);

public enum ActorTypes : int
{
    Unknown = 0,
    Agent = 1,
    Prim = 2,
    Ground = 3,
    Water = 4
}

public enum PIDHoverType
{
    Ground,
    GroundAndWater,
    Water,
    Absolute
}

public class CameraData
{
    public Quaternion CameraRotation;
    public Vector3 CameraAtAxis;
    public bool MouseLook;
}

[StructLayout(LayoutKind.Sequential, Pack = 16)]
public struct AABB2D
{
    public float minx;
    public float maxx;
    public float miny;
    public float maxy;
}

public struct ContactPoint
{
    public Vector3 Position;
    public Vector3 SurfaceNormal;
    public float PenetrationDepth;
    public float RelativeSpeed;
    public bool CharacterFeet;

    public ContactPoint(Vector3 position, Vector3 surfaceNormal, float penetrationDepth)
    {
        Position = position;
        SurfaceNormal = surfaceNormal;
        PenetrationDepth = penetrationDepth;
        RelativeSpeed = 0f; // for now let this one be set explicity
        CharacterFeet = true;  // keep other plugins work as before
    }

    public ContactPoint(Vector3 position, Vector3 surfaceNormal, float penetrationDepth, bool feet)
    {
        Position = position;
        SurfaceNormal = surfaceNormal;
        PenetrationDepth = penetrationDepth;
        RelativeSpeed = 0f; // for now let this one be set explicity
        CharacterFeet = feet;  // keep other plugins work as before
    }
}

public struct ContactData
{
    public float mu;
    public float bounce;
    public bool softcolide;

    public ContactData(float _mu, float _bounce, bool _softcolide)
    {
        mu = _mu;
        bounce = _bounce;
        softcolide = _softcolide;
    }
}
/// <summary>
/// Used to pass collision information to OnCollisionUpdate listeners.
/// </summary>
public class CollisionEventUpdate : EventArgs
{
    /// <summary>
    /// Number of collision events in this update.
    /// </summary>
    public int Count { get { return m_objCollisionList.Count; } }

    public bool CollisionsOnPreviousFrame { get; private set; }

    public Dictionary<uint, ContactPoint> m_objCollisionList;

    public CollisionEventUpdate(Dictionary<uint, ContactPoint> objCollisionList)
    {
        m_objCollisionList = objCollisionList;
    }

    public CollisionEventUpdate()
    {
        m_objCollisionList = new Dictionary<uint, ContactPoint>();
    }

    public void AddCollider(uint localID, ContactPoint contact)
    {
        ref ContactPoint curcp = ref CollectionsMarshal.GetValueRefOrAddDefault(m_objCollisionList, localID, out bool ex);
        if (ex)
        {
            if (curcp.PenetrationDepth < contact.PenetrationDepth)
            {
                if (Math.Abs(curcp.RelativeSpeed) > Math.Abs(contact.RelativeSpeed))
                    contact.RelativeSpeed = curcp.RelativeSpeed;
                curcp = contact;
            }
            else if (MathF.Abs(curcp.RelativeSpeed) < MathF.Abs(contact.RelativeSpeed))
            {
                curcp.RelativeSpeed = contact.RelativeSpeed;
            }
        }
        else
            curcp = contact;
    }

    /// <summary>
    /// Clear added collision events.
    /// </summary>
    public void Clear()
    {
        m_objCollisionList.Clear();
    }
}




public abstract class PhysicsActor
{
    //private static readonly ILogger m_log = LoggerProvider.CreateLogger(MethodBase.GetCurrentMethod().DeclaringType);

    public delegate void RequestTerseUpdate();
    public delegate void CollisionUpdate(EventArgs e);
    public delegate void OutOfBounds(Vector3 pos);
    public delegate void ComplexityError(string detail);
    public delegate CameraData GetCameraData();

    // disable warning: public events
#pragma warning disable 67
    public event PositionUpdate OnPositionUpdate;
    public event VelocityUpdate OnVelocityUpdate;
    public event OrientationUpdate OnOrientationUpdate;
    public event RequestTerseUpdate OnRequestTerseUpdate;
    public event GetCameraData OnPhysicsRequestingCameraData;

    /// <summary>
    /// Subscribers to this event must synchronously handle the dictionary of collisions received, since the event
    /// object is reused in subsequent physics frames.
    /// </summary>
    public event CollisionUpdate OnCollisionUpdate;

    public event OutOfBounds OnOutOfBounds;

    /// <summary>
    /// Raised by an engine that limits how complex a physical object may be, when the object this actor belongs to is
    /// over that limit. The argument is the part of the owner's message after "Object was too complex to be made
    /// physical: ", for example "(300 of 256 convex hulls)". The scene alerts the owner and makes the object
    /// non-physical. Only the root part's actor is listened to, as for <see cref="OnOutOfBounds"/>.
    /// </summary>
    public event ComplexityError OnComplexityError;
#pragma warning restore 67


    /// <summary>
    /// Set by the region for an avatar that an object carries across a border: the avatar may be outside the region's
    /// bounds (it stands behind the object's centre, which has just crossed in) and the engine must not pull it inside.
    /// Only avatar actors read it. Cleared as soon as the avatar is no longer carried.
    /// </summary>
    public bool AllowOutsideRegion { get; set; }

    public CameraData TryGetCameraData()
    {
        GetCameraData handler = OnPhysicsRequestingCameraData;
        return (handler == null) ? null : handler();
    }

    public static PhysicsActor Null
    {
        get { return new NullPhysicsActor(); }
    }

    public virtual bool Building { get; set; }

    /// <summary>
    /// True while keyframed motion (llSetKeyframedMotion) is moving this prim's object: set when the motion starts and
    /// cleared when it stops, is paused, ends, or the object is selected. The positions and rotations set on a
    /// non-physical prim in that time are the steps of the motion (about every 50 ms), not a script's or builder's
    /// jumps, so an engine may carry what stands on the object along with it. Engines that do not need to tell the
    /// two apart ignore it.
    /// </summary>
    public virtual bool MovedByKeyframedMotion { get => false; set { } }

    public virtual void getContactData(ref ContactData cdata)
    {
        cdata.mu = 0;
        cdata.bounce = 0;
    }


    public abstract bool Stopped { get; }

    public abstract Vector3 Size { get; set; }

    public virtual void setAvatarSize(Vector3 size, float feetOffset)
    {
        Size = size;
    }

    public virtual bool Phantom { get; set; }

    public virtual bool IsVolumeDtc
    {
        get { return false; }
        set { return; }
    }

    public virtual byte PhysicsShapeType { get; set; }

    public abstract PrimitiveBaseShape Shape { set; }

    public uint m_baseLocalID;
    public virtual uint LocalID
    {
        set { m_baseLocalID = value; }
        get { return m_baseLocalID; }
    }

    public abstract bool Grabbed { set; }

    public abstract bool Selected { set; }

    /// <summary>
    /// Name of this actor.
    /// </summary>
    /// <remarks>
    /// XXX: Bizarrely, this cannot be "Terrain" or "Water" right now unless it really is simulating terrain or
    /// water.  This is not a problem due to the formatting of names given by prims and avatars.
    /// </remarks>
    public string Name { get; set; }

    /// <summary>
    /// This is being used by ODE joint code.
    /// </summary>
    public string SOPName;

    public virtual void CrossingStart() { }
    public abstract void CrossingFailure();

    /// <summary>
    /// Holds a physical object still where it is, keeping the velocity it has: gravity, its own motion and what touches
    /// it do not move it, and it still stops what runs into it. An object that crossed into the region together with
    /// avatars is held like this until they have arrived. No effect on an actor that is not physical.
    /// </summary>
    public virtual void HoldStill() { }

    /// <summary>Ends <see cref="HoldStill"/>: the object moves on from where it is with the velocity it was held with.</summary>
    public virtual void ReleaseHold() { }

    /// <summary>
    /// Ends <see cref="HoldStill"/> for an object that was held for <paramref name="heldSeconds"/>. An engine that keeps the
    /// object's travel across the wait moves it on by its velocity times that time (above the ground, and not into another
    /// body) before it lets go; the default only lets go, so the object resumes from where it was held.
    /// </summary>
    public virtual void ReleaseHold(float heldSeconds) { ReleaseHold(); }

    /// <summary>
    /// Whether an object that has just crossed into the region with avatars is kept from crossing out again for a short
    /// time (<c>RideOnLimits.RecrossWaitMs</c>), so that the avatars that are still arriving are not carried out again. The
    /// default is false: such an object may cross at once.
    /// </summary>
    public virtual bool WaitsBeforeCrossingBack => false;

    /// <summary>
    /// Tells an actor whose <see cref="WaitsBeforeCrossingBack"/> is true that its wait before crossing out again has
    /// begun (<paramref name="keep"/> true) or is over (false). While it runs, an engine that takes a body out of the
    /// simulation at the region's border keeps this one inside instead: it is stopped at the border and the avatars
    /// standing on it are moved back with it, so that they stay on it. Halcyon does the same, leaving the object
    /// in its scene and setting it back inside the region (PhysxPrim.CrossingFailure). The default does nothing.
    /// </summary>
    public virtual void KeepInsideBorder(bool keep) { }

    /// <summary>
    /// Tells the actor of an object that has just crossed into the region that the position and velocity it was given
    /// were taken <paramref name="sampleAgeSeconds"/> ago, by the region it came from. An engine whose next step would
    /// move the object as if it had been in the region for the whole step can use this to move it only as far as the time
    /// that has really passed. <paramref name="cutAdded"/> is how far the sending engine had cut back the position the
    /// object was sent with, as the region decided to apply it; zero when there is none. A physical object is placed at
    /// the sent position, and an engine that can sweep the object's shape adds the cut when nothing is in that way. The
    /// default does nothing: the object moves as before, from where it was placed.
    /// </summary>
    public virtual void CrossedIn(float sampleAgeSeconds, Vector3 cutAdded = default) { }

    /// <summary>
    /// For an object waiting past the region's edge to be crossed: how far the engine cut the position it reports back
    /// from where its last step took the object (that place is <see cref="Position"/> plus this). The default, and the
    /// value once the object no longer waits there, is zero.
    /// </summary>
    public virtual Vector3 CrossingCutOffset => Vector3.Zero;

    public abstract void link(PhysicsActor obj);

    public abstract void delink();

    public abstract void LockAngularMotion(byte axislocks);

    public virtual void RequestPhysicsterseUpdate()
    {
        OnRequestTerseUpdate?.Invoke();
    }

    public virtual void RaiseOutOfBounds(Vector3 pos)
    {
        OnOutOfBounds?.Invoke(pos);
    }

    public virtual void RaiseComplexityError(string detail)
    {
        OnComplexityError?.Invoke(detail);
    }

    /// <summary>
    /// Whether the engine lets a physical vehicle (an object with a vehicle type set) be dragged with the mouse. When it
    /// does, it runs the object's grab target in place of the vehicle's own controller while the drag lasts (see
    /// <see cref="Grabbed"/>). The default is false, so core refuses the drag, as it does for an engine that never reads a
    /// vehicle's targets.
    /// </summary>
    public virtual bool AllowsVehicleGrab => false;

    /// <summary>
    /// Whether setting a vehicle type from a script also stops the object's rotation look-at (llRotLookAt) and move-to
    /// target (llMoveToTarget), as InWorldz did. The default is false: a type change leaves them as they are.
    /// </summary>
    public virtual bool VehicleTypeStopsTargets => false;

    public virtual void SendCollisionUpdate(EventArgs e)
    {
        OnCollisionUpdate?.Invoke(e);
    }

    public virtual void SetMaterial (int material) { }
    public virtual float Density { get; set; }
    public virtual float GravModifier { get; set; }
    public virtual float Friction { get; set; }
    public virtual float Restitution { get; set; }

    /// <summary>
    /// Position of this actor.
    /// </summary>
    /// <remarks>
    /// Setting this directly moves the actor to a given position.
    /// Getting this retrieves the position calculated by physics scene updates, using factors such as velocity and
    /// collisions.
    /// </remarks>
    public abstract Vector3 Position { get; set; }

    public abstract float Mass { get; }
    public abstract Vector3 Force { get; set; }

    public abstract int VehicleType { get; set; }
    public abstract void VehicleFloatParam(int param, float value);
    public abstract void VehicleVectorParam(int param, Vector3 value);
    public abstract void VehicleRotationParam(int param, Quaternion rotation);
    public abstract void VehicleFlags(int param, bool remove);

    // Called by core when it starts to cross a vehicle into another region, before the object is saved for the neighbour: an
    // engine that keeps the vehicle's motors running writes their running state into the record, so that SetVehicle on the
    // other side can take them up. The default writes nothing, and the motors start off there, as they do for a vehicle
    // rezzed from inventory.
    public virtual void CaptureVehicleRunningState(ref VehicleData vd)
    {
    }

    // Whether this engine wants the move-to target, the hover and the look-at of a physical object to go on in the next region
    // when core crosses the object. Core writes them into the saved object only for an actor that answers true, and hands
    // them back through the usual setters once the neighbour has made the object's actor. The default is false: they stop at
    // the border, as they always did.
    public virtual bool CarriesTargetsAcrossCrossing => false;

    // This is an overridable version of SetVehicle() that works for all physics engines.
    // This is VERY inefficient. It behoves any physics engine to override this and
    //     implement a more efficient setting of all the vehicle parameters.
    public virtual void SetVehicle(object pvdata)
    {
        VehicleData vdata = (VehicleData)pvdata;
        // vehicleActor.ProcessSetVehicle((VehicleData)vdata);

        this.VehicleType = (int)vdata.m_type;
        this.VehicleFlags(-1, true);   // clears all flags, whether an engine removes the bits given or clears on -1
        this.VehicleFlags((int)vdata.m_flags, false);

        // Linear properties
        this.VehicleVectorParam((int)Vehicle.LINEAR_MOTOR_DIRECTION, vdata.m_linearMotorDirection);
        this.VehicleVectorParam((int)Vehicle.LINEAR_FRICTION_TIMESCALE, vdata.m_linearFrictionTimescale);
        this.VehicleFloatParam((int)Vehicle.LINEAR_MOTOR_DECAY_TIMESCALE, vdata.m_linearMotorDecayTimescale);
        this.VehicleFloatParam((int)Vehicle.LINEAR_MOTOR_TIMESCALE, vdata.m_linearMotorTimescale);
        this.VehicleVectorParam((int)Vehicle.LINEAR_MOTOR_OFFSET, vdata.m_linearMotorOffset);

        //Angular properties
        this.VehicleVectorParam((int)Vehicle.ANGULAR_MOTOR_DIRECTION, vdata.m_angularMotorDirection);
        this.VehicleFloatParam((int)Vehicle.ANGULAR_MOTOR_TIMESCALE, vdata.m_angularMotorTimescale);
        this.VehicleFloatParam((int)Vehicle.ANGULAR_MOTOR_DECAY_TIMESCALE, vdata.m_angularMotorDecayTimescale);
        this.VehicleVectorParam((int)Vehicle.ANGULAR_FRICTION_TIMESCALE, vdata.m_angularFrictionTimescale);

        //Deflection properties
        this.VehicleFloatParam((int)Vehicle.ANGULAR_DEFLECTION_EFFICIENCY, vdata.m_angularDeflectionEfficiency);
        this.VehicleFloatParam((int)Vehicle.ANGULAR_DEFLECTION_TIMESCALE, vdata.m_angularDeflectionTimescale);
        this.VehicleFloatParam((int)Vehicle.LINEAR_DEFLECTION_EFFICIENCY, vdata.m_linearDeflectionEfficiency);
        this.VehicleFloatParam((int)Vehicle.LINEAR_DEFLECTION_TIMESCALE, vdata.m_linearDeflectionTimescale);

        //Banking properties
        this.VehicleFloatParam((int)Vehicle.BANKING_EFFICIENCY, vdata.m_bankingEfficiency);
        this.VehicleFloatParam((int)Vehicle.BANKING_MIX, vdata.m_bankingMix);
        this.VehicleFloatParam((int)Vehicle.BANKING_TIMESCALE, vdata.m_bankingTimescale);

        //Hover and Buoyancy properties
        this.VehicleFloatParam((int)Vehicle.HOVER_HEIGHT, vdata.m_VhoverHeight);
        this.VehicleFloatParam((int)Vehicle.HOVER_EFFICIENCY, vdata.m_VhoverEfficiency);
        this.VehicleFloatParam((int)Vehicle.HOVER_TIMESCALE, vdata.m_VhoverTimescale);
        this.VehicleFloatParam((int)Vehicle.BUOYANCY, vdata.m_VehicleBuoyancy);

        //Attractor properties
        this.VehicleFloatParam((int)Vehicle.VERTICAL_ATTRACTION_EFFICIENCY, vdata.m_verticalAttractionEfficiency);
        this.VehicleFloatParam((int)Vehicle.VERTICAL_ATTRACTION_TIMESCALE, vdata.m_verticalAttractionTimescale);

        // InWorldz properties
        this.VehicleFloatParam((int)Vehicle.MOUSELOOK_AZIMUTH, vdata.m_mouselookAzimuth);
        this.VehicleFloatParam((int)Vehicle.MOUSELOOK_ALTITUDE, vdata.m_mouselookAltitude);
        this.VehicleFloatParam((int)Vehicle.BANKING_AZIMUTH, vdata.m_bankingAzimuth);
        this.VehicleFloatParam((int)Vehicle.DISABLE_MOTORS_ABOVE, vdata.m_disableMotorsAbove);
        this.VehicleFloatParam((int)Vehicle.DISABLE_MOTORS_AFTER, vdata.m_disableMotorsAfter);
        this.VehicleFloatParam((int)Vehicle.INVERTED_BANKING_MODIFIER, vdata.m_invertedBankingModifier);

        this.VehicleRotationParam((int)Vehicle.REFERENCE_FRAME, vdata.m_referenceFrame);
    }


    /// <summary>
    /// Allows the detection of collisions with inherently non-physical prims. see llVolumeDetect for more
    /// </summary>
    public abstract void SetVolumeDetect(int param);

    public abstract Vector3 GeometricCenter { get; }
    public abstract Vector3 CenterOfMass { get; }

    public virtual float PhysicsCost
    {
        get
        {
            return 0.1f;
        }
    }

    /// <summary>
    /// True when <see cref="PhysicsCost"/> is a count of collision shapes (the engine's own measure of how heavy the
    /// object is to simulate) and is reported as it is. Otherwise it is a per-part weight that the scene scales up
    /// by the part's size while the part is physical.
    /// </summary>
    public virtual bool PhysicsCostIsShapeCount => false;

    public virtual float StreamCost
    {
        get
        {
            return 1.0f;
        }
    }

    /// <summary>
    /// The desired velocity of this actor.
    /// </summary>
    /// <remarks>
    /// Setting this provides a target velocity for physics scene updates.
    /// Getting this returns the last set target. Fetch Velocity to get the current velocity.
    /// </remarks>
    protected Vector3 m_targetVelocity;
    public virtual Vector3 TargetVelocity
    {
        get { return m_targetVelocity; }
        set {
            m_targetVelocity = value;
            Velocity = m_targetVelocity;
        }
    }

    public abstract Vector3 Velocity { get; set; }
    public virtual Vector3 rootVelocity { get { return Vector3.Zero; } }

    public abstract Vector3 Torque { get; set; }
    public abstract float CollisionScore { get; set;}
    public abstract Vector3 Acceleration { get; set; }
    public abstract Quaternion Orientation { get; set; }
    public abstract int PhysicsActorType { get; set; }
    public abstract bool IsPhysical { get; set; }
    public abstract bool Flying { get; set; }
    public abstract bool SetAlwaysRun { get; set; }
    public abstract bool ThrottleUpdates { get; set; }
    public abstract bool IsColliding { get; set; }
    public abstract bool CollidingGround { get; set; }
    public abstract bool CollidingObj { get; set; }
    public virtual bool FloatOnWater { set { return; } }
    public abstract Vector3 RotationalVelocity { get; set; }
    public abstract bool Kinematic { get; set; }
    public abstract float Buoyancy { get; set; }

    // Used for MoveTo
    public abstract Vector3 PIDTarget { set; }
    public abstract bool PIDActive { get; set; }
    public abstract float PIDTau { set; }

    // Used for llSetHoverHeight and maybe vehicle height
    // Hover Height will override MoveTo target's Z
    public abstract bool PIDHoverActive {get; set;}
    public abstract float PIDHoverHeight { set;}
    public abstract PIDHoverType PIDHoverType { set;}
    public abstract float PIDHoverTau { set;}

    /// <summary>
    /// llGroundRepel: with a hover set, the hover only pushes the object up (it never pulls it down to its height). Set
    /// before PIDHoverActive, as the hover's other members are. An engine that does not tell a repel from a hover ignores it.
    /// </summary>
    public virtual bool PIDHoverRepel { set { return; } }

    // For RotLookAt
    public abstract Quaternion APIDTarget { set;}
    public abstract bool APIDActive { set;}
    public abstract float APIDStrength { set;}
    public abstract float APIDDamping { set;}

    public abstract void AddForce(Vector3 force, bool pushforce);

    /// <summary>
    /// A constant force on an avatar: what llSetForce in an attachment sets on its wearer ("Used on an attachment,
    /// it will apply the force to the avatar", SL wiki llSetForce). ScenePresence holds the value and calls this
    /// when a script sets it and again whenever the avatar gets a new physics actor.
    /// </summary>
    /// <remarks>
    /// An engine that supports it must:
    /// - treat <paramref name="force"/> as a force in newtons (kg m/s^2), the same scale as a prim's llSetForce, so
    ///   the avatar accelerates by force / mass;
    /// - when <paramref name="local"/> is false, read it in region axes; when true, in the avatar's own axes, turned
    ///   by the avatar's current orientation on every step (it turns with the avatar);
    /// - apply it on every simulation step, on top of walking, flying, gravity and pushes, until this is called
    ///   again; each call replaces the previous force, and a zero force ends it.
    /// Detaching the attachment, or removing or resetting its script, does not end it: only another call does
    /// (Halcyon SceneObjectGroup.SetForce stores it on the avatar's actor the same way).
    /// The default does nothing, so an engine that does not support it leaves the avatar as it was.
    /// </remarks>
    public virtual void SetConstantForce(Vector3 force, bool local) { }

    /// <summary>
    /// The constant force of llSetForce on a physical object. <paramref name="force"/> is in region axes: for a call with
    /// local = TRUE the script layer has already turned the vector by the calling prim's rotation at the moment of the call.
    /// <paramref name="local"/> says the script gave it in the object's own axes, so an engine that integrates forces more
    /// often than once per frame may keep the vector in the object's frame and turn it with the object on every step
    /// (JoltPrim does). A new call replaces the previous force, and a zero force ends it. The default sets <see cref="Force"/>,
    /// the region-axes vector, which is what every engine did before this call existed.
    /// </summary>
    public virtual void SetScriptForce(Vector3 force, bool local) { Force = force; }

    /// <summary>
    /// The constant torque of llSetTorque on a physical object, with the same contract as <see cref="SetScriptForce"/>:
    /// region axes, <paramref name="local"/> only says that the script gave it in the object's own axes. The default sets
    /// <see cref="Torque"/>.
    /// </summary>
    public virtual void SetScriptTorque(Vector3 torque, bool local) { Torque = torque; }

    /// <summary>
    /// Makes an avatar jump. The speed (m/s) is the one it leaves the surface with, whether it stands, walks or runs, so
    /// every engine jumps as high: speed * speed / (2 * gravity).
    /// </summary>
    public abstract void AvatarJump(float speed);
    public abstract void AddAngularForce(Vector3 force, bool pushforce);
    public abstract void SetMomentum(Vector3 momentum);

    /// <summary>
    /// The velocity of an avatar that has just crossed into the region. It gets here before the viewer's controls do: the
    /// first AgentUpdate a viewer sends on arrival carries no movement key, held or not (the Linden viewer and Firestorm
    /// clear the keys after each frame's update, then read the network, and send an update at once on
    /// AgentMovementComplete: llappviewer.cpp idle, llviewermessage.cpp process_agent_movement_complete). An engine that
    /// slows an avatar with no movement request can keep this velocity, while none has arrived, for
    /// <paramref name="holdSeconds"/> of time measured from this call; the region works that time out. A physics step
    /// that runs after the call may cover time from before it, so an engine measures the time from the call itself rather
    /// than adding up step lengths. The default is <see cref="SetMomentum"/>.
    /// </summary>
    public virtual void SetArrivalMomentum(Vector3 momentum, float holdSeconds) => SetMomentum(momentum);

    public abstract void SubscribeEvents(int ms);
    public abstract void UnSubscribeEvents();
    public abstract bool SubscribedEvents();

    public virtual void AddCollisionEvent(uint CollidedWith, ContactPoint contact) { }
    public virtual void AddVDTCCollisionEvent(uint CollidedWith, ContactPoint contact) { }

    public virtual PhysicsInertiaData GetInertiaData()
    {
        PhysicsInertiaData data = new()
        {
            TotalMass = Mass,
            CenterOfMass = CenterOfMass - Position,
            Inertia = Vector3.Zero,
            InertiaRotation = Vector4.Zero
        };
        return data;
    }

    public virtual void SetInertiaData(PhysicsInertiaData inertia)
    {
    }

    public virtual float SimulationSuspended { get; set; }

    // Warning in a parent part it returns itself, not null
    public virtual PhysicsActor ParentActor { get { return this; } }


    // Extendable interface for new, physics engine specific operations
    public virtual object Extension(string pFunct, params object[] pParams)
    {
        // A NOP of the physics engine does not implement this feature
        return null;
    }
}

public class NullPhysicsActor : PhysicsActor
{
    private ActorTypes m_actorType = ActorTypes.Unknown;

    public override bool Stopped
    {
        get{ return true; }
    }

    public override Vector3 Position
    {
        get { return Vector3.Zero; }
        set { return; }
    }

    public override bool SetAlwaysRun
    {
        get { return false; }
        set { return; }
    }

    public override uint LocalID
    {
        get { return 0; }
        set { return; }
    }

    public override bool Grabbed
    {
        set { return; }
    }

    public override bool Selected
    {
        set { return; }
    }

    public override float Buoyancy
    {
        get { return 0f; }
        set { return; }
    }

    public override bool CollidingGround
    {
        get { return false; }
        set { return; }
    }

    public override bool CollidingObj
    {
        get { return false; }
        set { return; }
    }

    public override Vector3 Size
    {
        get { return Vector3.Zero; }
        set { return; }
    }

    public override float Mass
    {
        get { return 0f; }
    }

    public override Vector3 Force
    {
        get { return Vector3.Zero; }
        set { return; }
    }

    public override int VehicleType
    {
        get { return 0; }
        set { return; }
    }

    public override void VehicleFloatParam(int param, float value) {}
    public override void VehicleVectorParam(int param, Vector3 value) { }
    public override void VehicleRotationParam(int param, Quaternion rotation) { }
    public override void VehicleFlags(int param, bool remove) { }
    public override void SetVolumeDetect(int param) {}
    public override void SetMaterial(int material) {}
    public override Vector3 CenterOfMass { get { return Vector3.Zero; }}

    public override Vector3 GeometricCenter { get { return Vector3.Zero; }}

    public override PrimitiveBaseShape Shape { set { return; }}

    public override Vector3 Velocity
    {
        get { return Vector3.Zero; }
        set { return; }
    }

    public override Vector3 Torque
    {
        get { return Vector3.Zero; }
        set { return; }
    }

    public override float CollisionScore
    {
        get { return 0f; }
        set { }
    }

    public override void CrossingFailure() {}

    public override Quaternion Orientation
    {
        get { return Quaternion.Identity; }
        set { }
    }

    public override Vector3 Acceleration
    {
        get { return Vector3.Zero; }
        set { }
    }

    public override bool IsPhysical
    {
        get { return false; }
        set { return; }
    }

    public override bool Flying
    {
        get { return false; }
        set { return; }
    }

    public override bool ThrottleUpdates
    {
        get { return false; }
        set { return; }
    }

    public override bool IsColliding
    {
        get { return false; }
        set { return; }
    }

    public override int PhysicsActorType
    {
        get { return (int)m_actorType; }
        set {
            ActorTypes type = (ActorTypes)value;
            m_actorType = type switch
            {
                ActorTypes.Ground or ActorTypes.Water => type,
                _ => ActorTypes.Unknown,
            };
        }
    }

    public override bool Kinematic
    {
        get { return true; }
        set { return; }
    }

    public override void link(PhysicsActor obj) { }
    public override void delink() { }
    public override void LockAngularMotion(byte axislocks) { }
    public override void AvatarJump(float forceZ) { }
    public override void AddForce(Vector3 force, bool pushforce) { }
    public override void AddAngularForce(Vector3 force, bool pushforce) { }

    public override Vector3 RotationalVelocity
    {
        get { return Vector3.Zero; }
        set { return; }
    }

    public override Vector3 PIDTarget { set { return; } }

    public override bool PIDActive
    {
        get { return false; }
        set { return; }
    }

    public override float PIDTau { set { return; } }

    public override float PIDHoverHeight { set { return; } }
    public override bool PIDHoverActive {get {return false;} set { return; } }
    public override PIDHoverType PIDHoverType { set { return; } }
    public override float PIDHoverTau { set { return; } }

    public override Quaternion APIDTarget { set { return; } }
    public override bool APIDActive { set { return; } }
    public override float APIDStrength { set { return; } }
    public override float APIDDamping { set { return; } }

    public override void SetMomentum(Vector3 momentum) { }

    public override void SubscribeEvents(int ms) { }
    public override void UnSubscribeEvents() { }
    public override bool SubscribedEvents() { return false; }
}
