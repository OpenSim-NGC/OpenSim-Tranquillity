/*
 * Copyright (c) 2026 Legion Builds
 *
 * This Source Code Form is subject to the terms of the Mozilla Public
 * License, v. 2.0. If a copy of the MPL was not distributed with this
 * file, You can obtain one at https://mozilla.org/MPL/2.0/.
 */

using System.Collections.Specialized;
using System.Net.Http;
using OpenSim.Framework.ServiceAuth;
using OpenSim.Framework.TrustedHypergrid;
using Xunit;

namespace OpenSim.TrustedHypergrid.Tests;

/// <summary>
/// Outbound HTTP requests carry no signature headers: nothing verifies an HTTP signature yet, so a signed header
/// would only publish a key and a nonce that no one checks. Outbound XML-RPC signing is a separate path
/// (TrustedHypergridHooks.SignOutbound) and is not affected.
/// </summary>
public class AddAuthorizationTests
{
    private static TrustedGridAuthentication SigningAuth() => new(new GridSignatureSigner(GridKeypair.Generate()));

    [Fact]
    public void AddAuthorization_NameValueCollection_AddsNoSignatureHeaders()
    {
        var headers = new NameValueCollection();

        SigningAuth().AddAuthorization(headers);

        Assert.Empty(headers);
    }

    [Fact]
    public void AddAuthorization_HttpRequestHeaders_AddsNoSignatureHeaders()
    {
        using var message = new HttpRequestMessage(HttpMethod.Post, "http://grid.example.org:8002/");

        SigningAuth().AddAuthorization(message.Headers);

        Assert.Empty(message.Headers);
    }

    [Fact]
    public void SignOutbound_StillSignsXmlRpcParameters()
    {
        var parameters = new System.Collections.Hashtable { { "region_id", "abc" } };

        new GridSignatureSigner(GridKeypair.Generate()).SignInto(parameters, "get_region", DateTime.UtcNow);

        Assert.True(SignatureMaterial.FromHashtable(parameters).HasAll);
    }
}
