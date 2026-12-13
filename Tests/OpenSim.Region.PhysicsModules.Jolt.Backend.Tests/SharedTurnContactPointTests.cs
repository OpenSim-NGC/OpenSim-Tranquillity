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
/// The vehicle turn rule (SetBodySharedTurnFriction) solves a vehicle's turn over its ground contacts of this collision
/// step and the step before. A car's ground contacts are its corners and underside: they travel with the car, so the
/// points it holds must be where they are on the car now, not where they were in the world a collision step ago.
///
/// Serial collection: a real backend steps on the process's shared job pool.
/// </summary>
[Collection(JoltNativeSerial.Name)]
public class SharedTurnContactPointTests
{
    private const float Dt = 1f / 45f;

    private static PhysicsBackendSettings SettingsWith(int collisionSteps)
    {
        PhysicsBackendSettings s = JoltTestBackend.Settings();
        s.CollisionSteps = collisionSteps;
        return s;
    }

    private static void Step(JoltPhysicsBackend b)
        => b.Step(Dt, new BodyState[16], new CharacterState[4], new ContactReport[64]);

    // A box of 2 m by 1 m slides at 8 m/s while it spins at 8 rad/s, on flat ground. Its contact points lie on its
    // underside, out to its corners, so in the box's own frame every held point is inside its 2 m by 1 m footprint and
    // some are out at its ends. A point kept where it was in the world a collision step ago (1/90 s at 8 m/s is 0.09 m)
    // lies behind the box's trailing edge; one that does not turn with the box (1/90 s at 8 rad/s is 0.09 rad, about
    // 0.1 m at a corner) lies beyond an edge.
    [Fact]
    public void Step_UnderTheRule_HoldsEachContactPointWhereItIsOnTheVehicleNow()
    {
        using var t = new JoltTestBackend(SettingsWith(2));
        t.Ground();
        BodyId car = t.Dynamic(t.B.CreateBoxShape(new Vector3(1f, 0.5f, 0.25f)), new Vector3(128f, 128f, 0.26f), wantsContacts: true);
        t.B.SetBodyFriction(car, 0.6f);
        t.B.SetBodySharedTurnFriction(car, true);

        int seen = 0;
        float worst = float.NegativeInfinity, reach = 0f;
        for (int i = 0; i < 12; i++)
        {
            t.B.SetBodyLinearVelocity(car, new Vector3(8f, 0f, 0f));
            t.B.SetBodyAngularVelocity(car, new Vector3(0f, 0f, 8f));
            Step(t.B);
            foreach (Vector3 p in t.B.SharedTurnPointsForTest(car))
            {
                seen++;
                worst = MathF.Max(worst, MathF.Max(MathF.Abs(p.X) - 1f, MathF.Abs(p.Y) - 0.5f));
                reach = MathF.Max(reach, MathF.Abs(p.X));
            }
        }

        Assert.True(seen > 0, "the box on the ground held no contact point");
        Assert.True(worst <= 0.02f, $"a held contact point lies {worst:0.000} m outside the box's footprint in its own frame");
        Assert.True(reach >= 0.9f, $"no held contact point lies out at the box's ends: the farthest is {reach:0.000} m along its length of 1 m each way");
    }

    // A box under the rule slides and turns over a triangle mesh of tilted tiles, touching many triangles at once, so it
    // holds more manifolds in one collision step than it keeps for the next (VehicleContactSet.MaxManifolds). The solve's
    // working space is fixed in size (Jolt's narrow phase hands a callback at most 4 points a manifold,
    // ContactConstraintManager.h MaxContactPoints, and the rule reads at most VehicleContactSet.MaxPoints others), so
    // however many contacts the vehicle has, the region steps on and the box stays finite and on the mesh.
    [Fact]
    public void Step_UnderTheRule_OnAMeshWithManyContacts_StepsOnWithABoundedSolve()
    {
        using var t = new JoltTestBackend(SettingsWith(2));
        // Square tiles of 0.25 m, each tilted 15 degrees towards one of 12 directions, their high edges all at height 0. A
        // box resting on them touches many tiles at once, and tiles of different directions have normals more than 5
        // degrees apart, which Jolt does not merge into one manifold (PhysicsSettings.mContactNormalCosMaxDeltaRotation).
        const int tiles = 40;
        const float size = 0.25f, half = size / 2f;
        float slope = MathF.Tan(15f * MathF.PI / 180f);
        var vertices = new Vector3[tiles * tiles * 4];
        var indices = new int[tiles * tiles * 6];
        int v = 0, k = 0;
        for (int i = 0; i < tiles; i++)
            for (int j = 0; j < tiles; j++)
            {
                float a = ((i * 5 + j * 7) % 12) * MathF.PI / 6f, ca = MathF.Cos(a), sa = MathF.Sin(a);
                float top = slope * half * (MathF.Abs(ca) + MathF.Abs(sa));
                int first = v;
                foreach ((float dx, float dy) in new[] { (-half, -half), (half, -half), (-half, half), (half, half) })
                    vertices[v++] = new Vector3(i * size + half + dx, j * size + half + dy, slope * (dx * ca + dy * sa) - top);
                indices[k++] = first; indices[k++] = first + 1; indices[k++] = first + 2;
                indices[k++] = first + 2; indices[k++] = first + 1; indices[k++] = first + 3;
            }
        BodyDesc d = BodyDesc.Default;
        d.Shape = t.B.CreateMeshShape(vertices, indices);
        d.Position = new Vector3(120f, 120f, 0f);
        t.B.CreateBody(d);
        BodyId car = t.Dynamic(t.B.CreateBoxShape(new Vector3(1f, 0.5f, 0.25f)), new Vector3(122f, 125f, 0.26f), wantsContacts: true);
        t.B.SetBodyFriction(car, 0.6f);
        t.B.SetBodySharedTurnFriction(car, true);

        int most = 0;
        for (int i = 0; i < 30; i++)
        {
            t.B.SetBodyLinearVelocity(car, new Vector3(8f, 0f, 0f));
            t.B.SetBodyAngularVelocity(car, new Vector3(0f, 0f, 1f));
            Step(t.B);
            most = Math.Max(most, t.B.SharedTurnStepContactsForTest(car));
            Assert.True(t.B.TryGetBodyState(car, out BodyState s) && JoltTestBackend.Finite(s), $"the box's state is not finite at step {i}");
            Assert.True(s.Position.Z > -0.5f, $"the box fell through the mesh at step {i} (z {s.Position.Z:0.00})");
        }

        Assert.True(most > VehicleContactSet.MaxManifolds, $"the box held at most {most} manifolds in one collision step: the case of many contacts was not reached");
        Assert.Equal(VehicleContactSet.MaxPoints, t.B.MostSharedTurnOthersForTest);
    }

    // How far a point in the box's own frame lies outside the underside of a box of the given half extents.
    private static float OutsideUnderside(Vector3 p, Vector3 half)
        => MathF.Max(MathF.Max(MathF.Abs(p.X) - half.X, MathF.Abs(p.Y) - half.Y), MathF.Abs(p.Z + half.Z));

    // Runs one collision step in which a box under the rule, cast (continuous collision on), falls at 30 m/s from 0.4 m
    // above what is under it: 0.67 m in the step, well past Jolt's cast threshold (0.75 x its inner radius of 0.25 m)
    // and starting further away than the narrow phase's speculative distance, so only the cast finds the hit. Returns how
    // many contact manifolds were reported in the step and the most points one had.
    private static (int manifolds, uint points) CastDown(JoltTestBackend t, BodyId box, float spin)
    {
        int manifolds = 0, points = 0;
        JoltPhysicsBackend.ManifoldSeenForTests = m =>
        {
            Interlocked.Increment(ref manifolds);
            for (int seen = Volatile.Read(ref points); (int)m.Points > seen; seen = Volatile.Read(ref points))
                Interlocked.CompareExchange(ref points, (int)m.Points, seen);
        };
        try
        {
            t.B.SetBodyLinearVelocity(box, new Vector3(0f, 0f, -30f));
            t.B.SetBodyAngularVelocity(box, new Vector3(0f, 0f, spin));
            Step(t.B);
        }
        finally
        {
            JoltPhysicsBackend.ManifoldSeenForTests = null;
        }
        return (manifolds, (uint)points);
    }

    private static BodyId CastBox(JoltTestBackend t, Vector3 half, Vector3 at, bool rule)
    {
        BodyId box = t.Dynamic(t.B.CreateBoxShape(half), at, wantsContacts: true);
        t.B.SetBodyFriction(box, 0.6f);
        t.B.SetBodyGravityFactor(box, 0f);
        t.B.SetBodyContinuousCollision(box, ContinuousCollision.On);
        t.B.SetBodySharedTurnFriction(box, rule);
        return box;
    }

    // A cast's hit is reported with the body where the cast started, while its points lie where the cast hit
    // (PhysicsSystem.cpp, JobFindCCDContacts: the manifold's base offset is the cast's start, its points the hit's;
    // the callback is given no fraction). Held in the vehicle's frame from there, those points would lie below the box
    // by its travel to the hit. The rule holds none of them, whether or not the box turns (Jolt steps a body's rotation
    // before it casts it, PhysicsSystem.cpp JobIntegrateVelocity, but not a rotation below 1e-6 rad, Body::AddRotationStep).
    // The box then rests on the ground, and the points held from those steps lie on its underside.
    [Theory]
    [InlineData(0f)]
    [InlineData(3f)]
    public void Step_UnderTheRule_ACastHit_HoldsNoPointOffsetByTheTravelToTheHit(float spin)
    {
        using var t = new JoltTestBackend(SettingsWith(1));
        t.Ground();
        var half = new Vector3(1f, 0.5f, 0.25f);
        BodyId car = CastBox(t, half, new Vector3(128f, 128f, 0.65f), rule: true);

        (int manifolds, _) = CastDown(t, car, spin);

        Assert.True(manifolds > 0, "no contact was reported in the step: the cast found no hit");
        Assert.True(t.B.TryGetBodyState(car, out BodyState s) && s.Position.Z > 0.2f,
                    $"the box was not stopped at the ground by the cast (z {s.Position.Z:0.000})");
        float worst = 0f;
        foreach (Vector3 p in t.B.SharedTurnPointsForTest(car))
            worst = MathF.Max(worst, OutsideUnderside(p, half));
        Assert.True(worst <= 0.05f, $"a point held from the cast's hit lies {worst:0.000} m off the box's underside");

        int seen = 0;
        for (int i = 0; i < 4; i++)
        {
            t.B.SetBodyLinearVelocity(car, Vector3.Zero);
            t.B.SetBodyAngularVelocity(car, new Vector3(0f, 0f, 1f));
            Step(t.B);
            foreach (Vector3 p in t.B.SharedTurnPointsForTest(car))
            {
                seen++;
                worst = MathF.Max(worst, OutsideUnderside(p, half));
            }
        }
        Assert.True(seen > 0, "the box resting on the ground held no contact point");
        Assert.True(worst <= 0.05f, $"a point held while the box rests on the ground lies {worst:0.000} m off its underside");
    }

    // A vehicle fast enough to be cast in every collision step (20 m/s over 1/45 s is 0.44 m, against Jolt's threshold of
    // 0.75 x its inner radius of 0.25 m) that drives and turns on flat ground still holds its narrow-phase contacts: they
    // are seen with the rotation it had at the start of the step, before Jolt turns it, and lie on its underside.
    [Theory]
    [InlineData(ContinuousCollision.On)]
    [InlineData(ContinuousCollision.WhenFast)]
    public void Step_UnderTheRule_FastEnoughToBeCast_HoldsItsGroundContactsWhileItTurns(ContinuousCollision mode)
    {
        using var t = new JoltTestBackend(SettingsWith(1));
        t.Ground();
        var half = new Vector3(1f, 0.5f, 0.25f);
        BodyId car = t.Dynamic(t.B.CreateBoxShape(half), new Vector3(100f, 128f, 0.26f), wantsContacts: true);
        t.B.SetBodyFriction(car, 0.6f);
        t.B.SetBodyContinuousCollision(car, mode);
        t.B.SetBodySharedTurnFriction(car, true);

        float worst = 0f;
        for (int i = 0; i < 8; i++)
        {
            t.B.SetBodyLinearVelocity(car, new Vector3(20f, 0f, 0f));
            t.B.SetBodyAngularVelocity(car, new Vector3(0f, 0f, 1f));
            Step(t.B);
            List<Vector3> points = t.B.SharedTurnPointsForTest(car);
            if (i >= 2)
                Assert.True(points.Count > 0, $"the fast car held no ground contact after step {i}");
            foreach (Vector3 p in points)
                worst = MathF.Max(worst, OutsideUnderside(p, half));
        }
        Assert.Equal(1, t.B.BodyMotionQualityForTest(car));   // LinearCast: Jolt casts it
        Assert.True(worst <= 0.05f, $"a point held from the fast car lies {worst:0.000} m off its underside");
    }

    // A cast's hit is not pruned to 4 points as the narrow phase's are (PhysicsSystem.cpp, JobFindCCDContacts: one
    // ManifoldBetweenTwoFaces). A square underside landing square on a pillar's top turned 45 degrees meets it in an
    // octagon, 8 points. Such a manifold is left to Jolt's rule: the box comes out of the step exactly as it does with
    // the rule off, and holds nothing.
    [Fact]
    public void Step_UnderTheRule_ACastHitOfMoreThanFourPoints_IsLeftToJolt()
    {
        var results = new BodyState[2];
        uint points = 0;
        for (int run = 0; run < 2; run++)
        {
            using var t = new JoltTestBackend(SettingsWith(1));
            BodyDesc d = BodyDesc.Default;
            d.Shape = t.B.CreateBoxShape(new Vector3(0.5f, 0.5f, 1f));
            d.Position = new Vector3(128f, 128f, -1f);
            d.Orientation = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, MathF.PI / 4f);
            t.B.CreateBody(d);
            BodyId car = CastBox(t, new Vector3(0.5f, 0.5f, 0.25f), new Vector3(128f, 128f, 0.65f), rule: run == 1);

            (int manifolds, uint most) = CastDown(t, car, 0f);

            Assert.True(manifolds > 0, "no contact was reported in the step: the cast found no hit");
            Assert.True(t.B.TryGetBodyState(car, out results[run]));
            if (run == 1)
            {
                points = most;
                Assert.Equal(0, t.B.SharedTurnContactsForTest(car));
            }
        }

        Assert.True(points > 4, $"the cast's hit had {points} points: the case of more than 4 was not reached");
        Assert.Equal(results[0].Position, results[1].Position);
        Assert.Equal(results[0].Orientation, results[1].Orientation);
        Assert.Equal(results[0].LinearVelocity, results[1].LinearVelocity);
        Assert.Equal(results[0].AngularVelocity, results[1].AngularVelocity);
    }
}
