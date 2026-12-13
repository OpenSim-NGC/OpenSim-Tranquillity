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

using System.Collections;

namespace Nwc.XmlRpc;

/// <summary>The reply side of an XML-RPC call.</summary>
public class XmlRpcResponse
{
    public bool IsFault;

    public XmlRpcResponse()
    {
    }

    public XmlRpcResponse(int code, string message)
    {
        SetFault(code, message);
    }

    public object Value { get; set; }

    public int FaultCode => IsFault && Value is Hashtable fault ? (int)fault["faultCode"] : 0;

    public string FaultString => IsFault && Value is Hashtable fault ? (string)fault["faultString"] : string.Empty;

    public void SetFault(int code, string message)
    {
        Value = new Hashtable { ["faultCode"] = code, ["faultString"] = message };
        IsFault = true;
    }

    public override string ToString()
    {
        return new XmlRpcResponseSerializer().Serialize(this);
    }
}
