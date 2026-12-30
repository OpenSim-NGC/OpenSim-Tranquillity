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

using System.Reflection;
using OpenMetaverse;
using OpenSim.Framework;
using OpenSim.Region.CoreModules.World.Land;
using OpenSim.Region.CoreModules.World.Serialiser;
using OpenSim.Region.CoreModules.World.Terrain;
using OpenSim.Region.Framework.Interfaces;
using OpenSim.Region.Framework.Scenes;
using OpenSim.Tests.Common;
using Xunit;

namespace OpenSim.Region.CoreModules.World.Archiver.Tests;

/// <summary>
/// Loading the parcels of an OAR leaves no land object behind except the parcels the region now has.
/// </summary>
[Collection("FireAndForgetMethod")]
public class ArchiveParcelLoadTests : OpenSimTestCase
{
    public override void SetUp()
    {
        base.SetUp();
        Util.FireAndForgetMethod = FireAndForgetMethod.RegressionTest;
    }

    public override void Dispose()
    {
        Util.FireAndForgetMethod = Util.DefaultFireAndForgetMethod;
        base.Dispose();
    }

    /// <summary>
    /// The land objects subscribed to the scene's OnFrame event. A LandObject subscribes in its constructor and
    /// unsubscribes in Clear().
    /// </summary>
    private static List<LandObject> LandObjectsOnFrame(Scene scene)
    {
        FieldInfo field = typeof(EventManager).GetField("OnFrame", BindingFlags.Instance | BindingFlags.NonPublic)!;
        var handlers = (Delegate?)field.GetValue(scene.EventManager);
        if (handlers is null)
            return [];
        return handlers.GetInvocationList().Select(d => d.Target).OfType<LandObject>().ToList();
    }

    [Fact]
    public void DearchiveRegion_WithParcels_LeavesNoTemporaryLandObjectOnFrame()
    {
        var saveArchiver = new ArchiverModule();
        var sourceLand = new LandManagementModule();
        Scene source = new SceneHelpers().SetupScene();
        SceneHelpers.SetupSceneModules(source, sourceLand, saveArchiver, new SerialiserModule(), new TerrainModule());
        UUID owner = source.RegionInfo.EstateSettings.EstateOwner;
        int half = (int)Constants.RegionSize / 2;
        ILandObject west = new LandObject(owner, false, source);
        west.SetLandBitmap(west.GetSquareLandBitmap(0, 0, half, (int)Constants.RegionSize));
        sourceLand.AddLandObject(west);
        ILandObject east = new LandObject(owner, false, source);
        east.SetLandBitmap(east.GetSquareLandBitmap(half, 0, (int)Constants.RegionSize, (int)Constants.RegionSize));
        sourceLand.AddLandObject(east);
        Assert.Equal(2, sourceLand.AllParcels().Count);
        var saved = new ManualResetEvent(false);
        source.EventManager.OnOarFileSaved += (guid, message) => saved.Set();
        var oar = new MemoryStream();
        saveArchiver.ArchiveRegion(oar, Guid.NewGuid());
        Assert.True(saved.WaitOne(60000), "the OAR was not saved");

        var loadArchiver = new ArchiverModule();
        var targetLand = new LandManagementModule();
        Scene target = new SceneHelpers().SetupScene();
        SceneHelpers.SetupSceneModules(target, targetLand, loadArchiver, new SerialiserModule(), new TerrainModule());
        var loaded = new ManualResetEvent(false);
        string? loadMessage = null;
        target.EventManager.OnOarFileLoaded += (guid, scenes, message) => { loadMessage = message; loaded.Set(); };
        // The scene's TestLandChannel keeps a land object of its own; only what the load adds is of interest.
        List<LandObject> before = LandObjectsOnFrame(target);
        loadArchiver.DearchiveRegion(new MemoryStream(oar.ToArray()));

        Assert.True(loaded.WaitOne(60000), "the OAR was not loaded");
        Assert.True(string.IsNullOrEmpty(loadMessage), loadMessage);
        List<ILandObject> parcels = targetLand.AllParcels();
        Assert.Equal(2, parcels.Count);
        List<LandObject> left = LandObjectsOnFrame(target)
            .Where(lo => !parcels.Any(p => ReferenceEquals(p, lo)) && !before.Any(b => ReferenceEquals(b, lo)))
            .ToList();
        Assert.Empty(left);
        Assert.All(parcels, p => Assert.Contains(LandObjectsOnFrame(target), lo => ReferenceEquals(lo, p)));
    }

    /// <summary>
    /// Older regions stored the Experiences that a parcel allows or blocks as entries of the access list. They are no
    /// users, so the check for unknown ones must not drop them.
    /// </summary>
    [Fact]
    public void DearchiveRegion_WithExperiencesInTheAccessList_KeepsThem()
    {
        var saveArchiver = new ArchiverModule();
        var sourceLand = new LandManagementModule();
        Scene source = new SceneHelpers().SetupScene();
        SceneHelpers.SetupSceneModules(source, sourceLand, saveArchiver, new SerialiserModule(), new TerrainModule());
        ILandObject parcel = new LandObject(source.RegionInfo.EstateSettings.EstateOwner, false, source);
        parcel.SetLandBitmap(parcel.GetSquareLandBitmap(0, 0, (int)Constants.RegionSize, (int)Constants.RegionSize));
        UUID allowed = UUID.Random(), blocked = UUID.Random(), stranger = UUID.Random();
        foreach ((UUID id, uint flag) in new[] { (allowed, LandData.ExperienceAllowedFlag), (blocked, LandData.ExperienceBlockedFlag), (stranger, (uint)AccessList.Ban) })
            parcel.LandData.ParcelAccessList.Add(new LandAccessEntry { AgentID = id, Flags = (AccessList)flag });
        sourceLand.AddLandObject(parcel);
        var saved = new ManualResetEvent(false);
        source.EventManager.OnOarFileSaved += (guid, message) => saved.Set();
        var oar = new MemoryStream();
        saveArchiver.ArchiveRegion(oar, Guid.NewGuid());
        Assert.True(saved.WaitOne(60000), "the OAR was not saved");

        var loadArchiver = new ArchiverModule();
        var targetLand = new LandManagementModule();
        Scene target = new SceneHelpers().SetupScene();
        SceneHelpers.SetupSceneModules(target, targetLand, loadArchiver, new SerialiserModule(), new TerrainModule());
        var loaded = new ManualResetEvent(false);
        target.EventManager.OnOarFileLoaded += (guid, scenes, message) => loaded.Set();
        loadArchiver.DearchiveRegion(new MemoryStream(oar.ToArray()));
        Assert.True(loaded.WaitOne(60000), "the OAR was not loaded");

        LandData land = Assert.Single(targetLand.AllParcels()).LandData;
        Assert.Equal(new[] { allowed }, land.ExperiencesWith(LandData.ExperienceAllowedFlag));
        Assert.Equal(new[] { blocked }, land.ExperiencesWith(LandData.ExperienceBlockedFlag));
        Assert.DoesNotContain(land.ParcelAccessList, entry => entry.AgentID == stranger);
    }
}
