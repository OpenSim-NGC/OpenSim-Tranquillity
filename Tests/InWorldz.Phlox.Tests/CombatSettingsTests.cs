/* Copyright (c) 2026 Legion Builds
 *
 * This Source Code Form is subject to the terms of the Mozilla Public
 * License, v. 2.0. If a copy of the MPL was not distributed with this
 * file, You can obtain one at https://mozilla.org/MPL/2.0/.
 */

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using OpenMetaverse;
using OpenSim.Framework;
using OpenSim.Framework.Console;
using OpenSim.Region.CoreModules.Avatar.Combat.CombatModule;
using OpenSim.Region.CoreModules.Framework.EntityTransfer;
using OpenSim.Region.CoreModules.World.Land;
using OpenSim.Region.Framework.Interfaces;
using OpenSim.Region.Framework.Scenes;
using OpenSim.Region.PhysicsModules.SharedBase;
using OpenSim.Tests.Common;
using Xunit;

namespace InWorldz.Phlox.Tests;

/// <summary>
/// The region's Combat 2.0 settings (https://wiki.secondlife.com/wiki/LlGetEnv): what each does to damage and death,
/// what llGetEnv says, and the region console commands that change them.
/// </summary>
public class CombatSettingsTests
{
    private static readonly UUID Gun = UUID.Random();

    private static ScenePresence Vulnerable(SchedulerHarness h)
    {
        var sp = h.Scene.GetScenePresence(h.AddClient().AgentId);
        h.Scene.RegionInfo.RegionSettings.AllowDamage = true;
        sp.Invulnerable = false;
        return sp;
    }

    private static void Set(SchedulerHarness h, string name, string value)
        => Assert.True(h.Scene.CombatSettings.TrySet(name, value, out string error), error);

    private static void Hit(ScenePresence sp, float amount, UUID source = default, UUID owner = default)
        => sp.ApplyDamage(source.IsZero() ? Gun : source, owner, 0, amount, 0, true);

    private static void Shoot(SchedulerHarness h, ScenePresence sp, float damage, UUID gun)
    {
        var bullet = SceneHelpers.AddSceneObject(h.Scene, "bullet", UUID.Random());
        bullet.Damage = damage;
        bullet.RezzerID = gun;
        sp.PhysicsCollisionUpdate(new CollisionEventUpdate(new Dictionary<uint, ContactPoint>
            { { bullet.RootPart.LocalId, new ContactPoint(Vector3.Zero, Vector3.UnitZ, 0f) } }));
    }

    [Fact]
    public void WithNothingSetDamageAndRegenerationAreAsTheyWere()
    {
        using var h = new SchedulerHarness();
        var sp = Vulnerable(h);
        Assert.Equal(0.5f, sp.HealRate);
        Hit(sp, 60f);
        Hit(sp, 30f);
        Assert.Equal(10f, sp.Health);
    }

    [Fact]
    public void DamageLimitHoldsEachHitButNotAFallOrAHeal()
    {
        using var h = new SchedulerHarness();
        var sp = Vulnerable(h);
        Set(h, "damage_limit", "5");
        Hit(sp, 40f);
        Assert.Equal(95f, sp.Health);
        Shoot(h, sp, 40f, Gun);
        Assert.Equal(90f, sp.Health);
        // A fall: 0.01 * 30 * 30 = 9
        sp.PhysicsCollisionUpdate(new CollisionEventUpdate(new Dictionary<uint, ContactPoint>
            { { 0, new ContactPoint(Vector3.Zero, Vector3.UnitZ, 0f) { RelativeSpeed = -30f } } }));
        Assert.Equal(81f, sp.Health, 3);
        Hit(sp, -10f);
        Assert.Equal(91f, sp.Health, 3);
        sp.SetHealthAbsolute(Gun, UUID.Zero, 0, 50f);
        Assert.Equal(50f, sp.Health, 3);
    }

    [Fact]
    public void DamageLimitAlsoHoldsWhatOnDamageRaises()
    {
        using var h = new SchedulerHarness();
        var sp = Vulnerable(h);
        Set(h, "damage_limit", "5");
        h.Scene.EventManager.OnAvatarDamage += (_, batch) => batch[0].Amount = 80f;
        Hit(sp, 1f);
        Assert.Equal(95f, sp.Health);
    }

    /// <summary>Each source has its own allowance, and all the bullets of one gun share the gun's.</summary>
    [Fact]
    public void DamageThrottleHoldsEachSourceToItsRate()
    {
        using var h = new SchedulerHarness();
        var sp = Vulnerable(h);
        Set(h, "damage_throttle", "10");
        var time = System.Diagnostics.Stopwatch.StartNew();
        for (int i = 0; i < 5; i++) Shoot(h, sp, 10f, Gun);
        // 10 at once, then 10 a second, for as long as the shots took
        Assert.InRange(sp.Health, 89.9f - 10f * (float)time.Elapsed.TotalSeconds, 90f);

        float before = sp.Health;
        Hit(sp, 10f, UUID.Random());
        Assert.Equal(before - 10f, sp.Health, 3);

        Thread.Sleep(1100);
        before = sp.Health;
        Shoot(h, sp, 10f, Gun);
        Assert.Equal(before - 10f, sp.Health, 3);
    }

    /// <summary>llDamage takes any damage type, so the type does not make the damage a bullet's.</summary>
    [Fact]
    public void ObjectsOfOneRezzerThatDamageByScriptHaveTheirOwnAllowance()
    {
        using var h = new SchedulerHarness();
        var sp = Vulnerable(h);
        Set(h, "damage_throttle", "10");
        for (int i = 0; i < 3; i++)
        {
            var turret = SceneHelpers.AddSceneObject(h.Scene, "turret", UUID.Random());
            turret.RezzerID = Gun;
            sp.ApplyDamage(turret.UUID, turret.OwnerID, turret.LocalId, 10f, DamageEntry.TYPE_IMPACT, true);
        }
        Assert.Equal(70f, sp.Health, 3);
    }

    [Fact]
    public void WithoutAllowDamageAdjustOnDamageDoesNotRunAndFinalDamageDoes()
    {
        using var h = new SchedulerHarness();
        var sp = Vulnerable(h);
        Set(h, "allow_damage_adjust", "off");
        int before = 0, applied = 0;
        h.Scene.EventManager.OnAvatarDamage += (_, batch) => { before++; batch[0].Amount = 0f; };
        h.Scene.EventManager.OnAvatarDamageApplied += (_, _) => applied++;
        Hit(sp, 10f);
        Assert.Equal((0, 1, 90f), (before, applied, sp.Health));
    }

    [Fact]
    public void ForAWhileAfterDeathTheAvatarNeitherTakesNorDealsDamage()
    {
        using var h = new SchedulerHarness();
        var sp = Vulnerable(h);
        var other = Vulnerable(h);
        Set(h, "invulnerability_time", "3600");
        Hit(sp, 10f);
        Assert.Equal(90f, sp.Health);
        Hit(sp, 100f);
        Assert.Equal(0f, sp.Health);
        sp.Health = 100f;

        Hit(sp, 10f);
        Assert.Equal(100f, sp.Health);
        Hit(other, 10f, owner: sp.UUID);
        Assert.Equal(100f, other.Health);
        Hit(other, 10f);
        Assert.Equal(90f, other.Health);

        Set(h, "invulnerability_time", "0.05");
        Thread.Sleep(100);
        Hit(sp, 10f);
        Assert.Equal(90f, sp.Health);
    }

    [Fact]
    public void OnDamageCannotTurnHealingIntoDamageForARecoveringAvatar()
    {
        using var h = new SchedulerHarness();
        var sp = Vulnerable(h);
        Set(h, "invulnerability_time", "3600");
        Hit(sp, 200f);
        sp.Health = 100f;
        h.Scene.EventManager.OnAvatarDamage += (_, batch) => batch[0].Amount = 50f;

        Hit(sp, -1f);
        Assert.Equal(100f, sp.Health);
    }

    /// <summary>Two hits at once: the first kills the avatar while the second is still in on_damage.</summary>
    [Fact]
    public void AHitThatWasWaitingWhenTheAvatarDiedDoesNotLandAfterwards()
    {
        using var h = new SchedulerHarness();
        var sp = Vulnerable(h);
        Set(h, "invulnerability_time", "3600");
        int calls = 0, applied = 0;
        h.Scene.EventManager.OnAvatarDamage += (_, _) =>
        {
            if (++calls > 1)
                return;
            Hit(sp, 200f);
            sp.Health = 100f;   // as the combat module restores it
        };
        h.Scene.EventManager.OnAvatarDamageApplied += (_, _) => applied++;

        Hit(sp, 30f);
        Assert.Equal(100f, sp.Health);
        Assert.Equal(1, applied);
    }

    [Fact]
    public void HealthRegenRateReachesAvatarsAlreadyHereAndNewOnes()
    {
        using var h = new SchedulerHarness();
        var here = Vulnerable(h);
        var child = Vulnerable(h);
        child.IsChildAgent = true;   // the avatar is next door; it keeps this presence when it walks in
        Set(h, "health_regen_rate", "2.5");
        Assert.Equal(2.5f, here.HealRate);
        Assert.Equal(2.5f, child.HealRate);
        Assert.Equal(2.5f, Vulnerable(h).HealRate);
        Assert.True(h.Scene.CombatSettings.Unset("health_regen_rate"));
        Assert.Equal(0.5f, here.HealRate);
    }

    /// <summary>A region with land and teleports; the telehub is at 200, 50 and the parcel's landing point at 40, 60.</summary>
    private static SchedulerHarness RegionWithDeath(EntityTransferModule etm = null)
    {
        etm ??= new EntityTransferModule();
        var h = new SchedulerHarness(cfg => cfg.AddConfig("Modules").Set("EntityTransferModule", etm.Name));
        var lmm = new LandManagementModule();
        SceneHelpers.SetupSceneModules(h.Scene, h.Config, lmm, etm, new CombatModule());
        lmm.EventManagerOnNoLandDataFromStorage();
        return h;
    }

    private static void AddLandingPoint(SchedulerHarness h)
        => h.Scene.LandChannel.GetLandObject(100f, 100f).LandData.UserLocation = new Vector3(40, 60, 30);

    private static void AddTelehub(SchedulerHarness h)
    {
        var hub = SceneHelpers.AddSceneObject(h.Scene, "hub", UUID.Random());
        hub.AbsolutePosition = new Vector3(200, 50, 30);
        h.Scene.RegionInfo.RegionSettings.TelehubObject = hub.UUID;
    }

    [Theory]
    [InlineData("1", 40f, 60f)]
    [InlineData("2", 200f, 50f)]
    public void DeathActionSendsTheAvatarToTheLandingPointOrTheTelehub(string action, float x, float y)
    {
        using var h = RegionWithDeath();
        AddLandingPoint(h);
        AddTelehub(h);
        var sp = Vulnerable(h);
        Set(h, "death_action", action);

        Hit(sp, 200f);

        Assert.Equal(100f, sp.Health);
        Assert.Equal(x, sp.AbsolutePosition.X, 1);
        Assert.Equal(y, sp.AbsolutePosition.Y, 1);
    }

    /// <summary>Where residents may not teleport directly, the region still sends its dead where death_action says.</summary>
    [Theory]
    [InlineData("1", 40f, 60f)]
    [InlineData("2", 200f, 50f)]
    public void DeathActionDoesNotDependOnTheRulesForDirectTeleports(string action, float x, float y)
    {
        using var h = RegionWithDeath();
        AddLandingPoint(h);
        AddTelehub(h);
        h.Scene.RegionInfo.EstateSettings.AllowDirectTeleport = false;
        h.Scene.Permissions.OnIsAdministrator += _ => false;   // without a permissions module everyone is a god, whom nothing holds
        var sp = Vulnerable(h);
        sp.AbsolutePosition = new Vector3(48, 60, 30);   // nearer to the landing point than the telehub is
        Set(h, "death_action", action);

        Hit(sp, 200f);

        Assert.Equal(x, sp.AbsolutePosition.X, 1);
        Assert.Equal(y, sp.AbsolutePosition.Y, 1);
        Assert.Equal(default, sp.TeleportFlags & Constants.TeleportFlags.ForceRedirect);
    }

    private sealed class CountsTripsHome : EntityTransferModule
    {
        public int Trips;
        public override bool TeleportHome(UUID id, IClientAPI client) { Trips++; return true; }
    }

    [Theory]
    [InlineData("0", true)]
    [InlineData("1", false)]
    [InlineData("2", false)]
    public void DeathSendsTheAvatarHomeByDefaultAndWhereThereIsNowhereElse(string action, bool elsewhere)
    {
        var etm = new CountsTripsHome();
        using var h = RegionWithDeath(etm);
        if (elsewhere)
        {
            AddLandingPoint(h);
            AddTelehub(h);
        }
        var sp = Vulnerable(h);
        Set(h, "death_action", action);

        Hit(sp, 200f);

        Assert.Equal(1, etm.Trips);
    }

    [Theory]
    [InlineData("on", 100f)]
    [InlineData("off", 0f)]
    public void DeathActionNoneLeavesTheAvatarThereAndRestoreHealthDecidesItsHealth(string restore, float health)
    {
        using var h = RegionWithDeath();
        AddLandingPoint(h);
        AddTelehub(h);
        var sp = Vulnerable(h);
        Vector3 place = sp.AbsolutePosition;
        Set(h, "death_action", "3");
        Set(h, "restore_health", restore);

        Hit(sp, 200f);

        Assert.Equal(health, sp.Health);
        Assert.Equal(place, sp.AbsolutePosition);
    }

    [Theory]
    [InlineData("damage_limit", "-1")]
    [InlineData("damage_limit", "NaN")]
    [InlineData("damage_limit", "lots")]
    [InlineData("death_action", "4")]
    [InlineData("death_action", "1.5")]
    [InlineData("restore_health", "2")]
    [InlineData("health_regen_rate", "101")]
    [InlineData("no_such_setting", "1")]
    public void ABadValueIsRefusedAndChangesNothing(string name, string value)
    {
        using var h = new SchedulerHarness();
        string before = h.Scene.CombatSettings.GetText(name);
        Assert.False(h.Scene.CombatSettings.TrySet(name, value, out string error));
        Assert.Contains(name, error);
        Assert.Equal(before, h.Scene.CombatSettings.GetText(name));
    }

    [Fact]
    public void LlGetEnvGivesTheSettings()
    {
        using var h = new SchedulerHarness();
        Set(h, "damage_limit", "12.5");
        Set(h, "death_action", "2");
        h.RezScript(@"default { state_entry() {
            list l = [""allow_damage_adjust"", ""restrict_combat_log"", ""restore_health"", ""invulnerability_time"",
                ""damage_throttle"", ""damage_limit"", ""health_regen_rate"", ""death_action"", ""no_such_key""];
            integer i; string s;
            for (i = 0; i < 9; i++) s += llGetEnv(llList2String(l, i)) + ""|"";
            llSay(0, ""env "" + s);
        } }");
        h.PumpUntil(() => h.Said.Any(s => s.StartsWith("env")), TimeSpan.FromSeconds(20));
        Assert.Contains("env 1|0|1|0|0|12.5|0.5|2||", h.Said);
    }

    [Fact]
    public void RestrictCombatLogStopsScriptsOnTheCombatChannelOnly()
    {
        using var h = new SchedulerHarness();
        Set(h, "restrict_combat_log", "on");
        h.RezScript(@"default { state_entry() {
            llRegionSay(COMBAT_CHANNEL, ""no1""); llSay(COMBAT_CHANNEL, ""no2""); llShout(COMBAT_CHANNEL, ""no3""); llWhisper(COMBAT_CHANNEL, ""no4"");
            llRegionSay(5, ""yes""); llSay(0, ""done"");
        } }");
        h.PumpUntil(() => h.Said.Contains("done"), TimeSpan.FromSeconds(20));
        Assert.Contains("yes", h.Said);
        Assert.DoesNotContain(h.Said, s => s.StartsWith("no"));

        Set(h, "restrict_combat_log", "off");
        h.RezScript(@"default { state_entry() { llRegionSay(COMBAT_CHANNEL, ""kill""); llSay(0, ""done2""); } }");
        h.PumpUntil(() => h.Said.Contains("done2"), TimeSpan.FromSeconds(20));
        Assert.Contains((CombatSettings.CombatChannel, "kill"), h.SaidOn);
    }

    /// <summary>Resolves commands as RegionConsoleModule does, and keeps what it answers.</summary>
    private sealed class FakeRegionConsole : IRegionConsole
    {
        private readonly Commands m_commands = new();
        public readonly List<string> Output = new();
        public event ConsoleMessage OnConsoleMessage { add { } remove { } }
        public bool RunCommand(string command, UUID invokerID)
            => m_commands.Resolve(Parser.Parse(command).Append(invokerID.ToString()).ToArray()).Length > 0;
        public void SendConsoleOutput(UUID agentID, string message) => Output.Add(message);
        public void AddCommand(string module, bool shared, string command, string help, string longhelp, CommandDelegate fn)
            => m_commands.AddCommand(module, shared, command, help, longhelp, fn);
    }

    [Fact]
    public void TheRegionConsoleSetsGetsAndUnsets()
    {
        using var h = new SchedulerHarness();
        var console = new FakeRegionConsole();
        h.Scene.RegisterModuleInterface<IRegionConsole>(console);
        SceneHelpers.SetupSceneModules(h.Scene, h.Config, new CombatModule());

        string Ask(string command)
        {
            console.Output.Clear();
            Assert.True(console.RunCommand(command, UUID.Random()), "not a command: " + command);
            return Assert.Single(console.Output);
        }

        Assert.Equal("damage_throttle = 0", Ask("get damage_throttle"));
        Assert.Equal("damage_throttle = 25", Ask("set damage_throttle 25"));
        Assert.Equal(25f, h.Scene.CombatSettings.DamageThrottle);
        Assert.Contains("must be", Ask("set damage_throttle fast"));
        Assert.StartsWith("Usage", Ask("set damage_throttle"));
        Assert.Equal("damage_throttle = 25", Ask("get damage_throttle"));
        Assert.Equal("damage_throttle = 0", Ask("unset damage_throttle"));
        Assert.Equal("allow_damage_adjust = 0", Ask("set allow_damage_adjust off"));
    }
}

/// <summary>Alone: every scene another test sets up meanwhile (SceneHelpers) puts its own console in the process's one place.</summary>
[CollectionDefinition(nameof(CombatConsoleCollection), DisableParallelization = true)]
public class CombatConsoleCollection { }

[Collection(nameof(CombatConsoleCollection))]
public class CombatConsoleTests
{
    /// <summary>A simulator console that runs commands and keeps the output.</summary>
    private sealed class FakeSimulatorConsole : MockConsole, ICommandConsole
    {
        private readonly Commands m_commands = new();
        public readonly List<string> Lines = new();
        ICommands ICommandConsole.Commands => m_commands;
        void IConsole.Output(string format, params object[] components) => Lines.Add(string.Format(format, components));
        public void Run(string command) => m_commands.Resolve(Parser.Parse(command));
    }

    [Fact]
    public void ARegionThatWasRemovedNoLongerAnswersTheSimulatorConsole()
    {
        ICommandConsole before = MainConsole.Instance;
        try
        {
            using var old = new SchedulerHarness();
            using var now = new SchedulerHarness();
            var console = new FakeSimulatorConsole();
            MainConsole.Instance = console;
            var module = new CombatModule();
            module.AddRegion(old.Scene);
            module.RegionLoaded(old.Scene);
            module.RemoveRegion(old.Scene);
            module.AddRegion(now.Scene);
            module.RegionLoaded(now.Scene);

            console.Run("combat set damage_limit 5");

            Assert.EndsWith("damage_limit = 5", Assert.Single(console.Lines));
            Assert.Equal(0f, old.Scene.CombatSettings.DamageLimit);
            Assert.Equal(5f, now.Scene.CombatSettings.DamageLimit);
        }
        finally
        {
            MainConsole.Instance = before;
        }
    }
}
