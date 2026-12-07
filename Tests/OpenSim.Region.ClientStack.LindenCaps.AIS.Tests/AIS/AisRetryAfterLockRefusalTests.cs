/* Copyright (c) 2026 OpenSim contributors
 *
 * This Source Code Form is subject to the terms of the Mozilla Public
 * License, v. 2.0. If a copy of the MPL was not distributed with this
 * file, You can obtain one at https://mozilla.org/MPL/2.0/.
 */
using OpenMetaverse;
using OpenMetaverse.StructuredData;
using OpenSim.Framework;
using OpenSim.Region.ClientStack.LindenCaps.AIS;
using OpenSim.Tests.Common;
using Xunit;

namespace OpenSim.Region.ClientStack.LindenCaps.AIS.Tests;

/// <summary>
/// A mutation refused because its folder lock was busy ran nothing, so a retry with the same transaction id runs it
/// rather than replaying the refusal. The folder locks are process-wide and this test holds one for the full
/// <see cref="AisFolderLocks.Timeout"/>, so it runs on its own.
/// </summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class AisFolderLockHoldingCollection
{
    public const string Name = "AIS folder lock holding";
}

[Collection(AisFolderLockHoldingCollection.Name)]
public class AisRetryAfterLockRefusalTests
{
    private const string Cap = "/CAP/0a1b2c3d-0000-4000-8000-0000000000aa";
    private static readonly UUID Agent = new("abababab-abab-4bab-8bab-abababababab");
    private static readonly UUID Root = new("00000000-0000-4000-8000-0000000000a1");
    private static readonly UUID Clothing = new("11111111-1111-4111-8111-1111111111a1");
    private static readonly UUID Shirt = new("22222222-2222-4222-8222-2222222222a1");

    private static int Send(AisHandler handler, string verb, string path, OSD body)
    {
        var response = new TestOSHttpResponse();
        handler.Handle(new AisMutationHttpTests.MutTestRequest(verb, Cap + path, body), response);
        return response.StatusCode;
    }

    [Fact]
    public void UpdateItem_RetryAfterTheFolderLockWasBusy_RunsTheUpdate()
    {
        var backend = new FakeAisBackend(Agent);
        backend.AddFolder(Root, UUID.Zero, "My Inventory", 3, (short)FolderType.Root);
        backend.AddFolder(Clothing, Root, "Clothing", 7, (short)FolderType.Clothing);
        backend.AddItem(Shirt, Clothing, "Blue Shirt");
        var handler = new AisHandler(Cap, Agent, backend, AisMode.Inventory);
        var path = $"/item/{Shirt}?tid={UUID.Random()}";
        var rename = new OSDMap { ["name"] = "Red Shirt" };

        Assert.True(AisFolderLocks.TryEnter(Agent, Clothing), "the test could not take the folder lock");
        int refused;
        try { refused = Send(handler, "PATCH", path, rename); }
        finally { AisFolderLocks.Exit(Agent, Clothing); }

        Assert.Equal(503, refused);
        Assert.Equal("Blue Shirt", backend.Items[Shirt].Name);

        Assert.Equal(200, Send(handler, "PATCH", path, rename));
        Assert.Equal("Red Shirt", backend.Items[Shirt].Name);
    }
}
