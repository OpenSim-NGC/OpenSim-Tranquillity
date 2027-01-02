/* Copyright (c) 2026 Legion Builds
 *
 * This Source Code Form is subject to the terms of the Mozilla Public
 * License, v. 2.0. If a copy of the MPL was not distributed with this
 * file, You can obtain one at https://mozilla.org/MPL/2.0/.
 */

using System.Reflection;
using Nini.Config;
using OpenMetaverse;
using OpenSim.Framework;
using OpenSim.Region.CoreModules.Framework.EntityTransfer;
using OpenSim.Region.CoreModules.Framework.InventoryAccess;
using OpenSim.Region.Framework.Scenes;
using OpenSim.Services.Interfaces;
using OpenSim.Tests.Common;
using Xunit;

namespace OpenSim.Region.CoreModules.Avatar.Attachments.Tests;

/// <summary>
/// How many objects an avatar may wear ([Attachments] MaxAttachments), and how many of them may be animated mesh
/// (MaxAnimatedAttachments).
/// </summary>
public class AttachmentLimitTests : OpenSimTestCase
{
    private const ushort MeshFlagsParam = 0x70;
    private static readonly byte[] Animated = { 1, 0, 0, 0 };

    /// <summary>Every user is a visitor from another grid.</summary>
    public class NobodyIsLocal : DispatchProxy
    {
        protected override object? Invoke(MethodInfo? method, object?[]? args)
            => method!.ReturnType == typeof(bool) ? false : null;
    }

    private readonly List<string> m_alerts = new();
    private Scene m_scene = null!;
    private ScenePresence m_sp = null!;

    private AttachmentsModule Region(string? limit = null, string? total = null)
    {
        IConfigSource config = new IniConfigSource();
        config.AddConfig("Modules").Set("InventoryAccessModule", "BasicInventoryAccessModule");
        IConfig attachments = config.AddConfig("Attachments");
        if (limit is not null)
            attachments.Set("MaxAnimatedAttachments", limit);
        if (total is not null)
            attachments.Set("MaxAttachments", total);
        var module = new AttachmentsModule();
        m_scene = new SceneHelpers().SetupScene();
        SceneHelpers.SetupSceneModules(m_scene, config, module, new BasicInventoryAccessModule());
        UserAccount user = UserAccountHelpers.CreateUserWithInventory(m_scene, 0x1);
        m_sp = SceneHelpers.AddScenePresence(m_scene, user.PrincipalID);
        ((TestClient)m_sp.ControllingClient).OnReceivedAgentAlertMessage += (text, _) => m_alerts.Add(text);
        return module;
    }

    private SceneObjectGroup Mesh(string name, bool animated, int prims = 1)
    {
        SceneObjectGroup so = SceneHelpers.CreateSceneObject(prims, m_sp.UUID, name, 0x10);
        foreach (SceneObjectPart part in so.Parts)
        {
            part.UUID = UUID.Random();
            part.Shape.SculptEntry = true;
            part.Shape.SculptType = (byte)SculptType.Mesh;
            part.Shape.SculptTexture = UUID.Random();
        }
        so.RootPart.Shape.AnimeshEnabled = animated;
        Assert.Equal(animated, so.IsAnimatedMesh);
        return so;
    }

    private SceneObjectGroup InWorld(string name, bool animated, int prims = 1)
    {
        SceneObjectGroup so = Mesh(name, animated, prims);
        Assert.True(m_scene.AddNewSceneObject(so, false));
        return so;
    }

    private bool Wear(SceneObjectGroup so, AttachmentPoint point = AttachmentPoint.Chest, bool append = true, bool arriving = false)
        => m_scene.AttachmentsModule.AttachObject(m_sp, so, (uint)point, false, false, append, UUID.Zero, arriving);

    private InventoryItemBase Item(string name, int tail, bool animated = true)
        => UserInventoryHelpers.AddInventoryItem(m_scene, Mesh(name, animated), tail, tail + 0x1000);

    [Theory]
    [InlineData(null, 3)]
    [InlineData("0", 0)]
    [InlineData("5", 5)]
    [InlineData("-1", 0)]
    [InlineData("100", 38)]
    public void TheNumberIsASetting(string? setting, int expected)
        => Assert.Equal(expected, Region(setting).MaxAnimatedAttachments);

    [Theory]
    [InlineData(null, null, 38, 3)]
    [InlineData("60", null, 60, 3)]
    [InlineData("60", "50", 60, 50)]
    [InlineData("2", null, 2, 2)]       // never more animated ones than objects
    [InlineData("0", "5", 0, 0)]
    [InlineData("-1", null, 0, 0)]
    [InlineData("1000", null, 255, 3)]
    public void TheTotalIsASetting(string? total, string? animated, int expected, int expectedAnimated)
    {
        AttachmentsModule module = Region(animated, total);
        Assert.Equal(expected, module.MaxAttachments);
        Assert.Equal(expectedAnimated, module.MaxAnimatedAttachments);
    }

    [Theory]
    [InlineData(null, 38)]
    [InlineData("0", 0)]
    [InlineData("2", 2)]
    [InlineData("40", 40)]
    public void OneMoreThanTheTotalIsRefused(string? setting, int limit)
    {
        Region(total: setting);
        for (int i = 0; i < limit; i++)
            Assert.True(Wear(InWorld("ring " + i, false)));
        Assert.Empty(m_alerts);

        SceneObjectGroup extra = InWorld("one too many", false);
        Assert.False(Wear(extra));

        Assert.False(extra.IsAttachment);
        Assert.Equal(limit, m_sp.GetAttachmentsCount());
        Assert.StartsWith($"The limit for worn objects in this region is {limit}. Refused: one too many", Assert.Single(m_alerts));
    }

    [Fact]
    public void AnObjectMayReplaceAnotherWhenTheTotalIsReached()
    {
        Region(total: "1");
        SceneObjectGroup first = InWorld("first", false), second = InWorld("second", false);
        Assert.True(Wear(first));

        // on another point it replaces nothing, and a temporary attachment (not from inventory) is not replaced
        Assert.False(Wear(second, AttachmentPoint.Spine, append: false));
        Assert.False(Wear(second, AttachmentPoint.Chest, append: false));
        first.FromItemID = UUID.Random();
        Assert.True(Wear(second, AttachmentPoint.Chest, append: false));

        Assert.Same(second, Assert.Single(m_sp.GetAttachments()));
    }

    /// <summary>From a region with a higher limit. Refused, the objects would be left lying in this one.</summary>
    [Fact]
    public void AnAvatarThatArrivesKeepsMoreThanTheTotal()
    {
        Region("1", "2");
        SceneObjectGroup mesh = InWorld("mesh", false);
        Assert.True(Wear(mesh, arriving: true));
        for (int i = 0; i < 3; i++)
            Assert.True(Wear(InWorld("ring " + i, false), arriving: true));
        Assert.Empty(m_alerts);
        Assert.False(Wear(InWorld("another", false)));
        Assert.Single(m_alerts);

        // one that is worn already takes no slot when it is switched to animated
        mesh.UpdateExtraParam(mesh.LocalId, MeshFlagsParam, true, Animated);
        Assert.True(mesh.IsAnimatedMesh);
        Assert.Single(m_alerts);
    }

    [Fact]
    public void AnItemOverTheTotalAtLoginCanBeWornLater()
    {
        Region(total: "1");
        InventoryItemBase first = Item("first", 0x20, false), second = Item("second", 0x21, false);
        m_sp.Appearance.SetAttachment((int)AttachmentPoint.Chest | 0x80, first.ID, first.AssetID);
        m_sp.Appearance.SetAttachment((int)AttachmentPoint.Spine | 0x80, second.ID, second.AssetID);

        m_scene.AttachmentsModule.RezAttachments(m_sp);

        SceneObjectGroup worn = Assert.Single(m_sp.GetAttachments());
        AvatarAttachment listed = Assert.Single(m_sp.Appearance.GetAttachments());
        Assert.Equal(worn.FromItemID, listed.ItemID);
        Assert.Single(m_alerts);
        Assert.Same(worn, Assert.Single(m_scene.GetSceneObjectGroups()));   // the refused one is not left in the region

        InventoryItemBase refused = listed.ItemID == first.ID ? second : first;
        Assert.NotNull(m_scene.InventoryService.GetItem(m_sp.UUID, refused.ID));
        m_scene.AttachmentsModule.DetachSingleAttachmentToInv(m_sp, worn);
        Assert.NotNull(m_scene.AttachmentsModule.RezSingleAttachmentFromInventory(m_sp, refused.ID, (uint)AttachmentPoint.Chest));
        Assert.Equal(refused.ID, Assert.Single(m_sp.GetAttachments()).FromItemID);
    }

    [Theory]
    [InlineData(null, 3)]
    [InlineData("0", 0)]
    [InlineData("1", 1)]
    public void OneMoreThanTheLimitIsRefused(string? setting, int limit)
    {
        Region(setting);
        for (int i = 0; i < limit; i++)
            Assert.True(Wear(InWorld("pet " + i, true)));
        Assert.Empty(m_alerts);

        SceneObjectGroup extra = InWorld("one too many", true);
        Assert.False(Wear(extra));

        Assert.False(extra.IsAttachment);
        Assert.Equal(limit, m_sp.GetAttachmentsCount());
        // the reason first: a long name is cut off
        Assert.StartsWith($"The limit for worn animated mesh objects in this region is {limit}. Refused: one too many", Assert.Single(m_alerts));
        // other objects have their own limit
        Assert.True(Wear(InWorld("shoes", false)));
    }

    [Fact]
    public void AnAnimatedObjectMayReplaceAnother()
    {
        Region("1");
        SceneObjectGroup first = InWorld("first", true), second = InWorld("second", true);
        Assert.True(Wear(first));

        // on another point it replaces nothing, and a temporary attachment (not from inventory) is not replaced
        Assert.False(Wear(second, AttachmentPoint.Spine, append: false));
        Assert.False(Wear(second, AttachmentPoint.Chest, append: false));
        first.FromItemID = UUID.Random();
        Assert.True(Wear(second, AttachmentPoint.Chest, append: false));

        Assert.Same(second, Assert.Single(m_sp.GetAttachments()));
    }

    [Fact]
    public void AnAvatarThatArrivesKeepsWhatItWears()
    {
        Region("1");
        Assert.True(Wear(InWorld("first", true), arriving: true));
        Assert.True(Wear(InWorld("second", true), arriving: true));
        Assert.Empty(m_alerts);

        Assert.False(Wear(InWorld("third", true)));
    }

    /// <summary>An attachment that another simulator sends by itself, not with the avatar's data.</summary>
    [Theory]
    [InlineData(false, "0", null)]
    [InlineData(true, "0", null)]
    [InlineData(false, null, "0")]
    [InlineData(true, null, "0")]
    public void AnAttachmentThatArrivesByItselfIsKept(bool hypergrid, string? animated, string? total)
    {
        Region(animated, total);
        EntityTransferModule transfer = hypergrid ? new HGEntityTransferModule() : new EntityTransferModule();
        IConfigSource config = new IniConfigSource();
        config.AddConfig("Modules").Set("EntityTransferModule", transfer.Name);
        m_scene.RegisterModuleInterface(DispatchProxy.Create<IUserManagement, NobodyIsLocal>());
        SceneHelpers.SetupSceneModules(m_scene, config, transfer);
        SceneObjectGroup so = Mesh("pet", true);
        so.RootPart.Shape.State = (byte)AttachmentPoint.Chest;
        Assert.True(so.IsAttachmentCheckFull());

        Assert.True(transfer.HandleIncomingSceneObject(so, Vector3.Zero));

        Assert.Same(so, Assert.Single(m_sp.GetAttachments()));
        Assert.True(so.IsAttachment);
        Assert.Empty(m_alerts);
    }

    /// <summary>The avatar leaves while its attachment is on the way: nothing is left in the region.</summary>
    [Fact]
    public void ARefusedObjectIsRemovedWhenTheAvatarHasLeft()
    {
        Region("0");
        InventoryItemBase item = Item("pet", 0x20);
        ((TestClient)m_sp.ControllingClient).OnReceivedAgentAlertMessage += (_, _) => m_sp.Appearance = null;

        Assert.Null(m_scene.AttachmentsModule.RezSingleAttachmentFromInventory(m_sp, item.ID, (uint)AttachmentPoint.Chest));

        Assert.Single(m_alerts);
        Assert.Empty(m_scene.GetSceneObjectGroups());
    }

    [Fact]
    public void AWornObjectIsNotSwitchedToAnimatedWithoutASlot()
    {
        Region("1");
        SceneObjectGroup worn = InWorld("worn", false, 2), pet = InWorld("pet", true), ground = InWorld("ground", false);
        Assert.True(Wear(worn));
        Assert.True(Wear(pet));

        worn.UpdateExtraParam(worn.LocalId, MeshFlagsParam, true, Animated);
        Assert.False(worn.IsAnimatedMesh);
        Assert.False(worn.RootPart.Shape.MeshFlagEntry);
        Assert.Contains("worn", Assert.Single(m_alerts));

        // an object on the ground, a child prim and an object that is animated already use no slot of their own
        ground.UpdateExtraParam(ground.LocalId, MeshFlagsParam, true, Animated);
        Assert.True(ground.IsAnimatedMesh);
        SceneObjectPart child = worn.Parts.Single(p => p != worn.RootPart);
        worn.UpdateExtraParam(child.LocalId, MeshFlagsParam, true, Animated);
        Assert.True(child.Shape.AnimeshEnabled);
        pet.UpdateExtraParam(pet.LocalId, MeshFlagsParam, true, Animated);
        Assert.True(pet.IsAnimatedMesh);
        Assert.Single(m_alerts);

        // and with the slot free again it is switched
        pet.UpdateExtraParam(pet.LocalId, MeshFlagsParam, false, Array.Empty<byte>());
        worn.UpdateExtraParam(worn.LocalId, MeshFlagsParam, true, Animated);
        Assert.True(worn.IsAnimatedMesh);
    }

    /// <summary>Viewers animate a linkset by its root's flag, also when the root is an ordinary prim and a child the mesh.</summary>
    [Fact]
    public void AMeshLinkedToAnOrdinaryRootCounts()
    {
        Region("0");
        SceneObjectGroup linkset = InWorld("linkset", false, 2);
        linkset.RootPart.Shape.SculptEntry = false;
        linkset.RootPart.Shape.SculptType = 0;
        Assert.True(Wear(linkset));

        linkset.UpdateExtraParam(linkset.LocalId, MeshFlagsParam, true, Animated);
        Assert.False(linkset.IsAnimatedMesh);

        m_scene.AttachmentsModule.DetachSingleAttachmentToInv(m_sp, linkset);
        SceneObjectGroup another = InWorld("another", false, 2);
        another.RootPart.Shape.SculptEntry = false;
        another.RootPart.Shape.SculptType = 0;
        another.UpdateExtraParam(another.LocalId, MeshFlagsParam, true, Animated);
        Assert.True(another.IsAnimatedMesh);
        Assert.False(Wear(another));
        Assert.Equal(2, m_alerts.Count);
    }

    /// <summary>The server ignores a request to wear an item that the appearance lists.</summary>
    [Fact]
    public void AnItemRefusedAtLoginCanBeWornLater()
    {
        Region("1");
        InventoryItemBase first = Item("first", 0x20), second = Item("second", 0x21);
        m_sp.Appearance.SetAttachment((int)AttachmentPoint.Chest | 0x80, first.ID, first.AssetID);
        m_sp.Appearance.SetAttachment((int)AttachmentPoint.Chest | 0x80, second.ID, second.AssetID);
        Assert.Equal(2, m_sp.Appearance.GetAttachments().Count);

        m_scene.AttachmentsModule.RezAttachments(m_sp);

        SceneObjectGroup worn = Assert.Single(m_sp.GetAttachments());
        Assert.Equal(first.ID, worn.FromItemID);
        Assert.Equal(first.ID, Assert.Single(m_sp.Appearance.GetAttachments()).ItemID);
        Assert.Contains("second", Assert.Single(m_alerts));
        Assert.Same(worn, Assert.Single(m_scene.GetSceneObjectGroups()));   // the refused one is not left in the region

        m_scene.AttachmentsModule.DetachSingleAttachmentToInv(m_sp, worn);
        Assert.NotNull(m_scene.AttachmentsModule.RezSingleAttachmentFromInventory(m_sp, second.ID, (uint)AttachmentPoint.Chest));
        Assert.Equal(second.ID, Assert.Single(m_sp.GetAttachments()).FromItemID);
    }
}
