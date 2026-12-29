/*
 * Copyright (c) 2025, Tranquillity - OpenSimulator NGC
 * Utopia Skye LLC
 *
 * This Source Code Form is subject to the terms of the
 * Mozilla Public License, v. 2.0. If a copy of the MPL was not distributed
 * with this file, You can obtain one at http://mozilla.org/MPL/2.0/.
 */

using System.Reflection;
using System.Xml;
using OpenMetaverse;
using OpenSim.Region.ScriptEngine.Yengine;
using OpenSim.Tests.Common;
using Xunit;

namespace InWorldz.Phlox.Tests;

/// <summary>
/// YEngine keeps a script's state in a .state file, and wrote the new state over the old one: the file was emptied
/// first, so a simulator that was killed, or a disk that filled, during the write left an empty or cut off file, and
/// the script started fresh. The new state is written beside it and takes its place when it is complete.
/// </summary>
public class YEngineStateFileWriteTests
{
    private const string Body =
        "integer n;\n" +
        "default {\n" +
        "    state_entry() { llSay(0, llGetScriptName() + \" ready\"); }\n" +
        "    touch_start(integer t) { ++n; llSay(0, llGetScriptName() + \" \" + (string)n); }\n" +
        "}\n";

    private static readonly TimeSpan Cap = TimeSpan.FromSeconds(60);

    private static UUID Start(SchedulerHarness h, string name)
    {
        UUID item = UUID.Random();
        TaskInventoryHelpers.AddScript(h.Scene.AssetService, h.Prim, item, UUID.Random(), name, Body);
        h.Prim.Inventory.CreateScriptInstance(item, 0, false, "YEngine", 0);
        h.Prim.ParentGroup.ResumeScripts();
        Assert.True(h.PumpUntil(() => h.Said.Contains(name + " ready"), Cap), name + " did not start");
        return item;
    }

    private static void Touch(SchedulerHarness h, UUID item, string says)
    {
        Assert.True(h.YEngine.PostScriptEvent(item, "touch_start", new object[] { 1 }));
        Assert.True(h.PumpUntil(() => h.Said.Contains(says), Cap), "not said: " + says);
    }

    private static string StateFile(SchedulerHarness h, UUID item)
        => XMRInstance.GetStateFileName((string)SavedStateRig.Field(h.YEngine, "m_ScriptBasePath"), item);

    private static Dictionary<UUID, XMRInstance> Instances(SchedulerHarness h)
        => (Dictionary<UUID, XMRInstance>)SavedStateRig.Field(h.YEngine, "m_InstancesDict");

    /// <summary>The save of every script, which runs every few minutes and when the region stops.</summary>
    private static void SaveAll(SchedulerHarness h)
        => typeof(Yengine).GetMethod("DoMaintenance", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(h.YEngine, new object[] { null, null });

    /// <summary>
    /// The last saved state stays whole until the new one is complete: a save that fails part way leaves it as it was.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ASaveThatFailsLeavesTheLastSavedState(bool stateBroughtByTheObject)
    {
        using var h = new SchedulerHarness(withYEngine: true);
        UUID item = Start(h, "counter");
        Touch(h, item, "counter 1");
        string brought = h.YEngine.GetXMLState(item);
        string file = StateFile(h, item);
        string before = File.ReadAllText(file);

        Touch(h, item, "counter 2");
        string other = brought.Replace("<Running>True", "<Running>False");
        Directory.CreateDirectory(file + ".part");   // the new state cannot be written
        if (stateBroughtByTheObject)
            Assert.ThrowsAny<Exception>(() => h.YEngine.SetXMLState(item, other));
        else
            SaveAll(h);
        Assert.Equal(before, File.ReadAllText(file));

        Directory.Delete(file + ".part");
        if (stateBroughtByTheObject)
            Assert.True(h.YEngine.SetXMLState(item, other));
        else
            SaveAll(h);
        Assert.NotEqual(before, File.ReadAllText(file));
        Assert.False(File.Exists(file + ".part"), "the unfinished file was left behind");
    }

    /// <summary>Does something when the state of the script has nearly been taken and is about to be written.</summary>
    private sealed class Meanwhile(Action act) : XmlDocument
    {
        public override XmlElement CreateElement(string prefix, string localName, string namespaceURI)
        {
            if (localName == "ExperienceKey")
                act();
            return base.CreateElement(prefix, localName, namespaceURI);
        }
    }

    /// <summary>A script that is removed while it is saved does not leave its state to one that comes back with its ID.</summary>
    [Fact]
    public void ASaveDoesNotBringBackTheFileOfARemovedScript()
    {
        using var h = new SchedulerHarness(withYEngine: true);
        UUID item = Start(h, "counter");
        Touch(h, item, "counter 1");
        h.YEngine.GetXMLState(item);
        string file = StateFile(h, item);
        Assert.True(File.Exists(file));

        bool removed = false;
        Instances(h)[item].GetExecutionState(new Meanwhile(() =>
        {
            h.YEngine.OnRemoveScript(0, item);
            removed = !File.Exists(file);
        }));

        Assert.True(removed);

        Assert.False(File.Exists(file), "the state of a removed script came back");
    }

    /// <summary>A script stands still while its state is taken, and runs again when that fails.</summary>
    [Fact]
    public void AScriptWhoseStateCannotBeTakenRunsOn()
    {
        using var h = new SchedulerHarness(withYEngine: true);
        UUID item = Start(h, "counter");

        Assert.Throws<InvalidOperationException>(() =>
            Instances(h)[item].GetExecutionState(new Meanwhile(() => throw new InvalidOperationException())));

        Assert.False(Instances(h)[item].suspendOnCheckRunHold);
        Touch(h, item, "counter 1");
    }

    /// <summary>The rest of the script goes also when its file cannot be deleted.</summary>
    [Fact]
    public void AFileThatCannotBeDeletedDoesNotKeepTheScript()
    {
        using var h = new SchedulerHarness(withYEngine: true);
        UUID item = Start(h, "counter");
        XMRInstance instance = Instances(h)[item];
        string file = StateFile(h, item);
        File.Delete(file);
        Directory.CreateDirectory(file);   // File.Delete refuses it
        List<UUID> removed = new();
        h.YEngine.OnScriptRemoved += id => removed.Add(id);
        try
        {
            h.YEngine.OnRemoveScript(0, item);
        }
        finally
        {
            Directory.Delete(file);
        }

        Assert.Equal(new[] { item }, removed);
        Assert.Null(instance.m_Part);
    }

    /// <summary>
    /// The save of all scripts works through a list: a script on it may be removed before its turn, or while its state
    /// is taken.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AScriptRemovedMeanwhileHoldsUpNoOtherSave(bool whileItsStateIsTaken)
    {
        using var h = new SchedulerHarness(withYEngine: true);
        UUID first = Start(h, "first");
        UUID second = Start(h, "second");
        string secondFile = StateFile(h, second);
        Assert.False(File.Exists(secondFile));
        // As its removal leaves it
        if (whileItsStateIsTaken)
            Instances(h)[first].m_ObjCode = null;
        else
            Instances(h)[first].m_Part = null;

        SaveAll(h);

        Assert.Contains("<ScriptState", File.ReadAllText(secondFile));
    }

    /// <summary>
    /// A state that cannot be written is still given to whoever carries it with the object, and the other scripts are
    /// saved. The error ended both.
    /// </summary>
    [Fact]
    public void AFileThatCannotBeWrittenHoldsUpNothingElse()
    {
        using var h = new SchedulerHarness(withYEngine: true);
        UUID first = Start(h, "first");
        UUID second = Start(h, "second");
        Touch(h, first, "first 1");
        Touch(h, second, "second 1");
        string firstFile = StateFile(h, first), secondFile = StateFile(h, second);
        Directory.CreateDirectory(firstFile);   // no file can be written here
        try
        {
            Assert.Contains("<ScriptState", h.YEngine.GetXMLState(first));
            SaveAll(h);
            Assert.Contains("<ScriptState", File.ReadAllText(secondFile));
            Assert.False(File.Exists(firstFile + ".part"), "the unfinished file was left behind");
        }
        finally
        {
            Directory.Delete(firstFile);
        }
    }
}
