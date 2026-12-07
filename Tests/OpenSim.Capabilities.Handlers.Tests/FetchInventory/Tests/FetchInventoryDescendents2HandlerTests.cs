/*
 * Copyright (c) Contributors, http://opensimulator.org/
 * See CONTRIBUTORS.TXT for a full list of copyright holders.
 *
 * Redistribution and use in source and binary forms, with or without
 * modification, are permitted provided that the following conditions are met:
 *     * Redistributions of source code must retain the above copyright
 *       notice, this list of conditions and the following disclaimer.
 *     * Redistributions in binary form must reproduce the above copyright
 *       notice, this list of conditions and the following disclaimer in the
 *       documentation and/or other materials provided with the distribution.
 *     * Neither the name of the OpenSimulator Project nor the
 *       names of its contributors may be used to endorse or promote products
 *       derived from this software without specific prior written permission.
 *
 * THIS SOFTWARE IS PROVIDED BY THE DEVELOPERS ``AS IS'' AND ANY
 * EXPRESS OR IMPLIED WARRANTIES, INCLUDING, BUT NOT LIMITED TO, THE IMPLIED
 * WARRANTIES OF MERCHANTABILITY AND FITNESS FOR A PARTICULAR PURPOSE ARE
 * DISCLAIMED. IN NO EVENT SHALL THE CONTRIBUTORS BE LIABLE FOR ANY
 * DIRECT, INDIRECT, INCIDENTAL, SPECIAL, EXEMPLARY, OR CONSEQUENTIAL DAMAGES
 * (INCLUDING, BUT NOT LIMITED TO, PROCUREMENT OF SUBSTITUTE GOODS OR SERVICES;
 * LOSS OF USE, DATA, OR PROFITS; OR BUSINESS INTERRUPTION) HOWEVER CAUSED AND
 * ON ANY THEORY OF LIABILITY, WHETHER IN CONTRACT, STRICT LIABILITY, OR TORT
 * (INCLUDING NEGLIGENCE OR OTHERWISE) ARISING IN ANY WAY OUT OF THE USE OF THIS
 * SOFTWARE, EVEN IF ADVISED OF THE POSSIBILITY OF SUCH DAMAGE.
 */

using System.Text.RegularExpressions;
using System.Xml.Linq;
using OpenMetaverse.StructuredData;

using OpenMetaverse;

using OpenSim.Framework;
using OpenSim.Region.Framework.Scenes;
using OpenSim.Tests.Common;

namespace OpenSim.Capabilities.Handlers.FetchInventory.Tests
{
    public class FetchInventoryDescendents2HandlerTests : OpenSimTestCase
    {
        private UUID m_userID = new UUID("00000000-0000-0000-0000-000000000001");
        private UUID m_rootFolderID;
        private int m_rootDescendents;
        private UUID m_notecardsFolder;
        private UUID m_objectsFolder;

        private Scene Init()
        {
            // Create an inventory that looks like this:
            //
            // /My Inventory
            //   <other system folders>
            //   /Objects
            //      Some Object
            //   /Notecards
            //      Notecard 1
            //      Notecard 2
            //   /Test Folder
            //      Link to notecard  -> /Notecards/Notecard 2
            //      Link to Objects folder -> /Objects

            Scene scene = new SceneHelpers().SetupScene();

            scene.InventoryService.CreateUserInventory(m_userID);

            m_rootFolderID = scene.InventoryService.GetRootFolder(m_userID).ID;

            InventoryFolderBase of = scene.InventoryService.GetFolderForType(m_userID, FolderType.Object);
            m_objectsFolder = of.ID;

            // Add an object
            InventoryItemBase item = new InventoryItemBase(new UUID("b0000000-0000-0000-0000-00000000000b"), m_userID);
            item.AssetID = UUID.Random();
            item.AssetType = (int)AssetType.Object;
            item.Folder = m_objectsFolder;
            item.Name = "Some Object";
            scene.InventoryService.AddItem(item);

            InventoryFolderBase ncf = scene.InventoryService.GetFolderForType(m_userID, FolderType.Notecard);
            m_notecardsFolder = ncf.ID;

            // Add a notecard
            item = new InventoryItemBase(new UUID("10000000-0000-0000-0000-000000000001"), m_userID);
            item.AssetID = UUID.Random();
            item.AssetType = (int)AssetType.Notecard;
            item.Folder = m_notecardsFolder;
            item.Name = "Test Notecard 1";
            scene.InventoryService.AddItem(item);
            // Add another notecard
            item.ID = new UUID("20000000-0000-0000-0000-000000000002");
            item.AssetID = new UUID("a0000000-0000-0000-0000-00000000000a");
            item.Name = "Test Notecard 2";
            scene.InventoryService.AddItem(item);

            // Add a folder
            InventoryFolderBase folder = new InventoryFolderBase(new UUID("f0000000-0000-0000-0000-00000000000f"), "Test Folder", m_userID, m_rootFolderID);
            folder.Type = (short)FolderType.None;
            scene.InventoryService.AddFolder(folder);

            // Add a link to notecard 2 in Test Folder
            item.AssetID = item.ID; // use item ID of notecard 2
            item.ID = new UUID("40000000-0000-0000-0000-000000000004");
            item.AssetType = (int)AssetType.Link;
            item.Folder = folder.ID;
            item.Name = "Link to notecard";
            scene.InventoryService.AddItem(item);

            // Add a link to the Objects folder in Test Folder
            item.AssetID = scene.InventoryService.GetFolderForType(m_userID, FolderType.Object).ID; // use item ID of Objects folder
            item.ID = new UUID("50000000-0000-0000-0000-000000000005");
            item.AssetType = (int)AssetType.LinkFolder;
            item.Folder = folder.ID;
            item.Name = "Link to Objects folder";
            scene.InventoryService.AddItem(item);

            InventoryCollection coll = scene.InventoryService.GetFolderContent(m_userID, m_rootFolderID);
            m_rootDescendents = coll.Items.Count + coll.Folders.Count;
            Console.WriteLine("Number of descendents: " + m_rootDescendents);
            return scene;
        }

        private string dorequest(FetchInvDescHandler handler, string request, UUID cachedMissing = default)
        {
            TestOSHttpRequest req = new TestOSHttpRequest();
            TestOSHttpResponse resp = new TestOSHttpResponse();
            using(ExpiringKey<UUID> bad = new ExpiringKey<UUID>(5000)) // bad but this is test
            using (MemoryStream ms = new MemoryStream(Utils.StringToBytes(request), false))
            {
                if (cachedMissing != UUID.Zero) bad.Add(cachedMissing);
                req.InputStream = ms;
                handler.FetchInventoryDescendentsRequest(req, resp, bad);
            }
            return Util.UTF8.GetString(resp.RawBuffer);
        }

        [Fact]
        public void FolderOnlyFetchReportsTheLinksEvenWhenTheirItemsAreNotRequested()
        {
            var scene = Init();
            var handler = new FetchInvDescHandler(scene.InventoryService, null, scene);
            const string folder = "f0000000-0000-0000-0000-00000000000f";
            string request = $"<llsd><map><key>folders</key><array><map><key>folder_id</key><uuid>{folder}</uuid>"
                + $"<key>owner_id</key><uuid>{m_userID}</uuid><key>fetch_items</key><boolean>0</boolean>"
                + "<key>fetch_folders</key><boolean>1</boolean></map></array></map></llsd>";

            var map = (OSDMap)OSDParser.DeserializeLLSDXml(dorequest(handler, request));
            var folders = (OSDArray)map["folders"];
            var category = (OSDMap)folders[0];
            Assert.Equal(2, category["descendents"].AsInteger());
            Assert.Empty((OSDArray)category["items"]);
        }

        [Theory]
        [InlineData(true, true)]
        [InlineData(false, true)]
        [InlineData(true, false)]
        [InlineData(false, false)]
        public void MissingFolderAndOutfitLinksAreReportedInOneViewerResponse(bool includeOutfit, bool cached)
        {
            var scene = Init();
            var handler = new FetchInvDescHandler(scene.InventoryService, null, scene);
            UUID missing = UUID.Random();
            UUID outfit = new UUID("f0000000-0000-0000-0000-00000000000f");
            string Folder(UUID id) => $"<map><key>folder_id</key><uuid>{id}</uuid><key>owner_id</key><uuid>{m_userID}</uuid>"
                + "<key>fetch_items</key><boolean>1</boolean><key>fetch_folders</key><boolean>1</boolean></map>";
            string request = "<llsd><map><key>folders</key><array>" + Folder(missing)
                + (includeOutfit ? Folder(outfit) : "") + "</array></map></llsd>";

            string xml = dorequest(handler, request, cached ? missing : UUID.Zero);
            var map = Assert.Single(XDocument.Parse(xml).Root.Elements());
            Assert.Equal("map", map.Name.LocalName);
            var fields = map.Elements("key").ToDictionary(k => k.Value, k => k.ElementsAfterSelf().First());
            Assert.Contains(missing.ToString(), fields["bad_folders"].Value);
            if (includeOutfit)
                Assert.Contains("Link to notecard", fields["folders"].Value);
            else
                Assert.Empty(fields["folders"].Elements());
        }

        [Fact]
        public void Test_001_SimpleFolder()
        {
            TestHelpers.InMethod();

            Scene scene = Init();

            FetchInvDescHandler handler = new FetchInvDescHandler(scene.InventoryService, null, scene);

            string request = "<llsd><map><key>folders</key><array><map><key>fetch_folders</key><integer>1</integer><key>fetch_items</key><boolean>1</boolean><key>folder_id</key><uuid>";
            request += m_rootFolderID;
            request += "</uuid><key>owner_id</key><uuid>";
            request += m_userID.ToString();
            request += "</uuid><key>sort_order</key><integer>1</integer></map></array></map></llsd>";

            string llsdresponse = dorequest(handler, request);

            Assert.True(llsdresponse != null, "Incorrect null response");
            Assert.True(llsdresponse != string.Empty, "Incorrect empty response");
            Assert.True(llsdresponse.Contains(m_userID.ToString()), "Response should contain userID");

            string descendents = "descendents</key><integer>" + m_rootDescendents + "</integer>";
            Assert.True(llsdresponse.Contains(descendents), "Incorrect number of descendents");
            Console.WriteLine(llsdresponse);
        }

        [Fact]
        public void Test_002_MultipleFolders()
        {
            TestHelpers.InMethod();

            Scene scene = Init();

            FetchInvDescHandler handler = new FetchInvDescHandler(scene.InventoryService, null, scene);

            string request = "<llsd><map><key>folders</key><array>";
            request += "<map><key>fetch_folders</key><integer>1</integer><key>fetch_items</key><boolean>1</boolean><key>folder_id</key><uuid>";
            request += m_rootFolderID;
            request += "</uuid><key>owner_id</key><uuid>00000000-0000-0000-0000-000000000001</uuid><key>sort_order</key><integer>1</integer></map>";
            request += "<map><key>fetch_folders</key><integer>1</integer><key>fetch_items</key><boolean>1</boolean><key>folder_id</key><uuid>";
            request += m_notecardsFolder;
            request += "</uuid><key>owner_id</key><uuid>00000000-0000-0000-0000-000000000001</uuid><key>sort_order</key><integer>1</integer></map>";
            request += "</array></map></llsd>";

            string llsdresponse = dorequest(handler, request);
            Console.WriteLine(llsdresponse);

            string descendents = "descendents</key><integer>" + m_rootDescendents + "</integer>";
            Assert.True(llsdresponse.Contains(descendents), "Incorrect number of descendents for root folder");
            descendents = "descendents</key><integer>2</integer>";
            Assert.True(llsdresponse.Contains(descendents), "Incorrect number of descendents for Notecard folder");

            Assert.True(llsdresponse.Contains("10000000-0000-0000-0000-000000000001"), "Notecard 1 is missing from response");
            Assert.True(llsdresponse.Contains("20000000-0000-0000-0000-000000000002"), "Notecard 2 is missing from response");
        }

        [Fact]
        public void Test_003_Links()
        {
            TestHelpers.InMethod();

            Scene scene = Init();

            FetchInvDescHandler handler = new FetchInvDescHandler(scene.InventoryService, null, scene);

            string request = "<llsd><map><key>folders</key><array><map><key>fetch_folders</key><integer>1</integer><key>fetch_items</key><boolean>1</boolean><key>folder_id</key><uuid>";
            request += "f0000000-0000-0000-0000-00000000000f";
            request += "</uuid><key>owner_id</key><uuid>00000000-0000-0000-0000-000000000001</uuid><key>sort_order</key><integer>1</integer></map></array></map></llsd>";

            string llsdresponse = dorequest(handler, request);
            Console.WriteLine(llsdresponse);

            string descendents = "descendents</key><integer>2</integer>";
            Assert.True(llsdresponse.Contains(descendents), "Incorrect number of descendents for Test Folder");

            // Make sure that the note card link is included
            Assert.True(llsdresponse.Contains("Link to notecard"), "Link to notecard is missing");

            //Make sure the notecard item itself is included
            Assert.True(llsdresponse.Contains("Test Notecard 2"), "Notecard 2 item (the source) is missing");

            // Make sure that the source item is before the link item
            int pos1 = llsdresponse.IndexOf("Test Notecard 2");
            int pos2 = llsdresponse.IndexOf("Link to notecard");
            Assert.True(pos1 < pos2, "Source of link is after link");

            // Make sure the folder link is included
            Assert.True(llsdresponse.Contains("Link to Objects folder"), "Link to Objects folder is missing");

/* contents of link folder are not supposed to be listed
            // Make sure the objects inside the Objects folder are included
            // Note: I'm not entirely sure this is needed, but that's what I found in the implementation
            Assert.True(llsdresponse.Contains("Some Object"), "Some Object item (contents of the source) is missing");
*/
            // Make sure that the source item is before the link item
            pos1 = llsdresponse.IndexOf("Some Object");
            pos2 = llsdresponse.IndexOf("Link to Objects folder");
            Assert.True(pos1 < pos2, "Contents of source of folder link is after folder link");
        }

        [Fact]
        public void Test_004_DuplicateFolders()
        {
            TestHelpers.InMethod();

            Scene scene = Init();

            FetchInvDescHandler handler = new FetchInvDescHandler(scene.InventoryService, null, scene);

            string request = "<llsd><map><key>folders</key><array>";
            request += "<map><key>fetch_folders</key><integer>1</integer><key>fetch_items</key><boolean>1</boolean><key>folder_id</key><uuid>";
            request += m_rootFolderID;
            request += "</uuid><key>owner_id</key><uuid>00000000-0000-0000-0000-000000000000</uuid><key>sort_order</key><integer>1</integer></map>";
            request += "<map><key>fetch_folders</key><integer>1</integer><key>fetch_items</key><boolean>1</boolean><key>folder_id</key><uuid>";
            request += m_notecardsFolder;
            request += "</uuid><key>owner_id</key><uuid>00000000-0000-0000-0000-000000000000</uuid><key>sort_order</key><integer>1</integer></map>";
            request += "<map><key>fetch_folders</key><integer>1</integer><key>fetch_items</key><boolean>1</boolean><key>folder_id</key><uuid>";
            request += m_rootFolderID;
            request += "</uuid><key>owner_id</key><uuid>00000000-0000-0000-0000-000000000000</uuid><key>sort_order</key><integer>1</integer></map>";
            request += "<map><key>fetch_folders</key><integer>1</integer><key>fetch_items</key><boolean>1</boolean><key>folder_id</key><uuid>";
            request += m_notecardsFolder;
            request += "</uuid><key>owner_id</key><uuid>00000000-0000-0000-0000-000000000000</uuid><key>sort_order</key><integer>1</integer></map>";
            request += "</array></map></llsd>";

            string llsdresponse = dorequest(handler, request);
            Console.WriteLine(llsdresponse);

            string root_folder = "<key>folder_id</key><uuid>" + m_rootFolderID + "</uuid>";
            string notecards_folder = "<key>folder_id</key><uuid>" + m_notecardsFolder + "</uuid>";
            string notecards_category = "<key>category_id</key><uuid>" + m_notecardsFolder + "</uuid>";

            Assert.True(llsdresponse.Contains(root_folder), "Missing root folder");
            Assert.True(llsdresponse.Contains(notecards_folder), "Missing notecards folder");
            int count = Regex.Matches(llsdresponse, root_folder).Count;
            Assert.Equal(1, count);
            count = Regex.Matches(llsdresponse, notecards_folder).Count;
            Assert.Equal(1, count);
            count = Regex.Matches(llsdresponse, notecards_category).Count;
            Assert.Equal(1, count); // Notecards will also be a category on root
        }

        [Fact]
        public void Test_005_FolderZero()
        {

            TestHelpers.InMethod();

            Scene scene = Init();

            FetchInvDescHandler handler = new FetchInvDescHandler(scene.InventoryService, null, scene);

            string request = "<llsd><map><key>folders</key><array><map><key>fetch_folders</key><integer>1</integer><key>fetch_items</key><boolean>1</boolean><key>folder_id</key><uuid>";
            request += UUID.Zero;
            request += "</uuid><key>owner_id</key><uuid>00000000-0000-0000-0000-000000000000</uuid><key>sort_order</key><integer>1</integer></map></array></map></llsd>";

            string llsdresponse = dorequest(handler, request);

            Assert.True(llsdresponse != null, "Incorrect null response");
            Assert.True(llsdresponse != string.Empty, "Incorrect empty response");
            // we do return a answer now
            //Assert.True(llsdresponse.Contains("bad_folders</key><array><uuid>00000000-0000-0000-0000-000000000000"), "Folder Zero should be a bad folder");

            Console.WriteLine(llsdresponse);
        }
    }

}