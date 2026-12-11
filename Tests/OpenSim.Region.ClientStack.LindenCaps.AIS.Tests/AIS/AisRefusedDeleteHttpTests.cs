/* Copyright (c) 2026 Legion Builds
 *
 * This Source Code Form is subject to the terms of the Mozilla Public
 * License, v. 2.0. If a copy of the MPL was not distributed with this
 * file, You can obtain one at https://mozilla.org/MPL/2.0/.
 */

using System;
using System.Net;
using Xunit;
using OpenMetaverse;
using OpenMetaverse.StructuredData;
using OpenSim.Framework;
using OpenSim.Region.ClientStack.LindenCaps.AIS;
using OpenSim.Tests.Common;

namespace OpenSim.Region.ClientStack.LindenCaps.AIS.Tests;

/// <summary>
/// A delete or purge the inventory service refuses is a 403, not a 500. The Hypergrid suitcase service refuses
/// every item delete, folder delete and purge (<c>HGSuitcaseInventoryService.DeleteItems</c>,
/// <c>DeleteFolders</c>, <c>PurgeFolder</c>), so a visitor's viewer met a 500 for each of them. The viewer's HTTP
/// layer retries 499-599 (<c>HttpStatus::isRetryable</c>) and not 403, so a 500 also sent the same refused
/// delete again several times. A service that answers yes and leaves the object in place, or that cannot be
/// read afterwards, is still a fault and stays 500.
/// </summary>
public class AisRefusedDeleteHttpTests
{
    private const string Cap = "/CAP/0a1b2c3d-0000-4000-8000-000000000000";
    private static readonly UUID Agent = new("aaaaaaaa-aaaa-4aaa-8aaa-aaaaaaaaaaaa");

    private static readonly UUID Root = new("00000000-0000-4000-8000-000000000001");
    private static readonly UUID Suitcase = new("11111111-1111-4111-8111-111111111111");
    private static readonly UUID Box = new("66666666-6666-4666-8666-666666666666");
    private static readonly UUID BoxSub = new("66666666-6666-4666-8666-666666666667");
    private static readonly UUID Shirt = new("22222222-2222-4222-8222-222222222222");
    private static readonly UUID ShirtLink = new("22222222-2222-4222-8222-222222222223");
    private static readonly UUID Hat = new("33333333-3333-4333-8333-333333333331");

    /// <summary>Root ├ Suitcase (shirt, a link to it) ├ Box (hat) ├ BoxSub.</summary>
    private static FakeAisBackend Inventory()
    {
        var b = new FakeAisBackend(Agent);
        b.AddFolder(Root, UUID.Zero, "My Inventory", 3, (short)FolderType.Root);
        b.AddFolder(Suitcase, Root, "My Suitcase", 4);
        b.AddFolder(Box, Suitcase, "a box", 2);
        b.AddFolder(BoxSub, Box, "inside the box", 1);
        b.AddItem(Shirt, Suitcase, "Blue Shirt");
        b.AddLink(ShirtLink, Suitcase, "Blue Shirt", Shirt);
        b.AddItem(Hat, Box, "Hat");
        return b;
    }

    private static (int Status, OSDMap Body) Send(FakeAisBackend backend, string verb, string path)
    {
        var handler = new AisHandler(Cap, Agent, backend);
        var response = new TestOSHttpResponse();
        handler.Handle(new AisMutationHttpTests.MutTestRequest(verb, Cap + path), response);
        Assert.Equal("application/llsd+xml", response.ContentType);
        return (response.StatusCode, (OSDMap)OSDParser.DeserializeLLSDXml(response.RawBuffer));
    }

    private static void AssertErrorBody(OSDMap body, HttpStatusCode status)
    {
        Assert.Equal((int)status, body["error_code"].AsInteger());
        Assert.Equal(status.ToString(), body["error_description"].AsString());
        Assert.False(string.IsNullOrEmpty(body["message"].AsString()));
        Assert.False(body.ContainsKey("_removed_items"));
        Assert.False(body.ContainsKey("_categories_removed"));
    }

    /// <summary>The service refuses every delete, as the HG suitcase service does.</summary>
    private static FakeAisBackend Refusing()
    {
        var b = Inventory();
        b.DeleteItemsGate = _ => false;
        b.DeleteFoldersGate = _ => false;
        b.PurgeFolderGate = _ => false;
        return b;
    }

    // ------------------------------------------------------------------ refusals: 403

    [Fact]
    public void a_refused_item_delete_is_403()
    {
        var b = Refusing();

        var (status, body) = Send(b, "DELETE", $"/item/{Shirt}");

        Assert.Equal((int)HttpStatusCode.Forbidden, status);
        AssertErrorBody(body, HttpStatusCode.Forbidden);
        Assert.Contains("refused the delete of item", body["message"].AsString());
        Assert.True(b.Items.ContainsKey(Shirt));
    }

    [Fact]
    public void a_refused_link_delete_is_403()
    {
        var b = Refusing();

        var (status, body) = Send(b, "DELETE", $"/item/{ShirtLink}");

        Assert.Equal((int)HttpStatusCode.Forbidden, status);
        AssertErrorBody(body, HttpStatusCode.Forbidden);
        Assert.True(b.Items.ContainsKey(ShirtLink));
    }

    [Fact]
    public void a_refused_category_delete_is_403()
    {
        var b = Refusing();

        var (status, body) = Send(b, "DELETE", $"/category/{Box}");

        Assert.Equal((int)HttpStatusCode.Forbidden, status);
        AssertErrorBody(body, HttpStatusCode.Forbidden);
        Assert.Contains("refused the delete of category", body["message"].AsString());
        Assert.True(b.Folders.ContainsKey(Box));
    }

    [Fact]
    public void a_refused_purge_is_403_and_names_what_remains()
    {
        var b = Refusing();

        var (status, body) = Send(b, "DELETE", $"/category/{Box}/children");

        Assert.Equal((int)HttpStatusCode.Forbidden, status);
        AssertErrorBody(body, HttpStatusCode.Forbidden);
        Assert.Contains(Hat.ToString(), body["message"].AsString());
        Assert.Contains(BoxSub.ToString(), body["message"].AsString());
        Assert.True(b.Items.ContainsKey(Hat));
        Assert.True(b.Folders.ContainsKey(BoxSub));
    }

    [Fact]
    public void a_service_with_writes_switched_off_refuses_with_403_on_every_delete_route()
    {
        foreach (var path in new[] { $"/item/{Shirt}", $"/item/{ShirtLink}", $"/category/{Box}", $"/category/{Box}/children" })
        {
            var b = Inventory();
            b.AllowWrite = false;
            var (status, _) = Send(b, "DELETE", path);
            Assert.True(status == (int)HttpStatusCode.Forbidden, $"DELETE {path} answered {status}");
        }
    }

    /// <summary>
    /// The region's real backend over a service that refuses deletes the way the HG suitcase service does: every
    /// route a visitor's viewer uses to delete answers 403 and nothing is removed.
    /// </summary>
    [Fact]
    public void the_region_backend_over_a_suitcase_style_service_answers_403_on_every_delete_route()
    {
        foreach (var path in new[] { $"/item/{Shirt}", $"/item/{ShirtLink}", $"/category/{Box}", $"/category/{Box}/children" })
        {
            var svc = new PrincipalIgnoringInventoryService { RefuseDeletes = true };
            svc.Seed(Root, Agent, UUID.Zero, "My Inventory", (short)FolderType.Root, 3);
            svc.Seed(Suitcase, Agent, Root, "My Suitcase", (short)FolderType.Suitcase, 4);
            svc.Seed(Box, Agent, Suitcase, "a box", -1, 2);
            svc.Seed(BoxSub, Agent, Box, "inside the box", -1);
            svc.SeedItem(Shirt, Agent, Suitcase, "Blue Shirt");
            svc.SeedLink(ShirtLink, Agent, Suitcase, "Blue Shirt", Shirt);
            svc.SeedItem(Hat, Agent, Box, "Hat");

            var handler = new AisHandler(Cap, Agent, new AISv3Module.InventoryServiceBackend(svc, Agent));
            var response = new TestOSHttpResponse();
            handler.Handle(new AisMutationHttpTests.MutTestRequest("DELETE", Cap + path), response);
            var body = (OSDMap)OSDParser.DeserializeLLSDXml(response.RawBuffer);

            Assert.True(response.StatusCode == (int)HttpStatusCode.Forbidden, $"DELETE {path} answered {response.StatusCode}");
            AssertErrorBody(body, HttpStatusCode.Forbidden);
            Assert.Equal(7, svc.Folders.Count + svc.Items.Count);
        }
    }

    // ------------------------------------------------------------------ faults: still 500

    [Fact]
    public void an_item_delete_that_throws_is_500()
    {
        var b = Inventory();
        b.ThrowOn = label => label.StartsWith("DeleteItems[") ? new InvalidOperationException("connector down") : null;

        var (status, body) = Send(b, "DELETE", $"/item/{Shirt}");

        Assert.Equal((int)HttpStatusCode.InternalServerError, status);
        AssertErrorBody(body, HttpStatusCode.InternalServerError);
    }

    [Fact]
    public void an_item_delete_answered_no_where_the_item_can_no_longer_be_read_is_500()
    {
        // the service said no, and afterwards the item cannot be read back: the outcome is unknown, so this is
        // not reported as a clean refusal
        var b = Inventory();
        b.DeleteItemsGate = _ => { b.Items.Remove(Shirt); return false; };

        var (status, body) = Send(b, "DELETE", $"/item/{Shirt}");

        Assert.Equal((int)HttpStatusCode.InternalServerError, status);
        AssertErrorBody(body, HttpStatusCode.InternalServerError);
    }

    [Fact]
    public void a_category_delete_the_service_claims_but_does_not_perform_is_500()
    {
        var b = Inventory();
        b.DeletesClaimSuccessButDoNothing = true;

        var (status, body) = Send(b, "DELETE", $"/category/{Box}");

        Assert.Equal((int)HttpStatusCode.InternalServerError, status);
        AssertErrorBody(body, HttpStatusCode.InternalServerError);
        Assert.True(b.Folders.ContainsKey(Box));
    }

    [Fact]
    public void a_purge_the_service_claims_but_does_not_perform_is_500()
    {
        var b = Inventory();
        b.PurgeFolderGate = _ => false;          // the service's own purge declines a folder outside Trash
        b.DeletesClaimSuccessButDoNothing = true; // and the composed fallback says yes and does nothing

        var (status, body) = Send(b, "DELETE", $"/category/{Box}/children");

        Assert.Equal((int)HttpStatusCode.InternalServerError, status);
        AssertErrorBody(body, HttpStatusCode.InternalServerError);
        Assert.Contains("only partly purged", body["message"].AsString());
    }

    [Fact]
    public void a_purge_that_throws_is_500()
    {
        var b = Inventory();
        b.ThrowOn = label => label.StartsWith("PurgeFolder(") ? new InvalidOperationException("connector down") : null;

        var (status, body) = Send(b, "DELETE", $"/category/{Box}/children");

        Assert.Equal((int)HttpStatusCode.InternalServerError, status);
        AssertErrorBody(body, HttpStatusCode.InternalServerError);
    }
}
