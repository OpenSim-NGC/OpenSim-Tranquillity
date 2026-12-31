/* Copyright (c) 2026 OpenSimulator NGC contributors
 *
 * This Source Code Form is subject to the terms of the Mozilla Public
 * License, v. 2.0. If a copy of the MPL was not distributed with this
 * file, You can obtain one at https://mozilla.org/MPL/2.0/.
 */

using System.Reflection;
using Nini.Config;
using OpenMetaverse;
using OpenSim.Framework;
using OpenSim.Region.CoreModules.Framework.InventoryAccess;
using OpenSim.Region.Framework.Scenes;
using OpenSim.Region.ScriptEngine.Shared.Api;
using OpenSim.Region.ScriptEngine.Shared.ScriptBase;
using OpenSim.Services.Interfaces;
using OpenSim.Tests.Common;
using Xunit;

namespace OpenSim.Region.ScriptEngine.Shared.Tests;

public class OwnershipTransferTests
{
    public class RefusingStore : DispatchProxy
    {
        public object Backend = null!;
        public string Method = "";
        public object Failure = null!;
        public int Refusals;
        public int Skip;

        protected override object? Invoke(MethodInfo? method, object?[]? args)
        {
            if (method!.Name != Method || Skip-- > 0) return method.Invoke(Backend, args);
            Refusals++;
            return Failure;
        }

        public static RefusingStore Install<T>(Scene scene, T backend, string field, string method, object failure) where T : class
        {
            T service = Create<T, RefusingStore>();
            var proxy = (RefusingStore)(object)service;
            proxy.Backend = backend;
            proxy.Method = method;
            proxy.Failure = failure;
            typeof(Scene).GetField(field, BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(scene, service);
            return proxy;
        }
    }

    private sealed class Rig
    {
        public Scene Scene = null!;
        public SceneObjectGroup Group = null!;
        public ScriptBaseClass Script = null!;
        public UUID Owner, Recipient;
        public ScenePresence Presence = null!;
        public readonly List<(UUID Object, int Channel, string[] Buttons)> Dialogs = new();
        public readonly List<string> Errors = new();

        public static Rig Create(bool hasInventory = true)
        {
            var r = new Rig { Owner = UUID.Random(), Recipient = UUID.Random() };
            r.Scene = new SceneHelpers().SetupScene();
            var config = new IniConfigSource();
            config.AddConfig("XEngine").Set("Enabled", true);
            config.AddConfig("Modules").Set("InventoryAccessModule", "BasicInventoryAccessModule");
            SceneHelpers.SetupSceneModules(r.Scene, config, new BasicInventoryAccessModule());
            if (hasInventory)
                UserAccountHelpers.CreateUserWithInventory(r.Scene, "Transfer", "Recipient", r.Recipient, "pw");
            r.Presence = SceneHelpers.AddScenePresence(r.Scene, r.Recipient);
            ((TestClient)r.Presence.ControllingClient).OnReceivedDialog +=
                (obj, _, ch, buttons) => r.Dialogs.Add((obj, ch, buttons));
            r.Group = SceneHelpers.AddSceneObject(r.Scene, "parcel box", r.Owner);
            var engine = new MockScriptEngine();
            engine.Initialise(config);
            engine.AddRegion(r.Scene);
            var api = new LSL_Api();
            api.Initialize(engine, r.Group.RootPart, new TaskInventoryItem());
            r.Script = new ScriptBaseClass();
            r.Script.ApiTypeLSL(api);
            return r;
        }

        public int Transfer(int flags, UUID? to = null, LSL_Types.list? options = null) =>
            Script.llTransferOwnership((to ?? Recipient).ToString(), flags, options ?? new LSL_Types.list()).value;

        public void Answer(string button, UUID? from = null, int? channel = null)
        {
            IClientAPI client = from is { } other && other != Recipient
                ? SceneHelpers.AddScenePresence(Scene, other).ControllingClient
                : Presence.ControllingClient;
            Scene.EventManager.TriggerOnChatFromClient(client, new OSChatMessage
            {
                Channel = channel ?? Dialogs[^1].Channel, Message = button, Sender = client,
                SenderUUID = client.AgentId, Type = ChatTypeEnum.Region, Scene = Scene
            });
        }

        public List<InventoryItemBase> Items()
        {
            var folder = Scene.InventoryService.GetFolderForType(Recipient, FolderType.Object);
            return Scene.InventoryService.GetFolderItems(Recipient, folder.ID)
                .Where(item => item.Name == Group.Name).ToList();
        }
    }

    [Theory]
    [InlineData(0)]
    [InlineData(2)]
    [InlineData(4)]
    public void NothingChangesUntilTheRecipientAccepts(int flags)
    {
        var r = Rig.Create();
        Assert.Equal(0, r.Transfer(flags));

        // Offered, not given.
        var dialog = Assert.Single(r.Dialogs);
        Assert.Equal(r.Group.UUID, dialog.Object);
        Assert.True(dialog.Channel < 0);
        Assert.Equal(new[] { ScriptedOwnershipTransfer.AcceptLabel, ScriptedOwnershipTransfer.DeclineLabel }, dialog.Buttons);
        Assert.Equal(r.Owner, r.Group.OwnerID);
        Assert.NotNull(r.Scene.GetSceneObjectGroup(r.Group.UUID));
        Assert.Empty(r.Items());

        // Somebody else answering does nothing; the offer still stands.
        r.Answer(ScriptedOwnershipTransfer.AcceptLabel, from: UUID.Random());
        Assert.Equal(r.Owner, r.Group.OwnerID);
        Assert.Empty(r.Items());

        r.Answer(ScriptedOwnershipTransfer.AcceptLabel);
        Assert.Equal(flags == 2, r.Scene.GetSceneObjectGroup(r.Group.UUID) == null);
        Assert.Equal(flags == 0 ? r.Recipient : r.Owner, r.Group.OwnerID);
        if (flags == 0)
            Assert.Empty(r.Items());
        else
        {
            var item = Assert.Single(r.Items());
            Assert.Equal(r.Recipient, item.Owner);
            Assert.NotNull(r.Scene.AssetService.Get(item.AssetID.ToString()));
        }

        // An offer is answered once.
        r.Answer(ScriptedOwnershipTransfer.AcceptLabel);
        Assert.Equal(flags == 0 ? 0 : 1, r.Items().Count);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(2)]
    [InlineData(4)]
    public void DecliningLeavesEverythingAsItWas(int flags)
    {
        var r = Rig.Create();
        Assert.Equal(0, r.Transfer(flags));
        r.Answer(ScriptedOwnershipTransfer.DeclineLabel);
        r.Answer(ScriptedOwnershipTransfer.AcceptLabel, channel: r.Dialogs[0].Channel);
        Assert.Equal(r.Owner, r.Group.OwnerID);
        Assert.NotNull(r.Scene.GetSceneObjectGroup(r.Group.UUID));
        Assert.Empty(r.Items());
    }

    [Fact]
    public void AnObjectHasOneOfferAtATimeAndAResidentAFew()
    {
        var r = Rig.Create();
        Assert.Equal(0, r.Transfer(4));
        Assert.Equal(ScriptBaseClass.TRANSFER_THROTTLE, r.Transfer(4));
        Assert.Single(r.Dialogs);
        r.Answer(ScriptedOwnershipTransfer.DeclineLabel);
        Assert.Equal(0, r.Transfer(4));

        var others = Enumerable.Range(0, ScriptedOwnershipTransfer.MaxOffersPerRecipient)
            .Select(i => SceneHelpers.AddSceneObject(r.Scene, "box " + i, r.Owner)).ToList();
        int answered = 0;
        foreach (var other in others)
        {
            var api = new LSL_Api();
            var engine = new MockScriptEngine();
            engine.Initialise(new IniConfigSource());
            engine.AddRegion(r.Scene);
            api.Initialize(engine, other.RootPart, new TaskInventoryItem());
            if (api.llTransferOwnership(r.Recipient.ToString(), 4, new LSL_Types.list()).value == ScriptBaseClass.TRANSFER_THROTTLE)
                answered++;
        }
        // One offer is already open for this resident, so the last one is refused.
        Assert.Equal(1, answered);
    }

    [Theory]
    [InlineData("no-transfer", 0, ScriptBaseClass.TRANSFER_NO_PERMS)]
    [InlineData("no-transfer", 2, ScriptBaseClass.TRANSFER_NO_PERMS)]
    [InlineData("no-copy", 4, ScriptBaseClass.TRANSFER_NO_PERMS)]
    [InlineData("attachment", 0, ScriptBaseClass.TRANSFER_NO_ATTACHMENT)]
    [InlineData("options", 0, ScriptBaseClass.TRANSFER_BAD_OPTS)]
    [InlineData("flags", 6, ScriptBaseClass.TRANSFER_BAD_OPTS)]
    [InlineData("missing", 0, ScriptBaseClass.TRANSFER_NO_TARGET)]
    [InlineData("child", 0, ScriptBaseClass.TRANSFER_NO_TARGET)]
    public void RefusedCallsOfferNothing(string reason, int flags, int expected)
    {
        var r = Rig.Create();
        UUID to = r.Recipient;
        LSL_Types.list? options = null;
        switch (reason)
        {
            case "no-transfer":
                foreach (var part in r.Group.Parts) part.OwnerMask &= ~(uint)OpenSim.Framework.PermissionMask.Transfer;
                r.Group.InvalidateEffectivePerms();
                break;
            case "no-copy":
                foreach (var part in r.Group.Parts) part.OwnerMask &= ~(uint)OpenSim.Framework.PermissionMask.Copy;
                r.Group.InvalidateEffectivePerms();
                break;
            case "attachment":
                r.Group.IsAttachment = true;
                break;
            case "options":
                options = new LSL_Types.list(1);
                break;
            case "missing":
                to = UUID.Random();
                break;
            case "child":
                r.Presence.IsChildAgent = true;
                break;
        }
        Assert.Equal(expected, r.Transfer(flags, to, options));
        Assert.Empty(r.Dialogs);
        Assert.Equal(r.Owner, r.Group.OwnerID);
    }

    [Theory]
    [InlineData("item")]
    [InlineData("asset")]
    public void AStoreFailureAfterAcceptingKeepsTheObject(string refuse)
    {
        var r = Rig.Create();
        RefusingStore store = refuse == "item"
            ? RefusingStore.Install(r.Scene, r.Scene.InventoryService, "m_InventoryService", nameof(IInventoryService.AddItem), false)
            : RefusingStore.Install(r.Scene, r.Scene.AssetService, "m_AssetService", nameof(IAssetService.Store), UUID.ZeroString);
        Assert.Equal(0, r.Transfer(2));
        r.Answer(ScriptedOwnershipTransfer.AcceptLabel);
        Assert.True(store.Refusals > 0);
        Assert.NotNull(r.Scene.GetSceneObjectGroup(r.Group.UUID));
        Assert.Equal(r.Owner, r.Group.OwnerID);
    }

    [Fact]
    public void FailedAttachmentStoreLeavesDurableObjectInPlace()
    {
        var r = Rig.Create();
        var attachments = new OpenSim.Region.CoreModules.Avatar.Attachments.AttachmentsModule();
        SceneHelpers.SetupSceneModules(r.Scene, new IniConfigSource(), attachments);
        var group = SceneHelpers.AddSceneObject(r.Scene, "wear", r.Recipient);
        group.AttachToBackup();
        var position = group.AbsolutePosition;
        var store = RefusingStore.Install(r.Scene, r.Scene.InventoryService, "m_InventoryService", nameof(IInventoryService.AddItem), false);

        Assert.False(attachments.AttachObject(r.Presence, group, 1, false, true, false, UUID.Zero));
        Assert.True(store.Refusals > 0);
        Assert.Same(group, r.Scene.GetSceneObjectGroup(group.UUID));
        Assert.True(group.Backup);
        Assert.False(group.IsAttachment);
        Assert.Equal(0u, group.AttachmentPoint);
        Assert.Equal(position, group.AbsolutePosition);
        Assert.Empty(r.Presence.GetAttachments());
    }

    [Fact]
    public void MixedBundleFailureDeletesOnlyTheCommittedGroup()
    {
        var r = Rig.Create();
        var other = SceneHelpers.AddSceneObject(r.Scene, "second", r.Recipient);
        var firstId = r.Group.UUID;
        var store = RefusingStore.Install(r.Scene, r.Scene.InventoryService, "m_InventoryService", nameof(IInventoryService.AddItem), false);
        store.Skip = 1;
        var deleter = new AsyncSceneObjectGroupDeleter(r.Scene) { Enabled = false };
        deleter.DeleteToInventory(DeRezAction.Take, UUID.Zero, [r.Group, other], r.Presence.ControllingClient, true);

        Assert.True(store.Refusals > 0);
        Assert.Null(r.Scene.GetSceneObjectGroup(firstId));
        Assert.Same(other, r.Scene.GetSceneObjectGroup(other.UUID));
        Assert.False(other.IsDeleted);
    }

    [Fact]
    public async Task CompetingTakeCannotCommitDuringAnOwnershipChange()
    {
        var r = Rig.Create();
        Assert.Equal(0, r.Transfer(2));
        using var entered = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        var token = TestContext.Current.CancellationToken;
        var change = Task.Run(() =>
        {
            lock (r.Group.OwnershipLock)
            {
                entered.Set();
                release.Wait(TimeSpan.FromSeconds(10), token);
            }
        }, token);
        try
        {
            Assert.True(entered.Wait(TimeSpan.FromSeconds(5), token));
            r.Answer(ScriptedOwnershipTransfer.AcceptLabel);
        }
        finally
        {
            release.Set();
            await change;
        }
        Assert.Same(r.Group, r.Scene.GetSceneObjectGroup(r.Group.UUID));
        Assert.False(r.Group.IsDeleted);
        Assert.Equal(r.Owner, r.Group.OwnerID);
    }

    [Fact]
    public void ChangesBeforeTheAnswerAreCheckedAgain()
    {
        var r = Rig.Create();
        Assert.Equal(0, r.Transfer(0));
        foreach (var part in r.Group.Parts) part.OwnerMask &= ~(uint)OpenSim.Framework.PermissionMask.Transfer;
        r.Group.InvalidateEffectivePerms();
        r.Answer(ScriptedOwnershipTransfer.AcceptLabel);
        Assert.Equal(r.Owner, r.Group.OwnerID);
    }

    [Fact]
    public void AcceptedOwnershipAppliesTheNextOwnerPermissions()
    {
        var r = Rig.Create();
        foreach (var part in r.Group.Parts)
            part.NextOwnerMask = (uint)(OpenSim.Framework.PermissionMask.Move | OpenSim.Framework.PermissionMask.Transfer | OpenSim.Framework.PermissionMask.Modify);
        Assert.Equal(0, r.Transfer(0));
        r.Answer(ScriptedOwnershipTransfer.AcceptLabel);
        Assert.Equal(r.Recipient, r.Group.OwnerID);
        if (r.Scene.Permissions.PropagatePermissions())
            Assert.Equal(0u, r.Group.RootPart.OwnerMask & (uint)OpenSim.Framework.PermissionMask.Copy);
    }
}
