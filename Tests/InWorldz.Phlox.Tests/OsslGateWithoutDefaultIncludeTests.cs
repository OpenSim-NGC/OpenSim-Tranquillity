/* Copyright (c) 2026 Legion Builds
 *
 * This Source Code Form is subject to the terms of the Mozilla Public
 * License, v. 2.0. If a copy of the MPL was not distributed with this
 * file, You can obtain one at https://mozilla.org/MPL/2.0/.
 */

using System;
using System.IO;
using System.Linq;
using Nini.Config;
using OpenSim.Region.ScriptEngine.Shared.Api.Interfaces;
using Phlox.ScriptEngine;
using Xunit;

namespace InWorldz.Phlox.Tests;

/// <summary>
/// The [OSSL] section of the shipped RegionServer.ini.example with its osslDefaultEnable.ini include left out. Its
/// comment says what then happens: the os* functions stay on up to the VeryLow threat level, and AllowOSFunctions =
/// false is the switch that turns them off. These tests read the shipped file, so the comment and the gate cannot drift
/// apart. Parallel-safe: they read the source tree and build gates over in-memory configuration only.
/// </summary>
public class OsslGateWithoutDefaultIncludeTests
{
    private const string IncludeKey = "Include-osslDefaultEnable";

    private static string[] ShippedOsslSection()
    {
        string dir = AppContext.BaseDirectory;
        while (dir != null && !File.Exists(Path.Combine(dir, "Tranquillity.sln")))
            dir = Path.GetDirectoryName(dir);
        Assert.NotNull(dir);
        string ini = Path.Combine(dir, "Source", "OpenSim.Server.RegionServer", "AppData", "RegionServer.ini.example");
        return File.ReadLines(ini)
            .SkipWhile(l => l.Trim() != "[OSSL]")
            .TakeWhile((l, i) => i == 0 || !l.TrimStart().StartsWith('['))
            .ToArray();
    }

    [Fact]
    public void OsslGate_ShippedOsslSectionWithoutTheInclude_AllowsVeryLowAndRefusesHigher()
    {
        var source = new IniConfigSource(new StringReader(string.Join("\n", ShippedOsslSection())));
        IConfig ossl = source.Configs["OSSL"];
        Assert.Contains(IncludeKey, ossl.GetKeys());
        ossl.Remove(IncludeKey);
        Assert.Empty(ossl.GetKeys());

        var gate = new OsslGate(source);

        Assert.True(gate.Enabled);
        Assert.Equal(ThreatLevel.VeryLow, gate.MaxThreatLevel);
        Assert.Equal(string.Empty, gate.Test(ThreatLevel.VeryLow, "osGetGridName", null!, null!, null!));
        Assert.Contains("Allowed threat level is VeryLow",
            gate.Test(ThreatLevel.Low, "osGetSimulatorVersion", null!, null!, null!));
    }

    [Fact]
    public void ShippedOsslSectionComment_DescribesTheGateWithoutTheInclude()
    {
        string comment = string.Join(" ", ShippedOsslSection()
            .Select(l => l.Trim())
            .Where(l => l.StartsWith(";;", StringComparison.Ordinal))
            .Select(l => l.TrimStart(';').Trim()));

        Assert.Contains("VeryLow", comment);
        Assert.Contains("AllowOSFunctions = false", comment);
        Assert.DoesNotContain("the OSSL functions are disabled", comment);
    }
}
