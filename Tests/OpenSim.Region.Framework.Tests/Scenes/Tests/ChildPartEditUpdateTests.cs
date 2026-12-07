/*
 * Copyright (c) 2026, Tranquillity - OpenSimulator NGC
 * Utopia Skye LLC
 *
 * This Source Code Form is subject to the terms of the
 * Mozilla Public License, v. 2.0. If a copy of the MPL was not distributed
 * with this file, You can obtain one at http://mozilla.org/MPL/2.0/.
 */

using OpenMetaverse;
using OpenSim.Framework;
using OpenSim.Region.Framework.Scenes;
using OpenSim.Tests.Common;
using Xunit;

namespace OpenSim.Region.Framework.Tests.Scenes.Tests;

/// <summary>
/// SceneObjectGroup.doChangeObject for a child part (an edit of one linked prim). A move that also carries the
/// prim's unchanged rotation, as the viewer's position-and-rotation edit does, must still send the new offset
/// and mark the object changed.
/// </summary>
public class ChildPartEditUpdateTests
{
    private static (SceneObjectGroup group, SceneObjectPart child) LinkedObjectSeenByOneClient()
    {
        Scene scene = new SceneHelpers().SetupScene();
        SceneHelpers.AddScenePresence(scene, TestHelpers.ParseTail(0x1));
        SceneObjectGroup group = SceneHelpers.AddSceneObject(scene, 2, TestHelpers.ParseTail(0x2), "part", 0x100);
        SceneObjectPart child = group.Parts.First(p => p != group.RootPart);
        child.GetAndClearUpdateFlag();
        group.HasGroupChanged = false;
        return (group, child);
    }

    [Fact]
    public void DoChangeObject_ChildMoveWithUnchangedRotation_SendsTheNewOffset()
    {
        (SceneObjectGroup group, SceneObjectPart child) = LinkedObjectSeenByOneClient();
        Vector3 newOffset = child.OffsetPosition + new Vector3(0.5f, 0, 0);

        group.doChangeObject(child, new ObjectChangeData
        {
            change = ObjectChangeType.primPR,
            position = newOffset,
            rotation = child.RotationOffset
        });

        Assert.Equal(newOffset, child.OffsetPosition);
        Assert.True((child.UpdateFlag & PrimUpdateFlags.TerseUpdate) != 0,
            $"no terse update was scheduled for the moved child, update flag {child.UpdateFlag}");
        Assert.True(group.HasGroupChanged);
    }

    [Fact]
    public void DoChangeObject_ChildMoveAndRotate_SendsTheUpdate()
    {
        (SceneObjectGroup group, SceneObjectPart child) = LinkedObjectSeenByOneClient();
        Vector3 newOffset = child.OffsetPosition + new Vector3(0.5f, 0, 0);
        Quaternion newRotation = Quaternion.CreateFromEulers(0, 0, 0.5f);

        group.doChangeObject(child, new ObjectChangeData
        {
            change = ObjectChangeType.primPR,
            position = newOffset,
            rotation = newRotation
        });

        Assert.Equal(newOffset, child.OffsetPosition);
        Assert.Equal(newRotation, child.RotationOffset);
        Assert.True((child.UpdateFlag & PrimUpdateFlags.TerseUpdate) != 0);
        Assert.True(group.HasGroupChanged);
    }
}
