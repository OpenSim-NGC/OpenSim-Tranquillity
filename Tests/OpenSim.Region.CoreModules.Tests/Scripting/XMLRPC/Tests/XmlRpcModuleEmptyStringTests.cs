/*
 * Copyright (c) 2026 Legion Builds
 *
 * This Source Code Form is subject to the terms of the
 * Mozilla Public License, v. 2.0. If a copy of the MPL was not distributed
 * with this file, You can obtain one at http://mozilla.org/MPL/2.0/.
 */

using System.Collections;
using System.Net;
using Nini.Config;
using Nwc.XmlRpc;
using OpenMetaverse;
using OpenSim.Region.CoreModules.Scripting.XMLRPC;
using OpenSim.Region.Framework.Interfaces;
using OpenSim.Tests.Common;
using Xunit;

namespace OpenSim.Region.CoreModules.Scripting.XMLRPC.Tests;

/// <summary>
/// The XML-RPC parser reads an empty string member as null. llSendRemoteData and llRemoteDataReply must still hand a
/// script "" and never a null string: this covers a request received for llRemoteDataReply to answer, and the
/// reply the script gives, at the module's public boundary.
/// </summary>
public class XmlRpcModuleEmptyStringTests : OpenSimTestCase
{
    private readonly XMLRPCModule m_module = new();

    public XmlRpcModuleEmptyStringTests()
    {
        m_module.Initialise(new IniConfigSource());
    }

    public override void Dispose()
    {
        m_module.Close();
        base.Dispose();
    }

    private static XmlRpcRequest Request(UUID channel, string? stringValue)
    {
        Hashtable data = new()
        {
            ["Channel"] = channel.ToString(),
            ["IntValue"] = 5,
            ["StringValue"] = stringValue,
        };
        return new XmlRpcRequest("llRemoteData", new ArrayList { data });
    }

    /// <summary>Receives a request whose StringValue is <paramref name="received"/>, answers it with <paramref name="answer"/>.</summary>
    private (string ScriptSaw, Hashtable Reply) RoundTrip(string? received, string? answer)
    {
        UUID channel = m_module.OpenXMLRPCChannel(1, UUID.Random(), UUID.Zero);
        Task<XmlRpcResponse> remote = Task.Run(() => m_module.XmlRpcRemoteData(Request(channel, received), new IPEndPoint(IPAddress.Loopback, 1)));

        IXmlRpcRequestInfo? info = null;
        DateTime end = DateTime.UtcNow.AddSeconds(15);
        while (info == null && DateTime.UtcNow < end)
        {
            info = m_module.GetNextCompletedRequest();
            if (info == null)
                Thread.Sleep(20);
        }
        Assert.NotNull(info);

        string saw = info!.GetStrVal();
        m_module.RemoteDataReply(channel.ToString(), info.GetMessageID().ToString(), answer!, 9);

        Assert.True(remote.Wait(TimeSpan.FromSeconds(15)), "the remote caller was never answered");
        Hashtable reply = (Hashtable)((ArrayList)remote.Result.Value)[0]!;
        return (saw, reply);
    }

    [Fact]
    public void ARequestWithAnEmptyStringReachesTheScriptAsAnEmptyString()
    {
        var (saw, _) = RoundTrip(received: null, answer: "ok");

        Assert.NotNull(saw);
        Assert.Equal("", saw);
    }

    [Fact]
    public void ANullReplyFromTheScriptIsAnEmptyStringForTheCaller()
    {
        var (_, reply) = RoundTrip(received: "ping", answer: null);

        Assert.Equal("", reply["StringValue"]);
        Assert.Equal(9, reply["IntValue"]);
    }
}
