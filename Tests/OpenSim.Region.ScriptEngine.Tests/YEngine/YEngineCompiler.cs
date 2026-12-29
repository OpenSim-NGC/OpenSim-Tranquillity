/* Copyright (c) 2026 KanikaBreed
 *
 * This Source Code Form is subject to the terms of the Mozilla Public
 * License, v. 2.0. If a copy of the MPL was not distributed with this
 * file, You can obtain one at https://mozilla.org/MPL/2.0/.
 */

#nullable disable

using System.Reflection;
using Nini.Config;
using OpenSim.Tests.Common;

namespace OpenSim.Region.ScriptEngine.Yengine.Tests;

/// <summary>Runs a script through YEngine's compiler, as rezzing it does, without running the engine.</summary>
internal static class YEngineCompiler
{
    private static readonly object s_lock = new();
    private static bool s_ready;

    /// <summary>The compiler's errors: none for a script that compiles.</summary>
    public static List<string> Compile(string source)
    {
        lock (s_lock)
        {
            if (!s_ready)
                TellCompilerOfApis();
            s_ready = true;

            List<string> errors = [];
            TokenBegin tokens = TokenBegin.Construct("", null, (_, message) => errors.Add(message), source, out string hash);
            TokenScript script = tokens is null ? null : ScriptReduce.Reduce(tokens);
            using BinaryWriter code = new(new MemoryStream());
            if ((script is null || !ScriptCodeGen.CodeGen(script, code, hash)) && errors.Count == 0)
                errors.Add("not compiled");
            return errors;
        }
    }

    /// <summary>The errors of a script that says each of the constants.</summary>
    public static List<string> CompileUseOf(IEnumerable<string> constants) =>
        Compile("default { state_entry() {\n" + string.Concat(constants.Select(c => $"llOwnerSay((string){c});\n")) + "} }");

    // What the engine does for its first region: the compiler gets the functions and constants of every API
    private static void TellCompilerOfApis()
    {
        IConfigSource config = new IniConfigSource();
        config.AddConfig("YEngine").Set("Enabled", "false");
        Yengine engine = new();
        engine.Initialise(config);

        const BindingFlags any = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
        typeof(Yengine).GetField("m_Scene", any).SetValue(engine, new SceneHelpers().SetupScene());
        typeof(Yengine).GetMethod("OneTimeLateInitialization", any).Invoke(engine, null);
    }
}
