/*
 * Copyright (c) 2026, Tranquillity - OpenSimulator NGC
 * Utopia Skye LLC
 *
 * This Source Code Form is subject to the terms of the
 * Mozilla Public License, v. 2.0. If a copy of the MPL was not distributed
 * with this file, You can obtain one at http://mozilla.org/MPL/2.0/.
 */

using System.Reflection;
using Nini.Config;
using OpenMetaverse;
using OpenSim.Framework;
using OpenSim.Region.Framework.Interfaces;
using OpenSim.Region.Framework.Scenes;
using OpenSim.Region.PhysicsModules.BulletS;
using OpenSim.Region.PhysicsModules.Meshing;
using OpenSim.Region.PhysicsModules.SharedBase;
using OpenSim.Region.PhysicsModules.ubODE;
using OpenSim.Region.PhysicsModules.ubODEMeshing;

namespace OpenSim.Region.CoreModules.Tests.Physics;

/// <summary>
/// A region of level ground with ubODE or BulletSim, for tests that move avatars. It is stepped with simulated time.
/// </summary>
internal sealed class AvatarPhysicsWorld : IDisposable
{
    public const string Ode = "ubODE";
    public const string Bullet = "BulletSim";

    public const float Heartbeat = 0.1f;
    public const float Ground = 20f;
    public const float Walk = 4.096f;              // what ScenePresence asks for
    private static readonly Vector3 AvatarSize = new(0.45f, 0.6f, 1.9f);

    private readonly PhysicsScene _physics;
    private uint _id = 5000;

    public AvatarPhysicsWorld(string engine)
    {
        IConfigSource config = new IniConfigSource();
        IConfig startup = config.AddConfig("Startup");
        startup.Set("physics", engine);
        startup.Set("meshing", engine == Bullet ? "Meshmerizer" : "ubODEMeshmerizer");
        config.AddConfig("Mesh").Set("MeshFileCache", "false");
        config.AddConfig("ODEPhysicsSettings");
        config.AddConfig("BulletSim");

        var scene = new Scene(new RegionInfo { RegionName = "avatar test", RegionSizeX = 256, RegionSizeY = 256, RegionSizeZ = 4096 });
        INonSharedRegionModule mesher = engine == Bullet ? new Meshmerizer() : new ubODEMeshmerizer();
        INonSharedRegionModule module = engine == Bullet
            ? new BSScene()
            : (INonSharedRegionModule)Activator.CreateInstance(typeof(ODEScene).Assembly
                .GetType("OpenSim.Region.PhysicsModules.ubODE.ubODEModule", throwOnError: true)!)!;
        foreach (INonSharedRegionModule m in new[] { mesher, module })
        {
            m.Initialise(config);
            m.AddRegion(scene);
            m.RegionLoaded(scene);
        }

        _physics = scene.RequestModuleInterface<PhysicsScene>();
        var heights = new float[256 * 256];
        Array.Fill(heights, Ground);
        _physics.SetTerrain(heights);
    }

    public void Step(float seconds)
    {
        for (int i = 0; i < (int)MathF.Round(seconds / Heartbeat); i++)
        {
            if (_physics is ODEScene)
            {
                // ubODE steps by the clock: give it one of its own steps at a time instead
                for (int k = 0; k < 5; k++)
                {
                    Set("m_lastframe", Util.GetTimeStamp());
                    Set("step_time", 0.0201f);
                    _physics.Simulate(Heartbeat);
                }
            }
            else
                _physics.Simulate(Heartbeat);
        }
    }

    private void Set(string field, object value)
        => typeof(ODEScene).GetField(field, BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public)!.SetValue(_physics, value);

    /// <summary>A box whose bottom is at <paramref name="bottom"/> above the ground.</summary>
    public void Box(float x, float y, float bottom, Vector3 size, bool hollow = false, Quaternion? rotation = null)
    {
        PrimitiveBaseShape shape = PrimitiveBaseShape.CreateBox();
        if (hollow)
            shape.ProfileHollow = 5000;   // not a plain box any more, so it gets a mesh
        shape.Scale = size;
        _id++;
        _physics.AddPrimShape("box" + _id, shape, new Vector3(x, y, Ground + bottom + size.Z / 2), size,
            rotation ?? Quaternion.Identity, false, false, 0, _id).Building = false;
    }

    public PhysicsActor Avatar(float x, float y)
    {
        _id++;
        PhysicsActor av = _physics.AddAvatar(_id, "avatar" + _id, new Vector3(x, y, Ground + AvatarSize.Z / 2), AvatarSize, 0, false);
        av.LocalID = _id;
        av.SubscribeEvents(100);
        return av;
    }

    public void Dispose() => _physics.Dispose();
}
