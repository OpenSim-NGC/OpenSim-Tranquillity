/* Copyright (c) 2026 Legion Builds
 *
 * This Source Code Form is subject to the terms of the Mozilla Public
 * License, v. 2.0. If a copy of the MPL was not distributed with this
 * file, You can obtain one at https://mozilla.org/MPL/2.0/.
 */

using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using OpenMetaverse;
using OpenSim.Region.Framework.Scenes;
using OpenSimNGC.Appearance.Baking;

namespace OpenSim.Region.OptionalModules.Avatar.ServerSideBaking;

/// <summary>Why a server-side bake was requested.</summary>
public enum BakeReason
{
    Console,
    Login,
    CofChanged,
    Cap,
}

/// <summary>What happened to one bake channel.</summary>
public enum ChannelStatus
{
    /// <summary>Composited, stored as an asset, written to the TextureEntry face.</summary>
    Baked,
    /// <summary>
    /// Inputs unchanged and the stored asset still resolves: the bake was not recomputed (ADR-004). The channel's
    /// face is still written to the stored asset and the appearance is still sent — reuse saves the compute, not
    /// the delivery.
    /// </summary>
    Reused,
    /// <summary>The library produced nothing for the channel (nothing worn for it, or nothing drawn); the face was left as it was.</summary>
    Skipped,
    /// <summary>An input for the channel was unusable (missing/unparseable wearable, missing/undecodable texture); the face was left as it was.</summary>
    Failed,
    /// <summary>
    /// The outfit no longer uses the channel (a skirt or a universal layer was taken off) and it held a bake or an
    /// index entry: its face was reset to IMG_DEFAULT_AVATAR. When the bake index had an entry for it, the entry is
    /// removed (if the removal fails it stays and the next bake tries again). The old bake asset is not deleted.
    /// </summary>
    Cleared,
}

/// <summary>One channel's outcome. <see cref="AssetId"/> is the stored bake for Baked/Reused, UUID.Zero otherwise; <see cref="InputHash"/> is the bake's <c>BakeHash</c> (the stored asset's Description) or "".</summary>
public sealed record ChannelOutcome(BakeChannel Channel, ChannelStatus Status, UUID AssetId, string InputHash, string Reason, FidelityReport Fidelity);

/// <summary>The result of one bake run for one agent.</summary>
public sealed record BakeOutcome(UUID AgentId, BakeReason Reason, IReadOnlyList<ChannelOutcome> Channels, long ElapsedMs)
{
    public int Count(ChannelStatus status)
    {
        var n = 0;
        foreach (var c in Channels) if (c.Status == status) n++;
        return n;
    }

    /// <summary>Assets deleted because a new bake replaced them. Always empty: previous bakes are no longer deleted (see <see cref="BakeOrchestrator.StoreAndApply"/>).</summary>
    public IReadOnlyList<UUID> Superseded { get; init; } = Array.Empty<UUID>();

    /// <summary>Whether the ADR-004 bake index was written to the avatar service on this run.</summary>
    public bool IndexWritten { get; init; }

    /// <summary>Resolver and reuse notes: why a channel was not reused, a wearable worn with no asset, and so on.</summary>
    public IReadOnlyList<string> Notes { get; init; } = Array.Empty<string>();

    /// <summary>Where the time went: asset fetch, J2K decode, composite, J2K encode, asset store (Ledger Q-10).</summary>
    public BakeTimings Timings { get; init; } = new();

    /// <summary>
    /// The VisualParams the bake composited from: the worn wearables' own values, the presence's for the rest
    /// (<see cref="BakeOrchestrator.ResolvedWearables.WornVisualParams"/>). Null when no bake ran, and when no shape
    /// was resolved (<see cref="BakeOrchestrator.ResolvedWearables.ShapeResolved"/>).
    /// </summary>
    public byte[] VisualParams { get; init; }

    /// <summary>The body size <see cref="VisualParams"/> give (<see cref="AvatarBodySize"/>). Null with it.</summary>
    public Vector3? BodySize { get; init; }
}

/// <summary>
/// Region-scoped server-side baker (Design Brief §4.2, ADR-002/004/005). Composites the agent's current wearables
/// through <see cref="IBakeBackend"/>, stores the bakes as assets, writes the baked faces of the presence's
/// TextureEntry, sends the appearance and queues the normal appearance save.
/// </summary>
public interface IServerSideBaker
{
    Task<BakeOutcome> BakeAsync(ScenePresence sp, BakeReason reason, CancellationToken ct);
}
