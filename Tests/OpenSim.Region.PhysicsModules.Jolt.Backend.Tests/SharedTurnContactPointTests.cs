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
    }
}
