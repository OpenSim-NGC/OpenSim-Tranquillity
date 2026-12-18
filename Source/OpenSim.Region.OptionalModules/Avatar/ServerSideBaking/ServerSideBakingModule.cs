/* Copyright (c) 2026 Legion Builds
 *
 * This Source Code Form is subject to the terms of the Mozilla Public
 * License, v. 2.0. If a copy of the MPL was not distributed with this
 * file, You can obtain one at https://mozilla.org/MPL/2.0/.
 */

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Net;
using Nini.Config;
using OpenMetaverse.StructuredData;
using Caps = OpenSim.Framework.Capabilities.Caps;
using OpenSim.Framework.Servers.HttpServer;
using OpenMetaverse;
using OpenSim.Framework;
using OpenSim.Framework.Console;
using OpenSim.Region.Framework.Interfaces;
using OpenSim.Services.Interfaces;
using OpenSim.Region.Framework.Scenes;
using OpenSimNGC.Appearance.Baking;
using Microsoft.Extensions.Logging;

namespace OpenSim.Region.OptionalModules.Avatar.ServerSideBaking;

/// <summary>
/// Server-side baking (Design Brief §4.2, ADR-001/002/004/005): the orchestrator plus a console
/// command; the ADR-004 index and the input-hash skip; and the wire — <c>RegionProtocols</c> bit 0,
/// the <c>AppearanceData</c> block, the <c>UpdateAvatarAppearance</c> cap with the §4.3 handshake, and a
/// login-time bake. Config:
/// <code>
/// [Appearance]
///     ServerSideBaking = false   ; simulator-wide default for the wire flag
///     BakeSize = 1024            ; 512, 1024 or 2048
///     BakeQuality = 0.85
///
/// [&lt;Region Name&gt;]
///     ServerSideBaking = true    ; per-region override, same idiom as [AIS] AIS_Enabled
/// </code>
///
/// <para>
/// Everything the flag gates is add-only (ADR-001). On a region where it is off, the handshake carries the value
/// it always carried, no cap is advertised, no login bake runs, and <c>SendAppearance</c> emits the count-0
/// <c>AppearanceData</c> form — Firestorm keeps client-baking there exactly as before. The module still always
/// loads, so <c>appearance serverbake &lt;first&gt; &lt;last&gt;</c> exists on every region console.
/// </para>
/// </summary>
public class ServerSideBakingModule : ISharedRegionModule, IServerSideBaker
{
    private static readonly ILogger m_log = LoggerProvider.CreateLogger(typeof(ServerSideBakingModule));

    public const string ConfigSection = "Appearance";

    private readonly List<Scene> m_scenes = new();
    private readonly Dictionary<Scene, ServerSideBakingRegion> m_regions = new();

    /// <summary>
    /// One gate per agent around the shape write (<see cref="ApplyWornShape"/>): the freshness check, the apply and
    /// the save of one bake run before another bake's for the same agent may start. Held across nothing else.
    /// </summary>
    private readonly ConcurrentDictionary<UUID, SemaphoreSlim> m_shapeGates = new();
    private IBakeBackend m_backend;
    private AvatarBakeCompositor m_compositor;

    /// <summary>The cap the LL viewer POSTs to after every COF change (viewer contract V3).</summary>
    public const string CapName = "UpdateAvatarAppearance";

    /// <summary>The simulator-wide default for the wire flag; a <c>[&lt;Region Name&gt;]</c> section overrides it.</summary>
    public bool ServerSideBakingEnabled { get; private set; }
    public int BakeSize { get; private set; } = 1024;
    public double BakeQuality { get; private set; } = 0.85;

    /// <summary>[Appearance] MaxConcurrentBakes: the most bakes that run at once (see <see cref="LimitedBakeBackend"/>).</summary>
    public int MaxConcurrentBakes { get; private set; } = LimitedBakeBackend.DefaultMaxConcurrent(Environment.ProcessorCount);

    public string Name => "ServerSideBakingModule";
    public Type ReplaceableInterface => null;

    public void Initialise(IConfigSource source)
    {
        IConfig config = source.Configs[ConfigSection];
        if (config is not null)
        {
            ServerSideBakingEnabled = config.GetBoolean("ServerSideBaking", false);
            BakeSize = config.GetInt("BakeSize", 1024);
            BakeQuality = config.GetDouble("BakeQuality", 0.85);
            MaxConcurrentBakes = config.GetInt("MaxConcurrentBakes", MaxConcurrentBakes);
        }
        if (MaxConcurrentBakes < 1)
        {
            m_log.LogWarning("[SSB]: [Appearance] MaxConcurrentBakes {Max} is below 1; using 1", MaxConcurrentBakes);
            MaxConcurrentBakes = 1;
        }
        if (BakeSize is not (512 or 1024 or 2048))
        {
            m_log.LogWarning("[SSB]: [Appearance] BakeSize {Size} is not 512, 1024 or 2048; using 1024", BakeSize);
            BakeSize = 1024;
        }
        BakeQuality = Math.Clamp(BakeQuality, 0.1, 1.0);
        m_log.LogInformation("[SSB]: ServerSideBaking={Flag} (wire flag; not acted on before S3), BakeSize={Size}, BakeQuality={Quality}, MaxConcurrentBakes={Max}",
            ServerSideBakingEnabled, BakeSize, BakeQuality, MaxConcurrentBakes);
    }

    public void PostInitialise() { }
    public void Close() => (m_backend as IDisposable)?.Dispose();

    public void AddRegion(Scene scene)
    {
        scene.RegisterModuleInterface<IServerSideBaker>(this);
    }

    public void RemoveRegion(Scene scene)
    {
        scene.UnregisterModuleInterface<IServerSideBaker>(this);
        ServerSideBakingRegion region;
        lock (m_scenes)
        {
            m_scenes.Remove(scene);
            m_regions.Remove(scene, out region);
        }
        if (region is null) return;
        scene.UnregisterModuleInterface<IServerSideBakingRegion>(region);
        scene.EventManager.OnMakeRootAgent -= OnMakeRootAgent;
        scene.EventManager.OnRemovePresence -= region.Forget;
        scene.EventManager.OnRemovePresence -= ForgetShapeGate;
        scene.EventManager.OnAvatarAppearanceChange -= OnAvatarAppearanceChanged;
    }

    /// <summary>This region's state, or null on a region the module has not finished loading.</summary>
    public ServerSideBakingRegion RegionOf(Scene scene)
    {
        lock (m_scenes) return m_regions.TryGetValue(scene, out var r) ? r : null;
    }

    public void RegionLoaded(Scene scene)
    {
        // The per-region flag is resolved once, here, and everything wire-facing reads it off this object.
        var regionName = scene.RegionInfo?.RegionName;
        var enabled = ServerSideBakingRegion.ResolveEnabled(ServerSideBakingEnabled, scene.Config, regionName);
        var source = ServerSideBakingRegion.EnabledSource(scene.Config, regionName);

        // One line per region, naming which config decided. This is what an operator checks - after the
        // two global lines go in and a region section comes out, every region must say "on (global)".
        m_log.LogDebug("[SSB]: region {Region}: server-side baking {State} ({Source})",
            scene.Name, enabled ? "ON" : "off", source);

        // A Hypergrid visitor is not baked here (IServerSideBakingRegion.BakesFor): the account service, not the
        // user-management cache a foreign grid can write names into, says who is local: an account it holds counts
        // only when it is local to this grid (UserAccount.LocalToGrid). With no account service to ask, every agent
        // counts as local, as before visitors were told apart.
        var region = new ServerSideBakingRegion(enabled, new CofHandshake(), agentId =>
            scene.UserAccountService is not { } accounts
            || accounts.GetUserAccount(scene.RegionInfo.ScopeID, agentId) is { LocalToGrid: true });
        lock (m_scenes)
        {
            m_scenes.Add(scene);
            m_regions[scene] = region;
        }
        scene.RegisterModuleInterface<IServerSideBakingRegion>(region);

        if (enabled)
        {
            // V3: the viewer POSTs here after every COF change. V1: bit 0 of RegionProtocols is what makes it do
            // so, and LLClientView reads that off the same object.
            scene.EventManager.OnRegisterCaps += (agentID, caps) => RegisterCaps(scene, agentID, caps);
            scene.EventManager.OnMakeRootAgent += OnMakeRootAgent;
            scene.EventManager.OnRemovePresence += region.Forget;
            scene.EventManager.OnRemovePresence += ForgetShapeGate;
            scene.EventManager.OnAvatarAppearanceChange += OnAvatarAppearanceChanged;
            m_log.LogDebug(
                "[SSB]: region {Region} has server-side baking ON: RegionProtocols bit 0 set, {Cap} advertised, "
                + "login bake armed, appearances carry AppearanceData. Firestorm there will stop client-baking.",
                scene.Name, CapName);
        }
        else
        {
            m_log.LogDebug("[SSB]: region {Region} has server-side baking off; the wire is unchanged there", scene.Name);
        }

        scene.AddCommand(
            "Users", this, "appearance serverbake",
            "appearance serverbake <first-name> <last-name>",
            "Bake the avatar's current wearables on the server, store the bakes as assets, write them into the avatar's "
            + "texture entry and send the appearance. (Not 'appearance rebake', which asks the viewer to re-upload its own bakes.)",
            HandleServerBakeCommand);
    }

    /// <summary>The backend is created on first use so a region without any bake never loads the compositor's resources.</summary>
    private IBakeBackend Backend
    {
        get
        {
            if (m_backend is null)
            {
                lock (m_scenes)
                {
                    if (m_backend is null)
                    {
                        m_compositor = new AvatarBakeCompositor();
                        m_backend = new LimitedBakeBackend(new SkiaBakeBackend(m_compositor) { Quality = BakeQuality }, m_compositor, MaxConcurrentBakes);
                    }
                }
            }
            return m_backend;
        }
    }

    // ------------------------------------------------------------------ IServerSideBaker

    public async Task<BakeOutcome> BakeAsync(ScenePresence sp, BakeReason reason, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(sp);

        // A queued bake can outlive the presence's time as root here. The login bake is queued when the agent is
        // made root, and a teleport or crossing that leaves before it runs turns this presence into a child agent:
        // the agent is root in another region now, whose own MakeRootAgent queued the bake there (OnMakeRootAgent
        // runs on every arrival, not only at login). There is nothing to bake for here and nobody to send it to.
        if (sp.IsChildAgent)
        {
            m_log.LogDebug("[SSB]: bake for {Name} ({Agent}) reason={Reason} not run: the agent is a child agent here", sp.Name, sp.UUID, reason);
            return new BakeOutcome(sp.UUID, reason, Array.Empty<ChannelOutcome>(), 0);
        }

        // A queued bake can outlive its presence. Logging out with an appearance save pending flushes that save
        // (AvatarFactoryModule.FlushAppearanceSaveOnClose), which raises the change trigger; Scene.RemoveClient
        // then disposes the presence, and ScenePresence.Dispose sets Appearance to null. So the appearance is read
        // once, here, and the bake uses that object throughout.
        var appearance = sp.Appearance;
        if (appearance is null)
        {
            m_log.LogDebug("[SSB]: bake for {Name} ({Agent}) reason={Reason} not run: the presence has closed", sp.Name, sp.UUID, reason);
            return new BakeOutcome(sp.UUID, reason, Array.Empty<ChannelOutcome>(), 0);
        }

        var scene = sp.Scene;
        var backend = Backend;

        var cofVersion = CofVersionOf(scene, sp.UUID);
        var region = RegionOf(scene);

        // Step 0: refuse a bake whose wearable set has lost a body part since the last one. Composing from a
        // set with no skin produces a valid-looking bake of nothing, and storing it replaces the good bakes on the
        // avatar and in the index (before v1.1.3 it also deleted them). Observed 2026-09-05: four unresolvable
        // item ids emptied slots 1-4 and the CofChanged bake that followed stored 4 and superseded 4.
        var refusal = region?.RefusalForBodyPartLoss(sp.UUID, appearance.Wearables);
        if (refusal is not null)
        {
            m_log.LogWarning("[SSB]: bake for {Name} ({Agent}) reason={Reason} REFUSED: {Reason2}",
                sp.Name, sp.UUID, reason, refusal);
            return new BakeOutcome(sp.UUID, reason, Array.Empty<ChannelOutcome>(), 0);
        }

        // steps 2, 4-6, scene-free; the ADR-004 index in the avatar service is read for the reuse decision and
        // written back at the end of the run
        // The bake runs from a copy of the worn set, so that when it ends it can tell whether the outfit has moved on.
        var bakedFrom = CopyWearables(appearance.Wearables);
        var outcome = await Task.Run(() => BakeOrchestrator.Run(sp.UUID, reason, bakedFrom, appearance.VisualParams, appearance,
            scene.AssetService, scene.AvatarService, backend, m_compositor, BakeSize, cofVersion, ct), ct).ConfigureAwait(false);

        // The presence can also close while the bake runs. The bake itself is kept: it is stored and its index
        // written, which is where the next login's bake finds it. Nothing is written back, though: the region
        // forgot the agent on close (ServerSideBakingRegion.Forget), and recording now would put back what that
        // removed, for an agent that is no longer here. There is nobody to send to either.
        var closed = sp.IsDeleted;
        var live = outcome.Count(ChannelStatus.Baked) + outcome.Count(ChannelStatus.Reused) > 0;
        if (closed)
            m_log.LogDebug("[SSB]: bake for {Name} ({Agent}) reason={Reason}: the presence closed during the bake; stored, not recorded or sent",
                sp.Name, sp.UUID, reason);

        // Record the bake before sending: SendAppearanceToAgentNF asks IServerSideBakingRegion for the version,
        // and an appearance sent before the record would go out without its AppearanceData block. RecordBake
        // ignores the call on a flag-off region, which is what keeps a console bake there off the wire.
        if (live && !closed)
        {
            region?.RecordBake(sp.UUID, cofVersion);
            // The baseline for the next body-part check is what a bake actually succeeded from, never what one
            // was refused for: recording a refused set would let the second attempt through unchallenged.
            region?.RecordGoodBodyParts(sp.UUID, appearance.Wearables);

            // Where this region bakes for the agent, no viewer sends AgentSetAppearance, so the sliders and the
            // size are set here or nowhere (see ApplyWornShape). Elsewhere - a flag-off region, a Hypergrid visitor,
            // an NPC - the viewer's or the NPC's own values stay. The presence is checked again here, not only
            // when the bake started: an agent that crossed or teleported away during the bake is a child here
            // now, and the region it went to owns its appearance and its record.
            if (region is not null && region.BakesFor(sp.UUID) && !sp.IsNPC && outcome.VisualParams is not null)
            {
                // Bakes for one agent are not serialised: a login bake and a change bake can overlap and end out of
                // order. A bake whose worn set is no longer the presence's must not put back the older outfit's
                // sliders and height over a newer bake's; the bake of the current set applies them. The check, the
                // apply and the save are one step per agent, so an older bake's save cannot land after a newer one's.
                var gate = await EnterShapeGateAsync(sp.UUID).ConfigureAwait(false);
                try
                {
                    if (sp.IsChildAgent || sp.IsDeleted)
                        m_log.LogDebug("[SSB]: bake for {Name} ({Agent}) reason={Reason}: the presence left or closed during the bake; its sliders and height are not applied",
                            sp.Name, sp.UUID, reason);
                    else if (!ReferenceEquals(sp.Appearance, appearance))
                        // a crossing out and back (ScenePresence.CopyFrom) gave the presence a new appearance; this
                        // bake's is detached, and whatever bakes the new one applies its sliders and height
                        m_log.LogDebug("[SSB]: bake for {Name} ({Agent}) reason={Reason}: the presence's appearance was replaced during the bake; its sliders and height are not applied",
                            sp.Name, sp.UUID, reason);
                    else if (!SameWearables(bakedFrom, appearance.Wearables))
                        m_log.LogDebug("[SSB]: bake for {Name} ({Agent}) reason={Reason}: the outfit changed during the bake; its sliders and height are not applied",
                            sp.Name, sp.UUID, reason);
                    else
                        ApplyWornShape(sp, appearance, outcome, scene.AvatarService);
                }
                finally
                {
                    gate.Release();
                }
            }
        }

        // step 7: send to everyone in view and to self. A reused channel is sent exactly like a fresh one — the
        // reason for the bake may be that nobody has seen it yet.
        //
        // No QueueAppearanceSave here, deliberately. A bake changes the baked faces of the TextureEntry, and
        // the avatar service does not persist those at all: AvatarData(AvatarAppearance) carries the serial,
        // height, wearables, visual params and attachments and nothing else (IAvatarService.cs:142-189), so a
        // save would only cost a write and set off another bake. The bake index written above IS the persistence
        // of the baked faces; AvatarService.SetAvatar leaves its rows alone. The visual params and height a bake
        // changes are saved on their own by ApplyWornShape, which sets off nothing.
        // A run that only reset unused slots (every other channel failed) still changed faces and is sent too.
        if ((live || outcome.Count(ChannelStatus.Cleared) > 0) && !closed)
        {
            sp.SendAppearanceToAllOtherAgents();
            sp.SendAppearanceToAgent(sp);
        }

        // step 8: one line per bake, carrying the phase split, and the fidelity evidence at DEBUG. A bake runs on
        // every login and every outfit change, so a normal one is written at DEBUG; the line is INFORMATION only
        // when the bake failed, partly failed, or took longer than SlowBakeMs.
        var t = outcome.Timings;
        m_log.Log(LogLevelFor(outcome), "[SSB]: bake for {Name} ({Agent}) reason={Reason}: {Summary} in {Ms} ms [{Split}, other={Other} ms]",
            sp.Name, sp.UUID, reason, Summarise(outcome), outcome.ElapsedMs, t.Summary,
            Math.Max(0, outcome.ElapsedMs - (long)t.Accounted.TotalMilliseconds));
        if (m_log.IsEnabled(LogLevel.Debug))
            foreach (var c in outcome.Channels)
            {
                if (c.Fidelity.Refusals.Count > 0) m_log.LogDebug("[SSB]: {Channel} refusals: {R}", c.Channel, string.Join("; ", c.Fidelity.Refusals));
                if (c.Fidelity.MissingTextures.Count > 0) m_log.LogDebug("[SSB]: {Channel} missing textures: {T}", c.Channel, string.Join(", ", c.Fidelity.MissingTextures));
                if (c.Fidelity.UnsupportedLayers.Count > 0) m_log.LogDebug("[SSB]: {Channel} unsupported layers: {L}", c.Channel, string.Join(" | ", c.Fidelity.UnsupportedLayers));
                foreach (var note in c.Fidelity.Notes) m_log.LogDebug("[SSB]: {Channel} layer {Note}", c.Channel, note);
            }
        return outcome;
    }

    /// <summary>For tests: called when a bake has to wait for the agent's shape gate because another bake holds it.</summary>
    internal Action<UUID> ShapeGateWaiting { get; set; }

    /// <summary>
    /// Enter the agent's shape gate. A gate that <see cref="ForgetShapeGate"/> dropped while this call waited for it is
    /// left again and the current one taken, so two bakes never hold different gates for one agent.
    /// </summary>
    private async Task<SemaphoreSlim> EnterShapeGateAsync(UUID agentId)
    {
        while (true)
        {
            var gate = m_shapeGates.GetOrAdd(agentId, _ => new SemaphoreSlim(1, 1));
            if (!gate.Wait(0))
            {
                ShapeGateWaiting?.Invoke(agentId);
                await gate.WaitAsync().ConfigureAwait(false);
            }
            if (m_shapeGates.TryGetValue(agentId, out var current) && ReferenceEquals(current, gate))
                return gate;
            gate.Release();
        }
    }

    /// <summary>Drop the agent's shape gate when its presence leaves, unless a bake holds it now.</summary>
    private void ForgetShapeGate(UUID agentId)
    {
        if (!m_shapeGates.TryGetValue(agentId, out var gate) || !gate.Wait(0)) return;
        try { m_shapeGates.TryRemove(new KeyValuePair<UUID, SemaphoreSlim>(agentId, gate)); }
        finally { gate.Release(); }
    }

    /// <summary>A copy of a worn set: the item and asset of every layer, in order.</summary>
    private static AvatarWearable[] CopyWearables(AvatarWearable[] wearables)
    {
        if (wearables is null) return null;
        var copy = new AvatarWearable[wearables.Length];
        for (var type = 0; type < wearables.Length; type++)
        {
            copy[type] = new AvatarWearable();
            var slot = wearables[type];
            if (slot is null) continue;
            for (var j = 0; j < slot.Count; j++) copy[type].Add(slot[j].ItemID, slot[j].AssetID);
        }
        return copy;
    }

    /// <summary>Whether two worn sets hold the same item and asset in every layer of every type, in the same order.</summary>
    private static bool SameWearables(AvatarWearable[] a, AvatarWearable[] b)
    {
        if (a is null || b is null) return a is null && b is null;
        var types = Math.Max(a.Length, b.Length);
        for (var type = 0; type < types; type++)
        {
            var x = type < a.Length ? a[type] : null;
            var y = type < b.Length ? b[type] : null;
            var n = x?.Count ?? 0;
            if (n != (y?.Count ?? 0)) return false;
            for (var j = 0; j < n; j++)
                if (x[j].ItemID != y[j].ItemID || x[j].AssetID != y[j].AssetID) return false;
        }
        return true;
    }

    /// <summary>
    /// Put the sliders the bake composited from (<see cref="BakeOutcome.VisualParams"/>: the worn wearables' own
    /// values) into the appearance with the body size they give, and resize the presence when its box changes, as
    /// <c>AvatarFactoryModule.SetAppearance</c> does for <c>AgentSetAppearance</c>. A viewer does not send
    /// <c>AgentSetAppearance</c> to a region that bakes: the Linden Lab viewer has no caller for it
    /// (<c>LLVOAvatarSelf::sendAppearanceMessage</c> is never called), and Firestorm's
    /// <c>LLAgent::sendAgentSetAppearance</c> returns when the region's central bake version (RegionProtocols bit 0)
    /// is set. Without this, other viewers kept drawing the previous shape after an outfit change and the
    /// collision height stayed the previous one.
    ///
    /// <para>
    /// The two values the avatar record keeps for them, <c>VisualParams</c> and <c>AvatarHeight</c>, are saved every
    /// time, so the next login starts with this shape. Saving only when the presence's values changed would leave a
    /// record that a failed or overwritten write made stale wrong for good, since the next bake finds nothing
    /// changed. They are written with <see cref="IAvatarService.SetItems"/>, which writes those two keys and nothing
    /// else and raises no event. <c>QueueAppearanceSave</c> is not used: its save raises
    /// <c>OnAvatarAppearanceChange</c>, which starts another bake. The caller holds the agent's shape gate.
    /// </para>
    /// </summary>
    private static void ApplyWornShape(ScenePresence sp, AvatarAppearance appearance, BakeOutcome outcome, IAvatarService avatars)
    {
        if (outcome.VisualParams is null || outcome.BodySize is not { } size) return;

        var oldBox = appearance.AvatarBoxSize;
        var oldOffset = appearance.AvatarFeetOffset;
        appearance.SetVisualParams(outcome.VisualParams);
        appearance.SetSize(size);
        if (appearance.AvatarBoxSize != oldBox || appearance.AvatarFeetOffset != oldOffset)
            sp.SetSize(appearance.AvatarBoxSize, appearance.AvatarFeetOffset);

        if (avatars is null) return;
        try
        {
            // AvatarData writes both values exactly as a full appearance save does.
            var data = new AvatarData(appearance).Data;
            if (!avatars.SetItems(sp.UUID, ["VisualParams", "AvatarHeight"], [data["VisualParams"], data["AvatarHeight"]]))
                m_log.LogWarning("[SSB]: could not save the shape of {Name} ({Agent}); the next login starts from the previous one until it is baked",
                    sp.Name, sp.UUID);
        }
        catch (Exception ex)
        {
            m_log.LogWarning(ex, "[SSB]: could not save the shape of {Name} ({Agent})", sp.Name, sp.UUID);
        }
    }

    /// <summary>
    /// A bake slower than this is logged at Information. Bake times on a running grid: a bake that reuses the stored
    /// bakes takes tens of milliseconds (median 45 ms, 99th percentile 348 ms) and one that composites takes about a
    /// second (median 1.0 s, 95th percentile 1.8 s), so five seconds is several times what a healthy bake needs and
    /// only a stalled asset or avatar service gets there.
    /// </summary>
    public const long SlowBakeMs = 5000;

    /// <summary>
    /// The level of a bake's log line: Information when a channel failed, when the bake index could not be written
    /// for a bake that produced live channels, or when the bake took longer than <see cref="SlowBakeMs"/>; Debug otherwise.
    /// </summary>
    public static LogLevel LogLevelFor(BakeOutcome o)
    {
        if (o.ElapsedMs > SlowBakeMs || o.Count(ChannelStatus.Failed) > 0) return LogLevel.Information;
        var live = o.Count(ChannelStatus.Baked) + o.Count(ChannelStatus.Reused) > 0;
        return live && !o.IndexWritten ? LogLevel.Information : LogLevel.Debug;
    }

    private static string Summarise(BakeOutcome o)
        => string.Join(", ", o.Channels.Where(c => c.Status != ChannelStatus.Skipped).Select(c => $"{c.Channel}={c.Status}{(c.Status == ChannelStatus.Failed ? $"({c.Reason})" : "")}"))
           + $" [{o.Count(ChannelStatus.Skipped)} skipped]"
           + $" reused {o.Count(ChannelStatus.Reused)}/{o.Count(ChannelStatus.Baked) + o.Count(ChannelStatus.Reused)}"
           + (o.Superseded.Count > 0 ? $", superseded {o.Superseded.Count}" : "")
           + (o.IndexWritten ? "" : ", index NOT written");

    /// <summary>
    /// The Current Outfit folder's version, stored with the bake as <c>BakeCOFVersion</c> (ADR-006: the sim reads
    /// the COF folder's own <c>Version</c> and needs no AIS). Zero when there is no inventory service or no COF.
    /// </summary>
    private static int CofVersionOf(Scene scene, UUID agentId) => CofVersionOf(scene?.InventoryService, agentId);

    /// <summary>
    /// The same read, over the service alone, so the identity with AIS's number is testable. AIS reports the COF
    /// version from the very same field — <c>AisMutation.ReportVersion</c> writes <c>(int)folder.Version</c> of
    /// the <see cref="InventoryFolderBase"/> it gets back from the same <see cref="IInventoryService"/>, and
    /// <c>AisEnvelope.Category</c> does the same for <c>version</c>. So the <c>cof_version</c> the viewer sends
    /// back and the number read here are one quantity with one writer, the data layer's folder-version bump.
    /// </summary>
    public static int CofVersionOf(IInventoryService inventory, UUID agentId)
    {
        try
        {
            var cof = inventory?.GetFolderForType(agentId, FolderType.CurrentOutfit);
            return cof?.Version ?? 0;
        }
        catch (Exception ex)
        {
            m_log.LogDebug(ex, "[SSB]: could not read the COF version for {Agent}", agentId);
            return 0;
        }
    }

    // ------------------------------------------------------------------ the cap and the login trigger

    /// <summary>
    /// Register <c>UpdateAvatarAppearance</c> for one agent. Only ever called on a flag-on region: advertising it
    /// where the flag is off would tell the viewer to expect server bakes that are not coming.
    /// </summary>
    private void RegisterCaps(Scene scene, UUID agentID, Caps caps)
    {
        // a visitor's viewer bakes it, and is never told this region bakes, so it never asks
        if (RegionOf(scene) is { } region && !region.BakesFor(agentID))
            return;

        string capPath = "/" + UUID.Random();
        caps.RegisterSimpleHandler(CapName,
            new SimpleStreamHandler(capPath, (httpRequest, httpResponse) => HandleUpdateAvatarAppearance(httpRequest, httpResponse, scene, agentID)));
        m_log.LogDebug("[SSB]: registered {Cap} at {Path} for agent {Agent} in {Region}", CapName, capPath, agentID, scene.Name);
    }

    /// <summary>
    /// The §4.3 handshake over HTTP. The viewer POSTs <c>{cof_version:N}</c> after every COF change (V3) and
    /// expects <c>{success, expected, error}</c>. The decision itself is <see cref="CofHandshake"/>, which knows
    /// nothing about HTTP; this method reads the body, reads the folder version fresh (ADR-006), and turns the
    /// verdict into a bake and a response.
    /// </summary>
    private void HandleUpdateAvatarAppearance(IOSHttpRequest httpRequest, IOSHttpResponse httpResponse, Scene scene, UUID agentID)
    {
        if (httpRequest.HttpMethod != "POST")
        {
            httpResponse.StatusCode = (int)HttpStatusCode.NotFound;
            return;
        }

        var region = RegionOf(scene);
        if (region is null || !region.ServerSideBakingEnabled)
        {
            WriteCapResult(httpResponse, false, -1, "server-side baking is not enabled on this region");
            return;
        }

        int clientVersion;
        try
        {
            var body = (OSDMap)OSDParser.DeserializeLLSDXml(httpRequest.InputStream);
            clientVersion = body is not null && body.TryGetValue("cof_version", out var v) ? v.AsInteger() : -1;
        }
        catch (Exception)
        {
            httpResponse.StatusCode = (int)HttpStatusCode.BadRequest;
            return;
        }

        ScenePresence sp = scene.GetScenePresence(agentID);
        if (sp is null || sp.IsChildAgent)
        {
            WriteCapResult(httpResponse, false, -1, "no root presence for this agent here");
            return;
        }

        // ADR-006: read the folder's Version fresh, never a cached copy. AIS mutates the same field, so the
        // number the viewer sends and the number read here are the same quantity (see AisMutation.ReportVersion).
        int serverVersion = CofVersionOf(scene, agentID);
        CofDecision decision = region.Handshake.Decide(agentID, clientVersion, serverVersion, () => CofVersionOf(scene, agentID), DateTime.UtcNow);

        if (decision.Verdict == CofVerdict.LivelockBake)
            m_log.LogWarning("[SSB]: anti-livelock for {Name} ({Agent}) in {Region}: {Reason}", sp.Name, agentID, scene.Name, decision.Reason);

        if (!decision.Success)
        {
            m_log.LogDebug("[SSB]: {Cap} for {Name}: stale — {Reason}", CapName, sp.Name, decision.Reason);
            WriteCapResult(httpResponse, false, decision.Version, null);
            return;
        }

        // Q-16: do NOT bake here. The POST is the viewer telling us its COF moved, and it arrives before the
        // region has resolved the new items to asset ids. The POST arrives ahead of the appearance save that
        // resolves them, and that save is up to DelayBeforeAppearanceSave (5 s) away — the only interval here
        // that is measured. Baking now would composite an outfit whose wearables still carry UUID.Zero asset ids
        // and store the result as if it were the new look.
        //
        // But DO read the folder. On a bit-0 region this POST is the only notice the sim gets that the worn
        // SET changed - the LL viewer's AgentIsNowWearing is a four-item dummy with no callers
        // (llagentwearables.cpp:819-851), so nothing else turns a COF link into a wearable. Without this the save
        // below persists the wearables the sim already had and the bake reuses every channel, which is exactly
        // what was seen in practice: two shirts linked in the COF, one shirt in the Avatars record.
        if (!ApplyCofToWearables(scene, sp, out var cofError) && cofError is not null)
            m_log.LogWarning(cofError, "[SSB]: could not read the COF for {Name}; the wearables are left as they are", sp.Name);

        // Instead the cap joins the same path the legacy route already takes: queue an appearance save, and let
        // the bake happen when that save completes (OnAvatarAppearanceChanged). Both signals therefore converge
        // on one trigger and one ordering. The queue is keyed by agent, so a POST arriving alongside an
        // AgentIsNowWearing costs nothing extra.
        scene.AvatarFactory?.QueueAppearanceSave(agentID);

        WriteCapResult(httpResponse, true, decision.Version, null);
    }

    /// <summary>
    /// Read the agent's Current Outfit Folder and put every wearable link it holds into the presence's
    /// <see cref="AvatarAppearance.Wearables"/>, in the viewer's order. The rules are
    /// <see cref="CofWearables.Derive"/>'s; this is only the read.
    ///
    /// <para>
    /// A link is kept when its target resolves in this region and is a wearable. A link whose target cannot be
    /// read is dropped rather than guessed at, which is what makes the unresolvable-link rule hold: its type then looks
    /// untouched by this read and keeps what the agent already wears, instead of being emptied by an inventory
    /// lookup that failed.
    /// </para>
    ///
    /// <para>
    /// Returns true when the folder was read, whether or not the worn set changed. Returns false, and leaves the
    /// wearables as they are, when there is no inventory service, no Current Outfit folder or no content to read;
    /// <paramref name="error"/> is the exception when the read threw, otherwise null. The caller decides what to log.
    /// </para>
    /// </summary>
    private static bool ApplyCofToWearables(Scene scene, ScenePresence sp, out Exception error)
    {
        var read = ReadCof(scene?.InventoryService, sp, out error);
        if (read is null) return false;
        ApplyCofRead(sp, read);
        return true;
    }

    /// <summary>The wearable links of a Current Outfit folder, as <see cref="ReadCof"/> read them.</summary>
    private sealed record CofRead(List<CofWearableLink> Links, List<CofUnresolvedLink> Unresolved);

    /// <summary>
    /// The read half of <see cref="ApplyCofToWearables"/>: the folder's wearable links, or null when there is no
    /// inventory service, no folder or no content, or the read threw (<paramref name="error"/>). It changes nothing.
    /// </summary>
    private static CofRead ReadCof(IInventoryService inventory, ScenePresence sp, out Exception error)
    {
        error = null;
        if (inventory is null || sp is null) return null;

        List<CofWearableLink> links;
        var unresolved = new List<CofUnresolvedLink>();
        try
        {
            var cof = inventory.GetFolderForType(sp.UUID, FolderType.CurrentOutfit);
            if (cof is null) return null;
            var content = inventory.GetFolderContent(sp.UUID, cof.ID);
            if (content?.Items is null) return null;

            links = new List<CofWearableLink>(content.Items.Count);
            foreach (var link in content.Items)
            {
                if (link is null || link.AssetType != (int)AssetType.Link) continue;
                if (link.AssetID.IsZero()) { unresolved.Add(new CofUnresolvedLink(link.Description, link.InvType)); continue; }   // a link to nothing
                var target = inventory.GetItem(sp.UUID, link.AssetID);
                if (target is null) { unresolved.Add(new CofUnresolvedLink(link.Description, link.InvType)); continue; }
                if (target.InvType != (int)InventoryType.Wearable) continue;   // an attachment or a gesture link
                var type = (int)(target.Flags & 0xff);
                if (type < 0 || type >= AvatarWearable.MAX_WEARABLES) { unresolved.Add(new CofUnresolvedLink(link.Description, (int)InventoryType.Wearable)); continue; }
                links.Add(new CofWearableLink(link.ID, link.Description, target.ID, type, target.AssetID));
            }
            if (unresolved.Count > 0)
                m_log.LogWarning("[SSB]: {Count} COF link(s) for {Name} name an item this region cannot resolve as a wearable; a type they name keeps what the agent wears, and without a readable type this read drops no clothing (S8)", unresolved.Count, sp.Name);
        }
        catch (Exception ex)
        {
            error = ex;
            return null;
        }

        return new CofRead(links, unresolved);
    }

    /// <summary>The apply half of <see cref="ApplyCofToWearables"/>: <see cref="CofWearables.Derive"/> over a finished read.</summary>
    /// <remarks>
    /// The appearance is read once: ScenePresence.Dispose sets it to null when the presence closes, which can happen
    /// at any time on another thread. Returns false, changing nothing, when the presence has closed.
    /// </remarks>
    private static bool ApplyCofRead(ScenePresence sp, CofRead read)
    {
        var appearance = sp.Appearance;
        if (appearance is null) return false;

        var derived = CofWearables.Derive(appearance.Wearables, read.Links, read.Unresolved, out var changed);
        if (!changed) return true;

        appearance.Wearables = derived;
        m_log.LogDebug("[SSB]: {Name}'s worn set from the COF: {Summary}", sp.Name, DescribeWearables(derived));
        return true;
    }

    /// <summary>"Shirt x2, Pants" — the worn types and how many of each, for the log.</summary>
    private static string DescribeWearables(AvatarWearable[] wearables)
    {
        var parts = new List<string>();
        for (var type = 0; type < wearables.Length; type++)
        {
            var count = wearables[type]?.Count ?? 0;
            if (count == 0) continue;
            parts.Add(count == 1 ? $"{(WearableType)type}" : $"{(WearableType)type} x{count}");
        }
        return parts.Count == 0 ? "nothing" : string.Join(", ", parts);
    }

    /// <summary>The V3 response body: <c>success</c> always, <c>expected</c> when there is a version to quote, <c>error</c> when there is something to say.</summary>
    private static void WriteCapResult(IOSHttpResponse response, bool success, int expected, string error)
    {
        var map = new OSDMap { ["success"] = success };
        if (expected >= 0) map["expected"] = expected;
        if (!string.IsNullOrEmpty(error)) map["error"] = error;
        response.RawBuffer = Util.UTF8NBGetbytes(OSDParser.SerializeLLSDXmlString(map));
        response.StatusCode = (int)HttpStatusCode.OK;
    }

    /// <summary>
    /// The change trigger (Design Brief §4.6, Ledger Q-16). Fires when the region has finished applying an
    /// appearance change <b>and</b> persisted it — <c>AvatarFactoryModule.SaveAppearance</c> raises it right after
    /// <c>SetAppearanceAssets</c> has resolved every worn item to its asset id and the avatar service has stored
    /// the result. Baking any earlier composites an outfit whose wearables are still <c>UUID.Zero</c>.
    ///
    /// <para>
    /// <b>Both signal paths reach here.</b> The legacy route arrives as <c>AgentIsNowWearing</c> and queues a save
    /// in <c>Client_OnAvatarNowWearing</c> (<c>AvatarFactoryModule.cs:1292</c>); the cap route now queues one too
    /// (see <see cref="HandleUpdateAvatarAppearance"/>). Attachment changes and the login/teleport cache check
    /// also queue saves, so this fires for those as well — deliberately. A spurious trigger costs one hash check
    /// per channel and re-sends the appearance; a missed one leaves the avatar wrong until relog, so the bias is
    /// towards triggering.
    /// </para>
    ///
    /// <para>Runs on the appearance-save thread pool thread. The bake goes to its own work item so a slow bake
    /// cannot hold up the rest of the save queue.</para>
    /// </summary>
    private void OnAvatarAppearanceChanged(ScenePresence sp)
    {
        if (sp is null || sp.IsChildAgent || sp.IsNPC) return;
        var scene = sp.Scene;
        var region = RegionOf(scene);
        if (region is null || !region.BakesFor(sp.UUID)) return;

        if (!region.TryClaimChangeBake(sp.UUID, DateTime.UtcNow))
        {
            m_log.LogDebug("[SSB]: change bake for {Name} coalesced into the one just done", sp.Name);
            return;
        }

        Util.FireAndForget(_ =>
        {
            try
            {
                // BakeAsync sends the appearance itself when anything is live, reused included, so a change whose
                // hashes all match still reaches the viewer — which it must, because the viewer is waiting for an
                // AvatarAppearance it can accept and will not re-request one.
                BakeAsync(sp, BakeReason.CofChanged, CancellationToken.None).GetAwaiter().GetResult();
            }
            catch (Exception ex)
            {
                m_log.LogError(ex, "[SSB]: change bake for {Name} threw", sp.Name);
            }
        }, null, "SSB change bake");
    }

    /// <summary>
    /// Login-time bake (Design Brief §4.2 step 1). Only armed on flag-on regions. It runs off the login thread:
    /// a bake is ~2.8 s cold and must never sit in the path that makes the agent root.
    ///
    /// <para>A warm agent — one whose stored bakes still match its wearables — costs about 70 ms and stores
    /// nothing, so this is cheap for everyone but a first login or an outfit change (Ledger Q-10).</para>
    /// </summary>
    private void OnMakeRootAgent(ScenePresence sp)
    {
        if (sp is null || sp.IsChildAgent || sp.IsNPC) return;
        var scene = sp.Scene;
        if (RegionOf(scene) is not { } region || !region.BakesFor(sp.UUID)) return;

        Util.FireAndForget(_ =>
        {
            try
            {
                LoginBakeAsync(sp, CancellationToken.None).GetAwaiter().GetResult();
            }
            catch (Exception ex)
            {
                m_log.LogError(ex, "[SSB]: login bake for {Name} threw", sp.Name);
            }
        }, null, "SSB login bake");
    }

    /// <summary>
    /// The login bake: the worn set is read from the Current Outfit folder first, by the same read and the same
    /// rules as the <c>UpdateAvatarAppearance</c> cap (<see cref="ApplyCofToWearables"/>, <see cref="CofWearables.Derive"/>),
    /// and then baked.
    ///
    /// <para>
    /// The presence arrives with the wearables of the stored avatar record. Before this read, the login bake
    /// composited those, and the record can be stale: it may still list a wearable the folder no longer links.
    /// The viewer's own rebake request at login applies the folder, but its bake comes from the appearance save it
    /// queues (<c>DelayBeforeAppearanceSave</c>, 5 s, then <see cref="OnAvatarAppearanceChanged"/>), and that
    /// appearance carries the same COF version as the login one. Viewers drop an appearance for their own avatar
    /// whose COF version is not above the last one received (the LL viewer's
    /// <c>LLVOAvatar::processAvatarAppearance</c>, "Stale appearance received"), so the corrected bake never
    /// replaced the stale one. Reading the folder here makes the first appearance the one the folder describes.
    /// </para>
    ///
    /// <para>
    /// When the folder cannot be read, or the read has not answered within <see cref="LoginCofReadTimeout"/>, the bake
    /// uses the record's wearables, as before, and one warning says so. A read that answers after the limit is
    /// dropped: the bake it would have changed has gone out, and the viewer's rebake request reads the folder again.
    /// NPCs have no Current Outfit folder and are baked from the appearance they were given.
    /// </para>
    /// </summary>
    /// <summary>
    /// How long the login bake waits for the Current Outfit read before it bakes the stored record's wearables instead:
    /// 5 s, the default <c>DelayBeforeAppearanceSave</c>, after which the viewer's own rebake request would bring the
    /// folder's outfit anyway. The module has no other limit on an inventory read; the remote inventory connector's
    /// limit is per request (<c>[InventoryService] RemoteRequestTimeout</c>, 100 s by default), and the read makes one
    /// request per link in the folder.
    /// </summary>
    public TimeSpan LoginCofReadTimeout { get; set; } = TimeSpan.FromSeconds(5);

    public async Task<BakeOutcome> LoginBakeAsync(ScenePresence sp, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(sp);
        // A presence that has left (child) or closed (no appearance) since the bake was queued needs no read; BakeAsync
        // ends such a bake quietly.
        if (!sp.IsNPC && !sp.IsChildAgent && sp.Appearance is not null)
        {
            // The read runs on its own task so that a slow inventory service holds it, not the bake. Its result is used
            // only if it answers within the limit.
            var inventory = sp.Scene?.InventoryService;
            Exception error = null;
            var read = Task.Run(() => { var r = ReadCof(inventory, sp, out var e); error = e; return r; });
            var timeout = LoginCofReadTimeout;
            var answered = await Task.WhenAny(read, Task.Delay(timeout, ct)).ConfigureAwait(false) == read;
            var result = answered ? read.Result : null;
            // The resident can leave or log out while the folder is read (a logout ~70 ms after login closes the
            // presence, and ScenePresence.Dispose sets Appearance to null): then there is nothing to apply the read
            // to, and BakeAsync ends the bake quietly.
            if (sp.IsChildAgent || sp.IsDeleted || sp.Appearance is null)
                m_log.LogDebug("[SSB]: login bake for {Name} ({Agent}): the presence left or closed during the Current Outfit read; the read is not applied",
                    sp.Name, sp.UUID);
            else if (result is not null)
                ApplyCofRead(sp, result);
            else
                m_log.LogWarning(answered ? error : null,
                    "[SSB]: could not read the Current Outfit for {Name} ({Agent}) at login{Within}; the login bake uses the wearables of the stored avatar record",
                    sp.Name, sp.UUID, answered ? "" : $" within {timeout.TotalSeconds:0.###} s");
        }
        return await BakeAsync(sp, BakeReason.Login, ct).ConfigureAwait(false);
    }

    // ------------------------------------------------------------------ console

    private void HandleServerBakeCommand(string module, string[] cmd)
    {
        if (cmd.Length != 4)
        {
            MainConsole.Instance.Output("Usage: appearance serverbake <first-name> <last-name>");
            return;
        }
        string firstname = cmd[2], lastname = cmd[3];
        List<Scene> scenes;
        lock (m_scenes) scenes = new List<Scene>(m_scenes);
        var found = false;
        foreach (var scene in scenes)
        {
            ScenePresence sp = scene.GetScenePresence(firstname, lastname);
            if (sp is null || sp.IsChildAgent) continue;
            found = true;
            BakeOutcome outcome;
            try { outcome = BakeAsync(sp, BakeReason.Console, CancellationToken.None).GetAwaiter().GetResult(); }
            catch (Exception ex)
            {
                MainConsole.Instance.Output("Server bake for {0} in {1} threw: {2}", sp.Name, scene.RegionInfo.RegionName, ex.Message);
                m_log.LogError(ex, "[SSB]: console bake for {Name} threw", sp.Name);
                continue;
            }
            var sb = new StringBuilder();
            sb.AppendLine($"Server bake for {sp.Name} in {scene.RegionInfo.RegionName}: {outcome.ElapsedMs} ms, size {BakeSize}");
            sb.AppendLine($"time split: {outcome.Timings.Summary}, other {Math.Max(0, outcome.ElapsedMs - (long)outcome.Timings.Accounted.TotalMilliseconds)}");
            sb.AppendLine($"{"channel",-8} {"face",4} {"status",-8} {"asset",-36} detail");
            foreach (var c in outcome.Channels)
            {
                var detail = c.Status switch
                {
                    ChannelStatus.Reused => $"hash {c.InputHash[..Math.Min(12, c.InputHash.Length)]}; inputs unchanged, not recomputed",
                    ChannelStatus.Baked => $"hash {c.InputHash[..Math.Min(12, c.InputHash.Length)]}"
                        + (c.Fidelity.MissingTextures.Count > 0 ? $"; missing textures {c.Fidelity.MissingTextures.Count}" : "")
                        + (c.Fidelity.UnsupportedLayers.Count > 0 ? $"; unsupported layers {c.Fidelity.UnsupportedLayers.Count}" : ""),
                    _ => c.Reason,
                };
                sb.AppendLine($"{c.Channel,-8} {BakeOrchestrator.FaceOf(c.Channel),4} {c.Status,-8} {(c.AssetId.IsZero() ? "-" : c.AssetId.ToString()),-36} {detail}");
            }
            sb.AppendLine($"reused {outcome.Count(ChannelStatus.Reused)} of {outcome.Count(ChannelStatus.Baked) + outcome.Count(ChannelStatus.Reused)} live channels; "
                + $"superseded {outcome.Superseded.Count} old asset(s); index {(outcome.IndexWritten ? "written" : "NOT written")}, COF version {CofVersionOf(scene, sp.UUID)}");
            foreach (var note in outcome.Notes) sb.AppendLine($"  note: {note}");
            MainConsole.Instance.Output(sb.ToString().TrimEnd());
        }
        if (!found) MainConsole.Instance.Output("No root agent named {0} {1} in any region here", firstname, lastname);
    }
}
