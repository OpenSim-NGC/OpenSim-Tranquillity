/* Copyright (c) 2026 Legion Builds
 *
 * This Source Code Form is subject to the terms of the Mozilla Public
 * License, v. 2.0. If a copy of the MPL was not distributed with this
 * file, You can obtain one at https://mozilla.org/MPL/2.0/.
 *
 * The API surface follows XmlRpcCS (Nicholas Christopher), as the solution
 * used it. XML is read and written with XmlRpcCore, used under BSD-3-Clause
 * (ThirdPartyLicenses/XmlRpcCore.txt).
 */

namespace Nwc.XmlRpc;

/// <summary>The fault codes the solution sends.</summary>
public class XmlRpcErrorCodes
{
    /// <summary>"Requested method not found" in the XML-RPC fault code interoperability specification.</summary>
    public const int SERVER_ERROR_METHOD = -32601;
}
