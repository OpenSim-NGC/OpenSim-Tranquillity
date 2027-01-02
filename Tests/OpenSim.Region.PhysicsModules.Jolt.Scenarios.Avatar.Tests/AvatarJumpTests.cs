/* Copyright (c) 2026 Legion Builds
 *
 * This Source Code Form is subject to the terms of the Mozilla Public
 * License, v. 2.0. If a copy of the MPL was not distributed with this
 * file, You can obtain one at https://mozilla.org/MPL/2.0/.
 */

using Nini.Config;
using OpenMetaverse;
using OpenSim.Framework;
using OpenSim.Region.PhysicsModules.Jolt.Harness;
using OpenSim.Region.PhysicsModules.SharedBase;
using Xunit;

namespace OpenSim.Region.PhysicsModules.Jolt.Tests;

/// <summary>
/// An avatar's jump follows the path its launch speed gives under constant gravity, at every heartbeat rate.
/// Serial with the other native tests: every run steps a real backend on the shared job pool.
/// </summary>
[Collection(JoltNativeSerial.Name)]
public class AvatarJumpTests
{
    private const float LaunchSpeed = 9.4f;        // ScenePresence.JumpSpeed
    private const float Gravity = 9.80665f;

    [Theory]
    [InlineData(11.0)]
    [InlineData(22.5)]
    [InlineData(45.0)]
    [InlineData(90.0)]
    public void A_jump_follows_its_launch_speed_at_any_rate(double rate)
    {
        RunResult r = Harness.Harness.Run(Harness.Harness.Find("avatar-jump"), new HarnessOptions { RateHz = rate });
        // The jump is pressed at the first heartbeat at or after 1 s and launches with that step.
        double launch = Math.Ceiling(1.0 * rate - 1e-9) / rate;
        float z0 = r.Samples.Last(s => s.T <= launch + 1e-9).Position.Z;
        float peak = LaunchSpeed * LaunchSpeed / (2f * Gravity);   // 4.5 m

        foreach (Sample s in r.Samples)
        {
            double t = s.T - launch;
            if (t <= 0 || t >= 2 * LaunchSpeed / Gravity - 0.05)
                continue;   // before the jump, or about to land
            float expected = z0 + (float)(LaunchSpeed * t - 0.5 * Gravity * t * t);
            Assert.True(Math.Abs(s.Position.Z - expected) < 0.002f, $"{rate} Hz, {t:0.000} s after launch: z {s.Position.Z:0.0000}, the path gives {expected:0.0000}");
        }

        // The highest sample is the peak, short of it only by where the samples fall around the top (at most
        // g * dt^2 / 8: 6 mm at 11 Hz).
        float slack = (float)(Gravity / (8 * rate * rate)) + 0.001f;
        Assert.InRange(r.Summary.PeakRise, peak - slack, peak + 0.001f);
    }

    /// <summary>
    /// The speed handed to AvatarJump is the one the avatar leaves the ground with, standing, walking or running, unless
    /// [Jolt] AvatarJumpSpeed sets one.
    /// </summary>
    [Theory]
    [InlineData(0f, false, null, 9.4f)]
    [InlineData(4.096f, false, null, 9.4f)]
    [InlineData(4.096f, true, null, 9.4f)]
    [InlineData(4.096f, false, "0", 9.4f)]
    [InlineData(4.096f, false, "5", 5f)]
    public void A_jump_is_as_high_standing_walking_and_running(float walk, bool run, string? setting, float speed)
    {
        const float ground = 20f, heartbeat = 1f / 11f;
        var config = new IniConfigSource();
        IConfig startup = config.AddConfig("Startup");
        startup.Set("physics", "Jolt");
        startup.Set("meshing", "Meshmerizer");
        IConfig jolt = config.AddConfig("Jolt");
        if (setting != null)
            jolt.Set("AvatarJumpSpeed", setting);
        var scene = new JoltScene();
        scene.Initialise(config);
        var heights = new float[256 * 256];
        Array.Fill(heights, ground);
        scene.InitialiseWithoutScene("Test Region", 256, 256, heights, 20f, heartbeat);
        try
        {
            PhysicsActor av = scene.AddAvatar(99u, "Test User", new Vector3(100f, 128f, ground + 1f), Run.AvatarSize, 0f, false);
            av.SetAlwaysRun = run;
            for (int i = 0; i < 11; i++)
                scene.Simulate(heartbeat);
            av.TargetVelocity = new Vector3(walk, 0f, 0f);
            for (int i = 0; i < 11; i++)
                scene.Simulate(heartbeat);

            float z0 = av.Position.Z, top = z0;
            av.AvatarJump(9.4f);
            for (int i = 0; i < 33; i++)
            {
                av.TargetVelocity = new Vector3(walk, 0f, 0f);
                scene.Simulate(heartbeat);
                top = MathF.Max(top, av.Position.Z);
            }
            float height = speed * speed / (2f * Gravity);
            Assert.InRange(top - z0, height - 0.05f, height + 0.05f);
            Assert.InRange(av.Position.Z - z0, -0.02f, 0.02f);
        }
        finally { scene.Dispose(); }
    }
}
