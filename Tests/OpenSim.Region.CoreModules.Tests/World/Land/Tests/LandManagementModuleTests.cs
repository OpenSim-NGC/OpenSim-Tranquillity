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

using System.Linq;
using Xunit;
using OpenMetaverse;
using OpenSim.Framework;
using OpenSim.Region.Framework.Scenes;
using OpenSim.Tests.Common;

namespace OpenSim.Region.CoreModules.World.Land.Tests;

public class LandManagementModuleTests : OpenSimTestCase
{
    [Theory]
    [InlineData(0)]
    [InlineData(100)]
    [InlineData(1000000)]
    public void ParcelFloorAppliesOncePerOwnerAndRespectsRegionCapacity(int minimum)
    {
        var config = new Nini.Config.IniConfigSource();
        config.AddConfig("PrimLimitsModule").Set("MinimumParcelPrims", minimum);
        var scene = new SceneHelpers().SetupScene("parcel test", UUID.Random(), 1000, 1000, 256, 256, config);
        var land = new LandManagementModule();
        SceneHelpers.SetupSceneModules(scene, config, land, new PrimCountModule());
        UUID owner = UUID.Random();

        ILandObject SmallParcel(int west, UUID parcelOwner)
        {
            var parcel = new LandObject(parcelOwner, false, scene);
            parcel.SetLandBitmap(parcel.GetSquareLandBitmap(west, 0, west + 4, 4));
            return land.AddLandObject(parcel);
        }

        var first = SmallParcel(0, owner);
        SmallParcel(4, owner);
        var neighboring = SmallParcel(8, UUID.Random());
        land.EventManagerOnParcelPrimCountUpdate();
        int capacity = scene.RegionInfo.ObjectCapacity;
        int PerArea(int area) => (int)(area * (double)capacity / (256 * 256) + 0.5);
        int parcelLimit = Math.Min(capacity, Math.Max(minimum, PerArea(16)));
        Assert.Equal(parcelLimit, first.GetParcelMaxPrimCount());
        Assert.Equal(minimum == 0 ? PerArea(32) : Math.Min(capacity, Math.Max(minimum, PerArea(32))), first.GetSimulatorMaxPrimCount());

        var existing = SceneHelpers.CreateSceneObject(2, neighboring.LandData.OwnerID);
        existing.AbsolutePosition = new OpenMetaverse.Vector3(10, 2, 25);
        scene.AddNewSceneObject(existing, false);
        land.EventManagerOnParcelPrimCountUpdate();
        Assert.Equal(2, neighboring.PrimCounts.Total);
        // The viewer displays a parcel's nominal share. Enforcement uses the
        // pooled simulator allowance, limited by other owners' usage.
        Assert.Equal(parcelLimit, first.GetParcelMaxPrimCount());
        if (minimum > capacity)
            Assert.Equal(capacity - 2, first.GetSimulatorMaxPrimCount());
        var own = SceneHelpers.CreateSceneObject(3, owner, 0x10);
        own.AbsolutePosition = new OpenMetaverse.Vector3(6, 2, 25);
        Assert.True(scene.AddNewSceneObject(own, false));
        scene.EventManager.TriggerParcelPrimCountTainted();
        land.EventManagerOnParcelPrimCountUpdate();
        Assert.Equal(3, first.PrimCounts.Simulator);
        if (minimum > capacity)
            Assert.Equal(capacity - 2, first.GetSimulatorMaxPrimCount());
        Assert.Equal(minimum == 0 ? PerArea(32) : Math.Min(capacity - 2, Math.Max(minimum, PerArea(32))), first.GetSimulatorMaxPrimCount());
    }

    [Fact]
    public void TestAddLandObject()
    {
        TestHelpers.InMethod();
//            TestHelpers.EnableLogging();

        UUID userId = TestHelpers.ParseTail(0x1);

        LandManagementModule lmm = new LandManagementModule();
        Scene scene = new SceneHelpers().SetupScene();
        SceneHelpers.SetupSceneModules(scene, lmm);

        ILandObject lo = new LandObject(userId, false, scene);
        lo.LandData.Name = "lo1";
        lo.SetLandBitmap(
            lo.GetSquareLandBitmap(0, 0, (int)Constants.RegionSize, (int)Constants.RegionSize));
        lo = lmm.AddLandObject(lo);

        // TODO: Should add asserts to check that land object was added properly.

        // At the moment, this test just makes sure that we can't add a land object that overlaps the areas that
        // the first still holds.
        ILandObject lo2 = new LandObject(userId, false, scene);
        lo2.SetLandBitmap(
            lo2.GetSquareLandBitmap(0, 0, (int)Constants.RegionSize, (int)Constants.RegionSize));
        lo2.LandData.Name = "lo2";
        lo2 = lmm.AddLandObject(lo2);

        {
            ILandObject loAtCoord = lmm.GetLandObject(0, 0);
            // TODO: Assert.Equal(,); - incomplete assertion
            // TODO: Assert.Equal(,); - incomplete assertion
        }

        {
            ILandObject loAtCoord = lmm.GetLandObject((int)Constants.RegionSize - 1, ((int)Constants.RegionSize - 1));
            // TODO: Assert.Equal(,); - incomplete assertion
            // TODO: Assert.Equal(,); - incomplete assertion
        }
    }

    private sealed class ParcelFixture
    {
        public readonly UUID OwnerId = TestHelpers.ParseTail(0x1);
        public readonly LandManagementModule Module = new LandManagementModule();
        public readonly Scene Scene = new SceneHelpers().SetupScene();
        public readonly TestClient Client;
        public readonly ILandObject Parcel;
        public int Stores;

        public ParcelFixture()
        {
            SceneHelpers.SetupSceneModules(Scene, Module);
            // No PermissionsModule is loaded, so the parcel permission checks allow the owner's edits.
            Client = new TestClient(SceneHelpers.GenerateAgentData(OwnerId), Scene);

            ILandObject lo = new LandObject(OwnerId, false, Scene);
            lo.SetLandBitmap(
                lo.GetSquareLandBitmap(0, 0, (int)Constants.RegionSize, (int)Constants.RegionSize));
            Parcel = Module.AddLandObject(lo);

            // The scene stores a parcel whenever this event fires.
            Scene.EventManager.OnLandObjectAdded += _ => Stores++;
        }

        public void SendAccessList(AccessList list, UUID transaction, params UUID[] agents)
        {
            List<LandAccessEntry> entries = new();
            foreach (UUID agent in agents)
                entries.Add(new LandAccessEntry { AgentID = agent, Flags = list, Expires = 0 });
            Module.ClientOnParcelAccessListUpdateRequest(
                OwnerId, (uint)list, transaction, Parcel.LandData.LocalID, entries, Client);
        }

        public LandData Current => Module.GetLandObject(0, 0).LandData;

        public void SendExperienceList(uint flag, UUID transaction, params UUID[] experiences)
        {
            List<LandAccessEntry> entries = new();
            foreach (UUID experience in experiences)
                entries.Add(new LandAccessEntry { AgentID = experience, Flags = (AccessList)flag, Expires = 0 });
            Module.ClientOnParcelAccessListUpdateRequest(
                OwnerId, flag, transaction, Parcel.LandData.LocalID, entries, Client);
        }
    }

    // The viewer's Experiences tab edits parcel experiences through ParcelAccessListUpdate with
    // flags 8 (allow) and 16 (block). They must land on LandData, not as access-list entries,
    // and must be stored so they survive a restart.
    [Fact]
    public void TestParcelExperienceListsAreStoredOnLandData()
    {
        TestHelpers.InMethod();
        ParcelFixture f = new ParcelFixture();
        UUID allowed = TestHelpers.ParseTail(0x11);
        UUID blocked = TestHelpers.ParseTail(0x12);

        f.SendExperienceList(LandObject.AllowedExperienceFlag, UUID.Random(), allowed);
        f.SendExperienceList(LandObject.BlockedExperienceFlag, UUID.Random(), blocked);

        Assert.Equal(new[] { allowed }, f.Current.AllowedExperiences);
        Assert.Equal(new[] { blocked }, f.Current.BlockedExperiences);
        Assert.DoesNotContain(f.Current.ParcelAccessList, e => e.AgentID.Equals(allowed) || e.AgentID.Equals(blocked));
        Assert.True(f.Stores > 0, "the parcel was not stored after the experience list update");
    }

    /// <summary>What scripts got from an Experience ends at once, so the new list has to be there when that is looked at.</summary>
    [Fact]
    public void TestAnEditOfTheExperienceListsIsAnnounced()
    {
        TestHelpers.InMethod();
        ParcelFixture f = new ParcelFixture();
        UUID allowed = TestHelpers.ParseTail(0x11), blocked = TestHelpers.ParseTail(0x12);
        var seen = new List<(Scene Scene, int Allowed, int Blocked)>();
        f.Scene.EventManager.OnExperienceLandChanged
            += scene => seen.Add((scene, f.Current.AllowedExperiences.Length, f.Current.BlockedExperiences.Length));

        f.SendAccessList(AccessList.Ban, UUID.Random(), TestHelpers.ParseTail(0x13));
        Assert.Empty(seen);
        f.SendExperienceList(LandObject.AllowedExperienceFlag, UUID.Random(), allowed);
        f.SendExperienceList(LandObject.BlockedExperienceFlag, UUID.Random(), blocked);

        Assert.Equal(new[] { (f.Scene, 1, 0), (f.Scene, 1, 1) }, seen);
    }

    /// <summary>Who stands on the parcel that goes is under the other one's lists then, and enters no parcel.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void TestAJoinOfParcelsWithExperienceListsIsAnnounced(bool lists)
    {
        TestHelpers.InMethod();
        ParcelFixture f = new ParcelFixture();
        f.Module.Subdivide(0, 0, 16, 16, f.OwnerId);
        f.Module.Subdivide(16, 0, 32, 16, f.OwnerId);
        if (lists)
            f.Module.GetLandObject(20, 4).LandData.BlockedExperiences = new[] { TestHelpers.ParseTail(0x11) };
        var parcelsThen = new List<int>();
        f.Scene.EventManager.OnExperienceLandChanged += _ => parcelsThen.Add(f.Module.AllParcels().Count);

        f.Module.Join(0, 0, 32, 16, f.OwnerId);

        Assert.Equal(lists ? new[] { 2 } : Array.Empty<int>(), parcelsThen);
    }

    /// <summary>A god who marks a parcel as the grid's own empties its other lists too.</summary>
    [Fact]
    public void TestAParcelThatBecomesTheGridsLosesTheFormerOwnersExperienceLists()
    {
        TestHelpers.InMethod();
        ParcelFixture f = new ParcelFixture();
        UUID gridOwner = TestHelpers.ParseTail(0x2);
        UserAccountHelpers.CreateUserWithInventory(f.Scene, gridOwner);
        typeof(LandManagementModule).GetField("DefaultGodParcelOwner",
            System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.SetValue(f.Module, gridOwner);
        ScenePresence god = SceneHelpers.AddScenePresence(f.Scene, TestHelpers.ParseTail(0x3));
        god.IsGod = true;
        f.SendExperienceList(LandObject.AllowedExperienceFlag, UUID.Random(), TestHelpers.ParseTail(0x11));
        f.SendExperienceList(LandObject.BlockedExperienceFlag, UUID.Random(), TestHelpers.ParseTail(0x12));
        var seen = new List<int>();
        f.Scene.EventManager.OnExperienceLandChanged
            += _ => seen.Add(f.Current.AllowedExperiences.Length + f.Current.BlockedExperiences.Length);

        f.Module.ClientOnParcelGodMark(god.ControllingClient, god.UUID, f.Current.LocalID);

        Assert.Equal(gridOwner, f.Current.OwnerID);
        Assert.Equal(new[] { 0 }, seen);
    }

    [Fact]
    public void TestClearingAParcelExperienceListEmptiesIt()
    {
        TestHelpers.InMethod();
        ParcelFixture f = new ParcelFixture();
        f.SendExperienceList(LandObject.AllowedExperienceFlag, UUID.Random(), TestHelpers.ParseTail(0x11));

        f.SendExperienceList(LandObject.AllowedExperienceFlag, UUID.Random(), UUID.Zero);

        Assert.Empty(f.Current.AllowedExperiences);
    }

    [Fact]
    public void TestParcelExperienceListIsCappedAt24()
    {
        TestHelpers.InMethod();
        ParcelFixture f = new ParcelFixture();
        UUID[] ids = Enumerable.Range(0x20, 25).Select(i => TestHelpers.ParseTail(i)).ToArray();

        f.SendExperienceList(LandObject.AllowedExperienceFlag, UUID.Random(), ids);

        Assert.Equal(24, f.Current.AllowedExperiences.Length);
        Assert.Equal(ids.Take(24).ToArray(), f.Current.AllowedExperiences);
    }

    [Fact]
    public void TestParcelExperienceListAppendsWithinATransaction()
    {
        TestHelpers.InMethod();
        ParcelFixture f = new ParcelFixture();
        UUID transaction = UUID.Random();

        f.SendExperienceList(LandObject.AllowedExperienceFlag, transaction, TestHelpers.ParseTail(0x21));
        f.SendExperienceList(LandObject.AllowedExperienceFlag, transaction, TestHelpers.ParseTail(0x22));

        Assert.Equal(new[] { TestHelpers.ParseTail(0x21), TestHelpers.ParseTail(0x22) }, f.Current.AllowedExperiences);
    }

    [Fact]
    public void TestParcelExperienceListsAreSentInAccessListReplies()
    {
        TestHelpers.InMethod();
        ParcelFixture f = new ParcelFixture();
        UUID allowed = TestHelpers.ParseTail(0x31);
        UUID blocked = TestHelpers.ParseTail(0x32);
        f.SendExperienceList(LandObject.AllowedExperienceFlag, UUID.Random(), allowed);
        f.SendExperienceList(LandObject.BlockedExperienceFlag, UUID.Random(), blocked);
        f.Client.SentAccessLists.Clear();

        f.Module.ClientOnParcelAccessListRequest(
            f.OwnerId, UUID.Random(), 0x1Bu, 1, f.Parcel.LandData.LocalID, f.Client);

        var allowedReply = Assert.Single(f.Client.SentAccessLists, r => r.Flag == LandObject.AllowedExperienceFlag);
        Assert.Equal(new[] { allowed }, allowedReply.Entries.Select(e => e.AgentID).ToArray());
        var blockedReply = Assert.Single(f.Client.SentAccessLists, r => r.Flag == LandObject.BlockedExperienceFlag);
        Assert.Equal(new[] { blocked }, blockedReply.Entries.Select(e => e.AgentID).ToArray());
    }

    [Fact]
    public void TestLegacyFlagEightEntriesStillReplyAsAllowedExperiences()
    {
        TestHelpers.InMethod();
        ParcelFixture f = new ParcelFixture();
        UUID legacy = TestHelpers.ParseTail(0x41);
        f.Current.ParcelAccessList.Add(new LandAccessEntry
        {
            AgentID = legacy,
            Flags = (AccessList)LandObject.AllowedExperienceFlag,
            Expires = 0
        });

        f.Module.ClientOnParcelAccessListRequest(
            f.OwnerId, UUID.Random(), LandObject.AllowedExperienceFlag, 1, f.Parcel.LandData.LocalID, f.Client);

        var reply = Assert.Single(f.Client.SentAccessLists, r => r.Flag == LandObject.AllowedExperienceFlag);
        Assert.Equal(new[] { legacy }, reply.Entries.Select(e => e.AgentID).ToArray());
    }

    // The viewer's Access and Ban tabs send the list as one request, and the region stores the parcel as a result.
    // Without that, the list is held in memory only and is gone after a restart.
    [Theory]
    [InlineData(AccessList.Ban, ParcelFlags.UseBanList)]
    [InlineData(AccessList.Access, ParcelFlags.UseAccessList)]
    public void TestAccessListUpdateIsStored(AccessList list, ParcelFlags flag)
    {
        TestHelpers.InMethod();
        ParcelFixture f = new ParcelFixture();
        UUID target = TestHelpers.ParseTail(0x2);

        f.SendAccessList(list, UUID.Random(), target);

        Assert.Contains(f.Current.ParcelAccessList, e => e.AgentID.Equals(target) && e.Flags == list);
        Assert.NotEqual(0u, f.Current.Flags & (uint)flag);
        Assert.True(f.Stores > 0, "the parcel was not stored after the list update");
    }

    [Fact]
    public void TestClearingTheBanListIsStored()
    {
        TestHelpers.InMethod();
        ParcelFixture f = new ParcelFixture();
        f.SendAccessList(AccessList.Ban, UUID.Random(), TestHelpers.ParseTail(0x2));
        f.Stores = 0;

        // The viewer clears a list by sending one entry with a zero agent id.
        f.SendAccessList(AccessList.Ban, UUID.Random(), UUID.Zero);

        Assert.DoesNotContain(f.Current.ParcelAccessList, e => e.Flags == AccessList.Ban);
        Assert.Equal(0u, f.Current.Flags & (uint)ParcelFlags.UseBanList);
        Assert.True(f.Stores > 0, "the cleared list was not stored");
    }

    // Arrival (login, teleport, region crossing) sets the parcel directly, bypassing the movement
    // handler that raises OnAvatarEnteringNewParcel. sendClientInitialLandInfo must raise it when
    // the parcel changed, or Experience grants and Land-scope attachments are never re-checked
    // for the parcel the avatar arrived on.
    [Fact]
    public void TestInitialLandInfoRaisesParcelEntryOnArrival()
    {
        TestHelpers.InMethod();
        ParcelFixture f = new ParcelFixture();
        ScenePresence avatar = SceneHelpers.AddScenePresence(f.Scene, f.OwnerId);
        int entries = 0;
        f.Scene.EventManager.OnAvatarEnteringNewParcel += (_, _, _) => entries++;

        f.Module.sendClientInitialLandInfo(f.Client, false);
        Assert.Equal(1, entries);

        // Initial land info is an arrival signal each time it is sent (login, teleport, crossing),
        // not a parcel-changed signal: the presence already carries the arrival parcel.
        f.Module.sendClientInitialLandInfo(f.Client, false);
        Assert.Equal(2, entries);
    }

    private static LandUpdateArgs PropertiesSave(LandData data, uint parcelFlags)
    {
        return new LandUpdateArgs
        {
            ParcelFlags = parcelFlags,
            Name = data.Name,
            Desc = data.Description,
            MediaURL = data.MediaURL,
            MusicURL = data.MusicURL,
            MediaType = data.MediaType,
        };
    }

    // Every tab of the viewer's parcel floater but Access sends the whole flag word at the value it cached, and the
    // viewer has no control for the ban list's on/off flag, so a save can arrive with the flag cleared while the
    // parcel still holds bans. Taking the word as it comes would leave bans that are stored but no longer enforced.
    [Fact]
    public void TestPropertiesSaveOmittingUseBanListPreservesBanFlag()
    {
        TestHelpers.InMethod();
        ParcelFixture f = new ParcelFixture();
        f.SendAccessList(AccessList.Ban, UUID.Random(), TestHelpers.ParseTail(0x2));
        Assert.NotEqual(0u, f.Current.Flags & (uint)ParcelFlags.UseBanList);

        f.Parcel.UpdateLandProperties(
            PropertiesSave(f.Current, f.Current.Flags & ~(uint)ParcelFlags.UseBanList), f.Client, out _, out _);

        Assert.NotEqual(0u, f.Current.Flags & (uint)ParcelFlags.UseBanList);
    }

    // The ban flag is restored only for a parcel that holds a ban, and no other list flag is managed this way: a
    // parcel with an access list may be saved with the flag off (public access on, list kept).
    [Fact]
    public void TestPropertiesSaveDoesNotInventListFlags()
    {
        TestHelpers.InMethod();
        ParcelFixture f = new ParcelFixture();
        f.SendAccessList(AccessList.Access, UUID.Random(), TestHelpers.ParseTail(0x2));

        f.Parcel.UpdateLandProperties(
            PropertiesSave(f.Current, f.Current.Flags & ~(uint)ParcelFlags.UseAccessList), f.Client, out _, out _);

        Assert.Equal(0u, f.Current.Flags & (uint)ParcelFlags.UseAccessList);
        Assert.Equal(0u, f.Current.Flags & (uint)ParcelFlags.UseBanList);
    }

    // A selection holding no whole 4 m cell (a point, east of west, off the grid) gave a parcel with no land: kept,
    // stored, and never removable, one more with each such request.
    [Theory]
    [InlineData(8, 8, 8, 8)]
    [InlineData(9, 9, 11, 11)]
    [InlineData(20, 20, 8, 8)]
    public void TestSubdivideOfNoLandMakesNoParcel(int west, int south, int east, int north)
    {
        TestHelpers.InMethod();
        ParcelFixture f = new ParcelFixture();
        f.Stores = 0;

        f.Module.Subdivide(west, south, east, north, f.OwnerId);

        Assert.Single(f.Module.AllParcels());
        Assert.Equal(f.Parcel.LandData.LocalID, f.Module.GetLandObject(west, south).LandData.LocalID);
        Assert.Equal((int)(Constants.RegionSize * Constants.RegionSize), f.Parcel.LandData.Area);
        Assert.Equal(0, f.Stores);
    }

    // The region's Allow Land Join/Divide was only sent to the viewer, which greys its buttons out; a client that sent
    // ParcelDivide or ParcelJoin anyway, or a script (osParcelSubdivide), changed the parcels.
    [Fact]
    public void TestJoinAndDivideFollowTheRegionsSetting()
    {
        TestHelpers.InMethod();
        UUID estateOwner = TestHelpers.ParseTail(0x10);
        UUID resident = TestHelpers.ParseTail(0x11);

        foreach (UUID owner in new[] { resident, estateOwner })
        {
            LandManagementModule lmm = new LandManagementModule();
            Scene scene = new SceneHelpers().SetupScene();
            SceneHelpers.SetupSceneModules(scene, new Nini.Config.IniConfigSource(), lmm,
                new OpenSim.Region.CoreModules.World.Permissions.DefaultPermissionsModule());
            scene.RegionInfo.EstateSettings.EstateOwner = estateOwner;
            scene.RegionInfo.RegionSettings.AllowLandJoinDivide = false;

            ILandObject lo = new LandObject(owner, false, scene);
            lo.SetLandBitmap(lo.GetSquareLandBitmap(0, 0, (int)Constants.RegionSize, (int)Constants.RegionSize));
            lmm.AddLandObject(lo);

            lmm.Subdivide(0, 0, 16, 16, owner);
            int expected = owner == estateOwner ? 2 : 1;
            Assert.Equal(expected, lmm.AllParcels().Count);

            if (owner == estateOwner)
            {
                lmm.Join(0, 0, 32, 16, owner);
                Assert.Single(lmm.AllParcels());
            }
            else
            {
                // the resident divides once the region allows it, and joins only then
                scene.RegionInfo.RegionSettings.AllowLandJoinDivide = true;
                lmm.Subdivide(0, 0, 16, 16, owner);
                Assert.Equal(2, lmm.AllParcels().Count);
                scene.RegionInfo.RegionSettings.AllowLandJoinDivide = false;
                lmm.Join(0, 0, 32, 16, owner);
                Assert.Equal(2, lmm.AllParcels().Count);
            }
        }
    }

    // The UDP ParcelPropertiesUpdate carries no media type, description, size or loop and no avatar visibility or
    // sound settings. Taking them as the message left them turned "see avatars" and the sounds off and set the
    // media type to null, which the database refuses (NOT NULL): every later store of the parcel failed.
    [Fact]
    public void TestAUdpPropertiesUpdateKeepsWhatItDoesNotCarry()
    {
        TestHelpers.InMethod();
        ParcelFixture f = new ParcelFixture();
        LandData d = f.Current;
        d.MediaType = "text/html";
        d.MediaDescription = "the screen";
        d.MediaWidth = 640;
        d.MediaHeight = 480;
        d.MediaLoop = true;
        d.SeeAVs = true;
        d.AnyAVSounds = true;
        d.GroupAVSounds = true;

        LandUpdateArgs udp = PropertiesSave(d, d.Flags);
        udp.Name = "renamed";
        udp.MediaType = null;
        udp.MediaDescription = null;
        udp.WithoutMediaDetailsAndAvatarSettings = true;
        f.Parcel.UpdateLandProperties(udp, f.Client, out _, out _);

        LandData now = f.Current;
        Assert.Equal("renamed", now.Name);
        Assert.Equal("text/html", now.MediaType);
        Assert.Equal("the screen", now.MediaDescription);
        Assert.Equal((640, 480, true), (now.MediaWidth, now.MediaHeight, now.MediaLoop));
        Assert.True(now.SeeAVs && now.AnyAVSounds && now.GroupAVSounds);

        // the capability carries them all, and they change
        LandUpdateArgs cap = PropertiesSave(now, now.Flags);
        cap.MediaType = "video/mp4";
        cap.SeeAVs = false;
        f.Parcel.UpdateLandProperties(cap, f.Client, out _, out _);
        Assert.Equal("video/mp4", f.Current.MediaType);
        Assert.False(f.Current.SeeAVs);
    }

    // A landing point is a place on the parcel: one elsewhere (another parcel, outside the region) or not a number
    // sent arriving visitors there.
    [Fact]
    public void TestALandingPointIsAPlaceOnTheParcel()
    {
        TestHelpers.InMethod();
        ParcelFixture f = new ParcelFixture();
        f.Module.Subdivide(0, 0, 16, 16, f.OwnerId);
        ILandObject big = f.Module.GetLandObject(100, 100);

        LandUpdateArgs SetPoint(Vector3 at)
        {
            LandUpdateArgs a = PropertiesSave(big.LandData, big.LandData.Flags);
            a.LandingType = (byte)LandingType.LandingPoint;
            a.UserLocation = at;
            a.UserLookAt = new Vector3(1, 0, 0);
            return a;
        }

        big.UpdateLandProperties(SetPoint(new Vector3(100, 100, 25)), f.Client, out _, out _);
        Assert.Equal(new Vector3(100, 100, 25), big.LandData.UserLocation);

        foreach (Vector3 elsewhere in new[] {
            new Vector3(8, 8, 25),                      // the other parcel
            new Vector3(300, 100, 25),                  // outside the region
            new Vector3(float.NaN, 100, 25),
            new Vector3(100, float.PositiveInfinity, 25) })
        {
            big.UpdateLandProperties(SetPoint(elsewhere), f.Client, out _, out _);
            Assert.Equal(new Vector3(100, 100, 25), big.LandData.UserLocation);
        }

        // no landing point at all is fine
        LandUpdateArgs direct = SetPoint(Vector3.Zero);
        direct.LandingType = (byte)LandingType.Direct;
        big.UpdateLandProperties(direct, f.Client, out _, out _);
        Assert.Equal((byte)LandingType.Direct, big.LandData.LandingType);
        Assert.Equal(Vector3.Zero, big.LandData.UserLocation);
    }

    // A subdivide that takes the parent's landing point resets it, but the parent was stored before the reset: after
    // a restart visitors to the parent landed on the new parcel, which may since have been sold.
    [Fact]
    public void TestASubdivideStoresTheParentWithItsLandingPointReset()
    {
        TestHelpers.InMethod();
        ParcelFixture f = new ParcelFixture();
        f.Current.LandingType = (byte)LandingType.LandingPoint;
        f.Current.UserLocation = new Vector3(8, 8, 25);
        int parent = f.Parcel.LandData.LocalID;
        List<byte> stored = new();
        f.Scene.EventManager.OnLandObjectAdded += lo =>
        {
            if (lo.LandData.LocalID == parent)
                stored.Add(lo.LandData.LandingType);
        };

        f.Module.Subdivide(0, 0, 16, 16, f.OwnerId);

        Assert.NotEmpty(stored);
        Assert.All(stored, t => Assert.Equal((byte)LandingType.Direct, t));
    }

    // The overlay loop skipped a cell no parcel holds without moving on, and spun for good: between the land being
    // cleared and loaded again (an OAR load) any avatar asking for the overlay hung that thread.
    [Fact]
    public void TestTheOverlayOfCellsNoParcelHoldsIsSent()
    {
        TestHelpers.InMethod();
        ParcelFixture f = new ParcelFixture();
        IClientAPI client = SceneHelpers.AddScenePresence(f.Scene, TestHelpers.ParseTail(0x3)).ControllingClient;
        f.Module.Clear(false);

        Task send = Task.Run(() => f.Module.SendParcelOverlay(client), TestContext.Current.CancellationToken);
        Assert.True(send.Wait(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken), "the overlay was never sent");
    }

    // About Land compared the selection's south edge with the region's width: in a region taller than wide nothing
    // north of the width was answered, and in one wider than tall a south edge past the height reached the parcel map.
    [Fact]
    public void TestAboutLandIsAnsweredAllOverARegionTallerThanWide()
    {
        TestHelpers.InMethod();
        UUID owner = TestHelpers.ParseTail(0x1);
        LandManagementModule lmm = new LandManagementModule();
        Scene scene = new SceneHelpers().SetupScene("tall", UUID.Random(), 1000, 1000, 256, 512, new Nini.Config.IniConfigSource());
        SceneHelpers.SetupSceneModules(scene, lmm);
        ILandObject lo = new LandObject(owner, false, scene);
        lo.SetLandBitmap(lo.GetSquareLandBitmap(0, 0, 256, 512));
        lmm.AddLandObject(lo);
        TestClient client = (TestClient)SceneHelpers.AddScenePresence(scene, owner).ControllingClient;
        List<int> answered = new();
        client.OnSentLandProperties += (sequence, _) => answered.Add(sequence);

        lmm.ClientOnParcelPropertiesRequest(0, 400, 4, 404, 7, false, client);

        Assert.Equal(new List<int> { 7 }, answered);
    }

    // UpdateLandProperties stored the parcel only when the user could change one of its flags. A group role whose
    // powers change fields but no flag (the name and description, the landing point) had its save dropped without
    // a word.
    [Fact]
    public void TestAnEditByARoleThatChangesNoFlagIsStored()
    {
        TestHelpers.InMethod();
        ParcelFixture f = new ParcelFixture();
        f.Scene.Permissions.OnEditParcelProperties += (user, parcel, p, manager) => p == GroupPowers.LandChangeIdentity;

        LandUpdateArgs a = PropertiesSave(f.Current, f.Current.Flags);
        a.Name = "renamed";
        a.Desc = "by a role that may change the identity only";
        a.ParcelFlags = f.Current.Flags ^ (uint)ParcelFlags.AllowFly;
        f.Parcel.UpdateLandProperties(a, f.Client, out _, out _);

        Assert.Equal("renamed", f.Current.Name);
        Assert.Equal("by a role that may change the identity only", f.Current.Description);
        // the flag it may not change is as it was
        Assert.Equal(0u, (a.ParcelFlags ^ f.Current.Flags) & ~(uint)ParcelFlags.AllowFly);
        Assert.NotEqual(a.ParcelFlags & (uint)ParcelFlags.AllowFly, f.Current.Flags & (uint)ParcelFlags.AllowFly);
    }

    // The list of who owns objects on a parcel started a recount of every object of the region before it checked
    // that the asker may see the list: any visitor asking again and again kept the region busy.
    [Fact]
    public void TestOnlyThoseWhoMaySeeTheObjectOwnersStartARecount()
    {
        TestHelpers.InMethod();
        ParcelFixture f = new ParcelFixture();
        bool allowed = false;
        f.Scene.Permissions.OnEditParcelProperties += (user, parcel, p, manager) => allowed;
        int recounts = 0;
        f.Scene.EventManager.OnParcelPrimCountUpdate += () => recounts++;

        f.Module.ClientOnParcelObjectOwnerRequest(f.Parcel.LandData.LocalID, f.Client);
        Assert.Equal(0, recounts);

        allowed = true;
        f.Module.ClientOnParcelObjectOwnerRequest(f.Parcel.LandData.LocalID, f.Client);
        Assert.Equal(1, recounts);
    }

    // Join stored its parcels, and so fired their events, holding the land list's lock. A handler takes the prim
    // count's lock (PrimCountModule), which Recount holds while it asks for every parcel (the land list's lock): the
    // two threads waited on each other for good. Loading the parcels from storage (startup, an OAR) did the same.
    [Fact]
    public void TestLandEventsFireWithTheLandListUnlocked()
    {
        TestHelpers.InMethod();
        ParcelFixture f = new ParcelFixture();
        System.Reflection.FieldInfo landListField = typeof(LandManagementModule)
            .GetField("m_landList", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)
            ?? throw new MissingFieldException(typeof(LandManagementModule).FullName, "m_landList");
        object landList = landListField.GetValue(f.Module)
            ?? throw new InvalidOperationException("Land management module has no land list.");
        List<string> locked = new();
        int events = 0;
        void Check(string what)
        {
            events++;
            if (Monitor.IsEntered(landList))
                locked.Add(what);
        }
        f.Scene.EventManager.OnLandObjectAdded += _ => Check("added");
        f.Scene.EventManager.OnLandObjectRemoved += _ => Check("removed");
        f.Scene.EventManager.OnParcelPrimCountTainted += () => Check("tainted");

        f.Module.Subdivide(0, 0, 16, 16, f.OwnerId);
        f.Module.Subdivide(16, 0, 32, 16, f.OwnerId);
        f.Module.Join(0, 0, 32, 16, f.OwnerId);
        Assert.Equal(2, f.Module.AllParcels().Count);

        List<LandData> stored = f.Module.AllParcels().ConvertAll(lo => lo.LandData.Copy());
        f.Module.Clear(false);
        f.Scene.EventManager.TriggerIncomingLandDataFromStorage(stored);
        Assert.Equal(2, f.Module.AllParcels().Count);

        Assert.True(events > 0);
        Assert.Empty(locked);
    }

    /// <summary>
    /// Test parcels on region when no land data exists to be loaded.
    /// </summary>
    [Fact]
    public void TestLoadWithNoParcels()
    {
        TestHelpers.InMethod();
//            TestHelpers.EnableLogging();

        SceneHelpers sh = new SceneHelpers();
        LandManagementModule lmm = new LandManagementModule();
        Scene scene = sh.SetupScene();
        SceneHelpers.SetupSceneModules(scene, lmm);

        scene.loadAllLandObjectsFromStorage(scene.RegionInfo.RegionID);

        ILandObject loAtCoord1 = lmm.GetLandObject(0, 0);
        Assert.NotEqual(0, loAtCoord1.LandData.LocalID);
        Assert.NotEqual(UUID.Zero, loAtCoord1.LandData.GlobalID);

        ILandObject loAtCoord2 = lmm.GetLandObject((int)Constants.RegionSize - 1, ((int)Constants.RegionSize - 1));
        // TODO: Assert.Equal(,); - incomplete assertion
        // TODO: Assert.Equal(,); - incomplete assertion
    }

    /// <summary>
    /// Test parcels on region when a single parcel already exists but it does not cover the whole region.
    /// </summary>
    [Fact]
    public void TestLoadWithSinglePartialCoveringParcel()
    {
        TestHelpers.InMethod();
//            TestHelpers.EnableLogging();

        UUID userId = TestHelpers.ParseTail(0x1);

        SceneHelpers sh = new SceneHelpers();
        LandManagementModule lmm = new LandManagementModule();
        Scene scene = sh.SetupScene();
        SceneHelpers.SetupSceneModules(scene, lmm);

        ILandObject originalLo1 = new LandObject(userId, false, scene);
        originalLo1.LandData.Name = "lo1";
        originalLo1.SetLandBitmap(
            originalLo1.GetSquareLandBitmap(0, 0, (int)Constants.RegionSize, (int)Constants.RegionSize / 2));

        sh.SimDataService.StoreLandObject(originalLo1);

        scene.loadAllLandObjectsFromStorage(scene.RegionInfo.RegionID);

        ILandObject loAtCoord1 = lmm.GetLandObject(0, 0);
        // TODO: Assert.Equal(,); - incomplete assertion
        // TODO: Assert.Equal(,); - incomplete assertion

        ILandObject loAtCoord2 = lmm.GetLandObject((int)Constants.RegionSize - 1, ((int)Constants.RegionSize - 1));
        // TODO: Assert.Equal(,); - incomplete assertion
        // TODO: Assert.Equal(,); - incomplete assertion
    }

    // A lone stored parcel grows to cover the region on load. Everything taken from its cells (the bitmap sent
    // to viewers, area, bounds, fake id, start and centre) must describe the whole region, as for a parcel
    // stored that way.
    [Fact]
    public void IncomingLandDataFromStorage_LoneParcelCoveringPart_FootprintIsTheWholeRegion()
    {
        UUID userId = TestHelpers.ParseTail(0x1);
        int size = (int)Constants.RegionSize;

        SceneHelpers sh = new SceneHelpers();
        LandManagementModule lmm = new LandManagementModule();
        Scene scene = sh.SetupScene();
        // the prim counts give the simwide area once the load is done
        SceneHelpers.SetupSceneModules(scene, lmm, new PrimCountModule());

        ILandObject stored = new LandObject(userId, false, scene);
        stored.SetLandBitmap(stored.GetSquareLandBitmap(size / 4, size / 4, size / 2, size / 2));
        UUID oldFakeID = stored.LandData.FakeID;
        sh.SimDataService.StoreLandObject(stored);

        ILandObject whole = new LandObject(userId, false, scene);
        whole.SetLandBitmap(whole.GetSquareLandBitmap(0, 0, size, size));

        scene.loadAllLandObjectsFromStorage(scene.RegionInfo.RegionID);

        ILandObject lo = lmm.GetLandObject(size - 1, size - 1);
        Assert.Same(lo, lmm.GetLandObject(0, 0));
        Assert.Equal(size * size, lo.LandData.Area);
        Assert.Equal(size * size, lo.LandData.SimwideArea);
        Assert.Equal(whole.LandData.Bitmap, lo.LandData.Bitmap);
        Assert.Equal(whole.LandData.AABBMin, lo.LandData.AABBMin);
        Assert.Equal(whole.LandData.AABBMax, lo.LandData.AABBMax);
        Assert.Equal(whole.StartPoint, lo.StartPoint);
        Assert.Equal(whole.CenterPoint, lo.CenterPoint);
        Assert.Equal(whole.LandData.FakeID, lo.LandData.FakeID);
        Assert.NotEqual(oldFakeID, lo.LandData.FakeID);
        Assert.Same(lo, lmm.GetLandObjectByfakeID(lo.LandData.FakeID));
        Assert.Equal(scene.RegionInfo.ObjectCapacity, lo.GetParcelMaxPrimCount());
    }

    // A parcel cut from the grown parcel may be larger than the footprint it was stored with.
    [Fact]
    public void Subdivide_LoneParcelGrownOnLoad_CutLargerThanStoredFootprintIsMade()
    {
        UUID userId = TestHelpers.ParseTail(0x1);
        int size = (int)Constants.RegionSize;

        SceneHelpers sh = new SceneHelpers();
        LandManagementModule lmm = new LandManagementModule();
        Scene scene = sh.SetupScene();
        SceneHelpers.SetupSceneModules(scene, lmm);

        ILandObject stored = new LandObject(userId, false, scene);
        stored.SetLandBitmap(stored.GetSquareLandBitmap(0, 0, size / 4, size / 4));
        sh.SimDataService.StoreLandObject(stored);

        scene.loadAllLandObjectsFromStorage(scene.RegionInfo.RegionID);
        ILandObject grown = lmm.GetLandObject(0, 0);

        lmm.Subdivide(0, 0, size / 2, size / 2, userId);

        ILandObject cut = lmm.GetLandObject(0, 0);
        Assert.NotEqual(grown.LandData.LocalID, cut.LandData.LocalID);
        Assert.Equal(size * size / 4, cut.LandData.Area);
        Assert.Equal(size * size * 3 / 4, lmm.GetLandObject(size - 1, size - 1).LandData.Area);
    }

    /// <summary>
    /// Test parcels on region when a single parcel already exists but it does not cover the whole region.
    /// </summary>
    [Fact]
    public void TestLoadWithMultiplePartialCoveringParcels()
    {
        TestHelpers.InMethod();
//            TestHelpers.EnableLogging();

        UUID userId = TestHelpers.ParseTail(0x1);

        SceneHelpers sh = new SceneHelpers();
        LandManagementModule lmm = new LandManagementModule();
        Scene scene = sh.SetupScene();
        SceneHelpers.SetupSceneModules(scene, lmm);

        ILandObject originalLo1 = new LandObject(userId, false, scene);
        originalLo1.LandData.Name = "lo1";
        originalLo1.SetLandBitmap(
            originalLo1.GetSquareLandBitmap(0, 0, (int)Constants.RegionSize, (int)Constants.RegionSize / 2));

        sh.SimDataService.StoreLandObject(originalLo1);

        ILandObject originalLo2 = new LandObject(userId, false, scene);
        originalLo2.LandData.Name = "lo2";
        originalLo2.SetLandBitmap(
            originalLo2.GetSquareLandBitmap(
            0, (int)Constants.RegionSize / 2, (int)Constants.RegionSize, ((int)Constants.RegionSize / 4) * 3));

        sh.SimDataService.StoreLandObject(originalLo2);

        scene.loadAllLandObjectsFromStorage(scene.RegionInfo.RegionID);

        ILandObject loAtCoord1 = lmm.GetLandObject(0, 0);
        // TODO: Assert.Equal(,); - incomplete assertion
        // TODO: Assert.Equal(,); - incomplete assertion

        ILandObject loAtCoord2
            = lmm.GetLandObject((int)Constants.RegionSize - 1, (((int)Constants.RegionSize / 4) * 3) - 1);
        // TODO: Assert.Equal(,); - incomplete assertion
        // TODO: Assert.Equal(,); - incomplete assertion

        ILandObject loAtCoord3 = lmm.GetLandObject((int)Constants.RegionSize - 1, ((int)Constants.RegionSize - 1));
        Assert.NotEqual(loAtCoord1.LandData.LocalID, loAtCoord3.LandData.LocalID);
        Assert.NotEqual(loAtCoord2.LandData.LocalID, loAtCoord3.LandData.LocalID);
        Assert.NotEqual(loAtCoord1.LandData.GlobalID, loAtCoord3.LandData.GlobalID);
        Assert.NotEqual(loAtCoord2.LandData.GlobalID, loAtCoord3.LandData.GlobalID);
    }

    /// <summary>
    /// Test parcels on region when whole region is parcelled (which should normally always be the case).
    /// </summary>
    [Fact]
    public void TestLoad()
    {
        TestHelpers.InMethod();
//            TestHelpers.EnableLogging();

        UUID userId = TestHelpers.ParseTail(0x1);

        SceneHelpers sh = new SceneHelpers();
        LandManagementModule lmm = new LandManagementModule();
        Scene scene = sh.SetupScene();
        SceneHelpers.SetupSceneModules(scene, lmm);

        ILandObject originalLo1 = new LandObject(userId, false, scene);
        originalLo1.LandData.Name = "lo1";
        originalLo1.SetLandBitmap(
            originalLo1.GetSquareLandBitmap(0, 0, (int)Constants.RegionSize, (int)Constants.RegionSize / 2));

        sh.SimDataService.StoreLandObject(originalLo1);

        ILandObject originalLo2 = new LandObject(userId, false, scene);
        originalLo2.LandData.Name = "lo2";
        originalLo2.SetLandBitmap(
            originalLo2.GetSquareLandBitmap(0, (int)Constants.RegionSize / 2, (int)Constants.RegionSize, (int)Constants.RegionSize));

        sh.SimDataService.StoreLandObject(originalLo2);

        scene.loadAllLandObjectsFromStorage(scene.RegionInfo.RegionID);

        {
            ILandObject loAtCoord = lmm.GetLandObject(0, 0);
            // TODO: Assert.Equal(,); - incomplete assertion
            // TODO: Assert.Equal(,); - incomplete assertion
        }

        {
            ILandObject loAtCoord = lmm.GetLandObject((int)Constants.RegionSize - 1, ((int)Constants.RegionSize - 1));
            // TODO: Assert.Equal(,); - incomplete assertion
            // TODO: Assert.Equal(,); - incomplete assertion
        }
    }

    [Fact]
    public void TestSubdivide()
    {
        TestHelpers.InMethod();
//            TestHelpers.EnableLogging();

        UUID userId = TestHelpers.ParseTail(0x1);

        LandManagementModule lmm = new LandManagementModule();
        Scene scene = new SceneHelpers().SetupScene();
        SceneHelpers.SetupSceneModules(scene, lmm);

        ILandObject lo = new LandObject(userId, false, scene);
        lo.LandData.Name = "lo1";
        lo.SetLandBitmap(
            lo.GetSquareLandBitmap(0, 0, (int)Constants.RegionSize, (int)Constants.RegionSize));
        lo = lmm.AddLandObject(lo);

        lmm.Subdivide(0, 0, Constants.LandUnit, Constants.LandUnit, userId);

        {
            ILandObject loAtCoord = lmm.GetLandObject(0, 0);
            Assert.NotEqual(lo.LandData.LocalID, loAtCoord.LandData.LocalID);
            Assert.NotEqual(lo.LandData.GlobalID, loAtCoord.LandData.GlobalID);
        }

        {
            ILandObject loAtCoord = lmm.GetLandObject(Constants.LandUnit, Constants.LandUnit);
            // TODO: Assert.Equal(,); - incomplete assertion
            // TODO: Assert.Equal(,); - incomplete assertion
        }
    }
}