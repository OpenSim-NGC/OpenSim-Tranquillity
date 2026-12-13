/* Copyright (c) 2026 Legion Builds
 *
 * This Source Code Form is subject to the terms of the Mozilla Public
 * License, v. 2.0. If a copy of the MPL was not distributed with this
 * file, You can obtain one at https://mozilla.org/MPL/2.0/.
 */

using System.Collections;
using OpenMetaverse;
using OpenSim.Region.Framework.Interfaces;
using OpenSim.Tests.Common;
using Phlox.ScriptEngine;
using Xunit;

namespace InWorldz.Phlox.Tests;

/// <summary>
/// The script editor's Save waits for its compile (SceneObjectPartInventory.CreateScriptInstanceEr asks the engine's
/// GetScriptErrors, bounded by 15 s). The compile runs on its own thread, but the loader used to hand its result to the
/// waiting Save only from the scheduler thread, after the finished compile had been taken up there and the script
/// started. That thread runs at the lowest priority, so on a busy machine a compile that had long finished could still
/// leave the Save waiting until its limit ("timedout waiting for errors"). The compile thread now answers the editor
/// itself, the moment its compile ends.
///
/// <para>The harness pumps the scheduler only when a test does, so "the scheduler thread has not run since the compile
/// ended" is stated by not pumping, with the compile held by the loader's own hook until then. Static settings these
/// tests change (ErrorWaitTimeout, OwnerAlertGrace) put the class in the phlox-state collection.</para>
/// </summary>
[Collection("phlox-state")]
public class EditorAnswerNeedsNoSchedulerTests : IDisposable
{
    private readonly ITestOutputHelper _out;
    private static readonly TimeSpan Cap = TimeSpan.FromSeconds(60);

    public EditorAnswerNeedsNoSchedulerTests(ITestOutputHelper o)
    {
        _out = o;
        PhloxScriptLoader.ErrorWaitTimeout = TimeSpan.FromSeconds(5);   // a hang shows as the editor's timeout, not a 60 s wait
        PhloxScriptLoader.OwnerAlertGrace = TimeSpan.FromMilliseconds(300);
    }

    public void Dispose()
    {
        PhloxScriptLoader.ErrorWaitTimeout = TimeSpan.FromSeconds(15);
        PhloxScriptLoader.OwnerAlertGrace = TimeSpan.FromSeconds(2);
    }

    /// <summary>
    /// A Save as the region runs it, on its own caps thread: the item rezzed, then the editor's error query. The test
    /// thread pumps until the loader has handed the compile to its thread, then stops pumping.
    /// </summary>
    private ArrayList SaveWithoutPumpingAfterTheCompileStarts(SchedulerHarness h, string source, string marker)
    {
        var item = TaskInventoryHelpers.AddScript(h.Scene.AssetService, h.Prim, UUID.Random(), UUID.Random(),
            "saved" + Guid.NewGuid().ToString("N")[..6], source).ItemID;

        using var entered = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        ((PhloxScriptLoader)h.Loader).BeforeCompileForTest = text =>
        {
            if (!text.Contains(marker)) return;
            entered.Set();
            release.Wait(Cap);
        };

        ArrayList errors = null;
        using var answered = new ManualResetEventSlim();
        var caps = new Thread(() =>
        {
            h.Prim.Inventory.CreateScriptInstance(item, 0, false, h.Engine.Name, 1);
            errors = h.Prim.Inventory.GetScriptErrors(item);
            answered.Set();
        }) { IsBackground = true, Name = "test caps thread" };
        caps.Start();

        try { Assert.True(h.PumpUntil(() => entered.IsSet, Cap), "the compile did not start"); }
        finally { release.Set(); }

        // No pump from here: the compile thread finishes on its own; the scheduler thread has not run since.
        Assert.True(answered.Wait(Cap), "the editor was not answered");
        return errors;
    }

    [Fact]
    public void AFinishedCompileAnswersTheEditorWithoutTheSchedulerThread()
    {
        using var h = new SchedulerHarness();
        var errors = SaveWithoutPumpingAfterTheCompileStarts(h, "default { state_entry() { llSay(0, \"e1 start\"); } }", "e1 start");
        _out.WriteLine($"editor: [{string.Join(" | ", errors.Cast<object>())}]");
        Assert.Empty(errors);
    }

    [Fact]
    public void AFailedCompileAnswersTheEditorWithItsErrorsWithoutTheSchedulerThreadAndTheOwnerIsNotAlertedAgain()
    {
        using var h = new SchedulerHarness();
        var dialogs = RecordingDialogs.Create(out var rec);
        h.Scene.RegisterModuleInterface<IDialogModule>(dialogs);

        var errors = SaveWithoutPumpingAfterTheCompileStarts(h, "default\n{\n    state_entry()\n    {\n        llSay(0, \"e2 start\")\n    }\n}\n", "e2 start");
        _out.WriteLine($"editor: [{string.Join(" | ", errors.Cast<object>())}]");
        Assert.NotEmpty(errors);
        Assert.Matches(@"^\(6,4\) Error: ", (string)errors[0]!);

        // The scheduler thread now takes up the finished compile; the editor already has the errors, so no pop-up.
        h.PumpFor(TimeSpan.FromSeconds(1));   // longer than OwnerAlertGrace: the window in which a duplicate alert would arrive
        Assert.Empty(rec.Alerts);
    }
}
