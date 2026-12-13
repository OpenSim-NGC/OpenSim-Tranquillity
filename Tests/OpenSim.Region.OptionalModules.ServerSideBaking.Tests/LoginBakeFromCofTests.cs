/* Copyright (c) 2026 Legion Builds
 *
 * This Source Code Form is subject to the terms of the Mozilla Public
 * License, v. 2.0. If a copy of the MPL was not distributed with this
 * file, You can obtain one at https://mozilla.org/MPL/2.0/.
 */

using System.Text;
using Microsoft.Extensions.Logging;
using Nini.Config;
using OpenMetaverse;
using OpenSim.Framework;
using OpenSim.Region.Framework.Scenes;
using OpenSim.Region.OptionalModules.Avatar.ServerSideBaking;
using OpenSim.Services.Interfaces;
using OpenSim.Tests.Common;
using OpenSimNGC.Appearance.Baking;
using Xunit;

namespace OpenSim.Region.OptionalModules.ServerSideBaking.Tests;

/// <summary>
/// The login bake reads the Current Outfit folder before it bakes.
///
/// <para>
/// A presence arrives with the wearables of the stored avatar record, and the record can be stale: here it still
/// lists an alpha that the folder no longer links. The viewer's rebake request at login does apply the folder, but
/// the bake it leads to follows an appearance save about 5 s later and goes out under the same COF version as the
/// login appearance, which viewers drop as stale (the LL viewer's <c>LLVOAvatar::processAvatarAppearance</c>). So the
/// first appearance sent at login is the one the viewer keeps, and it must already be the folder's.
/// </para>
/// </summary>
// Process-wide state: SceneHelpers sets MainConsole.Instance and adds the scene to SceneManager (as in
// BakeAfterPresenceClosedTests), and the fallback test swaps the logger factory through LogCapture, so this class
// shares the log-capture collection with the other classes that swap it. Classes outside the collection may still log
// while a capture is installed, so the assertions count only lines that name this test's own agent.
[Collection("ssb-log-capture")]
public class LoginBakeFromCofTests
{
    // Fixed ids, so two rigs bake from identical inputs and their input hashes can be compared.
    private static readonly UUID Agent = new("5d0b1f7e-3c2a-4e7b-9a61-0f2d8c4b7a13");
    private static readonly UUID SkinTexture = new("8f3e2a10-6b4d-4c1e-a7f2-1d9b5e6c3a01");
    private static readonly UUID AlphaTexture = new("2c7a9e41-0d5b-4f38-b6e2-7a1c3f9d8e02");
    private static readonly UUID ShapeAsset = new("b41d6c2e-9a7f-4e03-8c5b-3e2f1a0d9c03");
    private static readonly UUID SkinAsset = new("e9a2c7d4-1f6b-4b85-9d3e-6c0a2b7f1e04");
    private static readonly UUID AlphaAsset = new("71f4b8e2-5c3a-4d96-a0e1-9b2d6f3c8a05");
    private static readonly UUID ShapeItem = new("0a6e3d9b-2f1c-4a87-b5d4-8e7c1f2a6b06");
    private static readonly UUID SkinItem = new("c3b8f1a7-6e2d-4c09-9a5f-1d4e7b3c2a07");
    private static readonly UUID AlphaItem = new("94d2e6c1-8b3f-4a5e-b7c0-2f6a9d1e4b08");

    private const int Shape = (int)WearableType.Shape, Skin = (int)WearableType.Skin, Alpha = (int)WearableType.Alpha;

    /// <summary>What the presence looked like each time an appearance was sent to its own viewer.</summary>
    private sealed record SelfAppearance(int AlphaWorn, UUID LowerBake);

    /// <summary>A test client that records every appearance sent to its own agent.</summary>
    private sealed class RecordingClient : TestClient
    {
        public readonly List<SelfAppearance> Sent = new();
        public ScenePresence Presence;

        public RecordingClient(AgentCircuitData data, Scene scene) : base(data, scene) { }

        public override void SendAppearance(UUID agentID, byte[] visualParams, byte[] textureEntry, float hover, int cofVersion)
        {
            var app = Presence?.Appearance;
            if (agentID != AgentId || app is null) return;
            var lower = app.Texture.FaceTextures[BakeOrchestrator.FaceOf(BakeChannel.Lower)]?.TextureID ?? UUID.Zero;
            lock (Sent) Sent.Add(new SelfAppearance(app.Wearables[Alpha].Count, lower));
        }
    }

    private sealed record Rig(Scene Scene, ServerSideBakingModule Module, ScenePresence Presence, RecordingClient Client);

    /// <summary>
    /// A flag-on region and one root agent whose stored record wears <paramref name="recordTypes"/>. The agent's
    /// inventory holds a shape, a skin and an alpha item; the Current Outfit folder links <paramref name="cofTypes"/>.
    /// With <paramref name="withInventory"/> false the agent has no inventory at all, so there is no folder to read.
    /// The agent is made root before the module is added, so no login bake runs on its own.
    /// </summary>
    private static Rig Setup(int[] recordTypes, int[] cofTypes, bool withInventory = true)
    {
        var scene = new SceneHelpers().SetupScene();
        scene.RegisterModuleInterface<IAvatarService>(new FakeAvatarService());

        StoreAssets(scene);
        if (withInventory)
        {
            UserAccountHelpers.CreateUserWithInventory(scene, Agent);
            var inventory = scene.InventoryService;
            var root = inventory.GetRootFolder(Agent);
            var cof = inventory.GetFolderForType(Agent, FolderType.CurrentOutfit);
            Assert.NotNull(cof);

            AddItem(inventory, root.ID, ShapeItem, ShapeAsset, "Shape", AssetType.Bodypart, Shape);
            AddItem(inventory, root.ID, SkinItem, SkinAsset, "Skin", AssetType.Bodypart, Skin);
            AddItem(inventory, root.ID, AlphaItem, AlphaAsset, "Alpha", AssetType.Clothing, Alpha);
            foreach (var type in cofTypes)
                AddLink(inventory, cof.ID, ItemOf(type), type);
        }

        var data = SceneHelpers.GenerateAgentData(Agent);
        var client = new RecordingClient(data, scene);
        var sp = SceneHelpers.AddScenePresence(scene, client, data);
        client.Presence = sp;

        var wearables = new AvatarWearable[AvatarWearable.MAX_WEARABLES];
        for (var i = 0; i < wearables.Length; i++) wearables[i] = new AvatarWearable();
        foreach (var type in recordTypes)
            wearables[type].Add(ItemOf(type), AssetOf(type));
        sp.Appearance.Wearables = wearables;

        var config = new IniConfigSource();
        var section = config.AddConfig(ServerSideBakingModule.ConfigSection);
        section.Set("ServerSideBaking", "true");
        section.Set("BakeSize", "512");
        var module = new ServerSideBakingModule();
        SceneHelpers.SetupSceneModules(scene, config, module);
        Assert.True(module.RegionOf(scene).ServerSideBakingEnabled);

        lock (client.Sent) client.Sent.Clear();
        return new Rig(scene, module, sp, client);
    }

    private static UUID ItemOf(int type) => type == Shape ? ShapeItem : type == Skin ? SkinItem : AlphaItem;
    private static UUID AssetOf(int type) => type == Shape ? ShapeAsset : type == Skin ? SkinAsset : AlphaAsset;

    private static void StoreAssets(Scene scene)
    {
        void Put(UUID id, string name, AssetType type, byte[] data)
            => scene.AssetService.Store(new AssetBase(id, name, (sbyte)type, Agent.ToString()) { Data = data });

        Put(SkinTexture, "skin", AssetType.Texture, BomAuxChannelTests.Texture(200, 170, 140));
        Put(AlphaTexture, "alpha", AssetType.Texture, BomAuxChannelTests.Texture(0, 0, 0));
        Put(ShapeAsset, "Shape", AssetType.Bodypart,
            Encoding.UTF8.GetBytes(BomAuxChannelTests.WearableText(WearableKind.Shape, "Shape", new Dictionary<TextureSlot, UUID>())));
        Put(SkinAsset, "Skin", AssetType.Bodypart, Encoding.UTF8.GetBytes(BomAuxChannelTests.WearableText(WearableKind.Skin, "Skin",
            new Dictionary<TextureSlot, UUID>
            {
                [TextureSlot.HeadBodypaint] = SkinTexture, [TextureSlot.UpperBodypaint] = SkinTexture, [TextureSlot.LowerBodypaint] = SkinTexture,
            })));
        Put(AlphaAsset, "Alpha", AssetType.Clothing, Encoding.UTF8.GetBytes(BomAuxChannelTests.WearableText(WearableKind.Alpha, "Alpha",
            new Dictionary<TextureSlot, UUID> { [TextureSlot.LowerAlpha] = AlphaTexture, [TextureSlot.UpperAlpha] = AlphaTexture })));
    }

    private static void AddItem(IInventoryService inventory, UUID folder, UUID id, UUID asset, string name, AssetType assetType, int wearableType)
    {
        Assert.True(inventory.AddItem(new InventoryItemBase(id, Agent)
        {
            Name = name, Folder = folder, AssetID = asset, AssetType = (int)assetType,
            InvType = (int)InventoryType.Wearable, Flags = (uint)wearableType,
        }));
    }

    private static void AddLink(IInventoryService inventory, UUID cof, UUID target, int wearableType)
    {
        Assert.True(inventory.AddItem(new InventoryItemBase(UUID.Random(), Agent)
        {
            Name = "link", Folder = cof, AssetID = target, AssetType = (int)AssetType.Link,
            InvType = (int)InventoryType.Wearable, Flags = (uint)wearableType,
        }));
    }

    private static string LowerHash(BakeOutcome o) => o.Channels.Single(c => c.Channel == BakeChannel.Lower).InputHash;

    /// <summary>
    /// The case seen in practice: the stored record still wears an alpha the Current Outfit does not link, at the
    /// same COF version. The first appearance the login sends is baked without it.
    /// </summary>
    [Fact]
    public async Task TheFirstAppearanceAtLoginIsBakedFromTheCurrentOutfitNotTheStaleRecord()
    {
        // control: a record that already matches the folder
        var clean = Setup(recordTypes: new[] { Shape, Skin }, cofTypes: new[] { Shape, Skin });
        var expected = await clean.Module.LoginBakeAsync(clean.Presence, CancellationToken.None);
        Assert.True(expected.Count(ChannelStatus.Baked) > 0, "the control outfit baked nothing");

        var stale = Setup(recordTypes: new[] { Shape, Skin, Alpha }, cofTypes: new[] { Shape, Skin });
        var outcome = await stale.Module.LoginBakeAsync(stale.Presence, CancellationToken.None);

        // the bake composited the folder's outfit: the same inputs as the clean record
        Assert.Equal(LowerHash(expected), LowerHash(outcome));
        Assert.Equal(0, stale.Presence.Appearance.Wearables[Alpha].Count);

        // and that bake is what the first appearance to the agent's own viewer carried
        SelfAppearance first;
        lock (stale.Client.Sent) first = stale.Client.Sent.FirstOrDefault();
        Assert.NotNull(first);
        Assert.Equal(0, first.AlphaWorn);
        Assert.Equal(outcome.Channels.Single(c => c.Channel == BakeChannel.Lower).AssetId, first.LowerBake);
    }

    /// <summary>A record that already matches the folder is baked as it is: the read changes nothing.</summary>
    [Fact]
    public async Task ARecordThatMatchesTheCurrentOutfitIsLeftAsItIs()
    {
        var rig = Setup(recordTypes: new[] { Shape, Skin, Alpha }, cofTypes: new[] { Shape, Skin, Alpha });

        var outcome = await rig.Module.LoginBakeAsync(rig.Presence, CancellationToken.None);

        Assert.True(outcome.Count(ChannelStatus.Baked) > 0, "the outfit baked nothing");
        Assert.Equal(1, rig.Presence.Appearance.Wearables[Alpha].Count);
        Assert.Equal(AlphaItem, rig.Presence.Appearance.Wearables[Alpha][0].ItemID);
    }

    /// <summary>
    /// With no Current Outfit folder to read, the login bake does what it did before: it bakes the record's
    /// wearables. One warning says so.
    /// </summary>
    [Fact]
    public async Task WithNoCurrentOutfitToReadTheLoginBakeUsesTheRecordAndLogsOnce()
    {
        var rig = Setup(recordTypes: new[] { Shape, Skin, Alpha }, cofTypes: Array.Empty<int>(), withInventory: false);

        BakeOutcome outcome;
        List<string> warnings;
        using (var log = new LogCapture())
        {
            outcome = await rig.Module.LoginBakeAsync(rig.Presence, CancellationToken.None);
            warnings = log.Messages.Where(m => m.Contains("could not read the Current Outfit", StringComparison.Ordinal) && m.Contains(Agent.ToString(), StringComparison.Ordinal)).ToList();
        }

        Assert.True(outcome.Count(ChannelStatus.Baked) > 0, "the outfit baked nothing");
        Assert.Equal(1, rig.Presence.Appearance.Wearables[Alpha].Count);
        Assert.Single(warnings);
    }

    /// <summary>
    /// An inventory service whose first Current Outfit lookup - the login read's - can be held until the test lets it
    /// go; every other call, the bake's own read of the folder version included, goes straight to the scene's service.
    /// </summary>
    private sealed class GatedInventory : IInventoryService
    {
        private readonly IInventoryService m_inner;
        private int m_cofLookups;
        public readonly ManualResetEventSlim Entered = new();
        public readonly ManualResetEventSlim Open = new(true);
        public readonly ManualResetEventSlim Left = new();

        public GatedInventory(IInventoryService inner) { m_inner = inner; }

        public InventoryFolderBase GetFolderForType(UUID userID, FolderType type)
        {
            var gated = type == FolderType.CurrentOutfit && Interlocked.Increment(ref m_cofLookups) == 1;
            if (gated)
            {
                Entered.Set();
                Open.Wait(TimeSpan.FromSeconds(60));
            }
            try { return m_inner.GetFolderForType(userID, type); }
            finally { if (gated) Left.Set(); }
        }

        public bool CreateUserInventory(UUID user) => m_inner.CreateUserInventory(user);
        public List<InventoryFolderBase> GetInventorySkeleton(UUID userId) => m_inner.GetInventorySkeleton(userId);
        public InventoryFolderBase GetRootFolder(UUID userID) => m_inner.GetRootFolder(userID);
        public InventoryCollection GetFolderContent(UUID userID, UUID folderID) => m_inner.GetFolderContent(userID, folderID);
        public InventoryCollection[] GetMultipleFoldersContent(UUID principalID, UUID[] folderIDs) => m_inner.GetMultipleFoldersContent(principalID, folderIDs);
        public List<InventoryItemBase> GetFolderItems(UUID userID, UUID folderID) => m_inner.GetFolderItems(userID, folderID);
        public InventoryFolderBase GetFolder(UUID userID, UUID folderID) => m_inner.GetFolder(userID, folderID);
        public bool AddFolder(InventoryFolderBase folder) => m_inner.AddFolder(folder);
        public bool UpdateFolder(InventoryFolderBase folder) => m_inner.UpdateFolder(folder);
        public bool MoveFolder(InventoryFolderBase folder) => m_inner.MoveFolder(folder);
        public bool DeleteFolders(UUID userID, List<UUID> folderIDs) => m_inner.DeleteFolders(userID, folderIDs);
        public bool DeleteFolders(UUID userID, List<UUID> folderIDs, bool onlyIfTrash) => m_inner.DeleteFolders(userID, folderIDs, onlyIfTrash);
        public bool PurgeFolder(InventoryFolderBase folder) => m_inner.PurgeFolder(folder);
        public bool AddItem(InventoryItemBase item) => m_inner.AddItem(item);
        public bool UpdateItem(InventoryItemBase item) => m_inner.UpdateItem(item);
        public bool MoveItems(UUID ownerID, List<InventoryItemBase> items) => m_inner.MoveItems(ownerID, items);
        public bool DeleteItems(UUID userID, List<UUID> itemIDs) => m_inner.DeleteItems(userID, itemIDs);
        public InventoryItemBase GetItem(UUID userID, UUID itemID) => m_inner.GetItem(userID, itemID);
        public InventoryItemBase[] GetMultipleItems(UUID userID, UUID[] ids) => m_inner.GetMultipleItems(userID, ids);
        public List<InventoryItemBase> GetActiveGestures(UUID userId) => m_inner.GetActiveGestures(userId);
        public int GetAssetPermissions(UUID userID, UUID assetID) => m_inner.GetAssetPermissions(userID, assetID);
        public bool HasInventoryForUser(UUID userID) => m_inner.HasInventoryForUser(userID);
    }

    /// <summary>
    /// Put <paramref name="gated"/> in front of the scene's inventory service. Scene caches the service it resolved in a
    /// protected field on first use, so registering a new module interface would not reach it.
    /// </summary>
    private static void UseInventory(Scene scene, IInventoryService gated)
    {
        var field = typeof(Scene).GetField("m_InventoryService",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
        Assert.NotNull(field);
        field.SetValue(scene, gated);
    }

    /// <summary>
    /// A Current Outfit read that does not answer within the login read limit does not hold the login bake: the bake
    /// goes ahead from the stored record, one warning says so, and the read that answers later changes nothing.
    /// </summary>
    [Fact]
    public async Task AStalledCurrentOutfitReadDoesNotHoldTheLoginBake()
    {
        var rig = Setup(recordTypes: new[] { Shape, Skin, Alpha }, cofTypes: new[] { Shape, Skin });
        var gated = new GatedInventory(rig.Scene.InventoryService);
        UseInventory(rig.Scene, gated);
        rig.Module.LoginCofReadTimeout = TimeSpan.FromMilliseconds(300);
        gated.Open.Reset();

        Task<BakeOutcome> bake = null;
        List<string> warnings;
        bool finished;
        try
        {
            using (var log = new LogCapture())
            {
                bake = Task.Run(() => rig.Module.LoginBakeAsync(rig.Presence, CancellationToken.None));
                Assert.True(gated.Entered.Wait(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken), "the login bake never read the Current Outfit");

                // generous: the limit is 300 ms, so a bake held by the read is what keeps this from finishing
                finished = await Task.WhenAny(bake, Task.Delay(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken)) == bake;
                warnings = log.Messages.Where(m => m.Contains("could not read the Current Outfit", StringComparison.Ordinal) && m.Contains(Agent.ToString(), StringComparison.Ordinal)).ToList();
            }
        }
        finally
        {
            gated.Open.Set();
        }

        Assert.True(finished, "the login bake waited for the stalled Current Outfit read");
        var outcome = await bake;
        Assert.True(outcome.Count(ChannelStatus.Baked) > 0, "the outfit baked nothing");
        Assert.Single(warnings);

        // the late read must not rewrite the worn set behind the bake that was sent
        Assert.True(gated.Left.Wait(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken), "the stalled read never finished");
        await Task.Delay(TimeSpan.FromMilliseconds(500), TestContext.Current.CancellationToken);   // a NOT-happened window: the late read's result has nowhere to go
        Assert.Equal(1, rig.Presence.Appearance.Wearables[Alpha].Count);
    }

    /// <summary>Wait for <paramref name="condition"/>, polling, for up to <paramref name="timeout"/>.</summary>
    private static async Task<bool> Eventually(Func<bool> condition, TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (!condition())
        {
            if (DateTime.UtcNow > deadline) return false;
            await Task.Delay(20);
        }
        return true;
    }

    /// <summary>
    /// The login bake is queued when the agent is made root (<c>ScenePresence.MakeRootAgent</c> raises
    /// <c>OnMakeRootAgent</c>), and runs on the thread pool. Under load it can run after the agent has teleported or
    /// crossed on, when the presence here is a child agent. That bake ends quietly: nothing is baked, recorded or sent
    /// here, and nothing is logged above Debug. The region the agent arrived in raised its own make-root and bakes it.
    /// </summary>
    [Fact]
    public async Task AQueuedLoginBakeForAnAgentThatHasLeftEndsQuietly()
    {
        var rig = Setup(recordTypes: new[] { Shape, Skin }, cofTypes: new[] { Shape, Skin });
        var region = rig.Module.RegionOf(rig.Scene);
        var name = rig.Presence.Name;
        var gated = new GatedInventory(rig.Scene.InventoryService);
        UseInventory(rig.Scene, gated);
        gated.Open.Reset();

        var threw = $"login bake for {name} threw";
        var quiet = $"({Agent}) reason=Login not run";
        bool ended;
        LogLevel? threwLevel, quietLevel;
        try
        {
            using var log = new LogCapture();

            // the module's own trigger; raised off the test thread in case the fire-and-forget method runs it inline
            _ = Task.Run(() => rig.Scene.EventManager.TriggerOnMakeRootAgent(rig.Presence), TestContext.Current.CancellationToken);
            Assert.True(gated.Entered.Wait(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken), "no login bake was queued");

            // the queued bake is held at its Current Outfit read while the agent leaves for another region
            rig.Presence.MakeChildAgent(rig.Scene.RegionInfo.RegionHandle + 1);
            Assert.True(rig.Presence.IsChildAgent);
            gated.Open.Set();

            ended = await Eventually(() => log.Contains(threw) || log.Contains(quiet), TimeSpan.FromSeconds(30));
            threwLevel = log.LevelOf(threw);
            quietLevel = log.LevelOf(quiet);
        }
        finally
        {
            gated.Open.Set();
        }

        Assert.True(ended, "the queued login bake never finished");
        Assert.Null(threwLevel);
        Assert.Equal(LogLevel.Debug, quietLevel);
        Assert.Equal(-1, region.BakedCofVersion(Agent));
        lock (rig.Client.Sent) Assert.Empty(rig.Client.Sent);
    }

    /// <summary>
    /// A resident who logs out while the queued login bake reads their Current Outfit (seen on a grid ~70 ms after
    /// login): closing the presence sets its Appearance to null (ScenePresence.Dispose), and applying the read to it
    /// threw a NullReferenceException that the login bake logged as an error. The read is now dropped and the bake ends
    /// quietly: nothing logged above Debug, nothing recorded or sent.
    /// </summary>
    [Fact]
    public async Task AQueuedLoginBakeForAnAgentWhoLogsOutDuringTheOutfitReadEndsQuietly()
    {
        // the folder no longer links the alpha the record wears, so the read has something to apply
        var rig = Setup(recordTypes: new[] { Shape, Skin, Alpha }, cofTypes: new[] { Shape, Skin });
        var region = rig.Module.RegionOf(rig.Scene);
        var name = rig.Presence.Name;
        var gated = new GatedInventory(rig.Scene.InventoryService);
        UseInventory(rig.Scene, gated);
        gated.Open.Reset();

        var threw = $"login bake for {name} threw";
        var quiet = "the presence left or closed during the Current Outfit read";
        bool ended;
        LogLevel? threwLevel, quietLevel;
        List<string> errors;
        try
        {
            using var log = new LogCapture();

            _ = Task.Run(() => rig.Scene.EventManager.TriggerOnMakeRootAgent(rig.Presence), TestContext.Current.CancellationToken);
            Assert.True(gated.Entered.Wait(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken), "no login bake was queued");

            // the resident logs out while the read is held
            rig.Scene.CloseAgent(Agent, false);
            Assert.Null(rig.Presence.Appearance);
            gated.Open.Set();

            ended = await Eventually(() => log.Contains(threw) || log.Contains("reason=Login not run"), TimeSpan.FromSeconds(30));
            threwLevel = log.LevelOf(threw);
            quietLevel = log.LevelOf(quiet);
            errors = log.Messages.Where(m => m.Contains("NullReferenceException", StringComparison.Ordinal)).ToList();
        }
        finally
        {
            gated.Open.Set();
        }

        Assert.True(ended, "the queued login bake never finished");
        Assert.Null(threwLevel);
        Assert.Empty(errors);
        Assert.Equal(LogLevel.Debug, quietLevel);
        Assert.Equal(-1, region.BakedCofVersion(Agent));
    }

    /// <summary>The control: queued the same way, the login bake for an agent that stays bakes it and sends the appearance.</summary>
    [Fact]
    public async Task AQueuedLoginBakeForAnAgentThatStaysBakesIt()
    {
        var rig = Setup(recordTypes: new[] { Shape, Skin }, cofTypes: new[] { Shape, Skin });
        var region = rig.Module.RegionOf(rig.Scene);

        _ = Task.Run(() => rig.Scene.EventManager.TriggerOnMakeRootAgent(rig.Presence), TestContext.Current.CancellationToken);

        Assert.True(await Eventually(() => { lock (rig.Client.Sent) return rig.Client.Sent.Count > 0; }, TimeSpan.FromSeconds(60)),
            "the queued login bake sent no appearance");
        Assert.NotEqual(-1, region.BakedCofVersion(Agent));
        Assert.False(rig.Presence.IsChildAgent);
    }
}
