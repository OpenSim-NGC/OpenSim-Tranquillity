/* Copyright (c) 2026 Legion Builds
 *
 * This Source Code Form is subject to the terms of the Mozilla Public
 * License, v. 2.0. If a copy of the MPL was not distributed with this
 * file, You can obtain one at https://mozilla.org/MPL/2.0/.
 */

using System;
using Xunit;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using OpenMetaverse;
using OpenMetaverse.StructuredData;
using OpenSim.Framework;
using OpenSim.Region.ClientStack.LindenCaps.AIS;
using OpenSim.Services.Interfaces;
using OpenSim.Tests.Common;

namespace OpenSim.Region.ClientStack.LindenCaps.AIS.Tests;

/// <summary>
/// A Current Outfit link to a library item. Library clothing is worn by linking to it, and the library is not part
/// of the agent's inventory, so the region backend has to look there for a link's target. Without it the COF fetch
/// returned the link with no item behind it, the viewer listed the worn item as a blank row, and a slam made the
/// link with inventory type 0 instead of the target's.
///
/// <para>These run the real <see cref="AISv3Module.InventoryServiceBackend"/> over
/// <see cref="PrincipalIgnoringInventoryService"/>, as <c>AisCrossUserHttpTests</c> does, so the library lookup is
/// also shown not to open another resident's items.</para>
/// </summary>
public class AisLibraryLinkTargetTests
{
    private const string Cap = "/CAP/1ab0de00-0000-4000-8000-000000000000";

    private static readonly UUID Alice = new("a1000000-0000-4000-8000-000000000001");
    private static readonly UUID AliceRoot = new("a1000000-0000-4000-8000-000000000002");
    private static readonly UUID AliceCof = new("a1000000-0000-4000-8000-000000000003");
    private static readonly UUID AliceShirt = new("a1000000-0000-4000-8000-000000000004");

    private static readonly UUID Bob = new("b1000000-0000-4000-8000-000000000001");
    private static readonly UUID BobRoot = new("b1000000-0000-4000-8000-000000000002");
    private static readonly UUID BobJacket = new("b1000000-0000-4000-8000-000000000003");

    private static readonly UUID LibraryOwner = new("11111111-1111-0000-0000-000100bba000");
    private static readonly UUID LibrarySkirt = new("c1000000-0000-4000-8000-000000000001");
    private static readonly UUID LibraryLink = new("c1000000-0000-4000-8000-000000000002");

    /// <summary>The library as <c>LibraryService</c> answers: unknown ids are left out, and no hit at all is null.</summary>
    private sealed class FakeLibrary : ILibraryService
    {
        public readonly Dictionary<UUID, InventoryItemBase> Items = new();
        public int MultipleItemCalls;

        public InventoryFolderImpl LibraryRootFolder => null;
        public Dictionary<UUID, InventoryFolderImpl> GetAllFolders() => new();
        public InventoryItemBase GetItem(UUID itemID) => Items.TryGetValue(itemID, out var item) ? item : null;

        public InventoryItemBase[] GetMultipleItems(UUID[] itemIDs)
        {
            MultipleItemCalls++;
            var found = itemIDs.Select(GetItem).Where(i => i is not null).ToArray();
            return found.Length == 0 ? null : found;
        }
    }

    private sealed class LibRequest : OpenSim.Framework.Servers.HttpServer.IOSHttpRequest
    {
        public LibRequest(string verb, string url, OSD body)
        {
            HttpMethod = verb; Url = new Uri("http://sim.test" + url); RawUrl = url;
            InputStream = body is null ? new MemoryStream() : new MemoryStream(OSDParser.SerializeLLSDXmlBytes(body));
        }
        public string HttpMethod { get; }
        public Uri Url { get; }
        public string RawUrl { get; }
        public string UriPath => Url.AbsolutePath;
        public Stream InputStream { get; set; }
        public System.Collections.Specialized.NameValueCollection Headers { get; } = new();
        public bool HasEntityBody => InputStream.Length > 0;
        public long ContentLength => InputStream.Length;
        public long ContentLength64 => InputStream.Length;
        public string ContentType => "application/llsd+xml";
        public string[] AcceptTypes => Array.Empty<string>();
        public System.Text.Encoding ContentEncoding => System.Text.Encoding.UTF8;
        public bool IsSecured => false;
        public bool KeepAlive => false;
        public System.Collections.Specialized.NameValueCollection QueryString => throw new NotImplementedException();
        public System.Collections.Hashtable Query => throw new NotImplementedException();
        public HashSet<string> QueryFlags => throw new NotImplementedException();
        public Dictionary<string, string> QueryAsDictionary => throw new NotImplementedException();
        public IPEndPoint RemoteIPEndPoint => new(IPAddress.Loopback, 1);
        public IPEndPoint LocalIPEndPoint => new(IPAddress.Loopback, 2);
        public string UserAgent => "test";
        public double ArrivalTS => 0;
    }

    private static PrincipalIgnoringInventoryService World()
    {
        var svc = new PrincipalIgnoringInventoryService();
        svc.Seed(AliceRoot, Alice, UUID.Zero, "My Inventory", (short)FolderType.Root, 3);
        svc.Seed(AliceCof, Alice, AliceRoot, "Current Outfit", (short)FolderType.CurrentOutfit, 11);
        svc.SeedItem(AliceShirt, Alice, AliceRoot, "Alice's shirt");
        svc.Seed(BobRoot, Bob, UUID.Zero, "My Inventory", (short)FolderType.Root, 3);
        svc.SeedItem(BobJacket, Bob, BobRoot, "Bob's jacket");
        return svc;
    }

    private static FakeLibrary Library()
    {
        var library = new FakeLibrary();
        library.Items[LibrarySkirt] = new InventoryItemBase(LibrarySkirt, LibraryOwner)
        {
            Name = "Library skirt",
            Description = "",
            AssetType = (int)AssetType.Clothing,
            InvType = (int)InventoryType.Wearable,
            AssetID = UUID.Random(),
            Flags = (uint)WearableType.Skirt,
            CreatorId = LibraryOwner.ToString(),
            BasePermissions = 0x7fffffff,
            CurrentPermissions = 0x7fffffff,
        };
        // a link inside the library: never a link target, as with the agent's own links to links
        library.Items[LibraryLink] = new InventoryItemBase(LibraryLink, LibraryOwner)
        {
            Name = "Library link",
            AssetType = (int)AssetType.Link,
            InvType = (int)InventoryType.Wearable,
            AssetID = LibrarySkirt,
        };
        return library;
    }

    private static (int Status, OSDMap Body) AsAlice(PrincipalIgnoringInventoryService svc, ILibraryService library,
        string verb, string path, OSD body = null)
    {
        var backend = new AISv3Module.InventoryServiceBackend(svc, Alice, library: library);
        var handler = new AisHandler(Cap, Alice, backend);
        var response = new TestOSHttpResponse();
        handler.Handle(new LibRequest(verb, Cap + path, body), response);
        var parsed = OSDParser.DeserializeLLSDXml(response.RawBuffer);
        Assert.IsType<OSDMap>(parsed);
        return (response.StatusCode, (OSDMap)parsed);
    }

    private static OSDMap EmbeddedItems(OSDMap body)
    {
        Assert.IsType<OSDMap>(body[AisEnvelope.Embedded]);
        var embedded = (OSDMap)body[AisEnvelope.Embedded];
        return embedded.ContainsKey(AisEnvelope.Items) ? (OSDMap)embedded[AisEnvelope.Items] : new OSDMap();
    }

    [Fact]
    public void the_COF_fetch_carries_a_worn_library_item_as_its_links_target()
    {
        var svc = World();
        svc.SeedLink(UUID.Random(), Alice, AliceCof, "Library skirt", LibrarySkirt);
        svc.SeedLink(UUID.Random(), Alice, AliceCof, "Alice's shirt", AliceShirt);

        var (status, body) = AsAlice(svc, Library(), "GET", "/category/current/links");

        Assert.Equal((int)HttpStatusCode.OK, status);
        var items = EmbeddedItems(body);
        Assert.True(items.ContainsKey(LibrarySkirt.ToString()));
        Assert.Equal("Library skirt", ((OSDMap)items[LibrarySkirt.ToString()])["name"].AsString());
        Assert.True(items.ContainsKey(AliceShirt.ToString()));
    }

    [Fact]
    public void without_a_library_the_COF_fetch_is_as_before()
    {
        var svc = World();
        svc.SeedLink(UUID.Random(), Alice, AliceCof, "Library skirt", LibrarySkirt);
        svc.SeedLink(UUID.Random(), Alice, AliceCof, "Alice's shirt", AliceShirt);

        var (status, body) = AsAlice(svc, null, "GET", "/category/current/links");

        Assert.Equal((int)HttpStatusCode.OK, status);
        var items = EmbeddedItems(body);
        Assert.False(items.ContainsKey(LibrarySkirt.ToString()));
        Assert.True(items.ContainsKey(AliceShirt.ToString()));
    }

    [Fact]
    public void the_library_lookup_does_not_open_another_residents_item_or_follow_a_library_link()
    {
        var svc = World();
        svc.SeedLink(UUID.Random(), Alice, AliceCof, "Bob's jacket", BobJacket);
        svc.SeedLink(UUID.Random(), Alice, AliceCof, "a library link", LibraryLink);

        var (status, body) = AsAlice(svc, Library(), "GET", "/category/current/links");

        Assert.Equal((int)HttpStatusCode.OK, status);
        var items = EmbeddedItems(body);
        Assert.False(items.ContainsKey(BobJacket.ToString()));
        Assert.False(items.ContainsKey(LibraryLink.ToString()));
    }

    [Fact]
    public void the_library_is_asked_once_and_only_for_what_the_agent_does_not_own()
    {
        var svc = World();
        var library = Library();
        var backend = new AISv3Module.InventoryServiceBackend(svc, Alice, library: library);

        var own = backend.GetLinkTargets(Alice, new[] { AliceShirt });
        Assert.Equal(new[] { AliceShirt }, own.Select(i => i.ID));
        Assert.Equal(0, library.MultipleItemCalls);

        var mixed = backend.GetLinkTargets(Alice, new[] { AliceShirt, LibrarySkirt, LibrarySkirt, UUID.Random() });
        Assert.Equivalent(new[] { AliceShirt, LibrarySkirt }, mixed.Select(i => i.ID), true);
        Assert.Equal(1, library.MultipleItemCalls);

        Assert.Empty(backend.GetLinkTargets(Bob, new[] { LibrarySkirt }));
    }

    [Fact]
    public void a_slam_gives_a_link_to_a_library_item_the_items_inventory_type()
    {
        var svc = World();
        var slam = new OSDArray
        {
            new OSDMap
            {
                ["name"] = "Library skirt",
                ["desc"] = "@1200",
                ["linked_id"] = LibrarySkirt,
                ["type"] = (int)AssetType.Link,
            },
        };

        var (status, _) = AsAlice(svc, Library(), "PUT", "/category/current/links", slam);

        Assert.Equal((int)HttpStatusCode.OK, status);
        var created = svc.Items.Values.Single(i => i.Folder == AliceCof);
        Assert.Equal(LibrarySkirt, created.AssetID);
        Assert.Equal(Alice, created.Owner);
        Assert.Equal((int)InventoryType.Wearable, created.InvType);
    }
}

