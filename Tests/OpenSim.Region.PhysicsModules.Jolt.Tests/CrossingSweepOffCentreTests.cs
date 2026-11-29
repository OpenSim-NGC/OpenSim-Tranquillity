/* Copyright (c) 2026 Legion Builds
 *
 * This Source Code Form is subject to the terms of the Mozilla Public
 * License, v. 2.0. If a copy of the MPL was not distributed with this
 * file, You can obtain one at https://mozilla.org/MPL/2.0/.
 */

using System.Globalization;
using Nini.Config;
using OpenMetaverse;
using OpenSim.Framework;
using OpenSim.Region.PhysicsModules.Jolt.Harness;
using Xunit;

namespace OpenSim.Region.PhysicsModules.Jolt.Tests;

/// <summary>
/// The way a crossing cut adds to an arriving linkset is swept with the linkset's own shape (JoltPrim.SomethingInTheWay).
/// The sweep is a shape cast, which places the shape's origin at the position it is given; a linkset's origin is its
/// root. These linksets have their centre of mass away from the root (two equal boxes 6 m apart, so it lies 3 m from the
/// root towards the other part), turned to several yaws, so a sweep started from the centre of mass would run 3 m to
/// one side of the true way: past a wall the linkset meets, or into one it passes beside.
///
/// Each linkset arrives with a 5 m cut along +x: it is placed where it was sent to, x <see cref="SentTo"/>, and its engine
/// adds the cut when nothing is in its way. A thin wall across the root's way keeps it where it was sent; a wall only on
/// the shifted way does not stop the cut. Serial with the other native tests.
/// </summary>
[Collection(JoltNativeSerial.Name)]
public class CrossingSweepOffCentreTests
{
    private readonly ITestOutputHelper _out;
    public CrossingSweepOffCentreTests(ITestOutputHelper output) { _out = output; }

    private const float Heartbeat = StepRateRig.Heartbeat;
    private const float Height = 40f;      // well above the 25 m ground
    private const float Y = 128f;
    private const float SentTo = 20f;
    private const float Cut = 5f;
    private const float Speed = 2f;        // slow, so the end-of-heartbeat correction moves it a few centimetres only
    private const float PartApart = 6f;    // the second part's place on the object, along the root's own +y

    private sealed class Arrival : IDisposable
    {
        public readonly JoltScene Scene;
        public double Now = 100.0;
        public readonly JoltPrim Root;

        /// <param name="yawDegrees">The linkset's turn about z.</param>
        /// <param name="centred">Parts at +6 and -6 m on the root's +y (centre of mass at the root) instead of one at +6.</param>
        /// <param name="wall">The wall's centre in the region; it is 0.1 m thick along x, 0.8 m wide and 4 m tall.</param>
        public Arrival(float yawDegrees, bool centred, Vector3 wall)
        {
            var config = new IniConfigSource();
            IConfig startup = config.AddConfig("Startup");
            startup.Set("physics", "Jolt");
            startup.Set("meshing", "Meshmerizer");
            IConfig jolt = config.AddConfig("Jolt");
            jolt.Set("PhysicsStepRate", "45");
            MaterialPins.Apply(jolt);
            Scene = new JoltScene();
            Scene.Initialise(config);
            var heights = new float[StepRateRig.Size * StepRateRig.Size];
            Array.Fill(heights, StepRateRig.Ground);
            Scene.InitialiseWithoutScene("Test Region", (uint)StepRateRig.Size, (uint)StepRateRig.Size, heights, 0f, CrossingSweepOffCentreTests.Heartbeat);
            Scene.Simulate(CrossingSweepOffCentreTests.Heartbeat);
            Scene.ArrivalClock = () => Now;

            Scene.AddPrimShape("wall", PrimitiveBaseShape.CreateBox(), wall, new Vector3(0.1f, 0.8f, 4f),
                Quaternion.Identity, false, 901u);

            Quaternion turn = Quaternion.CreateFromEulers(0f, 0f, yawDegrees * MathF.PI / 180f);
            var at = new Vector3(SentTo, Y, Height);   // placed where it was sent to; the engine is given the cut
            Root = Assert.IsType<JoltPrim>(Scene.AddPrimShape("root", PrimitiveBaseShape.CreateBox(), at,
                new Vector3(1f, 1f, 0.5f), turn, true, 900u));
            Root.Density = 1000f;
            Root.Buoyancy = 1f;   // weightless: it keeps its height
            Root.Velocity = new Vector3(Speed, 0f, 0f);
            AddPart(at + new Vector3(0f, PartApart, 0f) * turn, turn, 903u);
            if (centred)
                AddPart(at + new Vector3(0f, -PartApart, 0f) * turn, turn, 904u);

            Root.CrossedIn(0.028f, new Vector3(Cut, 0f, 0f));
        }

        private void AddPart(Vector3 position, Quaternion turn, uint localId)
        {
            var part = (JoltPrim)Scene.AddPrimShape("part", PrimitiveBaseShape.CreateBox(), position,
                new Vector3(1f, 1f, 0.5f), turn, true, localId);
            part.Density = 1000f;
            part.Buoyancy = 1f;
            part.link(Root);
        }

        public void Heartbeat()
        {
            Now += 0.002;
            Scene.Simulate(CrossingSweepOffCentreTests.Heartbeat);
            Now += CrossingSweepOffCentreTests.Heartbeat - 0.002;
        }

        public void Dispose() => Scene.Dispose();
    }

    // Where the centre of mass of the off-centre linkset lies, relative to its root, in the region
    private static Vector3 CentreOfMassOffset(float yawDegrees) =>
        new Vector3(0f, PartApart / 2f, 0f) * Quaternion.CreateFromEulers(0f, 0f, yawDegrees * MathF.PI / 180f);

    // A wall 4 m along the cut, across the root's own way: the parts are either behind it, ahead of it or well to the
    // side of the root, so only the root meets it.
    private static Vector3 WallAcrossTheRootsWay => new Vector3(SentTo + 4f, Y, Height);

    [Theory]
    [InlineData(0f)]
    [InlineData(45f)]
    [InlineData(90f)]
    [InlineData(135f)]
    [InlineData(200f)]
    [InlineData(270f)]   // the centre of mass lies 3 m ahead along the way: a sweep from it meets the wall too
    public void CrossingCut_OffCentreLinksetWithAWallInItsWay_IsTakenBack(float yaw)
    {
        using var a = new Arrival(yaw, centred: false, WallAcrossTheRootsWay);

        a.Heartbeat();

        float x = a.Root.Position.X;
        _out.WriteLine($"yaw {yaw}: x {x:0.000}, sent to {SentTo}, wall at {SentTo + 4f}");
        Assert.InRange(x, SentTo - 0.1f, SentTo + 0.5f);
    }

    // The wall stands where a sweep from the centre of mass would take the root: 3 m to the side of the root's true way
    // and of the other part's. Only yaws that put the centre of mass to the side of the way: at 90 and 270 it lies along
    // the way, and the shifted sweep runs along the root's own line.
    [Theory]
    [InlineData(0f)]
    [InlineData(45f)]
    [InlineData(135f)]
    [InlineData(200f)]
    public void CrossingCut_OffCentreLinksetWithAWallBesideItsWay_Stands(float yaw)
    {
        Vector3 offset = CentreOfMassOffset(yaw);
        var wall = new Vector3(SentTo + Cut / 2f + offset.X, Y + offset.Y, Height);
        using var a = new Arrival(yaw, centred: false, wall);

        a.Heartbeat();

        float x = a.Root.Position.X;
        _out.WriteLine($"yaw {yaw}: x {x:0.000}, placed at {SentTo + Cut}, wall at ({wall.X:0.00}, {wall.Y:0.00})");
        Assert.InRange(x, SentTo + Cut - 0.1f, SentTo + Cut + 0.5f);
    }

    [Theory]
    [InlineData(0f)]
    [InlineData(90f)]
    [InlineData(135f)]
    public void CrossingCut_CentredLinksetWithAWallInItsWay_IsTakenBack(float yaw)
    {
        using var a = new Arrival(yaw, centred: true, WallAcrossTheRootsWay);

        a.Heartbeat();

        Assert.InRange(a.Root.Position.X, SentTo - 0.1f, SentTo + 0.5f);
    }

    [Theory]
    [InlineData(0f)]
    [InlineData(90f)]
    [InlineData(135f)]
    public void CrossingCut_CentredLinksetWithAWallBesideItsWay_Stands(float yaw)
    {
        // between the root and a part (the parts are 6 m out; at 90 degrees both lie along the root's line)
        var wall = new Vector3(SentTo + Cut / 2f, Y + 2.5f, Height);
        using var a = new Arrival(yaw, centred: true, wall);

        a.Heartbeat();

        Assert.InRange(a.Root.Position.X, SentTo + Cut - 0.1f, SentTo + Cut + 0.5f);
    }
}
