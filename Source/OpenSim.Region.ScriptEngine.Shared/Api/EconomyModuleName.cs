/* Copyright (c) 2026 Covey Stores
 *
 * This Source Code Form is subject to the terms of the Mozilla Public
 * License, v. 2.0. If a copy of the MPL was not distributed with this
 * file, You can obtain one at https://mozilla.org/MPL/2.0/.
 */

using OpenSim.Framework;
using OpenSim.Region.Framework.Interfaces;

namespace OpenSim.Region.ScriptEngine.Shared.Api;

/// <summary>
/// The name osGetEconomyModule returns for a region's money module, shared by YEngine (OSSL_Api) and Phlox
/// (LSLSystemAPI) so both engines answer the same.
/// </summary>
public static class EconomyModuleName
{
    /// <summary>
    /// The module's region-module Name (the value [Economy] EconomyModule selects it by), its type name for a money
    /// module that is not a region module, or an empty string when the region has no money module.
    /// </summary>
    public static string Of(IMoneyModule money) => money switch
    {
        null => string.Empty,
        IRegionModuleBase module => module.Name ?? string.Empty,
        _ => money.GetType().Name,
    };
}
