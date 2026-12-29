/* Copyright (c) 2026 KanikaBreed
 *
 * This Source Code Form is subject to the terms of the Mozilla Public
 * License, v. 2.0. If a copy of the MPL was not distributed with this
 * file, You can obtain one at https://mozilla.org/MPL/2.0/.
 */

using System;
using System.Collections.Generic;
using OpenMetaverse;
using OpenSim.Framework;
using OpenSim.Region.Framework.Interfaces;

namespace OpenSim.Region.Framework.Scenes.Scripting;

/// <summary>
/// The parameters of llRezObjectWithParams (https://wiki.secondlife.com/wiki/LlRezObjectWithParams) for every script
/// engine. Values are int, float, string, Vector3 and Quaternion.
///
/// An engine reads them, rezzes the object where they say, and hands it to <see cref="Prepare"/> before it is in the
/// region and to <see cref="Start"/> when it is.
/// </summary>
public sealed class ScriptRez
{
    private const int Param = 0;
    private const int Flags = 1;
    private const int Pos = 2;
    private const int Rot = 3;
    private const int Vel = 4;
    private const int Accel = 5;
    private const int Omega = 7;
    private const int Damage = 8;
    private const int Sound = 9;
    private const int SoundCollide = 10;
    private const int LockAxes = 11;
    private const int DamageType = 12;
    private const int ParamString = 13;

    private const int FlagTemp = 0x0001;
    private const int FlagPhysical = 0x0002;
    private const int FlagPhantom = 0x0004;
    private const int FlagDieOnCollide = 0x0008;
    private const int FlagDieOnNoEntry = 0x0010;
    private const int FlagNoCollideOwner = 0x0020;
    private const int FlagNoCollideFamily = 0x0040;
    private const int FlagBlockGrabObject = 0x0080;
    private const int FlagDieOnNoRezzer = 0x0100;

    private const int MaxStartStringBytes = 1024;

    private readonly SceneObjectPart _rezzer;
    private int _flags;
    private string _startString;
    private Vector3 _force;
    private bool _localForce;
    private Vector3 _spinAxis;
    private bool _localSpin;
    private float _spinRate;
    private float _spinGain;
    private float? _damage;
    private int? _damageType;
    private string _sound;
    private float _soundVolume;
    private bool _loopSound;
    private string _collisionSound;
    private float _collisionSoundVolume;
    private Vector3 _lockedAxes;

    /// <summary>In the region. The rezzer's, when none is given.</summary>
    public Vector3 Position { get; private set; }

    public Quaternion Rotation { get; private set; } = Quaternion.Identity;
    public Vector3 Velocity { get; private set; }

    /// <summary>The position is the root prim's, not the centre's.</summary>
    public bool AtRoot { get; private set; }

    public int StartParameter { get; private set; }

    private ScriptRez(SceneObjectPart rezzer)
    {
        _rezzer = rezzer;
        Position = rezzer.AbsolutePosition;
    }

    /// <summary>
    /// Null for a list with an error in it, which rezzes nothing; <paramref name="error"/> gets what to say on the
    /// debug channel.
    /// </summary>
    public static ScriptRez Read(SceneObjectPart rezzer, IReadOnlyList<object> rules, Action<string> error)
    {
        ScriptRez rez = new(rezzer);
        int i = 0;
        while (i < rules.Count)
        {
            if (rules[i] is not int rule)
            {
                error($"parameter {i} must be a REZ_* constant");
                return null;
            }

            int count = ValueCount(rule);
            if (count < 0)
            {
                error($"Unknown parameter {rule} at {i}");
                return null;
            }
            if (i + count >= rules.Count)
            {
                error($"parameter {rule} at {i} needs {count} value(s)");
                return null;
            }

            object[] values = new object[count];
            for (int v = 0; v < count; v++)
                values[v] = rules[i + 1 + v];
            if (!rez.Take(rule, values))
            {
                error($"a value of parameter {rule} at {i + 1} has the wrong type");
                return null;
            }
            i += 1 + count;
        }
        return rez;
    }

    private static int ValueCount(int rule) => rule switch
    {
        Param or Flags or Damage or LockAxes or DamageType or ParamString => 1,
        Rot or Accel or SoundCollide => 2,
        Pos or Vel or Sound => 3,
        Omega => 4,
        _ => -1     // REZ_TORQUE (6) too: SL does not say what it takes
    };

    private bool Take(int rule, object[] values)
    {
        switch (rule)
        {
            case Param when values is [int parameter]:
                StartParameter = parameter;
                return true;

            case Flags when values is [int flags]:
                _flags = flags;
                return true;

            case Pos when values is [Vector3 pos, int relative, int atRoot]:
                Position = relative != 0 ? _rezzer.AbsolutePosition + pos * RezzerRotation() : pos;
                AtRoot = atRoot != 0;
                return true;

            case Rot when values is [Quaternion rot, int relative]:
                Quaternion rotation = relative != 0 ? RezzerRotation() * rot : rot;
                rotation.Normalize();
                Rotation = rotation;
                return true;

            case Vel when values is [Vector3 velocity, int local, int inherit]:
                Velocity = local != 0 ? velocity * RezzerRotation() : velocity;
                if (inherit != 0)
                    Velocity += RezzerVelocity();
                return true;

            case Accel when values is [Vector3 force, int local]:
                (_force, _localForce) = (force, local != 0);
                return true;

            case Omega when values is [Vector3 axis, int local, _, _] && TryNumber(values[2], out float rate) && TryNumber(values[3], out float gain):
                (_spinAxis, _localSpin, _spinRate, _spinGain) = (axis, local != 0, rate, gain);
                return true;

            case Damage when TryNumber(values[0], out float damage):
                _damage = damage;
                return true;

            case DamageType when values is [int damageType]:
                _damageType = damageType;
                return true;

            case Sound when values is [string sound, _, int loop] && TryNumber(values[1], out float volume):
                (_sound, _soundVolume, _loopSound) = (sound, Math.Clamp(volume, 0f, 1f), loop != 0);
                return true;

            case SoundCollide when values is [string sound, _] && TryNumber(values[1], out float volume):
                (_collisionSound, _collisionSoundVolume) = (sound, Math.Clamp(volume, 0f, 1f));
                return true;

            case LockAxes when values is [Vector3 locks]:
                _lockedAxes = locks;
                return true;

            case ParamString when values is [string text]:
                _ = Utils.osUTF8GetBytesCount(text, MaxStartStringBytes, out int length);
                _startString = length < text.Length ? text[..length] : text;
                return true;

            default:
                return false;
        }
    }

    private static bool TryNumber(object value, out float number)
    {
        number = value switch { float f => f, int n => n, _ => float.NaN };
        return float.IsFinite(number);
    }

    private ScenePresence Wearer()
    {
        SceneObjectGroup group = _rezzer.ParentGroup;
        return group.IsAttachment ? group.Scene.GetScenePresence(group.AttachedAvatar) : null;
    }

    // As llGetRot: an attachment turns with who wears it, and in mouselook with their view
    private Quaternion RezzerRotation()
    {
        if (Wearer() is not ScenePresence avatar)
            return _rezzer.GetWorldRotation();
        Quaternion rotation = (avatar.AgentControlFlags & (uint)AgentManager.ControlFlags.AGENT_CONTROL_MOUSELOOK) != 0
            ? avatar.CameraRotation
            : avatar.GetWorldRotation();
        return _rezzer.IsRoot ? rotation : rotation * _rezzer.GetWorldRotation();
    }

    private Vector3 RezzerVelocity() => Wearer()?.GetWorldVelocity() ?? _rezzer.ParentGroup.RootPart.Velocity;

    /// <summary>Before the object is in the region and its scripts run, already turned as it will be rezzed.</summary>
    public void Prepare(SceneObjectGroup group)
    {
        SceneObjectPart root = group.RootPart;
        group.RezzerID = group.RezzerObjectID = _rezzer.ParentGroup.UUID;

        if (_startString is not null)
            group.RezStringParameter = _startString;
        if (_damage.HasValue || _damageType.HasValue)
            group.SetCollisionDamage(_damage ?? group.Damage, _damageType);

        // A flag that is not given leaves the object as it was made
        if (Has(FlagTemp))
            AddFlag(group, PrimFlags.TemporaryOnRez);
        if (Has(FlagPhantom))
            AddFlag(group, PrimFlags.Phantom);
        if (Has(FlagPhysical) && !group.IsVolumeDetect && CanBePhysical(group))
        {
            if (root.KeyframeMotion is not null)
            {
                // Not Stop(), which tells the region that the object is not in yet
                root.KeyframeMotion.Delete();
                root.KeyframeMotion = null;
                root.Velocity = root.AngularVelocity = Vector3.Zero;
            }
            AddFlag(group, PrimFlags.Physics);
        }
        if (Has(FlagBlockGrabObject))
            group.BlockGrabOverride = true;
        if (Has(FlagDieOnCollide))
            group.DieOnCollide = true;
        if (Has(FlagDieOnNoEntry))
            group.DieAtNoEntry = true;
        if (Has(FlagDieOnNoRezzer))
            group.DieWithRezzer = true;
        if (Has(FlagNoCollideOwner))
            group.NoCollideOwner = true;
        if (Has(FlagNoCollideFamily))
            group.NoCollideFamily = true;
        if (Has(FlagNoCollideOwner | FlagNoCollideFamily))
            _rezzer.ParentGroup.Scene.HasIgnoredCollisions = true;

        byte locks = 0;
        if (_lockedAxes.X != 0)
            locks |= (byte)SceneObjectGroup.axisSelect.STATUS_ROTATE_X;
        if (_lockedAxes.Y != 0)
            locks |= (byte)SceneObjectGroup.axisSelect.STATUS_ROTATE_Y;
        if (_lockedAxes.Z != 0)
            locks |= (byte)SceneObjectGroup.axisSelect.STATUS_ROTATE_Z;
        root.RotationAxisLocks |= locks;

        if (_spinGain != 0 && _spinRate != 0)
            root.AngularVelocity = (_localSpin ? _spinAxis * group.GroupRotation : _spinAxis) * _spinRate;

        if (_collisionSound is not null)
        {
            UUID sound = ScriptUtils.GetAssetIdFromKeyOrItemName(_rezzer, _collisionSound, AssetType.Sound);
            root.CollisionSound = sound.IsZero() ? root.invalidCollisionSoundUUID : sound;
            root.CollisionSoundVolume = _collisionSoundVolume;
        }
    }

    /// <summary>When the object is in the region.</summary>
    public void Start(SceneObjectGroup group)
    {
        if (group.IsDeleted)
            return;

        if (!_force.IsZero())
            group.RootPart.SetForce(_localForce ? _force * group.GroupRotation : _force, _localForce);

        group.WatchRezzer();

        if (!string.IsNullOrEmpty(_sound) && _soundVolume > 0)
        {
            UUID sound = ScriptUtils.GetAssetIdFromKeyOrItemName(_rezzer, _sound, AssetType.Sound);
            ISoundModule module = group.Scene.RequestModuleInterface<ISoundModule>();
            if (sound.IsZero() || module is null)
                return;
            if (_loopSound)
                module.LoopSound(group.RootPart, sound, _soundVolume, false, false);
            else
                module.SendSound(group.RootPart, sound, _soundVolume, false, 0, false, false);
        }
    }

    private bool Has(int flag) => (_flags & flag) != 0;

    private static void AddFlag(SceneObjectGroup group, PrimFlags flag)
    {
        foreach (SceneObjectPart part in group.Parts)
            part.AddFlag(flag);
    }

    // As SceneObjectGroup.UpdateFlags for llSetStatus
    private bool CanBePhysical(SceneObjectGroup group)
    {
        Scene scene = _rezzer.ParentGroup.Scene;
        int prims = 0;
        foreach (SceneObjectPart part in group.Parts)
        {
            if (part.PhysicsShapeType == (byte)PhysicsShapeType.None)
                continue;
            prims++;
            if (part.Scale.X > scene.m_maxPhys || part.Scale.Y > scene.m_maxPhys || part.Scale.Z > scene.m_maxPhys)
                return false;
        }
        return scene.m_linksetPhysCapacity <= 0 || prims <= scene.m_linksetPhysCapacity;
    }
}
