/* Copyright (c) 2026 Legion Builds
 *
 * This Source Code Form is subject to the terms of the Mozilla Public
 * License, v. 2.0. If a copy of the MPL was not distributed with this
 * file, You can obtain one at https://mozilla.org/MPL/2.0/.
 */

using System.Runtime.InteropServices;

namespace OpenSim.Region.PhysicsModules.Jolt.Tests;

/// <summary>
/// The processor the tests run on, for the test output. The stock Jolt native gives the same figures run after run on one
/// processor, but an Intel and an AMD processor give different figures for the same chaotic scene (the CI runners are a mix
/// of both), so a statistic printed without the processor cannot be compared with another run's.
/// </summary>
internal static class RunnerCpu
{
    private static readonly Lazy<string> Text = new(Read);

    /// <summary>The processor's model name, the architecture, the logical processor count and the operating system.</summary>
    public static string Description => Text.Value;

    private static string Read()
    {
        string model = null;
        try
        {
            if (OperatingSystem.IsLinux() && File.Exists("/proc/cpuinfo"))
                model = File.ReadLines("/proc/cpuinfo")
                            .Where(l => l.StartsWith("model name", StringComparison.Ordinal))
                            .Select(l => l[(l.IndexOf(':') + 1)..].Trim())
                            .FirstOrDefault();
            else if (OperatingSystem.IsWindows())
                model = Microsoft.Win32.Registry.GetValue(@"HKEY_LOCAL_MACHINE\HARDWARE\DESCRIPTION\System\CentralProcessor\0",
                                                          "ProcessorNameString", null) as string;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            model = null;
        }
        if (string.IsNullOrWhiteSpace(model))
            model = "model not readable";
        return $"{model.Trim()} | {RuntimeInformation.ProcessArchitecture} | {Environment.ProcessorCount} logical | {RuntimeInformation.OSDescription}";
    }
}
