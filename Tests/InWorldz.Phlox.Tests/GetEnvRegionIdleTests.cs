/* Copyright (c) 2026 Legion Builds
 *
 * This Source Code Form is subject to the terms of the Mozilla Public
 * License, v. 2.0. If a copy of the MPL was not distributed with this
 * file, You can obtain one at https://mozilla.org/MPL/2.0/.
 */

using Nini.Config;
using OpenMetaverse;
using OpenSim.Region.ScriptEngine.Shared.Api;
using OpenSim.Tests.Common;
using Xunit;

namespace InWorldz.Phlox.Tests;

/// <summary>
/// llGetEnv("region_idle") (SL wiki llGetEnv): "1" while the region is idle, "0" otherwise, in both engines.
/// </summary>
[Collection("phlox-yengine")]
public class GetEnvRegionIdleTests
{
    private readonly ITestOutputHelper _out;
    public GetEnvRegionIdleTests(ITestOutputHelper o) => _out = o;

    [Theory]
    [InlineData("idle", "1")]
    [InlineData("awake", "0")]
    [InlineData("woken", "0")]
    [InlineData("idle mode disabled", "0")]
    public void BothEnginesAnswerTheRegionsIdleState(string state, string expected)
    {
        var sceneConfig = new IniConfigSource();
        IConfig idle = sceneConfig.AddConfig("RegionIdle");
        idle.Set("Enabled", state != "idle mode disabled");
        idle.Set("IdleAfterSeconds", 60);

        using var h = new SchedulerHarness(withYEngine: true, sceneConfig: sceneConfig);
        long now = 1_000_000;
        h.Scene.IdleClock = () => now;
        h.Scene.EvaluateIdle();
        if (state != "awake") now += 60_000;
        h.Scene.EvaluateIdle();
        if (state == "woken") h.Scene.WakeFromIdle("test");
        Assert.Equal(state == "idle", h.Scene.IsIdle);

        var item = TaskInventoryHelpers.AddScript(h.Scene.AssetService, h.Prim, UUID.Random(), UUID.Random(), "yengine-api", "default { }");
        var yengine = new LSL_Api();
        yengine.Initialize(h.YEngine, h.Prim, item);

        h.RezScript("default { state_entry() { llSay(0, \"idle=\" + llGetEnv(\"region_idle\")); } }");
        h.PumpUntil(() => h.Said.Any(s => s.StartsWith("idle=")));
        _out.WriteLine(string.Join(" | ", h.Said));

        Assert.Equal(expected, (string)yengine.llGetEnv("region_idle"));
        Assert.Contains("idle=" + expected, h.Said);
    }
}
