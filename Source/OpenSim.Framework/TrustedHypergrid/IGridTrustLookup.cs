/*
 * Copyright (c) 2026 Legion Builds
 * Copyright (c) Contributors, http://opensimulator.org/
 * See CONTRIBUTORS.TXT for a full list of copyright holders.
 *
 * Redistribution and use in source and binary forms, with or without
 * modification, are permitted provided that the following conditions are met:
 *     * Redistributions of source code must retain the above copyright
 *       notice, this list of conditions and the following disclaimer.
 *     * Neither the name of the OpenSimulator Project nor the
 *       names of its contributors may be used to endorse or promote products
 *       derived from this software without specific prior written permission.
 *
 * THIS SOFTWARE IS PROVIDED BY THE DEVELOPERS ``AS IS'' AND ANY
 * EXPRESS OR IMPLIED WARRANTIES, INCLUDING, BUT NOT LIMITED TO, THE IMPLIED
 * WARRANTIES OF MERCHANTABILITY AND FITNESS FOR A PARTICULAR PURPOSE ARE
 * DISCLAIMED. IN NO EVENT SHALL THE CONTRIBUTORS BE LIABLE FOR ANY
 * DIRECT, INDIRECT, INCIDENTAL, SPECIAL, EXEMPLARY, OR CONSEQUENTIAL DAMAGES
 * (INCLUDING, BUT NOT LIMITED TO, PROCUREMENT OF SUBSTITUTE GOODS OR SERVICES;
 * LOSS OF USE, DATA, OR PROFITS; OR BUSINESS INTERRUPTION) HOWEVER CAUSED AND
 * ON ANY THEORY OF LIABILITY, WHETHER IN CONTRACT, STRICT LIABILITY, OR TORT
 * (INCLUDING NEGLIGENCE OR OTHERWISE) ARISING IN ANY WAY OUT OF THE USE OF THIS
 * SOFTWARE, EVEN IF ADVISED OF THE POSSIBILITY OF SUCH DAMAGE.
 */

using OpenMetaverse;

namespace OpenSim.Framework.TrustedHypergrid;

/// <summary>
/// Resolves a verified public-key fingerprint to a registry grid id and tier. This is the seam
/// between the crypto layer (OpenSim.Framework) and the trust registry (OpenSim.Data's
/// <c>ITrustedGridData</c>), which sits above Framework and so cannot be referenced directly.
/// The registry service implements it; the verifier depends only on this abstraction.
/// </summary>
public interface IGridTrustLookup
{
    /// <summary>
    /// Resolve a key fingerprint to its registry id and tier (§4 values). Returns false for an
    /// unknown grid, in which case the verifier treats a verified caller as Open (§3: first
    /// contact is Open/pending).
    /// </summary>
    bool TryResolveByFingerprint(string keyFingerprint, out UUID gridId, out int tier);

    /// <summary>
    /// True when the registry already holds at least one grid. Used to warn when a new grid keypair is generated
    /// while existing trust relationships were made with the previous key. Defaults to false.
    /// </summary>
    bool HasRegisteredGrids() => false;
}
