/* Copyright (c) 2026 Legion Builds
 *
 * This Source Code Form is subject to the terms of the Mozilla Public
 * License, v. 2.0. If a copy of the MPL was not distributed with this
 * file, You can obtain one at https://mozilla.org/MPL/2.0/.
 */

using System.Numerics;
using OpenSim.Region.PhysicsModules.Jolt.Backend;
using Xunit;

namespace OpenSim.Region.PhysicsModules.Jolt.Tests;

/// <summary>
/// A fast body whose centre of mass is not at its shape's origin (a linkset whose parts are off to one side of its root)
/// is swept against the volume detectors from where its shape really is. Jolt's NarrowPhaseQuery::CastShape, as joltc
/// calls it, takes the shape's world transform (joltc builds the cast with RShapeCast::sFromWorldTransform, which moves
/// it to the centre of mass itself), while CollideShape takes the centre-of-mass transform. A sweep that gave CastShape
/// the centre of mass cast the shape shifted by the rotated centre-of-mass offset: it missed a thin detector the body
/// went through and reported one it went beside.
///
/// Each scene is laid out in the body's own frame and then turned by the body's rotation: the body moves along its own
/// x, its parts are at y = 0 (the root) and y = 6 (so the centre of mass is at y = 3), and a detector 0.1 m thick and
/// 1 m wide stands 10 m ahead, across the path either of the root (y = 0) or of the empty middle (y = 3). At 150 m/s one
/// 1/11 s update carries the body 13.6 m, so the engine's own collision steps (2.3 m apart) never find it overlapping
/// the detector; only the sweep can.
/// </summary>
[Collection(JoltNativeSerial.Name)]
public class VolumeDetectOffCentreSweepTests
{
    private const uint MoverData = 42, DetectorData = 7;
    private const float Speed = 150f, Ahead = 10f, PartOffset = 6f;
    private static readonly Vector3 Start = new(60f, 128f, 60f);

    private static Quaternion Turn(float yawDegrees, float pitchDegrees)
        => Quaternion.Normalize(Quaternion.CreateFromAxisAngle(Vector3.UnitZ, yawDegrees * MathF.PI / 180f)
            * Quaternion.CreateFromAxisAngle(Vector3.UnitY, pitchDegrees * MathF.PI / 180f));

    private static ShapeId Linkset(JoltTestBackend t)
    {
        ShapeId part = t.B.CreateBoxShape(new Vector3(0.25f));
        return t.B.CreateCompoundShape(new[]
        {
            new CompoundChild { Shape = part, Position = Vector3.Zero, Orientation = Quaternion.Identity, UserData = 1 },
            new CompoundChild { Shape = part, Position = new Vector3(0f, PartOffset, 0f), Orientation = Quaternion.Identity, UserData = 2 },
        });
    }

    // Begin contacts between the mover and the detector over two updates (the crossing, and the one after it), and how
    // many of them the sweep raised (the rest the engine found itself).
    private static (int Starts, long Swept) DetectorStarts(bool linkset, float detectorY, Quaternion q)
    {
        using var t = new JoltTestBackend();
        var detector = BodyDesc.Default;
        detector.Shape = t.B.CreateBoxShape(new Vector3(0.05f, 0.5f, 0.5f));
        detector.Position = Start + Vector3.Transform(new Vector3(Ahead, detectorY, 0f), q);
        detector.Orientation = q;
        detector.Layer = PhysicsLayer.Sensor;
        detector.IsSensor = true;
        detector.UserData = DetectorData;
        t.B.CreateBody(detector);

        var mover = BodyDesc.Default;
        mover.Shape = linkset ? Linkset(t) : t.B.CreateBoxShape(new Vector3(0.25f));
        mover.Position = Start;
        mover.Orientation = q;
        mover.LinearVelocity = Vector3.Transform(Vector3.UnitX, q) * Speed;
        mover.Layer = PhysicsLayer.Dynamic;
        mover.MotionType = BodyMotionType.Dynamic;
        mover.StartActive = true;
        mover.UserData = MoverData;
        t.B.CreateBody(mover);

        int starts = 0;
        var contacts = new ContactReport[4096];
        for (int i = 0; i < 2; i++)
        {
            StepResult r = t.B.Step(1f / 11f, new BodyState[64], new CharacterState[8], contacts);
            for (int c = 0; c < r.ContactCount; c++)
            {
                ContactReport k = contacts[c];
                bool pair = (k.UserDataA == MoverData && k.UserDataB == DetectorData) || (k.UserDataA == DetectorData && k.UserDataB == MoverData);
                if (pair && k.Phase == ContactPhase.Begin)
                    starts++;
            }
        }
        return (starts, t.B.SensorCrossingsRaised);
    }

    public static TheoryData<float, float> Turns => new()
    {
        { 0f, 0f }, { 60f, 0f }, { 135f, 0f }, { 270f, 0f }, { 45f, 30f },
    };

    [Theory]
    [MemberData(nameof(Turns))]
    public void Sweep_OffCentreLinksetThroughThinDetector_ReportsOneStart(float yaw, float pitch)
    {
        (int starts, long swept) = DetectorStarts(linkset: true, detectorY: 0f, Turn(yaw, pitch));

        Assert.Equal(1, starts);
        Assert.Equal(1, swept);   // raised by the sweep: the engine's own steps never find this crossing
    }

    [Theory]
    [MemberData(nameof(Turns))]
    public void Sweep_OffCentreLinksetBesideThinDetector_ReportsNothing(float yaw, float pitch)
    {
        (int starts, long swept) = DetectorStarts(linkset: true, detectorY: PartOffset / 2f, Turn(yaw, pitch));

        Assert.Equal(0, starts);
        Assert.Equal(0, swept);   // nor did the sweep raise one
    }

    [Theory]
    [MemberData(nameof(Turns))]
    public void Sweep_CentredPrimThroughThinDetector_ReportsOneStart(float yaw, float pitch)
    {
        (int starts, long swept) = DetectorStarts(linkset: false, detectorY: 0f, Turn(yaw, pitch));

        Assert.Equal(1, starts);
        Assert.Equal(1, swept);   // raised by the sweep: the engine's own steps never find this crossing
    }

    [Theory]
    [MemberData(nameof(Turns))]
    public void Sweep_CentredPrimBesideThinDetector_ReportsNothing(float yaw, float pitch)
    {
        (int starts, long swept) = DetectorStarts(linkset: false, detectorY: PartOffset / 2f, Turn(yaw, pitch));

        Assert.Equal(0, starts);
        Assert.Equal(0, swept);   // nor did the sweep raise one
    }

    // The backend's ShapeCast takes the shape's origin, as CastShape does: a compound with parts at +3 and +5 along the
    // cast (centre of mass +4) cast from 20 m before a 1 m box meets it when its +5 part does, 14 m on. Read as the
    // centre of mass, the hit would be at 18. The crossing sweep and the avatar strike depend on this.
    [Theory]
    [InlineData(0f)]
    [InlineData(90f)]
    public void ShapeCast_OffsetCompound_IsPlacedByItsOrigin(float yaw)
    {
        using var t = new JoltTestBackend();
        ShapeId half = t.B.CreateBoxShape(new Vector3(0.5f));
        ShapeId compound = t.B.CreateCompoundShape(new[]
        {
            new CompoundChild { Shape = half, Position = new Vector3(3f, 0f, 0f), Orientation = Quaternion.Identity, UserData = 1 },
            new CompoundChild { Shape = half, Position = new Vector3(5f, 0f, 0f), Orientation = Quaternion.Identity, UserData = 2 },
        });
        Quaternion q = Turn(yaw, 0f);
        Vector3 along = Vector3.Transform(Vector3.UnitX, q);
        var target = BodyDesc.Default;
        target.Shape = half;
        target.Position = Start + along * 20f;
        target.Orientation = q;
        t.B.CreateBody(target);

        bool found = t.B.ShapeCast(compound, Start, q, along, 40f, QueryFilter.All, out RayHit hit);

        Assert.True(found);
        Assert.Equal(14f, hit.Distance, 0.01f);
    }
}
