/* Copyright (c) 2026 Legion Builds
 *
 * This Source Code Form is subject to the terms of the Mozilla Public
 * License, v. 2.0. If a copy of the MPL was not distributed with this
 * file, You can obtain one at https://mozilla.org/MPL/2.0/.
 */

using System.Globalization;
using System.Text;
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
/// After an outfit change on a region that bakes, the presence carries the sliders of the shape it now wears and
/// the height they give. No viewer sends <c>AgentSetAppearance</c> there, so before this the presence kept the
/// previous shape's VisualParams (other viewers drew the old body) and the previous height (the collision box did
/// not match the body, so the feet sank or floated).
/// </summary>
// Process-wide state: SceneHelpers sets MainConsole.Instance and adds the scene to SceneManager. No other class in
// this project touches either, and the tests within one class run one at a time.
public class WornShapeAfterBakeTests
{
    private static AvatarLad Lad => AvatarLad.Embedded;

    private const int HeightParam = 33;     // shape "Height", a skeleton parameter
    private const int PigmentParam = 111;   // skin "Pigment", read by every skin layer through the skin colour
    private const int HeelParam = 198;      // shoes "Heel Height", drives the skeleton parameter 197
    private const int PlatformParam = 503;  // shoes "Platform Height", drives the skeleton parameter 502

    /// <summary>
    /// The height the shape below gives: the viewer's computeBodySize over avatar_skeleton.xml with "Height" at its
    /// byte value 195 (0.988) and every other parameter at its default byte.
    /// </summary>
    private const float TallHeight = 1.8072f;

    /// <summary>The same with "Height" at its byte value 77 (-0.985).</summary>
    private const float ShortHeight = 1.5680f;

    private sealed record Rig(Scene Scene, ServerSideBakingModule Module, FakeAvatarService Avatars, ScenePresence Presence, GatedAvatarService Gate);

    /// <summary>
    /// The project's <see cref="FakeAvatarService"/> with a gate on <see cref="GetAvatar"/>, which the bake calls to
    /// read its index on the bake's own thread. <see cref="HoldNext"/> holds the next bake there, and only that one,
    /// until <see cref="Open"/> is set, while the test changes the presence or runs another bake.
    /// </summary>
    private sealed class GatedAvatarService(FakeAvatarService inner) : IAvatarService
    {
        public readonly ManualResetEventSlim Entered = new();
        public readonly ManualResetEventSlim Open = new(true);
        private int m_hold;

        public void HoldNext()
        {
            Open.Reset();
            Interlocked.Exchange(ref m_hold, 1);
        }

        public AvatarData GetAvatar(UUID userID)
        {
            if (Interlocked.Exchange(ref m_hold, 0) == 1)
            {
                Entered.Set();
                Open.Wait(TimeSpan.FromSeconds(60));
            }
            return inner.GetAvatar(userID);
        }

        public bool SetAvatar(UUID userID, AvatarData avatar) => inner.SetAvatar(userID, avatar);
        public AvatarAppearance GetAppearance(UUID userID) => inner.GetAppearance(userID);
        public bool SetAppearance(UUID userID, AvatarAppearance appearance) => inner.SetAppearance(userID, appearance);
        public bool ResetAvatar(UUID userID) => inner.ResetAvatar(userID);
        public bool RemoveItems(UUID userID, string[] names) => inner.RemoveItems(userID, names);

        /// <summary>Set when the held shape write (a SetItems of VisualParams) has arrived.</summary>
        public readonly ManualResetEventSlim ShapeWriteEntered = new();
        public readonly ManualResetEventSlim ShapeWriteOpen = new(true);
        private int m_holdShapeWrite;

        /// <summary>Hold the next shape write, and only that one, until <see cref="ShapeWriteOpen"/> is set.</summary>
        public void HoldNextShapeWrite()
        {
            ShapeWriteOpen.Reset();
            Interlocked.Exchange(ref m_holdShapeWrite, 1);
        }

        public bool SetItems(UUID userID, string[] names, string[] values)
        {
            if (names.Contains("VisualParams") && Interlocked.Exchange(ref m_holdShapeWrite, 0) == 1)
            {
                ShapeWriteEntered.Set();
                ShapeWriteOpen.Wait(TimeSpan.FromSeconds(60));
            }
            return inner.SetItems(userID, names, values);
        }
    }

    /// <summary>
    /// A flag-on region with one root agent whose appearance still holds the previous outfit: a short shape and a
    /// pale skin in its VisualParams and a height of 1.6 m. It now wears a tall shape and a dark skin. The agent is
    /// made root before the module is added, so no login bake runs alongside the one under test.
    /// </summary>
    private static Rig Setup(bool localAccount = true)
    {
        var scene = new SceneHelpers().SetupScene("WornShape" + Guid.NewGuid().ToString("N"), UUID.Random(), 1000, 1000);
        var avatars = new FakeAvatarService();
        var gate = new GatedAvatarService(avatars);
        scene.RegisterModuleInterface<IAvatarService>(gate);
        // an asset service that answers AssetsExist, so a stored bake can be found again and reused
        var assets = new FakeAssetService();
        scene.UnregisterModuleInterface(scene.RequestModuleInterface<IAssetService>());
        scene.RegisterModuleInterface<IAssetService>(assets);
        Assert.Same(assets, scene.AssetService);

        // the account service the region asks, holding this agent as a resident or as a visitor; swapped in before
        // the scene first reads it, since Scene.UserAccountService keeps the first one it finds
        var account = new UserAccount(UUID.Random()) { LocalToGrid = localAccount };
        scene.UnregisterModuleInterface(scene.RequestModuleInterface<IUserAccountService>());
        scene.RegisterModuleInterface(StubProxy.Create<IUserAccountService>((method, args) =>
            method.Name == nameof(IUserAccountService.GetUserAccount) && args.Length == 2 && args[1] is UUID id
                ? (true, id == account.PrincipalID ? account : null)
                : (false, null)));

        var sp = SceneHelpers.AddScenePresence(scene, account.PrincipalID);

        sp.Appearance.VisualParams = VisualParamEncoder.Encode(Lad, new (WearableKind, IReadOnlyDictionary<int, float>)[]
        {
            (WearableKind.Shape, new Dictionary<int, float> { [HeightParam] = -1f }),
            (WearableKind.Skin, new Dictionary<int, float> { [PigmentParam] = 0f }),
        }, null).Bytes;
        sp.Appearance.SetSize(new Vector3(0.45f, 0.6f, 1.6f));
        Wear(scene, sp);

        var config = new IniConfigSource();
        var section = config.AddConfig(ServerSideBakingModule.ConfigSection);
        section.Set("ServerSideBaking", "true");
        section.Set("BakeSize", "512");
        var module = new ServerSideBakingModule();
        SceneHelpers.SetupSceneModules(scene, config, module);
        Assert.True(module.RegionOf(scene).ServerSideBakingEnabled);
        return new Rig(scene, module, avatars, sp, gate);
    }

    /// <summary>An LLWearable body with the given parameters and texture slots.</summary>
    private static string WearableText(WearableKind kind, string name, Dictionary<int, float> prms, Dictionary<TextureSlot, UUID> textures)
    {
        var text = BomAuxChannelTests.WearableText(kind, name, textures);
        var sb = new StringBuilder().Append("parameters ").Append(prms.Count).Append('\n');
        foreach (var (id, v) in prms) sb.Append(id).Append(' ').Append(v.ToString(CultureInfo.InvariantCulture)).Append('\n');
        return text.Replace("parameters 0\n", sb.ToString());
    }

    private static void Wear(Scene scene, ScenePresence sp)
    {
        var wearables = new AvatarWearable[AvatarWearable.MAX_WEARABLES];
        for (var i = 0; i < wearables.Length; i++) wearables[i] = new AvatarWearable();

        void Put(UUID id, string name, AssetType type, byte[] data)
            => scene.AssetService.Store(new AssetBase(id, name, (sbyte)type, sp.UUID.ToString()) { Data = data });

        var skinTex = UUID.Random();
        Put(skinTex, "skin", AssetType.Texture, BomAuxChannelTests.Texture(200, 170, 140));

        var shape = UUID.Random();
        Put(shape, "Shape", AssetType.Bodypart, Encoding.UTF8.GetBytes(WearableText(WearableKind.Shape, "Shape",
            new Dictionary<int, float> { [HeightParam] = 1f }, new Dictionary<TextureSlot, UUID>())));
        wearables[(int)WearableType.Shape].Add(UUID.Random(), shape);

        var skin = UUID.Random();
        Put(skin, "Skin", AssetType.Bodypart, Encoding.UTF8.GetBytes(WearableText(WearableKind.Skin, "Skin",
            new Dictionary<int, float> { [PigmentParam] = 1f },
            new Dictionary<TextureSlot, UUID>
            {
                [TextureSlot.HeadBodypaint] = skinTex, [TextureSlot.UpperBodypaint] = skinTex, [TextureSlot.LowerBodypaint] = skinTex,
            })));
        wearables[(int)WearableType.Skin].Add(UUID.Random(), skin);

        sp.Appearance.Wearables = wearables;
    }

    private static byte ByteOf(int id, float value) => Utils.FloatToByte(value, Lad.Params[id].Min, Lad.Params[id].Max);

    [Fact]
    public async Task BakeAsync_ShapeHeightDiffersFromOldVisualParams_AppearanceCarriesShapeSlidersAndHeight()
    {
        var rig = Setup();
        var sp = rig.Presence;

        var outcome = await rig.Module.BakeAsync(sp, BakeReason.CofChanged, TestContext.Current.CancellationToken);

        Assert.True(outcome.Count(ChannelStatus.Baked) > 0, "the outfit baked nothing");
        var vp = sp.Appearance.VisualParams;
        Assert.Equal(VisualParamEncoder.SendList(Lad).Count, vp.Length);
        Assert.True(ByteOf(HeightParam, 1f) == vp[VisualParamEncoder.IndexOf(Lad, HeightParam)], "the shape's Height slider was not applied");
        Assert.True(ByteOf(PigmentParam, 1f) == vp[VisualParamEncoder.IndexOf(Lad, PigmentParam)], "the skin's Pigment slider was not applied");

        Assert.Equal(TallHeight, sp.Appearance.AvatarHeight, 0.001f);
        Assert.Equal(sp.Appearance.AvatarHeight + 0.2f, sp.Appearance.AvatarBoxSize.Z, 0.0001f);
        Assert.NotNull(sp.PhysicsActor);
        Assert.Equal(sp.Appearance.AvatarBoxSize, sp.PhysicsActor.Size);

        // saved, so the next login starts with this shape
        var record = rig.Avatars.Records[sp.UUID];
        Assert.Equal(string.Join(",", vp), record["VisualParams"]);
        Assert.True(AvatarData.TryParseHeight(record["AvatarHeight"], out var stored));
        Assert.Equal(sp.Appearance.AvatarHeight, stored, 0.0001f);
    }

    /// <summary>
    /// Writing the shape back must not start another bake: nothing raises the appearance-change trigger, and the next
    /// bake of the same outfit reuses every channel. The skin's Pigment, which the old VisualParams held at 0, is read
    /// by the skin layers, so a bake whose input hash came from the old sliders would not match one from the new.
    /// </summary>
    [Fact]
    public async Task BakeAsync_ShapeWrittenBack_RaisesNoAppearanceChangeAndNextBakeReusesEveryChannel()
    {
        var rig = Setup();
        var sp = rig.Presence;
        var changes = 0;
        rig.Scene.EventManager.OnAvatarAppearanceChange += _ => Interlocked.Increment(ref changes);

        var first = await rig.Module.BakeAsync(sp, BakeReason.CofChanged, TestContext.Current.CancellationToken);
        var second = await rig.Module.BakeAsync(sp, BakeReason.CofChanged, TestContext.Current.CancellationToken);

        Assert.True(first.Count(ChannelStatus.Baked) > 0, "the outfit baked nothing");
        Assert.Equal(0, changes);
        Assert.Equal(0, second.Count(ChannelStatus.Baked));
        Assert.Equal(first.Count(ChannelStatus.Baked), second.Count(ChannelStatus.Reused));
    }

    /// <summary>
    /// Shoes taken off: their Heel Height (198) and Platform Height (503) return to their defaults, as the viewer's
    /// LLViewerWearable::removeFromAvatar sets them, and the height drops back to the barefoot one. Carrying the
    /// presence's bytes forward for a type no longer worn kept the shoes' 15 cm.
    /// </summary>
    [Fact]
    public async Task BakeAsync_ShoesRemoved_HeelAndPlatformReturnToDefaultsAndHeightDrops()
    {
        var rig = Setup();
        var sp = rig.Presence;
        var shoes = UUID.Random();
        rig.Scene.AssetService.Store(new AssetBase(shoes, "Shoes", (sbyte)AssetType.Clothing, sp.UUID.ToString())
        {
            Data = Encoding.UTF8.GetBytes(WearableText(WearableKind.Shoes, "Shoes",
                new Dictionary<int, float> { [HeelParam] = 1f, [PlatformParam] = 1f }, new Dictionary<TextureSlot, UUID>())),
        });
        sp.Appearance.Wearables[(int)WearableType.Shoes].Add(UUID.Random(), shoes);

        await rig.Module.BakeAsync(sp, BakeReason.CofChanged, TestContext.Current.CancellationToken);
        Assert.Equal(TallHeight + 0.15f, sp.Appearance.AvatarHeight, 0.001f);

        sp.Appearance.Wearables[(int)WearableType.Shoes] = new AvatarWearable();
        await rig.Module.BakeAsync(sp, BakeReason.CofChanged, TestContext.Current.CancellationToken);

        var vp = sp.Appearance.VisualParams;
        Assert.Equal(ByteOf(HeelParam, Lad.Params[HeelParam].Default), vp[VisualParamEncoder.IndexOf(Lad, HeelParam)]);
        Assert.Equal(ByteOf(PlatformParam, Lad.Params[PlatformParam].Default), vp[VisualParamEncoder.IndexOf(Lad, PlatformParam)]);
        Assert.Equal(TallHeight, sp.Appearance.AvatarHeight, 0.001f);
        Assert.True(AvatarData.TryParseHeight(rig.Avatars.Records[sp.UUID]["AvatarHeight"], out var stored));
        Assert.Equal(TallHeight, stored, 0.001f);
    }

    /// <summary>
    /// Two shoe layers are worn and the top one, the one whose values the avatar has, cannot be fetched. The lower
    /// layer's values are not the avatar's, so the shoe sliders keep the presence's bytes and the height stays.
    /// </summary>
    [Fact]
    public async Task BakeAsync_TopShoeLayerUnfetchable_KeepsThePresencesShoeBytesAndHeight()
    {
        var rig = Setup();
        var sp = rig.Presence;
        UUID Store(string name, float value)
        {
            var id = UUID.Random();
            rig.Scene.AssetService.Store(new AssetBase(id, name, (sbyte)AssetType.Clothing, sp.UUID.ToString())
            {
                Data = Encoding.UTF8.GetBytes(WearableText(WearableKind.Shoes, name,
                    new Dictionary<int, float> { [HeelParam] = value, [PlatformParam] = value }, new Dictionary<TextureSlot, UUID>())),
            });
            return id;
        }
        var high = Store("High", 1f);
        var flat = Store("Flat", 0f);
        sp.Appearance.Wearables[(int)WearableType.Shoes].Add(UUID.Random(), high);
        await rig.Module.BakeAsync(sp, BakeReason.CofChanged, TestContext.Current.CancellationToken);
        Assert.Equal(TallHeight + 0.15f, sp.Appearance.AvatarHeight, 0.001f);

        // the flat shoe under a top layer whose asset the asset service does not have
        var shoes = new AvatarWearable();
        shoes.Add(UUID.Random(), flat);
        shoes.Add(UUID.Random(), UUID.Random());
        sp.Appearance.Wearables[(int)WearableType.Shoes] = shoes;
        var outcome = await rig.Module.BakeAsync(sp, BakeReason.CofChanged, TestContext.Current.CancellationToken);

        Assert.True(outcome.Count(ChannelStatus.Baked) + outcome.Count(ChannelStatus.Reused) > 0, "nothing was live");
        var vp = sp.Appearance.VisualParams;
        Assert.Equal(ByteOf(HeelParam, 1f), vp[VisualParamEncoder.IndexOf(Lad, HeelParam)]);
        Assert.Equal(ByteOf(PlatformParam, 1f), vp[VisualParamEncoder.IndexOf(Lad, PlatformParam)]);
        Assert.Equal(TallHeight + 0.15f, sp.Appearance.AvatarHeight, 0.001f);
        Assert.True(AvatarData.TryParseHeight(rig.Avatars.Records[sp.UUID]["AvatarHeight"], out var stored));
        Assert.Equal(TallHeight + 0.15f, stored, 0.001f);
    }

    /// <summary>
    /// A high shoe is worn under a shoe that stores no parameters. The viewer writes a type's parameters from its top
    /// wearable alone and gives the ones that wearable does not store their defaults, so the heel and platform are
    /// flat and the height is the shape's, not the lower shoe's.
    /// </summary>
    [Fact]
    public async Task BakeAsync_HighShoeUnderAParameterlessTopShoe_HeelAndPlatformTakeTheirDefaults()
    {
        var rig = Setup();
        var sp = rig.Presence;
        UUID Store(string name, Dictionary<int, float> prms)
        {
            var id = UUID.Random();
            rig.Scene.AssetService.Store(new AssetBase(id, name, (sbyte)AssetType.Clothing, sp.UUID.ToString())
            {
                Data = Encoding.UTF8.GetBytes(WearableText(WearableKind.Shoes, name, prms, new Dictionary<TextureSlot, UUID>())),
            });
            return id;
        }
        var shoes = new AvatarWearable();
        shoes.Add(UUID.Random(), Store("High", new Dictionary<int, float> { [HeelParam] = 1f, [PlatformParam] = 1f }));
        shoes.Add(UUID.Random(), Store("Plain", new Dictionary<int, float>()));
        sp.Appearance.Wearables[(int)WearableType.Shoes] = shoes;

        var outcome = await rig.Module.BakeAsync(sp, BakeReason.CofChanged, TestContext.Current.CancellationToken);

        Assert.True(outcome.Count(ChannelStatus.Baked) + outcome.Count(ChannelStatus.Reused) > 0, "nothing was live");
        var vp = sp.Appearance.VisualParams;
        Assert.Equal(ByteOf(HeelParam, Lad.Params[HeelParam].Default), vp[VisualParamEncoder.IndexOf(Lad, HeelParam)]);
        Assert.Equal(ByteOf(PlatformParam, Lad.Params[PlatformParam].Default), vp[VisualParamEncoder.IndexOf(Lad, PlatformParam)]);
        Assert.Equal(TallHeight, sp.Appearance.AvatarHeight, 0.001f);
        Assert.True(AvatarData.TryParseHeight(rig.Avatars.Records[sp.UUID]["AvatarHeight"], out var stored));
        Assert.Equal(TallHeight, stored, 0.001f);
    }

    /// <summary>
    /// A shape that is worn but whose asset cannot be fetched says nothing about the avatar's shape, so its sliders
    /// keep the presence's bytes rather than falling back to the default shape.
    /// </summary>
    [Fact]
    public void ResolveWearables_WornShapeAssetMissing_KeepsThePresencesShapeBytes()
    {
        var assets = new FakeAssetService();
        var wearables = new AvatarWearable[AvatarWearable.MAX_WEARABLES];
        for (var i = 0; i < wearables.Length; i++) wearables[i] = new AvatarWearable();
        wearables[(int)WearableType.Shape].Add(UUID.Random(), UUID.Random());   // not in the asset service
        var presence = VisualParamEncoder.Encode(Lad, new (WearableKind, IReadOnlyDictionary<int, float>)[]
        {
            (WearableKind.Shape, new Dictionary<int, float> { [HeightParam] = -1f }),
        }, null).Bytes;

        var w = BakeOrchestrator.ResolveWearables(wearables, presence, assets, new AvatarBakeCompositor());

        Assert.NotEmpty(w.Failures);
        Assert.Equal(presence[VisualParamEncoder.IndexOf(Lad, HeightParam)], w.WornVisualParams[VisualParamEncoder.IndexOf(Lad, HeightParam)]);
    }

    /// <summary>
    /// A stored record from before the avatar-physics parameters has a 218-byte VisualParams block, the first 218
    /// entries of today's 253 (every parameter added since has an id of 10000 or more). Its bytes are carried for the
    /// parameters it covers, so a worn shape with no asset keeps the avatar's Height rather than the default.
    /// </summary>
    [Fact]
    public void ResolveWearables_LegacyBlockAndShapeWithNoAsset_KeepsThePresencesShapeBytes()
    {
        var assets = new FakeAssetService();
        var wearables = new AvatarWearable[AvatarWearable.MAX_WEARABLES];
        for (var i = 0; i < wearables.Length; i++) wearables[i] = new AvatarWearable();
        wearables[(int)WearableType.Shape].Add(UUID.Random(), UUID.Zero);
        var legacy = VisualParamEncoder.Encode(Lad, new (WearableKind, IReadOnlyDictionary<int, float>)[]
        {
            (WearableKind.Shape, new Dictionary<int, float> { [HeightParam] = -1f }),
        }, null).Bytes[..AvatarAppearance.VISUALPARAM_COUNT];

        var w = BakeOrchestrator.ResolveWearables(wearables, legacy, assets, new AvatarBakeCompositor());

        var idx = VisualParamEncoder.IndexOf(Lad, HeightParam);
        Assert.Equal(77, legacy[idx]);
        Assert.Equal(legacy[idx], w.WornVisualParams[idx]);
    }

    /// <summary>
    /// The shape is worn but has no asset, so this region does not know the avatar's shape: a bake that succeeds
    /// for the skin applies and saves no sliders and no height.
    /// </summary>
    [Fact]
    public async Task BakeAsync_ShapeNotResolved_AppliesAndSavesNoSlidersOrHeight()
    {
        var rig = Setup();
        var sp = rig.Presence;
        sp.Appearance.VisualParams = sp.Appearance.VisualParams[..AvatarAppearance.VISUALPARAM_COUNT];
        var shape = sp.Appearance.Wearables[(int)WearableType.Shape];
        shape.Clear();
        shape.Add(UUID.Random(), UUID.Zero);
        var before = (byte[])sp.Appearance.VisualParams.Clone();

        var outcome = await rig.Module.BakeAsync(sp, BakeReason.CofChanged, TestContext.Current.CancellationToken);

        Assert.True(outcome.Count(ChannelStatus.Baked) > 0, "the skin baked nothing");
        Assert.Equal(before, sp.Appearance.VisualParams);
        Assert.Equal(1.6f, sp.Appearance.AvatarHeight);
        Assert.False(rig.Avatars.Records.TryGetValue(sp.UUID, out var record) && record.ContainsKey("VisualParams"));
    }

    /// <summary>
    /// The agent crosses or teleports while its bake runs, so this presence is a child here by the time the bake
    /// ends. The destination region owns its appearance now: nothing is applied here and nothing is saved.
    /// </summary>
    [Fact]
    public async Task BakeAsync_PresenceBecomesChildDuringTheBake_AppliesAndSavesNothing()
    {
        var rig = Setup();
        var sp = rig.Presence;
        var before = (byte[])sp.Appearance.VisualParams.Clone();

        rig.Gate.HoldNext();
        var bake = Task.Run(() => rig.Module.BakeAsync(sp, BakeReason.CofChanged, CancellationToken.None), TestContext.Current.CancellationToken);
        Assert.True(rig.Gate.Entered.Wait(TimeSpan.FromSeconds(60), TestContext.Current.CancellationToken), "the bake never reached its index read");
        sp.MakeChildAgent(rig.Scene.RegionInfo.RegionHandle + 1);
        Assert.True(sp.IsChildAgent);
        rig.Gate.Open.Set();
        var outcome = await bake;

        Assert.True(outcome.Count(ChannelStatus.Baked) > 0, "the outfit baked nothing");
        Assert.Equal(before, sp.Appearance.VisualParams);
        Assert.Equal(1.6f, sp.Appearance.AvatarHeight);
        Assert.False(rig.Avatars.Records.TryGetValue(sp.UUID, out var record) && record.ContainsKey("VisualParams"));
    }

    /// <summary>
    /// Two bakes for one agent overlap and end out of order: the first, of the tall shape, is held while the shape is
    /// replaced by a short one and the second bake runs to the end. When the first then ends, its outfit is no longer
    /// worn, so the presence and the saved record keep the short shape's sliders and height.
    /// </summary>
    [Fact]
    public async Task BakeAsync_OlderBakeEndsAfterANewerOne_KeepsTheNewerShape()
    {
        var rig = Setup();
        var sp = rig.Presence;
        var shortShape = UUID.Random();
        rig.Scene.AssetService.Store(new AssetBase(shortShape, "Short", (sbyte)AssetType.Bodypart, sp.UUID.ToString())
        {
            Data = Encoding.UTF8.GetBytes(WearableText(WearableKind.Shape, "Short",
                new Dictionary<int, float> { [HeightParam] = -1f }, new Dictionary<TextureSlot, UUID>())),
        });

        rig.Gate.HoldNext();
        var older = Task.Run(() => rig.Module.BakeAsync(sp, BakeReason.Login, CancellationToken.None), TestContext.Current.CancellationToken);
        Assert.True(rig.Gate.Entered.Wait(TimeSpan.FromSeconds(60), TestContext.Current.CancellationToken), "the first bake never reached its index read");
        var shape = new AvatarWearable();
        shape.Add(UUID.Random(), shortShape);
        sp.Appearance.Wearables[(int)WearableType.Shape] = shape;
        await rig.Module.BakeAsync(sp, BakeReason.CofChanged, TestContext.Current.CancellationToken);
        Assert.Equal(ShortHeight, sp.Appearance.AvatarHeight, 0.001f);
        rig.Gate.Open.Set();
        await older;

        Assert.Equal(ByteOf(HeightParam, -1f), sp.Appearance.VisualParams[VisualParamEncoder.IndexOf(Lad, HeightParam)]);
        Assert.Equal(ShortHeight, sp.Appearance.AvatarHeight, 0.001f);
        Assert.True(AvatarData.TryParseHeight(rig.Avatars.Records[sp.UUID]["AvatarHeight"], out var stored));
        Assert.Equal(ShortHeight, stored, 0.001f);
        Assert.Equal(string.Join(",", sp.Appearance.VisualParams), rig.Avatars.Records[sp.UUID]["VisualParams"]);
    }

    /// <summary>
    /// The older bake's save is slow: it has passed the outfit check and its write is held while the shape is
    /// replaced and a newer bake runs. However the two writes reach the avatar service, the saved record must end
    /// with the newer shape, because the record is what the next login starts from.
    /// </summary>
    [Fact]
    public async Task BakeAsync_OlderBakesSaveIsSlow_SavedRecordEndsWithTheNewerShape()
    {
        var rig = Setup();
        var sp = rig.Presence;
        var shortShape = UUID.Random();
        rig.Scene.AssetService.Store(new AssetBase(shortShape, "Short", (sbyte)AssetType.Bodypart, sp.UUID.ToString())
        {
            Data = Encoding.UTF8.GetBytes(WearableText(WearableKind.Shape, "Short",
                new Dictionary<int, float> { [HeightParam] = -1f }, new Dictionary<TextureSlot, UUID>())),
        });

        rig.Gate.HoldNextShapeWrite();
        var older = Task.Run(() => rig.Module.BakeAsync(sp, BakeReason.Login, CancellationToken.None), TestContext.Current.CancellationToken);
        Assert.True(rig.Gate.ShapeWriteEntered.Wait(TimeSpan.FromSeconds(60), TestContext.Current.CancellationToken), "the first bake never saved its shape");
        var shape = new AvatarWearable();
        shape.Add(UUID.Random(), shortShape);
        sp.Appearance.Wearables[(int)WearableType.Shape] = shape;
        var waiting = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        rig.Module.ShapeGateWaiting = id => { if (id == sp.UUID) waiting.TrySetResult(); };
        var newer = Task.Run(() => rig.Module.BakeAsync(sp, BakeReason.CofChanged, CancellationToken.None), TestContext.Current.CancellationToken);
        // Let the newer bake either finish and save first, which is the order that loses the newer shape, or reach
        // the shape gate the held write keeps closed. The 60 s bound only ends a test that hangs.
        await Task.WhenAny(newer, waiting.Task).WaitAsync(TimeSpan.FromSeconds(60), TestContext.Current.CancellationToken);
        rig.Gate.ShapeWriteOpen.Set();
        await older;
        await newer;

        var record = rig.Avatars.Records[sp.UUID];
        Assert.Equal(string.Join(",", sp.Appearance.VisualParams), record["VisualParams"]);
        Assert.Equal(ByteOf(HeightParam, -1f), sp.Appearance.VisualParams[VisualParamEncoder.IndexOf(Lad, HeightParam)]);
        Assert.True(AvatarData.TryParseHeight(record["AvatarHeight"], out var stored));
        Assert.Equal(ShortHeight, stored, 0.001f);
        Assert.Equal(ShortHeight, sp.Appearance.AvatarHeight, 0.001f);
    }

    /// <summary>
    /// The agent crosses away and back while its bake runs: ScenePresence.CopyFrom gives the presence a new
    /// appearance, and the bake's own is detached. Its result is for an appearance the presence no longer has, so
    /// nothing is applied to the presence's body and nothing is saved.
    /// </summary>
    [Fact]
    public async Task BakeAsync_AppearanceReplacedDuringTheBake_AppliesAndSavesNothing()
    {
        var rig = Setup();
        var sp = rig.Presence;
        var boxBefore = sp.PhysicsActor.Size;

        rig.Gate.HoldNext();
        var bake = Task.Run(() => rig.Module.BakeAsync(sp, BakeReason.CofChanged, CancellationToken.None), TestContext.Current.CancellationToken);
        Assert.True(rig.Gate.Entered.Wait(TimeSpan.FromSeconds(60), TestContext.Current.CancellationToken), "the bake never reached its index read");
        sp.Appearance = new AvatarAppearance(sp.Appearance, true, true);   // what CopyFrom does on the way back
        var current = (byte[])sp.Appearance.VisualParams.Clone();
        rig.Gate.Open.Set();
        await bake;

        Assert.Equal(current, sp.Appearance.VisualParams);
        Assert.Equal(1.6f, sp.Appearance.AvatarHeight);
        Assert.Equal(boxBefore, sp.PhysicsActor.Size);
        Assert.False(rig.Avatars.Records.TryGetValue(sp.UUID, out var record) && record.ContainsKey("VisualParams"));
    }

    /// <summary>A Hypergrid visitor's viewer bakes and sends AgentSetAppearance itself; its sliders and size stay.</summary>
    [Fact]
    public async Task BakeAsync_AgentIsAVisitor_KeepsTheViewersSlidersAndSize()
    {
        var rig = Setup(localAccount: false);
        var sp = rig.Presence;
        var before = (byte[])sp.Appearance.VisualParams.Clone();

        await rig.Module.BakeAsync(sp, BakeReason.Console, TestContext.Current.CancellationToken);

        Assert.Equal(before, sp.Appearance.VisualParams);
        Assert.Equal(1.6f, sp.Appearance.AvatarHeight);
        Assert.False(rig.Avatars.Records.TryGetValue(sp.UUID, out var record) && record.ContainsKey("VisualParams"));
    }
}
