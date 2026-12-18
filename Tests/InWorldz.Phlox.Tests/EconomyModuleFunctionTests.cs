/* Copyright (c) 2026 Covey Stores
 *
 * This Source Code Form is subject to the terms of the Mozilla Public
 * License, v. 2.0. If a copy of the MPL was not distributed with this
 * file, You can obtain one at https://mozilla.org/MPL/2.0/.
 */

using Nini.Config;
using OpenMetaverse;
using OpenSim.Framework;
using OpenSim.Region.Framework.Interfaces;
using OpenSim.Region.Framework.Scenes;
using Phlox.ScriptEngine;
using Xunit;

namespace InWorldz.Phlox.Tests;

/// <summary>
/// osGetEconomyModule: the name of the money module the region loaded, or an empty string when it has none. A region
/// loads one money module at start-up, so a script that reads this at rez, at reset and on CHANGED_REGION_START always
/// knows which currency its money() events and transfers use. Threat level None.
/// </summary>
// Each test builds its own harness and registers its own money module; nothing process-wide changes, so the class runs
// in parallel.
public class EconomyModuleFunctionTests
{
    private static LSLSystemAPI Api(SchedulerHarness h) => new LSLSystemAPI(h.Engine, h.Prim, h.Prim.LocalId, UUID.Random());

    // A money module that only has a name, as a region module does.
    internal sealed class NamedMoneyModule(string name) : IMoneyModule, INonSharedRegionModule
    {
        public string Name => name;
        public Type ReplaceableInterface => null;
        public void Initialise(IConfigSource source) { }
        public void Close() { }
        public void AddRegion(Scene scene) { }
        public void RemoveRegion(Scene scene) { }
        public void RegionLoaded(Scene scene) { }

        public bool ObjectGiveMoney(UUID objectID, UUID fromID, UUID toID, int amount, UUID txn, out string reason)
        {
            reason = string.Empty;
            return false;
        }

        public int GetBalance(UUID agentID) => 0;
        public bool UploadCovered(UUID agentID, int amount) => true;
        public bool AmountCovered(UUID agentID, int amount) => true;
        public void ApplyCharge(UUID agentID, int amount, MoneyTransactionType type, string extraData = "") { }
        public void ApplyUploadCharge(UUID agentID, int amount, string text) { }
        public void MoveMoney(UUID fromUser, UUID toUser, int amount, string text) { }
        public bool MoveMoney(UUID fromUser, UUID toUser, int amount, MoneyTransactionType type, string text) => false;
        public int UploadCharge => 0;
        public int GroupCreationCharge => 0;
        public event ObjectPaid OnObjectPaid { add { } remove { } }
    }

    [Fact]
    public void OsGetEconomyModule_WithAMoneyModule_ReturnsItsName()
    {
        using var h = new SchedulerHarness();
        h.Scene.RegisterModuleInterface<IMoneyModule>(new NamedMoneyModule("DTLNSLMoneyModule"));

        string name = Api(h).osGetEconomyModule();

        Assert.Equal("DTLNSLMoneyModule", name);
    }

    [Fact]
    public void OsGetEconomyModule_WithNoMoneyModule_ReturnsEmpty()
    {
        using var h = new SchedulerHarness();

        string name = Api(h).osGetEconomyModule();

        Assert.Equal(string.Empty, name);
    }

    [Fact]
    public void OsGetEconomyModule_CalledFromAScriptUnderTheDefaultConfig_SaysTheName()
    {
        using var h = new SchedulerHarness();
        h.Scene.RegisterModuleInterface<IMoneyModule>(new NamedMoneyModule("GloebitMoneyModule"));

        h.RezScript(@"default { state_entry() { llSay(0, ""economy="" + osGetEconomyModule()); llSay(0, ""done""); } }");
        h.PumpUntil(() => h.Said.Contains("done"));

        Assert.Contains("economy=GloebitMoneyModule", h.Said);
        Assert.DoesNotContain(h.SaidOn, s => s.Channel == 0x7FFFFFFF);
    }
}
