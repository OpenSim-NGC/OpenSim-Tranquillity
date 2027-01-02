/* Copyright (c) 2026 Legion Builds
 *
 * This Source Code Form is subject to the terms of the Mozilla Public
 * License, v. 2.0. If a copy of the MPL was not distributed with this
 * file, You can obtain one at https://mozilla.org/MPL/2.0/.
 */

using System;
using System.Collections.Generic;
using System.Linq;
using OpenMetaverse;
using OpenSim.Framework;
using OpenSim.Region.Framework.Interfaces;
using OpenSim.Region.Framework.Scenes;
using OpenSim.Services.Interfaces;
using OpenSim.Tests.Common;
using Xunit;
using static InWorldz.Phlox.Tests.InventoryGivesRig;

namespace InWorldz.Phlox.Tests;

/// <summary>
/// osGiveLinkInventory and osGiveLinkInventoryList: llGiveInventory and llGiveInventoryList from one prim of the linkset.
/// The list form leaves out what cannot be given and gives the rest.
/// </summary>
// No test reaches a network service. Test grouping: no process-wide state, so the class runs in parallel.
public class OsslGiveLinkInventoryTests
{
    private const uint NoTransfer = (uint)(OpenSim.Framework.PermissionMask.Copy | OpenSim.Framework.PermissionMask.Modify);
    private const uint NoCopy = (uint)(OpenSim.Framework.PermissionMask.Transfer | OpenSim.Framework.PermissionMask.Modify);

    private static ScenePresence Present(InventoryGivesRig r, UUID id = default)
    {
        if (id.IsZero()) id = UUID.Random();
        UserAccountHelpers.CreateUserWithInventory(r.H.Scene, "Give", "Tester" + id.ToString().Substring(0, 8), id, "pw");
        return SceneHelpers.AddScenePresence(r.H.Scene, id);
    }

    private static SceneObjectPart Box(InventoryGivesRig r)
        => SceneHelpers.AddSceneObject(r.H.Scene, "box", r.H.Prim.OwnerID).RootPart;

    private static List<InventoryItemBase> Items(InventoryGivesRig r, UUID user, string folder)
        => (r.H.Scene.InventoryService.GetInventorySkeleton(user) ?? new List<InventoryFolderBase>())
            .Where(f => folder == null || f.Name == folder)
            .SelectMany(f => r.H.Scene.InventoryService.GetFolderItems(user, f.ID) ?? new List<InventoryItemBase>()).ToList();

    private static string[] Names(InventoryGivesRig r, UUID user, string folder = null)
        => Items(r, user, folder).Select(i => i.Name).OrderBy(n => n).ToArray();

    private static string[] In(SceneObjectPart part) => part.Inventory.GetInventoryItems().Select(i => i.Name).OrderBy(n => n).ToArray();

    private sealed class Mutes : IMuteListService
    {
        public UUID Muted;
        public Action Asked = () => { };
        public byte[] MuteListRequest(UUID agent, uint crc)
        {
            Asked();
            return Answer();
        }
        private byte[] Answer() => System.Text.Encoding.UTF8.GetBytes("1 " + Muted + " somebody|0\n");
        public bool UpdateMute(MuteData mute) => false;
        public bool RemoveMute(UUID agentID, UUID muteID, string muteName) => false;
    }

    [Fact]
    public void AnItemIsGivenFromTheLinkNamedAndOnlyAnAvatarsGiveWaits()
    {
        using var r = new InventoryGivesRig();
        var child = r.AddChild("child prim");
        var box = Box(r);
        var sp = Present(r);
        AddNotecard(r.H, r.H.Prim, "of the root");
        AddNotecard(r.H, child, "for the box");
        AddNotecard(r.H, child, "for the avatar");

        Assert.Equal(0, r.Accounted(a => { a.osGiveLinkInventory(2, box.UUID.ToString(), "for the box"); return null; }).Ms);
        Assert.Equal(3000, r.Accounted(a => { a.osGiveLinkInventory(2, sp.UUID.ToString(), "for the avatar"); return null; }).Ms);
        Assert.Equal(0, r.Accounted(a => { a.osGiveLinkInventory(2, box.UUID.ToString(), "of the root"); return null; }).Ms);

        Assert.Equal(new[] { "for the box" }, In(box));
        Assert.Equal(new[] { "for the avatar" }, Names(r, sp.UUID));
        Assert.Empty(r.Errors);
    }

    [Fact]
    public void AKeyALinkOrAnItemThatIsNotThereGivesNothingAndIsNoError()
    {
        using var r = new InventoryGivesRig();
        var child = r.AddChild("child prim");
        var box = Box(r);
        AddNotecard(r.H, child, "g");
        foreach (var (link, to, item) in new[]
                 {
                     (2, "not a key", "g"), (2, UUID.Zero.ToString(), "g"), (9, box.UUID.ToString(), "g"),
                     (-1, box.UUID.ToString(), "g"), (2, box.UUID.ToString(), "nothing"), (2, UUID.Random().ToString(), "g"),
                 })
        {
            Assert.Equal(0, r.Accounted(a => { a.osGiveLinkInventory(link, to, item); return null; }).Ms);
            Assert.Empty(r.Errors);
        }
        foreach (var (link, to) in new[] { (2, "not a key"), (2, UUID.Zero.ToString()), (9, box.UUID.ToString()), (-1, box.UUID.ToString()) })
        {
            Assert.Equal(0, r.Accounted(a => { a.osGiveLinkInventoryList(link, to, "f", L("g")); return null; }).Ms);
            Assert.Empty(r.Errors);
        }
        Assert.Equal(0, r.Accounted(a => { a.osGiveLinkInventoryList(2, box.UUID.ToString(), "f", L()); return null; }).Ms);
        Assert.Empty(r.Errors);
        Assert.Empty(In(box));
    }

    /// <summary>Unlike the iw list gives, which one bad item stops.</summary>
    [Fact]
    public void AListGiveToAnotherAvatarLeavesOutWhatCannotBeGivenAndGivesTheRest()
    {
        using var r = new InventoryGivesRig();
        var child = r.AddChild("child prim");
        var sp = Present(r);
        AddNotecard(r.H, child, "ok");
        var byKey = AddNotecard(r.H, child, "ok too");
        AddNotecard(r.H, child, "no copy").CurrentPermissions = NoCopy;
        AddNotecard(r.H, child, "no transfer").CurrentPermissions = NoTransfer;
        AddNotecard(r.H, r.H.Prim, "of the root");

        var list = L("no copy", "ok", "missing", "no transfer", "of the root", byKey.ItemID.ToString());
        Assert.Equal(3000, r.Accounted(a => { a.osGiveLinkInventoryList(2, sp.UUID.ToString(), "a folder", list); return null; }).Ms);

        Assert.Equal(new[] { "ok", "ok too" }, Names(r, sp.UUID, "a folder"));
        Assert.Equal(new[] { "ok", "ok too" }, Names(r, sp.UUID));
        Assert.Contains("no copy", In(child));   // a no-copy item would have left the prim
        Assert.Empty(r.Errors);
    }

    [Fact]
    public void TheOwnerAlsoGetsItemsThatMayNotBeTransferred()
    {
        using var r = new InventoryGivesRig();
        var sp = Present(r, r.H.Prim.OwnerID);
        foreach (var (name, perms) in new[] { ("no transfer", NoTransfer), ("no copy", NoCopy) })
        {
            var item = AddNotecard(r.H, r.H.Prim, name);
            item.OwnerID = r.H.Prim.OwnerID;
            item.CurrentPermissions = perms;
        }
        r.Accounted(a => { a.osGiveLinkInventoryList(1, sp.UUID.ToString(), "f", L("no transfer", "no copy")); return null; });
        Assert.Equal(new[] { "no transfer" }, Names(r, sp.UUID, "f"));
        Assert.Empty(r.Errors);
    }

    [Fact]
    public void AnItemTheAvatarMayNotHaveIsAnErrorAndWaitsForNothing()
    {
        using var r = new InventoryGivesRig();
        var sp = Present(r);
        AddNotecard(r.H, r.H.Prim, "no transfer").CurrentPermissions = NoTransfer;
        Assert.Equal(0, r.Accounted(a => { a.osGiveLinkInventory(1, sp.UUID.ToString(), "no transfer"); return null; }).Ms);
        Assert.Contains("Failed to give 'no transfer'", Assert.Single(r.Errors));
        Assert.Empty(Names(r, sp.UUID));
    }

    /// <summary>As upstream: a key is looked up as a key whatever its case, before any name, and each entry is given.</summary>
    [Fact]
    public void AListsKeysComeBeforeNamesAndAnEntryListedTwiceIsGivenTwice()
    {
        using var r = new InventoryGivesRig();
        var sp = Present(r);
        AddNotecard(r.H, r.H.Prim, "twice");
        var byKey = AddNotecard(r.H, r.H.Prim, "by key");
        AddNotecard(r.H, r.H.Prim, byKey.ItemID.ToString());   // named after the other's key
        r.Accounted(a => { a.osGiveLinkInventoryList(1, sp.UUID.ToString(), "f", L("twice", byKey.ItemID.ToString().ToUpperInvariant(), "twice")); return null; });
        Assert.Equal(new[] { "by key", "twice", "twice" }, Names(r, sp.UUID, "f"));
        r.Accounted(a => { a.osGiveLinkInventoryList(1, sp.UUID.ToString(), "g", L(byKey.ItemID.ToString())); return null; });
        Assert.Equal(new[] { "by key" }, Names(r, sp.UUID, "g"));
        Assert.Empty(r.Errors);
    }

    [Fact]
    public void AListIsNotGivenToAnAvatarWhoIsElsewhere()
    {
        using var r = new InventoryGivesRig();
        UUID away = UUID.Random();
        UserAccountHelpers.CreateUserWithInventory(r.H.Scene, "Away", "Tester", away, "pw");
        AddNotecard(r.H, r.H.Prim, "g");
        Assert.Equal(100, r.Accounted(a => { a.osGiveLinkInventoryList(1, away.ToString(), "f", L("g")); return null; }).Ms);
        Assert.Contains("destination not found", Assert.Single(r.Errors));
        Assert.Empty(Names(r, away));
    }

    [Fact]
    public void AListIsNotGivenToAnAvatarWhoLeavesMeanwhile()
    {
        using var r = new InventoryGivesRig();
        var sp = Present(r);
        AddNotecard(r.H, r.H.Prim, "g");
        r.H.Scene.RegisterModuleInterface<IMuteListService>(new Mutes { Asked = () => r.H.Scene.CloseAgent(sp.UUID, false) });
        Assert.Equal(100, r.Accounted(a => { a.osGiveLinkInventoryList(1, sp.UUID.ToString(), "f", L("g")); return null; }).Ms);
        Assert.Null(r.H.Scene.GetScenePresence(sp.UUID));
        Assert.Contains("Unable to give list", Assert.Single(r.Errors));
        Assert.Empty(Names(r, sp.UUID));
    }

    /// <summary>An entry that is no string names the item its LSL text names: 1.0 is "1.000000".</summary>
    [Fact]
    public void AListsNumbersAreReadAsLslWritesThem()
    {
        using var r = new InventoryGivesRig();
        var box = Box(r);
        foreach (string name in new[] { "1", "1.000000", "<1.000000, 2.000000, 3.000000>" }) AddNotecard(r.H, r.H.Prim, name);
        r.Accounted(a => { a.osGiveLinkInventoryList(1, box.UUID.ToString(), "f", L(1f, new Vector3(1, 2, 3))); return null; });
        Assert.Equal(new[] { "<1.000000, 2.000000, 3.000000>", "1.000000" }, In(box));
        Assert.Empty(r.Errors);
    }

    [Fact]
    public void AListGiveToAPrimWaitsATenthOfASecond()
    {
        using var r = new InventoryGivesRig();
        var box = Box(r);
        AddNotecard(r.H, r.H.Prim, "ok");
        AddNotecard(r.H, r.H.Prim, "no copy").CurrentPermissions = NoCopy;
        AddNotecard(r.H, r.H.Prim, "refused");
        r.H.Scene.Permissions.OnDoObjectInvToObjectInv += (item, from, to) => item.Name != "refused";
        Assert.Equal(100, r.Accounted(a => { a.osGiveLinkInventoryList(1, box.UUID.ToString(), "f", L("refused", "ok", "no copy")); return null; }).Ms);
        Assert.Equal(new[] { "ok" }, In(box));
        Assert.Empty(r.Errors);
        r.Accounted(a => { a.osGiveLinkInventoryList(1, box.UUID.ToString(), "f", L("refused")); return null; });
        Assert.Contains("no items found", Assert.Single(r.Errors));
    }

    [Fact]
    public void AListGiveWithNobodyToGiveToOrNothingToGiveSaysSo()
    {
        using var r = new InventoryGivesRig();
        var box = Box(r);
        AddNotecard(r.H, r.H.Prim, "g");
        Assert.Equal(100, r.Accounted(a => { a.osGiveLinkInventoryList(1, UUID.Random().ToString(), "f", L("g")); return null; }).Ms);
        Assert.Contains("destination not found", Assert.Single(r.Errors));
        Assert.Equal(100, r.Accounted(a => { a.osGiveLinkInventoryList(1, box.UUID.ToString(), "f", L("missing")); return null; }).Ms);
        Assert.Contains("no items found", Assert.Single(r.Errors));
        Assert.Empty(In(box));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AnAvatarWhoMutedTheOwnerGetsNothing(bool muted)
    {
        using var r = new InventoryGivesRig();
        var sp = Present(r);
        r.H.Scene.RegisterModuleInterface<IMuteListService>(new Mutes { Muted = muted ? r.H.Prim.OwnerID : UUID.Random() });
        AddNotecard(r.H, r.H.Prim, "one");
        AddNotecard(r.H, r.H.Prim, "listed");
        Assert.Equal(3000, r.Accounted(a => { a.osGiveLinkInventory(1, sp.UUID.ToString(), "one"); return null; }).Ms);
        Assert.Empty(r.Errors);
        Assert.Equal(3000, r.Accounted(a => { a.osGiveLinkInventoryList(1, sp.UUID.ToString(), "f", L("listed")); return null; }).Ms);
        Assert.Empty(r.Errors);
        Assert.Equal(muted ? Array.Empty<string>() : new[] { "listed", "one" }, Names(r, sp.UUID));
    }

    /// <summary>From a script, to an avatar (off the script thread) and to a prim, with the parameters in their order.</summary>
    [Fact]
    public void AScriptGivesBothWays()
    {
        using var r = new InventoryGivesRig();
        var child = r.AddChild("child prim");
        var box = Box(r);
        var sp = Present(r);
        foreach (string name in new[] { "a1", "a2", "b1", "b2" }) AddNotecard(r.H, child, name);
        r.H.RezScript($@"default {{ state_entry() {{
            osGiveLinkInventory(2, ""{box.UUID}"", ""b1"");
            osGiveLinkInventoryList(2, ""{box.UUID}"", ""f"", [""b2""]);
            osGiveLinkInventory(2, ""{sp.UUID}"", ""a1"");
            osGiveLinkInventoryList(2, ""{sp.UUID}"", ""a folder"", [""a2""]);
            llSay(0, ""done"");
        }} }}");
        r.WaitSaid("done");
        Assert.Equal(new[] { "b1", "b2" }, In(box));
        Assert.Equal(new[] { "a1", "a2" }, Names(r, sp.UUID));
        Assert.Equal(new[] { "a2" }, Names(r, sp.UUID, "a folder"));
        Assert.Empty(r.Errors);
    }

    /// <summary>As on YEngine, which does not count them among the unsafe functions.</summary>
    [Fact]
    public void ARegionWithOsslOffStillGives()
    {
        using var r = new InventoryGivesRig(configure: cfg => cfg.AddConfig("OSSL").Set("AllowOSFunctions", "false"));
        var box = Box(r);
        AddNotecard(r.H, r.H.Prim, "one");
        AddNotecard(r.H, r.H.Prim, "listed");
        r.H.RezScript($"default {{ state_entry() {{ osGiveLinkInventory(1, \"{box.UUID}\", \"one\"); osGiveLinkInventoryList(1, \"{box.UUID}\", \"f\", [\"listed\"]); llSay(0, \"done\"); }} }}");
        r.WaitSaid("done");
        Assert.Equal(new[] { "listed", "one" }, In(box));
        Assert.Empty(r.Errors);
    }
}
