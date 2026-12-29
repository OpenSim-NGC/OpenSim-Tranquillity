/* Copyright (c) 2026 KanikaBreed
 *
 * This Source Code Form is subject to the terms of the Mozilla Public
 * License, v. 2.0. If a copy of the MPL was not distributed with this
 * file, You can obtain one at https://mozilla.org/MPL/2.0/.
 */

using OpenMetaverse;
using OpenSim.Framework;
using OpenSim.Region.Framework.Scenes;
using OpenSim.Region.Framework.Scenes.Serialization;
using OpenSim.Tests.Common;
using Xunit;
using PermissionMask = OpenSim.Framework.PermissionMask;

namespace InWorldz.Phlox.Tests;

/// <summary>
/// The permission to rez is asked for where the objects will be, not for the position a script gives: llRezObject puts
/// the centre of a linkset there, and its root next to it. Rezzing is allowed west of x = 100 here.
/// </summary>
[Collection("phlox-yengine")]
public class RezPermissionPositionTests : IDisposable
{
    private readonly SchedulerHarness h = new(withYEngine: true);
    private readonly List<(int Prims, float X)> _asked = new();
    private readonly UUID _owner;

    public RezPermissionPositionTests()
    {
        _owner = h.Prim.OwnerID;
        h.Prim.ParentGroup.AbsolutePosition = new Vector3(100, 110, 30);
        h.Scene.Permissions.OnBypassPermissions += () => false;
        h.Scene.Permissions.OnRezObject += (prims, _, pos) =>
        {
            lock (_asked)
                _asked.Add((prims, pos.X));
            return pos.X < 100;
        };
    }

    public void Dispose() => h.Dispose();

    private void AddItem(AssetBase asset)
    {
        h.Scene.AssetService.Store(asset);
        h.Prim.Inventory.AddInventoryItem(new TaskInventoryItem
        {
            Name = "child", AssetID = asset.FullID, ItemID = UUID.Random(), OwnerID = _owner,
            Type = (int)AssetType.Object, InvType = (int)InventoryType.Object,
            BasePermissions = (uint)PermissionMask.All, CurrentPermissions = (uint)(PermissionMask.All & ~PermissionMask.Copy)
        }, true);
    }

    // Two prims, the second 4 m east of the root: the centre is 2 m east of it
    private void AddLinkset()
    {
        SceneObjectGroup linkset = SceneHelpers.CreateSceneObject(2, _owner, "child", 0x500);
        linkset.Parts.First(p => !p.IsRoot).OffsetPosition = new Vector3(4, 0, 0);
        AddItem(AssetHelpers.CreateAsset(UUID.Random(), linkset));
    }

    // Two objects, the second 4 m east of the first
    private void AddTwoObjects()
    {
        SceneObjectGroup one = SceneHelpers.CreateSceneObject(1, _owner, "one", 0x600), two = SceneHelpers.CreateSceneObject(3, _owner, "two", 0x650);
        one.AbsolutePosition = new Vector3(50, 50, 30);
        two.AbsolutePosition = new Vector3(54, 50, 30);
        foreach (SceneObjectPart part in two.Parts)
            part.OffsetPosition = Vector3.Zero;
        AddItem(AssetHelpers.CreateAsset(UUID.Random(), new CoalescedSceneObjects(_owner, one, two)));
    }

    private List<SceneObjectGroup> Rez(bool yengine, string function, float x, int expected, string rotation = "ZERO_ROTATION")
    {
        string source = "default { state_entry() { " + function + "(\"child\", <" + x.ToString(System.Globalization.CultureInfo.InvariantCulture)
            + ", 110.0, 30.0>, ZERO_VECTOR, " + rotation + ", 0); llSay(0, \"done\"); } }";
        if (yengine)
            SchedulerHarnessYEngine.Rez(h, h.Prim, source);
        else
            h.RezScriptInto(h.Prim, source);

        // YEngine rezzes on another thread
        Assert.True(h.PumpUntil(() => h.Said.Contains("done") && (expected == 0 ? Refused() : Rezzed().Count >= expected), TimeSpan.FromSeconds(20)),
            "said: " + string.Join(" | ", h.Said));
        // Nothing may follow a refusal
        h.PumpUntil(() => false, TimeSpan.FromMilliseconds(200));
        return Rezzed();
    }

    private bool Refused()
    {
        lock (_asked)
            return _asked.Any(a => a.X >= 100);
    }

    private List<SceneObjectGroup> Rezzed() => h.Scene.GetSceneObjectGroups().Where(g => g.RezzerID == h.Prim.UUID).OrderBy(g => g.AbsolutePosition.X).ToList();

    private bool StillInTheRezzer => h.Prim.Inventory.GetInventoryItem("child") is not null;

    [Theory, InlineData(false), InlineData(true)]
    public void ALinksetWhoseRootWouldBeOnForbiddenLand_IsRefused_AndStaysInTheRezzer(bool yengine)
    {
        AddLinkset();

        // Turned around, the root is east of the centre
        Assert.Empty(Rez(yengine, "llRezObject", 99, 0, "<0.0, 0.0, 1.0, 0.0>"));
        Assert.True(StillInTheRezzer);
    }

    [Theory, InlineData(false), InlineData(true)]
    public void ALinksetWhoseRootWouldBeOnAllowedLand_IsRezzed(bool yengine)
    {
        AddLinkset();

        SceneObjectGroup rezzed = Assert.Single(Rez(yengine, "llRezObject", 101, 1));
        Assert.Equal(99f, rezzed.AbsolutePosition.X, 2);
        Assert.False(StillInTheRezzer);
    }

    [Theory]
    [InlineData(false, 99, true)]
    [InlineData(true, 99, true)]
    [InlineData(false, 101, false)]
    [InlineData(true, 101, false)]
    public void RezzedAtTheRoot_ThePositionGivenDecides(bool yengine, float x, bool allowed)
    {
        AddLinkset();

        int expected = allowed ? 1 : 0;
        Assert.Equal(expected, Rez(yengine, "llRezAtRoot", x, expected).Count);
        Assert.Equal(!allowed, StillInTheRezzer);
    }

    [Theory, InlineData(false), InlineData(true)]
    public void OneOfSeveralObjectsOnForbiddenLand_RefusesThemAll(bool yengine)
    {
        AddTwoObjects();

        Assert.Empty(Rez(yengine, "llRezAtRoot", 98, 0));
        Assert.True(StillInTheRezzer);
    }

    [Theory, InlineData(false), InlineData(true)]
    public void SeveralObjectsOnAllowedLand_AreRezzed(bool yengine)
    {
        AddTwoObjects();

        List<SceneObjectGroup> rezzed = Rez(yengine, "llRezAtRoot", 95, 2);
        Assert.Equal(new[] { 95f, 99f }, rezzed.Select(g => MathF.Round(g.AbsolutePosition.X, 2)));
        Assert.False(StillInTheRezzer);
        // Every position is asked about with the prims of them all: parcels can share one allowance
        Assert.All(_asked, a => Assert.Equal(4, a.Prims));
    }

    // Dragged out of an object's contents by a person: the rotation is the object's own
    [Theory, InlineData(99, false), InlineData(101, true)]
    public void WithoutARotation_TheObjectsOwnDecidesWhereTheRootIs(float x, bool allowed)
    {
        SceneObjectGroup linkset = SceneHelpers.CreateSceneObject(2, _owner, "child", 0x500);
        linkset.Parts.First(p => !p.IsRoot).OffsetPosition = new Vector3(allowed ? 4 : -4, 0, 0);
        AddItem(AssetHelpers.CreateAsset(UUID.Random(), linkset));

        List<SceneObjectGroup> rezzed = h.Scene.RezObject(h.Prim, h.Prim.Inventory.GetInventoryItem("child"), _owner, UUID.Zero,
            new Vector3(x, 110, 30), null, Vector3.Zero, 0, false, false, true);

        Assert.Equal(allowed, rezzed is not null);
        Assert.Equal(!allowed, StillInTheRezzer);
    }
}
