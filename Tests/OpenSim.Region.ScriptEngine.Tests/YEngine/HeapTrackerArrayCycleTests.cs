/*
 * Copyright (c) 2026, Tranquillity - OpenSimulator NGC
 * Utopia Skye LLC
 *
 * This Source Code Form is subject to the terms of the
 * Mozilla Public License, v. 2.0. If a copy of the MPL was not distributed
 * with this file, You can obtain one at http://mozilla.org/MPL/2.0/.
 */

using System.Reflection;

namespace OpenSim.Region.ScriptEngine.Yengine.Tests;

/// <summary>
/// HeapTrackerObject.Size measures a reference-type array by measuring its elements. An array that is reached
/// again while measuring, such as one that contains itself, is counted once, so the measure always finishes,
/// including when script state holding such an array is restored by MigrateIn.
/// </summary>
public class HeapTrackerArrayCycleTests
{
    [Fact]
    public void Size_ArrayThatContainsItself_CountsItOnce()
    {
        object[] array = new object[2];
        array[0] = array;
        array[1] = "abc";

        int size = HeapTrackerObject.Size(array);

        Assert.Equal(3 * HeapTrackerObject.HT_CHAR, size);
    }

    [Fact]
    public void Size_ArraysThatContainEachOther_CountsEachOnce()
    {
        object[] first = new object[2];
        object[] second = new object[2];
        first[0] = second;
        first[1] = "ab";
        second[0] = first;
        second[1] = 7;

        int size = HeapTrackerObject.Size(first);

        Assert.Equal(2 * HeapTrackerObject.HT_CHAR + HeapTrackerObject.HT_INT, size);
    }

    [Fact]
    public void Size_NestedArrays_AddsElementSizes()
    {
        object[] inner = ["abcd", 1.5];
        object[] outer = [inner, "x"];

        int size = HeapTrackerObject.Size(outer);

        Assert.Equal(5 * HeapTrackerObject.HT_CHAR + HeapTrackerObject.HT_DOUB, size);
    }

    [Fact]
    public void MigrateIn_ObjectArrayThatContainsItself_Restores()
    {
        object[] array = new object[2];
        array[0] = array;
        array[1] = "abc";
        XMRInstance source = NewInstance();
        source.glblVars.iarObjects = [array];
        using MemoryStream stream = new();
        using (BinaryWriter writer = new(stream, System.Text.Encoding.UTF8, true))
            source.MigrateOut(writer);
        stream.Position = 0;
        XMRInstance target = NewInstance();

        using (BinaryReader reader = new(stream))
            target.MigrateIn(reader);

        object[] restored = Assert.IsType<object[]>(Assert.Single(target.glblVars.iarObjects));
        Assert.Same(restored, restored[0]);
        Assert.Equal(3 * HeapTrackerObject.HT_CHAR, target.glblVars.arraysHeapUse);
    }

    private static XMRInstance NewInstance()
    {
        XMRInstance instance = new();
        FieldInfo heapLimit = typeof(XMRInstAbstract).GetField("heapLimit", BindingFlags.Instance | BindingFlags.NonPublic)!;
        heapLimit.SetValue(instance, 65536);
        return instance;
    }
}
