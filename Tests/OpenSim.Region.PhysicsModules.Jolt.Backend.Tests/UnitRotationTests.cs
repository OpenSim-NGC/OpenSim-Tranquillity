/*
 * Copyright (c) 2025, Tranquillity - OpenSimulator NGC
 * Utopia Skye LLC
 *
 * This Source Code Form is subject to the terms of the
 * Mozilla Public License, v. 2.0. If a copy of the MPL was not distributed
 * with this file, You can obtain one at http://mozilla.org/MPL/2.0/.
 */

using System.Numerics;
using OpenSim.Region.PhysicsModules.Jolt.Backend;
using Xunit;

namespace OpenSim.Region.PhysicsModules.Jolt.Tests;

/// <summary>
/// Jolt takes a rotation as a unit quaternion: its rotation matrix and its vector rotation assume one
/// (Mat44::sRotation, Quat::operator* (Vec3)). The backend handed Jolt whatever quaternion it was given, so a
/// quaternion of another length gave a body a skewed transform, a compound child a sheared shape, and a kinematic
/// move the wrong turn. Each rotation is now normalised where it enters Jolt; a compound child's rotation that is
/// zero or not finite is taken as no rotation. Serial: it uses a real backend.
/// </summary>
[Collection(JoltNativeSerial.Name)]
public class UnitRotationTests
{
    private static readonly Vector3 At = new(128f, 128f, 20f);

    // A quarter turn about Z, and the same quarter turn at half length.
    private static readonly Quaternion QuarterTurn = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, MathF.PI / 2f);
    private static readonly Quaternion HalfLength = QuarterTurn * 0.5f;

    private static BodyId Box(JoltTestBackend t, Quaternion orientation, BodyMotionType motion = BodyMotionType.Static)
    {
        var d = BodyDesc.Default;
        d.Shape = t.B.CreateBoxShape(new Vector3(0.5f));
        d.Position = At;
        d.Orientation = orientation;
        d.MotionType = motion;
        d.Layer = motion == BodyMotionType.Static ? PhysicsLayer.Static : PhysicsLayer.MovingStatic;
        return t.B.CreateBody(d);
    }

    private static Quaternion RotationOf(JoltTestBackend t, BodyId body)
    {
        Assert.True(t.B.TryGetBodyState(body, out BodyState s));
        return s.Orientation;
    }

    private static void AssertQuarterTurn(Quaternion q)
    {
        Assert.True(MathF.Abs(q.Length() - 1f) < 1e-4f, $"Jolt holds a rotation of length {q.Length()}: {q}");
        Assert.True(MathF.Abs(Quaternion.Dot(q, QuarterTurn)) > 0.9999f, $"Jolt holds {q}, not a quarter turn about Z");
    }

    [Fact]
    public void CreateBody_HalfLengthOrientation_BodyTakesTheUnitRotation()
    {
        using var t = new JoltTestBackend();

        BodyId body = Box(t, HalfLength);

        AssertQuarterTurn(RotationOf(t, body));
    }

    [Fact]
    public void SetBodyTransform_HalfLengthOrientation_BodyTakesTheUnitRotation()
    {
        using var t = new JoltTestBackend();
        BodyId body = Box(t, Quaternion.Identity);

        t.B.SetBodyTransform(body, At, HalfLength, activate: false);

        AssertQuarterTurn(RotationOf(t, body));
    }

    [Fact]
    public void SetBodyPoseAndVelocity_HalfLengthOrientation_BodyTakesTheUnitRotation()
    {
        using var t = new JoltTestBackend();
        BodyId body = Box(t, Quaternion.Identity, BodyMotionType.Kinematic);

        t.B.SetBodyPoseAndVelocity(body, At, HalfLength, Vector3.Zero, Vector3.Zero);

        AssertQuarterTurn(RotationOf(t, body));
    }

    [Fact]
    public void MoveKinematicBody_HalfLengthOrientation_TurnsTheBodyAQuarterTurn()
    {
        using var t = new JoltTestBackend();
        BodyId body = Box(t, Quaternion.Identity, BodyMotionType.Kinematic);

        // One step of 1/11 s: the move takes exactly the step
        t.B.MoveKinematicBody(body, At, HalfLength, 1f / 11f);
        t.Step();

        AssertQuarterTurn(RotationOf(t, body));
    }

    [Fact]
    public void OverlapBox_HalfLengthOrientation_LooksWhereTheUnitRotationPoints()
    {
        using var t = new JoltTestBackend();
        // A small box 1.5 m along +Y from the query centre. A query box 2 m long along X, turned a quarter turn
        // about Z, reaches it; sheared by the half-length quaternion it reached only about 0.5 m along Y.
        var d = BodyDesc.Default;
        d.Shape = t.B.CreateBoxShape(new Vector3(0.1f));
        d.Position = At + new Vector3(0f, 1.5f, 0f);
        BodyId target = t.B.CreateBody(d);
        var found = new BodyId[8];

        int n = t.B.OverlapBox(At, new Vector3(2f, 0.1f, 0.1f), HalfLength, QueryFilter.All, found);

        Assert.Equal(new[] { target }, found[..n]);
    }

    [Theory]
    [InlineData("half length")]
    [InlineData("zero")]
    public void CreateCompoundShape_ChildOrientation_IsAUnitRotation(string kind)
    {
        using var t = new JoltTestBackend();
        // Two children: a small root box at the centre, and a bar 4 m long along X, 3 m along +Y.
        // Turned a quarter turn about Z the bar lies along Y; with no rotation it lies along X.
        Quaternion given = kind == "zero" ? new Quaternion(0f, 0f, 0f, 0f) : HalfLength;
        Quaternion meant = kind == "zero" ? Quaternion.Identity : QuarterTurn;
        ShapeId root = t.B.CreateBoxShape(new Vector3(0.1f));
        ShapeId bar = t.B.CreateBoxShape(new Vector3(2f, 0.1f, 0.1f));
        ShapeId compound = t.B.CreateCompoundShape(new[]
        {
            new CompoundChild { Shape = root, Position = Vector3.Zero, Orientation = Quaternion.Identity, UserData = 1 },
            new CompoundChild { Shape = bar, Position = new Vector3(0f, 3f, 0f), Orientation = given, UserData = 2 },
        });
        var d = BodyDesc.Default;
        d.Shape = compound;
        d.Position = At;
        t.B.CreateBody(d);

        // A point 1.5 m along the bar's long axis from its centre, looked at from above
        Vector3 alongBar = Vector3.Transform(new Vector3(1.5f, 0f, 0f), meant);
        Vector3 above = At + new Vector3(0f, 3f, 0f) + alongBar + new Vector3(0f, 0f, 5f);
        bool struck = t.B.RayCast(above, -Vector3.UnitZ, 10f, QueryFilter.All, out RayHit hit);

        Assert.True(struck, $"the ray past the end of the bar's {kind} rotation hit nothing");
        Assert.Equal(2u, hit.ChildUserData);
    }
}
