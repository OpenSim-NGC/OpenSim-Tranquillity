/* Copyright (c) 2026 PlaySim contributors
 * SPDX-License-Identifier: MPL-2.0
 */

using OpenMetaverse;
using Xunit;

namespace OpenSim.Framework.Tests;

public class ReplacementCircuitTests
{
    [Theory]
    [InlineData(11u)]
    [InlineData(12u)]
    public void LateRemovalPreservesTheReplacement(uint nextCode)
    {
        var old = new AgentCircuitData { AgentID = UUID.Random(), circuitcode = 11, SessionID = UUID.Random() };
        var replacement = new AgentCircuitData { AgentID = old.AgentID, circuitcode = nextCode, SessionID = UUID.Random() };
        var circuits = new AgentCircuitManager();
        circuits.AddNewCircuit(old);
        circuits.AddNewCircuit(replacement);
        circuits.RemoveCircuit(old);
        Assert.Same(replacement, circuits.GetAgentCircuitData(old.AgentID));
        Assert.Same(replacement, circuits.GetAgentCircuitData(nextCode));
        if (nextCode != old.circuitcode)
            Assert.Null(circuits.GetAgentCircuitData(old.circuitcode));
        circuits.RemoveCircuit(replacement);
        Assert.Null(circuits.GetAgentCircuitData(old.AgentID));
    }
}
