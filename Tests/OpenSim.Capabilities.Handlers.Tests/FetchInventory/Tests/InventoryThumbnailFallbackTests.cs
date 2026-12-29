using OpenMetaverse;
using OpenMetaverse.StructuredData;
using OpenSim.Framework;
using Xunit;

namespace OpenSim.Capabilities.Handlers.FetchInventory.Tests;

[CollectionDefinition("Inventory thumbnail provider", DisableParallelization = true)]
public class InventoryThumbnailCollection { }

[Collection("Inventory thumbnail provider")]
public class InventoryThumbnailFallbackTests
{
    [Fact]
    public void BatchIncludesOnlyReturnedFoldersWithUnknownMetadata()
    {
        var unknown = new InventoryFolderBase { ID = UUID.Random() };
        var cleared = new InventoryFolderBase { ID = UUID.Random(), ThumbnailID = UUID.Zero };
        var saved = new InventoryFolderBase { ID = UUID.Random(), ThumbnailID = UUID.Random() };
        var image = UUID.Random();
        int calls = 0;
        UUID[] asked = null;
        var previous = InventoryThumbnails.LookupFolders;
        try
        {
            InventoryThumbnails.LookupFolders = ids =>
            {
                calls++;
                asked = ids;
                return new() { [unknown.ID] = image };
            };
            Assert.Null(InventoryThumbnails.ForFolders(new[] { cleared, saved }));
            var fallback = InventoryThumbnails.ForFolders(new[] { null, cleared, unknown, saved });
            Assert.Equal(1, calls);
            Assert.Equal(unknown.ID, Assert.Single(asked));
            var buffer = LLSDxmlEncode2.Start(256);
            LLSDxmlEncode2.AddMap(buffer);
            InventoryMetadata.WriteViewerXml(unknown, buffer, fallback[unknown.ID]);
            LLSDxmlEncode2.AddEndMap(buffer);
            var map = (OSDMap)OSDParser.DeserializeLLSDXml(LLSDxmlEncode2.End(buffer));
            Assert.Equal(image, ((OSDMap)map["thumbnail"])["asset_id"].AsUUID());
            Assert.False(map.ContainsKey("thumbnail_id"));
            Assert.Null(unknown.ThumbnailID);

            InventoryThumbnails.LookupFolders = _ => throw new System.TimeoutException();
            Assert.Null(InventoryThumbnails.ForFolders(new[] { unknown }));
        }
        finally
        {
            InventoryThumbnails.LookupFolders = previous;
        }
    }
}
