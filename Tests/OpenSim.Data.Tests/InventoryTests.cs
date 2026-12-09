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

using Xunit;
using OpenMetaverse;
using OpenSim.Framework;
using OpenSim.Tests.Common;
using System.Data.Common;

// DBMS-specific:
using OpenSim.Data.MySQL;
using MySqlConnector;

namespace OpenSim.Data.Tests
{
    public sealed class MySqlInventoryTests : DataSuiteTests<InventoryTests<MySqlConnection, MySQLInventoryData>>
    {
        public MySqlInventoryTests(DataSuite<InventoryTests<MySqlConnection, MySQLInventoryData>> suite) : base(suite) { }
    }

    public class InventoryTests<TConn, TInvStore> : BasicDataServiceTest<TConn, TInvStore>
        where TConn : DbConnection, new()
        where TInvStore : class, IInventoryDataPlugin, new()
    {
        public IInventoryDataPlugin db;

        public UUID zero = UUID.Zero;

        public UUID folder1 = UUID.Random();
        public UUID folder2 = UUID.Random();
        public UUID folder3 = UUID.Random();
        public UUID owner1 = UUID.Random();
        public UUID owner2 = UUID.Random();
        public UUID owner3 = UUID.Random();

        public UUID item1 = UUID.Random();
        public UUID item2 = UUID.Random();
        public UUID item3 = UUID.Random();
        public UUID asset1 = UUID.Random();
        public UUID asset2 = UUID.Random();
        public UUID asset3 = UUID.Random();

        public string name1;
        public string name2 = "First Level folder";
        public string name3 = "First Level folder 2";
        public string niname1 = "My Shirt";
        public string iname1 = "Shirt";
        public string iname2 = "Text Board";
        public string iname3 = "No Pants Barrel";

        public InventoryTests(string conn) : base(conn)
        {
            name1 = "Root Folder for " + owner1.ToString();
        }
        public InventoryTests() : this("") { }

        protected override void InitService(object service)
        {
            ClearDB();
            db = (IInventoryDataPlugin)service;
            db.Initialise(m_connStr);
        }

        private void ClearDB()
        {
            DropTables("inventoryitems", "inventoryfolders");
            ResetMigrations("InventoryStore");
        }

        [DataStep]
        public void T001_LoadEmpty()
        {
            TestHelpers.InMethod();

            Assert.Null(db.getInventoryFolder(zero));
            Assert.Null(db.getInventoryFolder(folder1));
            Assert.Null(db.getInventoryFolder(folder2));
            Assert.Null(db.getInventoryFolder(folder3));

            Assert.Null(db.getInventoryItem(zero));
            Assert.Null(db.getInventoryItem(item1));
            Assert.Null(db.getInventoryItem(item2));
            Assert.Null(db.getInventoryItem(item3));

            Assert.Null(db.getUserRootFolder(zero));
            Assert.Null(db.getUserRootFolder(owner1));
        }

        // 01x - folder tests
        [DataStep]
        public void T010_FolderNonParent()
        {
            TestHelpers.InMethod();

            InventoryFolderBase f1 = NewFolder(folder2, folder1, owner1, name2);
            // the folder will go in
            db.addInventoryFolder(f1);
            InventoryFolderBase f1a = db.getUserRootFolder(owner1);
            Assert.Null(f1a);
        }

        [DataStep]
        public void T011_FolderCreate()
        {
            TestHelpers.InMethod();

            InventoryFolderBase f1 = NewFolder(folder1, zero, owner1, name1);
            // TODO: this is probably wrong behavior, but is what we have
            // db.updateInventoryFolder(f1);
            // InventoryFolderBase f1a = db.getUserRootFolder(owner1);
            // Assert.That(uuid1, Is.EqualTo(f1a.ID))
            // Assert.That(name1, Text.Matches(f1a.Name), "Assert.That(name1, Text.Matches(f1a.Name))");
            // Assert.That(db.getUserRootFolder(owner1), Is.Null);

            // succeed with true
            db.addInventoryFolder(f1);
            InventoryFolderBase f1a = db.getUserRootFolder(owner1);
            Assert.Equal(f1a.ID, folder1); // "Assert.That(folder1, Is.EqualTo(f1a.ID))"
            Assert.Matches(f1a.Name, name1);
        }

        // we now have the following tree
        // folder1
        //   +--- folder2
        //   +--- folder3

        [DataStep]
        public void T012_FolderList()
        {
            TestHelpers.InMethod();

            InventoryFolderBase f2 = NewFolder(folder3, folder1, owner1, name3);
            db.addInventoryFolder(f2);

            Assert.Single(db.getInventoryFolders(zero)); // "Assert.That(db.getInventoryFolders(zero).Count, Is.EqualTo(1))"
            Assert.Equal(2, db.getInventoryFolders(folder1).Count); // "Assert.That(db.getInventoryFolders(folder1).Count, Is.EqualTo(2))"
            Assert.Empty(db.getInventoryFolders(folder2)); // "Assert.That(db.getInventoryFolders(folder2).Count, Is.EqualTo(0))"
            Assert.Empty(db.getInventoryFolders(folder3)); // "Assert.That(db.getInventoryFolders(folder3).Count, Is.EqualTo(0))"
            Assert.Empty(db.getInventoryFolders(UUID.Random())); // "Assert.That(db.getInventoryFolders(UUID.Random()).Count, Is.EqualTo(0))"

        }

        [DataStep]
        public void T013_FolderHierarchy()
        {
            TestHelpers.InMethod();

            int n = db.getFolderHierarchy(zero).Count;  // (for dbg - easier to see what's returned)
            Assert.Equal(0, n); // "Assert.That(db.getFolderHierarchy(zero).Count, Is.EqualTo(0))"
            n = db.getFolderHierarchy(folder1).Count;
            Assert.Equal(2, n); // "Assert.That(db.getFolderHierarchy(folder1).Count, Is.EqualTo(2))"
            Assert.Empty(db.getFolderHierarchy(folder2)); // "Assert.That(db.getFolderHierarchy(folder2).Count, Is.EqualTo(0))"
            Assert.Empty(db.getFolderHierarchy(folder3)); // "Assert.That(db.getFolderHierarchy(folder3).Count, Is.EqualTo(0))"
            Assert.Empty(db.getFolderHierarchy(UUID.Random())); // "Assert.That(db.getFolderHierarchy(UUID.Random()).Count, Is.EqualTo(0))"
        }


        [DataStep]
        public void T014_MoveFolder()
        {
            TestHelpers.InMethod();

            InventoryFolderBase f2 = db.getInventoryFolder(folder2);
            f2.ParentID = folder3;
            db.moveInventoryFolder(f2);

            Assert.Single(db.getInventoryFolders(zero)); // "Assert.That(db.getInventoryFolders(zero).Count, Is.EqualTo(1))"
            Assert.Single(db.getInventoryFolders(folder1)); // "Assert.That(db.getInventoryFolders(folder1).Count, Is.EqualTo(1))"
            Assert.Empty(db.getInventoryFolders(folder2)); // "Assert.That(db.getInventoryFolders(folder2).Count, Is.EqualTo(0))"
            Assert.Single(db.getInventoryFolders(folder3)); // "Assert.That(db.getInventoryFolders(folder3).Count, Is.EqualTo(1))"
            Assert.Empty(db.getInventoryFolders(UUID.Random())); // "Assert.That(db.getInventoryFolders(UUID.Random()).Count, Is.EqualTo(0))"
        }

        [DataStep]
        public void T015_FolderHierarchy()
        {
            TestHelpers.InMethod();

            Assert.Empty(db.getFolderHierarchy(zero)); // "Assert.That(db.getFolderHierarchy(zero).Count, Is.EqualTo(0))"
            Assert.Equal(2, db.getFolderHierarchy(folder1).Count); // "Assert.That(db.getFolderHierarchy(folder1).Count, Is.EqualTo(2))"
            Assert.Empty(db.getFolderHierarchy(folder2)); // "Assert.That(db.getFolderHierarchy(folder2).Count, Is.EqualTo(0))"
            Assert.Single(db.getFolderHierarchy(folder3)); // "Assert.That(db.getFolderHierarchy(folder3).Count, Is.EqualTo(1))"
            Assert.Empty(db.getFolderHierarchy(UUID.Random())); // "Assert.That(db.getFolderHierarchy(UUID.Random()).Count, Is.EqualTo(0))"
        }

        // Item tests
        [DataStep]
        public void T100_NoItems()
        {
            TestHelpers.InMethod();

            Assert.Empty(db.getInventoryInFolder(zero)); // "Assert.That(db.getInventoryInFolder(zero).Count, Is.EqualTo(0))"
            Assert.Empty(db.getInventoryInFolder(folder1)); // "Assert.That(db.getInventoryInFolder(folder1).Count, Is.EqualTo(0))"
            Assert.Empty(db.getInventoryInFolder(folder2)); // "Assert.That(db.getInventoryInFolder(folder2).Count, Is.EqualTo(0))"
            Assert.Empty(db.getInventoryInFolder(folder3)); // "Assert.That(db.getInventoryInFolder(folder3).Count, Is.EqualTo(0))"
        }

        // TODO: Feeding a bad inventory item down the data path will
        // crash the system.  This is largely due to the builder
        // routines.  That should be fixed and tested for.
        [DataStep]
        public void T101_CreatItems()
        {
            TestHelpers.InMethod();

            db.addInventoryItem(NewItem(item1, folder3, owner1, iname1, asset1));
            db.addInventoryItem(NewItem(item2, folder3, owner1, iname2, asset2));
            db.addInventoryItem(NewItem(item3, folder3, owner1, iname3, asset3));
            Assert.Equal(3, db.getInventoryInFolder(folder3).Count); // "Assert.That(db.getInventoryInFolder(folder3).Count, Is.EqualTo(3))"
        }

        [DataStep]
        public void T102_CompareItems()
        {
            TestHelpers.InMethod();

            InventoryItemBase i1 = db.getInventoryItem(item1);
            InventoryItemBase i2 = db.getInventoryItem(item2);
            InventoryItemBase i3 = db.getInventoryItem(item3);
            Assert.Equal(iname1, i1.Name); // "Assert.That(i1.Name, Is.EqualTo(iname1))"
            Assert.Equal(iname2, i2.Name); // "Assert.That(i2.Name, Is.EqualTo(iname2))"
            Assert.Equal(iname3, i3.Name); // "Assert.That(i3.Name, Is.EqualTo(iname3))"
            Assert.Equal(owner1, i1.Owner); // "Assert.That(i1.Owner, Is.EqualTo(owner1))"
            Assert.Equal(owner1, i2.Owner); // "Assert.That(i2.Owner, Is.EqualTo(owner1))"
            Assert.Equal(owner1, i3.Owner); // "Assert.That(i3.Owner, Is.EqualTo(owner1))"
            Assert.Equal(asset1, i1.AssetID); // "Assert.That(i1.AssetID, Is.EqualTo(asset1))"
            Assert.Equal(asset2, i2.AssetID); // "Assert.That(i2.AssetID, Is.EqualTo(asset2))"
            Assert.Equal(asset3, i3.AssetID); // "Assert.That(i3.AssetID, Is.EqualTo(asset3))"
        }

        [DataStep]
        public void T103_UpdateItem()
        {
            TestHelpers.InMethod();

            // TODO: probably shouldn't have the ability to have an
            // owner of an item in a folder not owned by the user

            InventoryItemBase i1 = db.getInventoryItem(item1);
            i1.Name = niname1;
            i1.Description = niname1;
            i1.Owner = owner2;
            db.updateInventoryItem(i1);

            i1 = db.getInventoryItem(item1);
            Assert.Equal(niname1, i1.Name); // "Assert.That(i1.Name, Is.EqualTo(niname1))"
            Assert.Equal(niname1, i1.Description); // "Assert.That(i1.Description, Is.EqualTo(niname1))"
            Assert.Equal(owner2, i1.Owner); // "Assert.That(i1.Owner, Is.EqualTo(owner2))"
        }

        [DataStep]
        public void T104_RandomUpdateItem()
        {
            TestHelpers.InMethod();

            PropertyScrambler<InventoryFolderBase> folderScrambler =
                new PropertyScrambler<InventoryFolderBase>()
                    .DontScramble(x => x.Owner)
                    .DontScramble(x => x.ParentID)
                    .DontScramble(x => x.ID);
            UUID owner = UUID.Random();
            UUID folder = UUID.Random();
            UUID rootId = UUID.Random();
            UUID rootAsset = UUID.Random();
            InventoryFolderBase f1 = NewFolder(folder, zero, owner, name1);
            folderScrambler.Scramble(f1);

            db.addInventoryFolder(f1);
            InventoryFolderBase f1a = db.getUserRootFolder(owner);
            PropertyCompareConstraint.AssertMatches(f1a, Constraints.PropertyCompareConstraint(f1));

            folderScrambler.Scramble(f1a);

            db.updateInventoryFolder(f1a);

            InventoryFolderBase f1b = db.getUserRootFolder(owner);
            PropertyCompareConstraint.AssertMatches(f1b, Constraints.PropertyCompareConstraint(f1a));

            //Now we have a valid folder to insert into, we can insert the item.
            PropertyScrambler<InventoryItemBase> inventoryScrambler =
                new PropertyScrambler<InventoryItemBase>()
                    .DontScramble(x => x.ID)
                    .DontScramble(x => x.AssetID)
                    .DontScramble(x => x.Owner)
                    .DontScramble(x => x.Folder);
            InventoryItemBase root = NewItem(rootId, folder, owner, iname1, rootAsset);
            inventoryScrambler.Scramble(root);
            db.addInventoryItem(root);

            InventoryItemBase expected = db.getInventoryItem(rootId);
            PropertyCompareConstraint.AssertMatches(expected, Constraints.PropertyCompareConstraint(root)
                                    .IgnoreProperty(x => x.InvType)
                                    .IgnoreProperty(x => x.CreatorIdAsUuid)
                                    .IgnoreProperty(x => x.Description)
                                    .IgnoreProperty(x => x.CreatorIdentification)
                                    .IgnoreProperty(x => x.CreatorData)
                                    // added for XInventory (InventoryStore migration 8); this legacy
                                    // IInventoryDataPlugin, which nothing loads any more, doesn't carry it
                                    .IgnoreProperty(x => x.ExperienceID));

            inventoryScrambler.Scramble(expected);
            db.updateInventoryItem(expected);

            InventoryItemBase actual = db.getInventoryItem(rootId);
            PropertyCompareConstraint.AssertMatches(actual, Constraints.PropertyCompareConstraint(expected)
                                    .IgnoreProperty(x => x.InvType)
                                    .IgnoreProperty(x => x.CreatorIdAsUuid)
                                    .IgnoreProperty(x => x.Description)
                                    .IgnoreProperty(x => x.CreatorIdentification)
                                    .IgnoreProperty(x => x.CreatorData)
                                    // added for XInventory (InventoryStore migration 8); this legacy
                                    // IInventoryDataPlugin, which nothing loads any more, doesn't carry it
                                    .IgnoreProperty(x => x.ExperienceID));
        }

        [DataStep]
        public void T999_StillNull()
        {
            TestHelpers.InMethod();

            // After all tests are run, these should still return no results
            Assert.Null(db.getInventoryFolder(zero));
            Assert.Null(db.getInventoryItem(zero));
            Assert.Null(db.getUserRootFolder(zero));
            Assert.Empty(db.getInventoryInFolder(zero)); // "Assert.That(db.getInventoryInFolder(zero).Count, Is.EqualTo(0))"
        }

        private InventoryItemBase NewItem(UUID id, UUID parent, UUID owner, string name, UUID asset)
        {
            InventoryItemBase i = new InventoryItemBase();
            i.ID = id;
            i.Folder = parent;
            i.Owner = owner;
            i.CreatorId = owner.ToString();
            i.Name = name;
            i.Description = name;
            i.AssetID = asset;
            return i;
        }

        private InventoryFolderBase NewFolder(UUID id, UUID parent, UUID owner, string name)
        {
            InventoryFolderBase f = new InventoryFolderBase();
            f.ID = id;
            f.ParentID = parent;
            f.Owner = owner;
            f.Name = name;
            return f;
        }
    }
}
