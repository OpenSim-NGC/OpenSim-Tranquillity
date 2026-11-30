/* Copyright (c) 2026 Legion Builds
 *
 * This Source Code Form is subject to the terms of the Mozilla Public
 * License, v. 2.0. If a copy of the MPL was not distributed with this
 * file, You can obtain one at https://mozilla.org/MPL/2.0/.
 */

using OpenMetaverse;
using OpenSim.Region.PhysicsModules.Jolt.Harness;
using OpenSim.Region.PhysicsModules.SharedBase;
using Xunit;

namespace OpenSim.Region.PhysicsModules.Jolt.Tests;

/// <summary>
/// A flying avatar that has touched a surface below it and then flies off its edge keeps its height: flying holds the
/// avatar's altitude until it is asked to go up or down.
/// Jolt's character can pull an avatar down onto a floor within its step height when it leaves a surface it stood on
/// (CharacterVirtual's stick-to-floor), which is what keeps a walking avatar on a downward slope; the control here holds
/// that. Each case runs at an 11 Hz heartbeat with [Jolt] PhysicsStepRate 45 and with one physics step per heartbeat.
/// Serial with the other native tests: every run steps a real backend on the shared job pool.
/// </summary>
[Collection(JoltNativeSerial.Name)]
public class FlyingAvatarLedgeTests
{
    private const float Walk = 4.096f;          // ScenePresence's walk request at speed modifier 1
    private const float X = 170f, Y = 60f;      // the middle of the ledge
    private const float Half = 2f;              // the ledge is 4 x 4 m
    private const float Drop = 0.3f;            // its top above the ground: less than the avatar's 0.45 m step height
    private const double MoveAt = 0.5;

    private readonly record struct Point(double T, Vector3 Position, bool Colliding, bool Flying);

    private static RunResult Run(Scenario sc, double physicsHz, float? slope = null)
        => Harness.Harness.Run(sc, new HarnessOptions { RateHz = 11.0, PhysicsRateHz = physicsHz, SlopeDeg = slope, SimulatorAvatars = true });

    [Theory]
    [InlineData(45.0)]
    [InlineData(0.0)]
    public void A_flying_avatar_that_touched_a_ledge_keeps_its_height_when_it_flies_off_the_edge(double physicsHz)
    {
        // A fixed 4 x 4 m slab 0.3 m high on level ground; the avatar, flying, rests on it 1 m west of its middle and from
        // 0.5 s flies east at the walk request, over the edge and on above the ground 0.3 m lower.
        var trace = new List<Point>();
        var sc = new Scenario
        {
            Name = "flying-avatar-ledge",
            DefaultDuration = _ => 3f,
            Setup = r =>
            {
                float top = r.GroundAt(X, Y) + Drop;
                r.AddOtherBox(new Vector3(Half * 2f, Half * 2f, Drop), new Vector3(X, Y, top - Drop * 0.5f), Quaternion.Identity, false);
                r.AddAvatarAt(new Vector3(X - 1f, Y, top + r.AvatarStandHalf), true);
            },
            Input = r =>
            {
                if (r.Stage == 0 && r.Now >= MoveAt - 1e-9)
                {
                    r.Actor.TargetVelocity = new Vector3(Walk, 0f, 0f);
                    r.Stage = 1;
                }
                trace.Add(new Point(r.Now, r.Actor.Position, r.Actor.IsColliding, r.Actor.Flying));
            },
        };
        RunResult res = Run(sc, physicsHz);

        // It was resting on the slab when it set off (the case is about an avatar that has touched a surface), it kept flying,
        // and it got well past the edge.
        Assert.True(trace.Last(p => p.T < MoveAt).Colliding, $"{res.Name}: the avatar was not resting on the slab when it set off");
        Assert.True(trace.All(p => p.Flying), $"{res.Name}: the avatar stopped flying");
        Assert.True(trace[^1].Position.X > X + Half + 3f, $"{res.Name}: the avatar ended at x {trace[^1].Position.X:0.00}");

        // Off the edge it holds the height it flew at over the slab.
        float height = trace.Last(p => p.T < MoveAt).Position.Z;
        foreach (Point p in trace.Where(p => p.Position.X > X + Half))
            Assert.True(MathF.Abs(p.Position.Z - height) < 0.05f,
                $"{res.Name}: off the edge the flying avatar's height went from {height:0.000} to {p.Position.Z:0.000} at {p.T:0.00} s (x {p.Position.X:0.00})");
    }

    [Theory]
    [InlineData(45.0)]
    [InlineData(0.0)]
    public void A_walking_avatar_walking_down_a_slope_stays_on_it(double physicsHz)
    {
        // The control: on the 15 degree ramp, an avatar standing at y 80 walks south (downhill) from 0.5 s for 3.5 s,
        // about 11 m, still on the ramp, whose foot is at y 40. Without being drawn down onto the slope at each step it
        // would walk out into the air level and fall back.
        const float Slope = 15f;
        var trace = new List<Point>();
        var sc = new Scenario
        {
            Name = "walking-avatar-downhill",
            Slopes = new[] { Slope }, UsesSlope = true,
            DefaultDuration = _ => 4f,
            Setup = r => r.AddAvatarAt(new Vector3(128f, 80f, Course.HeightAt(80f, Slope) + r.AvatarStandHalf + 0.05f), false),
            Input = r =>
            {
                if (r.Stage == 0 && r.Now >= MoveAt - 1e-9)
                {
                    r.Actor.TargetVelocity = new Vector3(0f, -Walk, 0f);
                    r.Stage = 1;
                }
                trace.Add(new Point(r.Now, r.Actor.Position, r.Actor.IsColliding, r.Actor.Flying));
            },
        };
        RunResult res = Run(sc, physicsHz, Slope);

        // Standing, it rests at some height above the ramp; walking down, it keeps touching the ramp at every heartbeat and
        // stays at that height above it.
        Point standing = trace.Last(p => p.T < MoveAt);
        float above = standing.Position.Z - Course.HeightAt(standing.Position.Y, Slope);
        List<Point> walking = trace.Where(p => p.T >= MoveAt + 0.5).ToList();
        Assert.True(walking[^1].Position.Y < standing.Position.Y - 5f && walking[^1].Position.Y > Course.RampBottomY,
            $"{res.Name}: the avatar ended at y {walking[^1].Position.Y:0.00}");
        foreach (Point p in walking)
        {
            Assert.True(p.Colliding, $"{res.Name}: the avatar left the slope at {p.T:0.00} s (y {p.Position.Y:0.00})");
            float off = p.Position.Z - Course.HeightAt(p.Position.Y, Slope);
            Assert.True(MathF.Abs(off - above) < 0.05f, $"{res.Name}: at {p.T:0.00} s the avatar is {off:0.000} m above the slope, {above:0.000} standing");
        }
    }
}
