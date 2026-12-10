/*
 * Copyright (c) 2026, Tranquillity - OpenSimulator NGC
 * Laxton Consulting LLC
 *
 * This Source Code Form is subject to the terms of the
 * Mozilla Public License, v. 2.0. If a copy of the MPL was not distributed
 * with this file, You can obtain one at http://mozilla.org/MPL/2.0/.
 */

using System.Reflection;
using Microsoft.Extensions.Logging;
using OpenSim.Framework;
using OpenSim.Region.Framework.Interfaces;
using OpenSim.Region.Framework.Scenes;

namespace OpenSim.Region.OptionalModules.World.MoneyModule;

/// <summary>
/// The money module a region gets when no other money module registered one: <c>[Economy] EconomyModule</c> unset,
/// set to <c>None</c> or to <c>NullMoneyModule</c>, set to a name no module answers to, or set to a module that did
/// not start.
///
/// <para>It holds no money and moves none, and it answers the viewer exactly as <see cref="SampleMoneyModule"/> does
/// (economy data, a balance of 0, pay prices, the land-sale helper and its advertised address, object purchases for
/// 0), because it is that module with one difference: it does not pretend to take payment. A land or object sale for
/// 0 completes; a sale for a price above 0 is refused, and so is any payment above 0. Nothing is given away for want
/// of a module to charge for it, and nothing is reported paid that was not.</para>
///
/// <para>It is the replaceable money module (<see cref="ReplaceableInterface"/>): the region module loader
/// instantiates it after every module that is not replaceable, and only when none of them has registered an
/// <see cref="IMoneyModule"/>. A money module that is selected and starts, such as
/// Gloebit or DTLNSLMoneyModule, or SampleMoneyModule selected by its name, takes precedence without any other
/// configuration.</para>
/// </summary>
public class NullMoneyModule : SampleMoneyModule
{
    private static readonly ILogger m_log = LoggerProvider.CreateLogger(MethodBase.GetCurrentMethod().DeclaringType);

    private bool m_reported;

    public override string Name => "NullMoneyModule";

    public override Type ReplaceableInterface => typeof(IMoneyModule);

    protected override bool CanTakePayment => false;

    // Whatever [Economy] EconomyModule names, this module is what is left when the modules able to run have run.
    protected override bool IsSelectedBy(string selectedModule) => true;

    public override void AddRegion(Scene scene)
    {
        base.AddRegion(scene);

        if (m_reported)
            return;
        m_reported = true;

        string selected = SelectedModule;
        if (string.IsNullOrEmpty(selected) ||
            string.Equals(selected, "None", StringComparison.OrdinalIgnoreCase) ||
            selected == Name)
        {
            m_log.LogInformation("[MONEY]: No money module is active: land and objects can be given away for 0, nothing can be sold for a price.");
        }
        else
        {
            m_log.LogWarning("[MONEY]: EconomyModule is set to '{0}' but that module did not start, so no money module is active: land and objects can be given away for 0, nothing can be sold for a price.",
                selected);
        }
    }
}
